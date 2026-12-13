using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Faemyr;

public sealed class BrowseEntry
{
    public string Kind { get; init; } = ""; public string Key { get; init; } = ""; public string Name { get; init; } = ""; public string Detail { get; init; } = "";
    public string? Cover { get; init; }
    public bool HasChildren { get; init; }
}
// Genre, year, composer and folder browsing. Everything is computed from the
// loaded library; the folder tree reads no directories from disk.
public static class LibraryBrowser
{
    public const string Unknown = "\u0001";
    static string Fold(string value) => SearchText.Fold(value).Trim();
    static string Detail(IReadOnlyCollection<Track> tracks) => L.F("{0:N0} albüm · {1:N0} parça", tracks.Select(t => t.AlbumKey).Distinct().Count(), tracks.Count);
    static string? Cover(IEnumerable<Track> tracks) { foreach (var t in tracks) if (t.Cover.Length > 0 && File.Exists(t.Cover)) return t.Cover; return null; }
    static List<BrowseEntry> Grouped(IEnumerable<Track> library, string kind, Func<Track, string[]> values, string unknown)
    {
        var groups = new Dictionary<string, (Dictionary<string, int> Names, List<Track> Tracks)>(StringComparer.Ordinal);
        var missing = new List<Track>();
        foreach (var t in library)
        {
            var names = values(t);
            if (names.Length == 0)
            { missing.Add(t); continue; }
            foreach (var name in names)
            { string key = Fold(name); if (key.Length == 0) continue; if (!groups.TryGetValue(key, out var group)) groups[key] = group = (new(StringComparer.Ordinal), []); group.Names[name] = group.Names.GetValueOrDefault(name) + 1; group.Tracks.Add(t); }
        }
        var entries = groups.Select(g => new BrowseEntry { Kind = kind, Key = g.Key, Name = g.Value.Names.OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).First().Key, Detail = Detail(g.Value.Tracks), Cover = Cover(g.Value.Tracks) })
         .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (missing.Count > 0)
            entries.Add(new() { Kind = kind, Key = Unknown, Name = unknown, Detail = Detail(missing), Cover = Cover(missing) });
        return entries;
    }
    public static List<BrowseEntry> Genres(IEnumerable<Track> library) => Grouped(library, "genre", TagFields.Genres, L.T("Tür bilgisi olmayanlar"));
    public static List<BrowseEntry> Composers(IEnumerable<Track> library) => Grouped(library, "composer", TagFields.Composers, L.T("Besteci bilgisi olmayanlar"));
    public static List<BrowseEntry> Years(IEnumerable<Track> library)
    {
        return library.GroupBy(t => TrackQuery.Year(t)).OrderBy(g => g.Key == 0 ? 1 : 0).ThenByDescending(g => g.Key)
         .Select(g => { var tracks = g.ToList(); return new BrowseEntry { Kind = "year", Key = g.Key == 0 ? Unknown : g.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), Name = g.Key == 0 ? L.T("Yılı bilinmeyenler") : g.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), Detail = Detail(tracks), Cover = Cover(tracks) }; }).ToList();
    }
    public static bool Matches(Track t, string kind, string key) => kind switch
    {
        "genre" => key == Unknown ? TagFields.Genres(t).Length == 0 : TagFields.Genres(t).Any(g => Fold(g) == key),
        "composer" => key == Unknown ? TagFields.Composers(t).Length == 0 : TagFields.Composers(t).Any(c => Fold(c) == key),
        "year" => TrackQuery.Year(t) == (key == Unknown ? 0 : int.TryParse(key, out int year) ? year : -1),
        "folder" => InFolder(t, key),
        _ => false
    };
    static string Directory(Track t) => Path.GetDirectoryName(t.AudioPath) ?? "";
    public static bool InFolder(Track t, string folder)
    {
        string dir = Directory(t);
        if (folder.Length == 0)
            return true;
        return dir.Equals(folder, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }
    // The top level is the library roots; tracks outside them fall under their drive.
    public static List<string> TopFolders(IEnumerable<Track> library, IEnumerable<string> roots)
    {
        var known = roots.Select(r => r.TrimEnd('\\')).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(r => r.Length).ToList();
        var top = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in library.Select(Directory).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string? root = known.FirstOrDefault(r => dir.Equals(r, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase));
            top.Add(root ?? Path.GetPathRoot(dir) ?? dir);
        }
        // A root inside another root is reached through its parent.
        return top.Where(f => !top.Any(o => !o.Equals(f, StringComparison.OrdinalIgnoreCase) && f.StartsWith(o.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    public static List<BrowseEntry> Folders(IEnumerable<Track> library, string parent, IEnumerable<string> roots)
    {
        var tracks = library.ToList();
        if (parent.Length == 0)
            return TopFolders(tracks, roots).Select(folder => { var inside = tracks.Where(t => InFolder(t, folder)).ToList(); return Folder(folder, folder, inside); }).ToList();
        string prefix = parent.TrimEnd('\\') + "\\";
        var children = new Dictionary<string, List<Track>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tracks)
        {
            string dir = Directory(t);
            if (!dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            string rest = dir[prefix.Length..];
            int slash = rest.IndexOf('\\');
            string child = prefix + (slash < 0 ? rest : rest[..slash]);
            if (!children.TryGetValue(child, out var list))
                children[child] = list = [];
            list.Add(t);
        }
        return children.OrderBy(c => Path.GetFileName(c.Key), StringComparer.CurrentCultureIgnoreCase).Select(c => Folder(c.Key, Path.GetFileName(c.Key), c.Value)).ToList();
    }
    static BrowseEntry Folder(string path, string name, List<Track> inside) => new() { Kind = "folder", Key = path, Name = name, Detail = Detail(inside), Cover = Cover(inside), HasChildren = inside.Any(t => !Directory(t).Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && !Directory(t).Equals(path, StringComparison.OrdinalIgnoreCase)) };
    public static IEnumerable<Track> Order(IEnumerable<Track> tracks, string kind) => kind == "folder"
     ? tracks.OrderBy(t => Path.GetDirectoryName(t.AudioPath), StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Disc).ThenBy(t => t.Number).ThenBy(t => t.AudioPath, StringComparer.CurrentCultureIgnoreCase)
     : tracks.OrderBy(t => t.AlbumArtist, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Album, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.AlbumKey, StringComparer.Ordinal).ThenBy(t => t.Disc).ThenBy(t => t.Number);
}

public partial class MainWindow
{
    string browseTab = "genre", browseValue = "", browseName = ""; bool browseTracks;
    bool BrowseShowsTracks => view == "browse" && browseValue.Length > 0 && (browseTab != "folder" || browseTracks);
    void Browse_Click(object sender, RoutedEventArgs e) { view = "browse"; browseValue = browseName = ""; browseTracks = false; RefreshView(); }
    void BrowseTab_Click(object sender, RoutedEventArgs e) { if (sender is Button { Tag: string tab }) { browseTab = tab; browseValue = browseName = ""; browseTracks = false; view = "browse"; RefreshView(); ScrollBrowseToTop(); } }
    void BrowseEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BrowseEntry entry })
            return;
        browseValue = entry.Key;
        browseName = entry.Name;
        browseTracks = entry.Kind != "folder" || !entry.HasChildren;
        RefreshView();
        ScrollBrowseToTop();
    }
    void ScrollBrowseToTop() { if (BrowseEntries.Items.Count > 0) BrowseEntries.ScrollIntoView(BrowseEntries.Items[0]); }
    void BrowseBack_Click(object sender, RoutedEventArgs e)
    {
        if (browseTab == "folder" && browseValue.Length > 0)
        {
            if (browseTracks && BrowseFolderHasChildren(browseValue))
            { browseTracks = false; RefreshView(); return; }
            string? parent = Path.GetDirectoryName(browseValue.TrimEnd('\\'));
            bool top = LibraryBrowser.TopFolders(library, store.Roots()).Any(f => f.Equals(browseValue, StringComparison.OrdinalIgnoreCase));
            browseValue = top || parent == null ? "" : parent;
            browseName = browseValue.Length > 0 ? Path.GetFileName(browseValue) : "";
            browseTracks = false;
        }
        else
        { browseValue = browseName = ""; browseTracks = false; }
        RefreshView();
    }
    bool BrowseFolderHasChildren(string folder) => library.Any(t => LibraryBrowser.InFolder(t, folder) && !(Path.GetDirectoryName(t.AudioPath) ?? "").Equals(folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    void BrowseShowTracks_Click(object sender, RoutedEventArgs e) { if (browseTab == "folder" && browseValue.Length > 0) { browseTracks = !browseTracks; RefreshView(); } }
    List<Track> BrowseSelection() => browseValue.Length == 0 ? [] : LibraryBrowser.Order(library.Where(t => LibraryBrowser.Matches(t, browseTab, browseValue)), browseTab).ToList();
    void BrowseEnqueue_Click(object sender, RoutedEventArgs e) { var tracks = BrowseSelection(); if (tracks.Count > 0) EnqueueTracks(tracks, false); }
    // Called by RefreshView for the category list; the track list uses the shared grid.
    void RenderBrowse()
    {
        foreach (var (button, tab) in new[] { (BrowseGenreTab, "genre"), (BrowseYearTab, "year"), (BrowseComposerTab, "composer"), (BrowseFolderTab, "folder") })
        {
            bool active = tab == browseTab;
            button.SetResourceReference(Control.BackgroundProperty, active ? "Accent" : "ControlSurface");
            button.SetResourceReference(Control.ForegroundProperty, active ? "OnAccent" : "Ink");
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, active ? L.T("seçili") : "");
        }
        bool selected = browseValue.Length > 0;
        BrowseTools.Visibility = Visible(selected);
        BrowseBackButton.Content = browseTab == "folder" ? (browseTracks && BrowseFolderHasChildren(browseValue) ? L.T("Alt klasörler") : L.T("Üst klasör")) : L.T("Tümüne dön");
        BrowseFolderTracksButton.Visibility = Visible(browseTab == "folder" && selected && !browseTracks);
        PageTitle.Text = selected ? browseName : L.T("Göz at");
        if (BrowseShowsTracks)
            return;
        var entries = browseTab switch { "year" => LibraryBrowser.Years(library), "composer" => LibraryBrowser.Composers(library), "folder" => LibraryBrowser.Folders(library, browseValue, store.Roots()), _ => LibraryBrowser.Genres(library) };
        BrowseEntries.ItemsSource = entries.Chunk(Math.Max(1, InterfaceSettings.Current.PlaylistColumns)).ToArray();
        if (selected)
            LibraryStats.Text = browseValue + " · " + L.F("{0:N0} parça", library.Count(t => LibraryBrowser.InFolder(t, browseValue)));
        else
            LibraryStats.Text = browseTab switch { "year" => L.F("{0:N0} yıl", entries.Count), "composer" => L.F("{0:N0} besteci", entries.Count(e => e.Key != LibraryBrowser.Unknown)), "folder" => L.F("{0:N0} klasör", entries.Count), _ => L.F("{0:N0} tür", entries.Count(e => e.Key != LibraryBrowser.Unknown)) };
        if (entries.Count == 0)
        { CollectionEmpty.Visibility = Visibility.Visible; EmptyPlaylistCreate.Visibility = Visibility.Collapsed; CollectionEmptyTitle.Text = L.T("Burada gösterilecek bir şey yok."); CollectionEmptyHint.Text = browseTab == "composer" ? L.T("Parçalarında besteci etiketi yok. Etiket düzenleyiciden ekleyebilirsin.") : L.T("Müzik arşivine klasör eklediğinde burada görünür."); }
    }
}
