using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Faemyr;
// Track changes in the fullscreen player: the old cover fades out over the
// new one, and the title block and lyrics fade in. Colors crossfade in
// UpdateFullscreenPalette.
public partial class MainWindow
{
    Border fullscreenCoverPrevious = null!; Brush? fullscreenCoverBrush; bool fullscreenTrackChangePending; int fullscreenCoverVersion;
    readonly TranslateTransform fullscreenTrackSlide = new();
    static readonly TimeSpan CoverFade = TimeSpan.FromMilliseconds(650), TextFade = TimeSpan.FromMilliseconds(480);
    void InitializeFullscreenTransitions()
    {
        // The previous cover sits inside the cover with the same rounded corners.
        var fallback = FullscreenCover.Child;
        FullscreenCover.Child = null;
        fullscreenCoverPrevious = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        fullscreenCoverPrevious.SetResourceReference(Border.CornerRadiusProperty, "UiCardRadius");
        var layers = new Grid();
        if (fallback != null)
            layers.Children.Add(fallback);
        layers.Children.Add(fullscreenCoverPrevious);
        FullscreenCover.Child = layers;
        FullscreenTrack.RenderTransform = fullscreenTrackSlide;
        fullscreenCoverBrush = PanelCover.Background;
        var descriptor = DependencyPropertyDescriptor.FromProperty(Border.BackgroundProperty, typeof(Border));
        EventHandler changed = (_, _) => QueueFullscreenTrackTransition();
        descriptor.AddValueChanged(PanelCover, changed);
        Closed += (_, _) => descriptor.RemoveValueChanged(PanelCover, changed);
    }
    // A track change sets the cover twice (placeholder, then artwork); both
    // become one transition from the old artwork.
    void QueueFullscreenTrackTransition()
    {
        if (fullscreenTrackChangePending)
            return;
        var from = fullscreenCoverBrush;
        fullscreenTrackChangePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            fullscreenTrackChangePending = false;
            var to = PanelCover.Background;
            fullscreenCoverBrush = to;
            if (ReferenceEquals(from, to) || closed)
                return;
            StartFullscreenTrackTransition(from);
        });
    }
    internal bool FullscreenTransitionsAnimate => fullscreenPlayer && SystemParameters.ClientAreaAnimation && FullscreenRoot.IsVisible;
    void StartFullscreenTrackTransition(Brush? previous)
    {
        if (!fullscreenPlayer)
            return;
        UpdateFullscreenPalette();
        if (!FullscreenTransitionsAnimate)
        { ClearFullscreenCoverTransition(); return; }
        int version = ++fullscreenCoverVersion;
        fullscreenCoverPrevious.BeginAnimation(OpacityProperty, null);
        if (previous is ImageBrush or SolidColorBrush)
        {
            fullscreenCoverPrevious.Background = previous;
            fullscreenCoverPrevious.Visibility = Visibility.Visible;
            var fade = new DoubleAnimation(1, 0, CoverFade) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
            fade.Completed += (_, _) => { if (version == fullscreenCoverVersion) ClearFullscreenCoverTransition(); };
            fullscreenCoverPrevious.Opacity = 0;
            fullscreenCoverPrevious.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        }
        FadeIn(FullscreenTrack, true);
        FadeIn(FullscreenLyricsHost, false);
    }
    void FadeIn(UIElement element, bool slide)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TextFade) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }, HandoffBehavior.SnapshotAndReplace);
        if (slide)
            fullscreenTrackSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TextFade) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }, HandoffBehavior.SnapshotAndReplace);
    }
    void ClearFullscreenCoverTransition()
    {
        ++fullscreenCoverVersion;
        fullscreenCoverPrevious.BeginAnimation(OpacityProperty, null);
        fullscreenCoverPrevious.Opacity = 0;
        fullscreenCoverPrevious.Visibility = Visibility.Collapsed;
        fullscreenCoverPrevious.Background = null;
    }
}
