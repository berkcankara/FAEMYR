using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using NAudio.Wave;
namespace Faemyr;

// Offline: listening log, statistics, local radio and their pages. Never
// opens an audio device; radio queues are built without starting playback.
public static class ListeningStatsTests
{
    static T Field<T>(MainWindow owner, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
    static void Set(MainWindow owner, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(owner, value);
    static object? Call(MainWindow owner, string name, params object?[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, args);
    static async Task Wait(Func<bool> ready) { for (int i = 0; i < 1000; i++) { if (ready()) return; await Task.Delay(10); } throw new Exception("Listening statistics timeout"); }
    static Track Make(string path, string title, string artist, string album, string genre, int year, double seconds = 200, string? albumArtist = null) => new() { Path = path, Title = title, Artist = artist, AlbumArtist = albumArtist ?? artist, Album = album, Seconds = seconds, Codec = "flac", Bits = 16, SampleRate = 44100, Channels = 2, Fields = [new("Vorbis / GENRE", genre), new("Vorbis / DATE", year.ToString())] };
    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        { var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i); if (child is T match) yield return match; foreach (var nested in Descendants<T>(child)) yield return nested; }
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new List<object>();
        void Check(bool value, string name)
        { checks.Add(new { name, passed = value }); if (!value) throw new Exception(name); }
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        try
        {
            var now = DateTimeOffset.Now;
            // ---- Play log -----------------------------------------------------------
            string logDir = Path.Combine(directory, "log");
            Directory.CreateDirectory(logDir);
            var sample = Make(@"C:\Music\a.flac", "Song", "Artist", "Album", "Jazz", 1965);
            var e1 = PlayEvent.From(sample, now.AddDays(-1), 123.456, true);
            Check(e1.Seconds == 123.5 && e1.Counted && e1.Title == "Song" && e1.Album == "Album" && e1.Started.ToUnixTimeSeconds() == now.AddDays(-1).ToUnixTimeSeconds(), "A play event keeps time, rounded seconds, play flag and track names");
            var log = new PlayLog(logDir);
            log.Add(e1);
            log.Add(PlayEvent.From(sample, now, 10, false));
            Check(!File.Exists(log.FilePath) && log.PendingCount == 2, "Recording only buffers until the next save");
            log.Save();
            Check(File.ReadAllLines(log.FilePath).Length == 2 && log.PendingCount == 0, "Saving appends one JSON line per listen");
            File.AppendAllText(log.FilePath, "{\"t\":17000000,\"p\":\"C:\\\\cut");
            var log2 = new PlayLog(logDir);
            log2.Add(PlayEvent.From(sample, now, 5, false));
            log2.Save();
            var reread = new PlayLog(logDir).Events;
            Check(reread.Count == 3 && reread.All(e => e.Path == sample.Path), "A line cut off by a crash is skipped and later lines stay readable");
            Check(PlayLog.Parse("not json") == null && PlayLog.Parse("{\"t\":0,\"p\":\"x\"}") == null && PlayLog.Parse("{\"t\":5,\"p\":\"\"}") == null && PlayLog.Parse("{\"t\":5,\"p\":\"x\",\"s\":-1}") == null, "Malformed, undated, pathless and negative entries are rejected");
            var log3 = new PlayLog(logDir);
            _ = log3.Events;
            log3.Add(PlayEvent.From(sample, now, 7, true));
            Check(log3.Events.Count == 4, "Unsaved listens are visible to statistics at once");
            log3.Relocate(new Dictionary<string, string> { [@"c:\music\A.FLAC"] = @"D:\Moved\a.flac" });
            var moved = new PlayLog(logDir).Events;
            Check(moved.Count == 4 && moved.All(e => e.Path == @"D:\Moved\a.flac"), "Relinking a file moves its whole history, including unsaved listens, case-insensitively");

            // ---- Statistics ---------------------------------------------------------
            var lib = new List<Track>{
    Make(@"C:\M\1.flac","One","Above & Beyond","Group Therapy","Trance",2011),
    Make(@"C:\M\2.flac","Two","Above & Beyond feat. Zoë Johnston","Group Therapy","Trance",2011,albumArtist:"Above & Beyond"),
    Make(@"C:\M\3.flac","Three","Miles Davis","Kind of Blue","Jazz",1959),
    Make(@"C:\M\4.flac","Four","Never Played","Silent","Rock",1990)};
            var totals = new Dictionary<string, ListeningStats>(StringComparer.OrdinalIgnoreCase) { [lib[0].Path] = new() { PlayCount = 5, Seconds = 1000 }, [lib[1].Path] = new() { PlayCount = 3, Seconds = 600 }, [lib[2].Path] = new() { PlayCount = 6, Seconds = 1800 }, [lib[3].Path] = new() { PlayCount = 0, Seconds = 0 }, [@"C:\M\gone.flac"] = new() { PlayCount = 50, Seconds = 9000 } };
            var all = ListeningStatistics.Compute(lib, totals, [], new(StatsRange.AllTime), now);
            Check(all.Plays == 14 && Math.Abs(all.Seconds - 3400) < .01 && all.Tracks == 3 && all.Albums == 2, "All time sums plays, time, tracks and albums of library tracks only");
            Check(all.TopTracks.Select(t => t.Title).SequenceEqual(["Three", "One", "Two"]), "Tracks rank by play count");
            Check(all.TopAlbums[0].Title == "Group Therapy" && all.TopAlbums[0].Plays == 8 && all.TopAlbums[0].InLibrary, "Albums add up the plays of their tracks");
            Check(all.Artists == 2 && all.TopArtists[0].Name == "Above & Beyond" && all.TopArtists[0].Plays == 8 && !all.TopArtists.Any(a => a.Name.Contains("Zoë")), "Guest credits count toward the recording artist; compound names stay whole");
            var events = new List<PlayEvent>{
    PlayEvent.From(lib[2],now.AddDays(-2),300,true),PlayEvent.From(lib[2],now.AddDays(-3),250,true),PlayEvent.From(lib[0],now.AddDays(-40),200,true),
    PlayEvent.From(lib[0],now.AddDays(-1),20,false),
    PlayEvent.From(new Track{Path=@"C:\Old\x.flac",Title="Removed",Artist="Old Band",AlbumArtist="Old Band",Album="Gone Album"},now.AddDays(-5),180,true),
    PlayEvent.From(lib[1],new DateTimeOffset(now.Year-1,6,15,12,0,0,now.Offset),240,true)};
            var recent = ListeningStatistics.Compute(lib, totals, events, new(StatsRange.Last30Days), now);
            Check(recent.Plays == 3 && Math.Abs(recent.Seconds - 750) < .01 && recent.Months == null, "Last 30 days counts dated listens only, skips older ones and keeps unfinished listening time");
            Check(recent.TopTracks[0].Title == "Three" && recent.TopTracks[0].Plays == 2, "The 30-day ranking follows the log");
            var gone = recent.TopAlbums.Single(a => a.Title == "Gone Album");
            Check(!gone.InLibrary && gone.Sample == null && recent.TopTracks.Any(t => t.Title == "Removed" && t.Track == null), "Tracks that left the library keep their names in the log but are not playable");
            var year = ListeningStatistics.Compute(lib, totals, events, new(StatsRange.Year, now.Year - 1), now);
            Check(year.Plays == 1 && year.Months != null && Math.Abs(year.Months[5] - 240) < .01 && year.Months.Sum() == 240, "A year summary includes only that year and fills its month");
            Check(ListeningStatistics.Years(events, now).SequenceEqual([now.Year, now.Year - 1]), "Selectable years come from the log plus the current year, newest first");
            var none = ListeningStatistics.Compute(lib, totals, [], new(StatsRange.Last30Days), now);
            Check(none.Empty && none.LogStarted == null, "An empty log gives an empty period, never an error");

            // ---- Radio --------------------------------------------------------------
            var radioLib = new List<Track>();
            int n = 0;
            foreach (var (genre, start) in new[] { ("Jazz", 1958), ("Rock", 1991), ("Electronic", 2012) })
                for (int artist = 0; artist < 6; artist++)
                    for (int album = 0; album < 2; album++)
                        for (int track = 0; track < 5; track++)
                            radioLib.Add(Make($@"C:\R\{n++}.flac", $"{genre} {artist}-{album}-{track}", $"{genre} Artist {artist}", $"{genre} Album {artist}-{album}", genre, start + artist + album));
            var seed = radioLib[0];
            var noHistory = new Dictionary<string, RadioListening>();
            bool Present(Track _) => true;
            var picks = LocalRadio.Pick(radioLib, seed, seed, [], new HashSet<string>(), noHistory, 8, new Random(1), now, Present);
            Check(picks.Count == 8 && picks.All(t => t.Path != seed.Path) && picks.Select(t => t.Path).Distinct().Count() == 8, "Radio picks the requested number of distinct tracks, never the seed");
            Check(picks.Count(t => t.Title.StartsWith("Jazz")) >= 7, "Radio prefers the seed's genre and era: " + string.Join(", ", picks.Select(t => t.Title)));
            var sequence = new[] { seed }.Concat(picks).ToList();
            Check(Enumerable.Range(1, sequence.Count - 1).All(i => sequence.Skip(Math.Max(0, i - 3)).Take(Math.Min(3, i)).All(p => p.Artist != sequence[i].Artist)), "An artist does not return within three tracks");
            Check(Enumerable.Range(1, sequence.Count - 1).All(i => sequence.Skip(Math.Max(0, i - 8)).Take(Math.Min(8, i)).All(p => p.Album != sequence[i].Album)), "An album does not return within eight tracks while the genre has other albums");
            var again = LocalRadio.Pick(radioLib, seed, seed, [], new HashSet<string>(), noHistory, 8, new Random(1), now, Present);
            Check(again.Select(t => t.Path).SequenceEqual(picks.Select(t => t.Path)), "The same random seed gives the same picks (testable, no hidden state)");
            var excluded = picks.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var next = LocalRadio.Pick(radioLib, picks[^1], seed, sequence, excluded, noHistory, 8, new Random(2), now, Present);
            Check(next.All(t => !excluded.Contains(t.Path) && t.Path != seed.Path), "Refills skip queued and recently played tracks");
            var loved = radioLib.Where(t => t.Title.StartsWith("Jazz") && t.Artist != seed.Artist).ToList();
            var star = loved[7];
            var disliked = loved[12];
            var heardNow = loved[20];
            star.IsFavorite = true;
            star.Rating = 5;
            disliked.Rating = 1;
            var history = new Dictionary<string, RadioListening>(StringComparer.OrdinalIgnoreCase) { [star.Path] = new(25, now.AddDays(-3)), [heardNow.Path] = new(10, now.AddMinutes(-30)) };
            int starHits = 0, dislikedHits = 0, heardHits = 0;
            for (int run = 0; run < 60; run++)
            { var batch = LocalRadio.Pick(radioLib, seed, seed, [], new HashSet<string>(), history, 8, new Random(100 + run), now, Present); starHits += batch.Contains(star) ? 1 : 0; dislikedHits += batch.Contains(disliked) ? 1 : 0; heardHits += batch.Contains(heardNow) ? 1 : 0; }
            Check(starHits >= 40 && dislikedHits <= 3 && heardHits <= 3, $"History steers the radio: favorite {starHits}/60, one star {dislikedHits}/60, heard 30 min ago {heardHits}/60");
            star.IsFavorite = false;
            star.Rating = 0;
            disliked.Rating = 0;
            var bare = radioLib.Select(t => { var c = t.Copy(); c.Fields = []; return c; }).ToList();
            var barePicks = LocalRadio.Pick(bare, bare[0], bare[0], [], new HashSet<string>(), noHistory, 8, new Random(3), now, Present);
            Check(barePicks.Count == 8, "Tracks without genre or year tags still make a radio");
            var missing = radioLib.Where(t => t.Title.StartsWith("Jazz")).Take(40).Select(t => t.Path).ToHashSet();
            var available = LocalRadio.Pick(radioLib, seed, seed, [], new HashSet<string>(), noHistory, 8, new Random(4), now, t => !missing.Contains(t.Path));
            Check(available.Count == 8 && available.All(t => !missing.Contains(t.Path)), "Files that are missing on disk are skipped");
            Check(LocalRadio.Pick([seed], seed, seed, [], new HashSet<string>(), noHistory, 8, new Random(5), now, Present).Count == 0, "A one-track library gives an empty radio instead of repeating the seed");
            var big = new List<Track>(20000);
            for (int i = 0; i < 20000; i++)
                big.Add(Make($@"C:\B\{i}.flac", $"T{i}", $"Artist {i % 900}", $"Album {i % 2000}", new[] { "Jazz", "Rock", "Pop", "Electronic", "Classical" }[i % 5], 1950 + i % 70));
            var watch = Stopwatch.StartNew();
            var bigPicks = LocalRadio.Pick(big, big[0], big[0], [], new HashSet<string>(), noHistory, 8, new Random(6), now, Present);
            watch.Stop();
            checks.Add(new { name = $"Radio pick on 20,000 tracks took {watch.ElapsedMilliseconds} ms (background thread)", passed = true, milliseconds = watch.ElapsedMilliseconds });
            Check(bigPicks.Count == 8 && watch.ElapsedMilliseconds < 3000, "A 20,000-track library is handled in under 3 s on a background thread");

            // ---- Window: recording, page, radio, backup ------------------------------
            string source = Path.Combine(directory, "silence.wav");
            var format = new WaveFormat(44100, 16, 2);
            using (var writer = new WaveFileWriter(source, format))
                writer.Write(new byte[format.AverageBytesPerSecond], 0, format.AverageBytesPerSecond);
            var rows = new List<Track>();
            var basis = await MetadataReader.Read(source, default);
            for (int i = 0; i < 24; i++)
            { var t = basis.Copy(); string genre = i < 12 ? "Jazz" : "Rock"; t.Path = source + "#" + i; t.SourcePath = source; t.Title = $"{genre} track {i}"; t.Artist = t.AlbumArtist = $"{genre} artist {i % 6}"; t.Album = $"{genre} album {i % 6}"; t.Seconds = 1; t.Fields = [new("Vorbis / GENRE", genre), new("Vorbis / DATE", (i < 12 ? 1960 : 1995).ToString())]; rows.Add(t); }
            using (var store = new LibraryStore())
                store.SaveMany(rows);
            PlayerJson.Write(Path.Combine(Paths.Data, "listening-history.json"), new Dictionary<string, ListeningStats> { [rows[3].Path] = new() { PlayCount = 4, Seconds = 4, LastPlayed = now.AddDays(-2) }, [rows[15].Path] = new() { PlayCount = 2, Seconds = 2, LastPlayed = now.AddDays(-2) } });
            File.WriteAllText(Path.Combine(Paths.Data, "listening-log.jsonl"), JsonSerializer.Serialize(PlayEvent.From(rows[3], now.AddDays(-2), 1, true)) + "\n" + JsonSerializer.Serialize(PlayEvent.From(rows[15], new DateTimeOffset(now.Year - 1, 3, 3, 10, 0, 0, now.Offset), 1, true)) + "\n");
            Environment.SetEnvironmentVariable("FAEMYR_ARTIST_PHOTOS_OFFLINE", "1");
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1600, Height = 900 };
            window.Show();
            await Wait(() => Field<bool>(window, "libraryReady") && Field<bool>(window, "sessionReady"));
            var audio = Field<AudioEngine>(window, "audio");
            Set(window, "view", "stats");
            Call(window, "RefreshView");
            window.UpdateLayout();
            var statsScroll = Field<ScrollViewer>(window, "StatsScroll");
            var content = Field<StackPanel>(window, "StatsContent");
            var navStats = Field<Button>(window, "NavStats");
            Check(statsScroll.IsVisible && !Field<DataGrid>(window, "Tracks").IsVisible && Field<TextBlock>(window, "PageTitle").Text == "Dinleme istatistikleri", "The statistics page replaces the track list");
            Check(ReferenceEquals(navStats.Background, Application.Current.Resources["Accent"]), "The sidebar highlights Statistics");
            var texts = Descendants<TextBlock>(content).Select(t => t.Text).ToList();
            Check(texts.Contains("En çok dinlenen parçalar") && texts.Contains("Jazz track 3") && texts.Contains("6") && texts.Any(t => t.Contains("4 kez")), "All time shows totals and the most played track");
            var periods = Field<ComboBox>(window, "StatsPeriodChoice");
            Check(periods.Items.Count == 4 && periods.IsVisible, "Periods: all time, last 30 days and each logged year");
            periods.SelectedItem = periods.Items.OfType<StatsPeriod>().Single(p => p.Range == StatsRange.Year && p.Year == now.Year - 1);
            window.UpdateLayout();
            texts = Descendants<TextBlock>(content).Select(t => t.Text).ToList();
            Check(texts.Contains("Aylara göre dinleme") && texts.Contains("Rock track 15") && !texts.Contains("Jazz track 3"), "Choosing a year shows its months and only its listens");
            var bars = Descendants<Border>(content).Where(b => b.ToolTip is string tip && tip.Contains(" · ")).ToList();
            Check(bars.Count == 12 && bars.Count(b => b.ActualHeight > 3) == 1, "The month chart has twelve bars, one filled");
            var trackButtons = Descendants<Button>(content).ToList();
            Check(trackButtons.Count >= 3, "Track, album and artist rows are buttons");
            window.Width = 640;
            window.UpdateLayout();
            await Task.Delay(50);
            window.UpdateLayout();
            var lists = Descendants<System.Windows.Controls.Primitives.UniformGrid>(content).Last();
            Check(lists.Columns == 1, "Narrow windows stack the lists in one column");
            window.Width = 1600;
            window.UpdateLayout();
            L.Apply("en");
            Call(window, "RefreshView");
            window.UpdateLayout();
            texts = Descendants<TextBlock>(content).Select(t => t.Text).ToList();
            Check(Field<TextBlock>(window, "PageTitle").Text == "Listening statistics" && texts.Contains("Listening by month") && texts.Any(t => t.Contains("never sent anywhere")), "The page is translated to English");
            L.Apply("tr");
            Call(window, "RefreshView");

            // Recording a listen through the window's own path.
            Set(window, "listeningTrack", rows[5]);
            Set(window, "listened", 42.0);
            Set(window, "listenCounted", true);
            Set(window, "listenStarted", now.AddMinutes(-1));
            Call(window, "FinishListening");
            Call(window, "SaveListening");
            var saved = File.ReadAllLines(Path.Combine(Paths.Data, "listening-log.jsonl"));
            var last = PlayLog.Parse(saved[^1]);
            Check(saved.Length == 3 && last != null && last.Path == rows[5].Path && last.Counted && Math.Abs(last.Seconds - 42) < .01, "A finished listening session is appended to the log");
            Set(window, "listened", .4);
            Call(window, "FinishListening");
            Call(window, "SaveListening");
            Check(File.ReadAllLines(Path.Combine(Paths.Data, "listening-log.jsonl")).Length == 3, "Sessions under one second are not logged");
            var backup = DataBackup.Create("test");
            using (var zip = ZipFile.OpenRead(backup!))
                Check(zip.GetEntry("listening-log.jsonl") != null, "Backups include the listening log");

            // Radio queue without playback.
            var radioStart = await (Task<Track?>)Call(window, "BeginRadio", rows[0])!;
            var queue = Field<List<Track>>(window, "queue");
            Check(radioStart != null && radioStart.Path == rows[0].Path && queue.Count == 9 && queue[0].Path == rows[0].Path && Field<int>(window, "queueIndex") == 0, "Starting a radio queues the seed and eight similar tracks");
            Check(queue.Skip(1).Count(t => t.Title.StartsWith("Jazz")) >= 6, "The radio queue follows the seed's genre: " + string.Join(", ", queue.Skip(1).Select(t => t.Title)));
            Set(window, "view", "queue");
            Call(window, "RefreshView");
            window.UpdateLayout();
            Check(Field<TextBlock>(window, "SectionTitle").Text.StartsWith("Radyo · “Jazz track 0”") && Field<TextBlock>(window, "RadioButtonText").Text == "Radyoyu durdur", "The queue page shows that the radio is on");
            Check(((PlayerSession)Call(window, "CaptureSession")!).RadioSeed == rows[0].Path, "The session remembers the radio");
            Set(window, "queueIndex", queue.Count - 2);
            Set(window, "now", queue[^2]);
            int before = queue.Count;
            await (Task)Call(window, "MaintainRadio")!;
            Check(queue.Count > before && queue.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == queue.Count, "Near the end of the queue the radio adds more tracks, none twice");
            int afterRefill = queue.Count;
            await (Task)Call(window, "MaintainRadio")!;
            Check(queue.Count == afterRefill, "No refill while enough tracks are ahead");
            Field<Button>(window, "RadioButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Field<object?>(window, "radio") == null && queue.Count == afterRefill && Field<TextBlock>(window, "RadioButtonText").Text == "Radyo", "Stopping the radio keeps the queue");
            Call(window, "RestoreRadio", rows[2].Path);
            Check(Field<object?>(window, "radio") != null, "A saved radio is restored with the session");
            Call(window, "StopRadio");
            Check(!audio.DeviceStarted, "The test never opened an audio device");
        }
        finally { window?.Close(); L.Apply("tr"); File.WriteAllText(Path.Combine(directory, "listening-stats-results.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true })); }
    }
}
