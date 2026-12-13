using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Faemyr;

public partial class MainWindow
{
    Button? libraryAddFolder, libraryRescan, libraryCancelScan;
    ItemsControl? libraryRoots;
    FrameworkElement BuildLibrarySettings()
    {
        var content = new StackPanel();
        var folders = new SettingsGroup("library", L.T("Klasörler"), key: "folders");
        content.Children.Add(folders);
        libraryAddFolder = new Button { Content = L.T("＋ Klasör ekle") };
        libraryAddFolder.SetResourceReference(Control.BackgroundProperty, "Accent");
        libraryAddFolder.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        libraryAddFolder.Click += AddFolder_Click;
        libraryRescan = new Button { Content = L.T("Arşivi yenile") };
        libraryRescan.Click += Rescan_Click;
        var health = new Button { Content = L.T("Arşiv sağlığı…") };
        health.Click += LibraryHealth_Click;
        libraryCancelScan = new Button { Content = L.T("Taramayı durdur") };
        libraryCancelScan.Click += CancelScan_Click;
        var status = SettingsKit.Note();
        status.Margin = new Thickness(0, 10, 0, 0);
        status.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = Status });
        folders.Row(L.T("Müzik klasörleri"), L.T("Faemyr bu klasörlerdeki müzikleri tarar ve değişiklikleri izler. Bu işlemler hemen uygulanır."), SettingsKit.Stack(SettingsKit.Buttons(libraryAddFolder, libraryRescan, health, libraryCancelScan), status), below: true);
        libraryRoots = new ItemsControl();
        System.Windows.Automation.AutomationProperties.SetAutomationId(libraryRoots, "LibraryRoots");
        folders.Row(L.T("Eklenen klasörler"), "", libraryRoots, below: true);
        foreach (var group in SettingsKit.TakeGroups(BuildTagSettings()))
            content.Children.Add(group);
        RefreshLibraryRoots();
        UpdateLibraryScanState();
        return content;
    }
    FrameworkElement BuildTagSettings()
    {
        var group = new SettingsGroup("library", L.T("Etiketler"), key: "tags");
        var appOnly = SettingsKit.Switch(TagPreferences.AppOnly);
        System.Windows.Automation.AutomationProperties.SetAutomationId(appOnly, "TagAppOnlySetting");
        System.Windows.Automation.AutomationProperties.SetName(appOnly, L.T("Etiketleri yalnızca Faemyr'de değiştir (müzik dosyalarına yazma)"));
        group.Row(L.T("Etiketleri yalnızca Faemyr'de değiştir"), L.T("Açıkken müzik dosyaların hiç değişmez; düzenlemeler Faemyr'in arşivinde tutulur."), appOnly, L.T("Açıkken (varsayılan) etiket düzenleyicideki ve kapak aramasındaki her değişiklik yalnızca Faemyr'in arşivinde tutulur; müzik dosyaların hiç değişmez ve bu değişiklikler başka uygulamalarda görünmez. Kapatırsan etiket düzenleyicideki “Müzik dosyalarına yaz” anahtarı kullanılabilir olur; dosyaya yazmayı yine her düzenlemede ayrıca seçmen gerekir. FLAC, MP3, M4A ve WavPack dosyalarına yazılabilir."));
        var status = SettingsKit.Note();
        void Count() => status.Text = TagOverrides.Count == 0 ? L.T("Yalnızca Faemyr'de geçerli bir etiket değişikliği yok.") : L.F("{0:N0} parçada yalnızca Faemyr'de geçerli etiket değişikliği var.", TagOverrides.Count);
        Count();
        void Save(bool value)
        { try { new TagEditingPreferences { AppOnly = value }.Save(Paths.Data); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Status.Text = L.T("Etiket ayarı kaydedilemedi: ") + ex.Message; } }
        appOnly.Checked += (_, _) => Save(true);
        appOnly.Unchecked += (_, _) => Save(false);
        var history = new Button { Content = L.T("Etiket geçmişi…") };
        System.Windows.Automation.AutomationProperties.SetAutomationId(history, "TagHistoryOpen");
        history.Click += (_, _) => { ShowTagHistory(settingsWindow); Count(); };
        // The count of app-only changes sits under the row's name as its summary.
        var row = group.Row(L.T("Etiket geçmişi"), "", history);
        status.Margin = new Thickness(0, 3, 0, 0);
        row.AddStatus(status);
        var holder = new StackPanel();
        holder.Children.Add(group);
        return holder;
    }
    void RefreshLibraryRoots() { if (libraryRoots != null) libraryRoots.ItemsSource = store.Roots().Select(LibraryRootRow).ToList(); }
    // A folder that cannot be reached (disconnected disk, moved folder) is
    // marked. The check runs off the UI thread, since a missing network drive
    // can take seconds to answer; nothing is removed or rescanned because of it.
    FrameworkElement LibraryRootRow(string root)
    {
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(new TextBlock { Text = root, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
        var missing = new TextBlock { Text = "⚠ " + L.T("Bulunamadı: disk bağlı olmayabilir ya da klasör taşınmış olabilir."), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed, Tag = "LibraryRootMissing" };
        missing.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        row.Children.Add(missing);
        System.Windows.Automation.AutomationProperties.SetName(row, root);
        _ = Task.Run(() => { try { return System.IO.Directory.Exists(root); } catch { return false; } }).ContinueWith(t =>
        {
            bool present = t.Result;
            missing.Visibility = present ? Visibility.Collapsed : Visibility.Visible;
            System.Windows.Automation.AutomationProperties.SetName(row, present ? root : root + " · " + missing.Text.TrimStart('⚠', ' '));
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return row;
    }
    void UpdateLibraryScanState()
    {
        bool scanning = scanCts != null;
        if (libraryAddFolder != null)
            libraryAddFolder.IsEnabled = !scanning;
        if (libraryRescan != null)
            libraryRescan.IsEnabled = !scanning;
        if (libraryCancelScan != null)
            libraryCancelScan.Visibility = Visible(scanning);
    }
    void ReleaseLibrarySettings() { libraryAddFolder = libraryRescan = libraryCancelScan = null; libraryRoots = null; }
}
