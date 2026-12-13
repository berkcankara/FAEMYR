using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Faemyr;
// Translucent "glass" behind the fullscreen player modules. It draws under the
// controls only; the audio signal and the controls themselves are untouched.
// Progress 0 shows the regular card surface, 1 the glass; values between
// crossfade the two with a soft highlight sweeping across.
public sealed class FullscreenGlassLayer : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(FullscreenGlassLayer), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    readonly InnerAccentBorder[] targets;
    // The element whose slot this layer shares: the fullscreen controls host, or
    // the player panel itself while the glass turns back after leaving fullscreen.
    public FrameworkElement Reference { get; set; }
    // Draw the regular card surface while crossfading (the "player frames" setting).
    public bool ShowSurface { get; set; } = true;
    public bool LightTheme { get; private set; }
    public double TintAlpha { get; private set; }
    readonly LinearGradientBrush fill = new() { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
    // Light from the aura behind: a faint glow inside the glass and a stronger
    // refraction along its rim. Positions follow the aura every frame through
    // the brushes alone, without redrawing this element.
    readonly RadialGradientBrush[] glows = new RadialGradientBrush[3], rims = new RadialGradientBrush[3];
    Brush sheen = Brushes.Transparent, rimHighlight = Brushes.Transparent, frost = Brushes.Transparent; Pen? outline, innerEdge;
    readonly Brush[] shadows = new Brush[3];
    static readonly double[] ShadowSpread = [2, 5, 9];
    public FullscreenGlassLayer(FrameworkElement reference, params InnerAccentBorder[] modules)
    {
        Reference = reference;
        targets = modules;
        IsHitTestVisible = false;
        fill.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        fill.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        for (int i = 0; i < 3; i++)
        {
            glows[i] = Light([.0, .0, .0]);
            rims[i] = Light([.0, .0, .0]);
        }
        foreach (var target in targets)
            target.SizeChanged += (_, _) => InvalidateVisual();
        SizeChanged += (_, _) => InvalidateVisual();
        SetTheme(Color.FromRgb(11, 11, 11), .5, false, false);
        static RadialGradientBrush Light(double[] alphas)
        {
            var brush = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Opacity = 0 };
            foreach (var (alpha, offset) in alphas.Zip(new[] { 0, .45, 1.0 }))
                brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha * 255), 255, 255, 255), offset));
            return brush;
        }
    }
    public IReadOnlyList<InnerAccentBorder> Targets => targets;
    // Tint: the theme canvas in dark themes, white in the light theme. The
    // opacity is chosen by the caller from how bright the light behind can get.
    public void SetTheme(Color tint, double alpha, bool light, bool animate)
    {
        LightTheme = light;
        TintAlpha = Math.Clamp(alpha, 0, 1);
        Color Tint(double a)
        { var c = tint; c.A = (byte)Math.Round(Math.Clamp(a, 0, 1) * 255); return c; }
        // Slightly clearer at the top, denser at the bottom, as thick glass reads.
        Animate(fill.GradientStops[0], Tint(TintAlpha - (light ? .04 : .07)), animate);
        Animate(fill.GradientStops[1], Tint(TintAlpha + (light ? .04 : .05)), animate);
        // Frost: a little white diffused through the whole pane, strongest at the top.
        frost = Frozen(new SolidColorBrush(Color.FromArgb((byte)(light ? 0 : 12), 255, 255, 255)));
        sheen = Frozen(new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb((byte)(light ? 80 : 44), 255, 255, 255), 0), new(Color.FromArgb((byte)(light ? 18 : 10), 255, 255, 255), .55), new(Color.FromArgb(0, 255, 255, 255), 1) }, new Point(0, 0), new Point(0, 1)));
        // Specular rim: bright where light enters (top left), faint along the
        // sides and catching again at the bottom right.
        rimHighlight = Frozen(new LinearGradientBrush(new GradientStopCollection{
   new(Color.FromArgb((byte)(light?250:205),255,255,255),0),new(Color.FromArgb((byte)(light?140:52),255,255,255),.36),
   new(Color.FromArgb((byte)(light?110:26),255,255,255),.66),new(Color.FromArgb((byte)(light?210:120),255,255,255),1)}, new Point(0, 0), new Point(1, 1)));
        // The thickness of the glass: a second, softer line just inside the top edge.
        innerEdge = Frozen(new Pen(Frozen(new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb((byte)(light ? 150 : 60), 255, 255, 255), 0), new(Color.FromArgb(0, 255, 255, 255), .45), new(Color.FromArgb(0, 255, 255, 255), .8), new(Color.FromArgb((byte)(light ? 50 : 22), 255, 255, 255), 1) }, new Point(0, 0), new Point(0, 1))), 1.2));
        outline = light ? Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(30, 0, 0, 0))), 1)) : null;
        double[] shade = light ? [.07, .045, .02] : [.18, .10, .045];
        for (int i = 0; i < 3; i++)
            shadows[i] = Frozen(new SolidColorBrush(Color.FromArgb((byte)(shade[i] * 255), 0, 0, 0)));
        InvalidateVisual();
        static void Animate(GradientStop stop, Color target, bool animate)
        {
            var current = stop.Color;
            stop.BeginAnimation(GradientStop.ColorProperty, null);
            stop.Color = target;
            if (animate && current != target)
                stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(current, target, TimeSpan.FromMilliseconds(900)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop });
        }
    }
    public void SetLightColors(IReadOnlyList<Color> colors, bool light, bool animate)
    {
        // Interior glow stays faint so text keeps its contrast; the rim refracts more.
        double[] glow = light ? [.16, .07, 0] : [.17, .07, 0], rim = light ? [.70, .30, 0] : [.95, .45, 0];
        for (int i = 0; i < 3 && i < colors.Count; i++)
        { Set(glows[i], colors[i], glow); Set(rims[i], colors[i], rim); }
        void Set(RadialGradientBrush brush, Color color, double[] alphas)
        {
            for (int s = 0; s < 3; s++)
            {
                var stop = brush.GradientStops[s];
                var target = Color.FromArgb((byte)(alphas[s] * 255), color.R, color.G, color.B);
                var current = stop.Color;
                stop.BeginAnimation(GradientStop.ColorProperty, null);
                stop.Color = target;
                if (animate)
                    stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(current, target, TimeSpan.FromMilliseconds(900)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop });
            }
        }
    }
    // Outside fullscreen there are no aura lights behind the glass.
    public void HideLights() { foreach (var brush in glows.Concat(rims)) brush.Opacity = 0; }
    public void SetLight(int index, Point center, double radius, double opacity)
    {
        if (index < 0 || index > 2 || !double.IsFinite(radius) || radius < 1)
            return;
        foreach (var brush in new[] { glows[index], rims[index] })
        {
            if (brush.Center != center)
            { brush.Center = brush.GradientOrigin = center; }
            if (Math.Abs(brush.RadiusX - radius) > .25)
                brush.RadiusX = brush.RadiusY = radius;
            if (Math.Abs(brush.Opacity - opacity) > .0005)
                brush.Opacity = Math.Clamp(opacity, 0, 1);
        }
    }
    // Card rectangles in this layer's coordinates (it shares the controls' slot
    // and slide transform, so the reference element's space is this space).
    public IEnumerable<(InnerAccentBorder Target, Rect Bounds, double Radius)> Cards()
    {
        foreach (var target in targets)
        {
            if (!target.IsVisible || target.ActualWidth < 4 || target.ActualHeight < 4 || !Reference.IsAncestorOf(target))
                continue;
            Rect bounds;
            try
            { bounds = target.TransformToAncestor(Reference).TransformBounds(new Rect(target.RenderSize)); }
            catch (InvalidOperationException) { continue; }
            yield return (target, bounds, Math.Clamp(target.CornerRadius.TopLeft, 0, Math.Min(bounds.Width, bounds.Height) / 2));
        }
    }
    protected override void OnRender(DrawingContext dc)
    {
        double p = Math.Clamp(Progress, 0, 1);
        foreach (var (target, r, radius) in Cards())
        {
            if (p < 1 && ShowSurface && target.SurfaceImage() is { } image)
            { dc.PushOpacity(1 - p); dc.DrawImage(image, r); dc.Pop(); }
            if (p <= 0)
                continue;
            dc.PushOpacity(p);
            var shape = new RectangleGeometry(r, radius, radius);
            // A soft shadow outside the glass only; inside, the tint alone sets contrast.
            for (int i = 0; i < 3; i++)
            {
                double s = ShadowSpread[i];
                var outer = new RectangleGeometry(new Rect(r.X - s, r.Y - s + 3, r.Width + 2 * s, r.Height + 2 * s), radius + s, radius + s);
                dc.DrawGeometry(shadows[i], null, new CombinedGeometry(GeometryCombineMode.Exclude, outer, shape));
            }
            dc.DrawGeometry(fill, null, shape);
            dc.PushClip(shape);
            dc.DrawRectangle(frost, null, r);
            foreach (var glow in glows)
                dc.DrawRectangle(glow, null, r);
            dc.DrawRectangle(sheen, null, new Rect(r.X, r.Y, r.Width, Math.Min(r.Height * .6, radius * 2 + 24)));
            if (innerEdge != null && r.Width > 8 && r.Height > 8)
                dc.DrawGeometry(null, innerEdge, new RectangleGeometry(Rect.Inflate(r, -2.2, -2.2), Math.Max(0, radius - 2.2), Math.Max(0, radius - 2.2)));
            if (p < 1)
            {
                // The highlight that sweeps across while the card turns into glass.
                double c = -.25 + 1.5 * p, a = Math.Sin(Math.PI * p) * (LightTheme ? .30 : .20);
                var sweep = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0, 255, 255, 255), c - .16), new(Color.FromArgb((byte)(a * 255), 255, 255, 255), c), new(Color.FromArgb(0, 255, 255, 255), c + .16) }, new Point(0, 0), new Point(1, .35));
                dc.DrawRectangle(sweep, null, r);
            }
            dc.Pop();
            var edge = new RectangleGeometry(Rect.Inflate(r, -.6, -.6), Math.Max(0, radius - .6), Math.Max(0, radius - .6));
            foreach (var rim in rims)
                dc.DrawGeometry(null, new Pen(rim, 1.5), edge);
            dc.DrawGeometry(null, new Pen(rimHighlight, 1.2), edge);
            if (outline != null)
                dc.DrawGeometry(null, outline, new RectangleGeometry(Rect.Inflate(r, .5, .5), radius + .5, radius + .5));
            dc.Pop();
        }
    }
    static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
}

