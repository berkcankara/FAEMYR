using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Faemyr;

public partial class MainWindow
{
    EqualizerPreferences equalizerPreferences = new();
    string EqualizerSettingsPath => System.IO.Path.Combine(Paths.Data, "equalizer.json");
    void LoadEqualizer() { equalizerPreferences = EqualizerPreferences.Load(EqualizerSettingsPath); audio.Equalizer.Profile = equalizerPreferences.Profile(); }
    // Applies a profile to the running stream and refreshes the signal path.
    void ApplyEqualizerLive(EqualizerProfile profile)
    {
        try
        { if (audio.ApplyEqualizer(profile)) SyncPlaybackVisuals(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Runtime.InteropServices.COMException) { Status.Text = L.T("Ekolayzır uygulanamadı: ") + ex.Message; }
        if (now != null && (audio.IsPlaying || audio.IsPaused))
            SetSignal(audio.Signal + (now.WavPackMode.Length > 0 ? "\nWavPack: " + now.WavPackMode : ""));
    }
    static string EqualizerNumber(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
    static bool TryEqualizerNumber(string text, out double value) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value) || double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    static string[] EqualizerTypeNames => [L.T("Tepe"), L.T("Alçak raf"), L.T("Yüksek raf"), L.T("Alçak geçiren"), L.T("Yüksek geçiren")];
    sealed record EqualizerRow(Grid View, CheckBox On, ComboBox Type, TextBox Frequency, TextBox Gain, TextBox Q);
    SettingsSection BuildEqualizerSettings(Window owner)
    {
        var draft = equalizerPreferences.Copy();
        var stack = new StackPanel();
        var main = new SettingsGroup("equalizer", L.T("Parametrik ekolayzır"), key: "eq");
        var cross = new SettingsGroup("equalizer", L.T("Kulaklık crossfeed'i"), key: "crossfeed");
        stack.Children.Add(main);
        stack.Children.Add(cross);
        Button Action(string text) => new Button { Content = text };
        bool loading = false;
        var apply = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        var enabled = SettingsKit.Switch(draft.Enabled);
        main.Row(L.T("Ekolayzırı etkinleştir"), L.T("Açıkken ses örnekleri değişir ve çıkış bit-perfect değildir. Değişiklikler hemen duyulur."), enabled, L.T("Ekolayzır ses örneklerini değiştirir; açıkken çıkış bit-perfect değildir. Kapalıyken ya da tüm bantlar düzken ses hiç işlenmez. Kırpılmayı önlemek için ön kazanç gerektiği kadar otomatik düşürülür; sıkıştırma veya limiter uygulanmaz. DSD/DoP çıkışında uygulanmaz.") + "\n\n" + L.T("Değişiklikler çalarken hemen duyulur. Ekolayzırı açıp kapatmak çalmayı kaldığı yerden yeniden başlatır. Vazgeç önceki ayara döner."));
        var presets = SettingsKit.Choice();
        presets.Margin = new Thickness(0, 0, 8, 8);
        System.Windows.Automation.AutomationProperties.SetName(presets, L.T("Ön ayar"));
        var import = Action(L.T("AutoEQ / Equalizer APO dosyası içe aktar…"));
        var delete = Action(L.T("Ön ayarı sil"));
        var presetRow = SettingsKit.Buttons(import, delete);
        presetRow.Children.Insert(0, presets);
        var presetName = new TextBox { MinWidth = 220, Margin = new Thickness(0, 0, 8, 8), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = L.T("Ön ayar adı") };
        System.Windows.Automation.AutomationProperties.SetName(presetName, L.T("Ön ayar adı"));
        var savePreset = Action(L.T("Ön ayarı kaydet"));
        var saveRow = SettingsKit.Buttons(savePreset);
        saveRow.Children.Insert(0, presetName);
        saveRow.Margin = new Thickness(0, 8, 0, -8);
        main.Row(L.T("Ön ayar"), L.T("Kayıtlı bir eğriyi seç, AutoEQ dosyası içe aktar ya da şu anki eğriyi adlandırıp sakla."), SettingsKit.Stack(presetRow, saveRow), below: true);
        var preamp = new TextBox { Text = EqualizerNumber(draft.PreampDb), Width = 110, TextAlignment = TextAlignment.Right };
        System.Windows.Automation.AutomationProperties.SetName(preamp, L.T("Ön kazanç (dB)"));
        main.Row(L.T("Ön kazanç (dB)"), L.T("−30 ile 0 arasında; kırpılmayı önlemek için gerektiğinde otomatik düşürülür."), preamp);
        var curve = new System.Windows.Shapes.Path { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        curve.SetResourceReference(Shape.StrokeProperty, "Accent");
        var axis = new Line { StrokeThickness = 1, StrokeDashArray = [4, 4] };
        axis.SetResourceReference(Shape.StrokeProperty, "Line");
        var canvas = new Canvas { Height = 150, ClipToBounds = true, Children = { axis, curve } };
        var curveBox = new Border { Child = canvas, Padding = new Thickness(10) };
        curveBox.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
        curveBox.SetResourceReference(Border.CornerRadiusProperty, "UiCardRadius");
        var curveRow = main.Row(L.T("Tepki eğrisi · 48 kHz"), "", curveBox, below: true);
        var summary = SettingsKit.Note();
        summary.Margin = new Thickness(0, 3, 0, 0);
        curveRow.AddStatus(summary);
        var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        var rows = new StackPanel();
        void Columns(Grid grid)
        { foreach (var width in new[] { 36.0, 150, 110, 100, 80, 40 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) }); }
        Columns(header);
        string[] titles = ["", L.T("Tür"), L.T("Frekans (Hz)"), L.T("Kazanç (dB)"), "Q", ""];
        for (int i = 0; i < titles.Length; i++)
        { var t = new TextBlock { Text = titles[i], FontSize = 12 }; t.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); Grid.SetColumn(t, i); header.Children.Add(t); }
        var add = Action(L.T("Bant ekle"));
        var reset = Action(L.T("Düzle"));
        var actions = SettingsKit.Buttons(add, reset);
        actions.Margin = new Thickness(0, 6, 0, -8);
        var validation = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
        validation.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        main.Row(L.T("Bantlar"), L.T("En fazla 10 bant; her bant için tür, frekans, kazanç ve Q."), SettingsKit.Stack(header, rows, actions, validation), below: true);
        var crossfeed = SettingsKit.Choice();
        crossfeed.ItemsSource = new[] { L.T("Kapalı · özgün örnekler"), L.T("Hafif · 700 Hz, 4,5 dB"), L.T("Chu Moy · 700 Hz, 6 dB"), L.T("Jan Meier · 650 Hz, 9,5 dB") };
        crossfeed.SelectedIndex = (int)draft.Crossfeed;
        System.Windows.Automation.AutomationProperties.SetName(crossfeed, L.T("Kulaklık crossfeed'i"));
        cross.Row(L.T("Kulaklık crossfeed'i"), L.T("Kulaklıkta stereo sesi hoparlör dinlemeye yaklaştırır; açıkken bit-perfect değildir."), crossfeed, L.T("Kulaklıkta stereo sesi hoparlör dinlemeye yaklaştırır: her kulağa diğer kanalın alçak frekansları az miktarda karıştırılır. Ekolayzırdan bağımsız açılır ve aynı aşamada, ondan sonra çalışır. Yalnızca stereo kaynaklarda uygulanır; açıkken çıkış bit-perfect değildir. Mono seviye korunur ve hiçbir frekans yükseltilmez. DSD/DoP çıkışında uygulanmaz."));
        var bandRows = new List<EqualizerRow>();
        void Changed()
        { if (loading) return; apply.Stop(); apply.Start(); }
        void AddRow(EqualizerBand band)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            Columns(grid);
            var on = new CheckBox { IsChecked = band.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T("Bandı etkinleştir") };
            var type = new ComboBox { ItemsSource = EqualizerTypeNames, SelectedIndex = (int)band.Type, Margin = new Thickness(0, 0, 8, 0) };
            TextBox Field(double value, string name)
            { var box = new TextBox { Text = EqualizerNumber(value), Margin = new Thickness(0, 0, 8, 0) }; System.Windows.Automation.AutomationProperties.SetName(box, name); box.TextChanged += (_, _) => Changed(); return box; }
            var frequency = Field(band.Frequency, L.T("Frekans (Hz)"));
            var gain = Field(band.GainDb, L.T("Kazanç (dB)"));
            var q = Field(band.Q, "Q");
            var remove = new Button { Content = "×", Padding = new Thickness(0), Margin = new Thickness(0), ToolTip = L.T("Bandı sil") };
            System.Windows.Automation.AutomationProperties.SetName(remove, L.T("Bandı sil"));
            int column = 0;
            foreach (UIElement element in new UIElement[] { on, type, frequency, gain, q, remove })
            { Grid.SetColumn(element, column++); grid.Children.Add(element); }
            var row = new EqualizerRow(grid, on, type, frequency, gain, q);
            bandRows.Add(row);
            rows.Children.Add(grid);
            on.Checked += (_, _) => Changed();
            on.Unchecked += (_, _) => Changed();
            type.SelectionChanged += (_, _) => Changed();
            remove.Click += (_, _) => { bandRows.Remove(row); rows.Children.Remove(grid); add.IsEnabled = bandRows.Count < EqualizerPreferences.MaxBands; Changed(); };
        }
        void LoadBands()
        {
            loading = true;
            try
            { rows.Children.Clear(); bandRows.Clear(); foreach (var band in draft.Bands) AddRow(band); preamp.Text = EqualizerNumber(draft.PreampDb); enabled.IsChecked = draft.Enabled; add.IsEnabled = bandRows.Count < EqualizerPreferences.MaxBands; }
            finally { loading = false; }
        }
        void LoadPresets()
        {
            loading = true;
            try
            { var names = new List<string> { L.T("Düz") }; names.AddRange(draft.Presets.Select(p => p.Name)); presets.ItemsSource = names; presets.SelectedItem = draft.PresetName.Length > 0 && names.Contains(draft.PresetName) ? draft.PresetName : null; delete.IsEnabled = presets.SelectedIndex > 0; }
            finally { loading = false; }
        }
        // Reads every field. On success the draft holds exactly what is shown.
        bool Read(out string error)
        {
            error = "";
            var bands = new List<EqualizerBand>();
            if (!TryEqualizerNumber(preamp.Text, out double pre) || pre is < EqualizerPreferences.MinPreamp or > 0)
            { error = L.T("Ön kazancı −30 ile 0 dB arasında gir."); return false; }
            for (int i = 0; i < bandRows.Count; i++)
            {
                var r = bandRows[i];
                if (!TryEqualizerNumber(r.Frequency.Text, out double f) || !TryEqualizerNumber(r.Gain.Text, out double g) || !TryEqualizerNumber(r.Q.Text, out double q) || r.Type.SelectedIndex < 0)
                { error = L.T($"Bant {i + 1}: frekans, kazanç ve Q için sayı gir."); return false; }
                var band = new EqualizerBand((EqualizerBandType)r.Type.SelectedIndex, f, g, q, r.On.IsChecked == true);
                if (!band.Valid)
                { error = L.T($"Bant {i + 1}: frekans 10–40000 Hz, kazanç −24 ile +24 dB, Q 0,1 ile 20 arasında olmalı."); return false; }
                bands.Add(band);
            }
            draft.Enabled = enabled.IsChecked == true;
            draft.PreampDb = pre;
            draft.Bands = bands;
            draft.Crossfeed = crossfeed.SelectedIndex is > 0 and <= 3 ? (CrossfeedLevel)crossfeed.SelectedIndex : CrossfeedLevel.Off;
            return true;
        }
        void DrawCurve()
        {
            var design = EqualizerDesign.Create(new(true, draft.PreampDb, draft.Bands.ToArray()), 48000, 1);
            double width = Math.Max(1, canvas.ActualWidth), height = canvas.Height;
            var points = Enumerable.Range(0, 240).Select(i => 20 * Math.Pow(1000, i / 239.0)).Select(f => design.ResponseDb(f)).ToArray();
            double range = Math.Max(12, Math.Ceiling(points.Max(Math.Abs) / 6) * 6);
            double Y(double db) => height / 2 - db / range * (height / 2 - 4);
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            { context.BeginFigure(new Point(0, Y(points[0])), false, false); for (int i = 1; i < points.Length; i++) context.LineTo(new Point(i * width / (points.Length - 1), Y(points[i])), true, false); }
            geometry.Freeze();
            curve.Data = geometry;
            axis.X1 = 0;
            axis.X2 = width;
            axis.Y1 = axis.Y2 = Y(0);
            summary.Text = L.T($"Etkin ön kazanç {design.EffectivePreampDb:+0.0;-0.0;0.0} dB · en yüksek yükseltme {design.PeakBoostDb:0.0} dB · {design.Filters.Length} etkin bant · aralık ±{range:0} dB");
        }
        void Update()
        { if (Read(out string error)) { validation.Text = ""; DrawCurve(); ApplyEqualizerLive(draft.Profile()); } else validation.Text = error; }
        apply.Tick += (_, _) => { apply.Stop(); Update(); };
        canvas.SizeChanged += (_, _) => DrawCurve();
        enabled.Checked += (_, _) => Changed();
        enabled.Unchecked += (_, _) => Changed();
        preamp.TextChanged += (_, _) => Changed();
        crossfeed.SelectionChanged += (_, _) => Changed();
        add.Click += (_, _) => { if (bandRows.Count >= EqualizerPreferences.MaxBands) return; AddRow(new EqualizerBand(EqualizerBandType.Peak, 1000, 0, 1)); add.IsEnabled = bandRows.Count < EqualizerPreferences.MaxBands; Changed(); };
        reset.Click += (_, _) => { draft.Bands = []; draft.PreampDb = 0; draft.PresetName = ""; LoadBands(); LoadPresets(); Changed(); };
        presets.SelectionChanged += (_, _) =>
        {
            if (loading || presets.SelectedIndex < 0)
                return;
            delete.IsEnabled = presets.SelectedIndex > 0;
            if (presets.SelectedIndex == 0)
            { draft.Bands = []; draft.PreampDb = 0; draft.PresetName = ""; }
            else
            { var preset = draft.Presets[presets.SelectedIndex - 1]; draft.Bands = preset.Bands.ToList(); draft.PreampDb = preset.PreampDb; draft.PresetName = preset.Name; presetName.Text = preset.Name; }
            LoadBands();
            Changed();
        };
        void StorePreset(EqualizerPreset preset)
        { draft.Presets.RemoveAll(p => p.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase)); draft.Presets.Add(preset); draft.PresetName = preset.Name; LoadPresets(); }
        savePreset.Click += (_, _) =>
        {
            string name = presetName.Text.Trim();
            if (name.Length == 0)
            { validation.Text = L.T("Ön ayar için bir ad gir."); return; }
            if (!Read(out string error))
            { validation.Text = error; return; }
            StorePreset(new EqualizerPreset { Name = name, PreampDb = draft.PreampDb, Bands = draft.Bands.ToList() });
            validation.Text = L.T("Ön ayar kaydedildi. Kalıcı olması için Kaydet'e bas.");
        };
        delete.Click += (_, _) => { if (presets.SelectedIndex <= 0) return; draft.Presets.RemoveAt(presets.SelectedIndex - 1); draft.PresetName = ""; LoadPresets(); };
        import.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Title = L.T("AutoEQ / Equalizer APO dosyası içe aktar…"), Filter = L.T("Parametrik EQ dosyası|*.txt|Tüm dosyalar|*.*") };
            if (picker.ShowDialog(owner) != true)
                return;
            try
            {
                var info = new FileInfo(picker.FileName);
                if (info.Length > 1024 * 1024)
                    throw new InvalidDataException(L.T("Dosya bir parametrik EQ profili için fazla büyük."));
                string name = System.IO.Path.GetFileNameWithoutExtension(picker.FileName).Replace("ParametricEQ", "", StringComparison.OrdinalIgnoreCase).Trim(' ', '-', '_');
                if (name.Length == 0)
                    name = L.T("İçe aktarılan profil");
                var result = ParametricEqualizerFile.Parse(File.ReadAllText(picker.FileName), name);
                if (result.Preset.Bands.Count == 0)
                { validation.Text = L.T("Dosyada kullanılabilir filtre bulunamadı.") + (result.Warnings.Count > 0 ? "\n" + string.Join("\n", result.Warnings) : ""); return; }
                draft.Bands = result.Preset.Bands.ToList();
                draft.PreampDb = result.Preset.PreampDb;
                draft.Enabled = true;
                StorePreset(result.Preset);
                presetName.Text = result.Preset.Name;
                LoadBands();
                Update();
                validation.Text = L.T($"İçe aktarıldı: {result.Preset.Name} · {result.Preset.Bands.Count} bant.") + (result.Warnings.Count > 0 ? "\n" + string.Join("\n", result.Warnings) : "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { validation.Text = L.T("Dosya okunamadı: ") + ex.Message; }
        };
        LoadBands();
        LoadPresets();
        presetName.Text = draft.PresetName;
        bool Valid()
        { apply.Stop(); bool ok = Read(out string error); validation.Text = ok ? "" : error; return ok; }
        void Save()
        { if (!Valid()) return; draft.Save(EqualizerSettingsPath); equalizerPreferences = draft.Copy(); ApplyEqualizerLive(equalizerPreferences.Profile()); }
        void Cancel()
        { apply.Stop(); ApplyEqualizerLive(equalizerPreferences.Profile()); }
        return new(stack, Save, Cancel, Valid);
    }
}
