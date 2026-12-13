using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Faemyr;
// --album-page-scroll-test <dir>: the album page's frame holds the header and
// the list, and the page scrolls as one (header first, then the list).
// Metadata-only fixtures in isolated data; never opens an audio device.
public static class AlbumPageScrollTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static void Set(MainWindow window, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
    static void Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static async Task Wait(Func<bool> ready, int milliseconds = 6000) { for (int i = 0; i < milliseconds / 15; i++) { if (ready()) return; await Task.Delay(15); } }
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
            List<Track> Album(string name, int count, Color color)
            {
                string cover = Cover(name, color);
                var tracks = new List<Track>();
                for (int i = 1; i <= count; i++)
                { string path = Path.Combine(directory, $"{name}-{i:00}.flac"); File.WriteAllText(path, "Metadata fixture; never played."); tracks.Add(new Track { Path = path, Title = $"{name} track {i}", Artist = "Fixture Artist", AlbumArtist = "Fixture Artist", Album = name, Number = (uint)i, Seconds = 200, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac", BitRate = 900000, Cover = cover, Modified = File.GetLastWriteTimeUtc(path).Ticks }); }
                return tracks;
            }
            var longAlbum = Album("Long", 40, Color.FromRgb(180, 40, 50));
            var shortAlbum = Album("Short", 3, Color.FromRgb(40, 90, 170));
            using (var db = new LibraryStore())
                db.SaveMany(longAlbum.Concat(shortAlbum));
            PlayerJson.Write(Path.Combine(Paths.Data, "player-settings.json"), new PlayerPreferences { AutoPlayOnStartup = false });
            new InterfacePreferences { AlbumArtworkBackground = true, ShowWaveforms = false }.Save(InterfaceSettings.Path);
            Themes.Apply("oled");
            window = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Width = 1400, Height = 860 };
            window.Show();
            await Wait(() => Field<bool>(window, "sessionReady"));
            var root = (FrameworkElement)window.Content;
            var frame = Field<FrameworkElement>(window, "TrackListFrame");
            var hero = Field<FrameworkElement>(window, "AlbumHero");
            var tracks = Field<DataGrid>(window, "Tracks");
            var main = Field<FrameworkElement>(window, "MainContent");
            var parent = (FrameworkElement)VisualTreeHelper.GetParent(main);
            void Open(string key)
            { Set(window, "albumKey", key); Set(window, "view", "album"); Call(window, "RefreshView"); window.UpdateLayout(); }
            double HeroOffset() => Field<double>(window, "heroOffset");
            ScrollViewer? List() => Field<ScrollViewer?>(window, "trackScroll");
            Rect Bounds(FrameworkElement element, Visual relative) => element.TransformToVisual(relative).TransformBounds(new Rect(element.RenderSize));
            void Wheel(UIElement target, int delta)
            { var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = Mouse.PreviewMouseWheelEvent }; target.RaiseEvent(args); }
            UIElement Row()
            { for (int i = 0; i < tracks.Items.Count; i++) if (tracks.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow { IsVisible: true } row) return row; return tracks; }
            async Task Settle()
            { await Task.Delay(700); window.UpdateLayout(); }

            Open(longAlbum[0].AlbumKey);
            await Task.Delay(900);
            window.UpdateLayout();
            // 1. One frame around the header and the list, the same distance from every edge.
            var slot = LayoutInformation.GetLayoutSlot(main);
            var outer = Bounds(frame, parent);
            var heroBox = Bounds(hero, parent);
            var listBox = Bounds(tracks, parent);
            double left = outer.Left - slot.Left, top = outer.Top - slot.Top, right = slot.Right - outer.Right, bottom = slot.Bottom - outer.Bottom;
            Check(new[] { left, top, right, bottom }.All(d => Math.Abs(d - 8) < 1.5), "The frame is 8 px from every edge of the content area", new { left, top, right, bottom });
            Check(outer.Contains(heroBox.TopLeft) && heroBox.Top - outer.Top < 20 && Math.Abs(heroBox.Bottom - listBox.Top) < 1 && outer.Bottom - listBox.Bottom < 20, "The header sits at the top of the frame and the list directly below it", new { outer = outer.ToString(), hero = heroBox.ToString(), list = listBox.ToString() });
            Check(HeroOffset() == 0 && (List()?.VerticalOffset ?? 0) == 0, "The page opens at the top");
            Snapshot(root, Path.Combine(directory, "1-top.png"));
            // 2. Scrolling down first moves the header out and grows the list.
            double heroHeight = hero.ActualHeight, listTop = listBox.Top;
            Wheel(Row(), -120);
            await Settle();
            double afterOne = HeroOffset();
            var listAfterOne = Bounds(tracks, parent);
            Check(afterOne > 60 && afterOne < heroHeight && (List()?.VerticalOffset ?? 1) < .5 && Math.Abs(listAfterOne.Top - (listTop - afterOne)) < 1.5 && Math.Abs(Bounds(hero, parent).Bottom - listAfterOne.Top) < 1.5, "One wheel step moves the header up and the list area follows it, before the list itself scrolls", new { afterOne, heroHeight, list = List()?.VerticalOffset, listTop = listAfterOne.Top });
            Snapshot(root, Path.Combine(directory, "2-partly.png"));
            for (int i = 0; i < 8; i++)
            { Wheel(Row(), -120); await Task.Delay(60); }
            await Settle();
            double collapsed = HeroOffset(), listOffset = List()?.VerticalOffset ?? 0;
            var fullList = Bounds(tracks, parent);
            Check(Math.Abs(collapsed - heroHeight) < .5 && listOffset > 100 && fullList.Top - outer.Top < 20, "Further scrolling hides the header and continues into the list, which now fills the frame", new { collapsed, heroHeight, listOffset, listTop = fullList.Top });
            int realized = Enumerable.Range(0, tracks.Items.Count).Count(i => tracks.ItemContainerGenerator.ContainerFromIndex(i) != null);
            Check(realized < tracks.Items.Count, "The list stays virtualized", new { realized });
            Snapshot(root, Path.Combine(directory, "3-scrolled.png"));
            // 3. Scrolling back: the list returns to its top first, then the header comes back.
            for (int i = 0; i < 30; i++)
            { Wheel(Row(), 120); await Task.Delay(40); }
            await Settle();
            Check(HeroOffset() < .5 && (List()?.VerticalOffset ?? 1) < .5 && Math.Abs(Bounds(tracks, parent).Top - listTop) < 1.5, "Scrolling up brings the list to its top and then the header back", new { hero = HeroOffset(), list = List()?.VerticalOffset });
            // 4. Wheel over the header itself scrolls the page too.
            Wheel(Field<UIElement>(window, "AlbumName"), -120);
            await Settle();
            Check(HeroOffset() > 60, "Scrolling over the header scrolls the page", new { hero = HeroOffset() });
            // 5. Moving the list another way (keyboard, scroll bar, restored position) also moves the header out.
            Wheel(Row(), 120);
            await Settle();
            List()!.ScrollToVerticalOffset(300);
            await Settle();
            Check(Math.Abs(HeroOffset() - hero.ActualHeight) < .5, "A list scrolled by other means takes the header out with it", new { hero = HeroOffset(), list = List()?.VerticalOffset });
            // 6. Another album opens at its top; a short album scrolls only as far as its content needs.
            Open(shortAlbum[0].AlbumKey);
            await Task.Delay(600);
            window.UpdateLayout();
            Check(HeroOffset() == 0, "Another album opens with its header in view");
            for (int i = 0; i < 6; i++)
            { Wheel(Row(), -120); await Task.Delay(60); }
            await Settle();
            double shortOffset = HeroOffset();
            var shortList = Bounds(tracks, parent);
            Check(shortOffset >= 0 && shortOffset <= hero.ActualHeight && (List()?.VerticalOffset ?? 0) < .5 && outer.Bottom - shortList.Bottom < 20, "A short album scrolls no further than its content", new { shortOffset, hero = hero.ActualHeight });
            // 7. Other pages keep the plain list layout.
            Set(window, "view", "tracks");
            Call(window, "RefreshView");
            window.UpdateLayout();
            await Task.Delay(300);
            Check(tracks.Margin.Top == 0 && Grid.GetRow(Field<FrameworkElement>(window, "TrackArea")) == 3, "Other pages keep the list where it was");
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Never opens an audio output device");
        }
        catch (Exception ex) { checks.Add(new { name = "Unexpected error", passed = false, detail = ex.ToString() }); failed = true; }
        finally { window?.Close(); File.WriteAllText(Path.Combine(directory, "album-page-scroll-results.json"), JsonSerializer.Serialize(new { results = checks }, new JsonSerializerOptions { WriteIndented = true })); }
        if (failed)
            throw new Exception("Album page scroll tests failed; see album-page-scroll-results.json");
    }
}
