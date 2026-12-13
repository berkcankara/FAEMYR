using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace Faemyr;
// Settings → Maintenance: updates, backups and diagnostics, plus the daily
// background backup and update check. All of it stays off the UI thread and
// out of playback's way.
public partial class MainWindow
{
    UpdatePreferences updatePreferences = new(); UpdateInfo? availableUpdate; Button? updateBadge;
    readonly CancellationTokenSource maintenanceCancel = new();
    Action? maintenanceRefresh;
    void InitializeMaintenance()
    {
        updatePreferences = UpdatePreferences.Load();
        // An accent pill beside the window buttons, shown only when a newer release exists.
        updateBadge = new Button { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 4, 14, 4), VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Cursor = System.Windows.Input.Cursors.Hand, Template = UpdateBadgeTemplate() };
        updateBadge.SetResourceReference(Control.BackgroundProperty, "Accent");
        updateBadge.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        WindowChrome.SetIsHitTestVisibleInChrome(updateBadge, true);
        updateBadge.Click += async (_, _) => { if (availableUpdate is { } update) await StartUpdate(update); };
        TopWindowControls.Children.Insert(0, updateBadge);
        Closing += (_, _) => maintenanceCancel.Cancel();
        ContentRendered += async (_, _) =>
        {
            try
            {
                // Well after startup, and never in test or benchmark runs.
                await Task.Delay(TimeSpan.FromSeconds(20), maintenanceCancel.Token);
                if (updatePreferences.AutoCheck && !AppBrand.Offline("UPDATE") && DateTimeOffset.Now - updatePreferences.LastCheck > TimeSpan.FromHours(20))
                    await CheckForUpdate(false);
                await Task.Delay(TimeSpan.FromSeconds(10), maintenanceCancel.Token);
                if (!AppBrand.Offline("BACKUP") && DataBackup.Due(DateTimeOffset.Now))
                    await RunBackup("daily");
            }
            catch (OperationCanceledException) { }
        };
    }
    async Task<string?> RunBackup(string reason)
    {
        try
        { var path = await DataBackup.CreateAsync(reason, maintenanceCancel.Token); maintenanceRefresh?.Invoke(); return path; }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or InvalidDataException) { ErrorLog.Write("Backup", ex); return null; }
    }
    // Returns a line for the settings page; shows the badge when there is news.
    async Task<string> CheckForUpdate(bool manual)
    {
        try
        {
            var update = await UpdateChecker.CheckAsync(maintenanceCancel.Token);
            updatePreferences.LastCheck = DateTimeOffset.Now;
            updatePreferences.Latest = update?.Version.ToString(3);
            SaveUpdatePreferences();
            availableUpdate = update != null && (manual || update.Version.ToString(3) != updatePreferences.Skipped) ? update : null;
            ShowUpdateBadge();
            maintenanceRefresh?.Invoke();
            return update == null ? L.T($"Faemyr güncel ({AppBrand.Version}).") : L.T($"Faemyr {update.Version.ToString(3)} yayımlandı.");
        }
        catch (OperationCanceledException) { return ""; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            if (manual)
                ErrorLog.Write("Update check", ex);
            return L.T("Güncelleme bilgisi alınamadı: ") + ex.Message;
        }
    }
    void ShowUpdateBadge()
    {
        if (updateBadge == null)
            return;
        var update = availableUpdate;
        updateBadge.Visibility = Visible(update != null);
        if (update == null)
            return;
        // The label stays short; the version is in the tooltip and the accessible name.
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new TextBlock { Text = "", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontWeight = FontWeights.Normal, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
        label.Children.Add(new TextBlock { Text = L.T("Güncelleme mevcut"), VerticalAlignment = VerticalAlignment.Center });
        if (updateProgress != null)
        { label.Children.RemoveAt(1); label.Children.Add(new TextBlock { Text = updateProgress, VerticalAlignment = VerticalAlignment.Center }); }
        updateBadge.Content = label;
        updateBadge.IsEnabled = updateProgress == null;
        if (updateProgress == null)
            updateBadge.ToolTip = AppUpdater.For(update, AppContext.BaseDirectory) == AppUpdater.Method.Page ? L.T($"Faemyr {update.Version.ToString(3)} hazır · indirme sayfasını açmak için tıkla") : L.T($"Faemyr {update.Version.ToString(3)} hazır · güncellemek için tıkla");
        System.Windows.Automation.AutomationProperties.SetName(updateBadge, L.T($"Güncelleme mevcut: Faemyr {update.Version.ToString(3)}"));
    }
    // Set while an update downloads; shown on the badge and in Settings.
    string? updateProgress;
    // Tests answer the question and catch the process that would start.
    internal static Func<Window, string, bool>? ConfirmUpdate { get; set; }
    internal static Action<ProcessStartInfo>? LaunchUpdate { get; set; }
    // One click from the badge or Settings: ask once, download and check the new
    // version, then hand over to the setup or the unpacked copy and close.
    async Task<string?> StartUpdate(UpdateInfo update)
    {
        if (updateProgress != null)
            return null;
        var method = AppUpdater.For(update, AppContext.BaseDirectory);
        if (method == AppUpdater.Method.Page)
        { OpenLink(update.PageUrl); return null; }
        Window owner = settingsWindow is { IsVisible: true } open ? open : this;
        string question = L.F("Faemyr {0} indirilip kurulsun mu?", update.Version.ToString(3)) + "\n\n" + L.T("İndirme bitince Faemyr kısa bir süre kapanıp yeniden açılır. Kütüphanen, favorilerin, çalma listelerin ve ayarların korunur.");
        bool yes = ConfirmUpdate?.Invoke(owner, question) ?? MessageBox.Show(owner, question, "Faemyr", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        if (!yes)
            return null;
        void Show(string text)
        { updateProgress = text; ShowUpdateBadge(); maintenanceStatus?.Invoke(text); }
        string? download = null, unpackedFolder = null;
        bool handedOff = false;
        try
        {
            Show(L.T("İndiriliyor") + " · 0 %");
            var progress = new Progress<double>(p => Show(L.T("İndiriliyor") + $" · {p * 100:0} %"));
            ProcessStartInfo start;
            if (method == AppUpdater.Method.Setup)
            {
                string setup = download = await UpdateChecker.DownloadAsync(update, progress, maintenanceCancel.Token);
                Show(L.T("Hazırlanıyor…"));
                start = await Task.Run(() => AppUpdater.PrepareSetup(setup, AppContext.BaseDirectory, update.Version, Environment.ProcessId, maintenanceCancel.Token), maintenanceCancel.Token);
            }
            else
            {
                string zip = download = await UpdateChecker.DownloadPortableAsync(update, progress, maintenanceCancel.Token);
                Show(L.T("Hazırlanıyor…"));
                string unpacked = unpackedFolder = await Task.Run(() => AppUpdater.Unpack(zip, update.Version, maintenanceCancel.Token), maintenanceCancel.Token);
                UpdateChecker.DiscardWorkspace(Path.GetDirectoryName(zip));
                download = null;
                start = AppUpdater.PortableStart(unpacked, AppContext.BaseDirectory, Environment.ProcessId);
            }
            Show(L.T("Kuruluyor…"));
            if (LaunchUpdate is { } launch)
                launch(start);
            else
                using (Process.Start(start) ?? throw new IOException("The update helper could not start."))
                { }
            handedOff = true;
            settingsWindow?.Close();
            Close();
            return L.T("Kuruluyor…");
        }
        catch (OperationCanceledException) { updateProgress = null; ShowUpdateBadge(); return null; }
        catch (Exception ex) when (ex is HttpRequestException || AppUpdater.Expected(ex))
        {
            ErrorLog.Write("Update download", ex);
            updateProgress = null;
            ShowUpdateBadge();
            string message = L.T("Güncelleme indirilemedi: ") + ex.Message;
            maintenanceStatus?.Invoke(message);
            return message;
        }
        finally
        {
            if (!handedOff)
            {
                if (download != null)
                    UpdateChecker.DiscardWorkspace(Path.GetDirectoryName(download));
                if (unpackedFolder != null)
                    UpdateChecker.DiscardWorkspace(Path.GetDirectoryName(unpackedFolder));
            }
        }
    }
    Action<string>? maintenanceStatus;
    static ControlTemplate UpdateBadgeTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Pill");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(13));
        border.SetValue(Border.SnapsToDevicePixelsProperty, true);
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88, "Pill"));
        template.Triggers.Add(hover);
        var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.76, "Pill"));
        template.Triggers.Add(pressed);
        return template;
    }
    void SaveUpdatePreferences() { try { updatePreferences.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write("Settings", ex); } }
    static void OpenFolder(string folder) { Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo("explorer.exe", '"' + folder + '"') { UseShellExecute = true }); }
    internal static string LicenseFile => Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
    internal static string NoticesFile => Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
    internal static string LicensesFolder => Path.Combine(AppContext.BaseDirectory, "licenses");
    // Licence texts are plain text; Notepad opens them whatever .md is associated with.
    static void OpenDocument(string path) { if (!File.Exists(path)) return; try { Process.Start(new ProcessStartInfo("notepad.exe", '"' + path + '"') { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception ex) { ErrorLog.Write("Open document", ex); } }
    static void OpenLink(string url) { if (url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
    SettingsSection BuildMaintenanceSettings(Window owner)
    {
        var root = new StackPanel();
        var updates = new SettingsGroup("maintenance", L.T("Güncellemeler"), key: "updates");
        var backups = new SettingsGroup("maintenance", L.T("Yedekler"), key: "backups");
        var diagnostics = new SettingsGroup("maintenance", L.T("Tanılama"), key: "diagnostics");
        var about = new SettingsGroup("maintenance", L.T("Hakkında ve lisanslar"), key: "about");
        foreach (var group in new[] { updates, backups, diagnostics, about })
            root.Children.Add(group);
        Button Action(string text) => new Button { Content = text };
        TextBlock StatusLine(SettingsRow row)
        { var t = SettingsKit.Note(); t.Margin = new Thickness(0, 3, 0, 0); row.AddStatus(t); return t; }
        Action refresh = () => { };
        // Updates.
        var auto = SettingsKit.Switch(updatePreferences.AutoCheck);
        updates.Row(L.T("Yeni sürümleri günde bir kez kontrol et"), L.T("Yalnızca GitHub'dan son sürümün numarası istenir."), auto, L.T("Yalnızca GitHub'dan son sürümün numarası istenir; seninle, bilgisayarınla veya arşivinle ilgili hiçbir bilgi gönderilmez."));
        auto.Click += (_, _) => { updatePreferences.AutoCheck = auto.IsChecked == true; SaveUpdatePreferences(); };
        var check = Action(L.T("Şimdi kontrol et"));
        var install = Action(L.T("İndir ve kur"));
        var page = Action(L.T("Sürüm notları"));
        var skip = Action(L.T("Bu sürümü atla"));
        var updateStatus = StatusLine(updates.Row(L.T("Sürüm durumu"), "", SettingsKit.Buttons(check, install, page, skip), below: true));
        check.Click += async (_, _) => { check.IsEnabled = false; updateStatus.Text = L.T("Kontrol ediliyor…"); updateStatus.Text = await CheckForUpdate(true); check.IsEnabled = true; refresh(); };
        page.Click += (_, _) => OpenLink(availableUpdate?.PageUrl ?? UpdateChecker.ReleasesPage);
        skip.Click += (_, _) => { if (availableUpdate == null) return; updatePreferences.Skipped = availableUpdate.Version.ToString(3); SaveUpdatePreferences(); availableUpdate = null; ShowUpdateBadge(); refresh(); };
        maintenanceStatus = text => { updateStatus.Text = text; install.IsEnabled = updateProgress == null; };
        install.Click += async (_, _) => { if (availableUpdate is { } update) await StartUpdate(update); };
        // Backups.
        string backupDetails = L.T($"Arşiv veritabanı (puanlar ve çalma sayıları dahil), favoriler, çalma listeleri, dinleme geçmişi, kuyruk ve ayarlar her gün sıkıştırılarak yedeklenir; son {DataBackup.Keep} yedek tutulur. Kapaklar, sözler ve dalga formları yeniden oluşturulabildiği için yedeklenmez.");
        var list = new ListBox { Height = 170, Margin = new Thickness(0, 0, 0, 12) };
        list.SetResourceReference(Control.BackgroundProperty, "ControlSurface");
        System.Windows.Automation.AutomationProperties.SetName(list, L.T("Yedekler"));
        var backupNow = Action(L.T("Şimdi yedekle"));
        var restore = Action(L.T("Seçili yedeği geri yükle…"));
        var openBackups = Action(L.T("Yedek klasörünü aç"));
        var cancelRestore = Action(L.T("Geri yüklemeyi iptal et"));
        var backupStatus = StatusLine(backups.Row(L.T("Otomatik yedekler"), L.T("Arşiv, puanlar, favoriler, listeler ve ayarlar her gün yedeklenir."), SettingsKit.Stack(list, SettingsKit.Buttons(backupNow, restore, openBackups, cancelRestore)), backupDetails, below: true));
        backupNow.Click += async (_, _) => { backupNow.IsEnabled = false; backupStatus.Text = L.T("Yedekleniyor…"); var path = await RunBackup("manual"); backupStatus.Text = path != null ? L.T("Yedek oluşturuldu: ") + Path.GetFileName(path) : L.T("Yedek oluşturulamadı; ayrıntılar günlükte."); backupNow.IsEnabled = true; Refresh(); };
        openBackups.Click += (_, _) => OpenFolder(DataBackup.Folder);
        cancelRestore.Click += (_, _) => { DataBackup.CancelRestore(); Refresh(); };
        restore.Click += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: BackupInfo backup })
                return;
            string text = L.T($"{backup.Created.LocalDateTime:g} tarihli yedek, Faemyr bir sonraki açılışta geri yüklenecek. Şu anki durum önce ayrıca yedeklenir, istersen sonra ona dönebilirsin. Faemyr şimdi yeniden başlatılsın mı?");
            var answer = MessageBox.Show(owner, text, "Faemyr", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel)
                return;
            try
            { DataBackup.ScheduleRestore(backup.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { backupStatus.Text = ex.Message; return; }
            Refresh();
            if (answer == MessageBoxResult.Yes)
                Restart();
        };
        // Diagnostics.
        string diagnosticsDetails = L.T("Bir sorunu bildirirken ekleyebileceğin bir ZIP dosyası: sistem ve ekran bilgileri, ses aygıtları ve sinyal yolu, arşivin biçim istatistikleri, davranış ayarları ve hata günlükleri. Arşiv veritabanı, parça ve dosya adları, favoriler, listeler, dinleme geçmişi ve müzik içermez; klasör yolları gizlenir.");
        var export = Action(L.T("Tanılama paketini kaydet…"));
        var openLogs = Action(L.T("Günlük klasörünü aç"));
        var diagStatus = StatusLine(diagnostics.Row(L.T("Tanılama paketi"), L.T("Bir sorunu bildirirken ekleyebileceğin ZIP dosyası; müzik ve kişisel listeler içermez."), SettingsKit.Buttons(export, openLogs), diagnosticsDetails, below: true));
        openLogs.Click += (_, _) => OpenFolder(ErrorLog.Folder);
        export.Click += async (_, _) =>
        {
            var dialog = new SaveFileDialog { FileName = $"Faemyr-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip", Filter = "ZIP|*.zip", AddExtension = true };
            if (dialog.ShowDialog(owner) != true)
                return;
            export.IsEnabled = false;
            diagStatus.Text = L.T("Hazırlanıyor…");
            var context = new DiagnosticsPackage.Context(library.ToList(), store.Roots().ToList(), audio.Signal, (DeviceChoice.SelectedItem as DeviceOption)?.Name ?? "");
            try
            { await Task.Run(() => DiagnosticsPackage.Create(dialog.FileName, context)); diagStatus.Text = L.T("Kaydedildi: ") + Path.GetFileName(dialog.FileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { diagStatus.Text = ex.Message; }
            finally { export.IsEnabled = true; }
        };
        // About and licences.
        var licenseButton = Action(L.T("Faemyr lisansı"));
        var noticesButton = Action(L.T("Üçüncü taraf bildirimleri"));
        var licensesButton = Action(L.T("Lisans klasörünü aç"));
        about.Row(L.T($"Faemyr {AppBrand.Version} · © 2026 Berkcan Kara. Tüm hakları saklıdır."), L.T("Faemyr, kendi lisanslarıyla dağıtılan açık kaynak bileşenler kullanır. FFmpeg ve TagLibSharp'ın kaynak kodu Faemyr ile birlikte licenses klasöründe gelir."), SettingsKit.Buttons(licenseButton, noticesButton, licensesButton), below: true);
        licenseButton.Click += (_, _) => OpenDocument(LicenseFile);
        noticesButton.Click += (_, _) => OpenDocument(NoticesFile);
        licensesButton.Click += (_, _) => OpenFolder(LicensesFolder);
        void Refresh()
        {
            var update = availableUpdate;
            install.Visibility = page.Visibility = skip.Visibility = Visible(update != null);
            if (update != null)
            { install.Content = AppUpdater.For(update, AppContext.BaseDirectory) == AppUpdater.Method.Page ? L.T("İndirme sayfasını aç") : L.F("Faemyr {0} sürümüne güncelle", update.Version.ToString(3)); if (string.IsNullOrEmpty(updateStatus.Text)) updateStatus.Text = L.T($"Faemyr {update.Version.ToString(3)} yayımlandı."); }
            else if (string.IsNullOrEmpty(updateStatus.Text) && updatePreferences.LastCheck != default)
                updateStatus.Text = L.T($"Son kontrol: {updatePreferences.LastCheck.LocalDateTime:g} · Faemyr {AppBrand.Version}");
            object? selected = (list.SelectedItem as ListBoxItem)?.Tag;
            list.Items.Clear();
            foreach (var b in DataBackup.List())
            {
                string reason = b.Reason switch { "daily" => L.T("günlük"), "manual" => L.T("elle"), "before-restore" => L.T("geri yükleme öncesi"), _ => b.Reason };
                var item = new ListBoxItem { Content = $"{b.Created.LocalDateTime:g} · Faemyr {b.Version} · {reason} · {b.Bytes / 1048576d:0.#} MB", Tag = b };
                list.Items.Add(item);
                if (selected is BackupInfo s && s.Path == b.Path)
                    item.IsSelected = true;
            }
            restore.IsEnabled = list.Items.Count > 0;
            cancelRestore.Visibility = Visible(DataBackup.RestorePending);
            if (DataBackup.RestorePending)
                backupStatus.Text = L.T("Bir yedek, Faemyr'in bir sonraki açılışında geri yüklenecek.");
        }
        list.SelectionChanged += (_, _) => restore.IsEnabled = list.SelectedItem != null;
        refresh = Refresh;
        maintenanceRefresh = () => Dispatcher.BeginInvoke(Refresh);
        Refresh();
        return new(root, () => { }, () => { }, () => true);
    }
    // Starts a new Faemyr that waits for this one to exit, then closes this one.
    void Restart()
    {
        string? exe = Environment.ProcessPath;
        if (exe == null)
            return;
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add("--after-exit");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        try
        { Process.Start(start); }
        catch (System.ComponentModel.Win32Exception ex) { ErrorLog.Write("Restart", ex); return; }
        settingsWindow?.Close();
        Close();
    }
}
