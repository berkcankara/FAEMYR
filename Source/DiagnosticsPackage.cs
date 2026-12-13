using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using NAudio.CoreAudioApi;

namespace Faemyr;
// A ZIP the user can attach to a bug report. It holds what helps to find a
// problem and nothing personal: no library database, favorites, playlists,
// listening history, lyrics or artwork, and music folders and the user's
// profile are replaced by placeholders in every text it contains.
public static class DiagnosticsPackage
{
    public sealed record Context(IReadOnlyList<Track> Library, IReadOnlyList<string> Roots, string Signal, string Device);
    // Settings that describe behaviour, not the user's music.
    static readonly string[] SettingsFiles = ["interface-settings.json", "player-settings.json", "playback-settings.json", "audio-settings.json", "equalizer.json", "appearance.json", "theme.json", "language.json", "lyrics-settings.json", "desktop-player.json", "signal-display.json", "visualizer.json", "artist-photo-settings.json", "album-sort.json", "update-settings.json"];
    public static IReadOnlyList<string> Contents => ["system.txt", "audio.txt", "library.txt", "settings/…", "logs/…", "README.txt"];
    public static void Create(string target, Context context)
    {
        string temp = target + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                void Text(string name, string text)
                { var entry = zip.CreateEntry(name, CompressionLevel.Optimal); using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)); writer.Write(ErrorLog.Redact(text, context.Roots)); }
                Text("README.txt", Readme());
                Text("system.txt", SystemReport());
                Text("audio.txt", AudioReport(context));
                Text("library.txt", LibraryReport(context));
                foreach (string name in SettingsFiles)
                { string path = Path.Combine(Paths.Data, name); if (File.Exists(path)) try { Text("settings/" + name, File.ReadAllText(path)); } catch (IOException) { } }
                var logs = ErrorLog.Files().Concat(new[] { Path.Combine(Paths.Data, "playback-errors.log"), Path.Combine(Paths.Data, "scan-errors.txt") }).Where(File.Exists);
                foreach (var log in logs)
                    try
                    { Text("logs/" + Path.GetFileName(log), Tail(log, 512 * 1024)); }
                    catch (IOException) { }
            }
            File.Move(temp, target, true);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }
    static string Tail(string path, int bytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > bytes)
            stream.Seek(-bytes, SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
    static string Readme() => $"""
 Faemyr diagnostics · {AppBrand.Version} · {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}

 Included: system and display details, audio devices and the current signal path,
 a statistical summary of the library (counts by format only), behaviour settings,
 and the error logs. Music folders and the user profile are written as
 <music folder N> and %USERPROFILE%.

 Not included: the library database, file and track names in the library, favorites,
 ratings, playlists, listening history, the queue, lyrics, artwork or any music.
 """;
    static string SystemReport()
    {
        var b = new StringBuilder();
        var process = Process.GetCurrentProcess();
        var gc = GC.GetGCMemoryInfo();
        b.AppendLine($"Faemyr {AppBrand.Version} ({FileVersionInfo.GetVersionInfo(typeof(DiagnosticsPackage).Assembly.Location).ProductVersion})");
        b.AppendLine($"Install: {(File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe")) ? "setup" : "portable")} · {(Environment.GetEnvironmentVariable("FAEMYR_DATA_DIRECTORY") is { Length: > 0 } ? "isolated data" : "data beside the app")}");
        b.AppendLine($"Windows: {RuntimeInformation.OSDescription} ({Environment.OSVersion.Version}) · {RuntimeInformation.OSArchitecture}");
        b.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
        b.AppendLine($"Processors: {Environment.ProcessorCount} · Memory available to .NET: {gc.TotalAvailableMemoryBytes / 1048576:N0} MB");
        b.AppendLine($"Process: working set {process.WorkingSet64 / 1048576:N0} MB · private {process.PrivateMemorySize64 / 1048576:N0} MB · threads {process.Threads.Count} · running {DateTime.Now - process.StartTime:hh\\:mm\\:ss}");
        b.AppendLine($"Language: {L.Current} · culture {System.Globalization.CultureInfo.CurrentCulture.Name} · theme {Themes.Current}");
        b.AppendLine($"Screen: {SystemParameters.PrimaryScreenWidth:0}×{SystemParameters.PrimaryScreenHeight:0} (primary, device-independent) · virtual {SystemParameters.VirtualScreenWidth:0}×{SystemParameters.VirtualScreenHeight:0}");
        if (Application.Current?.MainWindow is { } window)
        { var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window); b.AppendLine($"Window: {window.ActualWidth:0}×{window.ActualHeight:0} · {window.WindowState} · DPI scale {dpi.DpiScaleX:0.##}"); }
        b.AppendLine($"Animations: {(SystemParameters.ClientAreaAnimation ? "on" : "off")} · render tier {System.Windows.Media.RenderCapability.Tier >> 16}");
        return b.ToString();
    }
    static string AudioReport(Context context)
    {
        var b = new StringBuilder();
        b.AppendLine("Current device: " + context.Device);
        b.AppendLine();
        b.AppendLine("Signal path:");
        b.AppendLine(context.Signal);
        b.AppendLine();
        b.AppendLine("Playback devices (no device is opened):");
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            { defaultId = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; }
            catch (COMException) { }
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.All))
            {
                using (device)
                    b.AppendLine($"- {device.FriendlyName} · {device.State}{(device.ID == defaultId ? " · Windows default" : "")}");
            }
        }
        catch (COMException ex) { b.AppendLine("Devices could not be listed: 0x" + ex.HResult.ToString("X8")); }
        return b.ToString();
    }
    static string LibraryReport(Context context)
    {
        var b = new StringBuilder();
        var tracks = context.Library;
        b.AppendLine($"Tracks: {tracks.Count:N0} · albums: {tracks.Select(t => t.AlbumKey).Distinct().Count():N0} · music folders: {context.Roots.Count} · CUE tracks: {tracks.Count(t => t.IsCue):N0} · DSD: {tracks.Count(t => t.IsDsd):N0}");
        void Group(string title, Func<Track, string> key)
        { b.AppendLine(); b.AppendLine(title + ":"); foreach (var g in tracks.GroupBy(key).OrderByDescending(g => g.Count()).Take(12)) b.AppendLine($"  {g.Key}: {g.Count():N0}"); }
        Group("Codec", t => t.Codec.Length > 0 ? t.Codec : "?");
        Group("Sample rate", t => t.SampleRate > 0 ? $"{t.SampleRate / 1000d:0.###} kHz" : "?");
        Group("Bit depth", t => t.Bits > 0 ? $"{t.Bits} bit" : "?");
        Group("Channels", t => t.Channels.ToString());
        long Size(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => { try { return new FileInfo(f).Length; } catch (IOException) { return 0; } }) : 0;
        b.AppendLine();
        string db = Path.Combine(Paths.Data, "library.db");
        b.AppendLine($"Database: {(File.Exists(db) ? new FileInfo(db).Length / 1048576d : 0):0.#} MB");
        foreach (var cache in new[] { "covers", "waveforms", "lyrics", "artist-photos", "cache", "backups" })
            b.AppendLine($"{cache}: {Size(Path.Combine(Paths.Data, cache)) / 1048576d:0.#} MB");
        return b.ToString();
    }
}
