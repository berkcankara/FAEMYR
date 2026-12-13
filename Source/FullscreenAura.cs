using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Faemyr;

public readonly record struct AuraBands(double Bass, double Mid, double Treble);
public readonly record struct AuraFrame(double PrimaryScale, double PrimaryOpacity, double SecondaryScale, double SecondaryOpacity, double AccentScale, double AccentOpacity, double DriftX, double DriftY, double Pulse);

// Music-reactive light behind the fullscreen player. Visual analysis only:
// it reads the captured output and never changes samples or volume.
public sealed class FullscreenAura
{
    double bass, mid, treble, average, pulse, phase;
    public AuraFrame Frame { get; private set; }
    public bool Settled { get; private set; } = true;
    public FullscreenAura() { Frame = Compose(false); }
    // Loudness of a band mapped to 0..1 on a decibel scale.
    static double Level(double power, double offsetDb) => power <= 0 || !double.IsFinite(power) ? 0 : Math.Pow(Math.Clamp((10 * Math.Log10(power) + offsetDb) / 40, 0, 1), 1.3);
    // Second-order filters per channel (so opposite-phase stereo is not
    // cancelled): bass below 150 Hz, mid 250 Hz–2.5 kHz, treble above 3 kHz.
    public static AuraBands Bands(ReadOnlySpan<float> left, ReadOnlySpan<float> right, int channels, int sampleRate)
    {
        int count = channels > 1 ? Math.Min(left.Length, right.Length) : left.Length;
        if (count == 0 || sampleRate < 8000)
            return default;
        static Biquad Filter(EqualizerBandType type, double frequency, int rate) => Biquad.Design(new EqualizerBand(type, frequency, 0, Math.Sqrt(.5)), rate) ?? new Biquad(1, 0, 0, 0, 0);
        Biquad lowPass = Filter(EqualizerBandType.LowPass, 150, sampleRate), midHigh = Filter(EqualizerBandType.HighPass, 250, sampleRate), midLow = Filter(EqualizerBandType.LowPass, 2500, sampleRate), highPass = Filter(EqualizerBandType.HighPass, 3000, sampleRate);
        static double Run(in Biquad f, double x, ref double s1, ref double s2)
        { double y = f.B0 * x + s1; s1 = f.B1 * x - f.A1 * y + s2; s2 = f.B2 * x - f.A2 * y; return y; }
        double bassPower = 0, midPower = 0, treblePower = 0;
        int used = channels > 1 ? 2 : 1;
        for (int c = 0; c < used; c++)
        {
            var samples = c == 0 ? left : right;
            double a1 = 0, a2 = 0, b1 = 0, b2 = 0, c1 = 0, c2 = 0, d1 = 0, d2 = 0;
            for (int i = 0; i < count; i++)
            {
                float raw = samples[i];
                double x = float.IsFinite(raw) ? Math.Clamp((double)raw, -1, 1) : 0;
                double b = Run(lowPass, x, ref a1, ref a2), m = Run(midLow, Run(midHigh, x, ref b1, ref b2), ref c1, ref c2), t = Run(highPass, x, ref d1, ref d2);
                bassPower += b * b;
                midPower += m * m;
                treblePower += t * t;
            }
        }
        double n = count * used;
        // Music carries less energy in higher bands; the offsets balance them.
        return new(Level(bassPower / n, 46), Level(midPower / n, 50), Level(treblePower / n, 56));
    }
    public AuraFrame Step(AuraBands bands, bool playing, bool light, double seconds)
    {
        double dt = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, .1) : 0;
        static double Safe(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
        double b = playing ? Safe(bands.Bass) : 0, m = playing ? Safe(bands.Mid) : 0, t = playing ? Safe(bands.Treble) : 0;
        double Follow(double current, double target, double attack, double release) => current + (target - current) * (1 - Math.Exp(-dt / (target > current ? attack : release)));
        bass = Follow(bass, b, .05, .28);
        mid = Follow(mid, m, .06, .32);
        treble = Follow(treble, t, .03, .18);
        average = Follow(average, b, 1.2, 1.2);
        // A bass onset well above its recent average gives a short pulse.
        double onset = Math.Clamp((b - average - .04) * 4, 0, 1);
        pulse = Math.Max(pulse * Math.Exp(-dt / .22), playing ? onset : 0);
        if (playing)
            phase += dt * (.22 + .55 * (bass + mid) / 2);
        Frame = Compose(light);
        Settled = !playing && bass < .002 && mid < .002 && treble < .002 && pulse < .002;
        if (Settled)
        { bass = mid = treble = pulse = 0; Frame = Compose(light); }
        return Frame;
    }
    AuraFrame Compose(bool light)
    {
        double k = light ? .55 : 1;
        return new(1 + .10 * bass + .16 * pulse, Math.Min(1, k * (.30 + .45 * bass + .20 * pulse)), 1 + .14 * mid, Math.Min(1, k * (.20 + .50 * mid)), 1 + .12 * treble, Math.Min(1, k * (.12 + .55 * treble)),
         Math.Sin(phase * .7) * .05 + Math.Sin(phase * .31) * .03, Math.Sin(phase * .53) * .04, pulse);
    }
    public void Reset() { bass = mid = treble = average = pulse = 0; Settled = true; Frame = Compose(false); }
}

