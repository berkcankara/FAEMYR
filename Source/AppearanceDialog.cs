using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Faemyr;

public partial class MainWindow
{
    Action? appearanceEditorRefresh;
    SettingsSection BuildAppearanceSettings(Window dialog, Action<bool> setValid)
    {
        var original = Themes.Appearance.Copy();
        string originalTheme = Themes.Current;
        var draft = original.Copy();
        bool updating = false;
        var root = new StackPanel();
        var languageGroup = new SettingsGroup("general", L.T("Dil"), key: "language");
        var themeGroup = new SettingsGroup("appearance", L.T("Tema"), key: "theme");
        var colorGroup = new SettingsGroup("appearance", L.T("Renkler"), key: "colors");
        var surfaceGroup = new SettingsGroup("appearance", L.T("Albüm ve çalma listesi arka planı"), true, "backdrop");
        foreach (var group in new[] { languageGroup, themeGroup, colorGroup, surfaceGroup })
            root.Children.Add(group);
        var language = SettingsKit.Choice();
        language.ItemsSource = new[] { new ThemeChoice("tr", L.T("Türkçe")), new ThemeChoice("en", L.T("English")) };
        language.DisplayMemberPath = "Name";
        language.SelectedValuePath = "Id";
        language.SelectedValue = L.ReadLanguage();
        System.Windows.Automation.AutomationProperties.SetName(language, "Language");
        languageGroup.Row(L.T("Dil"), L.T("Dil değişikliği Faemyr yeniden açıldığında uygulanır."), language);
        var theme = SettingsKit.Choice();
        theme.ItemsSource = Themes.Choices;
        theme.DisplayMemberPath = "Name";
        theme.SelectedValuePath = "Id";
        theme.SelectedValue = Themes.Current;
        System.Windows.Automation.AutomationProperties.SetName(theme, L.T("Tema"));
        themeGroup.Row(L.T("Tema"), L.T("Uygulamanın genel renk düzeni; değişiklik hemen önizlenir."), theme);
        if (Themes.HighContrast)
        { var contrast = new TextBlock { Text = L.T("Windows yüksek karşıtlık modu açık. Faemyr renkleri Windows'tan alıyor; saydamlık, bulanıklık ve albüm arka planı kapalı. Buradaki renkler yüksek karşıtlık kapanınca yeniden kullanılır."), TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeights.SemiBold }; System.Windows.Automation.AutomationProperties.SetAutomationId(contrast, "HighContrastNotice"); themeGroup.Add(contrast); }
        var moduleTransparency = SettingsKit.Switch(draft.ModuleTransparency);
        themeGroup.Row(L.T("Modül saydamlığı"), L.T("Yan paneller ve oynatıcı kutuları, bulanık albüm arka planını hafifçe geçirir."), moduleTransparency);
        var preview = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(18) };
        preview.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
        var previewRow = new StackPanel { Orientation = Orientation.Horizontal };
        preview.Child = previewRow;
        colorGroup.Add(preview);
        var previewPlay = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(24), Margin = new Thickness(0, 0, 16, 0) };
        previewPlay.SetResourceReference(Border.BackgroundProperty, "Accent");
        var icon = new SvgIcon { Icon = "play", Width = 23, Height = 23 };
        icon.SetResourceReference(SvgIcon.BrushProperty, "OnAccent");
        previewPlay.Child = icon;
        previewRow.Children.Add(previewPlay);
        var previewText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        previewRow.Children.Add(previewText);
        var playing = new TextBlock { Text = L.T("Çalan parça"), FontSize = 19, FontWeight = FontWeights.SemiBold };
        playing.SetResourceReference(TextBlock.ForegroundProperty, "PlayingAccent");
        previewText.Children.Add(playing);
        var caption = new TextBlock { Text = L.T("Oynatma düğmesi ve parça vurgusu"), FontSize = 12, Margin = new Thickness(0, 5, 0, 0) };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        previewText.Children.Add(caption);
        var target = SettingsKit.Choice();
        target.ItemsSource = ColorRoles.All;
        target.DisplayMemberPath = "Name";
        target.SelectedIndex = 0;
        System.Windows.Automation.AutomationProperties.SetName(target, L.T("Düzenlenecek renk"));
        colorGroup.Row(L.T("Düzenlenecek renk"), L.T("Vurgu, çalan parça veya arayüzün başka bir rengini seç."), target);
        var editor = new StackPanel();
        var follows = new CheckBox { Content = L.T("Vurgu rengiyle aynı"), IsChecked = draft.PlayingColor == null, Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
        follows.SetResourceReference(Control.ForegroundProperty, "Ink");
        editor.Children.Add(follows);
        var palette = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        editor.Children.Add(palette);
        var hexRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        hexRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        hexRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        hexRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        editor.Children.Add(hexRow);
        var swatch = new Border { Width = 39, Height = 39, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0) };
        hexRow.Children.Add(swatch);
        var hex = new TextBox { MaxLength = 7, FontFamily = new("Consolas"), FontSize = 16, MaxWidth = 200, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 140, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = "#RRGGBB" };
        Grid.SetColumn(hex, 1);
        hexRow.Children.Add(hex);
        System.Windows.Automation.AutomationProperties.SetName(hex, L.T("HEX renk kodu"));
        var themeColor = new Button { Content = L.T("Varsayılan renk"), Margin = new Thickness(0), Padding = new Thickness(13, 8, 13, 8) };
        Grid.SetColumn(themeColor, 2);
        hexRow.Children.Add(themeColor);
        var error = new TextBlock { Text = L.T("Altı haneli bir renk kodu gir: #RRGGBB"), Foreground = new SolidColorBrush(Color.FromRgb(227, 116, 116)), Visibility = Visibility.Collapsed, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
        editor.Children.Add(error);
        var channels = new List<Slider>();
        var channelLabels = new List<TextBlock>();
        foreach (string label in new[] { "R", "G", "B" })
        { var row = new Grid { Margin = new Thickness(0, 0, 0, 7) }; row.ColumnDefinitions.Add(new() { Width = new GridLength(30) }); row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new() { Width = new GridLength(42) }); editor.Children.Add(row); var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }; name.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); row.Children.Add(name); var slider = new Slider { Minimum = 0, Maximum = 255, TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Style = (Style)FindResource("ModernSeek") }; Grid.SetColumn(slider, 1); row.Children.Add(slider); System.Windows.Automation.AutomationProperties.SetName(slider, label + L.T(" renk kanalı")); channels.Add(slider); var number = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }; number.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); Grid.SetColumn(number, 2); row.Children.Add(number); channelLabels.Add(number); }
        colorGroup.Row(L.T("Renk"), L.T("Hazır renklerden seç, HEX kodu gir ya da kanalları ayarla."), editor, below: true);
        var reset = new Button { Content = L.T("Tümünü sıfırla") };
        colorGroup.Row(L.T("Renkleri ve görünümü sıfırla"), L.T("Tüm renkleri, modül saydamlığını ve liste arka planını varsayılana döndürür."), reset);
        Slider SurfaceControl(string title, string summary, double max, double value, out TextBlock number)
        {
            number = new TextBlock();
            var slider = new Slider { Minimum = 0, Maximum = max, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Style = (Style)FindResource("ModernSeek") };
            System.Windows.Automation.AutomationProperties.SetName(slider, title);
            surfaceGroup.Row(title, summary, SettingsKit.SliderBox(slider, number));
            return slider;
        }
        var opacity = SurfaceControl(L.T("Liste opaklığı"), L.T("Albüm ve liste sayfalarında parça listesinin arkasındaki katman."), 100, draft.ListOpacity, out var opacityNumber);
        var blur = SurfaceControl(L.T("Liste bulanıklığı"), L.T("Albüm kapağından oluşan arka planın bulanıklığı."), 60, draft.BlurRadius, out var blurNumber);
        string Role() => ((ColorRole)target.SelectedItem).Key;
        string CurrentHex()
        { if (target.SelectedIndex == 0) return draft.Accent ?? Themes.DefaultAccent; if (target.SelectedIndex == 1) return draft.PlayingColor ?? draft.Accent ?? Themes.DefaultAccent; if (draft.Colors.TryGetValue(Role(), out string? value)) return value; var color = ((SolidColorBrush)FindResource(Role())).Color; return $"#{color.R:X2}{color.G:X2}{color.B:X2}"; }
        void Apply()
        { Themes.Appearance = draft; Themes.ApplyAppearance(); UpdateAccentControls(); opacityNumber.Text = $"%{draft.ListOpacity:0}"; blurNumber.Text = $"{draft.BlurRadius:0} px"; UpdatePageBackdrop(); }
        void Sync()
        {
            updating = true;
            string value = CurrentHex();
            var c = (Color)ColorConverter.ConvertFromString(value);
            hex.Text = value;
            swatch.Background = new SolidColorBrush(c);
            byte[] rgb = [c.R, c.G, c.B];
            for (int i = 0; i < 3; i++)
            { channels[i].Value = rgb[i]; channelLabels[i].Text = rgb[i].ToString(); }
            follows.Visibility = target.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            follows.IsChecked = draft.PlayingColor == null;
            error.Visibility = Visibility.Collapsed;
            setValid(true);
            updating = false;
        }
        void SetColor(string value)
        { if (target.SelectedIndex == 1) draft.PlayingColor = value; else if (target.SelectedIndex == 0) draft.Accent = value; else draft.Colors[Role()] = value; Apply(); Sync(); }
        foreach (var color in new[] { "#C8F281", "#F4F4F4", "#59B8FF", "#A89BFF", "#EC8BBC", "#FF976C", "#E6C35C", "#53D2B0", "#4775DE", "#D34B60" })
        { var preset = new Button { Width = 34, Height = 34, Margin = new Thickness(0, 0, 10, 7), Padding = new Thickness(0), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), ToolTip = color }; System.Windows.Automation.AutomationProperties.SetName(preset, L.T("Renk ") + color); preset.Click += (_, _) => SetColor(color); palette.Children.Add(preset); }
        hex.TextChanged += (_, _) => { if (updating) return; string? value = AppearancePreferences.NormalizeHex(hex.Text); error.Visibility = value == null ? Visibility.Visible : Visibility.Collapsed; setValid(value != null); if (value == null) return; if (target.SelectedIndex == 1) draft.PlayingColor = value; else if (target.SelectedIndex == 0) draft.Accent = value; else draft.Colors[Role()] = value; Apply(); updating = true; var c = (Color)ColorConverter.ConvertFromString(value); swatch.Background = new SolidColorBrush(c); byte[] rgb = [c.R, c.G, c.B]; for (int i = 0; i < 3; i++) { channels[i].Value = rgb[i]; channelLabels[i].Text = rgb[i].ToString(); } follows.IsChecked = draft.PlayingColor == null; updating = false; };
        foreach (var channel in channels)
            channel.ValueChanged += (_, _) => { if (updating) return; SetColor($"#{(int)channels[0].Value:X2}{(int)channels[1].Value:X2}{(int)channels[2].Value:X2}"); };
        target.SelectionChanged += (_, _) => Sync();
        follows.Checked += (_, _) => { if (updating) return; draft.PlayingColor = null; Apply(); Sync(); };
        follows.Unchecked += (_, _) => { if (updating) return; draft.PlayingColor = draft.Accent ?? Themes.DefaultAccent; Apply(); Sync(); };
        themeColor.Click += (_, _) => { if (target.SelectedIndex == 1) draft.PlayingColor = null; else if (target.SelectedIndex == 0) draft.Accent = null; else draft.Colors.Remove(Role()); Apply(); Sync(); };
        opacity.ValueChanged += (_, _) => { if (updating) return; draft.ListOpacity = opacity.Value; Apply(); };
        blur.ValueChanged += (_, _) => { if (updating) return; draft.BlurRadius = blur.Value; Apply(); };
        moduleTransparency.Checked += (_, _) => ChangeModuleTransparency(true);
        moduleTransparency.Unchecked += (_, _) => ChangeModuleTransparency(false);
        void ChangeModuleTransparency(bool value)
        { if (updating) return; draft.ModuleTransparency = value; Apply(); }
        reset.Click += (_, _) => { draft = new(); updating = true; opacity.Value = draft.ListOpacity; blur.Value = draft.BlurRadius; moduleTransparency.IsChecked = draft.ModuleTransparency; updating = false; Apply(); Sync(); };
        theme.SelectionChanged += (_, _) => { if (updating || theme.SelectedValue is not string id) return; Themes.Apply(id); ApplyInterfacePreferences(); NativeAppearance.Apply(this); NativeAppearance.Apply(dialog); renderedAlbum = ""; RefreshView(); UpdateAccentControls(); Sync(); };
        appearanceEditorRefresh = () => { updating = true; draft = Themes.Appearance; theme.SelectedValue = Themes.Current; opacity.Value = draft.ListOpacity; blur.Value = draft.BlurRadius; moduleTransparency.IsChecked = draft.ModuleTransparency; updating = false; Apply(); Sync(); };
        Apply();
        Sync();
        return new(root, () => { draft.Save(Themes.AppearancePath); Themes.Save(); L.Save(language.SelectedValue as string ?? "tr"); }, () => { Themes.Appearance = original; Themes.Apply(originalTheme); NativeAppearance.Apply(this); renderedAlbum = ""; RefreshView(); UpdateAccentControls(); }, () => AppearancePreferences.NormalizeHex(hex.Text) != null);
    }
}
