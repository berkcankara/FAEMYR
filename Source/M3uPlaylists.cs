using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Faemyr;

public sealed record M3uReport(string Name, List<string> Matched, List<string> Unmatched, int Duplicates);
// M3U and M3U8 playlists. Reading resolves relative, absolute and file://
// entries against the playlist folder and matches them to library tracks;
// nothing is opened or played from the playlist itself.
public static class M3u
{
    static M3u() { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); }
    public static string Decode(byte[] bytes, bool utf8Name)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (utf8Name)
            return Encoding.UTF8.GetString(bytes);
        try
        { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            int page = System.Globalization.CultureInfo.InstalledUICulture.TextInfo.ANSICodePage;
            try
            { return Encoding.GetEncoding(page).GetString(bytes); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return Encoding.Latin1.GetString(bytes); }
        }
    }
    public static IEnumerable<string> Entries(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'));
    static string? Resolve(string entry, string folder)
    {
        try
        {
            if (entry.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                return Uri.TryCreate(entry, UriKind.Absolute, out var uri) && uri.IsFile ? Path.GetFullPath(uri.LocalPath) : null;
            if (Uri.TryCreate(entry, UriKind.Absolute, out var web) && !web.IsFile && web.Scheme.Length > 1)
                return null;
            return Path.GetFullPath(entry.Replace('/', '\\'), folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException) { return null; }
    }
    static string Tail(string path, int parts) { var segments = path.Split('\\', StringSplitOptions.RemoveEmptyEntries); return string.Join("\\", segments.Skip(Math.Max(0, segments.Length - parts))); }
    public static M3uReport Read(string file, IEnumerable<Track> library)
    {
        var info = new FileInfo(file);
        if (info.Length > 16 * 1024 * 1024)
            throw new InvalidDataException(L.T("Çalma listesi dosyası çok büyük."));
        string text = Decode(File.ReadAllBytes(file), Path.GetExtension(file).Equals(".m3u8", StringComparison.OrdinalIgnoreCase));
        string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var tracks = library.ToList();
        var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tracks)
        { byPath.TryAdd(t.Path, t); if (!t.IsCue) byPath.TryAdd(t.AudioPath, t); }
        // A list made on another computer or drive still matches by folder and file name.
        var byTail = tracks.Where(t => !t.IsCue).GroupBy(t => Tail(t.Path, 2), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var matched = new List<string>();
        var unmatched = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int duplicates = 0;
        foreach (var entry in Entries(text))
        {
            string? path = Resolve(entry, folder);
            Track? hit = null;
            if (path != null && byPath.TryGetValue(path, out var direct))
                hit = direct;
            else if (path != null && byTail.TryGetValue(Tail(path, 2), out var candidates) && candidates.Count == 1)
                hit = candidates[0];
            if (hit == null)
            { unmatched.Add(entry); continue; }
            if (seen.Add(hit.Path))
                matched.Add(hit.Path);
            else
                duplicates++;
        }
        return new(Path.GetFileNameWithoutExtension(file), matched, unmatched, duplicates);
    }
    // Writes an extended M3U. CUE tracks have no file of their own and are left out.
    public static (int Written, int Skipped) Write(IEnumerable<Track> tracks, string target, bool relative)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(target))!;
        var text = new StringBuilder("#EXTM3U\r\n");
        int written = 0, skipped = 0;
        foreach (var t in tracks)
        {
            if (t.IsCue)
            { skipped++; continue; }
            string path = relative ? Path.GetRelativePath(folder, t.Path) : t.Path;
            string label = (t.Artist.Length > 0 ? t.Artist + " - " : "") + t.Title;
            text.Append("#EXTINF:").Append(((int)Math.Round(t.Seconds)).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(label.Replace('\r', ' ').Replace('\n', ' ')).Append("\r\n").Append(path).Append("\r\n");
            written++;
        }
        // .m3u8 is UTF-8 by definition; a BOM lets players read a .m3u as UTF-8 too.
        bool m3u8 = Path.GetExtension(target).Equals(".m3u8", StringComparison.OrdinalIgnoreCase);
        string temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        { File.WriteAllText(temp, text.ToString(), new UTF8Encoding(!m3u8)); File.Move(temp, target, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return (written, skipped);
    }
}

public partial class MainWindow
{
    internal Func<string?>? pickM3uFile; internal Func<string?>? pickM3uTarget; internal Window? lastM3uReport;
    void ImportM3u_Click(object sender, RoutedEventArgs e)
    {
        string? file = pickM3uFile != null ? pickM3uFile() : null;
        if (pickM3uFile == null)
        { var dialog = new OpenFileDialog { Title = L.T("M3U çalma listesi seç"), Filter = L.T("Çalma listeleri|*.m3u;*.m3u8") }; if (dialog.ShowDialog(this) != true) return; file = dialog.FileName; }
        if (file == null)
            return;
        M3uReport report;
        try
        { report = M3u.Read(file, library); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Status.Text = L.T("Çalma listesi okunamadı: ") + ex.Message; return; }
        if (report.Matched.Count > 0)
        {
            var playlist = new LocalPlaylist { Name = report.Name.Length > 0 ? report.Name : L.T("İçe aktarılan liste"), Description = L.F("{0} dosyasından içe aktarıldı.", Path.GetFileName(file)), Tracks = report.Matched };
            try
            { SavePlaylistDraft(playlist, null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = L.T("Liste kaydedilemedi: ") + ex.Message; return; }
            playlistId = playlist.Id;
            view = "playlist";
            RefreshView();
        }
        ShowM3uReport(report);
    }
    void ShowM3uReport(M3uReport report)
    {
        string summary = report.Matched.Count == 0 ? L.T("Listedeki parçaların hiçbiri arşivde bulunamadı; çalma listesi oluşturulmadı.")
         : L.F("“{0}” listesi oluşturuldu: {1} parça eşleşti.", report.Name, report.Matched.Count);
        if (report.Duplicates > 0)
            summary += " " + L.F("{0} tekrar eden satır bir kez eklendi.", report.Duplicates);
        Status.Text = summary + (report.Unmatched.Count > 0 ? " " + L.F("{0} satır eşleşmedi.", report.Unmatched.Count) : "");
        if (report.Unmatched.Count == 0 && report.Matched.Count > 0)
            return;
        var window = new Window { Title = L.T("M3U içe aktarma raporu"), Owner = this, Width = 640, Height = 520, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        window.SetResourceReference(BackgroundProperty, "Canvas");
        window.SetResourceReference(ForegroundProperty, "Ink");
        AutomationProperties.SetAutomationId(window, "M3uReport");
        lastM3uReport = window;
        var root = new Grid { Margin = new Thickness(26, 22, 26, 20) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            root.RowDefinitions.Add(new() { Height = height });
        window.Content = root;
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        root.Children.Add(head);
        head.Children.Add(new TextBlock { Text = window.Title, FontSize = 22, FontWeight = FontWeights.Bold });
        head.Children.Add(MutedText(summary + " " + L.T("Eşleşmeyen satırlar aşağıda; arşivde olmayan, taşınmış dosyalar veya internet adresleri olabilir."), 12.5, new Thickness(0, 6, 0, 0)));
        var box = new TextBox { Text = string.Join("\r\n", report.Unmatched), IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas") };
        AutomationProperties.SetAutomationId(box, "M3uUnmatched");
        Grid.SetRow(box, 1);
        root.Children.Add(box);
        var close = new Button { Content = L.T("Kapat"), IsCancel = true, IsDefault = true, Height = 40, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        Grid.SetRow(close, 2);
        root.Children.Add(close);
        if (pickM3uFile == null)
            window.ShowDialog();
    }
    void ExportM3u_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || CurrentPlaylist is null)
            return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var relative = new MenuItem { Header = L.T("Göreli yollarla (liste müzikle birlikte taşınabilir)…") };
        relative.Click += (_, _) => ExportM3u(true);
        menu.Items.Add(relative);
        var absolute = new MenuItem { Header = L.T("Tam yollarla (yalnızca bu bilgisayarda)…") };
        absolute.Click += (_, _) => ExportM3u(false);
        menu.Items.Add(absolute);
        button.ContextMenu = menu;
        menu.IsOpen = true;
    }
    internal void ExportM3u(bool relative)
    {
        if (CurrentPlaylist is not { } playlist)
            return;
        string? target = pickM3uTarget != null ? pickM3uTarget() : null;
        if (pickM3uTarget == null)
        {
            string name = string.Concat(playlist.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
            var dialog = new SaveFileDialog { Title = L.T("Çalma listesini dışa aktar"), FileName = (name.Length > 0 ? name : "playlist") + ".m3u8", Filter = L.T("M3U8 (UTF-8)|*.m3u8|M3U|*.m3u"), AddExtension = true };
            if (dialog.ShowDialog(this) != true)
                return;
            target = dialog.FileName;
        }
        if (target == null)
            return;
        try
        {
            var (written, skipped) = M3u.Write(PlaylistStore.Resolve(playlist, library, listening), target, relative);
            int missing = playlist.SmartQuery == null ? playlist.Tracks.Count - PlaylistStore.Resolve(playlist, library, listening).Count : 0;
            Status.Text = L.F("{0} parça {1} dosyasına yazıldı.", written, Path.GetFileName(target)) + (skipped > 0 ? " " + L.F("{0} CUE parçası kendi dosyası olmadığı için atlandı.", skipped) : "") + (missing > 0 ? " " + L.F("Arşivde bulunamayan {0} parça yazılmadı.", missing) : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Status.Text = L.T("Çalma listesi dışa aktarılamadı: ") + ex.Message; }
    }
}
