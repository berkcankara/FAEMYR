using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
namespace Faemyr;

public sealed class AppearanceProfile
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Görünümüm";
    public string Theme { get; set; } = "dark";
    public AppearancePreferences Appearance { get; set; } = new();
    public InterfacePreferences Interface { get; set; } = new();
    public void Validate() { if (Version != 1) throw new InvalidDataException("Bu görünüm profilinin sürümü desteklenmiyor."); Name = (Name ?? "").Trim(); if (Name.Length == 0) Name = "Görünümüm"; if (Name.Length > 80) Name = Name[..80]; if (!Themes.Choices.Any(t => t.Id == Theme)) Theme = "dark"; Appearance ??= new(); Interface ??= new(); Appearance.Validate(); Interface.Validate(); }
    public static AppearanceProfile Read(string path) { if (new FileInfo(path).Length > 131072) throw new InvalidDataException("Görünüm profili 128 KB sınırını aşıyor."); var profile = JsonSerializer.Deserialize<AppearanceProfile>(File.ReadAllText(path)) ?? throw new InvalidDataException("Görünüm profili boş."); profile.Validate(); return profile; }
    public void Save(string path) { Validate(); PlayerJson.Write(path, this); }
    public static string DirectoryPath => System.IO.Path.Combine(Paths.Data, "appearance-profiles");
    // Never written to the file: an exported profile must not carry the local data path (and with it the Windows user name).
    [System.Text.Json.Serialization.JsonIgnore]
    public string StoredPath => System.IO.Path.Combine(DirectoryPath, Paths.Hash(Name) + ".json");
    // The stored file that holds this profile: normally StoredPath, otherwise any
    // file in the folder whose profile has the same name (copied in by hand).
    public string? StoredFile()
    {
        if (File.Exists(StoredPath))
            return StoredPath;
        if (!Directory.Exists(DirectoryPath))
            return null;
        foreach (string file in Directory.EnumerateFiles(DirectoryPath, "*.json").Take(200))
            try
            { if (Read(file).Name == Name) return file; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { }
        return null;
    }
    // Tests replace the Recycle Bin with their own folder.
    internal static Func<string, bool> Recycle { get; set; } = RecycleBin.Send;
    public bool Delete() { string? file = StoredFile(); return file != null && Recycle(file); }
    public static List<AppearanceProfile> Stored()
    {
        var profiles = new List<AppearanceProfile>();
        if (!Directory.Exists(DirectoryPath))
            return profiles;
        foreach (string file in Directory.EnumerateFiles(DirectoryPath, "*.json").Take(200))
            try
            { profiles.Add(Read(file)); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { }
        return profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    public static AppearanceProfile Preset(string name) => new()
    {
        Name = name,
        Interface = name switch
        {
            "Kompakt" => new() { AlbumColumns = 7, ArtistColumns = 7, PlaylistColumns = 5, RowHeight = 40, CardGap = 4, FontScale = 95, CardRadius = 8, PlayerHeight = 110, SidebarWidth = 180 },
            "Ferah" => new() { AlbumColumns = 4, ArtistColumns = 4, PlaylistColumns = 3, RowHeight = 66, CardGap = 12, FontScale = 110, CardRadius = 18, PlayerHeight = 150, RightPanelWidth = 400 },
            "Odak" => new() { ShowRightPanel = false, ShowLibraryStats = false, ShowCardDetails = false, ShowRatings = false, ShowTrackFavorites = false, ShowBitrate = false, ShowWaveforms = false, ShowSignal = false, PlayerFrames = false, HiddenNavigation = ["artists", "playlists", "queue"], CardRadius = 4 },
            "Stüdyo" => new() { PlayerHeight = 180, VisualizerMode = VisualizerMode.Spectrum, TechnicalColumnsEverywhere = true, RowHeight = 62, WaveformMaximum = 220, TraceGlow = 5, RightPanelWidth = 380 },
            _ => new() { VisualizerMode = VisualizerMode.Oscilloscope }
        }
    };
}
// Moves a file to the Recycle Bin, so a deletion can be undone from there.
public static class RecycleBin
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct FileOperation { public IntPtr Window; public uint Function; public string From; public string? To; public ushort Flags; public int Aborted; public IntPtr Mappings; public string? Title; }
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHFileOperation(ref FileOperation operation);
    const uint Delete = 3; const ushort Silent = 0x4, NoConfirmation = 0x10, AllowUndo = 0x40, NoErrorUi = 0x400;
    public static bool Send(string path)
    {
        if (!File.Exists(path))
            return false;
        var operation = new FileOperation { Function = Delete, From = Path.GetFullPath(path) + "\0\0", Flags = (ushort)(AllowUndo | NoConfirmation | Silent | NoErrorUi) };
        return SHFileOperation(ref operation) == 0 && operation.Aborted == 0 && !File.Exists(path);
    }
}
public partial class MainWindow
{
    // Tests answer the delete question.
    internal static Func<Window, string, bool>? ConfirmProfileDelete { get; set; }
    AppearanceProfile CaptureAppearanceProfile(string name)
    {
        var p = InterfaceSettings.Current.Copy();
        p.VisualizerMode ??= Scope.Mode;
        if (p.ShowRightPanel)
            p.RightPanelWidth = DetailsColumn.ActualWidth > 0 ? DetailsColumn.ActualWidth : panelPreferences.Width;
        return new() { Name = name, Theme = Themes.Current, Appearance = Themes.Appearance.Copy(), Interface = p };
    }
    void PreviewAppearanceProfile(AppearanceProfile profile)
    {
        profile.Validate();
        Themes.Appearance = profile.Appearance.Copy();
        Themes.Apply(profile.Theme);
        InterfaceSettings.Current = profile.Interface.Copy();
        ApplyInterfacePreferences();
        renderedAlbum = "";
        if (libraryReady)
            RefreshView();
        appearanceEditorRefresh?.Invoke();
        foreach (var read in interfaceEditorRefresh)
            read();
        NativeAppearance.Apply(this);
        if (settingsWindow != null)
            NativeAppearance.Apply(settingsWindow);
    }
    FrameworkElement BuildProfileSettings(Window owner)
    {
        var root = new StackPanel();
        var group = new SettingsGroup("appearance", L.T("Görünüm profilleri"), key: "profiles");
        root.Children.Add(group);
        var presets = new List<Button>();
        foreach (string title in new[] { "Varsayılan", "Kompakt", "Ferah", "Odak", "Stüdyo" })
        { var b = new Button { Content = L.T(title) }; b.Click += (_, _) => PreviewAppearanceProfile(AppearanceProfile.Preset(title)); presets.Add(b); }
        group.Row(L.T("Hazır profiller"), L.T("Renkleri, yazıları ve düzeni birlikte önizler; Kaydet ile uygulanır."), SettingsKit.Buttons(presets.ToArray()), L.T("Renklerini, yazılarını, düzenini ve visualizer görünümünü birlikte sakla. Bir profili yüklemek önizleme yapar; ana Kaydet düğmesi uygulamaya kaydeder. Ses ayarları ve müzik dosyaları profillere dahil değildir."), below: true);
        var content = new StackPanel();
        var name = new TextBox { Text = L.T("Görünümüm"), MaxLength = 80, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260, Margin = new Thickness(0, 0, 0, 10) };
        System.Windows.Automation.AutomationProperties.SetName(name, L.T("Görünüm profili adı"));
        content.Children.Add(name);
        var list = new ListBox { Height = 150, DisplayMemberPath = "Name", Margin = new Thickness(0, 0, 0, 12) };
        list.SetResourceReference(Control.BackgroundProperty, "ControlSurface");
        list.SetResourceReference(Control.ForegroundProperty, "Ink");
        System.Windows.Automation.AutomationProperties.SetName(list, L.T("Kayıtlı görünüm profilleri"));
        content.Children.Add(list);
        void Reload() => list.ItemsSource = AppearanceProfile.Stored();
        Reload();
        var save = new Button { Content = L.T("Profili kaydet") };
        var load = new Button { Content = L.T("Seçili profili yükle") };
        var export = new Button { Content = L.T("Dışa aktar…") };
        var import = new Button { Content = L.T("İçe aktar…") };
        var remove = new Button { Content = L.T("Seçili profili sil") };
        content.Children.Add(SettingsKit.Buttons(save, load, remove, export, import));
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        status.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        content.Children.Add(status);
        group.Row(L.T("Kendi profillerim"), L.T("Şu anki görünümünü adlandırıp sakla, istediğinde yeniden yükle veya paylaş."), content, below: true);
        void Action(Action action)
        { try { action(); } catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { status.Text = e.Message; } }
        save.Click += (_, _) => Action(() => { if (string.IsNullOrWhiteSpace(name.Text)) { status.Text = L.T("Profiline bir ad ver."); return; } var profile = CaptureAppearanceProfile(name.Text.Trim()); profile.Save(profile.StoredPath); Reload(); list.SelectedItem = list.Items.Cast<AppearanceProfile>().FirstOrDefault(p => p.Name == profile.Name); status.Text = L.T("Görünüm profili kaydedildi."); });
        load.Click += (_, _) => Action(() => { if (list.SelectedItem is not AppearanceProfile profile) { status.Text = L.T("Önce bir profil seç."); return; } PreviewAppearanceProfile(profile); name.Text = profile.Name; status.Text = L.T("Profil önizleniyor. Ana Kaydet düğmesiyle uygula veya Vazgeç ile geri dön."); });
        remove.Click += (_, _) => Action(() =>
        {
            if (list.SelectedItem is not AppearanceProfile profile)
            { status.Text = L.T("Önce bir profil seç."); return; }
            string question = L.F("“{0}” profili silinsin mi?", profile.Name) + "\n\n" + L.T("Profil dosyası Geri Dönüşüm Kutusu'na taşınır; şu anki görünümün değişmez.");
            if (!(ConfirmProfileDelete?.Invoke(owner, question) ?? MessageBox.Show(owner, question, "Faemyr", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes))
                return;
            bool deleted = profile.Delete();
            Reload();
            status.Text = deleted ? L.T("Görünüm profili Geri Dönüşüm Kutusu'na taşındı.") : L.T("Profil dosyası silinemedi.");
        });
        export.Click += (_, _) => Action(() => { var picker = new SaveFileDialog { Title = L.T("Görünüm profilini dışa aktar"), Filter = L.T("Faemyr görünüm profili|*.faemyr-theme.json"), FileName = "Görünümüm.faemyr-theme.json", DefaultExt = ".faemyr-theme.json", AddExtension = true }; if (picker.ShowDialog(owner) != true) return; CaptureAppearanceProfile(name.Text).Save(picker.FileName); status.Text = L.T("Görünüm profili dışa aktarıldı."); });
        import.Click += (_, _) => Action(() => { var picker = new OpenFileDialog { Title = L.T("Görünüm profili seç"), Filter = L.T("Faemyr görünüm profili|*.json") }; if (picker.ShowDialog(owner) != true) return; var profile = AppearanceProfile.Read(picker.FileName); PreviewAppearanceProfile(profile); name.Text = profile.Name; status.Text = L.T("Profil önizleniyor. İstersen Profili kaydet ile kişisel listene ekle."); });
        return root;
    }
}
