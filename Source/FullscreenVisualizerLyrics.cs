using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Faemyr;
// With the visualizer on, the lyrics can open on a frosted panel at the right
// edge: the visualizer's own frame, blurred and tinted with the theme, sits
// behind the lines so they stay readable over any scene. The panel only reads
// the picture already on screen; it adds no drawing work to the visualizer.
public partial class MainWindow
{
    const double FullscreenVisualizerLyricsBlur = 36;
    Grid fullscreenVisualizerLyricsPanel = null!; ContentControl fullscreenVisualizerLyricsHost = null!; ImageBrush fullscreenVisualizerLyricsBrush = null!;
    // Lyrics wanted in fullscreen: beside the visualizer, or in the cover layout.
    bool FullscreenLyricsWanted => fullscreenVisualizerActive ? InterfaceSettings.Current.FullscreenVisualizerLyrics : fullscreenLyrics;
    bool FullscreenVisualizerLyricsShown => fullscreenPlayer && fullscreenVisualizerActive && InterfaceSettings.Current.FullscreenVisualizerLyrics && now != null;
    void InitializeFullscreenVisualizerLyrics()
    {
        fullscreenVisualizerLyricsBrush = new ImageBrush { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.RelativeToBoundingBox };
        BindingOperations.SetBinding(fullscreenVisualizerLyricsBrush, ImageBrush.ImageSourceProperty, new Binding(nameof(Image.Source)) { Source = fullscreenVisualizerImage });
        RenderOptions.SetBitmapScalingMode(fullscreenVisualizerLyricsBrush, BitmapScalingMode.Linear);
        // Larger than the panel by the blur radius, so the edges blur real pixels
        // instead of fading into transparency.
        var backdrop = new Rectangle { Fill = fullscreenVisualizerLyricsBrush, Margin = new Thickness(-FullscreenVisualizerLyricsBlur), IsHitTestVisible = false, Effect = new BlurEffect { Radius = FullscreenVisualizerLyricsBlur, RenderingBias = RenderingBias.Performance } };
        var tint = new Border { Opacity = .6, IsHitTestVisible = false };
        tint.SetResourceReference(Border.BackgroundProperty, "Canvas");
        var edge = new Border { BorderThickness = new Thickness(1), Opacity = .7, IsHitTestVisible = false };
        edge.SetResourceReference(Border.BorderBrushProperty, "Line");
        edge.SetResourceReference(Border.CornerRadiusProperty, "UiPanelRadius");
        fullscreenVisualizerLyricsHost = new ContentControl { Margin = new Thickness(28, 22, 24, 22), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false };
        // A transparent background keeps clicks on the panel from changing the scene.
        fullscreenVisualizerLyricsPanel = new Grid { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 36, 24), Background = Brushes.Transparent, Visibility = Visibility.Collapsed, Opacity = 0, Children = { backdrop, tint, fullscreenVisualizerLyricsHost, edge } };
        AutomationProperties.SetAutomationId(fullscreenVisualizerLyricsPanel, "FullscreenVisualizerLyrics");
        AutomationProperties.SetName(fullscreenVisualizerLyricsPanel, L.T("Şarkı sözleri"));
        Grid.SetRow(fullscreenVisualizerLyricsPanel, 1);
        ((Panel)FullscreenBody.Parent).Children.Add(fullscreenVisualizerLyricsPanel);
        fullscreenVisualizerLyricsPanel.SizeChanged += (_, _) => UpdateFullscreenVisualizerLyricsBackdrop();
        FullscreenRoot.SizeChanged += (_, _) => { if (fullscreenVisualizerLyricsPanel.IsVisible) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateFullscreenVisualizerLyricsBackdrop); };
    }
    void FullscreenVisualizerLyrics_Toggle()
    {
        var preferences = InterfaceSettings.Current;
        bool on = !preferences.FullscreenVisualizerLyrics;
        preferences.FullscreenVisualizerLyrics = on;
        UpdateFullscreenVisualizerLyrics(true);
        // Remembered at once, as the visualizer toggle is.
        if (settingsOriginalInterface != null)
            settingsOriginalInterface.FullscreenVisualizerLyrics = on;
        try
        { var stored = settingsWindow == null ? preferences : InterfacePreferences.Load(InterfaceSettings.Path); stored.FullscreenVisualizerLyrics = on; stored.Save(InterfaceSettings.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }
    // Places the lyrics beside the visualizer or back in the cover layout.
    void UpdateFullscreenVisualizerLyrics(bool animate)
    {
        if (fullscreenVisualizerLyricsPanel == null)
            return;
        var panel = fullscreenVisualizerLyricsPanel;
        animate &= SystemParameters.ClientAreaAnimation && FullscreenRoot.IsVisible;
        if (FullscreenVisualizerLyricsShown)
        {
            MoveFullscreenLyricsCard(fullscreenVisualizerLyricsHost);
            panel.Visibility = Visibility.Visible;
            FadeFullscreenElement(panel, 1, animate ? 320 : 0, null);
            RefreshFullscreenLyrics();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateFullscreenVisualizerLyricsBackdrop);
        }
        else if (!fullscreenVisualizerActive || panel.Visibility != Visibility.Visible)
        {
            // Back to the cover and lyrics: the lines return to their column at once.
            panel.BeginAnimation(OpacityProperty, null);
            panel.Opacity = 0;
            panel.Visibility = Visibility.Collapsed;
            MoveFullscreenLyricsCard(FullscreenLyricsHost);
            RefreshFullscreenLyrics();
        }
        else
        {
            // Closing beside the visualizer: the lines fade out with their panel.
            UpdateFullscreenLyricsToggle();
            FadeFullscreenElement(panel, 0, animate ? 260 : 0, () => { if (FullscreenVisualizerLyricsShown) return; panel.Visibility = Visibility.Collapsed; MoveFullscreenLyricsCard(FullscreenLyricsHost); RefreshFullscreenLyrics(); });
        }
    }
    void RefreshFullscreenLyrics() { if (!fullscreenPlayer) return; UpdateFullscreenLayout(); UpdateLyricsVisibility(); lyricActive = -2; UpdateLyricsPlayback(); }
    // Only moves between the two fullscreen hosts; the windowed layout is restored on exit.
    void MoveFullscreenLyricsCard(ContentControl target)
    {
        if (ReferenceEquals(LyricsCard.Parent, target) || LyricsCard.Parent is not ContentControl from || (from != FullscreenLyricsHost && from != fullscreenVisualizerLyricsHost))
            return;
        SmoothScroll.Cancel(LyricsScroll);
        from.Content = null;
        target.Content = LyricsCard;
    }
    void ResetFullscreenVisualizerLyrics()
    {
        if (fullscreenVisualizerLyricsPanel == null)
            return;
        fullscreenVisualizerLyricsPanel.BeginAnimation(OpacityProperty, null);
        fullscreenVisualizerLyricsPanel.Opacity = 0;
        fullscreenVisualizerLyricsPanel.Visibility = Visibility.Collapsed;
        MoveFullscreenLyricsCard(FullscreenLyricsHost);
    }
    // The part of the visualizer frame behind the panel, plus the blur margin.
    void UpdateFullscreenVisualizerLyricsBackdrop()
    {
        var panel = fullscreenVisualizerLyricsPanel;
        double w = panel.ActualWidth, h = panel.ActualHeight, rootWidth = FullscreenRoot.ActualWidth, rootHeight = FullscreenRoot.ActualHeight;
        if (w <= 0 || h <= 0 || rootWidth <= 0 || rootHeight <= 0 || panel.Parent is not Visual layout)
            return;
        double radius = TryFindResource("UiPanelRadius") is CornerRadius corner ? corner.TopLeft : 18;
        if (panel.Clip is not RectangleGeometry clip || clip.Rect.Width != w || clip.Rect.Height != h || clip.RadiusX != radius)
        { var geometry = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius); geometry.Freeze(); panel.Clip = geometry; }
        // Layout offsets, not rendering ones, so a fade or a transform cannot shift the picture.
        var offset = VisualTreeHelper.GetOffset(panel) + VisualTreeHelper.GetOffset(layout);
        double blur = FullscreenVisualizerLyricsBlur;
        fullscreenVisualizerLyricsBrush.Viewbox = new Rect((offset.X - blur) / rootWidth, (offset.Y - blur) / rootHeight, (w + 2 * blur) / rootWidth, (h + 2 * blur) / rootHeight);
    }
    void UpdateFullscreenLyricsToggle()
    {
        bool shown = FullscreenLyricsWanted && now != null;
        FullscreenLyricsToggle.SetResourceReference(Control.ForegroundProperty, shown ? "Accent" : "Muted");
        if (fullscreenVisualizerActive)
        {
            string text = L.T(InterfaceSettings.Current.FullscreenVisualizerLyrics ? "Yandaki şarkı sözlerini gizle" : "Şarkı sözlerini görselleştiricinin yanında göster");
            FullscreenLyricsToggle.ToolTip = text;
            AutomationProperties.SetName(FullscreenLyricsToggle, text);
        }
        else
        { FullscreenLyricsToggle.SetResourceReference(ToolTipProperty, "Loc_63B601EED208A8EE"); FullscreenLyricsToggle.SetResourceReference(AutomationProperties.NameProperty, "Loc_037457C331BF7508"); }
    }
    static void FadeFullscreenElement(UIElement element, double to, int milliseconds, Action? completed)
    {
        double from = element.Opacity;
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = to;
        if (milliseconds <= 0 || Math.Abs(from - to) < .001)
        { completed?.Invoke(); return; }
        var fade = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
        if (completed != null)
            fade.Completed += (_, _) => completed();
        element.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }
}
