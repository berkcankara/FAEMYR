using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
namespace Faemyr;

public partial class MainWindow
{
    SettingsSection BuildInterfaceSettings(string section)
    {
        var root = new StackPanel();
        var footer = new Button { Content = L.T("Varsayılanlara dön") };
        bool syncing = false;
        var sync = new List<Action>();
        var reset = new List<Action>();
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        delay.Tick += (_, _) => { delay.Stop(); ApplyInterfacePreferences(); };
        interfaceEditorCleanup.Add(delay.Stop);
        void Apply()
        { if (syncing) return; delay.Stop(); delay.Start(); }
        SettingsGroup Group(string category, string title, string key, bool advanced = false)
        { var group = new SettingsGroup(category, title, advanced, key); root.Children.Add(group); return group; }
        void Number(SettingsGroup group, string property, string label, double min, double max, double step = 1, string suffix = "", string summary = "")
        {
            var prop = typeof(InterfacePreferences).GetProperty(property)!;
            double Value() => prop.GetValue(InterfaceSettings.Current) is { } value ? Convert.ToDouble(value) : panelPreferences.Width;
            var valueLabel = new TextBlock();
            var slider = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Value = Math.Clamp(Value(), min, max), Style = (Style)FindResource("ModernSeek") };
            System.Windows.Automation.AutomationProperties.SetName(slider, label);
            group.Row(label, summary, SettingsKit.SliderBox(slider, valueLabel));
            void Read()
            { slider.Value = Math.Clamp(Value(), min, max); valueLabel.Text = Value().ToString(step < 1 ? "0.##" : "0") + suffix; }
            sync.Add(Read);
            Read();
            slider.ValueChanged += (_, _) => { valueLabel.Text = slider.Value.ToString(step < 1 ? "0.##" : "0") + suffix; if (syncing) return; if (prop.PropertyType == typeof(int)) prop.SetValue(InterfaceSettings.Current, (int)Math.Round(slider.Value)); else prop.SetValue(InterfaceSettings.Current, slider.Value); Apply(); };
            reset.Add(() => prop.SetValue(InterfaceSettings.Current, prop.GetValue(new InterfacePreferences())));
        }
        CheckBox Bind(CheckBox check, string property, string label)
        {
            var prop = typeof(InterfacePreferences).GetProperty(property)!;
            check.IsChecked = (bool)prop.GetValue(InterfaceSettings.Current)!;
            System.Windows.Automation.AutomationProperties.SetName(check, label);
            sync.Add(() => check.IsChecked = (bool)prop.GetValue(InterfaceSettings.Current)!);
            reset.Add(() => prop.SetValue(InterfaceSettings.Current, prop.GetValue(new InterfacePreferences())));
            check.Checked += (_, _) => Change(true);
            check.Unchecked += (_, _) => Change(false);
            void Change(bool value)
            { if (syncing) return; prop.SetValue(InterfaceSettings.Current, value); Apply(); }
            return check;
        }
        void Toggle(SettingsGroup group, string property, string label, string summary = "", string details = "") => group.Row(label, summary, Bind(SettingsKit.Switch(false), property, label), details);
        // Several on/off choices of one kind, shown as a row of check boxes.
        WrapPanel Options()
        { return new WrapPanel { Margin = new Thickness(0, 0, 0, -8) }; }
        void Option(WrapPanel host, string property, string text, string name)
        { var check = new CheckBox { Content = text, Margin = new Thickness(0, 0, 20, 8) }; check.SetResourceReference(Control.ForegroundProperty, "Ink"); host.Children.Add(Bind(check, property, name)); }
        string resetTitle, resetSummary;
        SettingsGroup last;
        if (section == "layout")
        {
            var menu = Group("layout", L.T("Sol menü"), "navigation");
            var pages = Options();
            foreach (var (key, name) in new[] { ("albums", L.T("Albümler")), ("artists", L.T("Sanatçılar")), ("tracks", L.T("Tüm parçalar")), ("favorites", L.T("Favoriler")), ("playlists", L.T("Çalma listeleri")), ("queue", L.T("Çalma kuyruğu")) })
            {
                var check = new CheckBox { Content = name, IsChecked = !InterfaceSettings.Current.HiddenNavigation.Contains(key), Margin = new Thickness(0, 0, 20, 8) };
                check.SetResourceReference(Control.ForegroundProperty, "Ink");
                System.Windows.Automation.AutomationProperties.SetName(check, name + L.T(" menüsünü göster"));
                pages.Children.Add(check);
                sync.Add(() => check.IsChecked = !InterfaceSettings.Current.HiddenNavigation.Contains(key));
                check.Checked += (_, _) => Set(false);
                check.Unchecked += (_, _) => Set(true);
                void Set(bool hide)
                { if (syncing) return; if (hide) InterfaceSettings.Current.HiddenNavigation.Add(key); else InterfaceSettings.Current.HiddenNavigation.Remove(key); Apply(); }
            }
            reset.Add(() => InterfaceSettings.Current.HiddenNavigation.Clear());
            menu.Row(L.T("Menüde görünen sayfalar"), L.T("Gizlediğin sayfaları buradan istediğin zaman geri getirebilirsin."), pages, below: true);
            var galleries = Group("layout", L.T("Galeriler"), "galleries");
            Number(galleries, nameof(InterfacePreferences.AlbumColumns), L.T("Bir sıradaki albüm sayısı"), 3, 8);
            Number(galleries, nameof(InterfacePreferences.ArtistColumns), L.T("Bir sıradaki sanatçı sayısı"), 3, 8);
            Number(galleries, nameof(InterfacePreferences.PlaylistColumns), L.T("Bir sıradaki çalma listesi sayısı"), 2, 6);
            Toggle(galleries, nameof(InterfacePreferences.ShowLibraryStats), L.T("Arşiv istatistiklerini göster"), L.T("Koleksiyon sayfalarının üstünde arşivin kısa bir özeti görünür."));
            Toggle(galleries, nameof(InterfacePreferences.ShowCardDetails), L.T("Kartların sanatçı ve parça bilgisini göster"), L.T("Kapalıyken kartlarda yalnızca kapak ve ad görünür."));
            var lists = Group("layout", L.T("Parça listeleri"), "trackLists");
            var columns = Options();
            Option(columns, nameof(InterfacePreferences.ShowTrackNumbers), L.T("Parça numarası"), L.T("Parça numarası ve oynatma simgesini göster"));
            Option(columns, nameof(InterfacePreferences.ShowTrackFavorites), L.T("Kalpler"), L.T("Parça kalplerini göster"));
            Option(columns, nameof(InterfacePreferences.ShowRatings), L.T("Yıldızlar"), L.T("Yıldızları göster"));
            Option(columns, nameof(InterfacePreferences.ShowArtists), L.T("Sanatçı"), L.T("Sanatçı sütununu göster"));
            Option(columns, nameof(InterfacePreferences.ShowFormats), L.T("Biçim"), L.T("Biçim sütununu göster"));
            Option(columns, nameof(InterfacePreferences.ShowBitrate), "Bitrate", L.T("Bitrate sütununu göster"));
            Option(columns, nameof(InterfacePreferences.ShowWaveforms), L.T("Dalga formu"), L.T("Dalga formu sütununu göster"));
            Option(columns, nameof(InterfacePreferences.ShowDurations), L.T("Süre"), L.T("Süre sütununu göster"));
            lists.Row(L.T("Gösterilen sütunlar"), L.T("Parça listelerinde hangi bilgilerin görüneceğini seç."), columns, below: true);
            Toggle(lists, nameof(InterfacePreferences.ArtistsInAlbums), L.T("Albüm içinde de sanatçı sütununu göster"), L.T("Konuk sanatçılı albümlerde işe yarar."));
            Toggle(lists, nameof(InterfacePreferences.TechnicalColumnsEverywhere), L.T("Teknik sütunları tüm parça listelerinde göster"));
            Toggle(lists, nameof(InterfacePreferences.AlternatingRows), L.T("Alternatif satır rengi kullan"), L.T("Uzun listelerde satırları ayırt etmeyi kolaylaştırır."));
            var restoreColumns = new Button { Content = L.T("Sütun sırasını sıfırla") };
            restoreColumns.Click += (_, _) => { InterfaceSettings.Current.ColumnOrder.Clear(); ApplyInterfacePreferences(); };
            reset.Add(() => InterfaceSettings.Current.ColumnOrder.Clear());
            lists.Row(L.T("Sütun sırası"), L.T("Sütun başlıklarını sürükleyerek sıralayabilirsin; sıralaman hatırlanır."), restoreColumns);
            var album = Group("layout", L.T("Albüm sayfası"), "albumPage");
            Toggle(album, nameof(InterfacePreferences.ShowAlbumQuality), L.T("Albüm ses bilgisi kutusunu göster"), L.T("Albüm sayfasında albümün ses kalitesi bilgisi görünür."));
            Toggle(album, nameof(InterfacePreferences.AlbumArtworkBackground), L.T("Kapak renklerini ve görselini arka plana yay"), L.T("Albüm sayfasının arka planı kapaktan renk alır."));
            var right = Group("layout", L.T("Sağ panel"), "rightPanel");
            Toggle(right, nameof(InterfacePreferences.ShowRightPanel), L.T("Sağ oynatıcı panelini göster"), L.T("Kapak, şarkı sözleri ve parça bilgileri sağda görünür."));
            Toggle(right, nameof(InterfacePreferences.ShowNextTrack), L.T("Sağ panelde sıradaki parçayı göster"));
            var sizes = Group("layout", L.T("Boyutlar ve boşluklar"), "sizes", true);
            Number(sizes, nameof(InterfacePreferences.SidebarWidth), L.T("Sol menü genişliği"), 180, 260, 2, " px");
            Number(sizes, nameof(InterfacePreferences.NavigationHeight), L.T("Menü düğmesi yüksekliği"), 36, 56, 1, " px");
            Number(sizes, nameof(InterfacePreferences.NavigationGap), L.T("Menü düğmesi aralığı"), 4, 14, 1, " px");
            Number(sizes, nameof(InterfacePreferences.ContentPadding), L.T("İç kenar boşluğu"), 16, 42, 1, " px");
            Number(sizes, nameof(InterfacePreferences.CardGap), L.T("Kartlar arasındaki boşluk"), 2, 20, 1, " px");
            Number(sizes, nameof(InterfacePreferences.RowHeight), L.T("Parça satırı yüksekliği"), 38, 82, 2, " px");
            Number(sizes, nameof(InterfacePreferences.ArtistColumnWidth), L.T("Sanatçı sütunu genişliği"), 100, 260, 5, " px");
            Number(sizes, nameof(InterfacePreferences.WaveformMaximum), L.T("Dalga formu en büyük genişliği"), 100, 260, 4, " px");
            Number(sizes, nameof(InterfacePreferences.ArtworkOpacity), L.T("Arka plan kapak görünürlüğü"), 0, 70, 1, " %");
            Number(sizes, nameof(InterfacePreferences.ArtworkBlur), L.T("Arka plan kapak bulanıklığı"), 0, 120, 2, " px");
            Number(sizes, nameof(InterfacePreferences.RightPanelWidth), L.T("Sağ panel genişliği"), 280, 640, 5, " px");
            last = Group("layout", L.T("Kaydırma çubukları"), "scrollbars", true);
            Toggle(last, nameof(InterfacePreferences.AutoHideScrollbars), L.T("Kaydırma çubuklarını otomatik gizle"), L.T("Kaydırma bitince çubuk kısa bir süre sonra gizlenir."));
            Number(last, nameof(InterfacePreferences.ScrollbarWidth), L.T("Kaydırma çubuğu genişliği"), 6, 16, 1, " px");
            Number(last, nameof(InterfacePreferences.ScrollbarDelay), L.T("Kaydırma çubuğunu gizleme süresi"), .5, 4, .25, L.T(" sn"));
            resetTitle = L.T("Düzen ayarlarını sıfırla");
            resetSummary = L.T("Menü, galeri, liste ve panel ayarlarını varsayılana döndürür.");
        }
        else if (section == "typography")
        {
            var text = Group("appearance", L.T("Yazılar"), "typography");
            var fonts = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(f => f).ToList();
            var family = SettingsKit.Choice();
            family.ItemsSource = fonts;
            family.SelectedItem = InterfaceSettings.Current.FontFamily;
            family.MaxDropDownHeight = 280;
            System.Windows.Automation.AutomationProperties.SetName(family, L.T("Uygulama yazı tipi"));
            text.Row(L.T("Yazı tipi"), L.T("Uygulamanın tüm metinlerinde kullanılır."), family);
            family.SelectionChanged += (_, _) => { if (!syncing && family.SelectedItem is string name) { InterfaceSettings.Current.FontFamily = name; Apply(); } };
            sync.Add(() => family.SelectedItem = InterfaceSettings.Current.FontFamily);
            reset.Add(() => InterfaceSettings.Current.FontFamily = "Segoe UI");
            Number(text, nameof(InterfacePreferences.FontScale), L.T("Genel yazı ölçeği"), 85, 125, 5, " %", L.T("Tüm yazıları birlikte büyütür veya küçültür. Albüm adları sığmaları gerektiğinde küçülmeye devam eder."));
            var shapes = Group("appearance", L.T("Şekiller"), "shapes");
            Toggle(shapes, nameof(InterfacePreferences.CircularArtists), L.T("Sanatçı kapaklarını daire şeklinde göster"));
            Number(shapes, nameof(InterfacePreferences.CardRadius), L.T("Kart ve kapak köşeleri"), 0, 32, 1, " px");
            Number(shapes, nameof(InterfacePreferences.ButtonRadius), L.T("Düğme ve menü köşeleri"), 0, 24, 1, " px");
            Number(shapes, nameof(InterfacePreferences.PanelRadius), L.T("Oynatıcı kutusu köşeleri"), 0, 32, 1, " px");
            last = Group("appearance", L.T("Yazı boyutları ve kapaklar"), "typeSizes", true);
            Number(last, nameof(InterfacePreferences.PageTitleSize), L.T("Sayfa başlığı boyutu"), 24, 44, 1, " pt");
            Number(last, nameof(InterfacePreferences.AlbumTitleSize), L.T("Albüm adı boyutu"), 30, 72, 2, " pt");
            Number(last, nameof(InterfacePreferences.LyricsFontSize), L.T("Şarkı sözü boyutu"), 13, 28, 1, " pt");
            Number(last, nameof(InterfacePreferences.PanelTextScale), L.T("Sağ panel yazı ölçeği"), 85, 135, 5, " %");
            Number(last, nameof(InterfacePreferences.CoverMaximum), L.T("Albüm kapağı en büyük boyutu"), 220, 360, 4, " px");
            Number(last, nameof(InterfacePreferences.AlbumActionHeight), L.T("Albüm oynatma düğmesi yüksekliği"), 34, 52, 2, " px");
            resetTitle = L.T("Yazı ve şekil ayarlarını sıfırla");
            resetSummary = L.T("Yazı tipini, boyutları ve köşeleri varsayılana döndürür.");
        }
        else
        {
            var bar = Group("player", L.T("Alt oynatıcı"), "playerBar");
            var controls = Options();
            Option(controls, nameof(InterfacePreferences.ShowSeek), L.T("Akış çubuğu"), L.T("Akış çubuğunu göster"));
            Option(controls, nameof(InterfacePreferences.ShowTimes), L.T("Süreler"), L.T("Süre göstergelerini göster"));
            Option(controls, nameof(InterfacePreferences.ShowVolume), L.T("Ses seviyesi"), L.T("Ses seviyesi kontrolünü göster"));
            Option(controls, nameof(InterfacePreferences.ShowShuffle), L.T("Karışık çalma"), L.T("Karışık çalma düğmesini göster"));
            Option(controls, nameof(InterfacePreferences.ShowRepeat), L.T("Tekrar"), L.T("Tekrar düğmesini göster"));
            Option(controls, nameof(InterfacePreferences.ShowSignal), L.T("Sinyal yolu"), L.T("Sinyal yolu kutusunu göster"));
            bar.Row(L.T("Görünen denetimler"), L.T("Yalnızca görünümü değiştirir; ses çıkışına dokunmaz."), controls, L.T("Buradaki seçenekler yalnızca görünümü değiştirir. Ses çıkışını, ReplayGain'i veya dosyaların çözümlemesini değiştirmez."), below: true);
            Toggle(bar, nameof(InterfacePreferences.PlayerFrames), L.T("Oynatıcı kutularının zemin ve çerçevesini göster"));
            var full = Group("player", L.T("Tam ekran"), "fullscreen");
            var fullscreenStyle = SettingsKit.Choice();
            fullscreenStyle.ItemsSource = new[] { L.T("Klasik · denetimler boştayken gizlenir"), L.T("Cam · denetimler cam görünümüyle ekranda kalır") };
            fullscreenStyle.SelectedIndex = InterfaceSettings.Current.FullscreenGlass ? 1 : 0;
            System.Windows.Automation.AutomationProperties.SetName(fullscreenStyle, L.T("Tam ekran stili"));
            full.Row(L.T("Tam ekran stili"), L.T("Denetimlerin boştayken gizlenmesi ya da cam görünümüyle ekranda kalması."), fullscreenStyle, L.T("Cam stilinde alt oynatıcı gizlenmez; tam ekrana geçince yumuşak bir geçişle yarı saydam cama dönüşür ve arkadaki ışıkları yansıtır. Tam ekranın sağ üstündeki düğmeyle iki stil arasında geçiş yapabilirsin; seçimin hatırlanır."));
            fullscreenStyle.SelectionChanged += (_, _) => { if (!syncing && fullscreenStyle.SelectedIndex >= 0) { InterfaceSettings.Current.FullscreenStyle = fullscreenStyle.SelectedIndex == 1 ? "glass" : "classic"; Apply(); } };
            sync.Add(() => fullscreenStyle.SelectedIndex = InterfaceSettings.Current.FullscreenGlass ? 1 : 0);
            reset.Add(() => InterfaceSettings.Current.FullscreenStyle = "classic");
            Toggle(full, nameof(InterfacePreferences.FullscreenVisualizer), L.T("Tam ekranda kapak ve sözler yerine görselleştiriciyi göster"), L.T("Müziğe göre değişen sahneler; yalnızca görüntüdür, sese dokunmaz."), L.T("Görselleştirici müziğe göre değişen sahneler çizer; sahneyi görüntüye tıklayarak veya ← → tuşlarıyla değiştirebilirsin. Yalnızca görüntüdür, sese dokunmaz."));
            var visual = Group("player", L.T("Görselleştirici"), "visualizer");
            Toggle(visual, nameof(InterfacePreferences.ShowVisualizer), L.T("Visualizer'ı göster"), L.T("Alt oynatıcıda sesi canlı olarak çizer."));
            var mode = SettingsKit.Choice();
            mode.ItemsSource = new[] { L.T("Osiloskop"), "Spectrum", L.T("VU metre"), L.T("Spektrogram") };
            mode.SelectedIndex = (int)(InterfaceSettings.Current.VisualizerMode ?? Scope.Mode);
            System.Windows.Automation.AutomationProperties.SetName(mode, L.T("Visualizer türü"));
            visual.Row(L.T("Visualizer türü"), L.T("Görselleştiriciye sağ tıklayarak da değiştirebilirsin."), mode);
            mode.SelectionChanged += (_, _) => { if (!syncing && mode.SelectedIndex >= 0) { InterfaceSettings.Current.VisualizerMode = (VisualizerMode)mode.SelectedIndex; Apply(); } };
            sync.Add(() => mode.SelectedIndex = (int)(InterfaceSettings.Current.VisualizerMode ?? Scope.Mode));
            reset.Add(() => InterfaceSettings.Current.VisualizerMode = VisualizerMode.Oscilloscope);
            Number(visual, nameof(InterfacePreferences.TraceOpacity), L.T("Visualizer görünürlüğü"), 20, 100, 5, " %");
            var sizes = Group("player", L.T("Oynatıcı boyutları"), "playerSizes", true);
            Number(sizes, nameof(InterfacePreferences.PlayerHeight), L.T("Alt oynatıcı yüksekliği"), 110, 200, 5, " px");
            Number(sizes, nameof(InterfacePreferences.PlayerSideWidth), L.T("Oynatıcı yan kutu genişliği"), 260, 340, 5, " px");
            Number(sizes, nameof(InterfacePreferences.PlaySize), L.T("Ana oynatma düğmesi boyutu"), 40, 64, 2, " px");
            Number(sizes, nameof(InterfacePreferences.PlayRoundness), L.T("Ana oynatma düğmesi yuvarlaklığı"), 0, 100, 5, " %");
            last = Group("player", L.T("Çizim ayrıntıları"), "drawing", true);
            Number(last, nameof(InterfacePreferences.VisualizerFps), L.T("Visualizer kare hızı hedefi"), 30, 120, 15, " fps");
            Number(last, nameof(InterfacePreferences.TraceWidth), L.T("Çizgi kalınlığı"), .8, 3.5, .1, " px");
            Number(last, nameof(InterfacePreferences.TraceGlow), L.T("Çizgi parıltısı"), 0, 45, 1, " %");
            Toggle(last, nameof(InterfacePreferences.LyricsGlow), L.T("Şarkı sözü kartının iç parıltısını göster"));
            var shortcuts = Group("general", L.T("Klavye kısayolları"), "shortcuts");
            var keys = new TextBlock { Text = L.T("Ctrl+P: oynat / duraklat\nCtrl+→ / Ctrl+←: sonraki / önceki parça\nF6 / Shift+F6: sol menü, üst çubuk, sayfa, sağ panel ve oynatıcı arasında geç\nCtrl+F: arşivde ara · Alt+←: geri\nCtrl+Shift+M: mini oynatıcı\nParça listesinde Enter çalar; kuyrukta Delete kaldırır, Ctrl+Z geri alır. Shift+F10 veya Menü tuşu sağ tık menüsünü açar."), TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 22 };
            keys.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            System.Windows.Automation.AutomationProperties.SetAutomationId(keys, "KeyboardShortcutHelp");
            shortcuts.Add(keys);
            resetTitle = L.T("Oynatıcı görünümünü sıfırla");
            resetSummary = L.T("Alt oynatıcı, tam ekran ve görselleştirici ayarlarını varsayılana döndürür.");
        }
        last.Row(resetTitle, resetSummary, footer);
        void Reload()
        { syncing = true; foreach (var action in sync) action(); syncing = false; }
        interfaceEditorRefresh.Add(Reload);
        footer.Click += (_, _) => { delay.Stop(); foreach (var action in reset) action(); Reload(); ApplyInterfacePreferences(); };
        return new(root, () => { delay.Stop(); ApplyInterfacePreferences(); }, delay.Stop, () => true);
    }
}
