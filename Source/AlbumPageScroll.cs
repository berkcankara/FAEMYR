using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Faemyr;
// Album and playlist pages scroll as one page inside the list frame: a scroll
// first moves the header up out of the frame while the list area grows, then
// the list continues; scrolling back up brings the header back once the list
// is at its top. The list keeps its own virtualized pixel scrolling (keyboard,
// scroll bar, restored positions); the header only moves, nothing is rebuilt.
public partial class MainWindow
{
    readonly TranslateTransform heroShift = new();
    ScrollViewer? trackScroll;
    string? heroScrollKey;
    // How far the header has moved out (0 to its height), and the page position
    // (header part plus list offset) while a wheel scroll is moving it.
    double heroOffset, heroPage, heroTarget;
    bool heroMoving; TimeSpan? heroFrame; long heroStamp;
    bool HeroPage => AlbumHero.Visibility == Visibility.Visible;
    double HeroHeight => HeroPage ? AlbumHero.ActualHeight : 0;

    void InitializeHeroScroll()
    {
        AlbumHero.RenderTransform = heroShift;
        TrackListViewport.PreviewMouseWheel += HeroWheel;
        AlbumHero.SizeChanged += (_, _) => ApplyHeroOffset();
        Tracks.Loaded += (_, _) => AttachTrackScroll();
    }
    void AttachTrackScroll()
    {
        var viewer = FindScroll(Tracks);
        if (ReferenceEquals(viewer, trackScroll))
            return;
        if (trackScroll != null)
            trackScroll.ScrollChanged -= TrackScrolled;
        trackScroll = viewer;
        if (trackScroll != null)
            trackScroll.ScrollChanged += TrackScrolled;
    }
    // Another album or playlist opens with its header in view.
    void ResetHeroScroll(string? key)
    {
        if (key == heroScrollKey)
            return;
        heroScrollKey = key;
        StopHeroMotion();
        heroOffset = 0;
        ApplyHeroOffset();
    }
    // The keyboard, the scroll bar or a restored position moved the list while
    // the header still showed: the header leaves too, as on a single page.
    void TrackScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (heroMoving || !HeroPage || trackScroll == null || e.VerticalChange == 0)
            return;
        double height = HeroHeight;
        if (trackScroll.VerticalOffset > .5 && heroOffset < height - .5)
        { heroOffset = height; ApplyHeroOffset(); }
    }
    void HeroWheel(object sender, MouseWheelEventArgs e)
    {
        if (!HeroPage || Keyboard.Modifiers != ModifierKeys.None)
            return;
        AttachTrackScroll();
        if (trackScroll == null)
            return;
        double height = HeroHeight;
        if (height <= 0)
            return;
        double list = trackScroll.VerticalOffset, delta = -e.Delta / 120.0 * 96;
        // Past the header the list scrolls by itself (SmoothScroll); the header
        // returns only when the list is back at its top.
        if (!heroMoving && !(delta > 0 && heroOffset < height - .5) && !(delta < 0 && list < .5 && heroOffset > .5))
            return;
        SmoothScroll.Cancel(trackScroll);
        if (!heroMoving)
            heroPage = heroOffset + list;
        // Header plus everything in the list that does not fit the full frame.
        double limit = Math.Max(0, heroOffset + trackScroll.ExtentHeight - trackScroll.ViewportHeight);
        heroTarget = SmoothScroll.WheelTarget(heroPage, heroTarget, delta, limit, heroMoving);
        e.Handled = true;
        if (Math.Abs(heroTarget - heroPage) < .1 && !heroMoving)
            return;
        StartHeroMotion();
    }
    void StartHeroMotion()
    {
        if (heroMoving)
            return;
        heroMoving = true;
        heroStamp = Stopwatch.GetTimestamp();
        heroFrame = null;
        CompositionTarget.Rendering += HeroFrame;
    }
    void StopHeroMotion()
    {
        if (!heroMoving)
            return;
        CompositionTarget.Rendering -= HeroFrame;
        heroMoving = false;
    }
    // Same easing and frame timing as SmoothScroll, applied to the whole page.
    void HeroFrame(object? sender, EventArgs e)
    {
        if (trackScroll == null || !HeroPage || !IsVisible)
        { StopHeroMotion(); return; }
        long stamp = Stopwatch.GetTimestamp();
        double dt = (stamp - heroStamp) / (double)Stopwatch.Frequency;
        heroStamp = stamp;
        if (e is RenderingEventArgs frame)
        {
            if (heroFrame == frame.RenderingTime)
                return;
            if (heroFrame is { } previous && frame.RenderingTime > previous)
                dt = (frame.RenderingTime - previous).TotalSeconds;
            heroFrame = frame.RenderingTime;
        }
        double next = SmoothScroll.Step(heroPage, heroTarget, dt);
        bool done = Math.Abs(next - heroTarget) < .35;
        if (done)
            next = heroTarget;
        heroPage = next;
        heroOffset = Math.Min(next, HeroHeight);
        ApplyHeroOffset();
        trackScroll.ScrollToVerticalOffset(Math.Max(0, next - heroOffset));
        if (done)
            StopHeroMotion();
    }
    // The header moves up by the offset and the list (with its glass) starts
    // right below it, so the list area grows as the header leaves.
    void ApplyHeroOffset()
    {
        double height = HeroHeight;
        heroOffset = Math.Clamp(heroOffset, 0, height);
        if (heroShift.Y != -heroOffset)
            heroShift.Y = -heroOffset;
        var top = new Thickness(0, height - heroOffset, 0, 0);
        if (Tracks.Margin != top)
        { Tracks.Margin = top; TrackGlass.Margin = top; }
        // An empty playlist's message covers only the list part of the frame.
        var empty = HeroPage ? new Thickness(0, TrackListFrame.BorderThickness.Top + TrackListFrame.Padding.Top + height - heroOffset, 0, 0) : new Thickness(0);
        if (CollectionEmpty.Margin != empty)
            CollectionEmpty.Margin = empty;
    }
}
