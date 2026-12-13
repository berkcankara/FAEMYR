using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;

namespace Faemyr;
// A small rotating log of unexpected errors (data/logs/faemyr.log, at most
// three files of 1 MB). Personal paths are written as %USERPROFILE%, so the
// log can be shared through a diagnostics package.
public static class ErrorLog
{
    public const long MaxBytes = 1024 * 1024;
    public const int Keep = 3;
    static readonly object gate = new();
    public static string Folder => Path.Combine(Paths.Data, "logs");
    public static string FilePath => Path.Combine(Folder, "faemyr.log");
    public static void Write(string kind, Exception error, string? context = null) => Append(kind, (context is { Length: > 0 } ? context + "\n" : "") + error);
    public static void Note(string kind, string message) => Append(kind, message);
    static void Append(string kind, string text)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Folder);
                Rotate();
                File.AppendAllText(FilePath, $"{DateTimeOffset.Now:O} | {AppBrand.Version} | {kind}\n{Redact(text)}\n\n");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    static void Rotate()
    {
        if (!File.Exists(FilePath) || new FileInfo(FilePath).Length < MaxBytes)
            return;
        string Name(int i) => FilePath + "." + i;
        if (File.Exists(Name(Keep - 1)))
            File.Delete(Name(Keep - 1));
        for (int i = Keep - 2; i >= 1; i--)
            if (File.Exists(Name(i)))
                File.Move(Name(i), Name(i + 1));
        File.Move(FilePath, Name(1));
    }
    // The user's profile folder and account name never leave the machine in a log.
    public static string Redact(string text, IEnumerable<string>? extraPaths = null)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        // Inside a music folder nothing but the file type is kept: folder and file
        // names (artists, albums, titles) say what someone listens to.
        foreach (var (path, label) in (extraPaths ?? []).Where(p => p.Length > 3).Select((p, i) => (p.TrimEnd('\\', '/'), $"<music folder {i + 1}>")).OrderByDescending(p => p.Item1.Length))
            // A file path ends at its extension (paths may contain spaces); a folder path runs to the line's end.
            text = Regex.Replace(text, Regex.Escape(path) + @"(?:[\\/][^\r\n:|""<>]*?\.[A-Za-z0-9]{2,5}(?=$|[\s:|""<>,;)\]])|[\\/][^\r\n:|""<>]*)?", match => { string rest = match.Value[path.Length..].TrimEnd(); string ext = System.IO.Path.GetExtension(rest); return rest.Length == 0 ? label : label + "\\…" + (ext.Length is > 1 and <= 6 ? ext : ""); }, RegexOptions.IgnoreCase | RegexOptions.Multiline);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3)
            text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        string user = Environment.UserName;
        if (user.Length >= 3)
            text = Regex.Replace(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(user) + @"(?![\p{L}\p{N}])", "<user>", RegexOptions.IgnoreCase);
        return text;
    }
    public static IEnumerable<string> Files() => Enumerable.Range(0, Keep).Select(i => i == 0 ? FilePath : FilePath + "." + i).Where(File.Exists);
    // Interface errors are logged and reported without closing the app, as before;
    // errors on other threads and unobserved tasks are logged too.
    public static void Install(Application app)
    {
        app.DispatcherUnhandledException += (_, args) =>
        {
            Write("Interface", args.Exception);
            args.Handled = true;
            MessageBox.Show(args.Exception.Message + "\n\n" + L.T("Ayrıntılar data/logs/faemyr.log dosyasına kaydedildi. Ayarlar → Bakım bölümünden tanılama paketi oluşturabilirsin."), "Faemyr — " + L.T("hata"));
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => { if (args.ExceptionObject is Exception ex) Write(args.IsTerminating ? "Fatal" : "Background", ex); };
        TaskScheduler.UnobservedTaskException += (_, args) => { Write("Task", args.Exception); args.SetObserved(); };
    }
}
