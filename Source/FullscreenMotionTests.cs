using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
namespace Faemyr;
// Fullscreen aura and track-change transitions. Synthetic signals and
// metadata-only fixtures; no audio device is opened.
public static class FullscreenMotionTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static object? Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static float[] Tone(double frequency, int rate, double amplitude, int count, double sign = 1) => Enumerable.Range(0, count).Select(i => (float)(sign * amplitude * Math.Sin(2 * Math.PI * frequency * i / rate))).ToArray();
    static string Png(string directory, string name, int red, int blue) { string path = System.IO.Path.Combine(directory, name); var pixels = new byte[64 * 64 * 4]; for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = (byte)blue; pixels[i + 1] = 30; pixels[i + 2] = (byte)red; pixels[i + 3] = 255; } var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 256))); using (var file = File.Create(path)) png.Save(file); return path; }
    static void Snapshot(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var scaled = new TransformedBitmap(bitmap, new ScaleTransform(.5, .5));
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(scaled));
        using var file = File.Create(path);
        png.Save(file);
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        // 1. Band split.
        int rate = 48000, n = 3840;
        var bass = FullscreenAura.Bands(Tone(60, rate, .4, n), Tone(60, rate, .4, n), 2, rate);
        var mid = FullscreenAura.Bands(Tone(1000, rate, .4, n), Tone(1000, rate, .4, n), 2, rate);
        var treble = FullscreenAura.Bands(Tone(8000, rate, .4, n), Tone(8000, rate, .4, n), 2, rate);
        Check(bass.Bass > bass.Mid && bass.Bass > bass.Treble && mid.Mid > mid.Bass && mid.Mid > mid.Treble && treble.Treble > treble.Bass && treble.Treble > treble.Mid, "Bass, mid and treble tones drive their own bands", new { bass, mid, treble });
        var opposite = FullscreenAura.Bands(Tone(60, rate, .4, n), Tone(60, rate, .4, n, -1), 2, rate);
        Check(Math.Abs(opposite.Bass - bass.Bass) < 1e-9 && FullscreenAura.Bands(new float[n], new float[n], 2, rate) == default && FullscreenAura.Bands([], [], 2, rate) == default, "Opposite-phase stereo is not cancelled; silence and empty captures are zero");
        var broken = FullscreenAura.Bands([float.NaN, float.PositiveInfinity, 1], [-1, 0, float.NegativeInfinity], 2, rate);
        Check(double.IsFinite(broken.Bass) && double.IsFinite(broken.Mid) && double.IsFinite(broken.Treble), "Nonfinite samples cannot corrupt the bands");
        // 2. Motion model.
        var aura = new FullscreenAura();
        var rest = aura.Step(default, true, false, 1d / 60);
        for (int i = 0; i < 60; i++)
            aura.Step(new(.85, .6, .5), true, false, 1d / 60);
        var loud = aura.Frame;
        Check(loud.PrimaryOpacity - rest.PrimaryOpacity >= .35 && loud.PrimaryScale >= 1.08 && loud.SecondaryOpacity - rest.SecondaryOpacity >= .25 && loud.AccentOpacity - rest.AccentOpacity >= .2, "Loud music visibly brightens and enlarges the lights (beyond the previous 22 % shade range)", new { rest, loud });
        var beat = new FullscreenAura();
        for (int i = 0; i < 120; i++)
            beat.Step(new(.15, .2, .1), true, false, 1d / 60);
        beat.Step(new(.95, .2, .1), true, false, 1d / 60);
        double hit = beat.Frame.Pulse;
        for (int i = 0; i < 42; i++)
            beat.Step(new(.15, .2, .1), true, false, 1d / 60);
        Check(hit > .5 && beat.Frame.Pulse < .1, "A bass onset gives a pulse that fades within 0.7 s", new { hit, after = beat.Frame.Pulse });
        var slow = new FullscreenAura();
        var fast = new FullscreenAura();
        for (int i = 0; i < 30; i++)
            slow.Step(new(.6, .4, .3), true, false, 1d / 30);
        for (int i = 0; i < 60; i++)
            fast.Step(new(.6, .4, .3), true, false, 1d / 60);
        Check(Math.Abs(slow.Frame.PrimaryOpacity - fast.Frame.PrimaryOpacity) < .02 && Math.Abs(slow.Frame.DriftX - fast.Frame.DriftX) < .005, "Motion is independent of the display frame rate", new { slow = slow.Frame, fast = fast.Frame });
        double drift = 0;
        var moving = new FullscreenAura();
        for (int i = 0; i < 60 * 120; i++)
        { var f = moving.Step(new(.9, .9, .9), true, false, 1d / 60); drift = Math.Max(drift, Math.Max(Math.Abs(f.DriftX), Math.Abs(f.DriftY))); }
        Check(drift > .03 && drift <= .081, "Lights drift slowly and stay within 8 % of the screen", new { drift });
        for (int i = 0; i < 180; i++)
            moving.Step(new(.9, .9, .9), false, false, 1d / 60);
        Check(moving.Settled && moving.Frame.PrimaryOpacity == rest.PrimaryOpacity && moving.Frame.PrimaryScale == 1, "Pausing settles to a still glow within 3 s");
        var lightAura = new FullscreenAura();
        for (int i = 0; i < 60; i++)
            lightAura.Step(new(.85, .6, .5), true, true, 1d / 60);
        Check(lightAura.Frame.PrimaryOpacity < loud.PrimaryOpacity, "Light theme uses softer light");
        var invalid = new FullscreenAura();
        var bad = invalid.Step(new(double.NaN, double.PositiveInfinity, -3), true, false, double.NaN);
        Check(new[] { bad.PrimaryOpacity, bad.SecondaryOpacity, bad.AccentOpacity }.All(o => o >= 0 && o <= 1) && double.IsFinite(bad.PrimaryScale), "Invalid input and timing stay bounded");
        // 3. Real window: layering, colors and track-change transitions.
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        try
        {
            string audioFile = System.IO.Path.Combine(directory, "fixture.flac");
            File.WriteAllText(audioFile, "Metadata fixture, never decoded or played.");
            var red = new Track { Path = audioFile, Title = "Red track", Artist = "Red Artist", AlbumArtist = "Red Artist", Album = "Red", Cover = Png(directory, "red.png", 220, 20), Seconds = 60, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" };
            var blue = new Track { Path = audioFile + "#2", Title = "Blue track", Artist = "Blue Artist", AlbumArtist = "Blue Artist", Album = "Blue", Cover = Png(directory, "blue.png", 20, 220), Seconds = 60, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" };
            using (var db = new LibraryStore())
                db.SaveMany([red, blue]);
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1300, Height = 820 };
            window.Show();
            for (int i = 0; i < 400 && !Field<bool>(window, "libraryReady"); i++)
                await Task.Delay(10);
            Call(window, "ShowTrackDetails", red);
            Call(window, "EnterFullscreenPlayer");
            for (int i = 0; i < 300 && window.WindowState != WindowState.Maximized; i++)
                await Task.Delay(10);
            await Task.Delay(300);
            window.UpdateLayout();
            var root = Field<Grid>(window, "FullscreenRoot");
            var layer = Field<Canvas>(window, "fullscreenAuraLayer");
            var previousBackdrop = Field<Border>(window, "fullscreenPreviousBackdrop");
            var shapes = Field<Ellipse[]>(window, "auraShapes");
            var brushes = Field<RadialGradientBrush[]>(window, "auraBrushes");
            int backdrop = root.Children.IndexOf(Field<Border>(window, "FullscreenColorBackdrop"));
            Check(root.Children.IndexOf(previousBackdrop) == backdrop + 1 && root.Children.IndexOf(layer) == backdrop + 2 && root.Children.IndexOf(Field<Border>(window, "FullscreenAmbientShade")) == backdrop + 3, "The aura sits between the album gradient and the loudness shade, under all player content");
            Check(shapes.All(s => s.Opacity > 0 && s.Width > 100) && brushes[0].GradientStops[0].Color.R > brushes[0].GradientStops[0].Color.B * 2, "The resting aura is visible and colored from the red cover", new { opacity = shapes.Select(s => s.Opacity), color = brushes[0].GradientStops[0].Color.ToString() });
            var cover = Field<Border>(window, "FullscreenCover");
            var center = cover.TranslatePoint(new Point(cover.ActualWidth / 2, cover.ActualHeight / 2), root);
            var primary = shapes[0];
            var shift = (TranslateTransform)((TransformGroup)primary.RenderTransform).Children[1];
            Check(Math.Abs(shift.X + primary.Width / 2 - center.X) < root.ActualWidth * .09 && Math.Abs(shift.Y + primary.Height / 2 - center.Y) < root.ActualHeight * .09, "The main light is centered behind the album cover");
            Snapshot(root, System.IO.Path.Combine(directory, "aura-rest.png"));
            Call(window, "ApplyFullscreenAura", loud);
            window.UpdateLayout();
            var scale = (ScaleTransform)((TransformGroup)primary.RenderTransform).Children[0];
            Check(Math.Abs(primary.Opacity - loud.PrimaryOpacity) < .001 && Math.Abs(scale.ScaleX - loud.PrimaryScale) < 1e-9, "Frames drive the real lights' opacity and scale");
            Snapshot(root, System.IO.Path.Combine(directory, "aura-loud.png"));
            Call(window, "ApplyFullscreenAura", rest);
            bool animated = SystemParameters.ClientAreaAnimation;
            var coverPrevious = Field<Border>(window, "fullscreenCoverPrevious");
            var track = Field<StackPanel>(window, "FullscreenTrack");
            Call(window, "ShowTrackDetails", blue);
            await Task.Delay(180);
            if (animated)
            {
                // 180 ms into the 650 ms cover fade and the 480 ms text fade.
                Check(coverPrevious.Visibility == Visibility.Visible && coverPrevious.Background is ImageBrush && coverPrevious.Opacity > 0 && coverPrevious.Opacity < 1, "The previous cover fades out over the new one", new { coverPrevious.Opacity });
                Check(track.Opacity < 1 && Field<ContentControl>(window, "FullscreenLyricsHost").Opacity < 1, "Title and lyrics fade in", new { track.Opacity });
            }
            await Task.Delay(270);
            if (animated)
            {
                // Midway through the 900 ms color crossfade.
                var midColor = brushes[0].GradientStops[0].Color;
                Check(previousBackdrop.Visibility == Visibility.Visible && previousBackdrop.Opacity > 0 && previousBackdrop.Opacity < 1, "The album gradient crossfades", new { previousBackdrop.Opacity });
                Check(midColor.R > 40 && midColor.B > 40, "Light colors pass through intermediate colors", new { color = midColor.ToString() });
            }
            await Task.Delay(900);
            window.UpdateLayout();
            var endColor = brushes[0].GradientStops[0].Color;
            Check(coverPrevious.Visibility == Visibility.Collapsed && coverPrevious.Background == null && previousBackdrop.Visibility == Visibility.Collapsed && previousBackdrop.Background == null && track.Opacity == 1, "Transitions finish cleanly within a second");
            Check(endColor.B > endColor.R * 2 && Field<TextBlock>(window, "DetailTitle").Text == "Blue track", "Colors settle on the new blue cover", new { color = endColor.ToString() });
            Call(window, "ShowTrackDetails", red);
            Call(window, "ShowTrackDetails", blue);
            Call(window, "ShowTrackDetails", red);
            await Task.Delay(1100);
            Check(coverPrevious.Visibility == Visibility.Collapsed && brushes[0].GradientStops[0].Color.R > brushes[0].GradientStops[0].Color.B * 2, "Rapid track changes settle on the last track");
            Call(window, "ExitFullscreenPlayer");
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Fullscreen motion tests never open audio output");
            results.Add(new { name = "Client area animation enabled", passed = true, details = new { animated } });
        }
        finally { window?.Close(); }
        await File.WriteAllTextAsync(System.IO.Path.Combine(directory, "fullscreen-motion-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Fullscreen motion tests failed; see fullscreen-motion-results.json");
    }
}