public partial class MainWindow
{
    FullscreenGlassLayer? fullscreenGlass;
    // Long enough for the window to finish maximizing, so the change is seen.
    public static readonly TimeSpan FullscreenGlassDelay = TimeSpan.FromMilliseconds(700);
    readonly DispatcherTimer fullscreenGlassTimer = new() { Interval = FullscreenGlassDelay };
    // The open settings window's starting copy; Cancel restores it, so a style
    // chosen with the fullscreen toggle is written there too.
    InterfacePreferences? settingsOriginalInterface;
    // Whether the player controls are on screen (glass keeps them when idle).
    bool FullscreenControlsShown => !fullscreenPlayer || !fullscreenControlsIdle.Hidden || fullscreenGlassActive;
    bool fullscreenGlassActive; int fullscreenGlassVersion;
    static readonly string[] FullscreenGlassResourceKeys = ["Muted", "SelectedSurface", "HoverSurface"];
    void InitializeFullscreenGlass()
    {
        fullscreenGlass = new FullscreenGlassLayer(FullscreenControls, TransportBox, ScopeFrame, SignalBox) { Visibility = Visibility.Collapsed, RenderTransform = FullscreenControlsSlide };
        FullscreenControlsHotzone.Children.Insert(0, fullscreenGlass);
        fullscreenGlassTimer.Tick += (_, _) => { fullscreenGlassTimer.Stop(); if (fullscreenPlayer && fullscreenGlassActive) MorphFullscreenGlass(true, TimeSpan.FromMilliseconds(1100)); };
        UpdateFullscreenStyleToggle();
    }
    // Entering fullscreen: the glass style starts with the regular cards and
    // turns them into glass once the window has settled.
    void StartFullscreenGlass()
    {
        fullscreenGlassActive = InterfaceSettings.Current.FullscreenGlass;
        UpdateFullscreenStyleToggle();
        if (!fullscreenGlassActive)
        { ResetFullscreenGlass(); return; }
        ShowFullscreenGlassLayer(0);
        fullscreenGlassTimer.Stop();
        fullscreenGlassTimer.Start();
    }
    void ShowFullscreenGlassLayer(double progress)
    {
        if (fullscreenGlass == null)
            return;
        fullscreenGlassVersion++;
        fullscreenGlass.BeginAnimation(FullscreenGlassLayer.ProgressProperty, null);
        fullscreenGlass.Progress = progress;
        PlaceFullscreenGlass(true);
        fullscreenGlass.ShowSurface = InterfaceSettings.Current.PlayerFrames;
        fullscreenGlass.Visibility = Visibility.Visible;
        foreach (var module in fullscreenGlass.Targets)
            module.PlainPresentation = true;
        UpdateFullscreenGlassTheme(false);
        fullscreenGlass.InvalidateVisual();
        // Card positions are final only after the fullscreen layout pass.
        var layer = fullscreenGlass;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => layer.InvalidateVisual());
    }
    void MorphFullscreenGlass(bool toGlass, TimeSpan duration, Action? completed = null)
    {
        if (fullscreenGlass == null)
        { completed?.Invoke(); return; }
        int version = ++fullscreenGlassVersion;
        double from = fullscreenGlass.Progress, to = toGlass ? 1 : 0;
        SetFullscreenGlassResources(toGlass);
        fullscreenGlass.BeginAnimation(FullscreenGlassLayer.ProgressProperty, null);
        fullscreenGlass.Progress = to;
        if (!SystemParameters.ClientAreaAnimation || Math.Abs(from - to) < .001)
        { Done(); return; }
        var animation = new DoubleAnimation(from, to, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
        animation.Completed += (_, _) => { if (version == fullscreenGlassVersion) Done(); };
        fullscreenGlass.BeginAnimation(FullscreenGlassLayer.ProgressProperty, animation, HandoffBehavior.SnapshotAndReplace);
        void Done()
        { if (!toGlass) ResetFullscreenGlass(); completed?.Invoke(); }
    }
    // The layer sits behind the player wherever it is: under the fullscreen
    // controls (sharing their slide), or in the window's player row while the
    // glass turns back after leaving fullscreen.
    void PlaceFullscreenGlass(bool fullscreen)
    {
        if (fullscreenGlass is not { } layer)
            return;
        Panel host = fullscreen ? FullscreenControlsHotzone : WindowRoot;
        if (layer.Parent != host)
        {
            (layer.Parent as Panel)?.Children.Remove(layer);
            if (fullscreen)
            { foreach (var property in new[] { Grid.RowProperty, Grid.ColumnProperty, Grid.RowSpanProperty, Grid.ColumnSpanProperty }) layer.ClearValue(property); host.Children.Insert(0, layer); }
            else
            {
                Grid.SetRow(layer, Grid.GetRow(PlayerPanel));
                Grid.SetColumn(layer, Grid.GetColumn(PlayerPanel));
                Grid.SetRowSpan(layer, Grid.GetRowSpan(PlayerPanel));
                Grid.SetColumnSpan(layer, Grid.GetColumnSpan(PlayerPanel));
                host.Children.Insert(Math.Max(0, host.Children.IndexOf(PlayerPanel)), layer);
            }
        }
        layer.Reference = fullscreen ? FullscreenControls : PlayerPanel;
        layer.RenderTransform = fullscreen ? FullscreenControlsSlide : Transform.Identity;
        if (!fullscreen)
            layer.HideLights();
        layer.InvalidateVisual();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => layer.InvalidateVisual());
    }
    // Leaving fullscreen does not wait for the glass: the window returns at
    // once and the glass turns back into the theme's cards in the window.
    void ContinueGlassOutsideFullscreen()
    {
        if (fullscreenGlass is not { } layer)
            return;
        fullscreenGlassTimer.Stop();
        double progress = layer.Progress;
        fullscreenGlassVersion++;
        layer.BeginAnimation(FullscreenGlassLayer.ProgressProperty, null);
        layer.Progress = progress;
        PlaceFullscreenGlass(false);
        MorphFullscreenGlass(false, FullscreenGlassExitDuration);
    }
    static readonly TimeSpan FullscreenGlassExitDuration = TimeSpan.FromMilliseconds(650);
    // Back to the regular cards drawn by the modules themselves.
    void ResetFullscreenGlass()
    {
        fullscreenGlassTimer.Stop();
        if (fullscreenGlass == null)
            return;
        fullscreenGlassVersion++;
        fullscreenGlass.BeginAnimation(FullscreenGlassLayer.ProgressProperty, null);
        fullscreenGlass.Progress = 0;
        fullscreenGlass.Visibility = Visibility.Collapsed;
        bool plain = !InterfaceSettings.Current.PlayerFrames;
        foreach (var module in fullscreenGlass.Targets)
            module.PlainPresentation = plain;
        SetFullscreenGlassResources(false);
    }
    // On glass, secondary text, slider tracks and hover states use stronger,
    // translucent tones so they stay readable over bright light behind.
    void SetFullscreenGlassResources(bool glass)
    {
        if (!glass)
        { foreach (string key in FullscreenGlassResourceKeys) PlayerPanel.Resources.Remove(key); return; }
        var ink = ((SolidColorBrush)Application.Current.Resources["Ink"]).Color;
        var muted = ((SolidColorBrush)Application.Current.Resources["Muted"]).Color;
        bool light = Themes.Current == "light";
        Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)Math.Round(a.R * (1 - t) + b.R * t), (byte)Math.Round(a.G * (1 - t) + b.G * t), (byte)Math.Round(a.B * (1 - t) + b.B * t));
        Color Alpha(Color c, double a)
        { c.A = (byte)Math.Round(a * 255); return c; }
        SolidColorBrush Brush(Color c)
        { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        PlayerPanel.Resources["Muted"] = Brush(Mix(muted, ink, light ? .45 : .55));
        PlayerPanel.Resources["SelectedSurface"] = Brush(Alpha(ink, light ? .20 : .26));
        PlayerPanel.Resources["HoverSurface"] = Brush(Alpha(ink, light ? .10 : .14));
    }
    // Glass opacity: thin over dark light, denser when the light behind can be
    // bright, so white text and icons keep their contrast on light artwork.
    public static double FullscreenGlassAlpha(IEnumerable<Color> lights, bool lightTheme)
    {
        static double Channel(double v)
        { v /= 255; return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
        static double Luminance(Color c) => .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
        double brightest = lights.Select(Luminance).DefaultIfEmpty(0).Max();
        // In the light theme dark text sits on pastel light; dark light needs more white.
        return lightTheme ? Math.Clamp(.50 + .22 * (1 - brightest), .50, .72) : Math.Clamp(.34 + .48 * brightest * .85, .34, .68);
    }
    Color[] fullscreenGlassLights = [];
    void UpdateFullscreenGlassLights(Color[] colors, bool light, bool animate)
    {
        fullscreenGlassLights = colors;
        fullscreenGlass?.SetLightColors(colors, light, animate);
        UpdateFullscreenGlassTheme(animate);
    }
    void UpdateFullscreenGlassTheme(bool animate)
    {
        if (fullscreenGlass == null)
            return;
        bool light = Themes.Current == "light";
        var tint = light ? Colors.White : ((SolidColorBrush)Application.Current.Resources["Canvas"]).Color;
        tint.A = 255;
        fullscreenGlass.SetTheme(tint, FullscreenGlassAlpha(fullscreenGlassLights, light), light, animate && fullscreenGlass.IsVisible);
        if (fullscreenGlassActive && fullscreenGlass.Progress > 0)
            SetFullscreenGlassResources(true);
    }
    void PlaceFullscreenGlassLights(Point[] centers, double[] radii, double[] opacities)
    {
        if (fullscreenGlass == null || fullscreenGlass.Visibility != Visibility.Visible || !fullscreenGlass.IsLoaded)
            return;
        Point origin;
        try
        { origin = fullscreenGlass.TranslatePoint(new Point(), FullscreenRoot); }
        catch (InvalidOperationException) { return; }
        for (int i = 0; i < centers.Length; i++)
            fullscreenGlass.SetLight(i, new Point(centers[i].X - origin.X, centers[i].Y - origin.Y), radii[i], opacities[i]);
    }
    void UpdateFullscreenStyleToggle()
    {
        bool glass = InterfaceSettings.Current.FullscreenGlass;
        FullscreenStyleToggle.SetResourceReference(Control.ForegroundProperty, glass ? "Accent" : "Muted");
        string text = L.T(glass ? "Klasik tam ekran görünümüne geç" : "Cam görünümüne geç");
        FullscreenStyleToggle.ToolTip = text;
        System.Windows.Automation.AutomationProperties.SetName(FullscreenStyleToggle, text);
        System.Windows.Automation.AutomationProperties.SetItemStatus(FullscreenStyleToggle, L.T(glass ? "Cam" : "Klasik"));
    }
    void FullscreenStyle_Click(object sender, RoutedEventArgs e)
    {
        var preferences = InterfaceSettings.Current;
        string style = preferences.FullscreenGlass ? "classic" : "glass";
        preferences.FullscreenStyle = style;
        ApplyFullscreenStyle();
        foreach (var read in interfaceEditorRefresh)
            read();
        // The toggle is remembered at once, also while the settings window is open:
        // Cancel there keeps this choice, and other previewed settings stay unsaved.
        if (settingsOriginalInterface != null)
            settingsOriginalInterface.FullscreenStyle = style;
        try
        {
            var stored = settingsWindow == null ? preferences : InterfacePreferences.Load(InterfaceSettings.Path);
            stored.FullscreenStyle = style;
            stored.Save(InterfaceSettings.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }
    // Applies a style change while fullscreen is open, from the toggle or settings.
    void ApplyFullscreenStyle()
    {
        if (fullscreenGlass == null)
            return;
        UpdateFullscreenStyleToggle();
        if (!fullscreenPlayer)
            return;
        bool glass = InterfaceSettings.Current.FullscreenGlass;
        if (glass == fullscreenGlassActive)
        {
            if (glass)
            { fullscreenGlass.ShowSurface = InterfaceSettings.Current.PlayerFrames; foreach (var module in fullscreenGlass.Targets) module.PlainPresentation = true; fullscreenGlass.InvalidateVisual(); }
            return;
        }
        fullscreenGlassActive = glass;
        fullscreenGlassTimer.Stop();
        if (glass)
        { double progress = fullscreenGlass.Progress; ShowFullscreenGlassLayer(progress); SlideFullscreenControls(true); MorphFullscreenGlass(true, TimeSpan.FromMilliseconds(900)); }
        else
        { MorphFullscreenGlass(false, TimeSpan.FromMilliseconds(450)); StartFullscreenControlsAutoHide(); }
    }
}
