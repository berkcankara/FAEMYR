using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Faemyr;

public static class FullscreenLyricsTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static void Set(MainWindow window, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
    static object? Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static async Task Wait(Func<bool> ready) { for (int i = 0; i < 400; i++) { if (ready()) return; await Task.Delay(15); } throw new Exception("Fullscreen lyrics test timeout"); }
    sealed class Handler : HttpMessageHandler
    {
        public int Requests;
        public TaskCompletionSource<HttpResponseMessage>? Pending;
        public string Response = "";
        public Func<HttpRequestMessage, HttpResponseMessage>? Reply;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (Pending != null)
                return await Pending.Task.WaitAsync(ct);
            if (Reply != null)
                return Reply(request);
            return new(HttpStatusCode.OK) { Content = new StringContent(Response, Encoding.UTF8, "application/json") };
        }
    }
    // Live check against the real lyric services: a synthetic, publicly known
    // recording is restored as the current track in a normal window, which must
    // trigger exactly one automatic search. Only title, artist, album and
    // duration of this fixture are sent; no audio is decoded or played.
    public static async Task AutoLiveCheck(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        Environment.SetEnvironmentVariable("FAEMYR_LYRICS_OFFLINE", null);
        Environment.SetEnvironmentVariable("LYRA_LYRICS_OFFLINE", null);
        string path = Path.Combine(directory, "Numb.flac");
        File.WriteAllText(path, "Metadata fixture; never decoded or played.");
        var track = new Track { Path = path, Title = "Numb", Artist = "Linkin Park", AlbumArtist = "Linkin Park", Album = "Meteora", Seconds = 187, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" };
        using (var store = new LibraryStore())
            store.Save(track);
        PlayerJson.Write(Path.Combine(Paths.Data, "player-settings.json"), new PlayerPreferences { AutoPlayOnStartup = false });
        PlayerJson.Write(Path.Combine(Paths.Data, "session.json"), new PlayerSession { Queue = [path], QueueIndex = 0, TrackPath = path, View = "tracks" });
        var window = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            window.Show();
            var status = Field<TextBlock>(window, "LyricsStatus");
            for (int i = 0; i < 300 && Field<LyricsDocument>(window, "lyricsDocument") == null && !status.Text.Contains("bulunamadı") && !status.Text.Contains("ulaşılamıyor"); i++)
                await Task.Delay(100);
            var doc = Field<LyricsDocument>(window, "lyricsDocument");
            var service = Field<LyricsService>(window, "lyrics");
            var audio = Field<AudioEngine>(window, "audio");
            var result = new
            {
                Found = doc != null,
                Source = doc?.Source,
                TimedLines = Lrc.Parse(doc?.Synced).Count,
                ShownLines = Field<List<TextBlock>>(window, "lyricBlocks").Count,
                Status = status.Text,
                Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1),
                SearchedOnce = service.WasAutoSearched(track),
                CachedOffline = await service.ReadCacheAsync(track) != null,
                Requests = service.LastAttempts.Select(a => $"{a.Provider} {a.Status} {a.Result}").ToList(),
                AudioStarted = audio.DeviceStarted || audio.OutputStartCount > 0
            };
            File.WriteAllText(Path.Combine(directory, "lyrics-auto-live-results.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            if (!result.Found || !result.SearchedOnce || !result.CachedOffline || result.AudioStarted)
                throw new Exception("Automatic lyrics search did not complete against the live service.");
        }
        finally { window.Close(); }
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        Environment.SetEnvironmentVariable("LYRA_ARTIST_PHOTOS_OFFLINE", "1");
        Environment.SetEnvironmentVariable("LYRA_ARTIST_BIOGRAPHY_OFFLINE", "1");
        var checks = new List<object>();
        void Check(bool pass, string name)
        { checks.Add(new { name, passed = pass }); if (!pass) throw new Exception(name); }
        MainWindow? window = null;
        try
        {
            var tracks = new List<Track>();
            for (int i = 0; i < 4; i++)
            {
                string path = Path.Combine(directory, $"lyrics-{i}.flac");
                File.WriteAllText(path, "Metadata fixture: never decoded or played.");
                tracks.Add(new Track { Path = path, Title = $"Lyrics {i}", Artist = "Test Artist", AlbumArtist = "Test Artist", Album = "Test Album", Seconds = 180, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" });
            }
            tracks[0].Fields.Add(new("Vorbis / SYNCED_LYRICS", string.Join('\n', Enumerable.Range(0, 60).Select(i => $"[00:{i:00}] First track line {i}"))));
            var cached = new LyricsDocument { Source = "LRCLIB", RemoteId = 42, Plain = "Second track cached lyrics", Synced = "[00:01] Second track cached lyrics\n[00:02] Next cached line" };
            using (var cache = new LyricsService(Path.Combine(Paths.Data, "lyrics")))
                await cache.SaveAsync(tracks[1], cached);
            tracks[3].Fields.Add(new("Vorbis / LYRICS", string.Join('\n', Enumerable.Range(0, 80).Select(i => "Long plain lyrics " + i))));
            using (var store = new LibraryStore())
                store.SaveMany(tracks);
            PlayerJson.Write(Path.Combine(Paths.Data, "player-settings.json"), new PlayerPreferences { AutoPlayOnStartup = false });
            PlayerJson.Write(Path.Combine(Paths.Data, "session.json"), new PlayerSession { Queue = tracks.Select(t => t.Path).ToList(), QueueIndex = 0, TrackPath = tracks[0].Path, View = "tracks" });
            window = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            await Wait(() => Field<bool>(window, "sessionReady") && Field<List<TextBlock>>(window, "lyricBlocks").Count == 60);
            var fetch = Field<Button>(window, "LyricsFetch");
            var card = Field<InnerAccentBorder>(window, "LyricsCard");
            var plain = Field<TextBox>(window, "LyricsPlain");
            async Task Select(Track track)
            {
                Set(window, "now", track);
                Call(window, "ShowTrackDetails", track);
                await Wait(() => Field<string>(window, "lyricsTrackPath") == track.Path && fetch.IsEnabled);
                window.UpdateLayout();
                await Task.Delay(60);
                window.UpdateLayout();
            }
            Call(window, "EnterFullscreenPlayer");
            window.UpdateLayout();
            Check(card.IsVisible && !fetch.IsVisible && Field<ScrollViewer>(window, "LyricsScroll").IsVisible, "Existing synchronized lyrics appear when fullscreen opens");
            Field<ScrollViewer>(window, "LyricsScroll").ScrollToEnd();
            await Select(tracks[1]);
            Check(Field<List<TextBlock>>(window, "lyricBlocks").First().Text == "Second track cached lyrics" && card.IsVisible && !fetch.IsVisible, "Changing tracks in fullscreen automatically replaces lyrics from the offline cache");
            Check(Field<ScrollViewer>(window, "LyricsScroll").VerticalOffset < 1, "A new synchronized document starts at its own first line");
            await Select(tracks[3]);
            plain.ScrollToEnd();
            window.UpdateLayout();
            await Select(tracks[2]);
            Check(card.IsVisible && fetch.IsVisible && fetch.IsEnabled && Equals(fetch.Content, "Şarkı sözlerini bul") && !plain.IsVisible, "Missing lyrics show an enabled fullscreen search button instead of an empty region");
            Check(!Field<StackPanel>(window, "LyricsHeader").IsVisible && card.PlainPresentation, "Fullscreen search retains the unframed lyrics presentation without a heading");
            var handler = new Handler { Response = JsonSerializer.Serialize(new LyricsRecord { Id = 99, TrackName = tracks[2].Title, ArtistName = tracks[2].Artist, AlbumName = tracks[2].Album, Duration = 180, PlainLyrics = "Fetched lyrics", SyncedLyrics = "[00:01] Fetched lyrics" }) };
            Field<LyricsService>(window, "lyrics").Dispose();
            Set(window, "lyrics", new LyricsService(Path.Combine(Paths.Data, "lyrics"), handler));
            fetch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => fetch.IsEnabled && Field<LyricsDocument>(window, "lyricsDocument")?.RemoteId == 99);
            window.UpdateLayout();
            Check(handler.Requests == 1 && Field<List<TextBlock>>(window, "lyricBlocks").First().Text == "Fetched lyrics" && !fetch.IsVisible, "Fullscreen search uses the shared fetch action and displays the returned lyrics immediately");
            await Select(tracks[3]);
            plain.ScrollToEnd();
            window.UpdateLayout();
            var shortPlain = tracks[3].Copy();
            shortPlain.Fields = [new("Vorbis / LYRICS", "Short replacement lyrics")];
            await Select(shortPlain);
            Check(plain.IsVisible && plain.Text == "Short replacement lyrics" && plain.VerticalOffset < 1, "Replacing a scrolled plain document resets its viewport and shows the new text");
            // Cancel a pending old-track request, then prove it cannot clear the new cache result.
            var missing = tracks[2].Copy();
            missing.Title = "No cached match";
            await Select(missing);
            handler.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fetch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => handler.Requests >= 2);
            await Select(tracks[1]);
            handler.Pending.TrySetResult(new(HttpStatusCode.NotFound));
            await Task.Delay(100);
            Check(Field<List<TextBlock>>(window, "lyricBlocks").First().Text == "Second track cached lyrics" && !fetch.IsVisible, "A canceled request from the previous track cannot replace or hide the new lyrics");
            await Select(missing);
            L.Apply("en");
            Call(window, "ApplyLyricsPresentation");
            Check(Equals(fetch.Content, "Find lyrics"), "Fullscreen search button follows the application language");
            L.Apply("tr");
            Call(window, "ExitFullscreenPlayer");
            window.UpdateLayout();
            Check(!card.PlainPresentation && Field<StackPanel>(window, "LyricsHeader").IsVisible && Equals(fetch.Content, "İnternette bul"), "Leaving fullscreen restores the regular lyrics panel and search label");
            // The right panel fades the lyrics toward lines scrolled out of view, as fullscreen does.
            await Select(tracks[3]);
            plain.ScrollToHome();
            window.UpdateLayout();
            await Task.Delay(400);
            byte Edge(int stop) => plain.OpacityMask is System.Windows.Media.LinearGradientBrush mask ? mask.GradientStops[stop].Color.A : (byte)255;
            byte topAtStart = Edge(0), bottomAtStart = Edge(17);
            double scrollable = plain.ExtentHeight - plain.ViewportHeight;
            plain.ScrollToVerticalOffset(scrollable / 2);
            window.UpdateLayout();
            await Task.Delay(400);
            byte topInMiddle = Edge(0), bottomInMiddle = Edge(17);
            Check(ScrollEdgeFade.GetEnabled(Field<ScrollViewer>(window, "LyricsScroll")) && plain.IsVisible && scrollable > 20 && topAtStart == 255 && bottomAtStart < 128 && topInMiddle < 128 && bottomInMiddle < 128, $"Right-panel lyrics fade only toward lines out of view after leaving fullscreen (scrollable {scrollable:0}, top {topAtStart}->{topInMiddle}, bottom {bottomAtStart}->{bottomInMiddle})");
            // Untimed lyrics from the file keep an online search for timed lyrics.
            await Select(tracks[3]);
            Check(plain.IsVisible && plain.Text.StartsWith("Long plain lyrics 0") && fetch.IsVisible && fetch.IsEnabled && Equals(fetch.Content, "Zamanlı sözleri ara"), "Plain file lyrics still offer a search for timed lyrics");
            string Record(long id, string? synced) => JsonSerializer.Serialize(new LyricsRecord { Id = id, TrackName = tracks[3].Title, ArtistName = tracks[3].Artist, AlbumName = tracks[3].Album, Duration = 180, PlainLyrics = "Online lyrics " + id, SyncedLyrics = synced });
            handler.Pending = null;
            handler.Response = Record(100, null);
            int before = handler.Requests;
            fetch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => fetch.IsEnabled && handler.Requests > before);
            window.UpdateLayout();
            Check(Field<LyricsDocument>(window, "lyricsDocument")?.Source == "Dosyadan" && plain.Text.StartsWith("Long plain lyrics 0") && Field<TextBlock>(window, "LyricsStatus").Text == "İnternette zamanlı söz bulunamadı. Dosyadaki sözler gösteriliyor." && fetch.IsVisible, "An untimed online result never replaces the file's own lyrics");
            handler.Response = Record(101, "[00:01] Online timed line\n[00:02] Second timed line");
            fetch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => fetch.IsEnabled && Field<LyricsDocument>(window, "lyricsDocument")?.RemoteId == 101);
            window.UpdateLayout();
            Check(Field<List<TextBlock>>(window, "lyricBlocks").First().Text == "Online timed line" && !plain.IsVisible && Equals(fetch.Content, "Yeniden ara"), "Timed online lyrics replace untimed file lyrics immediately");
            await Select(tracks[1]);
            await Select(tracks[3]);
            Check(Field<LyricsDocument>(window, "lyricsDocument")?.RemoteId == 101 && Field<List<TextBlock>>(window, "lyricBlocks").Count == 2, "Timed lyrics found online are reused over the file's untimed lyrics on the next visit");
            // Automatic search: test modes start with lyric services offline, so enable
            // it here against the mock handler only.
            Environment.SetEnvironmentVariable("FAEMYR_LYRICS_OFFLINE", null);
            Environment.SetEnvironmentVariable("LYRA_LYRICS_OFFLINE", null);
            Set(window, "lyricsAutoDelay", TimeSpan.FromMilliseconds(50));
            var status = Field<TextBlock>(window, "LyricsStatus");
            var service = Field<LyricsService>(window, "lyrics");
            HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            Track Variant(string title)
            { var t = tracks[2].Copy(); t.Title = title; return t; }
            var autoFound = Variant("Auto found");
            handler.Reply = _ => Json(JsonSerializer.Serialize(new LyricsRecord { Id = 200, TrackName = autoFound.Title, ArtistName = autoFound.Artist, AlbumName = autoFound.Album, Duration = 180, PlainLyrics = "Auto line", SyncedLyrics = "[00:01] Auto line\n[00:02] Auto second" }));
            int start = handler.Requests;
            await Select(autoFound);
            await Wait(() => Field<LyricsDocument>(window, "lyricsDocument")?.RemoteId == 200);
            window.UpdateLayout();
            Check(handler.Requests - start == 1 && Field<List<TextBlock>>(window, "lyricBlocks").First().Text == "Auto line" && service.WasAutoSearched(autoFound), "A track without lyrics is searched online automatically when it starts playing");
            await Select(tracks[1]);
            int afterFound = handler.Requests;
            await Select(autoFound);
            await Task.Delay(300);
            Check(handler.Requests == afterFound && Field<LyricsDocument>(window, "lyricsDocument")?.RemoteId == 200, "Automatically found lyrics are reused from the offline cache without another request");
            var autoMissing = Variant("Auto missing");
            handler.Reply = request => request.RequestUri!.Host == "lrclib.net" && request.RequestUri.AbsolutePath == "/api/search" ? Json("[]") : Json("{}", HttpStatusCode.NotFound);
            start = handler.Requests;
            await Select(autoMissing);
            await Wait(() => status.Text == "Dosyada söz yok; internette de eşleşen söz bulunamadı." && fetch.IsEnabled);
            window.UpdateLayout();
            int afterMissing = handler.Requests;
            Check(afterMissing - start == 3 && fetch.IsVisible && service.WasAutoSearched(autoMissing), "A track with no published lyrics shows the result and keeps the manual search button");
            await Select(tracks[1]);
            await Select(autoMissing);
            await Task.Delay(300);
            Check(handler.Requests == afterMissing && status.Text == "Dosyada söz yok. İnternette arayabilirsin.", "A track already searched once is not searched automatically again");
            Set(window, "lyricsAutoDelay", TimeSpan.FromMilliseconds(400));
            var skipped = Variant("Auto skipped");
            start = handler.Requests;
            Set(window, "now", skipped);
            Call(window, "ShowTrackDetails", skipped);
            await Task.Delay(100);
            Set(window, "now", tracks[1]);
            Call(window, "ShowTrackDetails", tracks[1]);
            await Task.Delay(700);
            Check(handler.Requests == start && !service.WasAutoSearched(skipped), "Skipping past a track within the short delay sends no request for it");
            Set(window, "lyricsAutoDelay", TimeSpan.FromMilliseconds(50));
            Field<LyricsPreferences>(window, "lyricsPreferences").AutoSearch = false;
            var disabled = Variant("Auto disabled");
            start = handler.Requests;
            await Select(disabled);
            await Task.Delay(300);
            Check(handler.Requests == start && !service.WasAutoSearched(disabled), "Turning automatic search off stops all automatic requests");
            Field<LyricsPreferences>(window, "lyricsPreferences").AutoSearch = true;
            Environment.SetEnvironmentVariable("FAEMYR_LYRICS_OFFLINE", "1");
            var offlineFlag = Variant("Auto offline flag");
            start = handler.Requests;
            await Select(offlineFlag);
            await Task.Delay(300);
            Check(handler.Requests == start, "The offline flag stops automatic lyric requests");
            Environment.SetEnvironmentVariable("FAEMYR_LYRICS_OFFLINE", null);
            // Run last: 5xx responses put both providers in a cooldown.
            var unreachable = Variant("Auto unreachable");
            handler.Reply = _ => Json("{}", HttpStatusCode.BadGateway);
            start = handler.Requests;
            await Select(unreachable);
            await Wait(() => handler.Requests >= start + 2 && fetch.IsEnabled && status.Text != "Dosyada söz yok. İnternette aranıyor…");
            Check(!service.WasAutoSearched(unreachable) && fetch.IsVisible, "A network failure leaves the track eligible for automatic search on a later play");
            Environment.SetEnvironmentVariable("FAEMYR_LYRICS_OFFLINE", "1");
            var audio = Field<AudioEngine>(window, "audio");
            Check(!audio.DeviceStarted && audio.OutputStartCount == 0, "All lyric transitions and searches are verified without opening any audio output");
        }
        finally { window?.Close(); File.WriteAllText(Path.Combine(directory, "fullscreen-lyrics-results.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true })); }
    }
}
