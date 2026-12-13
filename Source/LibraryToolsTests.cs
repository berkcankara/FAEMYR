using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
namespace Faemyr;

// Offline: tag editing (app-only and file writes with undo), browsing, M3U
// and per-album cover search. Music files are synthetic and created in the
// test directory; no audio device is opened and no network is used.
public static class LibraryToolsTests
{
    static T Field<T>(MainWindow owner, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
    static void Set(MainWindow owner, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(owner, value);
    static object? Call(MainWindow owner, string name, params object?[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, args);
    static T Prop<T>(MainWindow owner, string name) => (T)typeof(MainWindow).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
    static async Task Wait(Func<bool> ready, string what) { for (int i = 0; i < 3000; i++) { if (ready()) return; await Task.Delay(10); } throw new Exception("Timeout: " + what); }
    static IEnumerable<DependencyObject> Logical(DependencyObject root) { yield return root; foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) foreach (var item in Logical(child)) yield return item; }
    static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Logical(root).OfType<T>().First(e => AutomationProperties.GetAutomationId(e) == id);
    static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static Task<string> Tool(string name, params string[] args) => ProcessTool.Run(Paths.Tool(name), args);
    // Decoded PCM hash. The bundled FFmpeg has no md5 muxer, so decode to raw
    // samples in a scratch file outside the music folder and hash that.
    static async Task<string> PcmHash(string file)
    {
        string raw = Path.Combine(Path.GetTempPath(), "faemyr-pcm-" + Guid.NewGuid().ToString("N") + ".raw");
        try
        { await Tool("ffmpeg", "-v", "error", "-nostdin", "-y", "-i", file, "-map", "0:a:0", "-f", "s32le", raw); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(raw))); }
        finally { try { File.Delete(raw); } catch (IOException) { } }
    }
    static void WriteTone(string path, double seconds, double frequency)
    {
        var format = new WaveFormat(44100, 16, 2);
        using var writer = new WaveFileWriter(path, format);
        int frames = (int)(44100 * seconds);
        var buffer = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        { short sample = (short)(Math.Sin(2 * Math.PI * frequency * i / 44100) * 9000 + (i % 7) - 3); BitConverter.GetBytes(sample).CopyTo(buffer, i * 4); BitConverter.GetBytes((short)-sample).CopyTo(buffer, i * 4 + 2); }
        writer.Write(buffer, 0, buffer.Length);
    }
    // MPEG-1 Layer III, 128 kbps, 44.1 kHz, mono; all-zero side information decodes to silence.
    static void WriteMp3(string path, int frames) { using var file = File.Create(path); var frame = new byte[417]; frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0xC4; for (int i = 0; i < frames; i++) file.Write(frame); }
    static byte[] Png(Color color)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 64, 64));
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
    static void SetInitialTags(string path, string title, string artist, string album, string genre, uint year, string composer = "")
    {
        using var file = TagLib.File.Create(path);
        var type = Path.GetExtension(path).ToLowerInvariant() switch { ".flac" => TagLib.TagTypes.Xiph, ".mp3" => TagLib.TagTypes.Id3v2, ".m4a" => TagLib.TagTypes.Apple, _ => TagLib.TagTypes.Ape };
        file.GetTag(type, true);
        var tag = file.Tag;
        tag.Title = title;
        tag.Performers = [artist];
        tag.AlbumArtists = [artist];
        tag.Album = album;
        tag.Genres = [genre];
        tag.Year = year;
        tag.Track = 1;
        if (composer.Length > 0)
            tag.Composers = [composer];
        file.Save();
    }
    sealed class FakeCovers(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = []; public List<string> Agents { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Requests.Add(request.RequestUri!.ToString()); Agents.Add(request.Headers.UserAgent.ToString()); return Task.FromResult(respond(request.RequestUri!.ToString())); }
    }
    public static async Task Run(string directory)
    {
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        var checks = new List<object>();
        void Check(bool value, string name)
        { checks.Add(new { name, passed = value }); if (!value) throw new Exception(name); }
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        try
        {
            string music = Path.Combine(directory, "music");
            if (Directory.Exists(music))
                Directory.Delete(music, true);
            Directory.CreateDirectory(music);
            string wav = Path.Combine(music, "tone.source");
            WriteTone(wav, 1.5, 440);

            // ---- App-only values ----------------------------------------------------
            var sample = new Track { Path = @"C:\M\a.flac", Title = "Old", Artist = "A", AlbumArtist = "A", Album = "Old album", Fields = [new("Vorbis / GENRE", "Rock"), new("Vorbis / DATE", "1999-04-02"), new("Kapsayıcı / date", "1999"), new("Vorbis / COMPOSER", "Someone"), new("Vorbis / ORIGINALDATE", "1970")] };
            TagFields.Apply(sample, new TagValues { Title = "New", Album = "New album", Genre = "Ambient; Drone", Year = "2004", Composer = "Bach / Händel" });
            Check(sample.Title == "New" && sample.Album == "New album" && sample.Artist == "A", "App-only values replace title and album and leave other values");
            Check(AlbumSorting.Year([sample]) == 2004 && TagFields.Genres(sample).SequenceEqual(["Ambient", "Drone"]) && TagFields.Composers(sample).SequenceEqual(["Bach", "Händel"]), "Year, genre and composer readers see app-only values");
            Check(!sample.Fields.Any(f => f.Value == "Rock" || f.Value == "Someone" || f.Key == "Kapsayıcı / date") && sample.Fields.Any(f => f.Key == "Vorbis / ORIGINALDATE"), "Replaced fields are removed; unrelated fields stay");
            Check(sample.Fields.Single(f => f.Key == TagFields.Marker).Value == "TITLE, ALBUM, GENRE, DATE, COMPOSER", "The details panel marks which values exist only in Faemyr");
            TagFields.Apply(sample, new TagValues { Genre = "" });
            Check(TagFields.Genres(sample).Length == 0, "An empty app-only genre clears the genre");
            Check(TagValues.ValidYear("1997") && TagValues.ValidYear("") && !TagValues.ValidYear("97") && !TagValues.ValidYear("0999") && !TagValues.ValidYear("12345"), "Years must be four digits or empty");
            var merged = new TagValues { Title = "T", Genre = "G" }.Merge(new TagValues { Genre = "H", Year = "2001" });
            Check(merged.Title == "T" && merged.Genre == "H" && merged.Year == "2001" && merged.Without(new TagValues { Genre = "x" }).Genre == null, "Edits merge field by field and a file write clears the written fields");

            string storeDir = Path.Combine(directory, "store");
            if (Directory.Exists(storeDir))
                Directory.Delete(storeDir, true);
            var overrides = new TagOverrideStore(storeDir);
            overrides.Set(new Dictionary<string, TagValues?> { [@"C:\M\a.flac"] = new() { Album = "X" }, [@"C:\M\b.flac"] = new() { Title = "Y" } });
            overrides.Relocate(new Dictionary<string, string> { [@"C:\M\a.flac"] = @"D:\M\a.flac" });
            var reloaded = new TagOverrideStore(storeDir);
            Check(reloaded.Count == 2 && reloaded.Get(@"d:\m\A.FLAC")?.Album == "X" && !reloaded.Has(@"C:\M\a.flac"), "App-only values persist, ignore path case and follow relocated files");
            reloaded.Set(new Dictionary<string, TagValues?> { [@"C:\M\b.flac"] = null });
            Check(new TagOverrideStore(storeDir).Count == 1, "Removing a value rewrites the store");
            File.WriteAllText(Path.Combine(storeDir, "tag-overrides.json"), "{broken");
            var broken = new TagOverrideStore(storeDir);
            bool refused = false;
            try
            { broken.Set(new Dictionary<string, TagValues?> { ["x"] = new() { Title = "z" } }); }
            catch (InvalidDataException) { refused = true; }
            Check(broken.LoadError.Length > 0 && refused && File.ReadAllText(Path.Combine(storeDir, "tag-overrides.json")) == "{broken", "An unreadable store is never overwritten");

            var history = new TagHistory(storeDir);
            var first = new TagHistoryEntry { Summary = "one", Items = [new() { Path = "p1" }, new() { Path = "p2" }] };
            var second = new TagHistoryEntry { Summary = "two", Items = [new() { Path = "p2" }] };
            history.Add(first);
            history.Add(second);
            Check(history.UndoBlocker(first) != null && history.UndoBlocker(second) == null, "An older change waits until newer changes on the same track are undone");
            second.Undone = true;
            Check(history.UndoBlocker(first) == null && new TagHistory(storeDir).Entries.Count == 2, "After undoing the newer change the older one can be undone");

            // ---- File writes on synthetic FLAC, MP3, M4A and WavPack ----------------
            string flac = Path.Combine(music, "one.flac"), m4a = Path.Combine(music, "two.m4a"), wv = Path.Combine(music, "three.wv"), mp3 = Path.Combine(music, "four.mp3");
            string toneWav = Path.ChangeExtension(wav, ".wav");
            File.Copy(wav, toneWav, true);
            await Tool("ffmpeg", "-v", "error", "-nostdin", "-y", "-i", toneWav, "-c:a", "flac", flac);
            await Tool("ffmpeg", "-v", "error", "-nostdin", "-y", "-i", toneWav, "-c:a", "alac", m4a);
            await Tool("wavpack", "-q", "-y", toneWav, wv);
            WriteMp3(mp3, 40);
            File.Delete(toneWav);
            File.Delete(wav);
            SetInitialTags(flac, "Original FLAC", "Test Artist", "Test Album", "Jazz", 1999, "Bach");
            SetInitialTags(m4a, "Original M4A", "Test Artist", "Test Album", "jazz", 1999);
            SetInitialTags(wv, "Original WV", "Test Artist", "Test Album", "Rock", 1999);
            SetInitialTags(mp3, "Original MP3", "Test Artist", "Other Album", "Rock", 2005);
            var cover = Path.Combine(directory, "cover.png");
            File.WriteAllBytes(cover, Png(Colors.OrangeRed));
            string backups = Path.Combine(directory, "backups");
            if (Directory.Exists(backups))
                Directory.Delete(backups, true);
            foreach (var file in new[] { flac, m4a, wv, mp3 })
            {
                string kind = Path.GetExtension(file).TrimStart('.').ToUpperInvariant();
                string originalHash = TagFileWriter.FileHash(file);
                string filePcm = await PcmHash(file);
                var change = new TagValues { Title = kind + " written", Artist = "New Artist", AlbumArtist = "New Artist", Album = "New Album", Genre = "Ambient", Year = "2011", Composer = "Pärt", Number = 7, Disc = 2, Cover = cover };
                var outcome = await TagFileWriter.Write(file, change, Path.Combine(backups, kind), 0, default);
                Check(outcome.Written && outcome.Item != null, kind + ": tags were written (" + outcome.Message + ")");
                using (var tagged = TagLib.File.Create(file))
                { var tag = tagged.Tag; Check(tag.Title == kind + " written" && tag.Album == "New Album" && tag.Performers.SequenceEqual(["New Artist"]) && tag.Genres.Contains("Ambient") && tag.Year == 2011 && tag.Composers.Contains("Pärt") && tag.Track == 7 && tag.Disc == 2 && tag.Pictures.Count(p => p.Type == TagLib.PictureType.FrontCover) == 1, kind + ": every field and one front cover read back"); }
                Check(await PcmHash(file) == filePcm, kind + ": decoded audio samples are identical after the write");
                Check(outcome.Item!.FullCopy == (kind == "M4A") && Directory.GetFiles(Path.Combine(backups, kind)).Sum(f => new FileInfo(f).Length) < (kind == "M4A" ? new FileInfo(file).Length * 2 : 64 * 1024), kind + ": the backup keeps only the tag regions (whole file for M4A)");
                var read = await MetadataReader.Read(file, default, Path.Combine(directory, "read-data"));
                Check(read.Title == kind + " written" && read.Album == "New Album" && read.Number == 7 && AlbumSorting.Year([read]) == 2011, kind + ": the library reader sees the new tags");
                Check(await TagFileWriter.Restore(outcome.Item, Path.Combine(backups, kind), default) == null && TagFileWriter.FileHash(file) == originalHash, kind + ": undo restores the original file byte for byte");
            }
            {
                string originalHash = TagFileWriter.FileHash(flac);
                var outcome = await TagFileWriter.Write(flac, new TagValues { Title = "Changed again" }, Path.Combine(backups, "again"), 0, default);
                SetInitialTags(flac, "Edited elsewhere", "Someone", "Else", "Pop", 1980);
                string elsewhere = TagFileWriter.FileHash(flac);
                Check(await TagFileWriter.Restore(outcome.Item!, Path.Combine(backups, "again"), default) is { Length: > 0 } && TagFileWriter.FileHash(flac) == elsewhere, "Undo refuses a file that changed after Faemyr's edit and leaves it as it is");
                SetInitialTags(flac, "Original FLAC", "Test Artist", "Test Album", "Jazz", 1999, "Bach");
                File.SetAttributes(flac, FileAttributes.ReadOnly);
                string readOnlyHash = TagFileWriter.FileHash(flac);
                var readOnly = await TagFileWriter.Write(flac, new TagValues { Title = "nope" }, Path.Combine(backups, "ro"), 0, default);
                File.SetAttributes(flac, FileAttributes.Normal);
                Check(!readOnly.Written && TagFileWriter.FileHash(flac) == readOnlyHash, "Read-only files are reported and left untouched");
                Check(Directory.GetFiles(music, "*.tmp", SearchOption.AllDirectories).Length == 0 && Directory.GetFiles(music, ".*", SearchOption.AllDirectories).Length == 0, "No temporary copies are left beside the music");
                Check(!TagFileWriter.Supports(new Track { Path = @"C:\M\a.cue#track=1", CueSheetPath = @"C:\M\a.cue", SourcePath = @"C:\M\a.flac" }) && !TagFileWriter.Supports(new Track { Path = @"C:\M\a.wav" }) && TagFileWriter.Supports(new Track { Path = @"C:\M\a.FLAC" }), "CUE tracks and other formats are never written");
                var region = TagFileWriter.AudioRegion(flac);
                Check(region is { Start: > 4 } && region.Value.End == new FileInfo(flac).Length && TagFileWriter.AudioRegion(m4a) == null, "FLAC audio frames are located after the metadata blocks");
            }

            // ---- Browsing and query filters -----------------------------------------
            var lib = new List<Track>
   {
    new(){Path=@"D:\Music\Jazz\a.flac",Album="A",AlbumArtist="X",Fields=[new("Vorbis / GENRE","Jazz"),new("Vorbis / DATE","1959"),new("Vorbis / COMPOSER","Davis")]},
    new(){Path=@"D:\Music\Jazz\b.flac",Album="A",AlbumArtist="X",Fields=[new("Vorbis / GENRE","jazz; Fusion"),new("Vorbis / DATE","1959")]},
    new(){Path=@"D:\Music\Rock\Live\c.flac",Album="B",AlbumArtist="Y",Fields=[new("Vorbis / GENRE","Rock")]},
    new(){Path=@"D:\Music2\d.flac",Album="C",AlbumArtist="Z"},
    new(){Path=@"E:\Loose\e.flac",Album="D",AlbumArtist="Z"}
   };
            var genres = LibraryBrowser.Genres(lib);
            Check(genres.Select(g => g.Name).SequenceEqual(["Fusion", "Jazz", "Rock", "Tür bilgisi olmayanlar"]) && genres[1].Detail == "1 albüm · 2 parça", "Genres merge spelling variants and list untagged tracks last");
            var years = LibraryBrowser.Years(lib);
            Check(years[0].Name == "1959" && years[^1].Key == LibraryBrowser.Unknown && lib.Count(t => LibraryBrowser.Matches(t, "year", years[0].Key)) == 2, "Years are newest first with unknown years last");
            Check(LibraryBrowser.Composers(lib).First().Name == "Davis" && lib.Count(t => LibraryBrowser.Matches(t, "genre", "jazz")) == 2, "Composers and genre matching");
            var top = LibraryBrowser.TopFolders(lib, [@"D:\Music", @"D:\Music\Rock", @"D:\Music2"]);
            Check(top.SequenceEqual([@"D:\Music", @"D:\Music2", @"E:\"]), "Top folders are the library roots, nested roots stay inside their parent, other tracks fall under their drive");
            var children = LibraryBrowser.Folders(lib, @"D:\Music", [@"D:\Music"]);
            Check(children.Select(c => c.Name).SequenceEqual(["Jazz", "Rock"]) && !children[0].HasChildren && children[1].HasChildren && children[1].Detail == "1 albüm · 1 parça", "Folder drill-down lists direct subfolders with counts");
            Check(!LibraryBrowser.InFolder(lib[3], @"D:\Music") && LibraryBrowser.InFolder(lib[2], @"D:\Music\Rock"), "A folder does not match a sibling with the same prefix");
            int Query(string q) => lib.Count(TrackQuery.Compile(q, null, out _));
            Check(Query("genre:fusion") == 1 && Query("genre:jazz") == 2 && Query("composer:davis") == 1 && Query(@"folder:Live") == 1 && Query("-genre:rock") == 4, "genre:, composer: and folder: filters");

            // ---- M3U ------------------------------------------------------------------
            string lists = Path.Combine(directory, "lists");
            Directory.CreateDirectory(lists);
            var m3uTracks = new List<Track> { new() { Path = flac, Title = "One", Artist = "Ä", Seconds = 1.5 }, new() { Path = wv, Title = "Three", Artist = "B", Seconds = 1.5 }, new() { Path = @"D:\x.cue#track=1", CueSheetPath = @"D:\x.cue", SourcePath = @"D:\x.flac" } };
            var (written, skipped) = M3u.Write(m3uTracks, Path.Combine(lists, "relative.m3u8"), true);
            var text = File.ReadAllText(Path.Combine(lists, "relative.m3u8"));
            Check(written == 2 && skipped == 1 && text.StartsWith("#EXTM3U") && text.Contains(@"..\music\one.flac") && text.Contains("#EXTINF:2,Ä - One") && !text.Contains(@"D:\x"), "Relative export writes extended entries and leaves out CUE tracks");
            M3u.Write(m3uTracks, Path.Combine(lists, "absolute.m3u"), false);
            Check(File.ReadAllBytes(Path.Combine(lists, "absolute.m3u"))[0] == 0xEF && File.ReadAllText(Path.Combine(lists, "absolute.m3u")).Contains(flac), "Absolute .m3u export is marked UTF-8");
            var libraryForM3u = new List<Track> { new() { Path = flac }, new() { Path = wv }, new() { Path = mp3 } };
            var report = M3u.Read(Path.Combine(lists, "relative.m3u8"), libraryForM3u);
            Check(report.Matched.SequenceEqual([flac, wv]) && report.Unmatched.Count == 0 && report.Name == "relative", "Relative entries resolve against the playlist folder");
            string moved = $"#EXTM3U\r\nfile:///{mp3.Replace('\\', '/')}\r\nZ:\\Elsewhere\\music\\three.wv\r\nhttp://radio.example/stream\r\nmissing.flac\r\n{flac}\r\n{flac}\r\n";
            File.WriteAllText(Path.Combine(lists, "mixed.m3u8"), moved);
            report = M3u.Read(Path.Combine(lists, "mixed.m3u8"), libraryForM3u);
            Check(report.Matched.SequenceEqual([mp3, wv, flac]) && report.Unmatched.SequenceEqual(["http://radio.example/stream", "missing.flac"]) && report.Duplicates == 1, "file:// URLs, lists from another drive and duplicates are handled; streams and missing files are reported");
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            File.WriteAllBytes(Path.Combine(lists, "ansi.m3u"), Encoding.GetEncoding(1254).GetBytes("Şarkı.flac\r\n"));
            Check(M3u.Read(Path.Combine(lists, "ansi.m3u"), []).Unmatched.Single() == "Şarkı.flac", "A non-UTF-8 .m3u is read with the system code page");

            // ---- Cover search client -------------------------------------------------
            byte[] png = Png(Colors.SteelBlue);
            string rg = "8a7f4f2e-1d3a-4f6b-9e8c-2b5d7a1c9f00";
            var fake = new FakeCovers(url => url.Contains("musicbrainz.org") ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"release-groups":[{"id":"{{rg}}","title":"Kind of Blue","first-release-date":"1959-08-17","primary-type":"Album","artist-credit":[{"name":"Miles Davis","joinphrase":""}]},{"id":"not-a-guid","title":"x"}]}""") }
             : url.EndsWith("front-250") ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) } : url.EndsWith("front-1200") ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") });
            using (var client = new CoverArtClient(fake))
            {
                var found = await client.Search("Kind of \"Blue\"", "Miles Davis", default);
                Check(found.Count == 1 && found[0].Title == "Kind of Blue" && found[0].Year == "1959" && found[0].Artist == "Miles Davis", "MusicBrainz release groups are parsed; invalid ids are skipped");
                var query = Uri.UnescapeDataString(fake.Requests[0]);
                Check(query.Contains("releasegroup:\"Kind of \\\"Blue\\\"\"") && query.Contains("artist:\"Miles Davis\"") && query.StartsWith("https://musicbrainz.org/ws/2/release-group/"), "The search sends only the album and artist names, escaped");
                Check((await client.Image(rg, 250, default))!.SequenceEqual(png) && await client.Image(rg, 1200, default) == null, "Thumbnails download and a missing size returns nothing");
                bool rejected = false;
                try
                { await client.Image(rg, 500, default); }
                catch (IOException) { rejected = true; }
                Check(rejected, "A response that is not an image is rejected");
                Check(fake.Agents.All(a => a.StartsWith("Faemyr/") && !a.Contains('@')), "The user agent names only Faemyr");
            }
            using (var offline = new CoverArtClient())
            { bool blocked = false; try { await offline.Search("a", "b", default); } catch (IOException) { blocked = true; } Check(blocked && offline.Requests.Count == 0, "Test runs never reach the cover services"); }

            // ---- Window ---------------------------------------------------------------
            foreach (var f in new[] { flac, m4a, wv })
                SetInitialTags(f, "Original " + Path.GetExtension(f).TrimStart('.').ToUpperInvariant(), "Test Artist", "Test Album", f == wv ? "Rock" : "Jazz", 1999, f == flac ? "Bach" : "");
            File.Delete(mp3);
            using (var store = new LibraryStore())
            { foreach (var f in new[] { flac, m4a, wv }) store.Save(await MetadataReader.Read(f, default)); store.AddRoot(music); }
            var hashes = new[] { flac, m4a, wv }.ToDictionary(f => f, TagFileWriter.FileHash);
            bool FilesUntouched() => hashes.All(h => TagFileWriter.FileHash(h.Key) == h.Value);
            Environment.SetEnvironmentVariable("FAEMYR_ARTIST_PHOTOS_OFFLINE", "1");
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1500, Height = 900 };
            window.Show();
            await Wait(() => Field<bool>(window, "libraryReady") && Field<bool>(window, "sessionReady"), "window");
            var shown = new List<Window>();
            window.showTagEditor = w => { shown.Add(w); return null; };
            var library = Field<List<Track>>(window, "library");
            await Wait(() => library.Count == 3, "library");
            var tracksGrid = Field<DataGrid>(window, "Tracks");
            List<Track> Rows() => tracksGrid.Items.OfType<Track>().ToList();
            string AlbumOf(string path) => Field<List<Track>>(window, "library").Single(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).Album;

            // Browsing
            Call(window, "Browse_Click", null, new RoutedEventArgs());
            window.UpdateLayout();
            var entries = Field<ListBox>(window, "BrowseEntries");
            List<BrowseEntry> Entries() => entries.Items.OfType<BrowseEntry[]>().SelectMany(e => e).ToList();
            Check(Field<string>(window, "view") == "browse" && Field<Grid>(window, "BrowseScroll").IsVisible && !tracksGrid.IsVisible && Entries().Select(e => e.Name).SequenceEqual(["Jazz", "Rock"]) && ReferenceEquals(Field<Button>(window, "NavBrowse").Background, Application.Current.Resources["Accent"]), "Browse opens on genres and highlights its sidebar button");
            Call(window, "BrowseEntry_Click", new Button { Tag = Entries()[0] }, new RoutedEventArgs());
            window.UpdateLayout();
            Check(tracksGrid.IsVisible && Rows().Count == 2 && Field<TextBlock>(window, "PageTitle").Text == "Jazz" && Field<FrameworkElement>(window, "BrowseTools").IsVisible, "Choosing a genre lists its tracks with play and queue buttons");
            Call(window, "NavigateBack");
            window.UpdateLayout();
            Check(Field<string>(window, "browseValue") == "" && Entries().Count == 2, "Back returns to the genre list");
            Call(window, "BrowseTab_Click", Field<Button>(window, "BrowseComposerTab"), new RoutedEventArgs());
            window.UpdateLayout();
            Check(Entries().Select(e => e.Name).SequenceEqual(["Bach", "Besteci bilgisi olmayanlar"]), "The composer tab lists composers");
            Call(window, "BrowseTab_Click", Field<Button>(window, "BrowseYearTab"), new RoutedEventArgs());
            window.UpdateLayout();
            Check(Entries().Single().Name == "1999", "The year tab lists years");
            Call(window, "BrowseTab_Click", Field<Button>(window, "BrowseFolderTab"), new RoutedEventArgs());
            window.UpdateLayout();
            Check(Entries().Single().Key.Equals(music, StringComparison.OrdinalIgnoreCase) && !Entries().Single().HasChildren, "The folder tab starts at the library folder");
            Call(window, "BrowseEntry_Click", new Button { Tag = Entries()[0] }, new RoutedEventArgs());
            window.UpdateLayout();
            Check(Rows().Count == 3, "A folder without subfolders shows its tracks");
            int queued = Field<List<Track>>(window, "queue").Count;
            Call(window, "BrowseEnqueue_Click", null, new RoutedEventArgs());
            Check(Field<List<Track>>(window, "queue").Count == queued + 3, "A browsed folder can be queued");

            // App-only edit (the default)
            var albumKey = library.First().AlbumKey;
            var favorites = Field<FavoriteStore>(window, "favorites");
            favorites.SetAlbumFavorite(albumKey, true);
            Call(window, "EditTags", library.ToList());
            var editor = shown.Last();
            var toggle = ById<CheckBox>(editor, "TagWriteFiles");
            var save = ById<Button>(editor, "TagSave");
            Check(toggle.IsChecked == false && !toggle.IsEnabled && save.Content as string == "Faemyr'de kaydet" && Logical(editor).OfType<TextBlock>().Any(t => t.Text == "YALNIZCA FAEMYR'DE"), "By default the editor can only change tags inside Faemyr and says so");
            Check(Logical(editor).OfType<TextBlock>().Any(t => t.Text.Contains("Seçili parçalarda farklı değerler var")), "Fields with different values are marked");
            ById<TextBox>(editor, "TagALBUM").Text = "Renamed Album";
            ById<TextBox>(editor, "TagGENRE").Text = "Ambient";
            Click(save);
            await Wait(() => !Field<bool>(window, "tagWorkBusy"), "app save");
            library = Field<List<Track>>(window, "library");
            Check(library.All(t => t.Album == "Renamed Album" && TagFields.Genres(t).SequenceEqual(["Ambient"]) && t.Fields.Any(f => f.Key == TagFields.Marker)) && FilesUntouched(), "The app-only edit changes the library and no music file");
            var newKey = library.First().AlbumKey;
            Check(favorites.IsAlbumFavorite(newKey) && !favorites.IsAlbumFavorite(albumKey), "The album favorite follows the renamed album");
            Check(new TagOverrideStore(Paths.Data).Count == 3 && new TagHistory(Paths.Data).Entries.Last() is { Files: false } entry && entry.Items.Count == 3, "The edit is stored and recorded in the history");
            await (Task)Call(window, "ReloadTracks", new[] { flac, m4a, wv }.AsEnumerable())!;
            Check(AlbumOf(flac) == "Renamed Album" && Field<List<Track>>(window, "library").Count == 3, "App-only values survive reading the files again");
            var tagHistory = Prop<TagHistory>(window, "TagEdits");
            await (Task)Call(window, "UndoTagEntry", tagHistory.Entries.Last())!;
            Check(AlbumOf(flac) == "Test Album" && AlbumOf(wv) == "Test Album" && Prop<TagOverrideStore>(window, "TagOverrides").Count == 0 && FilesUntouched() && favorites.IsAlbumFavorite(albumKey), "Undo restores the values read from the files and the album favorite");

            // Writing into the files needs the setting turned off and the switch turned on.
            new TagEditingPreferences { AppOnly = false }.Save(Paths.Data);
            string pcm = await PcmHash(flac);
            Call(window, "EditTags", new List<Track> { Field<List<Track>>(window, "library").Single(t => t.Path == flac) });
            editor = shown.Last();
            toggle = ById<CheckBox>(editor, "TagWriteFiles");
            save = ById<Button>(editor, "TagSave");
            Check(toggle.IsEnabled && toggle.IsChecked == false, "With the setting off the switch is available but still starts off");
            toggle.IsChecked = true;
            Check(save.Content as string == "Dosyalara yaz" && Logical(editor).OfType<TextBlock>().Any(t => t.Text == "DOSYALARA YAZILACAK"), "Turning the switch on is clearly shown before saving");
            ById<TextBox>(editor, "TagTITLE").Text = "Written Title";
            ById<TextBox>(editor, "TagDATE").Text = "97";
            Click(save);
            Check(ById<TextBlock>(editor, "TagEditorStatus").Text.Contains("dört haneli") && TagFileWriter.FileHash(flac) == hashes[flac], "An invalid year stops the save");
            ById<TextBox>(editor, "TagDATE").Text = "2001";
            Click(save);
            await Wait(() => !Field<bool>(window, "tagWorkBusy"), "file save");
            using (var tagged = TagLib.File.Create(flac))
                Check(tagged.Tag.Title == "Written Title" && tagged.Tag.Year == 2001, "The file now holds the new title and year");
            Check(await PcmHash(flac) == pcm && Field<List<Track>>(window, "library").Single(t => t.Path == flac).Title == "Written Title", "Audio samples are unchanged and the library shows the file's new title");
            var fileEntry = tagHistory.Entries.Last();
            Check(fileEntry.Files && Directory.Exists(tagHistory.BackupFolder(fileEntry)), "The file write is recorded with its backup");
            await (Task)Call(window, "UndoTagEntry", fileEntry)!;
            Check(TagFileWriter.FileHash(flac) == hashes[flac] && Field<List<Track>>(window, "library").Single(t => t.Path == flac).Title == "Original FLAC" && fileEntry.Undone, "Undo puts the original file back byte for byte");

            // Reset, cover and settings
            Call(window, "SaveAppTags", Field<List<Track>>(window, "library").Where(t => t.Path == wv).ToList(), new TagValues { Title = "Temporary" });
            Check(Field<List<Track>>(window, "library").Single(t => t.Path == wv).Title == "Temporary", "An app-only title is applied immediately");
            await (Task)Call(window, "ResetAppTags", new[] { wv }.AsEnumerable())!;
            Check(Field<List<Track>>(window, "library").Single(t => t.Path == wv).Title == "Original WV" && !Prop<TagOverrideStore>(window, "TagOverrides").Has(wv), "Resetting removes Faemyr's values and reads the file again");
            Check(tagHistory.UndoBlocker(tagHistory.Entries.Last()) == null && tagHistory.Entries.Last().Summary.StartsWith("Faemyr değişiklikleri sıfırlandı"), "A reset can itself be undone");
            var coverResult = ((string Message, bool Ok))Call(window, "ApplyAlbumCover", albumKey, png)!;
            var withCover = Field<List<Track>>(window, "library").Where(t => t.AlbumKey == albumKey).ToList();
            Check(coverResult.Ok && withCover.Count == 3 && withCover.All(t => t.Cover.StartsWith(Path.Combine(Paths.Data, "tag-covers")) && File.ReadAllBytes(t.Cover).SequenceEqual(png)) && FilesUntouched(), "A downloaded cover is used for the album inside Faemyr only");
            Call(window, "FindAlbumCover", albumKey);
            var coverWindow = shown.Last();
            Check(AutomationProperties.GetAutomationId(coverWindow) == "CoverSearch" && Logical(coverWindow).OfType<TextBlock>().Any(t => t.Text.Contains("yalnızca aşağıdaki albüm adı ve sanatçı adı MusicBrainz'e gönderilir")) && ById<TextBox>(coverWindow, "CoverAlbum").Text == "Test Album", "The cover search states what is sent and searches only after Ara is pressed");
            window.coverArtHandler = () => new FakeCovers(url => url.Contains("musicbrainz") ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"release-groups":[{"id":"{{rg}}","title":"Test Album"}]}""") } : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
            Call(window, "FindAlbumCover", albumKey);
            coverWindow = shown.Last();
            Click(ById<Button>(coverWindow, "CoverSearchButton"));
            await Wait(() => ById<WrapPanel>(coverWindow, "CoverResults").Children.Count == 1, "cover results");
            var result = (Button)ById<WrapPanel>(coverWindow, "CoverResults").Children[0];
            Click(result);
            Check(ById<Button>(coverWindow, "CoverUse").IsEnabled, "Choosing a result enables “Bu kapağı kullan”");
            coverWindow.Close();
            var settings = (FrameworkElement)Call(window, "BuildTagSettings")!;
            var appOnly = ById<CheckBox>(settings, "TagAppOnlySetting");
            Check(appOnly.IsChecked == false, "The setting shows the saved choice");
            appOnly.IsChecked = true;
            Check(TagEditingPreferences.Load(Paths.Data).AppOnly, "Turning the setting on is saved immediately");
            Check(new TagEditingPreferences().AppOnly && TagEditingPreferences.Load(Path.Combine(directory, "no-settings")).AppOnly, "App-only is the default");

            // M3U through the window
            string import = Path.Combine(lists, "import.m3u8");
            File.WriteAllText(import, $"#EXTM3U\r\n..\\music\\one.flac\r\n..\\music\\three.wv\r\nnot-here.flac\r\n");
            window.pickM3uFile = () => import;
            int before = Field<PlaylistStore>(window, "playlists").Items.Count;
            Call(window, "ImportM3u_Click", null, new RoutedEventArgs());
            var created = Field<PlaylistStore>(window, "playlists").Items.Last();
            Check(Field<PlaylistStore>(window, "playlists").Items.Count == before + 1 && created.Name == "import" && created.Tracks.SequenceEqual([flac, wv], StringComparer.OrdinalIgnoreCase) && Field<string>(window, "view") == "playlist", "Importing creates a playlist from the matched tracks");
            Check(window.lastM3uReport != null && ById<TextBox>(window.lastM3uReport, "M3uUnmatched").Text == "not-here.flac", "The unmatched lines are reported");
            string export = Path.Combine(lists, "export.m3u8");
            window.pickM3uTarget = () => export;
            window.ExportM3u(true);
            Check(File.ReadAllText(export).Contains(@"..\music\one.flac") && M3u.Read(export, Field<List<Track>>(window, "library")).Matched.Count == 2, "Exporting the playlist round-trips");

            // English
            L.Apply("en");
            Call(window, "EditTags", Field<List<Track>>(window, "library").Take(1).ToList());
            editor = shown.Last();
            Check(Logical(editor).OfType<TextBlock>().Any(t => t.Text == "ONLY IN FAEMYR") && ById<Button>(editor, "TagSave").Content as string == "Save in Faemyr", "The editor is translated to English");
            Call(window, "Browse_Click", null, new RoutedEventArgs());
            window.UpdateLayout();
            Check(Field<TextBlock>(window, "PageTitle").Text == "Browse" && Field<Button>(window, "BrowseGenreTab").Content as string == "Genres", "The browse page is translated to English");
            L.Apply("tr");
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "The test never opened an audio device");
        }
        finally { window?.Close(); L.Apply("tr"); File.WriteAllText(Path.Combine(directory, "library-tools-results.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true })); }
    }
}
