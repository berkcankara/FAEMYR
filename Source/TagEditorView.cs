using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Faemyr;

public partial class MainWindow
{
    TagOverrideStore? tagOverrides; TagHistory? tagHistory;
    TagOverrideStore TagOverrides => tagOverrides ??= new(Paths.Data);
    TagHistory TagEdits => tagHistory ??= new(Paths.Data);
    TagEditingPreferences TagPreferences => TagEditingPreferences.Load(Paths.Data);
    bool tagWorkBusy;
    // Test hook: the last editor dialog, so tests can drive it without a modal loop.
    internal Window? lastTagEditor; internal Func<Window, bool?>? showTagEditor;

    static TextBlock MutedText(string text, double size = 12, Thickness? margin = null) { var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = margin ?? new Thickness(0) }; block.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); return block; }
    List<Track> LibraryTracks(IEnumerable<Track> tracks)
    {
        var byPath = library.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return tracks.Select(t => byPath.GetValueOrDefault(t.Path)).OfType<Track>().DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }
    static string? Common(IEnumerable<string> values) { string? first = null; foreach (var value in values) { if (first == null) first = value; else if (!string.Equals(first, value, StringComparison.Ordinal)) return null; } return first ?? ""; }
    static string TagSummary(IReadOnlyList<Track> tracks, TagValues change)
    {
        string who = tracks.Count == 1 ? tracks[0].Title : Common(tracks.Select(t => t.Album)) is { Length: > 0 } album ? L.F("{0} · {1} parça", album, tracks.Count) : L.F("{0} parça", tracks.Count);
        return who + " · " + string.Join(", ", change.Names.Select(TagFieldLabel));
    }
    static string TagFieldLabel(string name) => name switch { "TITLE" => L.T("Başlık"), "ARTIST" => L.T("Sanatçı"), "ALBUMARTIST" => L.T("Albüm sanatçısı"), "ALBUM" => L.T("Albüm"), "GENRE" => L.T("Müzik türü"), "DATE" => L.T("Yıl"), "COMPOSER" => L.T("Besteci"), "TRACKNUMBER" => L.T("Parça no"), "DISCNUMBER" => L.T("Disk no"), "COVER" => L.T("Kapak"), _ => name };

    void EditTags(IEnumerable<Track> selection)
    {
        var tracks = LibraryTracks(selection);
        if (tracks.Count == 0)
            return;
        if (tagWorkBusy)
        { Status.Text = L.T("Önceki etiket işlemi sürüyor."); return; }
        bool single = tracks.Count == 1;
        int writable = tracks.Count(TagFileWriter.Supports);
        bool appOnly = TagPreferences.AppOnly;
        var dialog = new Window { Title = L.T("Etiketleri düzenle"), Owner = this, Width = 640, Height = 840, MinWidth = 520, MinHeight = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        dialog.SetResourceReference(BackgroundProperty, "Canvas");
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        AutomationProperties.SetAutomationId(dialog, "TagEditor");
        lastTagEditor = dialog;
        var root = new Grid { Margin = new Thickness(28, 24, 28, 22) };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new() { Height = height });
        dialog.Content = root;
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = dialog.Title, FontSize = 25, FontWeight = FontWeights.Bold });
        int albums = tracks.Select(t => t.AlbumKey).Distinct().Count();
        header.Children.Add(MutedText(single ? $"{tracks[0].Artist} — {tracks[0].Title}" : albums == 1 ? L.F("{0} parça · {1}", tracks.Count, tracks[0].Album) : L.F("{0} parça · {1} albüm", tracks.Count, albums), 13, new Thickness(0, 6, 0, 0)));

        // The write mode is the first thing in the editor and changes the save button.
        var mode = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 14, 16, 14), BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 0, 0, 18) };
        Grid.SetRow(mode, 1);
        root.Children.Add(mode);
        mode.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
        var modeBody = new StackPanel();
        mode.Child = modeBody;
        var badge = new TextBlock { FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };
        badge.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        modeBody.Children.Add(badge);
        var writeFiles = new CheckBox { Content = new TextBlock { Text = L.T("Müzik dosyalarına yaz"), FontSize = 15, FontWeight = FontWeights.SemiBold }, IsChecked = false, IsEnabled = !appOnly && writable > 0 };
        AutomationProperties.SetAutomationId(writeFiles, "TagWriteFiles");
        AutomationProperties.SetName(writeFiles, L.T("Müzik dosyalarına yaz"));
        modeBody.Children.Add(writeFiles);
        var explain = MutedText("", 12.5, new Thickness(0, 8, 0, 0));
        modeBody.Children.Add(explain);
        var note = MutedText("", 12, new Thickness(0, 8, 0, 0));
        modeBody.Children.Add(note);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        var form = new Grid { Margin = new Thickness(0, 0, 10, 0) };
        form.ColumnDefinitions.Add(new() { Width = new GridLength(150) });
        form.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        scroll.Content = form;
        var current = tracks.Select(TagFields.Current).ToList();
        var inputs = new List<(string Name, TextBox Box, string? Initial, Func<bool> Edited)>();
        void AddField(string name, Func<TagValues, string> value, int maxLength = 500)
        {
            int row = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var label = new TextBlock { Text = TagFieldLabel(name), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 11, 12, 0) };
            Grid.SetRow(label, row);
            form.Children.Add(label);
            string? initial = Common(current.Select(value));
            var box = new TextBox { Text = initial ?? "", MaxLength = maxLength, Margin = new Thickness(0, 0, 0, 4) };
            AutomationProperties.SetName(box, TagFieldLabel(name));
            AutomationProperties.SetAutomationId(box, "Tag" + name);
            var cell = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            cell.Children.Add(box);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, 1);
            form.Children.Add(cell);
            bool typed = false;
            box.TextChanged += (_, _) => typed = true;
            if (initial == null)
                cell.Children.Add(MutedText(L.T("Seçili parçalarda farklı değerler var; yazarsan hepsi değişir, boş bırakırsan dokunulmaz."), 11.5));
            inputs.Add((name, box, initial, () => initial == null ? typed : box.Text.Trim() != initial));
        }
        if (single)
            AddField("TITLE", v => v.Title ?? "");
        AddField("ARTIST", v => v.Artist ?? "");
        AddField("ALBUMARTIST", v => v.AlbumArtist ?? "");
        AddField("ALBUM", v => v.Album ?? "");
        AddField("GENRE", v => v.Genre ?? "");
        AddField("DATE", v => v.Year ?? "", 4);
        AddField("COMPOSER", v => v.Composer ?? "");
        if (single)
            AddField("TRACKNUMBER", v => v.Number is > 0 ? v.Number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "", 4);
        AddField("DISCNUMBER", v => v.Disc is > 0 ? v.Disc.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "", 3);
        // Cover
        int coverRow = form.RowDefinitions.Count;
        form.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var coverLabel = new TextBlock { Text = TagFieldLabel("COVER"), Margin = new Thickness(0, 11, 12, 0) };
        Grid.SetRow(coverLabel, coverRow);
        form.Children.Add(coverLabel);
        var coverCell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        Grid.SetRow(coverCell, coverRow);
        Grid.SetColumn(coverCell, 1);
        form.Children.Add(coverCell);
        var preview = new Border { Width = 92, Height = 92, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 14, 0) };
        preview.SetResourceReference(Border.BackgroundProperty, "Surface");
        coverCell.Children.Add(preview);
        string? chosenCover = null;
        string? existingCover = tracks.Select(t => t.Cover).FirstOrDefault(File.Exists);
        void ShowCover(string? path)
        { var image = CoverImage(path, 240); preview.Child = image == null ? new TextBlock { Text = "♫", FontSize = 34, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray } : new Image { Source = image, Stretch = Stretch.UniformToFill }; }
        ShowCover(existingCover);
        var coverButtons = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        coverCell.Children.Add(coverButtons);
        var pick = new Button { Content = L.T("Kapak seç…"), Height = 38, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetAutomationId(pick, "TagPickCover");
        coverButtons.Children.Add(pick);
        var keep = new Button { Content = L.T("Kapağı değiştirme"), Height = 38, Visibility = Visibility.Collapsed };
        coverButtons.Children.Add(keep);
        pick.Click += (_, _) => { var file = new OpenFileDialog { Title = L.T("Kapak görseli seç"), Filter = L.T("Görseller|*.jpg;*.jpeg;*.png") }; if (file.ShowDialog(dialog) != true) return; chosenCover = file.FileName; ShowCover(chosenCover); keep.Visibility = Visibility.Visible; };
        keep.Click += (_, _) => { chosenCover = null; ShowCover(existingCover); keep.Visibility = Visibility.Collapsed; };

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), FontSize = 12.5 };
        Grid.SetRow(status, 3);
        root.Children.Add(status);
        AutomationProperties.SetAutomationId(status, "TagEditorStatus");
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);
        var reset = new Button { Content = L.T("Faemyr değişikliklerini sıfırla"), Height = 40, Visibility = Visible(tracks.Any(t => TagOverrides.Has(t.Path))), ToolTip = L.T("Bu parçalar için yalnızca Faemyr'de yapılan etiket değişikliklerini kaldırır; değerler yeniden dosyadan okunur.") };
        AutomationProperties.SetAutomationId(reset, "TagResetApp");
        DockPanel.SetDock(reset, Dock.Left);
        footer.Children.Add(reset);
        var save = new Button { IsDefault = true, Height = 40, Margin = new Thickness(0) };
        save.SetResourceReference(Control.BackgroundProperty, "Accent");
        save.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        AutomationProperties.SetAutomationId(save, "TagSave");
        DockPanel.SetDock(save, Dock.Right);
        footer.Children.Add(save);
        var cancel = new Button { Content = L.T("Vazgeç"), IsCancel = true, Height = 40 };
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);

        void UpdateMode()
        {
            bool files = writeFiles.IsChecked == true;
            badge.Text = files ? L.T("DOSYALARA YAZILACAK") : L.T("YALNIZCA FAEMYR'DE");
            explain.Text = files ? L.T("Değişiklikler müzik dosyalarının içine yazılır ve başka uygulamalarda da görünür. Yazmadan önce her dosyanın özgün etiketleri yedeklenir ve ses verisinin değişmediği denetlenir; Ayarlar → Müzik arşivi → Etiket geçmişi'nden geri alabilirsin.")
             : L.T("Değişiklikler yalnızca Faemyr'in arşivinde tutulur. Müzik dosyalarına dokunulmaz; bu değişiklikler başka uygulamalarda görünmez ve istediğin zaman sıfırlanabilir.");
            note.Text = appOnly ? L.T("Ayarlarda “Etiketleri yalnızca Faemyr'de değiştir” açık. Dosyalara yazmak için Ayarlar → Müzik arşivi bölümünden kapatabilirsin.")
             : writable == 0 ? L.T("Bu parçalar dosyaya yazılamaz (CUE parçası ya da FLAC, MP3, M4A, WavPack dışında bir biçim); değişiklikler yalnızca Faemyr'de tutulur.")
             : files && writable < tracks.Count ? L.F("Seçimdeki {0} parça dosyaya yazılamaz (CUE parçası ya da desteklenmeyen biçim); bu parçalar atlanır.", tracks.Count - writable) : "";
            note.Visibility = Visible(note.Text.Length > 0);
            mode.SetResourceReference(Border.BorderBrushProperty, files ? "Accent" : "Muted");
            save.Content = files ? L.T("Dosyalara yaz") : L.T("Faemyr'de kaydet");
        }
        writeFiles.Checked += (_, _) => UpdateMode();
        writeFiles.Unchecked += (_, _) => UpdateMode();
        UpdateMode();
        void Busy(bool value)
        { tagWorkBusy = value; save.IsEnabled = reset.IsEnabled = pick.IsEnabled = keep.IsEnabled = !value; writeFiles.IsEnabled = !value && !appOnly && writable > 0; foreach (var input in inputs) input.Box.IsReadOnly = value; }
        void Report(string text, bool error)
        { status.Text = text; status.SetResourceReference(TextBlock.ForegroundProperty, error ? "Accent" : "Muted"); }

        save.Click += async (_, _) =>
        {
            if (tagWorkBusy)
                return;
            var change = new TagValues();
            foreach (var (name, box, _, edited) in inputs)
            {
                if (!edited())
                    continue;
                string text = box.Text.Trim();
                switch (name)
                {
                    case "TITLE" or "ARTIST" or "ALBUMARTIST" or "ALBUM" when text.Length == 0:
                        Report(L.T("Başlık, sanatçı, albüm sanatçısı ve albüm boş bırakılamaz."), true);
                        box.Focus();
                        return;
                    case "TITLE":
                        change.Title = text;
                        break;
                    case "ARTIST":
                        change.Artist = text;
                        break;
                    case "ALBUMARTIST":
                        change.AlbumArtist = text;
                        break;
                    case "ALBUM":
                        change.Album = text;
                        break;
                    case "GENRE":
                        change.Genre = text;
                        break;
                    case "COMPOSER":
                        change.Composer = text;
                        break;
                    case "DATE":
                        if (!TagValues.ValidYear(text))
                        { Report(L.T("Yıl dört haneli olmalı (örneğin 1997) ya da boş bırakılmalı."), true); box.Focus(); return; }
                        change.Year = text;
                        break;
                    case "TRACKNUMBER" or "DISCNUMBER":
                        uint number = 0;
                        if (text.Length > 0 && (!uint.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number) || number > 9999))
                        { Report(L.T("Parça ve disk numarası 0–9999 arasında bir sayı olmalı."), true); box.Focus(); return; }
                        if (name == "TRACKNUMBER")
                            change.Number = number;
                        else
                            change.Disc = number;
                        break;
                }
            }
            if (chosenCover != null)
                change.Cover = chosenCover;
            if (change.IsEmpty)
            { Report(L.T("Değiştirilen bir alan yok."), false); return; }
            Busy(true);
            try
            {
                var (message, ok) = writeFiles.IsChecked == true ? await WriteTagsToFiles(tracks, change, text => Report(text, false)) : SaveAppTags(tracks, change);
                Report(message, !ok);
                Status.Text = message;
                if (ok && dialog.IsVisible)
                    dialog.DialogResult = true;
            }
            finally { Busy(false); }
        };
        reset.Click += async (_, _) =>
        {
            if (tagWorkBusy)
                return;
            Busy(true);
            try
            { var (message, ok) = await ResetAppTags(tracks.Select(t => t.Path)); Report(message, !ok); Status.Text = message; if (ok && dialog.IsVisible) dialog.DialogResult = true; }
            finally { Busy(false); }
        };
        dialog.Loaded += (_, _) => inputs.FirstOrDefault().Box?.Focus();
        if (showTagEditor != null)
            showTagEditor(dialog);
        else
            dialog.ShowDialog();
    }

    // App-only edit: values go to data/tag-overrides.json; files are untouched.
    (string Message, bool Ok) SaveAppTags(List<Track> tracks, TagValues change)
    {
        try
        {
            if (change.Cover is { } image)
            { change = change.Copy(); change.Cover = TagOverrides.ImportCover(image); }
            var before = tracks.ToDictionary(t => t.Path, t => TagOverrides.Get(t.Path), StringComparer.OrdinalIgnoreCase);
            var next = tracks.ToDictionary(t => t.Path, t => (TagValues?)(TagOverrides.Get(t.Path) ?? new()).Merge(change), StringComparer.OrdinalIgnoreCase);
            var entry = new TagHistoryEntry { Files = false, Summary = TagSummary(tracks, change), Items = tracks.Select(t => new TagHistoryItem { Path = t.Path, Before = before[t.Path] }).ToList() };
            TagEdits.Add(entry);
            try
            { TagOverrides.Set(next); }
            catch { TagEdits.Entries.Remove(entry); TagEdits.Save(); throw; }
            ApplyTagOverridesInPlace(tracks);
            return (tracks.Count == 1 ? L.T("Etiketler yalnızca Faemyr'de değiştirildi; müzik dosyası aynı kaldı.") : L.F("{0} parçanın etiketleri yalnızca Faemyr'de değiştirildi; müzik dosyaları aynı kaldı.", tracks.Count), true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return (L.T("Etiketler kaydedilemedi: ") + ex.Message, false); }
    }
    // Adds app-only values to the loaded tracks without reading the files again.
    void ApplyTagOverridesInPlace(IEnumerable<Track> edited)
    {
        var paths = edited.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = library.Concat(queue).Concat(now == null ? [] : new[] { now }).Distinct().Where(t => paths.Contains(t.Path)).ToList();
        var oldKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var affected = new HashSet<(string, string)>();
        foreach (var t in targets)
        { oldKeys.TryAdd(t.Path, t.AlbumKey); affected.Add((t.AlbumArtist, t.Album)); TagOverrides.Apply(t); affected.Add((t.AlbumArtist, t.Album)); }
        var inLibrary = library.Where(t => paths.Contains(t.Path)).ToList();
        var regrouped = AlbumGrouping.Apply(library.Where(t => affected.Contains((t.AlbumArtist, t.Album))));
        try
        { store.SaveMany(inLibrary.Concat(regrouped).Distinct()); }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException) { Status.Text = L.T("Arşiv kaydedilemedi: ") + ex.Message; }
        foreach (var t in queue.Concat(now == null ? [] : new[] { now }).Where(t => paths.Contains(t.Path)))
            if (library.FirstOrDefault(x => x.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase)) is { } row && !ReferenceEquals(row, t))
            { t.AlbumEditionKey = row.AlbumEditionKey; t.EditionLabel = row.EditionLabel; }
        FinishTagChange(oldKeys);
    }
    void FinishTagChange(IReadOnlyDictionary<string, string> oldKeys)
    {
        // Album favorites and the open album follow a renamed album.
        var moves = oldKeys.Select(pair => (Old: pair.Value, New: library.FirstOrDefault(t => t.Path.Equals(pair.Key, StringComparison.OrdinalIgnoreCase))?.AlbumKey)).Where(m => m.New != null && m.New != m.Old).Distinct().ToList();
        foreach (var group in moves.GroupBy(m => m.Old))
        {
            string target = group.GroupBy(m => m.New!).OrderByDescending(g => g.Count()).First().Key;
            if (favorites.IsAlbumFavorite(group.Key))
            { bool left = library.Any(t => t.AlbumKey == group.Key); SaveFavoriteAction(() => { favorites.SetAlbumFavorite(target, true); if (!left) favorites.SetAlbumFavorite(group.Key, false); }); }
            if (view == "album" && albumKey == group.Key && !library.Any(t => t.AlbumKey == group.Key))
                albumKey = target;
        }
        renderedAlbum = "";
        RefreshView();
        SyncPlaybackVisuals(true);
        if (inspectedTrack != null && (oldKeys.ContainsKey(inspectedTrack.Path)))
            ShowTrackDetails(library.FirstOrDefault(t => t.Path.Equals(inspectedTrack.Path, StringComparison.OrdinalIgnoreCase)) ?? inspectedTrack);
        UpdateNextTrack();
    }
    static void CopyTags(Track from, Track to)
    {
        to.Title = from.Title;
        to.Artist = from.Artist;
        to.AlbumArtist = from.AlbumArtist;
        to.Album = from.Album;
        to.Number = from.Number;
        to.Disc = from.Disc;
        to.Cover = from.Cover;
        to.Fields = from.Fields;
        to.AlbumEditionKey = from.AlbumEditionKey;
        to.EditionLabel = from.EditionLabel;
        to.Modified = from.Modified;
        to.SourceModified = from.SourceModified;
        to.FileSize = from.FileSize;
        to.FileSignature = from.FileSignature;
    }
    // Reads tracks from their files again (after a file write, undo or reset).
    async Task ReloadTracks(IEnumerable<string> paths)
    {
        var set = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var known = library.Where(t => set.Contains(t.Path) || set.Contains(t.AudioPath)).ToList();
        var oldKeys = known.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().AlbumKey, StringComparer.OrdinalIgnoreCase);
        var inputs = known.Select(t => t.IsCue ? t.CueSheetPath : t.Path).Concat(set.Where(p => !known.Any(t => t.Path.Equals(p, StringComparison.OrdinalIgnoreCase)))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string input in inputs)
        {
            if (!File.Exists(input))
                continue;
            try
            {
                var read = await Task.Run(() => ReadLibraryFile(input, CancellationToken.None));
                if (closed)
                    return;
                ApplyImportedTracks(input, read);
                foreach (var fresh in read)
                    foreach (var stale in queue.Concat(now == null ? [] : new[] { now }).Where(t => t.Path.Equals(fresh.Path, StringComparison.OrdinalIgnoreCase) && !ReferenceEquals(t, fresh)))
                        CopyTags(fresh, stale);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { Status.Text = L.T("Dosya yeniden okunamadı: ") + ex.Message; }
        }
        FinishTagChange(oldKeys);
    }
    async Task<(string Message, bool Ok)> WriteTagsToFiles(List<Track> tracks, TagValues change, Action<string> progress)
    {
        if (TagPreferences.AppOnly)
            return (L.T("Ayarlarda “Etiketleri yalnızca Faemyr'de değiştir” açık; dosyalara yazılmadı."), false);
        var notes = new List<string>();
        var writable = tracks.Where(TagFileWriter.Supports).ToList();
        if (writable.Count < tracks.Count)
            notes.Add(L.F("{0} parça dosyaya yazılamadığı için atlandı (CUE parçası ya da desteklenmeyen biçim).", tracks.Count - writable.Count));
        bool busyPlayer = audio.IsPlaying || audio.IsPaused;
        if (busyPlayer && now != null && writable.RemoveAll(t => t.Path.Equals(now.AudioPath, StringComparison.OrdinalIgnoreCase)) > 0)
            notes.Add(L.T("Çalan parça atlandı; durdurup yeniden dene."));
        if (writable.Count == 0)
            return (string.Join(" ", notes.DefaultIfEmpty(L.T("Dosyaya yazılabilecek parça yok."))), false);
        var entry = new TagHistoryEntry { Files = true, Summary = TagSummary(writable, change) };
        string folder = TagEdits.BackupFolder(entry);
        var written = new List<TagHistoryItem>();
        var failed = new List<string>();
        for (int i = 0; i < writable.Count; i++)
        {
            string path = writable[i].Path;
            progress(L.F("Yazılıyor {0}/{1}: {2}", i + 1, writable.Count, Path.GetFileName(path)));
            var outcome = await TagFileWriter.Write(path, change, folder, i, CancellationToken.None);
            if (outcome.Written && outcome.Item != null)
            { outcome.Item.Before = TagOverrides.Get(path); written.Add(outcome.Item); }
            else
                failed.Add($"{Path.GetFileName(path)}: {outcome.Message}");
        }
        if (written.Count == 0)
        { try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } }
        else
        {
            entry.Items = written;
            try
            {
                TagEdits.Add(entry);
                // A value now in the file must not stay hidden behind an older app-only value.
                var cleared = written.Where(item => item.Before != null).ToDictionary(item => item.Path, item => (TagValues?)item.Before!.Without(change), StringComparer.OrdinalIgnoreCase);
                if (cleared.Count > 0)
                    TagOverrides.Set(cleared);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { notes.Add(L.T("Etiket geçmişi kaydedilemedi: ") + ex.Message); }
            await ReloadTracks(written.Select(item => item.Path));
        }
        string message = written.Count > 0 ? L.F("{0} dosyaya yazıldı. Ses verisi değişmedi; özgün etiketler yedeklendi.", written.Count) : L.T("Hiçbir dosyaya yazılmadı.");
        if (failed.Count > 0)
            message += "\n" + L.F("{0} dosyaya yazılamadı:", failed.Count) + "\n" + string.Join("\n", failed.Take(6)) + (failed.Count > 6 ? "\n…" : "");
        if (notes.Count > 0)
            message += "\n" + string.Join("\n", notes);
        return (message, failed.Count == 0 && written.Count > 0);
    }
    async Task<(string Message, bool Ok)> ResetAppTags(IEnumerable<string> selection)
    {
        var paths = selection.Where(TagOverrides.Has).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0)
            return (L.T("Bu parçalarda Faemyr'e özel etiket değişikliği yok."), true);
        try
        {
            var entry = new TagHistoryEntry { Files = false, Summary = L.F("Faemyr değişiklikleri sıfırlandı · {0} parça", paths.Count), Items = paths.Select(p => new TagHistoryItem { Path = p, Before = TagOverrides.Get(p) }).ToList() };
            TagEdits.Add(entry);
            try
            { TagOverrides.Set(paths.ToDictionary(p => p, _ => (TagValues?)null, StringComparer.OrdinalIgnoreCase)); }
            catch { TagEdits.Entries.Remove(entry); TagEdits.Save(); throw; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return (L.T("Sıfırlanamadı: ") + ex.Message, false); }
        await ReloadTracks(paths);
        return (L.F("{0} parçanın Faemyr'e özel etiketleri kaldırıldı; değerler dosyadan yeniden okundu.", paths.Count), true);
    }
    async Task<(string Message, bool Ok)> UndoTagEntry(TagHistoryEntry entry)
    {
        if (TagEdits.UndoBlocker(entry) is { } reason)
            return (reason, false);
        var restored = new List<TagHistoryItem>();
        var failed = new List<string>();
        if (entry.Files)
        {
            string folder = TagEdits.BackupFolder(entry);
            bool busyPlayer = audio.IsPlaying || audio.IsPaused;
            foreach (var item in entry.Items)
            {
                if (busyPlayer && now != null && now.AudioPath.Equals(item.Path, StringComparison.OrdinalIgnoreCase))
                { failed.Add(Path.GetFileName(item.Path) + ": " + L.T("Çalan parça atlandı; durdurup yeniden dene.")); continue; }
                if (await TagFileWriter.Restore(item, folder, CancellationToken.None) is { } error)
                    failed.Add(Path.GetFileName(item.Path) + ": " + error);
                else
                    restored.Add(item);
            }
        }
        else
            restored.AddRange(entry.Items);
        try
        {
            if (restored.Count > 0)
                TagOverrides.Set(restored.ToDictionary(item => item.Path, item => item.Before, StringComparer.OrdinalIgnoreCase));
            entry.Items.RemoveAll(restored.Contains);
            if (entry.Items.Count == 0)
            { entry.Undone = true; entry.Items = restored; TagEdits.RemoveBackup(entry); entry.BackupRemoved = false; }
            TagEdits.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { failed.Add(ex.Message); }
        if (restored.Count > 0)
            await ReloadTracks(restored.Select(item => item.Path));
        string message = restored.Count > 0 ? L.F("{0} parçadaki değişiklik geri alındı.", restored.Count) : L.T("Hiçbir şey geri alınmadı.");
        if (failed.Count > 0)
            message += "\n" + string.Join("\n", failed.Take(6));
        return (message, failed.Count == 0);
    }

    internal Window? lastTagHistory;
    void ShowTagHistory(Window? owner = null)
    {
        var window = new Window { Title = L.T("Etiket geçmişi"), Owner = owner ?? settingsWindow ?? this, Width = 720, Height = 620, MinWidth = 520, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        window.SetResourceReference(BackgroundProperty, "Canvas");
        window.SetResourceReference(ForegroundProperty, "Ink");
        AutomationProperties.SetAutomationId(window, "TagHistory");
        lastTagHistory = window;
        var root = new Grid { Margin = new Thickness(26, 22, 26, 20) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new() { Height = height });
        window.Content = root;
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        root.Children.Add(head);
        head.Children.Add(new TextBlock { Text = window.Title, FontSize = 24, FontWeight = FontWeights.Bold });
        head.Children.Add(MutedText(L.T("Son etiket değişiklikleri. Yalnızca Faemyr'de yapılanlar her zaman, dosyalara yazılanlar yedekleri durdukça geri alınabilir. Bir parçada daha yeni bir değişiklik varsa önce o geri alınır."), 12.5, new Thickness(0, 6, 0, 0)));
        var list = new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        Grid.SetRow(list, 1);
        root.Children.Add(list);
        AutomationProperties.SetAutomationId(list, "TagHistoryList");
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Grid.SetRow(status, 2);
        root.Children.Add(status);
        AutomationProperties.SetAutomationId(status, "TagHistoryStatus");
        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);
        var resetAll = new Button { Content = L.T("Tüm Faemyr değişikliklerini sıfırla…"), Height = 40 };
        DockPanel.SetDock(resetAll, Dock.Left);
        footer.Children.Add(resetAll);
        AutomationProperties.SetAutomationId(resetAll, "TagResetAll");
        var close = new Button { Content = L.T("Kapat"), IsCancel = true, Height = 40, Margin = new Thickness(0) };
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        var undo = new Button { Content = L.T("Seçileni geri al"), Height = 40 };
        undo.SetResourceReference(Control.BackgroundProperty, "Accent");
        undo.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        DockPanel.SetDock(undo, Dock.Right);
        footer.Children.Add(undo);
        AutomationProperties.SetAutomationId(undo, "TagUndo");
        void Fill()
        {
            list.Items.Clear();
            foreach (var entry in Enumerable.Reverse(TagEdits.Entries))
            {
                var row = new StackPanel { Margin = new Thickness(4, 6, 4, 6), Tag = entry };
                row.Children.Add(new TextBlock { Text = entry.Summary, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                string state = entry.Undone ? L.T("Geri alındı") : entry.Files && entry.BackupRemoved ? L.T("Yedek silindi · geri alınamaz") : L.T("Geri alınabilir");
                row.Children.Add(MutedText($"{entry.Time.LocalDateTime:g} · " + (entry.Files ? L.T("Dosyalara yazıldı") : L.T("Yalnızca Faemyr'de")) + " · " + state, 12, new Thickness(0, 3, 0, 0)));
                list.Items.Add(new ListBoxItem { Content = row, Tag = entry });
            }
            if (list.Items.Count == 0)
                status.Text = L.T("Henüz etiket değişikliği yok.");
            resetAll.IsEnabled = TagOverrides.Count > 0;
            resetAll.ToolTip = L.F("{0} parçada Faemyr'e özel etiket var.", TagOverrides.Count);
        }
        undo.Click += async (_, _) =>
        {
            if (tagWorkBusy)
                return;
            if ((list.SelectedItem as ListBoxItem)?.Tag is not TagHistoryEntry entry)
            { status.Text = L.T("Önce listeden bir değişiklik seç."); return; }
            tagWorkBusy = true;
            undo.IsEnabled = resetAll.IsEnabled = false;
            status.Text = L.T("Geri alınıyor…");
            try
            { var (message, _) = await UndoTagEntry(entry); Fill(); status.Text = message; Status.Text = message; }
            finally { tagWorkBusy = false; undo.IsEnabled = true; resetAll.IsEnabled = TagOverrides.Count > 0; }
        };
        resetAll.Click += async (_, _) =>
        {
            if (tagWorkBusy || TagOverrides.Count == 0)
                return;
            if (showTagEditor == null && MessageBox.Show(window, L.F("{0} parçadaki Faemyr'e özel etiket değişiklikleri kaldırılsın mı? Değerler yeniden müzik dosyalarından okunur. Bu işlem Etiket geçmişi'nden geri alınabilir.", TagOverrides.Count), L.T("Faemyr değişikliklerini sıfırla"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            tagWorkBusy = true;
            undo.IsEnabled = resetAll.IsEnabled = false;
            status.Text = L.T("Sıfırlanıyor…");
            try
            { var (message, _) = await ResetAppTags(TagOverrides.Paths.ToList()); Fill(); status.Text = message; Status.Text = message; }
            finally { tagWorkBusy = false; undo.IsEnabled = true; resetAll.IsEnabled = TagOverrides.Count > 0; }
        };
        Fill();
        if (showTagEditor != null)
            showTagEditor(window);
        else
            window.ShowDialog();
    }
}
