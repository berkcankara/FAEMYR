using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Faemyr;

public sealed class LyricsPreferences
{
    public bool FollowCurrentLine { get; set; } = true;
    public bool AutoSearch { get; set; } = true;
}
public partial class MainWindow
{
    LyricsPreferences lyricsPreferences = new();
    TextBlock? lyricsSettingsStatus, lyricsSettingsTrack, lyricsSettingsNetwork;
    string lyricsStatusText = L.T("Henüz çalan parça yok.");
    string LyricsSettingsPath => Path.Combine(Paths.Data, "lyrics-settings.json");
    string LyricsServiceDescription => L.T("İnternette bul / Yeniden ara düğmesi parça bilgilerini LRCLIB’e, gerekirse sanatçı ve parça adını lyrics.ovh’ye gönderir. Müzik dosyası gönderilmez. Bulunan sözler çevrimdışı kullanım için yerel olarak saklanır.") + (lyricsPreferences.AutoSearch ? L.T(" Otomatik arama açıkken sözü olmayan bir parça çalındığında aynı bilgiler bir kez kendiliğinden gönderilir.") : ""); void SetLyricsStatus(string message, bool showInPanel = true)
    {
        lyricsStatusText = message;
        LyricsStatus.Text = message;
        lyricsStatusInPanel = showInPanel;
        ApplyLyricsPresentation();
        UpdateLyricsSettingsInfo();
    }
    void UpdateLyricsSettingsInfo()
    {
        if (lyricsSettingsTrack != null)
            lyricsSettingsTrack.Text = now == null ? L.T("Henüz çalan parça yok.") : now.Title + " · " + now.Artist;
        if (lyricsSettingsStatus != null)
            lyricsSettingsStatus.Text = lyricsStatusText;
        if (lyricsSettingsNetwork != null)
            lyricsSettingsNetwork.Text = LyricsServiceDescription + (lyricsDocument?.Source == "lyrics.ovh" ? L.T("\n\nGeçerli sözler zaman bilgisi içermez; kayıt sürümü farklı olabilir.") : "");
    }
    SettingsSection BuildLyricsSettings()
    {
        var stack = new StackPanel();
        var display = new SettingsGroup("player", L.T("Şarkı sözleri"), key: "lyrics");
        stack.Children.Add(display);
        var follow = SettingsKit.Switch(lyricsPreferences.FollowCurrentLine);
        display.Row(L.T("Çalan satırı takip et"), L.T("Zamanlı sözlerde çalan satıra yumuşakça kaydırır."), follow, L.T("Zamanlı sözlerde çalan satıra yumuşakça kaydırır. Kapalıyken çalan satır vurgulanır; sözleri kendin kaydırabilirsin. Bu tercih sonraki açılışta da hatırlanır."));
        var services = new SettingsGroup("library", L.T("Şarkı sözleri"), key: "lyricsServices");
        stack.Children.Add(services);
        var auto = SettingsKit.Switch(lyricsPreferences.AutoSearch);
        services.Row(L.T("Sözü olmayan parçalar için internette bir kez otomatik ara"), L.T("Sözü bulunmayan bir parça çalmaya başladığında sözleri bir kez arar."), auto, L.T("Dosyada ve önbellekte söz bulunmayan bir parça çalmaya başladığında sözleri bir kez arar. Bulunamazsa o parça için yeniden otomatik aranmaz; İnternette bul düğmesiyle istediğin zaman yeniden arayabilirsin."));
        lyricsSettingsNetwork = new TextBlock();
        UpdateLyricsSettingsInfo();
        services.Row(L.T("Söz servisleri"), L.T("Yalnızca parça bilgileri gönderilir; müzik dosyası gönderilmez."), null).AttachDetails(lyricsSettingsNetwork);
        void Save()
        {
            var next = new LyricsPreferences { FollowCurrentLine = follow.IsChecked == true, AutoSearch = auto.IsChecked == true };
            PlayerJson.Write(LyricsSettingsPath, next);
            lyricsPreferences = next;
            UpdateLyricsSettingsInfo();
            SmoothScroll.Cancel(LyricsScroll);
            lyricActive = -2;
            UpdateLyricsPlayback();
        }
        return new(stack, Save, () => { }, () => true);
    }
    void ReleaseLyricsSettings() { lyricsSettingsStatus = null; lyricsSettingsTrack = null; lyricsSettingsNetwork = null; }
}
