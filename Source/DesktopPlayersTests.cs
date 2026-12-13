using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using NAudio.Wave;
namespace Faemyr;

public static class DesktopPlayersTests
{
    static T Field<T>(object window, string name) => (T)window.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
    static object? Call(object window, string name, params object[] args) => window.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, args);
    static IEnumerable<DependencyObject> Nodes(DependencyObject node) { yield return node; foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) foreach (var descendant in Nodes(child)) yield return descendant; }
    static void Snapshot(FrameworkElement view, string path) { view.UpdateLayout(); var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * 2), (int)Math.Ceiling(view.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32); bitmap.Render(view); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(path); png.Save(file); }
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    static bool Above(Window upper, Window lower) { var expected = new WindowInteropHelper(upper).Handle; var handle = new WindowInteropHelper(lower).Handle; for (int i = 0; i < 2000 && (handle = GetWindow(handle, 3)) != IntPtr.Zero; i++) if (handle == expected) return true; return false; }
    static bool SmoothGlassTransition(string directory, double top)
    {
        BitmapSource Read(string name)
        { var frame = BitmapFrame.Create(new Uri(Path.Combine(directory, name)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); return new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0); }
        var original = Read("mini-player-expanded.png");
        var glass = Read("mini-player-expanded-controls.png");
        int stride = original.PixelWidth * 4;
        var a = new byte[stride * original.PixelHeight];
        var b = new byte[a.Length];
        original.CopyPixels(a, stride, 0);
        glass.CopyPixels(b, stride, 0);
        int x = original.PixelWidth * 37 / 100, start = (int)Math.Round(top * 2);
        int Difference(int y)
        { int index = y * stride + x * 4; return Enumerable.Range(0, 3).Max(i => Math.Abs(a[index + i] - b[index + i])); }
        int jump = 0;
        for (int y = start; y < start + 220; y++)
            jump = Math.Max(jump, Math.Abs(Difference(y) - Difference(y - 1)));
        return Difference(start) <= 2 && Difference(start + 80) > Difference(start + 20) + 5 && Difference(start + 180) > Difference(start + 80) + 10 && jump <= 4;
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        var checks = new List<object>();
        void Check(bool ok, string name)
        { checks.Add(new { name, passed = ok }); if (!ok) throw new Exception(name); }
        TrackToastWindow? toast = null;
        MiniPlayerWindow? mini = null;
        MainWindow? main = null;
        try
        {
            var gate = new TrackChangeGate();
            Check(gate.Changed("one") && !gate.Changed("ONE") && !gate.Changed(null) && gate.Changed("two") && gate.Changed("one"), "Track changes deduplicate timer ticks but accept later returns");
            foreach (int state in new[] { 1, 4, 6 })
                Check(DesktopOverlayPolicy.ShellBlocks(state), "Shell blocks notifications in state " + state);
            Check(!DesktopOverlayPolicy.ShellBlocks(5), "Normal notification state allowed");
            Check(!DesktopOverlayPolicy.ShouldSuppress(2, true, true, true, true, false), "Maximized Faemyr does not suppress its own track notification");
            Check(!DesktopOverlayPolicy.ShouldSuppress(2, false, true, false, false, true), "Shell busy from another background window does not hide a desktop notification");
            Check(!DesktopOverlayPolicy.ShouldSuppress(2, false, true, true, true, true), "A normally maximized app with an auto-hidden taskbar is allowed");
            Check(DesktopOverlayPolicy.ShouldSuppress(2, false, true, true, false, false) && DesktopOverlayPolicy.ShouldSuppress(3, false, false, false, false, false), "Borderless and exclusive fullscreen remain suppressed");
            Check(DesktopOverlayPolicy.ShouldSuppress(1, true, false, false, false, false) && DesktopOverlayPolicy.ShouldSuppress(4, true, false, false, false, false), "Locked sessions and presentation mode remain suppressed");
            var screen = new DesktopOverlayPolicy.Bounds { Left = -1920, Top = 0, Right = 0, Bottom = 1080 };
            Check(DesktopOverlayPolicy.CoversMonitor(screen, screen), "Borderless fullscreen detected on a negative-coordinate monitor");
            Check(!DesktopOverlayPolicy.CoversMonitor(new() { Left = -1920, Top = 0, Right = 0, Bottom = 1040 }, screen), "Maximized work-area window with taskbar is not fullscreen");
            var p = new DesktopPlayerPreferences { Left = double.NaN, Top = double.PositiveInfinity };
            p.Validate();
            Check(p.Left == null && p.Top == null && p.Notifications && p.MiniTopmost, "Desktop defaults and corrupt position recovery");
            string prefs = Path.Combine(directory, "desktop.json");
            p.Left = 120;
            p.Top = 80;
            p.Notifications = false;
            PlayerJson.Write(prefs, p);
            var loaded = PlayerJson.Read<DesktopPlayerPreferences>(prefs)!;
            Check(loaded.Left == 120 && loaded.Top == 80 && !loaded.Notifications, "Position and notification choice persist");
            string artwork = Path.Combine(directory, "artwork.png");
            var pixels = new byte[128 * 128 * 3];
            for (int y = 0; y < 128; y++)
                for (int x = 0; x < 128; x++)
                { int i = (y * 128 + x) * 3; pixels[i] = (byte)(x / 16 % 2 == 0 ? 220 : 80); pixels[i + 1] = (byte)(40 + y); pixels[i + 2] = (byte)(70 + x); }
            var art = new PngBitmapEncoder();
            art.Frames.Add(BitmapFrame.Create(BitmapSource.Create(128, 128, 96, 96, PixelFormats.Rgb24, null, pixels, 128 * 3)));
            using (var file = File.Create(artwork))
                art.Save(file);
            var track = new Track { Path = "one", Title = "A & B — 日本語", Artist = "Artist & Guest", Cover = artwork };
            bool blocked = false;
            toast = new TrackToastWindow(() => blocked) { Opacity = 0 };
            ((UIElement)toast.Content).Opacity = 0;
            toast.Present(track);
            toast.UpdateLayout();
            Check(toast.IsVisible && !toast.ShowActivated && !toast.ShowInTaskbar && !toast.Focusable, "Toast is visible without activation, taskbar entry or focus");
            var text = Nodes((DependencyObject)toast.Content).OfType<TextBlock>().Select(t => t.Text).ToArray();
            Check(text.SequenceEqual(new[] { track.Title, track.Artist }), "Toast displays only title and artist beside artwork");
            Check(Field<ThumbnailImage>(toast, "cover").Path == track.Cover, "Toast artwork uses current track cover");
            await Task.Delay(1700);
            Check(toast.IsVisible && toast.Opacity > .99, "Toast remains fully visible before two seconds");
            await Task.Delay(550);
            Check(toast.IsVisible && toast.Opacity > 0 && toast.Opacity < 1, "Toast fades gradually after the two-second hold");
            toast.Present(track.withTitle("Replacement"));
            await Task.Delay(800);
            Check(toast.IsVisible && toast.Opacity > .99 && Field<TextBlock>(toast, "title").Text == "Replacement", "Rapid track replacement cancels the old fade and resets the hold");
            blocked = true;
            await Task.Delay(180);
            Check(!toast.IsVisible, "Entering fullscreen suppresses an already visible toast");
            toast.Present(track);
            Check(!toast.IsVisible, "Track notification is not shown while suppressed");
            blocked = false;
            await Task.Delay(100);
            Check(!toast.IsVisible, "Suppressed notifications are discarded, not queued");
            toast.Present(track);
            await Task.Delay(3000);
            Check(!toast.IsVisible, "Toast disappears after hold and fade");
            ((UIElement)toast.Content).Opacity = 1;
            Snapshot((FrameworkElement)toast.Content, Path.Combine(directory, "notification-preview.png"));
            toast.Close();
            toast = null;
            var actions = new List<DesktopMediaAction>();
            double seek = -1, volume = -1;
            int mute = 0;
            mini = new MiniPlayerWindow(action => { actions.Add(action); return Task.CompletedTask; }, () => { }, _ => { }, position => seek = position, level => volume = level, () => mute++) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
            mini.Show();
            mini.Sync(track, true, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(60), .35, false, false);
            mini.UpdateLayout();
            Check(Field<MarqueeText>(mini, "title").Text == track.Title && mini.Artist.Names == track.Artist && Field<SvgIcon>(mini, "playIcon").Icon == "pause", "Mini player reflects shared track metadata and playing state");
            await Task.Delay(30);
            Check(mini.Artist.Inlines.OfType<System.Windows.Documents.Hyperlink>().All(link => link.Foreground == mini.Artist.Foreground), "Mini artist links retain the artist foreground");
            Check(mini.Artist.Foreground == Application.Current.FindResource("Muted"), "Mini artist credit uses the readable theme foreground");
            Check(Field<Slider>(mini, "seek").Value == 12 && Field<Slider>(mini, "volume").Value == 35, "Mini seek and volume display reflect main player values");
            foreach (var button in Nodes((DependencyObject)mini.Content).OfType<Button>().Where(b => b.Content is SvgIcon icon && icon.Icon is "previous" or "pause" or "next"))
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(actions.SequenceEqual(new[] { DesktopMediaAction.Previous, DesktopMediaAction.Toggle, DesktopMediaAction.Next }), "Mini transport delegates to the existing media action handlers");
            Field<Slider>(mini, "volume").Value = 40;
            Check(volume == 40, "Mini volume changes use the delegated main control");
            mini.Sync(track, false, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(60), .4, false, true);
            Check(!Field<Slider>(mini, "volume").IsEnabled, "Mini does not digitally change DoP volume");
            mini.Sync(track, true, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(60), .35, false, false);
            mini.SyncModes(true, RepeatMode.One);
            Check(Field<SvgIcon>(mini, "shuffleIcon").Brush == Application.Current.FindResource("Accent") && Field<TextBlock>(mini, "repeatOne").Visibility == Visibility.Visible, "Shuffle and repeat-one state are visible in the mini controls");
            Check(Field<System.Windows.Shapes.Ellipse>(mini, "shuffleActiveDot").Visibility == Visibility.Visible && Field<System.Windows.Shapes.Ellipse>(mini, "repeatActiveDot").Visibility == Visibility.Visible, "Mini player active modes have visible markers");
            mini.SyncModes(false, RepeatMode.Off);
            Check(Field<System.Windows.Shapes.Ellipse>(mini, "shuffleActiveDot").Visibility == Visibility.Hidden && Field<System.Windows.Shapes.Ellipse>(mini, "repeatActiveDot").Visibility == Visibility.Hidden, "Mini player clears both markers when modes are disabled");
            mini.SyncModes(true, RepeatMode.One);
            Field<Button>(mini, "shuffleButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Field<Button>(mini, "repeatButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(actions.TakeLast(2).SequenceEqual(new[] { DesktopMediaAction.Shuffle, DesktopMediaAction.Repeat }), "Shuffle and repeat buttons delegate to the same player actions");
            var grips = Nodes((DependencyObject)mini.Content).OfType<Thumb>().Where(t => t.Cursor == Cursors.SizeNWSE || t.Cursor == Cursors.SizeNESW).ToArray();
            Check(mini.ResizeMode == ResizeMode.NoResize && grips.Length == 4 && Field<ThumbnailImage>(mini, "cover").Width >= 76, "Only the four corner grips can resize the mini player");
            double oldWidth = mini.Width, oldHeight = mini.Height;
            var corner = Nodes((DependencyObject)mini.Content).OfType<Thumb>().First(t => t.HorizontalAlignment == HorizontalAlignment.Right && t.VerticalAlignment == VerticalAlignment.Bottom);
            corner.RaiseEvent(new DragDeltaEventArgs(120, 64) { RoutedEvent = Thumb.DragDeltaEvent });
            mini.UpdateLayout();
            Check(mini.Width == oldWidth + 120 && mini.Height == oldHeight + 64, "Dragging a resize corner changes both window dimensions");
            mini.Width = 350;
            mini.Height = 196;
            mini.Sync(track.withTitle("A long title that needs more room"), false, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(60), .4, false, false);
            mini.UpdateLayout();
            var marquee = Field<MarqueeText>(mini, "title");
            Check(marquee.IsOverflowing && marquee.IsAnimating, "An overflowing title starts scrolling without ellipsis");
            await Task.Delay(1550);
            Check(marquee.ScrollOffset < 0, "The title moves smoothly after its reading pause");
            mini.Width = 750;
            mini.UpdateLayout();
            Check(!marquee.IsOverflowing && !marquee.IsAnimating && marquee.ScrollOffset == 0, "Resizing wide enough stops the marquee and restores its starting position");
            mini.Width = 540;
            mini.Height = 252;
            mini.Sync(track.withTitle("A long track title — 日本語 feat. Guest Artist"), false, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(60), .4, false, false);
            mini.UpdateLayout();
            await ThumbnailCache.WhenIdle();
            await Task.Delay(40);
            Field<Button>(mini, "expandButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            mini.UpdateLayout();
            await ThumbnailCache.WhenIdle();
            await Task.Delay(180);
            Check(mini.ArtworkExpanded && Field<ThumbnailImage>(mini, "largeCover").IsVisible && !Field<Grid>(mini, "art").IsVisible, "Artwork expand button switches the same window to the large cover");
            Check(Field<ThumbnailImage>(mini, "largeCover").DecodePixelWidth == 1024, "Expanded artwork decodes locally at higher resolution");
            Check(Field<ThumbnailImage>(mini, "largeCover").Stretch == Stretch.UniformToFill, "Large artwork fills the square viewport without letterboxing");
            double originalSide = mini.Width;
            corner.RaiseEvent(new DragDeltaEventArgs(80, 30) { RoutedEvent = Thumb.DragDeltaEvent });
            mini.UpdateLayout();
            Check(mini.Width == originalSide + 80 && mini.Height == mini.Width, "Unequal corner drag keeps the expanded player square");
            corner.RaiseEvent(new DragDeltaEventArgs(-2000, -1000) { RoutedEvent = Thumb.DragDeltaEvent });
            mini.UpdateLayout();
            Check(mini.Width == 260 && mini.Height == 260, "The square cover respects its minimum size");
            mini.Width = mini.Height = 380;
            mini.UpdateLayout();
            var glass = Field<Grid>(mini, "frostedFooter");
            var backdrop = Field<System.Windows.Shapes.Rectangle>(mini, "frostBackdrop");
            Check(glass.IsVisible && backdrop.Effect is System.Windows.Media.Effects.BlurEffect blur && blur.Radius >= 20 && backdrop.Fill is VisualBrush brush && ReferenceEquals(brush.Visual, Field<ThumbnailImage>(mini, "largeCover")), "Frosted controls blur the current album artwork behind readable text");
            var root = Field<Grid>(mini, "root");
            double titleTop = Field<MarqueeText>(mini, "title").TranslatePoint(new Point(), root).Y, glassTop = glass.TranslatePoint(new Point(), root).Y;
            Check(titleTop >= glassTop + 110, "Frosted surface reaches full strength before the track title");
            Call(mini, "ShowArtworkControls", false);
            await Task.Delay(190);
            Check(Field<Border>(mini, "footer").Opacity < .01, "Cover mode hides metadata and controls when the pointer leaves");
            Snapshot((FrameworkElement)mini.Content, Path.Combine(directory, "mini-player-expanded.png"));
            Call(mini, "ShowArtworkControls", true);
            await Task.Delay(190);
            Check(Field<Border>(mini, "footer").Opacity > .99, "Cover mode reveals playback controls on hover");
            Snapshot((FrameworkElement)mini.Content, Path.Combine(directory, "mini-player-expanded-controls.png"));
            Check(SmoothGlassTransition(directory, glass.TranslatePoint(new Point(), (FrameworkElement)mini.Content).Y), "Rendered glass starts transparent and fades gradually without a horizontal color jump");
            mini.Width = 460;
            mini.Height = 460;
            var dimensions = new DesktopPlayerPreferences();
            mini.CapturePreferences(dimensions);
            PlayerJson.Write(prefs, dimensions);
            var savedSize = PlayerJson.Read<DesktopPlayerPreferences>(prefs)!;
            savedSize.Validate();
            Check(savedSize.CoverExpanded && savedSize.CompactWidth == 540 && savedSize.CompactHeight == 252 && savedSize.ExpandedWidth == 460, "Both view sizes and the artwork mode persist separately");
            var restoredMini = new MiniPlayerWindow(_ => Task.CompletedTask, () => { }, _ => { }, _ => { }, _ => { }, () => { });
            try
            { restoredMini.RestorePreferences(savedSize); Check(restoredMini.ArtworkExpanded && restoredMini.Width == 460 && restoredMini.Height == 460, "Saved expanded size is restored on reopening"); }
            finally { restoredMini.Close(); }
            var portrait = new DesktopPlayerPreferences { ExpandedWidth = 370, ExpandedHeight = 750, CoverExpanded = true };
            portrait.Validate();
            Check(portrait.ExpandedWidth == 370 && portrait.ExpandedHeight == 370, "Old portrait size preferences are migrated to a square cover");
            Field<Button>(mini, "shrinkButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            mini.UpdateLayout();
            Check(!mini.ArtworkExpanded && mini.Width == 540 && mini.Height == 252, "Collapsing artwork restores the previous compact size");
            mini.Topmost = true;
            DesktopOverlayPolicy.RaiseWithoutActivation(mini);
            toast = new TrackToastWindow(() => false) { ShowActivated = false };
            ((UIElement)toast.Content).Opacity = 0;
            toast.Present(track);
            Check(Above(toast, mini), "Track popup is raised above an already pinned mini player without activating");
            DesktopOverlayPolicy.RaiseWithoutActivation(mini);
            toast.Present(track.withTitle("Next track"));
            Check(Above(toast, mini), "Reused track popup returns above the mini player on the next song");
            toast.Close();
            toast = null;

            Snapshot((FrameworkElement)mini.Content, Path.Combine(directory, "mini-player-preview.png"));
            mini.Close();
            mini = null;
            string path = Path.Combine(directory, "silence.wav");
            var format = new WaveFormat(44100, 16, 2);
            using (var writer = new WaveFileWriter(path, format))
                writer.Write(new byte[format.AverageBytesPerSecond], 0, format.AverageBytesPerSecond);
            var fixture = await MetadataReader.Read(path, default);
            fixture.Title = "Main track";
            fixture.Artist = fixture.AlbumArtist = "Artist";
            fixture.Album = "Album";
            using (var store = new LibraryStore())
                store.Save(fixture);
            main = new MainWindow { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
            main.Show();
            for (int i = 0; i < 600 && (!Field<bool>(main, "libraryReady") || !Field<bool>(main, "sessionReady")); i++)
                await Task.Delay(10);
            var engine = Field<AudioEngine>(main, "audio");
            double before = engine.Volume;
            Call(main, "ToggleMiniPlayer");
            Check(!main.IsVisible && Field<MiniPlayerWindow>(main, "miniPlayer").IsVisible, "Mini mode hides the large window");
            Check(ReferenceEquals(engine, Field<AudioEngine>(main, "audio")) && !engine.DeviceStarted && engine.Volume == before, "Opening mini mode neither creates an audio engine nor starts or alters audio");
            Call(main, "RestoreMainPlayer");
            Check(main.IsVisible && Field<MiniPlayerWindow?>(main, "miniPlayer") == null, "Restoring closes mini and returns to main window");
            var settings = (SettingsSection)Call(main, "BuildDesktopPlayerSettings")!;
            Check(Nodes(settings.View).OfType<CheckBox>().Count() == 2, "Desktop settings expose topmost and notification preferences");
            await (Task)Call(main, "RunDesktopAction", DesktopMediaAction.Shuffle)!;
            await (Task)Call(main, "RunDesktopAction", DesktopMediaAction.Repeat)!;
            Check(Field<PlaybackOrder>(main, "order").Shuffle && Field<PlaybackOrder>(main, "order").Repeat == RepeatMode.All, "Mini shuffle and repeat modify the shared playback order");
            Call(main, "ToggleMiniPlayer");
            Call(main, "UpdateMiniPlayer");
            var sharedMini = Field<MiniPlayerWindow>(main, "miniPlayer");
            Check(Field<SvgIcon>(sharedMini, "shuffleIcon").Brush == Application.Current.FindResource("Accent"), "Reopened mini reflects the main player's shuffle state");
            Call(main, "RestoreMainPlayer");
            Check(!engine.DeviceStarted, "Desktop UI tests never open an audio output device");
        }
        finally { toast?.Close(); mini?.Close(); main?.Close(); File.WriteAllText(Path.Combine(directory, "desktop-players-results.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true })); }
    }
    static Track withTitle(this Track track, string title) { var copy = track.Copy(); copy.Title = title; return copy; }
}
