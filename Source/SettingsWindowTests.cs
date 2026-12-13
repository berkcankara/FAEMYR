using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
namespace Faemyr;
// The settings window is modeless: the library stays usable while settings
// are open, so changes can be tried anywhere before saving or cancelling.
public static class SettingsWindowTests
{
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static object? Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static IEnumerable<DependencyObject> Nodes(DependencyObject node) { yield return node; foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) foreach (var item in Nodes(child)) yield return item; }
    static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        try
        {
            var tracks = Enumerable.Range(1, 6).Select(i => { string path = Path.Combine(directory, $"t{i}.flac"); File.WriteAllText(path, "Metadata fixture, never decoded or played."); return new Track { Path = path, Title = "Track " + i, Artist = i < 4 ? "Alpha" : "Beta", AlbumArtist = i < 4 ? "Alpha" : "Beta", Album = i < 4 ? "One" : "Two", Number = (uint)i, Seconds = 60, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" }; }).ToList();
            using (var db = new LibraryStore())
                db.SaveMany(tracks);
            PlayerJson.Write(Path.Combine(Paths.Data, "session.json"), new PlayerSession { View = "albums" });
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false };
            window.Show();
            for (int i = 0; i < 400 && !Field<bool>(window, "sessionReady"); i++)
                await Task.Delay(10);
            window.UpdateLayout();
            double originalSidebar = InterfaceSettings.Current.SidebarWidth;
            // A modal dialog would block here until closed; a timer guarantees the test cannot hang.
            var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            guard.Tick += (_, _) => { guard.Stop(); Field<Window?>(window, "settingsWindow")?.Close(); };
            guard.Start();
            var watch = Stopwatch.StartNew();
            Call(window, "OpenSettings", "layout");
            double openMs = watch.Elapsed.TotalMilliseconds;
            guard.Stop();
            var dialog = Field<Window?>(window, "settingsWindow");
            Check(dialog != null && dialog.IsVisible && openMs < 2000 && ReferenceEquals(dialog.Owner, window), "Opening settings returns at once and keeps the window owned by the player", new { openMs });
            var hwnd = new WindowInteropHelper(window).Handle;
            Check(IsWindowEnabled(hwnd) && window.IsEnabled, "Windows does not disable the player while settings are open");
            // Try a layout change, then browse the library with the preview applied.
            var slider = Nodes(dialog!).OfType<Slider>().Single(s => AutomationProperties.GetName(s) == "Sol menü genişliği");
            slider.Value = 230;
            await Task.Delay(150);
            window.UpdateLayout();
            Check(Field<Grid>(window, "WindowRoot").ColumnDefinitions[0].ActualWidth == 230, "Settings preview applies to the player immediately");
            Click(Field<Button>(window, "NavArtists"));
            window.UpdateLayout();
            Check(Field<string>(window, "view") == "artists" && Field<Grid>(window, "WindowRoot").ColumnDefinitions[0].ActualWidth == 230 && dialog!.IsVisible, "The library can be browsed while settings stay open, with the preview applied");
            Check(Field<Button>(window, "NavArtists").Background == Application.Current.Resources["Accent"] && Field<Button>(window, "NavSettings").Background != Application.Current.Resources["Accent"], "The sidebar highlights the page being browsed");
            Check(Field<Button>(window, "BackButton").IsEnabled, "Back is available while settings are open");
            Call(window, "NavigateBack");
            Check(Field<string>(window, "view") == "albums", "Back navigation works while settings are open");
            Call(window, "EnterFullscreenPlayer");
            Check(Field<bool>(window, "fullscreenPlayer") && dialog!.IsVisible, "Fullscreen can be tried while settings are open");
            Call(window, "ExitFullscreenPlayer");
            Click(Nodes(dialog!).OfType<Button>().Single(b => Equals(b.Content, "Vazgeç")));
            window.UpdateLayout();
            Check(!dialog!.IsVisible && Field<Window?>(window, "settingsWindow") == null && InterfaceSettings.Current.SidebarWidth == originalSidebar, "Cancel closes settings and reverts the preview", new { InterfaceSettings.Current.SidebarWidth, originalSidebar });
            Call(window, "OpenSettings", "layout");
            dialog = Field<Window?>(window, "settingsWindow");
            Nodes(dialog!).OfType<Slider>().Single(s => AutomationProperties.GetName(s) == "Sol menü genişliği").Value = 240;
            await Task.Delay(150);
            Click(Field<Button>(window, "NavTracks"));
            Click(Nodes(dialog!).OfType<Button>().Single(b => Equals(b.Content, "Kaydet")));
            window.UpdateLayout();
            Check(!dialog!.IsVisible && Field<Window?>(window, "settingsWindow") == null && InterfaceSettings.Current.SidebarWidth == 240 && InterfacePreferences.Load(InterfaceSettings.Path).SidebarWidth == 240 && Field<string>(window, "view") == "tracks", "Save closes settings, keeps the change and the page the user moved to");
            Call(window, "OpenSettings", "appearance");
            Call(window, "OpenSettings", "audio");
            Check(Application.Current.Windows.OfType<Window>().Count(w => w.Title == "Faemyr — Ayarlar") == 1, "Opening settings again reuses the open window");
            // The redesigned window: nine categories, aliases for older section names, search.
            dialog = Field<Window?>(window, "settingsWindow");
            dialog!.UpdateLayout();
            string[] categories = ["general", "appearance", "layout", "player", "audio", "equalizer", "library", "accounts", "maintenance"];
            var navigation = Nodes(dialog).OfType<Button>().Select(b => AutomationProperties.GetAutomationId(b)).Where(id => id.StartsWith("SettingsNav_")).Select(id => id[12..]).ToArray();
            Check(navigation.SequenceEqual(categories), "Settings has nine categories in order", new { navigation });
            var pages = Nodes(dialog).OfType<SettingsPage>().ToList();
            string Shown() => string.Join(",", pages.Where(p => p.Visibility == Visibility.Visible).Select(p => p.Category.Id));
            var groups = pages.SelectMany(p => p.AllGroups.Select(g => (p, g))).ToList();
            Check(groups.Count >= 30 && groups.All(x => x.g.Category == x.p.Category.Id) && pages.All(p => p.AllGroups.Any()), "Every section's groups land in the category they name and no category is empty", new { groups = groups.Count });
            var audioPage = pages.Single(p => p.Category.Id == "audio");
            Check(Shown() == "audio" && audioPage.Advanced is { Expanded: false } && audioPage.Advanced.Body.Children.OfType<SettingsGroup>().Any(g => g.Key == "dsd"), "Rarely needed audio settings start in a closed Advanced part", new { shown = Shown() });
            Call(window, "OpenSettings", "panel");
            Check(Shown() == "layout", "An older section name (right panel) opens the category that now holds it", new { shown = Shown() });
            Call(window, "OpenSettings", "scrobbling");
            Check(Shown() == "accounts", "Scrobbling opens the Accounts category", new { shown = Shown() });
            var search = Nodes(dialog).OfType<TextBox>().Single(t => AutomationProperties.GetAutomationId(t) == "SettingsSearch");
            List<SettingsRow> Rows() => pages.SelectMany(p => p.AllGroups).Where(g => g.Visibility == Visibility.Visible).SelectMany(g => g.Rows.Children.OfType<SettingsRow>()).Where(r => r.Visibility == Visibility.Visible).ToList();
            search.Text = "crossfade";
            var rows = Rows();
            Check(Shown() == "audio" && rows.Count >= 1 && rows.All(r => r.SearchText.Contains("Crossfade", StringComparison.OrdinalIgnoreCase)), "Search narrows the window to the matching settings", new { shown = Shown(), rows = rows.Count });
            search.Text = "sıfırla";
            Check(Shown().Split(',').Length >= 3 && Rows().Count >= 3, "Search shows matches from every category at once", new { shown = Shown() });
            search.Text = "ASIO Native";
            Check(Shown() == "audio" && audioPage.Advanced!.Expanded, "Search opens Advanced when a match is inside it", new { shown = Shown() });
            search.Text = "qqqzzz";
            var none = Nodes(dialog).OfType<TextBlock>().FirstOrDefault(t => t.Text.Contains("qqqzzz"));
            Check(Shown() == "" && none is { Visibility: Visibility.Visible }, "Search says when nothing matches");
            search.Text = "";
            Check(Shown() == "accounts" && !audioPage.Advanced!.Expanded && pages.SelectMany(p => p.AllGroups).All(g => g.Visibility == Visibility.Visible), "Clearing the search restores the category and closed Advanced parts", new { shown = Shown() });
            // A music folder that cannot be reached is marked, a present one is not.
            string presentRoot = Path.Combine(directory, "Present Music"), missingRoot = Path.Combine(directory, "Disconnected Music");
            Directory.CreateDirectory(presentRoot);
            var libraryStore = Field<LibraryStore>(window, "store");
            libraryStore.AddRoot(presentRoot);
            libraryStore.AddRoot(missingRoot);
            Field<Window?>(window, "settingsWindow")?.Close();
            Call(window, "OpenSettings", "library");
            var libraryDialog = Field<Window?>(window, "settingsWindow");
            bool Marked(string root) => Nodes(libraryDialog!).OfType<ItemsControl>().Where(c => AutomationProperties.GetAutomationId(c) == "LibraryRoots").SelectMany(c => c.Items.OfType<StackPanel>()).Where(p => p.Children.OfType<TextBlock>().FirstOrDefault()?.Text == root).SelectMany(p => p.Children.OfType<TextBlock>()).Any(t => (t.Tag as string) == "LibraryRootMissing" && t.Visibility == Visibility.Visible);
            for (int i = 0; i < 100 && !Marked(missingRoot); i++)
                await Task.Delay(20);
            Check(libraryDialog != null && Marked(missingRoot) && !Marked(presentRoot) && Directory.Exists(presentRoot) && libraryStore.Roots().Contains(missingRoot), "Settings marks a music folder that cannot be reached, and keeps it in the library");
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Settings window tests never open audio output");
            dialog = Field<Window?>(window, "settingsWindow");
            Exception? closing = null;
            try
            { window.Close(); }
            catch (Exception ex) { closing = ex; }
            window = null;
            Check(closing == null && !dialog!.IsVisible && !Application.Current.Windows.OfType<Window>().Any(w => w.Title == "Faemyr — Ayarlar"), "Closing the player with settings open closes both without errors", new { closing = closing?.Message });
        }
        finally { window?.Close(); }
        await File.WriteAllTextAsync(Path.Combine(directory, "settings-window-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Settings window tests failed; see settings-window-results.json");
    }
}
