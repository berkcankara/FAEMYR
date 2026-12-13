using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Faemyr;
// --page-play-test <dir>: the collection pages (albums, artists, browse and
// favorites) share one header with the album page's play button in the same
// place, and the button plays the page's tracks in a random order.
// Metadata-only fixtures in isolated data; the play request is intercepted
// before any audio device is opened.
public static class PagePlayTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static void Set(MainWindow window, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
    static void Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static void Snapshot(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var checks = new List<object>();
        bool failed = false;
        void Check(bool pass, string name, object? detail = null)
        { checks.Add(new { name, passed = pass, detail }); failed |= !pass; }
        MainWindow? window = null;
        try
        {
            string Cover(string name, Color color)
            {
                string cover = Path.Combine(directory, name + ".png");
                byte[] pixels = Enumerable.Range(0, 64 * 64).SelectMany(_ => new[] { color.B, color.G, color.R, (byte)255 }).ToArray();
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4)));
                using (var file = File.Create(cover))
                    png.Save(file);
                return cover;
            }
            var all = new List<Track>();
            string[] genres = ["Jazz", "Rock", "Ambient"];
            for (int a = 0; a < 9; a++)
            {
                string album = $"Album {a + 1}", artist = $"Artist {a % 4 + 1}";
                string cover = Cover(album, Color.FromRgb((byte)(60 + a * 20), (byte)(120 - a * 8), (byte)(200 - a * 15)));
                string folder = Path.Combine(directory, "music", artist, album);
                Directory.CreateDirectory(folder);
                for (int i = 1; i <= 4; i++)
                { string path = Path.Combine(folder, $"{i:00}.flac"); File.WriteAllText(path, "Metadata fixture; never played."); all.Add(new Track { Path = path, Title = $"{album} track {i}", Artist = artist, AlbumArtist = artist, Album = album, Fields = [new("Vorbis / GENRE", genres[a % 3]), new("Vorbis / DATE", (2000 + a).ToString())], Number = (uint)i, Seconds = 200, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac", Cover = cover, Modified = File.GetLastWriteTimeUtc(path).Ticks }); }
            }
            using (var db = new LibraryStore())
                db.SaveMany(all);
            PlayerJson.Write(Path.Combine(Paths.Data, "player-settings.json"), new PlayerPreferences { AutoPlayOnStartup = false });
            new InterfacePreferences { AlbumArtworkBackground = true, ShowWaveforms = false }.Save(InterfaceSettings.Path);
            InterfaceSettings.Current = InterfacePreferences.Load(InterfaceSettings.Path);
            InterfaceSettings.ApplyResources();
            Themes.Apply("oled");
            window = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Width = 1400, Height = 860 };
            window.Show();
            for (int i = 0; i < 400 && !Field<bool>(window, "sessionReady"); i++)
                await Task.Delay(10);
            var favorites = Field<FavoriteStore>(window, "favorites");
            foreach (var t in all.Where((_, i) => i % 5 == 0))
                favorites.SetTrackFavorite(t.Path, true);
            foreach (var key in all.Select(t => t.AlbumKey).Distinct().Take(3))
                favorites.SetAlbumFavorite(key, true);
            var root = (FrameworkElement)window.Content;
            async Task Show(string page, string? tab = null, string? browse = null)
            {
                Set(window, "view", page);
                if (tab != null)
                    Set(window, page == "favorites" ? "favoritesTab" : "browseTab", tab);
                Set(window, "browseValue", browse ?? "");
                Set(window, "browseName", browse ?? "");
                Set(window, "browseTracks", browse != null);
                Call(window, "RefreshView");
                await Task.Delay(400);
                window.UpdateLayout();
            }
            var button = Field<System.Windows.Controls.Button>(window, "PagePlayButton");
            var title = Field<FrameworkElement>(window, "PageTitle");
            var tools = Field<FrameworkElement>(window, "PageHeaderTools");
            Rect Bounds(FrameworkElement element) => element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
            List<Track> Tracks() => (List<Track>)typeof(MainWindow).GetMethod("PagePlayTracks", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
            int favoriteAlbumTracks = all.Count(t => favorites.IsAlbumFavorite(t.AlbumKey)), favoriteTracks = all.Count(t => favorites.IsTrackFavorite(t.Path));
            var pages = new (string Name, string View, string? Tab, string? Browse, int Expected)[] { ("albums", "albums", null, null, all.Count), ("artists", "artists", null, null, all.Count), ("tracks", "tracks", null, null, all.Count), ("browse", "browse", "genre", null, all.Count), ("browse-genre", "browse", "genre", "jazz", all.Count(t => TagFields.Genres(t).Contains("Jazz"))), ("favorites-tracks", "favorites", "tracks", null, favoriteTracks), ("favorites-albums", "favorites", "albums", null, favoriteAlbumTracks) };
            Rect? first = null;
            foreach (var page in pages)
            {
                await Show(page.View, page.Tab, page.Browse);
                Snapshot(root, Path.Combine(directory, $"page-{page.Name}.png"));
                var box = Bounds(button);
                var titleBox = Bounds(title);
                first ??= box;
                var tracks = Tracks();
                Check(button.IsVisible && button.IsEnabled && Math.Abs(box.Height - 40) < .5 && button.Style == window.FindResource("HeroPlayButton"), "The page has the album page's play button: " + page.Name, new { box = box.ToString() });
                Check(Math.Abs(box.Right - first.Value.Right) < .5 && Math.Abs(box.Top - first.Value.Top) < .5, "The play button is in the same place: " + page.Name, new { box = box.ToString(), first = first.ToString() });
                Check(Math.Abs((box.Top + box.Bottom) / 2 - (titleBox.Top + titleBox.Bottom) / 2) < 3, "The play button is centered on the page title: " + page.Name, new { button = (box.Top + box.Bottom) / 2, title = (titleBox.Top + titleBox.Bottom) / 2 });
                // Every tool in the header shares the button's center line and stays clear of the title.
                var parts = ((System.Windows.Controls.Panel)tools).Children.OfType<FrameworkElement>().Where(c => c.IsVisible).Select(Bounds).ToList();
                Check(parts.All(p => Math.Abs((p.Top + p.Bottom) / 2 - (box.Top + box.Bottom) / 2) < 1) && new[] { "AlbumSort", "ArtistSort", "AlbumGroupingButton", "ArtistGroupingButton" }.Select(n => Field<FrameworkElement>(window, n)).Where(c => c.IsVisible).All(c => Math.Abs(c.ActualHeight - 40) < .5) && parts.All(p => p.Left >= titleBox.Left) && parts.Zip(parts.Skip(1)).All(p => p.Second.Left - p.First.Right >= 10), "The header tools line up beside the button: " + page.Name, new { parts = parts.Select(p => p.ToString()) });
                Check(tracks.Count == page.Expected && tracks.Distinct().Count() == tracks.Count, "The button draws from the page's tracks: " + page.Name, new { count = tracks.Count, page.Expected });
            }
            // Tabs stay on the row below the header on both pages that have them.
            await Show("favorites", "albums");
            var favoriteTabs = Bounds(Field<FrameworkElement>(window, "FavoriteTabs"));
            await Show("browse", "genre");
            var browseTabs = Bounds(Field<FrameworkElement>(window, "BrowseTabs"));
            Check(Math.Abs(favoriteTabs.Top - browseTabs.Top) < .5 && favoriteTabs.Top > first!.Value.Bottom, "Tabs sit on the same row below the header", new { favorites = favoriteTabs.Top, browse = browseTabs.Top });
            // A random order: every track once, not the page order.
            var source = all.Take(30).ToList();
            var shuffled = MainWindow.Shuffled(source, new Random(7));
            Check(shuffled.Count == source.Count && shuffled.ToHashSet().SetEquals(source) && !shuffled.SequenceEqual(source), "The play order is a shuffle of the page's tracks");
            // No favorites: the button stays but cannot be pressed.
            foreach (var key in all.Select(t => t.AlbumKey).Distinct())
                favorites.SetAlbumFavorite(key, false);
            await Show("favorites", "albums");
            Check(button.IsVisible && !button.IsEnabled, "With nothing to play the button is disabled");
            // Pages without it.
            // All tracks plays what its filters leave in the list.
            await Show("tracks");
            var rating = Field<System.Windows.Controls.ComboBox>(window, "RatingFilter");
            int before = rating.SelectedIndex;
            for (int i = 0; i < rating.Items.Count; i++)
            {
                rating.SelectedIndex = i;
                await Task.Delay(50);
                window.UpdateLayout();
                var rows = Field<System.Windows.Controls.DataGrid>(window, "Tracks").Items.OfType<Track>().ToList();
                var page = Tracks();
                Check(page.Count == rows.Count && page.ToHashSet().SetEquals(rows) && button.IsVisible && button.IsEnabled == (rows.Count > 0), $"All tracks plays the rows its rating filter shows ({i})", new { page = page.Count, rows = rows.Count, enabled = button.IsEnabled });
            }
            rating.SelectedIndex = before;
            foreach (var other in new[] { "playlists", "queue" })
            { await Show(other); Check(!button.IsVisible, "No page play button on " + other); }
            Set(window, "albumKey", all[0].AlbumKey);
            await Show("album");
            Check(!button.IsVisible && Field<FrameworkElement>(window, "AlbumPlayButton").IsVisible, "The album page keeps its own play button");
            // A narrow window keeps the button inside the page.
            double TitleText()
            { var t = (System.Windows.Controls.TextBlock)title; return new FormattedText(t.Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace; }
            await Show("albums");
            var content = Bounds(Field<FrameworkElement>(window, "MainContent"));
            double wide = Bounds(button).Right;
            // Narrowing step by step down to the window's minimum width (1120 px).
            double gap = content.Right - wide;
            foreach (var (width, page, panel) in new[] { (1250d, "albums", true), (1120d, "albums", true), (1120d, "artists", true), (1120d, "favorites", true) })
            {
                window.Width = width;
                Set(window, "favoritesTab", "albums");
                if (!panel)
                { InterfaceSettings.Current.ShowRightPanel = false; Call(window, "ApplyInterfaceView"); }
                await Show(page);
                await Task.Delay(250);
                window.UpdateLayout();
                var narrow = Bounds(button);
                content = Bounds(Field<FrameworkElement>(window, "MainContent"));
                var titleBox = Bounds(title);
                bool iconOnly = Field<FrameworkElement>(window, "PagePlayLabel").Visibility != Visibility.Visible;
                // The round icon is a last resort: it appears only when the narrowest sort box would not fit beside the full button.
                if (width >= 1250)
                    Check(!iconOnly, $"At {width} px the play button keeps its label", new { width });
                Check(Math.Abs(content.Right - narrow.Right - gap) < .5 && narrow.Left >= titleBox.Left + TitleText() + 16 - .5 && (!iconOnly || Math.Abs(narrow.Width - 40) < .5), $"At {width} px ({page}{(panel ? "" : ", no side panel")}) the whole title shows and the button keeps its place", new { window = window.ActualWidth, button = narrow.ToString(), titleEnd = titleBox.Left + TitleText(), iconOnly, header = Field<FrameworkElement>(window, "PageHeader").ActualWidth, tools = tools.DesiredSize.Width, toolsActual = tools.ActualWidth, sort = Field<FrameworkElement>(window, "AlbumSort").ActualWidth, title = TitleText() });
                Snapshot(root, Path.Combine(directory, $"page-{page}-{width}{(panel ? "" : "-nopanel")}.png"));
                if (!panel)
                { InterfaceSettings.Current.ShowRightPanel = true; Call(window, "ApplyInterfaceView"); }
            }
            window.Width = 1400;
            await Show("albums");
            await Task.Delay(250);
            window.UpdateLayout();
            Check(Field<FrameworkElement>(window, "PagePlayLabel").IsVisible && Math.Abs(Bounds(button).Right - wide) < .5, "Widening the window brings the label back", new { window = window.ActualWidth, right = Bounds(button).Right, wide });
            // English.
            L.Apply("en");
            await Show("artists");
            Check((string)button.ToolTip == "Plays the tracks on this page in a random order" && System.Windows.Automation.AutomationProperties.GetName(button) == "Shuffle play", "The button is translated");
            Snapshot(root, Path.Combine(directory, "page-artists-en.png"));
            L.Apply("tr");
            Check(Field<List<Track>>(window, "queue").Count == 0, "Looking at pages queues nothing");
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Never opens an audio output device");
        }
        catch (Exception ex) { checks.Add(new { name = "Unexpected error", passed = false, detail = ex.ToString() }); failed = true; }
        finally { window?.Close(); File.WriteAllText(Path.Combine(directory, "page-play-results.json"), JsonSerializer.Serialize(new { results = checks }, new JsonSerializerOptions { WriteIndented = true })); }
        if (failed)
            throw new Exception("Page play tests failed; see page-play-results.json");
    }
}
