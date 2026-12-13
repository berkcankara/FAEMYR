using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Faemyr;

public partial class MainWindow
{
    LyricsService lyrics = null!; CancellationTokenSource? lyricsCts; long lyricsSelection;
    LyricsDocument? lyricsDocument; List<LyricLine> lyricTimeline = []; readonly List<TextBlock> lyricBlocks = [];
    int lyricActive = -1;
    bool? lyricEmphasisFullscreen;
    bool lyricsStatusInPanel = true;
    string lyricsTrackPath = "";
    void ApplyLyricsPresentation()
    {
        bool missing = lyricsDocument?.HasLyrics != true;
        LyricsHeader.Visibility = Visible(!fullscreenPlayer);
        LyricsStatus.Visibility = Visible(lyricsStatusInPanel && (!fullscreenPlayer || missing));
        // Untimed lyrics from the file can still be upgraded to timed lyrics online.
        bool untimedLocal = lyricsDocument is { Instrumental: false } && !LyricsService.IsOnline(lyricsDocument) && lyricTimeline.Count == 0;
        LyricsFetch.Visibility = Visible(fullscreenPlayer ? missing : lyricsDocument == null || LyricsService.IsOnline(lyricsDocument) || untimedLocal);
        LyricsFetch.Content = fullscreenPlayer && missing ? L.T("Şarkı sözlerini bul") : LyricsService.IsOnline(lyricsDocument) ? L.T("Yeniden ara") : untimedLocal && !missing ? L.T("Zamanlı sözleri ara") : L.T("İnternette bul");
        LyricsFetch.HorizontalAlignment = fullscreenPlayer ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        LyricsPlain.Visibility = Visible(lyricTimeline.Count == 0 && lyricsDocument != null);
        if (lyricEmphasisFullscreen != fullscreenPlayer)
        {
            lyricEmphasisFullscreen = fullscreenPlayer;
            for (int i = 0; i < lyricBlocks.Count; i++)
                LyricEmphasis.Configure(lyricBlocks[i], fullscreenPlayer, i == lyricActive);
        }
    }
    void InitializeLyrics()
    {
        lyrics = new(Path.Combine(Paths.Data, "lyrics"));
        lyricsPreferences = PlayerJson.Read<LyricsPreferences>(LyricsSettingsPath) ?? new();
    }
    void UpdateLyricsVisibility()
    {
        // The panel beside the visualizer opens or closes as a track starts or stops.
        if (fullscreenPlayer && fullscreenVisualizerLyricsPanel != null && FullscreenVisualizerLyricsShown != (fullscreenVisualizerLyricsPanel.Visibility == Visibility.Visible))
        { UpdateFullscreenVisualizerLyrics(false); return; }
        LyricsCard.Visibility = Visible((fullscreenPlayer ? FullscreenLyricsWanted : panelPreferences.ShowLyrics) && now != null);
    }
    void CloseLyrics() { SmoothScroll.Cancel(LyricsScroll); lyricsCts?.Cancel(); lyrics?.Dispose(); }
    async void SelectLyricsTrack(Track track)
    {
        lyricsTrackPath = track.Path;
        lyricsCts?.Cancel();
        lyricsCts?.Dispose();
        lyricsCts = new();
        var ct = lyricsCts.Token;
        long selection = ++lyricsSelection;
        lyricsDocument = null;
        RenderLyrics(null);
        SetLyricsStatus(L.T("Yerel sözler kontrol ediliyor…"));
        LyricsFetch.IsEnabled = false;
        try
        {
            var doc = await lyrics.LocalAsync(track, ct);
            if (closed || ct.IsCancellationRequested || selection != lyricsSelection)
                return;
            lyricsDocument = doc;
            RenderLyrics(doc);
            SetLyricsStatus(doc == null ? L.T("Dosyada söz yok. İnternette arayabilirsin.") : LyricsDescription(doc), doc == null);
            if (doc == null && ShouldAutoSearch(track))
            {
                // Wait briefly so skipping through several tracks searches only the one
                // that keeps playing; changing track cancels this delay.
                LyricsFetch.IsEnabled = true;
                await Task.Delay(lyricsAutoDelay, ct);
                if (closed || ct.IsCancellationRequested || selection != lyricsSelection || lyricsDocument != null)
                    return;
                await FetchLyricsAsync(track, selection, ct, true);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { if (selection == lyricsSelection && !closed) SetLyricsStatus(L.T("Yerel sözler okunamadı. İnternette arayabilirsin.")); }
        finally { if (selection == lyricsSelection && !closed) LyricsFetch.IsEnabled = true; }
    }
    TimeSpan lyricsAutoDelay = TimeSpan.FromSeconds(1.5);
    bool ShouldAutoSearch(Track track) => lyricsPreferences.AutoSearch && !AppBrand.Offline("LYRICS") && !string.IsNullOrWhiteSpace(track.Title) && !string.IsNullOrWhiteSpace(track.Artist) && !lyrics.WasAutoSearched(track);
    static string LyricsDescription(LyricsDocument doc) => doc.Source + (doc.Instrumental ? L.T(" · Enstrümantal") : doc.Synced.Length > 0 ? L.T(" · Zamanlı sözler") : L.T(" · Düz sözler"));
    async void LyricsFetch_Click(object sender, RoutedEventArgs e)
    {
        if (now is not { } track || lyricsCts == null)
            return;
        try
        { await FetchLyricsAsync(track, lyricsSelection, lyricsCts.Token, false); }
        catch (OperationCanceledException) { }
    }
    async Task FetchLyricsAsync(Track track, long selection, CancellationToken ct, bool automatic)
    {
        LyricsFetch.IsEnabled = false;
        SetLyricsStatus(automatic ? L.T("Dosyada söz yok. İnternette aranıyor…") : L.T("Şarkı sözleri aranıyor…"));
        try
        {
            var doc = await lyrics.FetchAsync(track, ct);
            if (closed || ct.IsCancellationRequested || selection != lyricsSelection)
                return;
            // The provider answered (found or not found), automatically or by the
            // button: never search this track automatically again. Network errors
            // leave it eligible for a later play.
            lyrics.MarkAutoSearched(track);
            bool localShown = lyricsDocument is { HasLyrics: true } && !LyricsService.IsOnline(lyricsDocument);
            if (doc == null)
            { SetLyricsStatus(localShown ? L.T("İnternette zamanlı söz bulunamadı. Dosyadaki sözler gösteriliyor.") : automatic ? L.T("Dosyada söz yok; internette de eşleşen söz bulunamadı.") : L.T("Bu kayıtla eşleşen söz bulunamadı.")); return; }
            // Never replace the file's own lyrics with an online result that is not timed.
            if (localShown && !LyricsService.IsSynced(doc))
            { SetLyricsStatus(L.T("İnternette zamanlı söz bulunamadı. Dosyadaki sözler gösteriliyor.")); return; }
            lyricsDocument = doc;
            RenderLyrics(doc);
            SetLyricsStatus(LyricsDescription(doc), false);
            try
            { await lyrics.SaveAsync(track, doc, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (selection == lyricsSelection && !closed) SetLyricsStatus(LyricsDescription(doc) + L.T(" · Çevrimdışı kaydedilemedi.")); }
        }
        catch (OperationCanceledException) { if (!closed && selection == lyricsSelection && !ct.IsCancellationRequested) SetLyricsStatus(L.T("Söz servisi zamanında yanıt vermedi. Yeniden deneyebilirsin.")); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException)
        { if (!closed && selection == lyricsSelection) SetLyricsStatus(ex is HttpRequestException ? L.T("İnternet bağlantısı veya söz servisine erişim yok. Yeniden deneyebilirsin.") : ex.Message); }
        finally { if (!closed && selection == lyricsSelection) LyricsFetch.IsEnabled = true; }
    }
    void RenderLyrics(LyricsDocument? doc)
    {
        SmoothScroll.Cancel(LyricsScroll);
        LyricsLines.Children.Clear();
        lyricBlocks.Clear();
        lyricTimeline = Lrc.Parse(doc?.Synced);
        lyricActive = -2;
        lyricEmphasisFullscreen = null;
        LyricsPlain.Text = doc?.Instrumental == true ? L.T("Bu kayıt enstrümantal olarak işaretlenmiş.") : doc?.Plain ?? "";
        LyricsPlain.Visibility = Visible(lyricTimeline.Count == 0 && doc != null);
        LyricsScroll.Visibility = Visible(lyricTimeline.Count > 0);
        LyricsSyncBadge.Visibility = Visible(lyricTimeline.Count > 0);
        UpdateLyricsSettingsInfo();
        foreach (var line in lyricTimeline)
        {
            var text = new TextBlock { Text = line.Text.Length > 0 ? line.Text : "♪", TextWrapping = TextWrapping.Wrap, FontSize = 17, Margin = new Thickness(0, 7, 0, 7), Tag = line, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = FormatTime(TimeSpan.FromSeconds(line.Seconds)) };
            text.MouseLeftButtonUp += LyricLine_Click;
            text.SetResourceReference(TextBlock.FontSizeProperty, "UiLyricsFontSize");
            text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            LyricsLines.Children.Add(text);
            lyricBlocks.Add(text);
        }
        ApplyLyricsPresentation();
        LyricsScroll.ScrollToTop();
        LyricsPlain.ScrollToVerticalOffset(0);
        LyricsPlain.ScrollToHorizontalOffset(0);
        UpdateLyricsVisibility();
        if (fullscreenPlayer)
            UpdateFullscreenLayout();
        UpdateLyricsPlayback();
        // The new document is measured after the old viewport has been cleared.
        // Reset again after layout so a shorter/plain document cannot retain the
        // previous track's scroll position or fullscreen centering offset.
        long selection = lyricsSelection;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (closed || selection != lyricsSelection)
                return;
            LyricsScroll.ScrollToTop();
            LyricsPlain.ScrollToVerticalOffset(0);
            LyricsPlain.ScrollToHorizontalOffset(0);
            if (fullscreenPlayer)
            { UpdateFullscreenLayout(); CenterFullscreenContent(false); }
            lyricActive = -2;
            UpdateLyricsPlayback();
        });
    }
    void LyricLine_Click(object sender, MouseButtonEventArgs e)
    {
        if (closed || dragging || sender is not TextBlock line)
            return;
        // A gapless transition may have advanced before the next UI timer tick.
        // Refresh first so a detached row can never seek the following track.
        UpdateStreamTrack();
        if (now == null || now.Path != lyricsTrackPath || !lyricBlocks.Contains(line) || line.Tag is not LyricLine stamp || !double.IsFinite(stamp.Seconds) || stamp.Seconds < 0 || !(audio.IsPlaying || audio.IsPaused || resumePrepared))
            return;
        double duration = PlayerDuration.TotalSeconds;
        if (!double.IsFinite(duration) || duration <= 0)
            return;
        Seek.Maximum = Math.Max(1, duration);
        Seek.Value = Math.Clamp(stamp.Seconds, 0, duration);
        CommitSeek();
        UpdateLyricsPlayback();
        Elapsed.Text = FormatTime(PlayerPosition);
        UpdateDesktopPlayback();
        UpdateMiniPlayer();
        e.Handled = true;
    }
    void UpdateLyricsPlayback()
    {
        if (LyricsCard.Visibility != Visibility.Visible || lyricTimeline.Count == 0)
            return;
        int active = audio.IsPlaying || audio.IsPaused ? Lrc.Active(lyricTimeline, audio.Position.TotalSeconds) : -1;
        if (active == lyricActive)
            return;
        // Reset every previous emphasis, including forced refreshes after a view or
        // follow-setting change, where lyricActive is deliberately invalidated.
        for (int i = 0; i < lyricBlocks.Count; i++)
            if (i != active && lyricBlocks[i].FontWeight != FontWeights.Normal)
            { lyricBlocks[i].SetResourceReference(TextBlock.ForegroundProperty, "Muted"); lyricBlocks[i].FontWeight = FontWeights.Normal; LyricEmphasis.SetActive(lyricBlocks[i], false); }
        lyricActive = active;
        if (active < 0)
            return;
        var line = lyricBlocks[active];
        line.SetResourceReference(TextBlock.ForegroundProperty, "LyricsAccent");
        line.FontWeight = FontWeights.SemiBold;
        LyricEmphasis.SetActive(line, true);
        if (lyricsPreferences.FollowCurrentLine)
        {
            // Scroll only inside the lyrics viewport, leaving the rest of the player panel still.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (closed || !lyricsPreferences.FollowCurrentLine || active != lyricActive || !LyricsLines.Children.Contains(line))
                    return;
                var point = line.TranslatePoint(new Point(), LyricsLines);
                SmoothScroll.To(LyricsScroll, Math.Max(0, point.Y - LyricsScroll.ViewportHeight * .35));
            });
        }
    }
}

