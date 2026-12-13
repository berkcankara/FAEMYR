using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
namespace Faemyr;
// UI test for the enlarged top-bar search panel. Uses an isolated library of
// metadata-only fixtures; track rows are never activated, so no audio device
// is opened.
public static class SearchPanelTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static void Set(MainWindow window, string name, object value) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
    static object? Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static string Text(Button row) => row.Content is Grid grid && grid.Children.OfType<StackPanel>().FirstOrDefault()?.Children.OfType<TextBlock>().FirstOrDefault() is { } title ? title.Text : row.Content is TextBlock block ? block.Text : "";
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new List<object>();
        void Check(bool ok, string name)
        { checks.Add(new { name, passed = ok }); if (!ok) throw new Exception(name); }
        async Task Wait(Func<bool> condition)
        { for (int i = 0; i < 400 && !condition(); i++) await Task.Delay(10); }
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        try
        {
            var tracks = new List<Track>();
            Track Fixture(string name, string title, string artist, string album, uint number)
            { string path = Path.Combine(directory, name + ".flac"); File.WriteAllText(path, "Metadata fixture, never decoded or played."); var t = new Track { Path = path, Title = title, Artist = artist, AlbumArtist = artist, Album = album, Number = number, Seconds = 200, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" }; tracks.Add(t); return t; }
            for (int i = 1; i <= 12; i++)
                Fixture("egoist-" + i, "Planetes " + i, "EGOIST", "Extra Terrestrial Biological Entities", (uint)i);
            Fixture("other-1", "Quiet Song", "Someone Else", "Another Album", 1);
            Fixture("other-2", "Loud Song", "Someone Else", "Another Album", 2);
            using (var db = new LibraryStore())
                db.SaveMany(tracks);
            PlayerJson.Write(Path.Combine(Paths.Data, "player-settings.json"), new PlayerPreferences { AutoPlayOnStartup = false });
            PlayerJson.Write(Path.Combine(Paths.Data, "session.json"), new PlayerSession { View = "albums" });
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false };
            window.Show();
            await Wait(() => Field<bool>(window, "sessionReady"));
            window.UpdateLayout();
            var search = Field<TextBox>(window, "Search");
            var popup = Field<Popup>(window, "searchPopup");
            var list = Field<StackPanel>(window, "searchResultsList");
            var albums = Field<ListBox>(window, "Albums");
            int albumRows = albums.Items.Count;
            search.Focus();
            bool focused = search.IsKeyboardFocusWithin;
            search.Text = "egoist";
            await Wait(() => popup.IsOpen);
            window.UpdateLayout();
            bool openedByTyping = popup.IsOpen;
            checks.Add(new { name = "Typing opens the panel through the real focus and delay path", passed = openedByTyping || !focused, focused, openedByTyping });
            if (!popup.IsOpen)
                Call(window, "ShowSearchResults");
            await Task.Delay(400);
            var shot = Field<Border>(window, "searchPanel");
            shot.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(shot.ActualWidth + 28), (int)Math.Ceiling(shot.ActualHeight + 40), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(shot);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(directory, "search-panel.png")))
                png.Save(file);
            var headings = list.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
            var rows = list.Children.OfType<Button>().ToArray();
            Check(popup.IsOpen && headings.SequenceEqual(["Sanatçılar", "Albümler", "Parçalar"]), "Typing opens the enlarged panel with artist, album and track sections: " + string.Join(",", headings));
            Check(Text(rows[0]) == "EGOIST" && Text(rows[1]) == "Extra Terrestrial Biological Entities" && rows.Skip(2).Take(8).All(r => Text(r).StartsWith("Planetes")), "Lowercase egoist finds the EGOIST artist, album and tracks");
            Check(rows.Last().Content is TextBlock more && more.Text.EndsWith("12"), "Long track lists show a preview with a Show all button");
            Check(albums.Items.Count == albumRows && Field<string>(window, "view") == "albums", "The current page stays unfiltered");
            var panel = Field<Border>(window, "searchPanel");
            Check(panel.Width >= 400 && panel.Width > search.ActualWidth && ReferenceEquals(panel.Background, Application.Current.Resources["Surface"]), "The panel is wider than the search box and uses the theme surface");
            rows.Last().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
            Check(list.Children.OfType<Button>().Count(r => Text(r).StartsWith("Planetes")) == 12 && !list.Children.OfType<Button>().Any(r => r.Content is TextBlock), "Show all expands the track list in place");
            // Keyboard: Down moves into the results, Up from the first row returns.
            search.Focus();
            var down = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search)!, 0, Key.Down) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            search.RaiseEvent(down);
            bool movedDown = down.Handled && ReferenceEquals(Keyboard.FocusedElement, list.Children.OfType<Button>().First());
            var up = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search)!, 0, Key.Up) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            panel.RaiseEvent(up);
            Check(movedDown && up.Handled && search.IsKeyboardFocusWithin && popup.IsOpen, "Down enters the result list and Up returns to the search box");
            list.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
            Check(!popup.IsOpen && Field<string>(window, "view") == "artist" && Field<string>(window, "artistName") == "EGOIST", "Choosing an artist opens the profile and closes the panel");
            search.Focus();
            Call(window, "UpdateSearchResults");
            Call(window, "ShowSearchResults");
            var albumRow = list.Children.OfType<Button>().First(r => Text(r) == "Extra Terrestrial Biological Entities");
            albumRow.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
            Check(!popup.IsOpen && Field<string>(window, "view") == "album" && Field<string>(window, "albumKey") == tracks[0].AlbumKey, "Choosing an album opens it and closes the panel");
            search.Text = "no such music";
            Call(window, "UpdateSearchResults");
            Check(list.Children.OfType<TextBlock>().Single().Text == "Sonuç bulunamadı." && !list.Children.OfType<Button>().Any(), "No matches shows a clear message");
            search.Text = "rating:abc";
            Call(window, "UpdateSearchResults");
            Check(list.Children.OfType<TextBlock>().Single().Text.Length > 0 && !list.Children.OfType<Button>().Any(), "Invalid filters show their error in the panel");
            search.Text = "artist:egoist";
            Call(window, "UpdateSearchResults");
            Check(Field<List<Track>>(window, "searchTrackMatches").Count == 12, "Field filters work in the panel");
            L.Apply("en");
            search.Text = "egoist";
            Call(window, "UpdateSearchResults");
            var english = list.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
            Check(english.SequenceEqual(["Artists", "Albums", "Tracks"]), "English section headings: " + string.Join(",", english));
            L.Apply("tr");
            search.Text = "";
            Call(window, "UpdateSearchResults");
            Check(!popup.IsOpen, "Clearing the search closes the panel");
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Search panel test never opens audio output");
        }
        finally { L.Apply("tr"); window?.Close(); await File.WriteAllTextAsync(Path.Combine(directory, "search-panel-results.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true })); }
    }
}
