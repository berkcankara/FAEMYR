using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
namespace Faemyr;
// Error log, backups, diagnostics and update checks. Isolated data; the network
// is replaced by a fake handler and no audio device is opened.
public static class MaintenanceTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static object? Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    sealed class FakeNetwork(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public readonly List<string> Requests = []; public readonly List<string> Agents = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Requests.Add(request.RequestUri!.ToString()); Agents.Add(request.Headers.UserAgent.ToString()); return Task.FromResult(respond(request.RequestUri!.ToString())); }
    }
    static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    static string Release(string tag, bool prerelease = false) => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        draft = false,
        prerelease,
        html_url = $"https://github.com/{UpdateChecker.Repository}/releases/tag/{tag}",
        assets = new object[]{
  new{name=$"Faemyr-{tag.TrimStart('v')}-Windows-x64-Setup.exe",size=4,browser_download_url=$"https://github.com/{UpdateChecker.Repository}/releases/download/{tag}/Faemyr-{tag.TrimStart('v')}-Windows-x64-Setup.exe"},
  new{name="SHA256SUMS.txt",size=100,browser_download_url=$"https://github.com/{UpdateChecker.Repository}/releases/download/{tag}/SHA256SUMS.txt"},
  new{name=UpdateSignature.FileName,size=200,browser_download_url=$"https://github.com/{UpdateChecker.Repository}/releases/download/{tag}/{UpdateSignature.FileName}"},
  new{name="evil-Windows-x64-Setup.exe",size=4,browser_download_url="https://example.com/evil-Windows-x64-Setup.exe"}}
    });
    // A macOS release in the same repository: no Windows setup.
    static string MacRelease(string tag, bool prerelease = false) => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        draft = false,
        prerelease,
        html_url = $"https://github.com/{UpdateChecker.Repository}/releases/tag/{tag}",
        assets = new object[]{
  new{name=$"Faemyr-{tag.TrimStart('v')}-macOS-arm64.zip",size=4,browser_download_url=$"https://github.com/{UpdateChecker.Repository}/releases/download/{tag}/Faemyr-{tag.TrimStart('v')}-macOS-arm64.zip"},
  new{name="SHA256SUMS.txt",size=100,browser_download_url=$"https://github.com/{UpdateChecker.Repository}/releases/download/{tag}/SHA256SUMS.txt"}}
    });
    // A Windows setup that only exists on a foreign host.
    static string ForeignRelease(string tag) => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        draft = false,
        prerelease = false,
        html_url = $"https://github.com/{UpdateChecker.Repository}/releases/tag/{tag}",
        assets = new object[]{
  new{name=$"Faemyr-{tag.TrimStart('v')}-Windows-x64-Setup.exe",size=4,browser_download_url=$"https://github.com.example.com/berkcankara/FAEMYR/Faemyr-{tag.TrimStart('v')}-Windows-x64-Setup.exe"}}
    });
    static string List(params string[] releases) => "[" + string.Join(",", releases) + "]";
    // A response body of unknown length: zeros without end, or a few bytes and then nothing.
    sealed class EndlessStream(bool stall) : Stream
    {
        public long Served;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Served; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (stall && Served > 0)
                await Task.Delay(Timeout.Infinite, ct);
            int count = stall ? 1 : buffer.Length;
            buffer.Span[..count].Fill((byte)'[');
            Served += count;
            return count;
        }
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        string data = Paths.Data;
        Directory.CreateDirectory(data);
        Check(AppBrand.Offline("UPDATE") && AppBrand.Offline("BACKUP"), "Test runs never check for updates or write daily backups on their own");
        // 1. Error log.
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), music = Path.Combine(directory, "Music Library");
        string redacted = ErrorLog.Redact($"at {profile}\\Music\\a.flac and {music}\\Album\\b.flac by {Environment.UserName}", [music]);
        Check(!redacted.Contains(profile, StringComparison.OrdinalIgnoreCase) && !redacted.Contains(music, StringComparison.OrdinalIgnoreCase) && redacted.Contains("%USERPROFILE%") && redacted.Contains("<music folder 1>\\….flac by") && !redacted.Contains("Album") && (Environment.UserName.Length < 3 || !redacted.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase)), "Logs hide the user profile, account name and music folders", new { redacted });
        var big = new string('x', 200 * 1024);
        for (int i = 0; i < 18; i++)
            ErrorLog.Write("Test", new InvalidOperationException(big));
        var logs = ErrorLog.Files().ToList();
        Check(logs.Count == ErrorLog.Keep && logs.All(f => new FileInfo(f).Length <= ErrorLog.MaxBytes + 300 * 1024), "The error log rotates and keeps at most three files of about 1 MB", new { files = logs.Select(Path.GetFileName), sizes = logs.Select(f => new FileInfo(f).Length) });
        // 2. Backups.
        string audioFile = Path.Combine(music, "Secret Album", "secret.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(audioFile)!);
        File.WriteAllText(audioFile, "fixture");
        var secret = new Track { Path = audioFile, Title = "Secret Title", Artist = "Secret Artist", AlbumArtist = "Secret Artist", Album = "Secret Album", Seconds = 60, SampleRate = 96000, Bits = 24, Channels = 2, Codec = "flac" };
        using (var db = new LibraryStore())
        { db.AddRoot(music); db.SaveMany([secret]); }
        File.WriteAllText(Path.Combine(data, "favorites.json"), "{\"original\":true}");
        File.WriteAllText(Path.Combine(data, "playlists.json"), "[]");
        Directory.CreateDirectory(Path.Combine(data, "covers"));
        File.WriteAllText(Path.Combine(data, "covers", "big.jpg"), "cover");
        // The app keeps the database open while backing up.
        string? first;
        using (var open = new LibraryStore())
        { first = DataBackup.Create("manual"); }
        var listed = DataBackup.List();
        bool dbValid = false;
        string[] entries = [];
        using (var zip = ZipFile.OpenRead(first!))
        {
            entries = zip.Entries.Select(e => e.FullName).ToArray();
            string copy = Path.Combine(directory, "restored-check.db");
            zip.GetEntry("library.db")!.ExtractToFile(copy, true);
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + copy + ";Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            using var reader = command.ExecuteReader();
            dbValid = reader.Read();
        }
        Check(first != null && listed.Count == 1 && listed[0].Version == AppBrand.Version && entries.Contains("library.db") && entries.Contains("favorites.json") && entries.Contains("manifest.json") && !entries.Any(e => e.Contains("cover")) && dbValid, "A backup holds a consistent copy of the open database and the personal files, not the caches", new { entries });
        Check(!DataBackup.Due(DateTimeOffset.Now) && DataBackup.Due(DateTimeOffset.Now.AddHours(21)), "A backup is due once a day");
        for (int i = 0; i < 9; i++)
        { DataBackup.Create("daily"); await Task.Delay(1100); }
        Check(DataBackup.List().Count == DataBackup.Keep, "Only the newest seven backups are kept", new { count = DataBackup.List().Count });
        // Restore: the chosen backup comes back and the current state is saved first.
        var chosen = DataBackup.List().Last();
        File.WriteAllText(Path.Combine(data, "favorites.json"), "{\"changed\":true}");
        DataBackup.ScheduleRestore(chosen.Path);
        bool pending = DataBackup.RestorePending;
        string? restored = DataBackup.ApplyPendingRestore();
        var after = DataBackup.List();
        string favorites = File.ReadAllText(Path.Combine(data, "favorites.json"));
        Check(pending && restored == chosen.Path && !DataBackup.RestorePending && favorites.Contains("original") && after.Any(b => b.Reason == "before-restore"), "Restoring brings the backup back and first saves the current state", new { pending, restored, chosen = chosen.Path, stillPending = DataBackup.RestorePending, favorites, after = after.Select(b => b.Reason) });
        using (var check = new LibraryStore())
            Check(check.Load().Any(t => t.Title == "Secret Title"), "The restored database opens with its tracks");
        // A crafted backup cannot write outside the data folder.
        string crafted = Path.Combine(directory, "crafted.zip");
        using (var zip = ZipFile.Open(crafted, ZipArchiveMode.Create))
        { void Add(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); } Add("manifest.json", "{}"); Add("../escape.json", "{}"); Add("sub/nested.json", "{}"); Add("settings.exe", "MZ"); Add("theme.json", "\"dark\""); }
        DataBackup.ScheduleRestore(crafted);
        DataBackup.ApplyPendingRestore();
        Check(!File.Exists(Path.Combine(Path.GetDirectoryName(data)!, "escape.json")) && !File.Exists(Path.Combine(data, "nested.json")) && !File.Exists(Path.Combine(data, "settings.exe")) && File.ReadAllText(Path.Combine(data, "theme.json")).Contains("dark"), "Restore only takes plain data files at the top level");
        // 3. Diagnostics.
        File.WriteAllText(Path.Combine(data, "scan-errors.txt"), audioFile + ": read error");
        string package = Path.Combine(directory, "diagnostics.zip");
        DiagnosticsPackage.Create(package, new([secret], [music], "Kaynak: 24 bit / 96 kHz → DAC", "DAC"));
        string all = "";
        string[] names;
        using (var zip = ZipFile.OpenRead(package))
        { names = zip.Entries.Select(e => e.FullName).ToArray(); foreach (var entry in zip.Entries) { using var r = new StreamReader(entry.Open()); all += r.ReadToEnd(); } }
        Check(names.Contains("system.txt") && names.Contains("audio.txt") && names.Contains("library.txt") && names.Any(n => n.StartsWith("logs/")) && !names.Any(n => n.Contains("library.db") || n.Contains("favorites") || n.Contains("playlists") || n.Contains("listening") || n.Contains("session") || n.Contains("queue")), "The diagnostics package holds reports, settings and logs only", new { names });
        int leak = all.IndexOf("Secret", StringComparison.OrdinalIgnoreCase);
        Check(leak < 0 && !all.Contains(music, StringComparison.OrdinalIgnoreCase) && !all.Contains(profile, StringComparison.OrdinalIgnoreCase) && all.Contains("flac: 1") && all.Contains("96 kHz") && all.Contains("<music folder 1>\\….flac"), "No track, album or folder names leave in the package; format statistics and file types do", new { leak = leak < 0 ? "" : all.Substring(Math.Max(0, leak - 80), Math.Min(160, all.Length - Math.Max(0, leak - 80))) });
        // 4. Updates.
        var current = UpdateChecker.Current;
        string newer = $"v{current.Major}.{current.Minor}.{current.Build + 1}", older = $"v{current.Major}.{current.Minor}.{Math.Max(0, current.Build - 1)}";
        byte[] setupBytes = [1, 2, 3, 4];
        string hash = Convert.ToHexString(SHA256.HashData(setupBytes)).ToLowerInvariant();
        string sums = $"{hash}  Faemyr-{newer.TrimStart('v')}-Windows-x64-Setup.exe\n{new string('0', 64)}  other.zip\n";
        string latest = Release(newer);
        bool corrupt = false;
        // Releases are signed with a throwaway key that only this run trusts.
        using var releaseKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        UpdateSignature.TrustedKeysOverride = [Convert.ToBase64String(releaseKey.ExportSubjectPublicKeyInfo())];
        string? signatureOverride = null;
        string Signature() => signatureOverride ?? UpdateSignature.Sign(newer, Encoding.UTF8.GetBytes(sums), releaseKey);
        var network = new FakeNetwork(url => url == UpdateChecker.ReleasesApi ? Json(latest.StartsWith("{\"tag_name\"") ? List(latest) : latest) : url.EndsWith(UpdateSignature.FileName) ? new(HttpStatusCode.OK) { Content = new StringContent(Signature()) } : url.EndsWith("SHA256SUMS.txt") ? new(HttpStatusCode.OK) { Content = new StringContent(sums) } : url.EndsWith("Setup.exe") ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(corrupt ? [9, 9, 9, 9] : setupBytes) } : new(HttpStatusCode.NotFound));
        UpdateChecker.HandlerFactory = () => network;
        var found = await UpdateChecker.CheckAsync();
        Check(found != null && found.Version > current && found.SetupUrl!.Contains("github.com/") && !found.SetupUrl.Contains("example.com"), "A newer release is found with its own GitHub setup", new { found?.Tag, found?.SetupUrl });
        Check(network.Agents.All(a => a == "Faemyr-update-check") && network.Requests.All(r => r == UpdateChecker.ReleasesApi), "The check sends a generic client name and asks only GitHub", new { network.Agents, network.Requests });
        latest = Release(older);
        Check(await UpdateChecker.CheckAsync() == null, "An older release is not offered");
        latest = Release($"v{current.ToString(3)}");
        Check(await UpdateChecker.CheckAsync() == null, "The same version is not offered");
        latest = Release(newer, prerelease: true);
        Check(await UpdateChecker.CheckAsync() == null, "Pre-releases are not offered");
        latest = List("{\"tag_name\":\"nightly\"}");
        Check(await UpdateChecker.CheckAsync() == null, "A release with an unrecognised tag is not offered");
        latest = "{\"message\":\"Not a list\"}";
        bool malformed = false;
        try
        { await UpdateChecker.CheckAsync(); }
        catch (InvalidDataException) { malformed = true; }
        Check(malformed, "A response that is not a release list is an error, not an update");
        // The repository also publishes macOS releases; only Windows setups count.
        string newest = $"v{current.Major}.{current.Minor}.{current.Build + 2}";
        latest = List(MacRelease(newest));
        Check(await UpdateChecker.CheckAsync() == null, "A newer macOS-only release is not offered on Windows");
        latest = List(MacRelease(newest), Release(newer));
        var mixed = await UpdateChecker.CheckAsync();
        Check(mixed != null && mixed.Tag == newer && mixed.SetupName!.EndsWith(UpdateChecker.SetupSuffix), "With a newer macOS release listed first, the newest Windows release is offered", new { mixed?.Tag, mixed?.SetupName });
        latest = List(Release(newer), Release(newest, prerelease: true), MacRelease(newest, prerelease: true));
        Check((await UpdateChecker.CheckAsync())?.Tag == newer, "Pre-releases beside a final release are skipped");
        latest = List(ForeignRelease(newest));
        Check(await UpdateChecker.CheckAsync() == null, "A setup only on a look-alike host is not offered");
        latest = List(Release(newest).Replace("/" + UpdateChecker.Repository + "/releases/download/", "/other/FAEMYR/releases/download/"));
        Check(await UpdateChecker.CheckAsync() == null, "A GitHub release asset from a different repository is not offered");
        latest = List(Release(newest).Replace("/download/" + newest + "/", "/download/" + newer + "/"));
        Check(await UpdateChecker.CheckAsync() == null, "An asset from a different tag is not offered");
        latest = List(Release(newest).Replace("Setup.exe\"}", "Setup.exe?redirect=1\"}"));
        Check(await UpdateChecker.CheckAsync() == null, "An asset URL with a query string is not offered");
        latest = List(Release(older), Release(newer), Release($"v{current.ToString(3)}"));
        Check((await UpdateChecker.CheckAsync())?.Tag == newer, "The newest Windows release is chosen whatever the list order");
        latest = Release(newer);
        var info = (await UpdateChecker.CheckAsync())!;
        string setup = await UpdateChecker.DownloadAsync(info);
        Check(File.Exists(setup) && File.ReadAllBytes(setup).SequenceEqual(setupBytes), "A setup matching SHA256SUMS.txt is downloaded", new { setup = Path.GetFileName(setup) });
        var requests = network.Requests.Count;
        bool crossAsset = false;
        try
        { await UpdateChecker.DownloadAsync(info with { SetupUrl = info.SetupUrl!.Replace(info.SetupName!, "another.exe") }); }
        catch (InvalidDataException) { crossAsset = true; }
        Check(crossAsset && network.Requests.Count == requests, "A mismatched asset URL is rejected before any download");
        string goodSums = sums;
        foreach (var (invalid, reason) in new[]{
   ($"{hash}  unlisted.zip\n","missing asset"),
   ($"00  {info.SetupName}\n","malformed digest"),
   ($"{hash}  {info.SetupName}\n{hash}  {info.SetupName!.ToUpperInvariant()}\n","duplicate case-insensitive name"),
   ($"{hash}  {info.SetupName}\n{new string('0',64)}  {info.SetupName}\n","conflicting digest"),
   ($"{hash}  {info.SetupName}\n{hash}  ../other.zip\n","malformed unrelated entry")})
        {
            sums = invalid;
            bool invalidManifest = false;
            try
            { await UpdateChecker.DownloadAsync(info); }
            catch (InvalidDataException) { invalidManifest = true; }
            Check(invalidManifest, "The checksum manifest rejects a " + reason);
        }
        sums = goodSums;
        corrupt = true;
        File.Delete(setup);
        bool rejected = false;
        try
        { await UpdateChecker.DownloadAsync(info); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && !File.Exists(setup) && !File.Exists(setup + ".part"), "A setup that does not match its checksum is rejected and deleted");
        corrupt = false;
        // The checksum list counts only with a valid signature from a trusted key, for this release.
        using var strangerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string forged = $"{Convert.ToHexString(SHA256.HashData([9, 9, 9, 9])).ToLowerInvariant()}  {info.SetupName}\n";
        foreach (var (label, serve, list) in new (string, Func<string>, string)[]{
   ("a checksum list changed after signing",()=>UpdateSignature.Sign(newer,Encoding.UTF8.GetBytes(goodSums),releaseKey),forged),
   ("a signature made for another release",()=>UpdateSignature.Sign(newest,Encoding.UTF8.GetBytes(goodSums),releaseKey),goodSums),
   ("another release's signature relabelled for this one",()=>UpdateSignature.Sign(newest,Encoding.UTF8.GetBytes(goodSums),releaseKey).Replace("tag "+newest,"tag "+newer),goodSums),
   ("a signature by an unknown key",()=>UpdateSignature.Sign(newer,Encoding.UTF8.GetBytes(goodSums),strangerKey),goodSums),
   ("a malformed signature file",()=>"faemyr-update-signature-v1\nkey 0\ntag "+newer+"\nsig !!\n",goodSums)})
        {
            sums = list;
            signatureOverride = serve();
            corrupt = list == forged;
            bool refused = false;
            string? downloaded = null;
            try
            { downloaded = await UpdateChecker.DownloadAsync(info); }
            catch (InvalidDataException) { refused = true; }
            Check(refused && downloaded == null, "An update with " + label + " is refused before anything is kept");
        }
        sums = goodSums;
        signatureOverride = null;
        corrupt = false;
        bool unsigned = false;
        try
        { await UpdateChecker.DownloadAsync(info with { SignatureUrl = null }); }
        catch (InvalidDataException) { unsigned = true; }
        Check(unsigned && AppUpdater.For(info with { SignatureUrl = null }, Path.Combine(directory, "setup-copy")) == AppUpdater.Method.Page, "A release without a signature is only offered as its download page");
        Check(File.Exists(await UpdateChecker.DownloadAsync(info)), "The signed release still downloads after the refusals");
        // The shipped key list: valid P-256 keys, and nothing else is trusted.
        var published = (string[])typeof(UpdateSignature).GetField("Published", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        bool keysValid = published.Length > 0 && published.All(k => { using var key = ECDsa.Create(); key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(k), out _); return key.KeySize == 256; });
        UpdateSignature.TrustedKeysOverride = null;
        bool foreignRefused = false;
        try
        { UpdateSignature.Verify(newer, Encoding.UTF8.GetBytes(goodSums), Encoding.ASCII.GetBytes(UpdateSignature.Sign(newer, Encoding.UTF8.GetBytes(goodSums), releaseKey))); }
        catch (InvalidDataException) { foreignRefused = true; }
        Check(keysValid && foreignRefused, "The shipped release keys are P-256 and a test key is not trusted by a real build", new { keys = published.Select(k => UpdateSignature.KeyId(Convert.FromBase64String(k))) });
        // The packager's question to the packaged build answers with this build's keys.
        string sumsFile = Path.Combine(directory, "verify-SHA256SUMS.txt"), signatureFile = sumsFile + ".sig";
        File.WriteAllText(sumsFile, goodSums);
        File.WriteAllText(signatureFile, UpdateSignature.Sign(newer, Encoding.UTF8.GetBytes(goodSums), releaseKey));
        int untrustedAnswer = UpdateSignature.VerifyFiles(sumsFile, signatureFile, newer);
        UpdateSignature.TrustedKeysOverride = [Convert.ToBase64String(releaseKey.ExportSubjectPublicKeyInfo())];
        int trustedAnswer = UpdateSignature.VerifyFiles(sumsFile, signatureFile, newer);
        int otherTagAnswer = UpdateSignature.VerifyFiles(sumsFile, signatureFile, newest);
        int missingAnswer = UpdateSignature.VerifyFiles(sumsFile + ".missing", signatureFile, newer);
        UpdateSignature.TrustedKeysOverride = null;
        Check(untrustedAnswer == 1 && trustedAnswer == 0 && otherTagAnswer == 1 && missingAnswer == 1, "Asked by the packager, a build accepts only a signature its own keys verify for that release", new { untrustedAnswer, trustedAnswer, otherTagAnswer, missingAnswer });
        var failing = new FakeNetwork(_ => throw new HttpRequestException("offline"));
        UpdateChecker.HandlerFactory = () => failing;
        bool offline = false;
        try
        { await UpdateChecker.CheckAsync(); }
        catch (HttpRequestException) { offline = true; }
        Check(offline, "Being offline surfaces as an error to show, never a crash");
        // A release list with no declared length is cut off at the limit while it
        // arrives, and a body that stops arriving runs into the check's deadline.
        var endless = new EndlessStream(stall: false);
        UpdateChecker.HandlerFactory = () => new FakeNetwork(_ => new(HttpStatusCode.OK) { Content = new StreamContent(endless) });
        bool tooLarge = false;
        try
        { await UpdateChecker.CheckAsync(); }
        catch (InvalidDataException) { tooLarge = true; }
        Check(tooLarge && endless.Served <= UpdateChecker.MaxReleaseListBytes + 64 * 1024, "An endless release list without a length is stopped at the limit while it downloads", new { endless.Served });
        var stalled = new EndlessStream(stall: true);
        UpdateChecker.HandlerFactory = () => new FakeNetwork(_ => new(HttpStatusCode.OK) { Content = new StreamContent(stalled) });
        UpdateChecker.CheckTimeout = TimeSpan.FromSeconds(1);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool timedOut = false;
        try
        { await UpdateChecker.CheckAsync(); }
        catch (HttpRequestException) { timedOut = true; }
        finally { UpdateChecker.CheckTimeout = TimeSpan.FromSeconds(15); }
        Check(timedOut && clock.Elapsed < TimeSpan.FromSeconds(10), "A release list that stops arriving ends with an error at the deadline", new { seconds = clock.Elapsed.TotalSeconds });
        // 5. Window: the badge and the settings section.
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        try
        {
            UpdateChecker.HandlerFactory = () => network;
            latest = Release(newer);
            corrupt = false;
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1200, Height = 800 };
            window.Show();
            for (int i = 0; i < 400 && !Field<bool>(window, "libraryReady"); i++)
                await Task.Delay(10);
            var badge = Field<Button?>(window, "updateBadge");
            Check(badge != null && badge.Visibility == Visibility.Collapsed, "No badge before a check");
            string line = await (Task<string>)Call(window, "CheckForUpdate", true)!;
            window.UpdateLayout();
            string badgeText = string.Concat(FindAll<TextBlock>(badge!).Select(t => t.Text)), badgeName = System.Windows.Automation.AutomationProperties.GetName(badge!), badgeTip = badge!.ToolTip as string ?? "";
            Check(badge!.IsVisible && badgeText.Contains("Güncelleme mevcut") && !badgeText.Contains(newer.TrimStart('v')) && badgeName.Contains(newer.TrimStart('v')) && badgeTip.Contains(newer.TrimStart('v')) && line.Contains(newer.TrimStart('v')), "A found update shows an \"Update available\" badge at the top, with the version in its tooltip", new { line, badgeText, badgeName, badgeTip });
            Check(badge.ActualHeight >= 22 && badge.ActualHeight <= 32, "The badge fits the title bar", new { badge.ActualHeight });
            if (badge.Parent is FrameworkElement bar && bar.ActualWidth > 0)
            {
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(bar.ActualWidth * 2), (int)Math.Ceiling(bar.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                var visual = new System.Windows.Media.DrawingVisual();
                using (var dc = visual.RenderOpen())
                { var rect = new Rect(0, 0, bar.ActualWidth, bar.ActualHeight); dc.DrawRectangle(window.TryFindResource("Surface") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Black, null, rect); dc.DrawRectangle(new System.Windows.Media.VisualBrush(bar), null, rect); }
                bitmap.Render(visual);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(directory, "update-badge.png"));
                png.Save(file);
            }
            Check(UpdatePreferences.Load().LastCheck > DateTimeOffset.Now.AddMinutes(-1), "The time of the check is remembered");
            Call(window, "OpenSettings", "maintenance");
            var dialog = Field<Window?>(window, "settingsWindow");
            await Task.Delay(200);
            bool hasSection = dialog != null && FindAll<Button>(dialog).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "SettingsNav_maintenance");
            var texts = dialog == null ? [] : FindAll<Button>(dialog).Select(b => b.Content as string).Where(t => t != null).ToList();
            Check(hasSection && texts.Any(t => t!.Contains(L.T("Şimdi kontrol et"))) && texts.Any(t => t!.Contains(L.T("Şimdi yedekle"))) && texts.Any(t => t!.Contains(L.T("Tanılama paketini kaydet…"))), "Settings has a maintenance section with update, backup and diagnostics actions", new { texts });
            Check(texts.Any(t => t == L.T("Faemyr lisansı")) && texts.Any(t => t == L.T("Üçüncü taraf bildirimleri")) && texts.Any(t => t == L.T("Lisans klasörünü aç")), "Settings links to the licence, third-party notices and licence folder", new { texts });
            string[] licenseFiles = [MainWindow.LicenseFile, MainWindow.NoticesFile, Path.Combine(MainWindow.LicensesFolder, "FFmpeg-LGPL-2.1.txt"), Path.Combine(MainWindow.LicensesFolder, "TagLibSharp-LGPL-2.1.txt"), Path.Combine(MainWindow.LicensesFolder, "SQLitePCLRaw-LICENSE.txt")];
            Check(licenseFiles.All(File.Exists), "The licence, notices and licence texts are part of the build", new { missing = licenseFiles.Where(f => !File.Exists(f)).Select(Path.GetFileName) });
            dialog?.Close();
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Maintenance tests never open audio output");
        }
        finally { window?.Close(); UpdateChecker.HandlerFactory = null; UpdateSignature.TrustedKeysOverride = null; }
        await File.WriteAllTextAsync(Path.Combine(directory, "maintenance-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Maintenance tests failed; see maintenance-results.json");
    }
    static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        { var node = stack.Pop(); if (node is T match) yield return match; foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) stack.Push(child); }
    }
}
