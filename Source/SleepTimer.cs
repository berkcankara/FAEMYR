using System.Windows;
using System.Windows.Controls;
namespace Faemyr;

public enum SleepTimerMode { Off, Minutes, EndOfTrack, EndOfAlbum, EndOfQueue }
// When to stop, and how loud to play until then. Pure state, so it can be
// tested without a window or an audio device.
public sealed class SleepTimer
{
    public const double FadeSeconds = 8;
    public static readonly int[] MinuteChoices = [15, 30, 45, 60, 90];
    public SleepTimerMode Mode { get; private set; }
    public int Minutes { get; private set; }
    public DateTime DeadlineUtc { get; private set; } = DateTime.MaxValue;
    public bool Active => Mode != SleepTimerMode.Off;
    public void Set(SleepTimerMode mode, int minutes, DateTime nowUtc) { Mode = mode; Minutes = mode == SleepTimerMode.Minutes ? Math.Max(1, minutes) : 0; DeadlineUtc = mode == SleepTimerMode.Minutes ? nowUtc.AddMinutes(Minutes) : DateTime.MaxValue; }
    public void Cancel() => Set(SleepTimerMode.Off, 0, DateTime.UtcNow);
    // Seconds of sound before the stop; null while the stop is not yet in sight
    // (an album or the queue that has more tracks after this one).
    public double? Remaining(DateTime nowUtc, double trackRemaining, bool lastOfAlbum, bool lastOfQueue) => Mode switch
    {
        SleepTimerMode.Minutes => Math.Max(0, (DeadlineUtc - nowUtc).TotalSeconds),
        SleepTimerMode.EndOfTrack => Math.Max(0, trackRemaining),
        SleepTimerMode.EndOfAlbum when lastOfAlbum || lastOfQueue => Math.Max(0, trackRemaining),
        SleepTimerMode.EndOfQueue when lastOfQueue => Math.Max(0, trackRemaining),
        _ => null
    };
    // Volume multiplier: unity until the last FadeSeconds, then a squared ramp
    // (closer to how loudness is heard than a straight line) down to silence.
    public static double Gain(double? remaining) { if (remaining is not { } r || r >= FadeSeconds) return 1; double x = Math.Clamp(r / FadeSeconds, 0, 1); return x * x; }
}
public partial class MainWindow
{
    readonly SleepTimer sleepTimer = new(); bool sleepFading; (SleepTimerMode, int, string)? sleepShown;
    void InitializeSleepTimer()
    {
        SleepButton.ContextMenu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Top, PlacementTarget = SleepButton };
        SleepButton.ContextMenu.Opened += (_, _) => BuildSleepMenu();
        UpdateSleepTimer();
    }
    void Sleep_Click(object sender, RoutedEventArgs e) { SleepButton.ContextMenu.IsOpen = true; }
    void BuildSleepMenu()
    {
        var menu = SleepButton.ContextMenu;
        menu.Items.Clear();
        void Add(string header, SleepTimerMode mode, int minutes = 0)
        { var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = sleepTimer.Mode == mode && (mode != SleepTimerMode.Minutes || sleepTimer.Minutes == minutes) }; item.Click += (_, _) => SetSleepTimer(mode, minutes); menu.Items.Add(item); }
        Add(L.T("Kapalı"), SleepTimerMode.Off);
        menu.Items.Add(new Separator());
        foreach (int minutes in SleepTimer.MinuteChoices)
            Add(L.T($"{minutes} dakika sonra"), SleepTimerMode.Minutes, minutes);
        menu.Items.Add(new Separator());
        Add(L.T("Parça bitince"), SleepTimerMode.EndOfTrack);
        Add(L.T("Albüm bitince"), SleepTimerMode.EndOfAlbum);
        Add(L.T("Kuyruk bitince"), SleepTimerMode.EndOfQueue);
    }
    void SetSleepTimer(SleepTimerMode mode, int minutes = 0)
    {
        sleepTimer.Set(mode, minutes, DateTime.UtcNow);
        if (!sleepTimer.Active)
            RestoreSleepVolume();
        Status.Text = sleepTimer.Active ? L.T("Uyku zamanlayıcısı kuruldu · ") + SleepDescription() : L.T("Uyku zamanlayıcısı kapatıldı.");
        UpdateSleepTimer();
    }
    string SleepDescription() => sleepTimer.Mode switch
    {
        SleepTimerMode.Minutes => L.T($"{Math.Max(1, (int)Math.Ceiling((sleepTimer.DeadlineUtc - DateTime.UtcNow).TotalMinutes))} dk kaldı"),
        SleepTimerMode.EndOfTrack => L.T("parça bitince durur"),
        SleepTimerMode.EndOfAlbum => L.T("albüm bitince durur"),
        SleepTimerMode.EndOfQueue => L.T("kuyruk bitince durur"),
        _ => L.T("kapalı")
    };
    // Called on the playback timer: cheap, and it only touches the volume while
    // the final fade runs. The saved volume preference is never changed.
    void UpdateSleepTimer()
    {
        var shown = (sleepTimer.Mode, sleepTimer.Mode == SleepTimerMode.Minutes ? (int)Math.Ceiling((sleepTimer.DeadlineUtc - DateTime.UtcNow).TotalMinutes) : 0, L.Current);
        if (shown != sleepShown)
        { sleepShown = shown; string tooltip = L.T("Uyku zamanlayıcısı: ") + SleepDescription(); SleepButton.ToolTip = tooltip; System.Windows.Automation.AutomationProperties.SetName(SleepButton, tooltip); SleepIcon.SetResourceReference(SvgIcon.BrushProperty, sleepTimer.Active ? "Accent" : "Ink"); }
        if (!sleepTimer.Active)
            return;
        bool playing = audio.IsPlaying;
        int next = now != null && queueIndex >= 0 && queueIndex < queue.Count ? order.Peek(queue.Count, queueIndex, true) : -1;
        bool lastOfQueue = next < 0, lastOfAlbum = lastOfQueue || now != null && queue[next].AlbumKey != now.AlbumKey;
        double trackRemaining = playing || audio.IsPaused ? (audio.Duration - audio.Position).TotalSeconds : double.MaxValue;
        var remaining = sleepTimer.Remaining(DateTime.UtcNow, trackRemaining, lastOfAlbum, lastOfQueue);
        // A track-end fade that already reached the next track (a late timer tick
        // across a gapless boundary) stops at once instead of starting over.
        if (sleepFading && sleepTimer.Mode != SleepTimerMode.Minutes && sleepEntry != null && audio.CurrentEntry?.Id != sleepEntry)
            remaining = 0;
        if (remaining is not { } left)
            return;
        // Within one timer tick of the end: stop, then give the volume back.
        if (left <= .12)
        {
            sleepTimer.Cancel();
            if (playing)
            { try { audio.Toggle(); } catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { ErrorLog.Write("Sleep timer", ex); } }
            RestoreSleepVolume();
            SyncPlaybackVisuals();
            UpdateDesktopPlayback();
            Status.Text = L.T("Uyku zamanlayıcısı çalmayı durdurdu.");
            UpdateSleepTimer();
            return;
        }
        if (!playing || audio.IsDop)
            return;
        double gain = SleepTimer.Gain(left);
        if (gain < 1)
        { if (!sleepFading) sleepEntry = audio.CurrentEntry?.Id; sleepFading = true; audio.Volume = playerPreferences.Volume * gain; }
        else if (sleepFading)
            RestoreSleepVolume();
    }
    Guid? sleepEntry;
    void RestoreSleepVolume() { sleepEntry = null; if (!sleepFading) return; sleepFading = false; audio.Volume = playerPreferences.Volume; audio.Muted = playerPreferences.Muted; }
}
