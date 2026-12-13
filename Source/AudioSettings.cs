using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NAudio.CoreAudioApi;

namespace Faemyr;

public partial class MainWindow
{
    AudioPreferences audioPreferences = new(); ReplayGainStore gainStore = null!; CancellationTokenSource? gainScan; bool updatingAudioChoices;
    string AudioSettingsPath => Path.Combine(Paths.Data, "audio-settings.json");
    void InitializeAudioFeatures()
    {
        audioPreferences = AudioPreferences.Load(AudioSettingsPath);
        gainStore = new(Path.Combine(Paths.Data, "replaygain"));
        LoadEqualizer();
        updatingAudioChoices = true;
        if (audioPreferences.DeviceId is { } id)
        { DeviceChoice.ItemsSource = new[] { new DeviceOption(null, L.T("Windows varsayılan aygıtı")), new DeviceOption(id, L.T("Kayıtlı ses aygıtı")) }; DeviceChoice.SelectedIndex = 1; }
        ModeChoice.SelectedIndex = audioPreferences.AutomaticOutput ? 2 : audioPreferences.Exclusive ? 1 : 0;
        updatingAudioChoices = false;
        DeviceChoice.SelectionChanged += (_, _) => PersistAudioChoices();
        ModeChoice.SelectionChanged += (_, _) => PersistAudioChoices();
    }
    void PersistAudioChoices()
    {
        if (updatingAudioChoices)
            return;
        audioPreferences.DeviceId = (DeviceChoice.SelectedItem as DeviceOption)?.Id;
        audioPreferences.AutomaticOutput = ModeChoice.SelectedIndex == 2;
        if (!audioPreferences.AutomaticOutput)
            audioPreferences.Exclusive = ModeChoice.SelectedIndex == 1;
        try
        { audioPreferences.Save(AudioSettingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = L.T("Ses ayarları kaydedilemedi: ") + ex.Message; }
    }
    List<Track> GainAlbum(Track track) => library.Where(t => t.AlbumKey == track.AlbumKey && !t.IsDsd).ToList();
    SettingsSection BuildAudioSettings(Window owner)
    {
        var draft = audioPreferences.Copy();
        var stack = new StackPanel();
        var startup = new SettingsGroup("general", L.T("Açılış"), key: "startup");
        var output = new SettingsGroup("audio", L.T("Çıkış"), key: "output");
        var transitions = new SettingsGroup("audio", L.T("Geçişler"), key: "transitions");
        var level = new SettingsGroup("audio", L.T("Ses seviyesi"), key: "volume");
        var pcm = new SettingsGroup("audio", L.T("PCM uyumluluğu"), true, "pcm");
        var dsd = new SettingsGroup("audio", "DSD / DoP", true, "dsd");
        foreach (var group in new[] { startup, output, transitions, level, pcm, dsd })
            stack.Children.Add(group);
        var autoPlay = SettingsKit.Switch(playerPreferences.AutoPlayOnStartup);
        startup.Row(L.T("Açılışta son parçayı kaldığı yerden otomatik oynat"), L.T("Kapalıyken Faemyr ses başlatmadan bekler; konum ve kuyruk yine hatırlanır."), autoPlay, L.T("Son parça, konum, çalma kuyruğu ve açık sayfa otomatik hatırlanır. Bu seçenek kapalıyken Faemyr ses başlatmadan bekler. Ses seviyesi ve sessiz durumu da korunur."));
        // Output device and mode.
        var devices = SettingsKit.Choice();
        devices.DisplayMemberPath = "Name";
        devices.ItemsSource = DeviceChoice.ItemsSource;
        devices.ToolTip = L.T("Ses çıkış aygıtı");
        System.Windows.Automation.AutomationProperties.SetName(devices, L.T("Ses çıkış aygıtı"));
        devices.SelectedItem = devices.Items.Cast<DeviceOption>().FirstOrDefault(d => d.Id == draft.DeviceId) ?? devices.Items[0];
        output.Row(L.T("Ses çıkış aygıtı"), L.T("Değişiklikler sonraki parçada uygulanır."), devices, L.T("Değişiklikler sonraki parçada uygulanır. FLAC, ALAC, WAV ve AIFF özgün PCM çözünürlüğünde çözülür.") + "\n\n" + L.T("Kurulu ASIO sürücüleri listede \"ASIO ·\" ile görünür. ASIO seçiliyken Windows ses yolu, otomatik çıkış ve Exclusive/paylaşımlı seçimi kullanılmaz; sürücü aygıtı tek başına kullanır. PCM, sürücünün istediği örnek biçiminde gönderilir: daha geniş biçime kayıpsız genişletilir, hiçbir zaman sessizce kısaltılmaz. Sürücü kaynak oranını desteklemiyorsa yeniden örneklenir ve sinyal yolu bunu gösterir. Duraklatınca sürücü serbest bırakılır."));
        var automatic = SettingsKit.Switch(draft.AutomaticOutput);
        System.Windows.Automation.AutomationProperties.SetName(automatic, L.T("Otomatik ses çıkışı"));
        output.Row(L.T("Otomatik çıkış"), L.T("Aygıtın kabul ettiği en iyi uyumlu ses biçimini seçer; ses yükseltilmez."), automatic, L.T("Destekleniyorsa kaynak biçimi korunur. Gerekirse aygıtın kabul ettiği PCM biçimi seçilir; daha yüksek kHz göstermek için ses yükseltilmez. Optik/uzak çıkışlarda Windows biçimi kullanılır. Exclusive açılamazsa uygun durumlarda paylaşımlı çıkış denenir. Uygulama ve cihaz ses yüksekliği değiştirilmez. Sinyal yolu kullanılan biçimi ve dönüşümü gösterir."));
        var exclusive = SettingsKit.Switch(draft.Exclusive);
        output.Row(L.T("Manuel · WASAPI Exclusive"), L.T("Otomatik çıkış kapalıyken kullanılır; kapalıysa paylaşımlı mod kullanılır."), exclusive, L.T("Otomatik seçimi kapatarak manuel ayarlarını kullanabilirsin. Exclusive kapalıysa paylaşımlı mod kullanılır. Aşağıdaki oran sınırı yalnızca manuel Exclusive modunda uygulanır. Manuel seçimler otomatik mod açıkken de saklanır.") + "\n\n" + L.T("Optik çıkışta Windows ses çubuğu Exclusive sesini değiştirmeyebilir. Soundbar / DAC üzerindeki ses kontrolünü veya Faemyr'in sesini kullan. Faemyr sesini kısmak dijital örnekleri değiştirir; %100'de ses seviyesi işlemi atlanır."));
        // Transitions.
        var gapless = SettingsKit.Switch(playbackPreferences.Gapless);
        transitions.Row(L.T("Uyumlu parçalar arasında kesintisiz geçiş"), L.T("Aynı biçimdeki parçalar arasında boşluk kalmaz."), gapless, L.T("Sıradaki parça önceden hazırlanır. Örnekleme oranı, kanal sayısı ve işleme biçimi aynıysa çıkış açık tutularak birleştirilir. Biçim değişiyorsa aygıt özgün biçimde yeniden açılır. DoP ayrı çıkış yolunu kullanır. Değişiklik sonraki başlatmada uygulanır."));
        var crossfadeChoices = PlaybackPreferences.CrossfadeChoices;
        var crossfade = SettingsKit.Choice();
        crossfade.ItemsSource = crossfadeChoices.Select(s => s == 0 ? L.T("Kapalı · özgün örnekler") : L.T($"{s} saniye")).ToArray();
        crossfade.SelectedIndex = Array.IndexOf(crossfadeChoices, crossfadeChoices.MinBy(s => Math.Abs(s - playbackPreferences.CrossfadeSeconds)));
        System.Windows.Automation.AutomationProperties.SetName(crossfade, L.T("Crossfade süresi"));
        transitions.Row(L.T("Crossfade"), L.T("Parça kendiliğinden biterken sıradaki onunla karışarak başlar; karışma sırasında bit-perfect değildir."), crossfade, L.T("Bir parça kendiliğinden biterken sıradaki parça seçilen süre boyunca onunla karışarak başlar. Aynı albümden art arda gelen parçalar karıştırılmaz, boşluksuz devam eder. Elle parça değiştirmede, farklı biçimdeki parçalarda ve DSD/DoP'ta uygulanmaz. Karışma süresince örnekler değişir ve çıkış bit-perfect değildir; geri kalan kısım özgün kalır. Kırpılma olmaz, sınırlayıcı kullanılmaz."));
        // Volume levelling.
        var mode = SettingsKit.Choice();
        mode.ItemsSource = new[] { L.T("Kapalı · özgün örnekler"), L.T("Parça kazancı"), L.T("Albüm kazancı") };
        mode.SelectedIndex = (int)draft.ReplayGain;
        System.Windows.Automation.AutomationProperties.SetName(mode, L.T("ReplayGain modu"));
        level.Row("ReplayGain", L.T("Parçalar arasındaki ses seviyesi farkını dengeler; açıkken örnek değerleri değişir."), mode, L.T("Önce dosyadaki ReplayGain etiketi, yoksa yerel analiz kullanılır. Sabit kazanç dinamik sıkıştırma uygulamaz; açıkken örnek değerleri değişir. Albüm modu parçalar arasındaki seviye farklarını korur.") + "\n\n" + L.T("Etiket eksikse parçaya sağ tıkla → ReplayGain analizi. Dosyalar ve etiketleri değiştirilmez. Tepe bilgisi yoksa güvenli tam ölçek varsayılır."));
        var preamp = new TextBox { Text = draft.PreampDb.ToString("0.##", CultureInfo.CurrentCulture), ToolTip = L.T("Ön kazanç (dB), −12 ile +12"), Width = 110, TextAlignment = TextAlignment.Right };
        System.Windows.Automation.AutomationProperties.SetName(preamp, L.T("Ön kazanç (dB)"));
        var preampRow = level.Row(L.T("Ön kazanç (dB)"), L.T("ReplayGain açıkken uygulanır · −12 ile +12"), preamp);
        var validation = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        validation.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        preampRow.AddStatus(validation);
        var protect = SettingsKit.Switch(draft.PreventClipping);
        level.Row(L.T("Kırpılmayı önle"), L.T("Kırpılmayı önlemek için kazancı kayıtlı tepeye göre sınırla"), protect);
        // Advanced: manual PCM ceiling.
        var rateLimit = SettingsKit.Choice();
        rateLimit.ItemsSource = new[] { L.T("Özgün oran · sınır yok"), L.T("En fazla 96 kHz · optik uyumluluk"), L.T("En fazla 48 kHz · optik uyumluluk") };
        System.Windows.Automation.AutomationProperties.SetName(rateLimit, L.T("PCM örnekleme sınırı"));
        pcm.Row(L.T("PCM örnekleme sınırı"), L.T("Yalnızca seçili aygıtta, manuel Exclusive modunda uygulanır."), rateLimit, L.T("Yalnızca seçili aygıtta, Exclusive PCM çıkışında uygulanır. Sınırın üzerindeki dosyalar yüksek kaliteli yeniden örneklenir; bit-perfect olmaz. 16/44,1 gibi sınırın altındaki dosyalar özgün oranda kalır. Dosyalar, diğer aygıtlar ve DSD/DoP değişmez. Kaydet ve parçayı yeniden başlat."));
        string? defaultPcmDevice = null;
        try
        { using var endpoints = new MMDeviceEnumerator(); using var endpoint = endpoints.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); defaultPcmDevice = endpoint.ID; }
        catch (System.Runtime.InteropServices.COMException) { }
        string? PcmDevice() => (devices.SelectedItem as DeviceOption)?.Id ?? defaultPcmDevice;
        bool loadingRate = false;
        void LoadRate()
        { loadingRate = true; try { var id = PcmDevice(); bool asio = AsioDrivers.IsAsio(id); automatic.IsEnabled = !asio; exclusive.IsEnabled = automatic.IsChecked != true && !asio; rateLimit.IsEnabled = id != null && automatic.IsChecked != true && !asio; int limit = id != null && draft.PcmRateLimits.TryGetValue(id, out int value) ? value : 0; rateLimit.SelectedIndex = limit == 96000 ? 1 : limit == 48000 ? 2 : 0; } finally { loadingRate = false; } }
        rateLimit.SelectionChanged += (_, _) => { if (!loadingRate && PcmDevice() is { } id) { int limit = rateLimit.SelectedIndex switch { 1 => 96000, 2 => 48000, _ => 0 }; if (limit == 0) draft.PcmRateLimits.Remove(id); else draft.PcmRateLimits[id] = limit; } };
        devices.SelectionChanged += (_, _) => LoadRate();
        LoadRate();
        automatic.Checked += (_, _) => LoadRate();
        automatic.Unchecked += (_, _) => LoadRate();
        // Advanced: DSD.
        var dop = SettingsKit.Switch(draft.DopEnabled);
        dsd.Row(L.T("DSF / DFF için DoP 1.1 çıkışını etkinleştir"), L.T("Yalnızca DoP uyumlu DAC'lerde kullan; uyumsuz aygıtta gürültü oluşabilir."), dop, L.T("Yalnızca DoP uyumlu DAC seç. Uyumsuz aygıtta gürültü oluşabilir. Windows varsayılan aygıtına DoP gönderilmez. DoP daima Exclusive veya ASIO kullanır; ReplayGain ve görselleştirme devre dışıdır. Taşıyıcı oranı ve 24 bit desteği gerekir: DSD64 → 176,4 kHz; DSD128 → 352,8 kHz; DSD256 → 705,6 kHz."));
        var confirmed = SettingsKit.Switch(false);
        dsd.Row(L.T("Seçtiğim DAC DoP destekliyor; bu aygıt için doğruladım"), L.T("Onay, yukarıda seçili ses aygıtı için ayrı saklanır."), confirmed);
        var native = SettingsKit.Switch(false);
        System.Windows.Automation.AutomationProperties.SetName(native, L.T("ASIO Native DSD"));
        dsd.Row(L.T("ASIO Native DSD"), L.T("DSD'yi bu ASIO sürücüsüne doğrudan gönder"), native, L.T("Yalnızca bir ASIO sürücüsü seçiliyken kullanılabilir. Sürücü ASIO DSD biçimini destekliyorsa DSD bitleri PCM'e çevrilmeden ve DoP paketi olmadan gönderilir. Sürücü bu DSD oranını kabul etmezse ve bu sürücü için DoP açıksa DoP kullanılır; değilse oynatma başlamaz. DSD'de ses seviyesi, ReplayGain, ekolayzır ve görselleştirme uygulanmaz."));
        void DeviceChanged()
        { string? id = (devices.SelectedItem as DeviceOption)?.Id; confirmed.IsEnabled = id != null; confirmed.IsChecked = id != null && draft.DopDevices.Contains(id); native.IsEnabled = AsioDrivers.IsAsio(id); native.IsChecked = id != null && draft.NativeDsdDevices.Contains(id); }
        bool syncing = false;
        devices.SelectionChanged += (_, _) => { syncing = true; DeviceChanged(); syncing = false; };
        confirmed.Checked += (_, _) => { if (!syncing && (devices.SelectedItem as DeviceOption)?.Id is { } id) draft.DopDevices.Add(id); };
        confirmed.Unchecked += (_, _) => { if (!syncing && (devices.SelectedItem as DeviceOption)?.Id is { } id) draft.DopDevices.Remove(id); };
        native.Checked += (_, _) => { if (!syncing && (devices.SelectedItem as DeviceOption)?.Id is { } id && AsioDrivers.IsAsio(id)) draft.NativeDsdDevices.Add(id); };
        native.Unchecked += (_, _) => { if (!syncing && (devices.SelectedItem as DeviceOption)?.Id is { } id) draft.NativeDsdDevices.Remove(id); };
        syncing = true;
        DeviceChanged();
        syncing = false;
        dsd.Row(L.T("Desteklenen DSD dosyaları"), L.T("Sıkıştırılmamış mono/stereo DSF ve DFF desteklenir. DST sıkıştırılmış DFF ve çok kanallı DSD bu sürümde desteklenmez."), null);
        bool Valid()
        { bool valid = double.TryParse(preamp.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) && double.IsFinite(value) && value is >= -12 and <= 12; validation.Text = valid ? "" : L.T("Ön kazancı −12 ile +12 dB arasında gir."); validation.Visibility = valid ? Visibility.Collapsed : Visibility.Visible; return valid; }
        void Save()
        { if (!Valid()) return; draft.DeviceId = (devices.SelectedItem as DeviceOption)?.Id; draft.Exclusive = exclusive.IsChecked == true; draft.AutomaticOutput = automatic.IsChecked == true; draft.ReplayGain = (GainMode)mode.SelectedIndex; draft.PreampDb = double.Parse(preamp.Text, CultureInfo.CurrentCulture); draft.PreventClipping = protect.IsChecked == true; draft.DopEnabled = dop.IsChecked == true; draft.Save(AudioSettingsPath); int crossfadeBefore = playbackPreferences.CrossfadeSeconds; playbackPreferences.Gapless = gapless.IsChecked == true; playbackPreferences.CrossfadeSeconds = crossfade.SelectedIndex >= 0 ? crossfadeChoices[crossfade.SelectedIndex] : 0; if (playbackPreferences.CrossfadeSeconds != crossfadeBefore) _ = RebuildPlaybackPlan(); PlayerJson.Write(Path.Combine(Paths.Data, "playback-settings.json"), playbackPreferences); playerPreferences.AutoPlayOnStartup = autoPlay.IsChecked == true; PlayerJson.Write(PlayerSettingsPath, playerPreferences); audioPreferences = draft.Copy(); updatingAudioChoices = true; try { DeviceChoice.SelectedItem = DeviceChoice.Items.Cast<DeviceOption>().FirstOrDefault(d => d.Id == draft.DeviceId) ?? DeviceChoice.Items[0]; ModeChoice.SelectedIndex = draft.AutomaticOutput ? 2 : draft.Exclusive ? 1 : 0; } finally { updatingAudioChoices = false; } }
        return new(stack, Save, () => { }, Valid);
    }
    void AddGainMenu(ContextMenu menu, Track track)
    {
        var parent = new MenuItem { Header = L.T("ReplayGain analizi"), IsEnabled = !track.IsDsd && gainScan == null };
        menu.Items.Add(parent);
        var single = new MenuItem { Header = L.T("Parçayı yerel analiz et") };
        single.Click += async (_, _) => await AnalyzeGain([track], false);
        parent.Items.Add(single);
        var album = new MenuItem { Header = L.T("Albümü yerel analiz et") };
        album.Click += async (_, _) => await AnalyzeGain(GainAlbum(track), true);
        parent.Items.Add(album);
        var settings = new MenuItem { Header = L.T("ReplayGain / ses ayarları…") };
        settings.Click += (_, _) => OpenSettings("audio");
        parent.Items.Add(settings);
    }
    async Task AnalyzeGain(List<Track> tracks, bool album)
    {
        if (gainScan != null)
            return;
        using var cancellation = new CancellationTokenSource();
        gainScan = cancellation;
        var label = new TextBlock { Text = L.T("Analiz hazırlanıyor…"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) };
        var cancel = new Button { Content = L.T("İptal"), HorizontalAlignment = HorizontalAlignment.Right };
        var content = new StackPanel { Margin = new Thickness(24) };
        content.Children.Add(label);
        content.Children.Add(cancel);
        var dialog = new Window { Title = L.T("Faemyr — ReplayGain analizi"), Owner = this, Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = content };
        dialog.SetResourceReference(BackgroundProperty, "Canvas");
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        cancel.Click += (_, _) => cancellation.Cancel();
        dialog.Closing += (_, _) => cancellation.Cancel();
        dialog.Show();
        try
        { await gainStore.AnalyzeAsync(tracks, album, new Progress<string>(text => { if (!cancellation.IsCancellationRequested) label.Text = text; }), cancellation.Token); if (!closed) Status.Text = L.T("ReplayGain analizi kaydedildi. Dosyalar değiştirilmedi; sonraki oynatmada uygulanır."); }
        catch (OperationCanceledException) { if (!closed) Status.Text = L.T("ReplayGain analizi iptal edildi."); }
        catch (Exception ex) { if (!closed) { Status.Text = ex.Message; MessageBox.Show(this, ex.Message, L.T("Faemyr — ReplayGain"), MessageBoxButton.OK, MessageBoxImage.Information); } }
        finally { gainScan = null; dialog.Close(); }
    }
}
