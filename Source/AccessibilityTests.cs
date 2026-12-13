using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
namespace Faemyr;

// Offline: every interactive control in the main views, settings and the
// alternate players has a name a screen reader can announce, in Turkish and
// English; the main window can be used with the keyboard alone; Windows high
// contrast replaces the palette. Never opens an audio device or plays.
public static class AccessibilityTests
{
    static T Field<T>(MainWindow owner, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
    static void Set(MainWindow owner, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(owner, value);
    static object? Call(MainWindow owner, string name, params object?[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, args);
    static async Task Wait(Func<bool> ready) { for (int i = 0; i < 1000; i++) { if (ready()) return; await Task.Delay(10); } throw new Exception("Accessibility test timeout"); }
    static IEnumerable<DependencyObject> Visual(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Visual(child)) yield return nested; }
    }
    // Parts of a control's own template (scroll bars, slider tracks, the combo
    // box toggle, the grid's filler header) are not separate controls.
    static bool TemplatePart(FrameworkElement e) => e.TemplatedParent is ScrollBar or Slider or ComboBox or Thumb || e is Thumb || e is RepeatButton { Focusable: false } || e.Name == "PART_FillerColumnHeader";
    static bool Interactive(FrameworkElement e) => e is ButtonBase or Slider or ComboBox or TextBoxBase or PasswordBox or StarRating;
    static string Name(FrameworkElement e) { try { return UIElementAutomationPeer.CreatePeerForElement(e)?.GetName() ?? ""; } catch (InvalidOperationException) { return ""; } }
    static string Describe(FrameworkElement e)
    {
        string id = AutomationProperties.GetAutomationId(e);
        string tip = e.ToolTip as string ?? "";
        string parent = "";
        for (var p = VisualTreeHelper.GetParent(e); p != null; p = VisualTreeHelper.GetParent(p))
            if (p is FrameworkElement f && f.Name.Length > 0)
            { parent = f.Name; break; }
        return $"{e.GetType().Name} name={e.Name} id={id} tip={tip} in={parent}";
    }
    static IEnumerable<FrameworkElement> Controls(DependencyObject root) => Visual(root).OfType<FrameworkElement>().Where(e => Interactive(e) && e.IsVisible && !TemplatePart(e));
    static List<string> Unnamed(DependencyObject root) => Controls(root).Where(e => Name(e).Trim().Length == 0).Select(Describe).Distinct().ToList();
    static readonly char[] TurkishLetters = "çğıöşüÇĞİÖŞÜ".ToCharArray();
    static List<string> TurkishInEnglish(DependencyObject root) => Controls(root).Select(e => (e, name: Name(e))).Where(p => p.name.IndexOfAny(TurkishLetters) >= 0).Select(p => Describe(p.e) + " => " + p.name).Distinct().ToList();
    static double Luminance(Color c) { static double L(byte v) { double s = v / 255.0; return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4); } return .2126 * L(c.R) + .7152 * L(c.G) + .0722 * L(c.B); }
    static double Contrast(Color a, Color b) { double x = Luminance(a), y = Luminance(b); return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05); }
    static Color Brush(string key) => ((SolidColorBrush)Application.Current.Resources[key]).Color;
    // A key press through the same input pipeline as the keyboard: preview,
    // the control's own handling, then WPF's Tab and arrow navigation.
    static void Press(Window window, Key key)
    {
        var source = PresentationSource.FromVisual(window)!;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = Keyboard.FocusedElement };
        // WPF raises KeyDown itself after an unhandled PreviewKeyDown.
        InputManager.Current.ProcessInput(preview);

    }
    static string Label(object? focused) => focused switch { FrameworkElement e => Name(e) is { Length: > 0 } n ? n : e.Name.Length > 0 ? e.Name : e.GetType().Name, ContentElement c => c.GetType().Name + ":" + (ContentElementAutomationPeer.CreatePeerForElement(c)?.GetName() ?? ""), null => "(none)", _ => focused.GetType().Name };

    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new List<object>();
        bool allPassed = true;
        void Check(bool value, string name, object? details = null)
        { checks.Add(new { name, passed = value, details }); allPassed &= value; File.WriteAllText(Path.Combine(directory, "accessibility-progress.txt"), checks.Count + " checks; last: " + name); }
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        try
        {
            // ---- Built-in theme contrast (WCAG: 4.5:1 for normal text) --------------
            foreach (var theme in Themes.Choices.Select(t => t.Id))
            {
                Themes.Apply(theme);
                double ink = Math.Min(Contrast(Brush("Ink"), Brush("Canvas")), Contrast(Brush("Ink"), Brush("Surface"))), muted = Math.Min(Contrast(Brush("Muted"), Brush("Canvas")), Contrast(Brush("Muted"), Brush("Surface")));
                Check(ink >= 7 && muted >= 4.5, $"Theme {theme}: text and secondary text meet WCAG contrast on the canvas and surfaces", new { ink = Math.Round(ink, 2), muted = Math.Round(muted, 2) });
            }
            Themes.Apply("dark");

            // ---- Library with enough albums to scroll the gallery -------------------
            var tracks = new List<Track>();
            for (int album = 1; album <= 60; album++)
                for (int n = 1; n <= 2; n++)
                {
                    string path = Path.Combine(directory, $"a{album:00}-{n}.flac");
                    File.WriteAllText(path, "Metadata fixture, never decoded or played.");
                    string artist = album % 2 == 0 ? "Beta" : "Alpha";
                    tracks.Add(new Track { Path = path, Title = $"Track {album}-{n}", Artist = artist, AlbumArtist = artist, Album = $"Album {album:00}", Number = (uint)n, Seconds = 60, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac", Fields = [new("Vorbis / GENRE", album % 2 == 0 ? "Rock" : "Jazz"), new("Vorbis / DATE", (1960 + album).ToString())] });
                }
            using (var db = new LibraryStore())
                db.SaveMany(tracks);
            Environment.SetEnvironmentVariable("FAEMYR_ARTIST_PHOTOS_OFFLINE", "1");
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1600, Height = 900 };
            window.Show();
            await Wait(() => Field<bool>(window, "libraryReady") && Field<bool>(window, "sessionReady"));
            window.Activate();
            var library = Field<List<Track>>(window, "library");
            Call(window, "SavePlaylistDraft", new LocalPlaylist { Name = "Mix", Tracks = [library[0].Path, library[8].Path] }, null);
            var playlist = Field<PlaylistStore>(window, "playlists").Items[0];
            var queue = Field<List<Track>>(window, "queue");
            queue.AddRange(library.Take(4));
            Set(window, "queueIndex", 0);
            Set(window, "now", library[0]);
            void View(string v)
            { Set(window!, "view", v); Call(window!, "RefreshView"); window!.UpdateLayout(); }
            var screens = new (string Name, Action Show)[]{
    ("albums",()=>View("albums")),("album",()=>{Set(window!,"albumKey",library[0].AlbumKey);View("album");}),("artists",()=>View("artists")),
    ("artist",()=>{Call(window!,"OpenArtist","Alpha");window!.UpdateLayout();}),("tracks",()=>View("tracks")),("browse",()=>View("browse")),("favorites",()=>View("favorites")),
    ("playlists",()=>View("playlists")),("playlist",()=>{Set(window!,"playlistId",playlist.Id);View("playlist");}),("queue",()=>View("queue")),("stats",()=>View("stats"))};
            string[] sections = ["general", "appearance", "layout", "player", "audio", "equalizer", "library", "accounts", "maintenance"];
            async Task<Dictionary<string, List<string>>> Audit(Func<DependencyObject, List<string>> rule)
            {
                var found = new Dictionary<string, List<string>>();
                foreach (var (name, show) in screens)
                { show(); await Task.Delay(20); window!.UpdateLayout(); var list = rule(window); if (list.Count > 0) found[name] = list; }
                View("albums");
                Call(window!, "OpenSettings", "appearance");
                var settings = Field<Window?>(window!, "settingsWindow")!;
                settings.UpdateLayout();
                foreach (var section in sections)
                {
                    Visual(settings).OfType<Button>().First(b => AutomationProperties.GetAutomationId(b) == "SettingsNav_" + section).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    settings.UpdateLayout();
                    var list = rule(settings);
                    if (list.Count > 0)
                        found["settings/" + section] = list;
                }
                settings.Close();
                Call(window!, "EnterFullscreenPlayer");
                window!.UpdateLayout();
                var full = rule(window);
                if (full.Count > 0)
                    found["fullscreen"] = full;
                Call(window!, "ExitFullscreenPlayer");
                Call(window!, "ToggleMiniPlayer");
                var mini = Application.Current.Windows.OfType<MiniPlayerWindow>().Single();
                mini.UpdateLayout();
                var small = rule(mini);
                if (small.Count > 0)
                    found["mini"] = small;
                Call(window!, "ToggleMiniPlayer");
                return found;
            }

            // ---- Names ---------------------------------------------------------------
            var unnamed = await Audit(Unnamed);
            Check(unnamed.Count == 0, "Every button, slider, list box, text box and rating in all pages, settings sections, fullscreen and the mini player has a screen reader name (Turkish)", unnamed);


            // ---- Track rows and ratings ----------------------------------------------
            View("tracks");
            await Task.Delay(30);
            window.UpdateLayout();
            var grid = Field<DataGrid>(window, "Tracks");
            var gridPeer = (DataGridAutomationPeer)UIElementAutomationPeer.CreatePeerForElement(grid);
            var rowNames = gridPeer.GetChildren()!.Where(p => p.GetAutomationControlType() == AutomationControlType.DataItem).Select(p => p.GetName()).Take(3).ToList();
            Check(rowNames.Count == 3 && rowNames[0] == "Track 1-1, Alpha, Album 01, 1:00" && rowNames.All(n => !n.Contains("Faemyr.")), "Track rows read title, artist, album and duration instead of a type name", rowNames);
            var current = library.First(t => t.Title == "Track 1-1");
            current.IsCurrent = true;
            Check(current.AccessibleName.EndsWith(", şu an çalıyor"), "The playing track says so", current.AccessibleName);
            current.IsCurrent = false;
            var rating = Visual(grid).OfType<StarRating>().First(s => s.IsVisible);
            var ratingPeer = UIElementAutomationPeer.CreatePeerForElement(rating)!;
            var range = (IRangeValueProvider)ratingPeer.GetPattern(PatternInterface.RangeValue)!;
            int requested = -1;
            RoutedEventHandler onRating = (_, e) => requested = ((RatingRequestedEventArgs)e).Rating;
            rating.AddHandler(StarRating.RatingRequestedEvent, onRating);
            range.SetValue(4);
            rating.RemoveHandler(StarRating.RatingRequestedEvent, onRating);
            Check(ratingPeer.GetAutomationControlType() == AutomationControlType.Slider && ratingPeer.GetName() == "Parça yıldızı" && range.Minimum == 0 && range.Maximum == 5 && range.Value == rating.Value && requested == 4 && ratingPeer.IsKeyboardFocusable(), "Star ratings are a 0–5 slider for screen readers and can be set through it", new { name = ratingPeer.GetName(), requested });
            var favorite = Visual(grid).OfType<Button>().First(b => b.Style == window.FindResource("FavoriteIconButton") && b.IsVisible);
            Check(Name(favorite) == "Favorilere ekle", "The favourite button names its action", Name(favorite));

            // ---- Focus rings ---------------------------------------------------------
            View("albums");
            window.UpdateLayout();
            var card = Visual(Field<FrameworkElement>(window, "MainContent")).OfType<Button>().First(b => b.IsVisible && Name(b) == "Album 01");
            var ringed = new (string, FrameworkElement)[] { ("play", Field<Button>(window, "PlayButton")), ("navigation", Field<Button>(window, "NavAlbums")), ("album card", card), ("seek", Field<Slider>(window, "Seek")), ("favourite", favorite) };
            var missingRing = ringed.Where(p => p.Item2.FocusVisualStyle == null).Select(p => p.Item1).ToList();
            Check(missingRing.Count == 0, "Buttons, cards and sliders draw a focus ring when reached with the keyboard", missingRing);

            // ---- Tab order -----------------------------------------------------------
            var start = Field<Button>(window, "NavAlbums");
            bool focused = start.Focus();
            var visited = new List<string>();
            var seen = new HashSet<object>();
            bool cycled = false;
            for (int i = 0; i < 500 && focused; i++)
            {
                var element = Keyboard.FocusedElement;
                if (element == null)
                    break;
                if (i > 0 && ReferenceEquals(element, start))
                { cycled = true; break; }
                if (seen.Add(element))
                    visited.Add(Label(element));
                Press(window, Key.Tab);
                window.UpdateLayout();
            }
            string[] expected = ["Albümler", "Sanatçılar", "Ayarlar", "Arşivde ara", "Album 01", "Oynat veya duraklat", "Parça konumu", "Ses seviyesi"];
            Check(focused && cycled && expected.All(visited.Contains), "Tab reaches the menu, search, albums and the player controls and comes back to the start", new { focused, cycled, count = visited.Count, missing = expected.Where(e => !visited.Contains(e)).ToList(), visited = visited.Take(80) });
            Check(visited.IndexOf("Ayarlar") == visited.IndexOf("İstatistikler") + 1 && !visited.Contains("Album 03") && visited.Count(v => v.StartsWith("Hyperlink:")) <= 1, "Settings follows the other menu items, and the album gallery is a single Tab stop (arrows move inside it)", visited);

            // ---- Gallery arrow keys through virtualized rows --------------------------
            card.Focus();
            var arrowPath = new List<string> { Label(Keyboard.FocusedElement) };
            for (int i = 0; i < 200; i++)
            { var before = Keyboard.FocusedElement; Press(window, Key.Down); window.UpdateLayout(); if (ReferenceEquals(before, Keyboard.FocusedElement)) break; arrowPath.Add(Label(Keyboard.FocusedElement)); }
            var gallery = Ancestor<ListBox>(Keyboard.FocusedElement as DependencyObject);
            var row = Ancestor<ListBoxItem>(Keyboard.FocusedElement as DependencyObject);
            int rowIndex = gallery == null || row == null ? -1 : gallery.ItemContainerGenerator.IndexFromContainer(row);
            Check(gallery != null && rowIndex == gallery.Items.Count - 1 && arrowPath[^1].StartsWith("Album "), "The Down arrow moves through the whole album gallery to its last row, scrolling rows into view", new { rowIndex, rows = gallery?.Items.Count, path = arrowPath });
            for (int i = 0; i < 200; i++)
            { var before = Keyboard.FocusedElement; Press(window, Key.Up); window.UpdateLayout(); if (ReferenceEquals(before, Keyboard.FocusedElement)) break; }
            Check(Label(Keyboard.FocusedElement) == "Album 01", "The Up arrow goes back to the first album", Label(Keyboard.FocusedElement));
            Press(window, Key.Right);
            window.UpdateLayout();
            Check(Label(Keyboard.FocusedElement) != "Album 01" && Label(Keyboard.FocusedElement).StartsWith("Album "), "The Right arrow moves to the next album card", Label(Keyboard.FocusedElement));

            // ---- F6 regions ----------------------------------------------------------
            start.Focus();
            var regionOrder = new List<string?>();
            for (int i = 0; i < 5; i++)
                regionOrder.Add((string?)Call(window, "MoveToRegion", 1));
            Check(regionOrder.SequenceEqual(new string?[] { "top", "content", "details", "player", "sidebar" }), "F6 moves from the menu to the top bar, page, right panel and player, then back", regionOrder);
            var back = (string?)Call(window, "MoveToRegion", -1);
            Check(back == "player" && Field<Button>(window, "PlayButton").IsKeyboardFocused, "Shift+F6 goes back to the player and focuses play", back);
            View("tracks");
            start.Focus();
            Call(window, "MoveToRegion", 1);
            var inGrid = (string?)Call(window, "MoveToRegion", 1);
            Check(inGrid == "content" && grid.IsKeyboardFocusWithin && grid.SelectedIndex >= 0, "On a track list F6 lands on a row, so arrows and Enter work at once", new { inGrid, grid.SelectedIndex });
            var search = Field<TextBox>(window, "Search");
            search.Focus();
            var keyHandler = typeof(MainWindow).GetMethod("TypingText", BindingFlags.NonPublic | BindingFlags.Static)!;
            Check((bool)keyHandler.Invoke(null, [search])! && !(bool)keyHandler.Invoke(null, [start])!, "Ctrl+Left and Ctrl+Right keep moving the caret while typing in a text box");
            Check(AutomationProperties.GetAcceleratorKey(Field<Button>(window, "PlayButton")) == "Ctrl+P", "The play button announces its shortcut");

            // ---- Navigation state ----------------------------------------------------
            View("artists");
            Check(AutomationProperties.GetItemStatus(Field<Button>(window, "NavArtists")) == "geçerli sayfa" && AutomationProperties.GetItemStatus(start) == "", "The current page is announced, not only colored");

            // ---- Windows high contrast ----------------------------------------------
            var darkCanvas = Brush("Canvas");
            Themes.HighContrastOverride = true;
            Themes.ApplyAppearance();
            // Track rows (plain, alternate, header, selected) sit on the window color, so their text keeps the contrast the user chose.
            bool system = Brush("Canvas") == SystemColors.WindowColor && Brush("Surface") == SystemColors.WindowColor && Brush("AlternateSurface") == SystemColors.WindowColor && Brush("HeaderSurface") == SystemColors.WindowColor && Brush("SelectedSurface") == SystemColors.WindowColor && Brush("GlassSurface") == SystemColors.WindowColor && Brush("Ink") == SystemColors.WindowTextColor && Brush("Muted") == SystemColors.WindowTextColor && Brush("Accent") == SystemColors.HighlightColor && Brush("OnAccent") == SystemColors.HighlightTextColor;
            bool opaque = Brush("ModuleSidebarSurface").A == 255 && Brush("GlassSurface").A == 255 && (double)Application.Current.Resources["ListBlurRadius"] == 0;
            bool outlines = ((Thickness)Application.Current.Resources["ControlOutlineThickness"]).Left == 1 && Brush("ControlOutline") == SystemColors.WindowTextColor && ((Thickness)Application.Current.Resources["SelectionOutlineThickness"]).Left == 2;
            Check(system && opaque && outlines, "High contrast takes every color from Windows, turns off translucency and blur and outlines buttons and selected rows", new { system, opaque, outlines });
            Set(window, "albumKey", library[0].AlbumKey);
            View("album");
            Call(window, "UpdatePageBackdrop");
            Check(!Field<bool>(window, "backdropVisible"), "High contrast hides the album artwork background");
            Call(window, "OpenSettings", "appearance");
            var contrastSettings = Field<Window?>(window, "settingsWindow")!;
            contrastSettings.UpdateLayout();
            Check(Visual(contrastSettings).OfType<TextBlock>().Any(t => AutomationProperties.GetAutomationId(t) == "HighContrastNotice" && t.IsVisible), "Appearance settings explain that Windows high contrast is in control");
            contrastSettings.Close();
            Themes.HighContrastOverride = false;
            Themes.ApplyAppearance();
            Check(Brush("Canvas") == darkCanvas && ((Thickness)Application.Current.Resources["ControlOutlineThickness"]).Left == 0, "Turning high contrast off restores the chosen theme");
            Themes.HighContrastOverride = null;

            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "The test never opened an audio device");

            // ---- English -------------------------------------------------------------
            // The language is chosen at startup, so the English audit uses a new window,
            // as a user switching language and restarting would see it.
            foreach (var w in Application.Current.Windows.OfType<Window>().ToList())
                w.Close();
            L.Apply("en");
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1600, Height = 900 };
            window.Show();
            await Wait(() => Field<bool>(window, "libraryReady") && Field<bool>(window, "sessionReady"));
            window.Activate();
            library = Field<List<Track>>(window, "library");
            queue = Field<List<Track>>(window, "queue");
            if (queue.Count == 0)
                queue.AddRange(library.Take(4));
            Set(window, "queueIndex", 0);
            Set(window, "now", library[0]);
            var english = await Audit(root => Unnamed(root).Concat(TurkishInEnglish(root)).ToList());
            Check(english.Count == 0, "In English every control has a name and none of them is left in Turkish", english);
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "The English window never opened an audio device either");
        }
        finally
        {
            Themes.HighContrastOverride = null;
            L.Apply("tr");
            foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w != window).ToList())
                w.Close();
            window?.Close();
            File.WriteAllText(Path.Combine(directory, "accessibility-results.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        if (!allPassed)
            throw new Exception("Accessibility tests failed; see accessibility-results.json");
    }
    static T? Ancestor<T>(DependencyObject? node) where T : DependencyObject { for (; node != null; node = VisualTreeHelper.GetParent(node)) if (node is T match) return match; return null; }
}
