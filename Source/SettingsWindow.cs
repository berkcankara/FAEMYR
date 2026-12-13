using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Faemyr;

public sealed record SettingsSection(FrameworkElement View, Action Save, Action Cancel, Func<bool> IsValid);
public sealed record SettingsCategory(string Id, string Title, string Summary, string Icon);
// One category of the settings window: a heading, its groups and, when any
// group is marked Advanced, a closed "Advanced" part at the end.
sealed class SettingsPage : StackPanel
{
    public readonly SettingsCategory Category; public readonly StackPanel Groups = new(); public readonly SettingsAdvanced? Advanced;
    readonly List<SettingsGroup> advancedGroups = [];
    public SettingsPage(SettingsCategory category, IEnumerable<SettingsGroup> groups)
    {
        Category = category;
        var title = new TextBlock { Text = L.T(category.Title), FontSize = 26, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        Children.Add(title);
        var summary = SettingsKit.Note(L.T(category.Summary), 13);
        summary.Margin = new Thickness(0, 4, 0, 22);
        Children.Add(summary);
        Children.Add(Groups);
        foreach (var group in groups)
        { if (group.Advanced) advancedGroups.Add(group); else Groups.Children.Add(group); }
        if (advancedGroups.Count > 0)
        { Advanced = new SettingsAdvanced(string.Join(", ", advancedGroups.Select(g => g.Title).Where(t => t.Length > 0).Distinct())); foreach (var group in advancedGroups) Advanced.Body.Children.Add(group); Children.Add(Advanced); }
    }
    public IEnumerable<SettingsGroup> AllGroups => Groups.Children.OfType<SettingsGroup>().Concat(advancedGroups);
}
public partial class MainWindow
{
    Window? settingsWindow;
    internal static readonly SettingsCategory[] SettingsCategories = [
     new("general","Genel","Dil, açılış, mini oynatıcı ve klavye kısayolları","settings"),
  new("appearance","Görünüm","Tema, renkler, yazılar ve görünüm profilleri","palette"),
  new("layout","Düzen","Menü, galeriler, parça listeleri ve sağ panel","layout"),
  new("player","Oynatıcı","Alt oynatıcı, tam ekran, görselleştirici ve şarkı sözleri","play"),
  new("audio","Ses","Çıkış aygıtı, çıkış modu, geçişler ve ses seviyesi","volume"),
  new("equalizer","Ekolayzır","Parametrik ekolayzır ve kulaklık crossfeed'i","equalizer"),
  new("library","Müzik arşivi","Klasörler, etiketler, sanatçı fotoğrafları ve söz servisleri","music"),
  new("accounts","Hesaplar","Last.fm ve ListenBrainz scrobbling","account"),
  new("maintenance","Bakım","Güncellemeler, yedekler, tanılama ve lisanslar","tools")];
    // Older section names, still used by menus and shortcuts, open the category
    // that now holds them and scroll to the group.
    static readonly Dictionary<string, (string Category, string Group)> SettingsAliases = new(){
  {"typography",("appearance","typography")},{"profiles",("appearance","profiles")},{"desktop",("general","desktop")},{"panel",("layout","panel")},
  {"lyrics",("player","lyrics")},{"artistPhotos",("library","artistPhotos")},{"scrobbling",("accounts","")}};
    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();
    void OpenSettings(string section = "general")
    {
        var (categoryId, groupKey) = SettingsAliases.TryGetValue(section, out var alias) ? alias : (SettingsCategories.Any(c => c.Id == section) ? section : "general", "");
        if (settingsWindow != null)
        { settingsWindow.Activate(); (settingsWindow.Tag as Action<string, string>)?.Invoke(categoryId, groupKey); return; }
        var dialog = new Window { Title = L.T("Faemyr — Ayarlar"), Owner = this, Width = 1060, Height = 860, MinWidth = 820, MinHeight = 600, MaxHeight = SystemParameters.WorkArea.Height - 24, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        settingsWindow = dialog;
        var originalInterface = InterfaceSettings.Current.Copy();
        settingsOriginalInterface = originalInterface;
        var originalVisualizer = Scope.Mode;
        interfaceEditorRefresh.Clear();
        interfaceEditorCleanup.Clear();
        dialog.SetResourceReference(BackgroundProperty, "Canvas");
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        var root = new Grid { Margin = new Thickness(14) };
        root.ColumnDefinitions.Add(new() { Width = new GridLength(248) });
        root.ColumnDefinitions.Add(new() { Width = new GridLength(14) });
        root.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        dialog.Content = root;
        // Navigation: title, search and the categories, in a panel like the main window's menu.
        var navigationFrame = new Border { Padding = new Thickness(14, 18, 14, 14) };
        navigationFrame.SetResourceReference(Border.BackgroundProperty, "Surface");
        navigationFrame.SetResourceReference(Border.CornerRadiusProperty, "UiCardRadius");
        root.Children.Add(navigationFrame);
        var navigationRoot = new DockPanel();
        navigationFrame.Child = navigationRoot;
        var heading = new TextBlock { Text = L.T("Ayarlar"), FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(6, 0, 0, 16) };
        DockPanel.SetDock(heading, Dock.Top);
        navigationRoot.Children.Add(heading);
        var searchHost = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(searchHost, Dock.Top);
        navigationRoot.Children.Add(searchHost);
        var search = new TextBox { Padding = new Thickness(32, 8, 10, 8), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(search, L.T("Ayarlarda ara"));
        AutomationProperties.SetAutomationId(search, "SettingsSearch");
        searchHost.Children.Add(search);
        var searchIcon = new SvgIcon { Icon = "search", Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 0, 0, 0), IsHitTestVisible = false };
        searchIcon.SetResourceReference(SvgIcon.BrushProperty, "Muted");
        searchHost.Children.Add(searchIcon);
        var placeholder = SettingsKit.Note(L.T("Ayarlarda ara"), 13);
        placeholder.Margin = new Thickness(34, 0, 0, 0);
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.IsHitTestVisible = false;
        searchHost.Children.Add(placeholder);
        var navigation = new StackPanel();
        navigationRoot.Children.Add(new ScrollViewer { Content = navigation, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
        // Content and the Save / Cancel bar.
        var right = new Grid();
        right.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(right, 2);
        root.Children.Add(right);
        var pages = new StackPanel { MaxWidth = 860, Margin = new Thickness(22, 18, 26, 10), HorizontalAlignment = HorizontalAlignment.Stretch };
        var scroll = new ScrollViewer { Content = pages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        right.Children.Add(scroll);
        var noResults = SettingsKit.Note("", 14);
        noResults.Visibility = Visibility.Collapsed;
        noResults.Margin = new Thickness(0, 8, 0, 0);
        var footer = new DockPanel { Margin = new Thickness(22, 12, 22, 4) };
        Grid.SetRow(footer, 1);
        right.Children.Add(footer);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);
        var cancel = new Button { Content = L.T("Vazgeç"), IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        actions.Children.Add(cancel);
        var save = new Button { Content = L.T("Kaydet"), IsDefault = true, Margin = new Thickness(0) };
        save.SetResourceReference(Control.BackgroundProperty, "Accent");
        save.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        actions.Children.Add(save);
        var error = SettingsKit.Note(L.T("Değişiklikler hemen önizlenir; Kaydet ile kalıcı olur. Klasör, hesap ve bakım işlemleri hemen uygulanır."));
        error.VerticalAlignment = VerticalAlignment.Center;
        error.Margin = new Thickness(0, 0, 16, 0);
        footer.Children.Add(error);
        // Sections build their groups; each group goes to the category it names.
        var appearance = BuildAppearanceSettings(dialog, valid => save.IsEnabled = valid);
        var panel = BuildPanelSettings(dialog);
        var library = BuildLibrarySettings();
        UseLiveSettingsColors(panel.View);
        var photoSettings = BuildArtistPhotoSettings();
        var audioSettings = BuildAudioSettings(dialog);
        var equalizerSettings = BuildEqualizerSettings(dialog);
        var lyricsSettings = BuildLyricsSettings();
        var layoutSettings = BuildInterfaceSettings("layout");
        var typeSettings = BuildInterfaceSettings("typography");
        var playerSettings = BuildInterfaceSettings("player");
        var desktopSettings = BuildDesktopPlayerSettings();
        var views = new FrameworkElement[] { appearance.View, audioSettings.View, desktopSettings.View, typeSettings.View, BuildProfileSettings(dialog), layoutSettings.View, panel.View, playerSettings.View, equalizerSettings.View, library, photoSettings.View, lyricsSettings.View, BuildScrobbleSettings(dialog).View, BuildMaintenanceSettings(dialog).View };
        var groups = views.SelectMany(SettingsKit.TakeGroups).ToList();
        var pageViews = SettingsCategories.Select(c => new SettingsPage(c, groups.Where(g => g.Category == c.Id))).ToList();
        foreach (var page in pageViews)
            pages.Children.Add(page);
        pages.Children.Add(noResults);
        var buttons = new Dictionary<string, Button>();
        string current = categoryId;
        void Highlight(string? id)
        {
            foreach (var pair in buttons)
            { bool selected = pair.Key == id; pair.Value.SetResourceReference(Control.BackgroundProperty, selected ? "Accent" : "NavigationSurface"); pair.Value.SetResourceReference(Control.ForegroundProperty, selected ? "OnAccent" : "Ink"); AutomationProperties.SetItemStatus(pair.Value, selected ? L.T("seçili") : ""); }
        }
        void Select(string id, string group = "")
        {
            if (search.Text.Length > 0)
                search.Text = "";
            current = id;
            foreach (var page in pageViews)
                page.Visibility = Visible(page.Category.Id == id);
            Highlight(id);
            scroll.ScrollToTop();
            if (group.Length > 0 && pageViews.SelectMany(p => p.AllGroups).FirstOrDefault(g => g.Key == group) is { } target)
            {
                if (target.Advanced && target.Parent is Panel { Parent: SettingsAdvanced advanced })
                    advanced.Expanded = true;
                dialog.Dispatcher.BeginInvoke(() => { scroll.UpdateLayout(); target.BringIntoView(new Rect(0, 0, target.ActualWidth, Math.Min(target.ActualHeight, scroll.ViewportHeight))); }, System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
        foreach (var category in SettingsCategories)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = new SvgIcon { Icon = category.Icon, Style = (Style)FindResource("NavIcon") };
            content.Children.Add(icon);
            content.Children.Add(new TextBlock { Text = L.T(category.Title), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var button = new Button { Content = content, Style = (Style)FindResource("NavButton"), Margin = new Thickness(0, 0, 0, 6), ToolTip = L.T(category.Summary) };
            AutomationProperties.SetAutomationId(button, "SettingsNav_" + category.Id);
            AutomationProperties.SetName(button, L.T(category.Title));
            AutomationProperties.SetHelpText(button, L.T(category.Summary));
            buttons[category.Id] = button;
            navigation.Children.Add(button);
            string id = category.Id;
            button.Click += (_, _) => Select(id);
        }
        // Search shows every matching setting from all categories at once.
        var openAdvanced = new Dictionary<SettingsAdvanced, bool>();
        search.TextChanged += (_, _) =>
        {
            string query = search.Text.Trim();
            placeholder.Visibility = Visible(search.Text.Length == 0);
            if (query.Length == 0)
            {
                foreach (var page in pageViews)
                { foreach (var group in page.AllGroups) { foreach (var row in group.Rows.Children.OfType<SettingsRow>()) row.Visibility = Visibility.Visible; group.Visibility = Visibility.Visible; group.UpdateDividers(); } if (page.Advanced != null) { page.Advanced.Visibility = Visibility.Visible; if (openAdvanced.TryGetValue(page.Advanced, out bool was)) page.Advanced.Expanded = was; } }
                openAdvanced.Clear();
                noResults.Visibility = Visibility.Collapsed;
                foreach (var page in pageViews)
                    page.Visibility = Visible(page.Category.Id == current);
                Highlight(current);
                return;
            }
            int found = 0;
            foreach (var page in pageViews)
            {
                bool any = false;
                foreach (var group in page.AllGroups)
                {
                    bool title = SearchText.Contains(group.Title, query);
                    foreach (var row in group.Rows.Children.OfType<SettingsRow>())
                        row.Visibility = Visible(title || SearchText.Contains(row.SearchText, query));
                    group.UpdateDividers();
                    group.Visibility = Visible(group.HasVisibleRows);
                    if (group.HasVisibleRows)
                    { any = true; found += group.Rows.Children.OfType<SettingsRow>().Count(r => r.Visibility == Visibility.Visible); }
                }
                if (page.Advanced != null)
                { if (!openAdvanced.ContainsKey(page.Advanced)) openAdvanced[page.Advanced] = page.Advanced.Expanded; bool inside = page.Advanced.Body.Children.OfType<SettingsGroup>().Any(g => g.Visibility == Visibility.Visible); page.Advanced.Expanded = inside; page.Advanced.Visibility = Visible(inside); }
                page.Visibility = Visible(any);
            }
            Highlight(null);
            noResults.Text = L.F("“{0}” için ayar bulunamadı.", query);
            noResults.Visibility = Visible(found == 0);
            scroll.ScrollToTop();
        };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); search.SelectAll(); e.Handled = true; } };
        dialog.Tag = (Action<string, string>)((id, group) => Select(id, group));
        Select(categoryId, groupKey);
        UpdateNavigation();
        bool committed = false;
        save.Click += (_, _) => { if (!appearance.IsValid()) { Select("appearance"); return; } if (!audioSettings.IsValid()) { Select("audio"); return; } if (!equalizerSettings.IsValid()) { Select("equalizer"); return; } try { layoutSettings.Save(); typeSettings.Save(); playerSettings.Save(); desktopSettings.Save(); photoSettings.Save(); audioSettings.Save(); equalizerSettings.Save(); panel.Save(); lyricsSettings.Save(); appearance.Save(); InterfaceSettings.Current.VisualizerMode = Scope.Mode; InterfaceSettings.Current.Save(InterfaceSettings.Path); new VisualizerPreferences { Mode = Scope.Mode }.Save(Path.Combine(Paths.Data, "visualizer.json")); committed = true; dialog.Close(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error.Text = L.T("Ayarlar kaydedilemedi: ") + ex.Message; error.SetResourceReference(TextBlock.ForegroundProperty, "Accent"); } };
        // Modeless: the library stays usable, so changes can be tried anywhere in
        // the app before saving. Closing without saving still reverts the preview.
        dialog.Closed += (_, _) => { foreach (var stop in interfaceEditorCleanup) stop(); if (!committed && !closed) { panel.Cancel(); appearance.Cancel(); equalizerSettings.Cancel(); InterfaceSettings.Current = originalInterface.Copy(); ApplyInterfacePreferences(); Scope.Mode = originalVisualizer; InterfaceSettings.Current.VisualizerMode = originalInterface.VisualizerMode; renderedAlbum = ""; if (libraryReady) RefreshView(); } settingsOriginalInterface = null; appearanceEditorRefresh = null; interfaceEditorRefresh.Clear(); interfaceEditorCleanup.Clear(); settingsWindow = null; ReleaseLibrarySettings(); ReleaseLyricsSettings(); ReleaseScrobbleSettings(); if (!closed) { UpdateNavigation(); Activate(); } };
        dialog.Show();
    }
    void UseLiveSettingsColors(DependencyObject node)
    {
        var property = node is TextBlock ? TextBlock.ForegroundProperty : node is Control ? Control.ForegroundProperty : null;
        if (property != null && node is FrameworkElement element && node.ReadLocalValue(property) is Brush brush)
            foreach (string key in new[] { "Ink", "Muted", "Accent" })
                if (ReferenceEquals(brush, FindResource(key)))
                { element.SetResourceReference(property, key); break; }
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            UseLiveSettingsColors(child);
    }
}