public partial class MainWindow
{
    readonly FullscreenAura fullscreenAura = new();
    Canvas fullscreenAuraLayer = null!; Border fullscreenPreviousBackdrop = null!;
    readonly Ellipse[] auraShapes = new Ellipse[3]; readonly RadialGradientBrush[] auraBrushes = new RadialGradientBrush[3];
    readonly ScaleTransform[] auraScales = new ScaleTransform[3]; readonly TranslateTransform[] auraShifts = new TranslateTransform[3];
    int fullscreenBackdropVersion;
    static readonly double[] AuraStops = [.85, .38, 0];
    void InitializeFullscreenAura()
    {
        fullscreenPreviousBackdrop = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        fullscreenAuraLayer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        for (int i = 0; i < 3; i++)
        {
            var brush = new RadialGradientBrush();
            foreach (var (alpha, offset) in AuraStops.Zip(new[] { 0, .45, 1.0 }))
                brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha * 255), 0, 0, 0), offset));
            auraBrushes[i] = brush;
            auraScales[i] = new ScaleTransform();
            auraShifts[i] = new TranslateTransform();
            auraShapes[i] = new Ellipse { Fill = brush, RenderTransform = new TransformGroup { Children = { auraScales[i], auraShifts[i] } }, Opacity = 0 };
            fullscreenAuraLayer.Children.Add(auraShapes[i]);
        }
        // Order: album gradient, the previous gradient fading out, the aura, the
        // loudness shade and then the player content.
        int index = FullscreenRoot.Children.IndexOf(FullscreenColorBackdrop) + 1;
        FullscreenRoot.Children.Insert(index, fullscreenPreviousBackdrop);
        FullscreenRoot.Children.Insert(index + 1, fullscreenAuraLayer);
        FullscreenRoot.SizeChanged += (_, _) => { LayoutFullscreenAura(); ApplyFullscreenAura(fullscreenAura.Frame); };
    }
    void LayoutFullscreenAura()
    {
        double size = Math.Min(FullscreenRoot.ActualWidth, FullscreenRoot.ActualHeight);
        if (size < 1)
            return;
        double[] diameters = [size * 1.25, size * 1.0, size * .85];
        for (int i = 0; i < 3; i++)
        { auraShapes[i].Width = auraShapes[i].Height = diameters[i]; auraScales[i].CenterX = auraScales[i].CenterY = diameters[i] / 2; }
    }
    void ApplyFullscreenAura(AuraFrame frame)
    {
        double w = FullscreenRoot.ActualWidth, h = FullscreenRoot.ActualHeight;
        if (w < 1 || h < 1)
            return;
        // The main light follows the album artwork, including centering motion.
        var cover = FullscreenCover.IsVisible && FullscreenCover.ActualWidth > 0 ? FullscreenCover.TranslatePoint(new Point(FullscreenCover.ActualWidth / 2, FullscreenCover.ActualHeight / 2), FullscreenRoot) : new Point(w * .3, h * .5);
        Point[] centers = [new(cover.X + frame.DriftX * w, cover.Y + frame.DriftY * h), new(w * .80 - frame.DriftX * w * .6, h * .24 + frame.DriftY * h), new(w * .58 + frame.DriftY * w * .5, h * .86 - frame.DriftX * h * .5)];
        double[] scales = [frame.PrimaryScale, frame.SecondaryScale, frame.AccentScale], opacities = [frame.PrimaryOpacity, frame.SecondaryOpacity, frame.AccentOpacity];
        for (int i = 0; i < 3; i++)
        {
            double d = auraShapes[i].Width;
            if (!double.IsFinite(d))
                continue;
            auraShifts[i].X = centers[i].X - d / 2;
            auraShifts[i].Y = centers[i].Y - d / 2;
            auraScales[i].ScaleX = auraScales[i].ScaleY = scales[i];
            if (Math.Abs(auraShapes[i].Opacity - opacities[i]) > .0005)
                auraShapes[i].Opacity = opacities[i];
        }
        if (fullscreenGlass?.Visibility == Visibility.Visible)
            PlaceFullscreenGlassLights(centers, [auraShapes[0].Width / 2 * scales[0], auraShapes[1].Width / 2 * scales[1], auraShapes[2].Width / 2 * scales[2]], opacities);
    }
    // Bright, saturated light colors from the artwork, kept dark enough under
    // light text in dark themes and soft in the light theme.
    static Color AuraColor(Color color, bool light)
    {
        if (light)
            return Color.FromRgb((byte)(color.R + (255 - color.R) * .35), (byte)(color.G + (255 - color.G) * .35), (byte)(color.B + (255 - color.B) * .35));
        // Clearly brighter than the album gradient behind it, with a slight lift
        // toward white so even dark covers produce visible light.
        double max = Math.Max(1.0, Math.Max(color.R, Math.Max(color.G, (double)color.B)));
        double scale = Math.Min(2.4, 200 / max);
        byte Lift(double channel) => (byte)Math.Min(255, channel * scale * .9 + 22);
        return Color.FromRgb(Lift(color.R), Lift(color.G), Lift(color.B));
    }
    void SetFullscreenAuraColors((Color First, Color Second)? dominant, bool light, bool animate)
    {
        var fallback = ((SolidColorBrush)FindResource("Accent")).Color;
        var (first, second) = dominant ?? (fallback, fallback);
        var mixed = Color.FromRgb((byte)((first.R + second.R) / 2), (byte)((first.G + second.G) / 2), (byte)((first.B + second.B) / 2));
        Color[] colors = [AuraColor(first, light), AuraColor(second, light), AuraColor(mixed, light)];
        for (int i = 0; i < 3; i++)
            for (int s = 0; s < 3; s++)
            {
                var stop = auraBrushes[i].GradientStops[s];
                var target = Color.FromArgb((byte)(AuraStops[s] * 255), colors[i].R, colors[i].G, colors[i].B);
                var current = stop.Color;
                stop.BeginAnimation(GradientStop.ColorProperty, null);
                stop.Color = target;
                if (animate)
                    stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(current, target, TimeSpan.FromMilliseconds(900)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop });
            }
        UpdateFullscreenGlassLights(colors, light, animate);
    }
    // Crossfades the album gradient: the old one stays on top and fades out.
    void SetFullscreenBackdrop(Brush next, bool animate)
    {
        var previous = FullscreenColorBackdrop.Background;
        FullscreenColorBackdrop.Background = next;
        int version = ++fullscreenBackdropVersion;
        fullscreenPreviousBackdrop.BeginAnimation(OpacityProperty, null);
        if (!animate || previous == null)
        { fullscreenPreviousBackdrop.Visibility = Visibility.Collapsed; fullscreenPreviousBackdrop.Background = null; return; }
        fullscreenPreviousBackdrop.Background = previous;
        fullscreenPreviousBackdrop.Opacity = 1;
        fullscreenPreviousBackdrop.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(900)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) => { if (version != fullscreenBackdropVersion) return; fullscreenPreviousBackdrop.Opacity = 0; fullscreenPreviousBackdrop.Visibility = Visibility.Collapsed; fullscreenPreviousBackdrop.Background = null; };
        fullscreenPreviousBackdrop.Opacity = 0;
        fullscreenPreviousBackdrop.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }
}
