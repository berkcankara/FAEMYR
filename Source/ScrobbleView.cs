using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Faemyr;
// Settings → Scrobbling and the link between playback and the scrobble queue.
public partial class MainWindow
{
    ScrobbleCenter? scrobbler; ScrobbleSession? scrobbleSession; Action? scrobbleRefresh; CancellationTokenSource? lastFmConnect;
    void InitializeScrobbling()
    {
        try
        { AttachScrobbler(new ScrobbleCenter(Paths.Data, LastFmKeys.Embedded)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write("Scrobbling", ex); return; }
        Closing += (_, _) => { lastFmConnect?.Cancel(); scrobbler?.Dispose(); };
    }
    void AttachScrobbler(ScrobbleCenter center)
    {
        scrobbler = center;
        center.Changed += () => { if (scrobbleRefresh is { } refresh && !closed) Dispatcher.BeginInvoke(refresh); };
    }
    // Called from the listening timer with the time actually heard so far.
    void UpdateScrobble()
    {
        if (scrobbler == null || listeningTrack == null || !scrobbler.Active)
            return;
        scrobbleSession ??= new(listeningTrack);
        var (nowPlaying, scrobble) = scrobbleSession.Update(listened);
        if (nowPlaying)
            scrobbler.NowPlaying(ScrobbleRule.From(listeningTrack, listenStarted));
        if (scrobble)
            scrobbler.Enqueue(ScrobbleRule.From(listeningTrack, listenStarted));
    }
    // Only the two services' own pages are ever opened from here.
    static void OpenServicePage(string url)
    {
        if (!url.StartsWith("https://www.last.fm/", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://listenbrainz.org/", StringComparison.OrdinalIgnoreCase))
            return;
        try
        { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) { ErrorLog.Write("Open link", ex); }
    }
    string DescribeScrobbling(ScrobbleTarget target)
    {
        if (scrobbler == null)
            return L.T("Scrobbling başlatılamadı; ayrıntılar günlükte.");
        var s = scrobbler.Status(target);
        if (!s.Connected)
            return L.T("Bağlı değil.");
        var lines = new List<string> { s.Reconnect ? Format("{0} hesabının izni artık geçerli değil; yeniden bağlaman gerekiyor. Bekleyen dinlemeler korunuyor.", s.User ?? "") : Format("Bağlı: {0}", s.User ?? "") };
        var facts = new List<string>();
        if (s.Pending > 0)
            facts.Add(Format("{0:N0} dinleme sırada", s.Pending));
        if (s.Sent > 0)
            facts.Add(Format("bu oturumda {0:N0} dinleme gönderildi", s.Sent));
        if (s.LastSent is { } last)
            facts.Add(Format("son gönderim {0:t}", last.ToLocalTime()));
        if (s.Dropped > 0)
            facts.Add(Format("{0:N0} dinleme servis tarafından reddedildi", s.Dropped));
        if (facts.Count > 0)
            lines.Add(string.Join(" · ", facts));
        if (!s.Reconnect && s.Problem != null)
            lines.Add(L.T(s.Problem) + (s.RetryAt is { } retry ? " " + Format("Yeniden deneme: {0:t}.", retry.ToLocalTime()) : ""));
        return string.Join("\n", lines);
    }
    SettingsSection BuildScrobbleSettings(Window owner)
    {
        var root = new StackPanel();
        var general = new SettingsGroup("accounts", L.T("Scrobbling"), key: "scrobbling");
        var lastGroup = new SettingsGroup("accounts", "Last.fm", key: "lastfm");
        var listenGroup = new SettingsGroup("accounts", "ListenBrainz", key: "listenbrainz");
        root.Children.Add(general);
        root.Children.Add(lastGroup);
        root.Children.Add(listenGroup);
        Button Action(string text, string id)
        { var b = new Button { Content = text }; AutomationProperties.SetAutomationId(b, id); return b; }
        TextBlock StatusLine(SettingsRow row)
        { var t = SettingsKit.Note(); t.Margin = new Thickness(0, 3, 0, 0); row.AddStatus(t); return t; }
        string? lastNote = null, listenNote = null;
        general.Row(L.T("Ne gönderilir"), L.T("Yalnızca dinlediğin parçanın bilgileri; dosya adları ve klasörler gönderilmez. Bir hesap bağlamadığın sürece hiçbir şey gönderilmez."), null,
         L.T("Dinlediğin parçaları Last.fm ve ListenBrainz hesaplarına kaydeder. İkisi de isteğe bağlıdır; bir hesap bağlamadığın sürece hiçbir şey gönderilmez. Bu bölümdeki işlemler hemen uygulanır.") + "\n\n" + L.T("30 saniyeden uzun bir parçanın yarısı ya da 4 dakikası (hangisi önce gelirse) dinlendiğinde: sanatçı, parça adı, albüm, albüm sanatçısı, parça numarası, süre, dosyada varsa MusicBrainz kimlikleri ve dinlemenin başladığı zaman. Dosya adları, klasörler, puanlar, favoriler ve arşivinle ilgili başka hiçbir bilgi gönderilmez. İnternet yokken dinlemeler bu bilgisayarda sırada bekler ve bağlantı gelince gönderilir."));
        var nowPlaying = SettingsKit.Switch(scrobbler?.NowPlayingEnabled ?? true);
        nowPlaying.IsEnabled = scrobbler != null;
        AutomationProperties.SetAutomationId(nowPlaying, "ScrobbleNowPlaying");
        general.Row(L.T("Çalmaya başlayan parçayı “şu an dinleniyor” olarak da bildir"), L.T("Profilinde parça çalarken görünür; kalıcı bir kayıt oluşturmaz."), nowPlaying, L.T("Parça birkaç saniye çaldıktan sonra aynı bilgiler, dinleme zamanı olmadan gönderilir. Profilinde parça çalarken görünür; kalıcı bir kayıt oluşturmaz."));
        nowPlaying.Click += (_, _) => { if (scrobbler != null) scrobbler.NowPlayingEnabled = nowPlaying.IsChecked == true; };
        var sendNow = Action(L.T("Şimdi gönder"), "ScrobbleSendNow");
        var queueStatus = StatusLine(general.Row(L.T("Gönderim sırası"), "", sendNow));
        // Last.fm.
        var lastConnect = Action(L.T("Last.fm hesabını bağla"), "ScrobbleLastFmConnect");
        var lastCancel = Action(L.T("Bağlanmayı iptal et"), "ScrobbleLastFmCancel");
        var lastDisconnect = Action(L.T("Bağlantıyı kes"), "ScrobbleLastFmDisconnect");
        var lastStatus = StatusLine(lastGroup.Row(L.T("Last.fm hesabı"), "", SettingsKit.Buttons(lastConnect, lastCancel, lastDisconnect), L.T("Bağla'ya basınca tarayıcıda Last.fm açılır; orada Faemyr'e izin verdiğinde bağlantı kendiliğinden tamamlanır. Bağlantıyı kesmek bu bilgisayardaki oturum anahtarını ve bu hesap için bekleyen dinlemeleri siler. İzni Last.fm'de Ayarlar → Uygulamalar bölümünden de kaldırabilirsin."), below: true));
        // ListenBrainz.
        var token = new PasswordBox { Width = 320, Margin = new Thickness(0, 0, 8, 8), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(token, L.T("ListenBrainz kullanıcı token'ı"));
        AutomationProperties.SetAutomationId(token, "ScrobbleListenBrainzToken");
        var listenConnect = Action(L.T("Bağla"), "ScrobbleListenBrainzConnect");
        var listenOpen = Action(L.T("Token'ı ListenBrainz'de bul"), "ScrobbleListenBrainzOpen");
        var listenDisconnect = Action(L.T("Bağlantıyı kes"), "ScrobbleListenBrainzDisconnect");
        var listenControls = SettingsKit.Buttons(listenConnect, listenOpen, listenDisconnect);
        listenControls.Children.Insert(0, token);
        var listenStatus = StatusLine(listenGroup.Row(L.T("ListenBrainz hesabı"), "", listenControls, L.T("Kullanıcı token'ını ListenBrainz'de ayarlar sayfasında bulursun. Token, bu bilgisayarda Windows hesabına bağlı olarak şifrelenmiş saklanır. ListenBrainz'e gönderilen dinlemeler herkese açıktır. Bağlantıyı kesmek token'ı ve bu hesap için bekleyen dinlemeleri siler."), below: true));
        void Refresh()
        {
            bool hasKeys = scrobbler?.Keys != null, waiting = lastFmConnect != null;
            var last = scrobbler?.Status(ScrobbleTarget.LastFm);
            var listen = scrobbler?.Status(ScrobbleTarget.ListenBrainz);
            lastStatus.Text = (hasKeys ? DescribeScrobbling(ScrobbleTarget.LastFm) : L.T("Bu Faemyr derlemesinde Last.fm API anahtarı yok; Last.fm bağlantısı kullanılamaz.")) + (lastNote != null ? "\n" + lastNote : "");
            lastStatus.ToolTip = last?.Detail;
            listenStatus.Text = DescribeScrobbling(ScrobbleTarget.ListenBrainz) + (listenNote != null ? "\n" + listenNote : "");
            listenStatus.ToolTip = listen?.Detail;
            lastConnect.IsEnabled = hasKeys && !waiting && scrobbler != null;
            lastConnect.Content = last?.Connected == true ? L.T("Yeniden bağla") : L.T("Last.fm hesabını bağla");
            lastCancel.Visibility = Visible(waiting);
            lastDisconnect.Visibility = Visible(last?.Connected == true);
            listenConnect.IsEnabled = scrobbler != null;
            listenDisconnect.Visibility = Visible(listen?.Connected == true);
            int pending = scrobbler?.Pending ?? 0;
            queueStatus.Text = pending > 0 ? Format("{0:N0} dinleme gönderilmeyi bekliyor.", pending) : L.T("Gönderilmeyi bekleyen dinleme yok.");
            sendNow.IsEnabled = pending > 0;
        }
        lastConnect.Click += async (_, _) =>
        {
            if (scrobbler == null)
                return;
            lastFmConnect?.Cancel();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(maintenanceCancel.Token);
            lastFmConnect = cts;
            lastNote = L.T("Last.fm'e bağlanılıyor…");
            Refresh();
            try
            {
                string user = await scrobbler.ConnectLastFm(url => { OpenServicePage(url); lastNote = L.T("Tarayıcıda açılan Last.fm sayfasında Faemyr'e izin ver; bağlantı kendiliğinden tamamlanacak."); Refresh(); }, cts.Token);
                lastNote = Format("Last.fm bağlandı: {0}", user);
            }
            catch (OperationCanceledException) { lastNote = L.T("Last.fm bağlantısı iptal edildi."); }
            catch (ScrobbleException ex) { lastNote = L.T(ex.Message); }
            finally { if (lastFmConnect == cts) lastFmConnect = null; cts.Dispose(); if (!closed) Refresh(); }
        };
        lastCancel.Click += (_, _) => lastFmConnect?.Cancel();
        lastDisconnect.Click += (_, _) =>
        {
            if (scrobbler == null)
                return;
            int pending = scrobbler.Status(ScrobbleTarget.LastFm).Pending;
            string question = L.T("Last.fm bağlantısı bu bilgisayardan kaldırılsın mı?") + (pending > 0 ? " " + Format("Bu hesap için bekleyen {0:N0} dinleme silinir.", pending) : "");
            if (MessageBox.Show(owner, question, "Faemyr", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            scrobbler.Disconnect(ScrobbleTarget.LastFm);
            lastNote = null;
            Refresh();
        };
        listenConnect.Click += async (_, _) =>
        {
            if (scrobbler == null)
                return;
            listenConnect.IsEnabled = false;
            listenNote = L.T("Token denetleniyor…");
            Refresh();
            try
            { string user = await scrobbler.ConnectListenBrainz(token.Password, maintenanceCancel.Token); token.Clear(); listenNote = Format("ListenBrainz bağlandı: {0}", user); }
            catch (OperationCanceledException) { listenNote = null; }
            catch (ScrobbleException ex) { listenNote = L.T(ex.Message); }
            finally { if (!closed) Refresh(); }
        };
        listenOpen.Click += (_, _) => OpenServicePage("https://listenbrainz.org/settings/");
        listenDisconnect.Click += (_, _) =>
        {
            if (scrobbler == null)
                return;
            int pending = scrobbler.Status(ScrobbleTarget.ListenBrainz).Pending;
            string question = L.T("ListenBrainz bağlantısı bu bilgisayardan kaldırılsın mı?") + (pending > 0 ? " " + Format("Bu hesap için bekleyen {0:N0} dinleme silinir.", pending) : "");
            if (MessageBox.Show(owner, question, "Faemyr", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            scrobbler.Disconnect(ScrobbleTarget.ListenBrainz);
            listenNote = null;
            Refresh();
        };
        sendNow.Click += (_, _) => { scrobbler?.Flush(); Refresh(); };
        scrobbleRefresh = Refresh;
        Refresh();
        return new(root, () => { }, () => { }, () => true);
    }
    void ReleaseScrobbleSettings() { scrobbleRefresh = null; lastFmConnect?.Cancel(); }
}
