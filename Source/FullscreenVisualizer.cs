using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Faemyr;
// Fullscreen visualizer mode: the feedback visualizer fills the screen in
// place of the cover and lyrics; the player stays, the top buttons fade with
// the cursor, and the lyrics can open beside it (FullscreenVisualizerLyrics.cs).
public partial class MainWindow
{
    VisualizerWorker? fullscreenVisualizerWorker; WriteableBitmap? fullscreenVisualizerBitmap;
    Image fullscreenVisualizerImage = null!; Border fullscreenVisualizerHeartbeat = null!; StackPanel fullscreenVisualizerTitle = null!; TextBlock fullscreenVisualizerTrack = null!, fullscreenVisualizerArtist = null!, fullscreenVisualizerScene = null!;
    readonly VisualizerFramePacer fullscreenVisualizerPacer = new() { TargetFps = 60 };
    bool fullscreenVisualizerActive, fullscreenVisualizerSubscribed; TimeSpan fullscreenVisualizerFrame = TimeSpan.MinValue, fullscreenVisualizerPowerChecked = TimeSpan.MinValue;
    float[] fullscreenVisualizerLeft = new float[2048], fullscreenVisualizerRight = new float[2048];
    string? fullscreenVisualizerTitlePath; int fullscreenVisualizerLastScene = -1, fullscreenVisualizerLastStride;
    bool FullscreenVisualizerCanRun => fullscreenVisualizerActive && fullscreenPlayer && IsLoaded && IsVisible && WindowState != WindowState.Minimized;
    void InitializeFullscreenVisualizer()
    {
        fullscreenVisualizerImage = new Image { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed, Opacity = 0, Cursor = Cursors.Hand };
        RenderOptions.SetBitmapScalingMode(fullscreenVisualizerImage, BitmapScalingMode.Linear);
        fullscreenVisualizerImage.MouseLeftButtonUp += (_, e) => { fullscreenVisualizerWorker?.Next(); e.Handled = true; };
        var shadow = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = .75, Color = Colors.Black };
        fullscreenVisualizerTrack = new TextBlock { FontSize = 46, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 1100 };
        fullscreenVisualizerArtist = new TextBlock { FontSize = 22, Foreground = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), MaxWidth = 1100 };
        fullscreenVisualizerTitle = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Opacity = 0, Effect = shadow, RenderTransform = new TranslateTransform(), Children = { fullscreenVisualizerTrack, fullscreenVisualizerArtist } };
        fullscreenVisualizerScene = new TextBlock { FontSize = 15, Foreground = Brushes.White, Margin = new Thickness(36, 30, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Opacity = 0, Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = .8, Color = Colors.Black } };
        foreach (var text in new[] { fullscreenVisualizerTrack, fullscreenVisualizerArtist, fullscreenVisualizerScene })
            text.SetResourceReference(TextBlock.FontFamilyProperty, "UiFontFamily");
        // Above the album colors, the lights and the loudness shade; under the
        // buttons, the track information and the player.
        // Without a running animation WPF calls Rendering only every second or third
        // refresh on a fast display, so the visualizer could not draw at the
        // display's rate and its frames came unevenly. This invisible pixel keeps a
        // clock running, and WPF on the display's refresh, while the visualizer draws.
        fullscreenVisualizerHeartbeat = new Border { Width = 1, Height = 1, Background = Brushes.Transparent, Opacity = 0, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        FullscreenRoot.Children.Insert(0, fullscreenVisualizerHeartbeat);
        int index = FullscreenRoot.Children.IndexOf(FullscreenAmbientShade) + 1;
        FullscreenRoot.Children.Insert(index, fullscreenVisualizerImage);
        FullscreenRoot.Children.Insert(index + 1, fullscreenVisualizerTitle);
        FullscreenRoot.Children.Insert(index + 2, fullscreenVisualizerScene);
        UpdateFullscreenVisualizerToggle();
    }
    void UpdateFullscreenVisualizerToggle()
    {
        bool on = InterfaceSettings.Current.FullscreenVisualizer;
        FullscreenVisualizerToggle.SetResourceReference(Control.ForegroundProperty, on ? "Accent" : "Muted");
        string text = L.T(on ? "Kapak ve şarkı sözlerine dön" : "Görselleştiriciyi göster");
        FullscreenVisualizerToggle.ToolTip = text + (on ? "" : " · " + L.T("Sahne: tıkla veya ← →"));
        System.Windows.Automation.AutomationProperties.SetName(FullscreenVisualizerToggle, text);
    }
    void FullscreenVisualizer_Click(object sender, RoutedEventArgs e)
    {
        var preferences = InterfaceSettings.Current;
        bool on = !preferences.FullscreenVisualizer;
        preferences.FullscreenVisualizer = on;
        ApplyFullscreenVisualizer(true);
        foreach (var read in interfaceEditorRefresh)
            read();
        // Remembered at once, as the glass toggle is.
        if (settingsOriginalInterface != null)
            settingsOriginalInterface.FullscreenVisualizer = on;
        try
        { var stored = settingsWindow == null ? preferences : InterfacePreferences.Load(InterfaceSettings.Path); stored.FullscreenVisualizer = on; stored.Save(InterfaceSettings.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }
    // Shows or hides the visualizer for the current fullscreen session.
    void ApplyFullscreenVisualizer(bool animate)
    {
        if (fullscreenVisualizerImage == null)
            return;
        UpdateFullscreenVisualizerToggle();
        bool on = fullscreenPlayer && InterfaceSettings.Current.FullscreenVisualizer;
        if (on == fullscreenVisualizerActive)
            return;
        fullscreenVisualizerActive = on;
        animate &= SystemParameters.ClientAreaAnimation;
        if (on)
        {
            EnsureFullscreenVisualizer();
            fullscreenVisualizerImage.Visibility = Visibility.Visible;
            Fade(fullscreenVisualizerImage, 1, animate ? 500 : 0, null);
            Fade(FullscreenBody, 0, animate ? 350 : 0, () => { if (fullscreenVisualizerActive) FullscreenBody.Visibility = Visibility.Hidden; });
            Fade(fullscreenAuraLayer, 0, animate ? 500 : 0, null);
            fullscreenVisualizerTitlePath = null;
            UpdateFullscreenVisualizerLoop();
        }
        else
        {
            StopFullscreenVisualizerLoop();
            FullscreenBody.Visibility = Visibility.Visible;
            Fade(FullscreenBody, 1, animate ? 400 : 0, null);
            Fade(fullscreenAuraLayer, 1, animate ? 500 : 0, null);
            HideVisualizerText();
            Fade(fullscreenVisualizerImage, 0, animate ? 400 : 0, () => { if (!fullscreenVisualizerActive) ReleaseFullscreenVisualizer(); });
        }
        // The lyrics button stays: over the visualizer it opens the lyrics beside it.
        UpdateFullscreenVisualizerLyrics(animate);
        UpdateFullscreenTopButtons(animate);
        static void Fade(UIElement element, double to, int milliseconds, Action? completed)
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
    // Leaving fullscreen: everything back as it was, buffers released.
    void ResetFullscreenVisualizer()
    {
        if (fullscreenVisualizerImage == null)
            return;
        fullscreenVisualizerActive = false;
        StopFullscreenVisualizerLoop();
        HideVisualizerText();
        foreach (var element in new UIElement[] { fullscreenVisualizerImage, FullscreenBody, fullscreenAuraLayer })
            element.BeginAnimation(OpacityProperty, null);
        fullscreenVisualizerImage.Opacity = 0;
        fullscreenVisualizerImage.Visibility = Visibility.Collapsed;
        FullscreenBody.Opacity = 1;
        FullscreenBody.Visibility = Visibility.Visible;
        fullscreenAuraLayer.Opacity = 1;
        ResetFullscreenVisualizerLyrics();
        UpdateFullscreenTopButtons(false);
        ReleaseFullscreenVisualizer();
    }
    void ReleaseFullscreenVisualizer()
    {
        if (fullscreenVisualizerWorker != null)
        { fullscreenVisualizerLastScene = fullscreenVisualizerWorker.SceneIndex; if (fullscreenVisualizerWorker.Stride > 0) fullscreenVisualizerLastStride = fullscreenVisualizerWorker.Stride; fullscreenVisualizerWorker.SceneChanged -= QueueVisualizerScene; fullscreenVisualizerWorker.Dispose(); }
        fullscreenVisualizerWorker = null;
        fullscreenVisualizerBitmap = null;
        fullscreenVisualizerImage.Source = null;
        fullscreenVisualizerImage.Visibility = Visibility.Collapsed;
    }
    // The worker picks its resolution from the screen and its time budget.
    void EnsureFullscreenVisualizer()
    {
        if (fullscreenVisualizerWorker != null)
            return;
        double w = FullscreenRoot.ActualWidth > 0 ? FullscreenRoot.ActualWidth : SystemParameters.PrimaryScreenWidth, h = FullscreenRoot.ActualHeight > 0 ? FullscreenRoot.ActualHeight : SystemParameters.PrimaryScreenHeight;
        // Physical pixels, so a scaled display still gets a sharp image.
        var dpi = VisualTreeHelper.GetDpi(this);
        fullscreenVisualizerWorker = new VisualizerWorker(w * dpi.DpiScaleX, h * dpi.DpiScaleY, fullscreenVisualizerLastScene) { StartStride = fullscreenVisualizerLastStride };
        fullscreenVisualizerWorker.SceneChanged += QueueVisualizerScene;
    }
    void QueueVisualizerScene(VisualizerScene scene) => Dispatcher.BeginInvoke(() => { if (fullscreenVisualizerActive) ShowVisualizerScene(scene); }); // Called by the playback timer and when the window or mode changes.
    void UpdateFullscreenVisualizerLoop()
    {
        if (FullscreenVisualizerCanRun)
        {
            if (fullscreenVisualizerSubscribed)
                return;
            fullscreenVisualizerSubscribed = true;
            fullscreenVisualizerFrame = fullscreenVisualizerPowerChecked = TimeSpan.MinValue;
            fullscreenVisualizerPacer.Reset();
            CompositionTarget.Rendering += FullscreenVisualizerRendering;
            fullscreenVisualizerHeartbeat.BeginAnimation(OpacityProperty, new DoubleAnimation(0, .01, TimeSpan.FromSeconds(1)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }
        else
            StopFullscreenVisualizerLoop();
    }
    bool fullscreenVisualizerLate; long fullscreenVisualizerTurns, fullscreenVisualizerMisses;
    bool PresentFullscreenVisualizer()
    {
        if (fullscreenVisualizerWorker is not { } worker)
            return false;
        var bitmap = fullscreenVisualizerBitmap;
        if (!worker.Present(ref bitmap))
            return false;
        if (!ReferenceEquals(bitmap, fullscreenVisualizerBitmap))
        { fullscreenVisualizerBitmap = bitmap; fullscreenVisualizerImage.Source = bitmap; }
        return true;
    }
    void StopFullscreenVisualizerLoop()
    {
        if (fullscreenVisualizerSubscribed)
            CompositionTarget.Rendering -= FullscreenVisualizerRendering;
        fullscreenVisualizerSubscribed = false;
        // Stopping the clock lets WPF idle again.
        fullscreenVisualizerHeartbeat?.BeginAnimation(OpacityProperty, null);
    }
    void FullscreenVisualizerRendering(object? sender, EventArgs args)
    {
        if (!FullscreenVisualizerCanRun)
        { StopFullscreenVisualizerLoop(); return; }
        if (args is not RenderingEventArgs frame)
            return;
        // The rate follows the worker's governor: the display's refresh goes in,
        // a stride (refreshes per frame) comes back. On battery it stays near 60 fps.
        if (fullscreenVisualizerWorker is { } rateWorker)
        {
            if (fullscreenVisualizerPowerChecked == TimeSpan.MinValue || frame.RenderingTime - fullscreenVisualizerPowerChecked > TimeSpan.FromSeconds(2))
            { fullscreenVisualizerPowerChecked = frame.RenderingTime; rateWorker.MaxFps = SystemParameters.PowerLineStatus == PowerLineStatus.Offline ? 60 : VisualizerRateGovernor.MaxRate; }
            rateWorker.RefreshMs = fullscreenVisualizerPacer.RefreshMs;
            fullscreenVisualizerPacer.StrideOverride = rateWorker.Stride;
        }
        // Never faster than the highest allowed rate, even if a busy system makes
        // the refresh estimate drift.
        double minimumGap = 1000 / (fullscreenVisualizerWorker?.MaxFps ?? 60) * .85;
        bool due = fullscreenVisualizerFrame == TimeSpan.MinValue || (frame.RenderingTime - fullscreenVisualizerFrame).TotalMilliseconds >= minimumGap;
        if (!fullscreenVisualizerPacer.Accept(frame.RenderingTime) || !due)
        {
            // A frame that finished just after its turn is shown at the next refresh
            // rather than waiting a whole turn with the previous image on screen.
            if (fullscreenVisualizerLate && PresentFullscreenVisualizer())
                fullscreenVisualizerLate = false;
            return;
        }
        double seconds = fullscreenVisualizerFrame == TimeSpan.MinValue ? 1d / 60 : (frame.RenderingTime - fullscreenVisualizerFrame).TotalSeconds;
        fullscreenVisualizerFrame = frame.RenderingTime;
        var capture = audio.Scope;
        int count = 0, channels = 2, rate = 48000;
        if (audio.IsPlaying && capture != null && !audio.Buffering)
        {
            // About 40 ms of the latest output: enough for the bass bands and the waveform.
            int length = Math.Clamp((int)(capture.SampleRate * .04), 256, 16384);
            if (fullscreenVisualizerLeft.Length < length)
            { fullscreenVisualizerLeft = new float[length]; fullscreenVisualizerRight = new float[length]; }
            count = audio.CopyScope(capture, fullscreenVisualizerLeft, fullscreenVisualizerRight, length);
            channels = capture.Channels;
            rate = capture.SampleRate;
        }
        RenderFullscreenVisualizerFrame(fullscreenVisualizerLeft, fullscreenVisualizerRight, count, channels, rate, seconds);
    }
    // Shows the frame the worker finished and hands it the next samples; the
    // drawing itself happens on the worker thread.
    void RenderFullscreenVisualizerFrame(float[] left, float[] right, int count, int channels, int rate, double seconds)
    {
        EnsureFullscreenVisualizer();
        var worker = fullscreenVisualizerWorker!;
        bool shownNow = PresentFullscreenVisualizer();
        // Count turns where the worker had not finished, for diagnostics and tests.
        fullscreenVisualizerLate = !shownNow && worker.FramesRendered > 0;
        if (fullscreenVisualizerLate)
            fullscreenVisualizerMisses++;
        if (worker.FramesRendered > 0)
            worker.ReportTurn(fullscreenVisualizerLate);
        fullscreenVisualizerTurns++;
        worker.Submit(left.AsSpan(0, count), right.AsSpan(0, count), channels, rate, seconds);
        // The playing track, or the one shown in the player when nothing plays.
        var shown = now ?? inspectedTrack;
        if (fullscreenVisualizerTitlePath != shown?.Path)
        { fullscreenVisualizerTitlePath = shown?.Path; if (shown != null) ShowVisualizerTitle(shown); }
    } // The track appears in the middle, then fades away, as in classic visualizers.
    void ShowVisualizerTitle(Track track)
    {
        fullscreenVisualizerTrack.Text = track.Title;
        fullscreenVisualizerArtist.Text = track.Artist;
        if (!SystemParameters.ClientAreaAnimation)
        { fullscreenVisualizerTitle.BeginAnimation(OpacityProperty, null); fullscreenVisualizerTitle.Opacity = 0; return; }
        var fade = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(5.6), FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.7)), new CubicEase()));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.2))));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(5.6)), new CubicEase { EasingMode = EasingMode.EaseIn }));
        fullscreenVisualizerTitle.Opacity = 0;
        fullscreenVisualizerTitle.BeginAnimation(OpacityProperty, fade);
        ((TranslateTransform)fullscreenVisualizerTitle.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, -10, TimeSpan.FromSeconds(5.6)) { FillBehavior = FillBehavior.Stop });
    }
    void ShowVisualizerScene(VisualizerScene scene)
    {
        fullscreenVisualizerScene.Text = L.T(scene.Name);
        if (!SystemParameters.ClientAreaAnimation)
        { fullscreenVisualizerScene.Opacity = 0; return; }
        var fade = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(3), FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(.9, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.4))));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(.9, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2))));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3))));
        fullscreenVisualizerScene.Opacity = 0;
        fullscreenVisualizerScene.BeginAnimation(OpacityProperty, fade);
    }
    void HideVisualizerText()
    {
        foreach (var element in new UIElement[] { fullscreenVisualizerTitle, fullscreenVisualizerScene })
        { element.BeginAnimation(OpacityProperty, null); element.Opacity = 0; }
        // A running animation keeps WPF drawing at the display's full refresh rate; stop the drift too.
        ((TranslateTransform)fullscreenVisualizerTitle.RenderTransform).BeginAnimation(TranslateTransform.YProperty, null);
    }
    // ← and → change the scene while the visualizer is shown.
    bool FullscreenVisualizerKey(KeyEventArgs e)
    {
        if (!fullscreenVisualizerActive || fullscreenVisualizerWorker == null || Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Left or Key.Right))
            return false;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.RangeBase or System.Windows.Controls.Primitives.TextBoxBase)
            return false;
        if (e.Key == Key.Right)
            fullscreenVisualizerWorker.Next();
        else
            fullscreenVisualizerWorker.Previous();
        return true;
    }
}
