using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Faemyr;
// Fullscreen glass style. Metadata-only fixtures; no audio device is opened.
public static class FullscreenGlassTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static object? Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static string Png(string directory, string name, byte red, byte green, byte blue)
    {
        string path = Path.Combine(directory, name);
        var pixels = new byte[64 * 64 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        { pixels[i] = blue; pixels[i + 1] = green; pixels[i + 2] = red; pixels[i + 3] = 255; }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 256)));
        using (var file = File.Create(path))
            png.Save(file);
        return path;
    }
    static void Snapshot(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }
    static MainWindow? current;
    static bool Shown() => (bool)typeof(MainWindow).GetProperty("FullscreenControlsShown", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(current)!;
    static double Channel(double v) { v /= 255; return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
    static double Luminance(Color c) => .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
    static double Contrast(Color a, Color b) { double x = Luminance(a), y = Luminance(b); return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05); }
    static Color Over(Color top, double alpha, Color bottom) => Color.FromRgb((byte)Math.Round(top.R * alpha + bottom.R * (1 - alpha)), (byte)Math.Round(top.G * alpha + bottom.G * (1 - alpha)), (byte)Math.Round(top.B * alpha + bottom.B * (1 - alpha)));
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        // 1. Preference.
        var fresh = new InterfacePreferences();
        var invalid = new InterfacePreferences { FullscreenStyle = "neon" };
        invalid.Validate();
        var missing = new InterfacePreferences { FullscreenStyle = null! };
        missing.Validate();
        string json = JsonSerializer.Serialize(new InterfacePreferences { FullscreenStyle = "glass" });
        var copy = JsonSerializer.Deserialize<InterfacePreferences>(json)!;
        Check(fresh.FullscreenStyle == "classic" && invalid.FullscreenStyle == "classic" && missing.FullscreenStyle == "classic" && copy.FullscreenGlass && !json.Contains("\"FullscreenGlass\""), "Classic is the default, invalid values fall back to it and the style round-trips", new { json });
        // 2. Glass density and contrast over the brightest light (dark theme: the
        // light reaches 85 % at its center over a dark backdrop).
        var yellow = Color.FromRgb(230, 226, 40);
        var navy = Color.FromRgb(20, 30, 90);
        var canvas = Color.FromRgb(11, 11, 11);
        double bright = MainWindow.FullscreenGlassAlpha([yellow], false), dark = MainWindow.FullscreenGlassAlpha([navy], false), lightTheme = MainWindow.FullscreenGlassAlpha([Color.FromRgb(250, 240, 200)], true);
        // Light behind, then the tint, the white frost and sheen at mid height
        // (about 9 %) and the colored glow of a loud light inside the glass.
        var behind = Over(yellow, .85, canvas);
        var glass = Over(yellow, .17 * .67, Over(Colors.White, .09, Over(canvas, bright, behind)));
        double ink = Contrast(Color.FromRgb(240, 240, 240), glass);
        Check(bright > dark && bright <= .68 && dark >= .34 && dark < .40 && lightTheme >= .5 && lightTheme <= .72, "Glass is denser over bright light and stays translucent", new { bright, dark, lightTheme });
        Check(ink >= 4, "White text keeps at least 4:1 contrast on glass over the brightest yellow light", new { ink, glass = glass.ToString() });
        // 3. Real window.
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        Themes.Apply("dark");
        MainWindow? window = null;
        try
        {
            string audioFile = Path.Combine(directory, "fixture.flac");
            File.WriteAllText(audioFile, "Metadata fixture, never decoded or played.");
            var sun = new Track { Path = audioFile, Title = "Bright track", Artist = "Light Artist", AlbumArtist = "Light Artist", Album = "Sun", Cover = Png(directory, "sun.png", 240, 220, 60), Seconds = 60, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" };
            using (var db = new LibraryStore())
                db.SaveMany([sun]);
            InterfaceSettings.Current = new InterfacePreferences { FullscreenStyle = "glass", ShowWaveforms = false };
            InterfaceSettings.Current.Save(InterfaceSettings.Path);
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1300, Height = 820 };
            current = window;
            window.Show();
            for (int i = 0; i < 400 && !Field<bool>(window, "libraryReady"); i++)
                await Task.Delay(10);
            var layer = Field<FullscreenGlassLayer>(window, "fullscreenGlass");
            var modules = new[] { Field<InnerAccentBorder>(window, "TransportBox"), Field<InnerAccentBorder>(window, "ScopeFrame"), Field<InnerAccentBorder>(window, "SignalBox") };
            var toggle = Field<Button>(window, "FullscreenStyleToggle");
            var controls = Field<ContentControl>(window, "FullscreenControls");
            var slide = Field<TranslateTransform>(window, "FullscreenControlsSlide");
            var panel = Field<Border>(window, "PlayerPanel");
            var root = Field<Grid>(window, "FullscreenRoot");
            Check(layer.Visibility == Visibility.Collapsed && modules.All(m => !m.PlainPresentation), "Outside fullscreen the player modules draw their own cards");
            Call(window, "ShowTrackDetails", sun);
            window.UpdateLayout();
            await Task.Delay(100);
            window.UpdateLayout();
            Size SizeOf(FrameworkElement e) => new(Math.Round(e.ActualWidth, 1), Math.Round(e.ActualHeight, 1));
            var windowed = new[] { SizeOf(modules[0]), SizeOf(modules[2]) };
            double windowedHeight = panel.ActualHeight;
            var windowedPadding = panel.Padding;
            Call(window, "EnterFullscreenPlayer");
            Check(layer.Visibility == Visibility.Visible && layer.Progress == 0 && modules.All(m => m.PlainPresentation), "Glass style starts with the regular cards, drawn by the glass layer", new { layer.Progress });
            // The change starts shortly after entering, not after 5 seconds.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            double started = -1, finished = -1;
            bool animated = SystemParameters.ClientAreaAnimation, partial = false;
            while (watch.Elapsed.TotalSeconds < 4 && finished < 0)
            { await Task.Delay(15); double value = layer.Progress; if (value > 0 && started < 0) started = watch.Elapsed.TotalSeconds; if (value > 0 && value < 1) partial = true; if (value >= 1) finished = watch.Elapsed.TotalSeconds; }
            Check(started >= .5 && started <= 1.3 && finished > 0 && finished <= 2.6 && (partial || !animated), "The cards start turning into glass within about a second and finish smoothly", new { started, finished, partial });
            window.UpdateLayout();
            var cards = layer.Cards().ToList();
            Check(cards.Count == 3, "All three player modules have glass", new { cards = cards.Count });
            var full = new[] { SizeOf(modules[0]), SizeOf(modules[2]) };
            Check(full.SequenceEqual(windowed) && Math.Abs(panel.ActualHeight - windowedHeight) < .6 && panel.Padding == windowedPadding, "The player module keeps its windowed size in fullscreen", new { windowed = windowed.Select(s => s.ToString()), fullscreen = full.Select(s => s.ToString()), windowedHeight, fullscreenHeight = panel.ActualHeight });
            Check(cards.All(c => c.Bounds.Width > 40 && c.Bounds.Height > 40) && cards.Zip(modules).All(p => Math.Abs(p.First.Bounds.Left - p.Second.TranslatePoint(new Point(), controls).X) < .5), "Glass cards line up with the player modules", new { bounds = cards.Select(c => c.Bounds.ToString()) });
            Check(toggle.IsVisible && toggle.ToolTip as string == L.T("Klasik tam ekran görünümüne geç"), "The top-right toggle is shown and offers the classic style", new { toolTip = toggle.ToolTip });
            // Past the 5-second idle time: the controls and the visualizer stay on.
            // Idle past 5 seconds, set directly so real pointer motion cannot interfere.
            var idle = Field<FullscreenControlsIdleState>(window, "fullscreenControlsIdle");
            idle.Reset(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency - 6, new Point());
            Call(window, "FullscreenControlsIdleTick");
            await Task.Delay(400);
            window.UpdateLayout();
            Check(idle.Hidden && Shown(), "After 5 idle seconds the visualizer keeps running in the glass style", new { idleHidden = idle.Hidden });
            Check(layer.Progress == 1 && controls.IsEnabled && controls.IsHitTestVisible && Math.Abs(slide.Y) < .01, "Glass is complete and the controls stay visible and usable", new { layer.Progress, slide.Y, idleHidden = idle.Hidden });
            Check(Math.Abs(Field<TranslateTransform>(window, "FullscreenArtworkShift").Y) < .01, "The artwork keeps its place above the controls");
            var muted = (SolidColorBrush)panel.Resources["Muted"];
            var tint = Over(canvas, layer.TintAlpha, Over(Color.FromRgb(240, 226, 90), .85, canvas));
            Check(panel.Resources.Contains("SelectedSurface") && panel.Resources.Contains("HoverSurface") && Contrast(muted.Color, tint) > Contrast(((SolidColorBrush)Application.Current.Resources["Muted"]).Color, tint), "Secondary text and tracks get stronger tones on glass", new { muted = muted.Color.ToString(), layer.TintAlpha });
            Snapshot(root, Path.Combine(directory, "glass-dark.png"));
            // Loud music: the lights brighten and the glass picks up their color.
            Call(window, "ApplyFullscreenAura", new AuraFrame(1.12, 1, 1.14, .75, 1.12, .7, .02, .01, .6));
            window.UpdateLayout();
            Snapshot(root, Path.Combine(directory, "glass-loud.png"));
            // Toggle to classic: back to cards, auto-hide resumes.
            Call(window, "FullscreenStyle_Click", toggle, new RoutedEventArgs());
            await Task.Delay(700);
            window.UpdateLayout();
            string saved = File.ReadAllText(InterfaceSettings.Path);
            Check(layer.Visibility == Visibility.Collapsed && modules.All(m => !m.PlainPresentation) && !panel.Resources.Contains("Muted") && saved.Contains("\"FullscreenStyle\":\"classic\"") && Field<System.Windows.Threading.DispatcherTimer>(window, "fullscreenControlsIdleTimer").IsEnabled, "The toggle switches to classic, saves it and resumes auto-hide", new { saved = saved.Contains("classic") });
            Check(toggle.ToolTip as string == L.T("Cam görünümüne geç"), "The toggle then offers the glass style");
            // Idle past 5 seconds, set directly so real pointer motion cannot interfere.
            idle.Reset(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency - 6, new Point());
            Call(window, "FullscreenControlsIdleTick");
            await Task.Delay(500);
            window.UpdateLayout();
            Check(slide.Y > 10 && !controls.IsEnabled && !Shown(), "Classic hides the controls and pauses the visualizer after 5 idle seconds", new { slide.Y });
            // Toggle to glass while hidden: controls return and turn into glass at once.
            Call(window, "FullscreenStyle_Click", toggle, new RoutedEventArgs());
            await Task.Delay(1300);
            window.UpdateLayout();
            Check(Math.Abs(slide.Y) < .01 && controls.IsEnabled && layer.Progress == 1 && File.ReadAllText(InterfaceSettings.Path).Contains("\"FullscreenStyle\":\"glass\""), "Switching to glass brings the controls back as glass", new { slide.Y, layer.Progress });
            // With the settings window open, the toggle is still saved and closing
            // the window without saving keeps it; other previewed settings are not saved.
            Call(window, "OpenSettings", "player");
            var dialog = Field<Window?>(window, "settingsWindow");
            InterfaceSettings.Current.CardGap = 19;
            Call(window, "FullscreenStyle_Click", toggle, new RoutedEventArgs());
            await Task.Delay(700);
            string whileOpen = File.ReadAllText(InterfaceSettings.Path);
            dialog?.Close();
            await Task.Delay(300);
            window.UpdateLayout();
            Check(dialog != null && whileOpen.Contains("\"FullscreenStyle\":\"classic\"") && !whileOpen.Contains("\"CardGap\":19") && InterfaceSettings.Current.FullscreenStyle == "classic" && InterfaceSettings.Current.CardGap != 19 && layer.Visibility == Visibility.Collapsed, "A toggle made while settings are open survives closing them without saving", new { style = InterfaceSettings.Current.FullscreenStyle });
            Call(window, "FullscreenStyle_Click", toggle, new RoutedEventArgs());
            await Task.Delay(1300);
            window.UpdateLayout();
            // Light theme.
            Themes.Apply("light");
            Call(window, "ApplyInterfacePreferences", true);
            Call(window, "UpdateFullscreenLayout");
            await Task.Delay(1100);
            window.UpdateLayout();
            Check(layer.LightTheme && layer.Progress == 1 && modules.All(m => m.PlainPresentation), "Light theme uses white glass and keeps the style", new { layer.TintAlpha });
            Snapshot(root, Path.Combine(directory, "glass-light.png"));
            Themes.Apply("dark");
            Call(window, "ApplyInterfacePreferences", true);
            // Leaving: fullscreen closes at once and the glass turns back into the
            // theme's cards in the window at the same time.
            Call(window, "ExitFullscreenPlayer");
            bool closedAtOnce = !Field<bool>(window, "fullscreenPlayer") && Field<Grid>(window, "FullscreenRoot").Visibility == Visibility.Collapsed;
            await Task.Delay(280);
            window.UpdateLayout();
            double leaving = layer.Progress;
            var windowedCards = layer.Cards().ToList();
            Check(closedAtOnce, "Leaving fullscreen does not wait for the glass");
            if (animated)
                Check(layer.Parent == Field<Grid>(window, "WindowRoot") && layer.IsVisible && leaving > 0 && leaving < 1 && windowedCards.Count == 3 && windowedCards.Zip(modules).All(p => Math.Abs(p.First.Bounds.Left - p.Second.TranslatePoint(new Point(), panel).X) < .5) && !panel.Resources.Contains("Muted"), "The glass turns back into the theme's cards in the window, aligned with the player", new { leaving, cards = windowedCards.Select(c => c.Bounds.ToString()) });
            await Task.Delay(700);
            window.UpdateLayout();
            Check(layer.Visibility == Visibility.Collapsed && modules.All(m => !m.PlainPresentation) && !panel.Resources.Contains("Muted"), "Then the window shows the regular player");
            // Entering again during that change brings the glass back into fullscreen.
            Call(window, "EnterFullscreenPlayer");
            await Task.Delay(1800);
            Call(window, "ExitFullscreenPlayer");
            Call(window, "EnterFullscreenPlayer");
            Check(layer.Parent == Field<Grid>(window, "FullscreenControlsHotzone") && layer.Progress == 0 && modules.All(m => m.PlainPresentation), "Re-entering during the change moves the glass back into fullscreen");
            await Task.Delay(2600);
            Check(layer.Progress == 1, "and turns it into glass again", new { layer.Progress });   // Closing the window leaves fullscreen at once.
            Call(window, "EnterFullscreenPlayer");
            await Task.Delay(1800);
            Call(window, "ExitFullscreenPlayerNow");
            Check(!Field<bool>(window, "fullscreenPlayer") && layer.Visibility == Visibility.Collapsed, "Immediate exit (window closing) skips the animation");
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Glass tests never open audio output");
            results.Add(new { name = "Client area animation enabled", passed = true, details = new { animated } });
        }
        finally { window?.Close(); }
        await File.WriteAllTextAsync(Path.Combine(directory, "fullscreen-glass-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Fullscreen glass tests failed; see fullscreen-glass-results.json");
    }
}
