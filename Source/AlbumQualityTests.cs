using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Faemyr;
// --album-quality-test <dir>: the album quality plate's metal tiers, the album
// page buttons and the app-wide check box style, with snapshots of each.
// Metadata-only fixtures in isolated data; never opens an audio device.
public static class AlbumQualityTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static void Set(MainWindow window, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
    static void Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static RenderTargetBitmap Render(FrameworkElement element, double scale = 1)
    {
        // Draw through a VisualBrush so the element's offset inside its parent does
        // not push the content out of the bitmap.
        var size = new Size(element.ActualWidth, element.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        { var surface = new SolidColorBrush(Color.FromRgb(24, 24, 24)); if (element.TryFindResource("Surface") is Brush b) surface = b as SolidColorBrush ?? surface; dc.DrawRectangle(surface, null, new Rect(size)); dc.DrawRectangle(new VisualBrush(element) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect((Point)VisualTreeHelper.GetOffset(element), size), Stretch = Stretch.Fill }, null, new Rect(size)); }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }
    static void Save(BitmapSource bitmap, string path) { var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(path); png.Save(file); }
    static void Snapshot(FrameworkElement element, string path, double scale = 1) => Save(Render(element, scale), path);
    // Brightness of one pixel: a pill leaves its corners empty, a rectangle fills them with the rim.
    static int Brightness(BitmapSource bitmap, int x, int y) { var px = new byte[4]; bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0); return Math.Max(px[0], Math.Max(px[1], px[2])); }
    static object PillCorners(Border badge, string path)
    {
        var bitmap = Render(badge);
        Save(bitmap, path);
        int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
        int[] corners = [Brightness(bitmap, 1, 1), Brightness(bitmap, w - 2, 1), Brightness(bitmap, 1, h - 2), Brightness(bitmap, w - 2, h - 2)];
        int edge = Brightness(bitmap, w / 2, 0);
        return new { pill = corners.All(c => c < edge / 3), corners, edge };
    }
    static Track Make(string directory, string album, int bits, int rate, string codec, string extension = ".flac")
    {
        string path = Path.Combine(directory, album + extension);
        File.WriteAllText(path, "Metadata fixture; never played.");
        return new Track { Path = path, Title = album + " song", Artist = "Fixture Artist", AlbumArtist = "Fixture Artist", Album = album, Number = 1, Seconds = 200, SampleRate = rate, Bits = bits, Channels = 2, Codec = codec, Modified = File.GetLastWriteTimeUtc(path).Ticks };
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
            // 1. Tiers.
            var bronze = Make(directory, "Bronze CD", 16, 44100, "flac");
            var bronze48 = Make(directory, "Bronze 48", 16, 48000, "flac");
            var silver = Make(directory, "Silver 96", 24, 96000, "flac");
            var silver16 = Make(directory, "Silver 16-96", 16, 96000, "flac");
            var silver176 = Make(directory, "Silver 176", 24, 176400, "flac");
            var gold = Make(directory, "Gold 192", 24, 192000, "flac");
            var gold384 = Make(directory, "Gold 384", 32, 384000, "flac");
            var dsd = Make(directory, "Gold DSD", 1, 2822400, "dsd_lsbf", ".dsf");
            var lossy = Make(directory, "Lossy", 16, 44100, "mp3", ".mp3");
            Check(QualityTiers.Of(bronze) == QualityTier.Bronze && QualityTiers.Of(bronze48) == QualityTier.Bronze, "16-bit up to 48 kHz is bronze");
            Check(QualityTiers.Of(silver) == QualityTier.Silver && QualityTiers.Of(silver16) == QualityTier.Silver && QualityTiers.Of(silver176) == QualityTier.Silver, "Above 16-bit/48 kHz and below 24-bit/192 kHz is silver");
            Check(QualityTiers.Of(gold) == QualityTier.Gold && QualityTiers.Of(gold384) == QualityTier.Gold && QualityTiers.Of(dsd) == QualityTier.Gold, "24-bit/192 kHz and above, and DSD, is gold");
            Check(QualityTiers.Of(lossy) == QualityTier.None && QualityTiers.Of(new[] { gold, bronze }) == QualityTier.Bronze && QualityTiers.Of(new[] { gold, lossy }) == QualityTier.None, "Lossy files get no metal; a mixed album shows what every track reaches");
            // 2. The plate on the album page, in each tier.
            var albums = new[] { bronze, silver, gold, lossy };
            using (var db = new LibraryStore())
                db.SaveMany(albums);
            PlayerJson.Write(Path.Combine(Paths.Data, "player-settings.json"), new PlayerPreferences { AutoPlayOnStartup = false });
            new InterfacePreferences { AlbumArtworkBackground = true, ShowWaveforms = false, ShowAlbumQuality = true }.Save(InterfaceSettings.Path);
            InterfaceSettings.Current = InterfacePreferences.Load(InterfaceSettings.Path);
            InterfaceSettings.ApplyResources();
            Themes.Apply("oled");
            window = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Width = 1400, Height = 860 };
            window.Show();
            for (int i = 0; i < 400 && !Field<bool>(window, "sessionReady"); i++)
                await Task.Delay(10);
            var badge = Field<Border>(window, "AlbumQualityBadge");
            var tools = Field<FrameworkElement>(window, "HeroTools");
            var text = Field<TextBlock>(window, "AlbumQualityText");
            foreach (var track in albums)
            {
                Set(window, "albumKey", track.AlbumKey);
                Set(window, "view", "album");
                Call(window, "RefreshView");
                await Task.Delay(300);
                window.UpdateLayout();
                var tier = QualityTiers.Of(track);
                var rimShape = Field<System.Windows.Shapes.Rectangle>(window, "AlbumQualityRim");
                bool metal = rimShape.IsVisible && rimShape.Stroke is LinearGradientBrush && Math.Abs(rimShape.RadiusX - (badge.ActualHeight - 2) / 2) < .5;
                bool glass = badge.Background == window.FindResource("HeroControlSurface") && Math.Abs(badge.CornerRadius.TopLeft - 20) < .5;
                Check(badge.IsVisible && glass && metal == (tier != QualityTier.None) && badge.BorderThickness.Top == (metal ? 0 : 1) && (tier == QualityTier.None || ((string)badge.ToolTip).StartsWith(QualityTiers.Description(tier))), "The pill is glass like the buttons and only its rim shows the tier: " + track.Album, new { tier = tier.ToString(), metal, glass, rim = badge.BorderThickness.Top, radius = badge.CornerRadius.TopLeft, text = text.Text });
                Snapshot((FrameworkElement)VisualTreeHelper.GetParent(badge) ?? tools, Path.Combine(directory, $"plate-{tier.ToString().ToLowerInvariant()}.png"), 2);
                // At 100 % scaling too, where a thin rim shows any jagged edge; the corners must stay round.
                if (tier != QualityTier.None)
                { dynamic corners = PillCorners(badge, Path.Combine(directory, $"plate-{tier.ToString().ToLowerInvariant()}-1x.png")); Check(corners.pill, "The metal rim follows the round corners: " + track.Album, corners); }
            }
            // The rim stays round however the page is reached: from another page, after a
            // resize, and in a window that opens straight onto the album.
            async Task Reopen(string page)
            { Set(window, "view", page); Call(window, "RefreshView"); await Task.Delay(200); Set(window, "albumKey", gold.AlbumKey); Set(window, "view", "album"); Call(window, "RefreshView"); await Task.Delay(300); window.UpdateLayout(); }
            await Reopen("tracks");
            dynamic again = PillCorners(badge, Path.Combine(directory, "plate-gold-reopened-1x.png"));
            Check(again.pill, "The rim is round after coming back from another page", again);
            window.Width = 1000;
            await Task.Delay(300);
            window.UpdateLayout();
            dynamic narrow = PillCorners(badge, Path.Combine(directory, "plate-gold-narrow-1x.png"));
            Check(narrow.pill, "The rim is round in a narrow window", narrow);
            window.Width = 1400;
            var second = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Width = 1400, Height = 860 };
            Set(second, "albumKey", gold.AlbumKey);
            Set(second, "view", "album");
            second.Show();
            for (int i = 0; i < 400 && !Field<bool>(second, "sessionReady"); i++)
                await Task.Delay(10);
            Call(second, "RefreshView");
            await Task.Delay(300);
            second.UpdateLayout();
            dynamic fresh = PillCorners(Field<Border>(second, "AlbumQualityBadge"), Path.Combine(directory, "plate-gold-fresh-1x.png"));
            Check(fresh.pill, "The rim is round in a window that opens on the album", fresh);
            second.Close();
            await Reopen("tracks");
            // 3. Album buttons: smaller, round, the same height in a row.
            var play = Field<Button>(window, "AlbumPlayButton");
            var icons = new[] { "AlbumTagsButton", "FavoriteAlbumButton", "AlbumPlayNextButton" }.Select(n => Field<Button>(window, n)).ToArray();
            Check(Math.Abs(play.ActualHeight - 40) < .5 && icons.All(b => Math.Abs(b.ActualHeight - 40) < .5 && Math.Abs(b.ActualWidth - 40) < .5) && play.ActualWidth < 136, "Album buttons are 40 px round buttons and a compact play button", new { play = $"{play.ActualWidth}x{play.ActualHeight}", icons = icons.Select(b => $"{b.ActualWidth}x{b.ActualHeight}") });
            Check(Math.Abs(badge.ActualWidth - Field<FrameworkElement>(window, "AlbumActions").ActualWidth) < .5 && badge.ActualHeight >= 40, "The plate spans the buttons below it");
            // 4. Check boxes: the new rounded box with a check mark, in every state and theme.
            foreach (var theme in new[] { "oled", "light" })
            {
                Themes.Apply(theme);
                var panel = new StackPanel { Margin = new Thickness(16) };
                panel.SetResourceReference(Panel.BackgroundProperty, "Surface");
                CheckBox Box(string label, bool? value, bool enabled = true)
                { var c = new CheckBox { Content = label, IsChecked = value, IsEnabled = enabled, Margin = new Thickness(0, 0, 0, 10), IsThreeState = value == null }; panel.Children.Add(c); return c; }
                var on = Box("Seçili", true);
                var off = Box("Seçili değil", false);
                Box("Kısmen", null);
                Box("Kapalı (devre dışı)", true, false);
                var bare = Box("", true);
                bare.Content = null;
                var host = new Window { Content = panel, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = -4000, Top = -4000 };
                host.Show();
                await Task.Delay(400);
                host.UpdateLayout();
                var fill = (Border)on.Template.FindName("Fill", on);
                var mark = (FrameworkElement)on.Template.FindName("Mark", on);
                Check(fill != null && fill.Opacity > .99 && mark.ActualWidth == 20 && ((Border)off.Template.FindName("Fill", off)).Opacity == 0 && ((FrameworkElement)bare.Template.FindName("Label", bare)).Margin.Left == 0, "Check boxes use the rounded 20 px box that fills when checked: " + theme, new { fill = fill?.Opacity, width = mark?.ActualWidth, bare = ((FrameworkElement)bare.Template.FindName("Label", bare)).Margin.Left });
                Snapshot(panel, Path.Combine(directory, $"checkboxes-{theme}.png"), 2);
                host.Close();
            }
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Never opens an audio output device");
        }
        catch (Exception ex) { checks.Add(new { name = "Unexpected error", passed = false, detail = ex.ToString() }); failed = true; }
        finally { window?.Close(); File.WriteAllText(Path.Combine(directory, "album-quality-results.json"), JsonSerializer.Serialize(new { results = checks }, new JsonSerializerOptions { WriteIndented = true })); }
        if (failed)
            throw new Exception("Album quality tests failed; see album-quality-results.json");
    }
}
