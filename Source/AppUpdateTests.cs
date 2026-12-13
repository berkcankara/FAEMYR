using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
namespace Faemyr;
// One-click updates, offline: the network is a fake, every folder is a temporary
// one under the test directory, no process is started and no audio is opened.
public static class AppUpdateTests
{
    sealed class FakeNetwork(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public readonly List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Requests.Add(request.RequestUri!.ToString()); return Task.FromResult(respond(request.RequestUri!.ToString())); }
    }
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static string Fingerprint(string folder) => string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f) + "=" + Hash(File.ReadAllBytes(f))).OrderBy(x => x, StringComparer.Ordinal));
    static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        string work = Path.Combine(directory, "work");
        if (Directory.Exists(work))
            Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        UpdateChecker.DownloadFolderOverride = Path.Combine(work, "downloads");
        var current = UpdateChecker.Current;
        string tag = "v" + current.ToString(3), next = $"v{current.Major}.{current.Minor}.{current.Build + 1}";
        string Url(string t, string name) => $"https://github.com/{UpdateChecker.Repository}/releases/download/{t}/{name}";
        string ReleaseJson(string t, bool zip) => JsonSerializer.Serialize(new
        {
            tag_name = t,
            draft = false,
            prerelease = false,
            html_url = $"https://github.com/{UpdateChecker.Repository}/releases/tag/{t}",
            assets = new List<object>{
   new{name=$"Faemyr-{t.TrimStart('v')}-Windows-x64-Setup.exe",size=4,browser_download_url=Url(t,$"Faemyr-{t.TrimStart('v')}-Windows-x64-Setup.exe")},
   new{name="SHA256SUMS.txt",size=100,browser_download_url=Url(t,"SHA256SUMS.txt")},
   new{name=UpdateSignature.FileName,size=200,browser_download_url=Url(t,UpdateSignature.FileName)}}.Concat(zip ? new object[] { new { name = $"Faemyr-{t.TrimStart('v')}-Windows-x64-Portable.zip", size = 4, browser_download_url = Url(t, $"Faemyr-{t.TrimStart('v')}-Windows-x64-Portable.zip") } } : Array.Empty<object>())
        });
        // A portable ZIP shaped like the real one: Faemyr/ with the program, here with
        // this build's own Faemyr.dll so its version is real.
        byte[] MakeZip(Action<ZipArchive>? extra = null)
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Update, true))
            {
                zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "Faemyr.dll"), "Faemyr/Faemyr.dll");
                using (var w = new StreamWriter(zip.CreateEntry("Faemyr/Faemyr.exe").Open()))
                    w.Write("new exe");
                using (var w = new StreamWriter(zip.CreateEntry("Faemyr/tools/ffmpeg.exe").Open()))
                    w.Write("new ffmpeg");
                using (var w = new StreamWriter(zip.CreateEntry("Faemyr/runtimes/win-x64/native.dll").Open()))
                    w.Write("new native");
                using (var w = new StreamWriter(zip.CreateEntry("Faemyr/new-library.dll").Open()))
                    w.Write("new library");
                extra?.Invoke(zip);
                var files = zip.Entries.Where(e => e.FullName.StartsWith("Faemyr/") && !e.FullName.EndsWith('/')).Select(entry =>
                {
                    using var stream = entry.Open();
                    using var contents = new MemoryStream();
                    stream.CopyTo(contents);
                    return new ManagedUpdateFile(entry.FullName[7..], contents.Length, Hash(contents.ToArray()));
                }).ToArray();
                using var manifest = zip.CreateEntry("Faemyr/" + UpdateFiles.ManifestName).Open();
                JsonSerializer.Serialize(manifest, new UpdateFileManifest(1, current.ToString(3), files));
            }
            return memory.ToArray();
        }
        byte[] zipBytes = MakeZip();
        string zipName = "";
        string releases = "";
        bool corrupt = false;
        string Sums() => $"{Hash([1, 2, 3, 4])}  Faemyr-{tag.TrimStart('v')}-Windows-x64-Setup.exe\n{Hash(zipBytes)}  {zipName}\n";
        // Signed with a throwaway key that only this run trusts.
        using var releaseKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        UpdateSignature.TrustedKeysOverride = [Convert.ToBase64String(releaseKey.ExportSubjectPublicKeyInfo())];
        var network = new FakeNetwork(url =>
         url == UpdateChecker.ReleasesApi ? new(HttpStatusCode.OK) { Content = new StringContent(releases, Encoding.UTF8, "application/json") } :
         url.EndsWith(UpdateSignature.FileName) ? new(HttpStatusCode.OK) { Content = new StringContent(UpdateSignature.Sign(tag, Encoding.UTF8.GetBytes(Sums()), releaseKey)) } :
         url.EndsWith("SHA256SUMS.txt") ? new(HttpStatusCode.OK) { Content = new StringContent(Sums()) } :
         url.EndsWith("Portable.zip") ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(corrupt ? [7, 7, 7] : zipBytes) } :
         url.EndsWith("Setup.exe") ? new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) } : new(HttpStatusCode.NotFound));
        UpdateChecker.HandlerFactory = () => network;
        MainWindow? window = null;
        try
        {
            // 1. The release's portable ZIP is recorded beside the setup.
            releases = "[" + ReleaseJson(next, true) + "]";
            var found = (await UpdateChecker.CheckAsync())!;
            Check(found.PortableName == $"Faemyr-{next.TrimStart('v')}-Windows-x64-Portable.zip" && found.PortableUrl!.StartsWith("https://github.com/"), "The portable ZIP of a release is found with the setup", new { found.PortableName });
            releases = "[" + ReleaseJson(next, false) + "]";
            var setupOnly = (await UpdateChecker.CheckAsync())!;
            // 2. Which way this copy updates.
            string setupFolder = Path.Combine(work, "installed");
            Write(Path.Combine(setupFolder, "unins000.exe"), "x");
            Write(Path.Combine(setupFolder, "Faemyr.exe"), "x");
            string portableFolder = Path.Combine(work, "portable");
            Write(Path.Combine(portableFolder, "Faemyr.exe"), "x");
            Check(AppUpdater.For(found, setupFolder) == AppUpdater.Method.Setup, "A copy installed with the setup updates with the setup");
            Check(AppUpdater.For(found, portableFolder) == AppUpdater.Method.Portable, "A portable copy updates from the portable ZIP");
            Check(AppUpdater.For(setupOnly, portableFolder) == AppUpdater.Method.Page, "A portable copy opens the download page when the release has no ZIP");
            Check(AppUpdater.For(found, Path.Combine(work, "missing-folder")) == AppUpdater.Method.Page, "A folder Faemyr cannot write to opens the download page");
            Check(AppUpdater.For(found with { SumsUrl = null }, setupFolder) == AppUpdater.Method.Page, "Without checksums nothing is downloaded");
            Check(AppUpdater.For(found with { SignatureUrl = null }, setupFolder) == AppUpdater.Method.Page && AppUpdater.For(found with { SignatureUrl = null }, portableFolder) == AppUpdater.Method.Page, "Without a release signature nothing is installed in place");
            var setupStart = AppUpdater.SetupStart(Path.Combine(work, "Faemyr-Setup.exe"));
            Check(new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", "/RELAUNCH" }.All(a => setupStart.Arguments.Split(' ').Contains(a)) && !setupStart.Arguments.Contains("VERYSILENT"), "The setup runs without its wizard, shows its progress and reopens Faemyr", new { setupStart.Arguments });
            // 3. Download, check and unpack the ZIP.
            releases = "[" + ReleaseJson(tag, true) + "]";
            var same = new UpdateInfo(current, tag, "https://github.com/", Url(tag, "s.exe"), "s.exe", 4, Url(tag, "SHA256SUMS.txt")) { PortableUrl = Url(tag, $"Faemyr-{tag.TrimStart('v')}-Windows-x64-Portable.zip"), PortableName = $"Faemyr-{tag.TrimStart('v')}-Windows-x64-Portable.zip", SignatureUrl = Url(tag, UpdateSignature.FileName) };
            zipName = same.PortableName!;
            string zip = await UpdateChecker.DownloadPortableAsync(same);
            Check(File.Exists(zip) && Hash(File.ReadAllBytes(zip)) == Hash(zipBytes), "A portable ZIP matching SHA256SUMS.txt is downloaded");
            string unpacked = AppUpdater.Unpack(zip, current);
            Check(File.Exists(Path.Combine(unpacked, "Faemyr.exe")) && File.Exists(Path.Combine(unpacked, "tools", "ffmpeg.exe")) && unpacked.StartsWith(UpdateChecker.DownloadFolder), "The ZIP is unpacked into the temporary update folder", new { unpacked });
            bool wrongVersion = false;
            try
            { AppUpdater.Unpack(zip, new Version(current.Major, current.Minor, current.Build + 5)); }
            catch (InvalidDataException) { wrongVersion = true; }
            Check(wrongVersion, "A ZIP holding a different version than the release is refused");
            corrupt = true;
            File.Delete(zip);
            bool rejected = false;
            try
            { await UpdateChecker.DownloadPortableAsync(same); }
            catch (InvalidDataException) { rejected = true; }
            corrupt = false;
            Check(rejected && !File.Exists(zip) && !File.Exists(zip + ".part"), "A ZIP that does not match its checksum is rejected and deleted");
            foreach (var (label, bad) in new (string, Action<ZipArchive>)[] { ("a path outside its folder", z => { using var w = new StreamWriter(z.CreateEntry("../escape.txt").Open()); w.Write("x"); }), ("a data folder", z => { using var w = new StreamWriter(z.CreateEntry("Faemyr/data/library.db").Open()); w.Write("x"); }) })
            {
                string badZip = Path.Combine(work, "bad.zip");
                File.WriteAllBytes(badZip, MakeZip(bad));
                bool refused = false;
                try
                { AppUpdater.Unpack(badZip, current); }
                catch (InvalidDataException) { refused = true; }
                Check(refused && !File.Exists(Path.Combine(UpdateChecker.DownloadFolder, "escape.txt")), "A ZIP with " + label + " is refused");
            }
            zip = await UpdateChecker.DownloadPortableAsync(same);
            unpacked = AppUpdater.Unpack(zip, current);
            // 4. Swap the program files, keeping data and anything else the user keeps there.
            string target = Path.Combine(work, "target");
            Write(Path.Combine(target, "Faemyr.exe"), "old exe");
            Write(Path.Combine(target, "Faemyr.dll"), "old dll");
            Write(Path.Combine(target, "tools", "ffmpeg.exe"), "old ffmpeg");
            Write(Path.Combine(target, "tools", "my-encoder.exe"), "mine");
            Write(Path.Combine(target, "data", "library.db"), "library");
            Write(Path.Combine(target, "data", "favorites.json"), "[1,2]");
            Write(Path.Combine(target, "data", "covers", "a.jpg"), "jpg");
            Write(Path.Combine(target, "my notes.txt"), "keep me");
            Write(Path.Combine(target, "obsolete.dll"), "old only");
            string dataBefore = Fingerprint(Path.Combine(target, "data")), before = Fingerprint(target);
            // A failure part-way puts every old file back.
            AppUpdater.FailCopy = path => path.EndsWith("new-library.dll");
            bool failed = false;
            try
            { AppUpdater.Apply(unpacked, target); }
            catch (IOException) { failed = true; }
            finally { AppUpdater.FailCopy = null; }
            Check(failed && Fingerprint(target) == before && !Directory.Exists(Path.Combine(target, AppUpdater.TransactionFolder)) && !Directory.Exists(Path.Combine(target, "runtimes")), "A failed update restores the old files exactly and leaves nothing behind");
            AppUpdater.Apply(unpacked, target);
            string Read(params string[] parts) => File.ReadAllText(Path.Combine([target, .. parts]));
            Check(Read("Faemyr.exe") == "new exe" && Read("tools", "ffmpeg.exe") == "new ffmpeg" && Read("new-library.dll") == "new library" && File.ReadAllBytes(Path.Combine(target, "Faemyr.dll")).SequenceEqual(File.ReadAllBytes(Path.Combine(unpacked, "Faemyr.dll"))), "The new program files are in place");
            Check(Fingerprint(Path.Combine(target, "data")) == dataBefore, "The data folder is not touched");
            Check(Read("my notes.txt") == "keep me" && Read("obsolete.dll") == "old only" && Read("tools", "my-encoder.exe") == "mine" && Read("runtimes", "win-x64", "native.dll") == "new native", "Files the new version does not ship stay where they are, also inside tools");
            string transactionFolder = Path.Combine(target, AppUpdater.TransactionFolder), aside = Path.Combine(transactionFolder, "backup");
            Check(File.ReadAllText(Path.Combine(aside, "Faemyr.exe")) == "old exe" && File.ReadAllText(Path.Combine(aside, "tools", "ffmpeg.exe")) == "old ffmpeg" && !File.Exists(Path.Combine(aside, "tools", "my-encoder.exe")) && !Directory.Exists(Path.Combine(aside, "data")), "Only the replaced old files are backed up until verified startup", new { aside = Directory.EnumerateFiles(aside, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(aside, f)) });
            bool self = false;
            try
            { AppUpdater.Apply(unpacked, unpacked); }
            catch (InvalidOperationException) { self = true; }
            bool notFaemyr = false;
            string stranger = Path.Combine(work, "stranger");
            Write(Path.Combine(stranger, "readme.txt"), "x");
            try
            { AppUpdater.Apply(unpacked, stranger); }
            catch (InvalidDataException) { notFaemyr = true; }
            Check(self && notFaemyr && Fingerprint(stranger).Contains("readme.txt"), "An update never replaces itself or a folder that is not Faemyr");
            var transaction = PortableUpdateTransaction.Open(target)!;
            transaction.Clean();
            bool retained = Directory.Exists(aside);
            transaction.MarkStarted(current.ToString(3));
            transaction.Complete();
            Check(retained && !Directory.Exists(transactionFolder) && Fingerprint(Path.Combine(target, "data")) == dataBefore && Read("Faemyr.exe") == "new exe" && Read("tools", "my-encoder.exe") == "mine", "Only verified startup removes the old and staged program files");
            string catalog = Path.Combine(target, UpdateFiles.ManifestName);
            var prior = UpdateFiles.ReadJson<UpdateFileManifest>(catalog);
            Write(Path.Combine(target, "retired-owned.dll"), "original runtime");
            Write(Path.Combine(target, "retired-modified.dll"), "replacement supplied by user");
            UpdateFiles.WriteJson(catalog, prior with
            {
                Files = [..prior.Files,
    new("retired-owned.dll",16,UpdateFiles.Hash(Path.Combine(target,"retired-owned.dll"))),
    new("retired-modified.dll",16,Hash(Encoding.UTF8.GetBytes("original runtime")))]
            });
            AppUpdater.Apply(unpacked, target);
            var retirement = PortableUpdateTransaction.Open(target)!;
            Check(!File.Exists(Path.Combine(target, "retired-owned.dll")) && Read("retired-modified.dll") == "replacement supplied by user" &&
             Read("obsolete.dll") == "old only", "The catalog retires only unmodified files owned by the previous package");
            retirement.Rollback();
            Check(Read("retired-owned.dll") == "original runtime" && Read("retired-modified.dll") == "replacement supplied by user",
             "Rollback restores a retired dependency without modifying a user replacement");
            var helper = AppUpdater.PortableStart(unpacked, target, 4242);
            Check(helper.FileName == Path.Combine(unpacked, "Faemyr.exe") && helper.ArgumentList.SequenceEqual([AppUpdater.ApplyArgument, target, "4242"]) &&
             new[] { "FAEMYR_DATA_DIRECTORY", "LYRA_DATA_DIRECTORY", "AHENK_DATA_DIRECTORY" }.All(key =>
              (helper.Environment.TryGetValue(key, out var value) ? value : null) == Environment.GetEnvironmentVariable(key)),
             "The unpacked Faemyr is told which process to wait for and inherits all data variables");
            // 5. The badge: one question, then download, check and hand over.
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Themes.Load();
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1200, Height = 800 };
            window.Show();
            for (int i = 0; i < 400 && !(bool)typeof(MainWindow).GetField("libraryReady", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!; i++)
                await Task.Delay(10);
            var badgeField = typeof(MainWindow).GetField("updateBadge", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var badge = (System.Windows.Controls.Button)badgeField.GetValue(window)!;
            typeof(MainWindow).GetField("availableUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, same);
            typeof(MainWindow).GetMethod("ShowUpdateBadge", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            var asked = new List<string>();
            var launched = new List<ProcessStartInfo>();
            bool answer = false;
            MainWindow.ConfirmUpdate = (_, question) => { asked.Add(question); return answer; };
            MainWindow.LaunchUpdate = launched.Add;
            int before5 = network.Requests.Count;
            badge.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Task.Delay(300);
            Check(asked.Count == 1 && asked[0].Contains(current.ToString(3)) && network.Requests.Count == before5 && launched.Count == 0 && window.IsVisible, "Clicking the badge asks once; saying no downloads nothing", new { asked });
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            answer = true;
            badge.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            for (int i = 0; i < 300 && !closed; i++)
                await Task.Delay(20);
            var started = launched.SingleOrDefault();
            Check(asked.Count == 2 && started != null && started.ArgumentList.FirstOrDefault() == AppUpdater.ApplyArgument && started.ArgumentList.ElementAtOrDefault(1) == AppContext.BaseDirectory && File.Exists(started.FileName) && closed, "Saying yes downloads, checks and unpacks the update, hands over to it and closes Faemyr", new { file = started?.FileName, args = started?.ArgumentList.ToArray(), closed });
            window = null;
            string sample = new Version(1, 2, 3).ToString(3);
            L.Apply("en");
            string englishQuestion = L.F("Faemyr {0} indirilip kurulsun mu?", "1.2.3"), englishButton = L.F("Faemyr {0} sürümüne güncelle", "1.2.3"), englishTip = L.T($"Faemyr {sample} hazır · güncellemek için tıkla");
            L.Apply("tr");
            Check(englishQuestion == "Download and install Faemyr 1.2.3 now?" && englishButton == "Update to Faemyr 1.2.3" && englishTip == "Faemyr 1.2.3 is ready · click to update", "The update question, button and tooltip read naturally in English", new { englishQuestion, englishButton, englishTip });
        }
        finally
        {
            window?.Close();
            UpdateChecker.HandlerFactory = null;
            UpdateChecker.DownloadFolderOverride = null;
            UpdateSignature.TrustedKeysOverride = null;
            MainWindow.ConfirmUpdate = null;
            MainWindow.LaunchUpdate = null;
            AppUpdater.FailCopy = null;
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "app-update-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("App update tests failed; see app-update-results.json");
    }
}
