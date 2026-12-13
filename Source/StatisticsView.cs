using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Faemyr;

public partial class MainWindow
{
    StatsPeriod statsPeriod = new(StatsRange.AllTime); bool statsLayoutWired, updatingStatsPeriods; int statsLayout = -1;
    ListeningSummary? statsSummary;
    static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, L.T(format), args);
    static string ListeningTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1 ? Format("{0:N0} sa {1} dk", (int)time.TotalHours, time.Minutes) : Format("{0} dk", (int)Math.Round(time.TotalMinutes));
    }
    void Stats_Click(object s, RoutedEventArgs e) { view = "stats"; RefreshView(); }
    void StatsPeriod_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updatingStatsPeriods || StatsPeriodChoice.SelectedItem is not StatsPeriod period)
            return;
        statsPeriod = period;
        if (view == "stats")
        { RefreshView(); StatsScroll.ScrollToTop(); }
    }
    int StatsColumns() { double width = StatsScroll.ActualWidth > 0 ? StatsScroll.ActualWidth : MainContent.ActualWidth; return width >= 1080 ? 3 : width >= 700 ? 2 : 1; }
    void RenderStatistics()
    {
        if (!statsLayoutWired)
        { statsLayoutWired = true; StatsScroll.SizeChanged += (_, _) => { if (view == "stats" && StatsColumns() != statsLayout) RenderStatistics(); }; }
        var now = DateTimeOffset.Now;
        var log = playLog.Events;
        var periods = new List<StatsPeriod> { new(StatsRange.AllTime), new(StatsRange.Last30Days) };
        periods.AddRange(ListeningStatistics.Years(log, now).Select(y => new StatsPeriod(StatsRange.Year, y)));
        if (!periods.Contains(statsPeriod))
            statsPeriod = periods[0];
        updatingStatsPeriods = true;
        try
        { StatsPeriodChoice.ItemsSource = periods; StatsPeriodChoice.SelectedItem = statsPeriod; }
        finally { updatingStatsPeriods = false; }
        var summary = ListeningStatistics.Compute(library, listening.All, log, statsPeriod, now);
        statsSummary = summary;
        PageTitle.Text = L.T("Dinleme istatistikleri");
        SectionTitle.Text = L.T("Dinleme özeti");
        LibraryStats.Text = summary.Empty ? statsPeriod.Label : Format("{0} · {1} · {2:N0} dinleme", statsPeriod.Label, ListeningTime(summary.Seconds), summary.Plays);
        statsLayout = StatsColumns();
        StatsContent.Children.Clear();
        if (summary.Empty)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 440, Margin = new Thickness(0, 24, 0, 24) };
            empty.Children.Add(new SvgIcon { Icon = "stats", Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center }.Themed());
            empty.Children.Add(Label(L.T("Bu dönemde dinleme kaydı yok."), "UiFont22", weight: FontWeights.SemiBold, center: true, margin: new Thickness(0, 18, 0, 8)));
            empty.Children.Add(Label(L.T("Parça dinledikçe en çok dinlediğin parçalar, albümler ve sanatçılar burada görünür."), "UiFont14", "Muted", center: true));
            StatsContent.Children.Add(Card(empty));
        }
        else
        {
            var tiles = new UniformGrid { Columns = statsLayout == 3 ? 5 : statsLayout == 2 ? 3 : 2, Margin = new Thickness(0, 0, -12, 4) };
            foreach (var (label, value) in new[] { (L.T("Dinleme süresi"), ListeningTime(summary.Seconds)), (L.T("Dinleme"), summary.Plays.ToString("N0", CultureInfo.CurrentCulture)), (L.T("Farklı parça"), summary.Tracks.ToString("N0", CultureInfo.CurrentCulture)), (L.T("Albüm"), summary.Albums.ToString("N0", CultureInfo.CurrentCulture)), (L.T("Sanatçı"), summary.Artists.ToString("N0", CultureInfo.CurrentCulture)) })
            {
                var stack = new StackPanel();
                stack.Children.Add(Label(label, "UiFont12", "Muted"));
                stack.Children.Add(Label(value, "UiFont26", weight: FontWeights.SemiBold, margin: new Thickness(0, 6, 0, 0)));
                var tile = Card(stack, new Thickness(0, 0, 12, 12));
                tile.Padding = new Thickness(18, 16, 18, 16);
                AutomationProperties.SetName(tile, label + ": " + value);
                tiles.Children.Add(tile);
            }
            StatsContent.Children.Add(tiles);
            if (summary.Months is { } months)
                StatsContent.Children.Add(MonthChart(months));
            var lists = new UniformGrid { Columns = statsLayout, Margin = new Thickness(0, 0, -16, 0) };
            lists.Children.Add(TopTracksCard(summary));
            lists.Children.Add(TopAlbumsCard(summary));
            lists.Children.Add(TopArtistsCard(summary));
            StatsContent.Children.Add(lists);
        }
        StatsContent.Children.Add(Label(StatsNote(summary), "UiFont12", "Muted", margin: new Thickness(4, 4, 4, 0)));
    }
    string StatsNote(ListeningSummary summary)
    {
        string source = summary.Period.Range == StatsRange.AllTime
         ? L.T("Tüm zamanlar, Faemyr’in parça başına tuttuğu toplamlardan hesaplanır. Bir parça yarısına kadar (en fazla 30 saniye) dinlenince bir dinleme sayılır.")
         : L.T("Bu dönem, her dinlemeyi tarihiyle kaydeden dinleme günlüğünden hesaplanır. Bir parça yarısına kadar (en fazla 30 saniye) dinlenince bir dinleme sayılır.");
        string log = summary.LogStarted is { } started ? Format("Dinleme günlüğü {0} tarihinden beri tutuluyor; yıllık ve 30 günlük özetler bundan önceki dinlemeleri içermez.", started.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.CurrentCulture))
         : L.T("Dinleme günlüğü bu sürümle başladı; yıllık ve 30 günlük özetler bundan sonraki dinlemelerden oluşur.");
        return source + " " + log + " " + L.T("Bu veriler yalnızca bu bilgisayarda tutulur ve hiçbir yere gönderilmez.");
    }
    static TextBlock Label(string text, string size, string brush = "Ink", FontWeight? weight = null, bool center = false, Thickness? margin = null, bool wrap = true)
    {
        var block = new TextBlock { Text = text, FontWeight = weight ?? FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis, TextAlignment = center ? TextAlignment.Center : TextAlignment.Left, Margin = margin ?? new Thickness(0) };
        block.SetResourceReference(TextBlock.FontSizeProperty, size);
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }
    static Border Card(UIElement child, Thickness? margin = null)
    {
        var card = new Border { Child = child, Padding = new Thickness(20), Margin = margin ?? new Thickness(0, 0, 16, 16) };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        card.SetResourceReference(Border.CornerRadiusProperty, "UiPanelRadius");
        return card;
    }
    Border MonthChart(double[] months)
    {
        var root = new StackPanel();
        root.Children.Add(Label(L.T("Aylara göre dinleme"), "UiFont17", weight: FontWeights.SemiBold, margin: new Thickness(0, 0, 0, 16)));
        var grid = new Grid { Height = 150 };
        double max = Math.Max(1, months.Max());
        var names = CultureInfo.CurrentCulture.DateTimeFormat;
        for (int i = 0; i < 12; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new DockPanel { Margin = new Thickness(3, 0, 3, 0) };
            Grid.SetColumn(column, i);
            var name = Label(names.GetAbbreviatedMonthName(i + 1), "UiFont11", "Muted", center: true, margin: new Thickness(0, 6, 0, 0), wrap: false);
            DockPanel.SetDock(name, Dock.Bottom);
            column.Children.Add(name);
            var bar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = months[i] > 0 ? Math.Max(4, 110 * months[i] / max) : 2, CornerRadius = new CornerRadius(5, 5, 2, 2), MaxWidth = 42 };
            bar.SetResourceReference(Border.BackgroundProperty, months[i] > 0 ? "Accent" : "Line");
            string tip = names.GetMonthName(i + 1) + " · " + ListeningTime(months[i]);
            bar.ToolTip = tip;
            AutomationProperties.SetName(bar, tip);
            column.Children.Add(bar);
            grid.Children.Add(column);
        }
        root.Children.Add(grid);
        return Card(root, new Thickness(0, 0, 0, 16));
    }
    Border ListCard(string title, IEnumerable<UIElement> rows)
    {
        var root = new StackPanel();
        root.Children.Add(Label(title, "UiFont17", weight: FontWeights.SemiBold, margin: new Thickness(6, 0, 0, 10)));
        int count = 0;
        foreach (var row in rows)
        { root.Children.Add(row); count++; }
        if (count == 0)
            root.Children.Add(Label(L.T("Henüz yok."), "UiFont13", "Muted", margin: new Thickness(6, 0, 0, 0)));
        var card = Card(root);
        card.Padding = new Thickness(14, 18, 14, 14);
        card.VerticalAlignment = VerticalAlignment.Top;
        return card;
    }
    FrameworkElement StatRow(int rank, string? cover, bool round, string title, string subtitle, string value, Action? open, string? tooltip = null)
    {
        var grid = new Grid();
        foreach (var width in new[] { new GridLength(30), new GridLength(54), new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var number = Label(rank.ToString(CultureInfo.CurrentCulture), "UiFont13", "Muted", wrap: false);
        number.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(number);
        var art = new Border { Width = 42, Height = 42, HorizontalAlignment = HorizontalAlignment.Left };
        RoundedClip.SetRadius(art, round ? 21 : 7);
        art.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
        var artGrid = new Grid();
        var fallback = Label(round ? "♪" : "♫", "UiFont17", "Muted", center: true, wrap: false);
        fallback.VerticalAlignment = VerticalAlignment.Center;
        artGrid.Children.Add(fallback);
        if (cover != null)
            artGrid.Children.Add(new ThumbnailImage { Path = cover, Stretch = Stretch.UniformToFill, DecodePixelWidth = 96 });
        art.Child = artGrid;
        Grid.SetColumn(art, 1);
        grid.Children.Add(art);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        text.Children.Add(Label(title, "UiFont14", weight: FontWeights.SemiBold, wrap: false));
        if (subtitle.Length > 0)
            text.Children.Add(Label(subtitle, "UiFont12", "Muted", margin: new Thickness(0, 3, 0, 0), wrap: false));
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);
        var amount = Label(value, "UiFont12", "Muted", wrap: false);
        amount.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(amount, 3);
        grid.Children.Add(amount);
        string name = $"{rank}. {title}" + (subtitle.Length > 0 ? ", " + subtitle : "") + ", " + value;
        if (open == null)
        { var plain = new ContentControl { Content = grid, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 2), ToolTip = tooltip, Focusable = false }; AutomationProperties.SetName(plain, name); return plain; }
        var button = new Button { Content = grid, Background = Brushes.Transparent, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 2), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = tooltip };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => open();
        return button;
    }
    static string Plays(int plays, double seconds) => plays > 0 ? Format("{0:N0} kez", plays) : ListeningTime(seconds);
    Border TopTracksCard(ListeningSummary summary)
    {
        var playable = summary.TopTracks.Where(t => t.Track != null).Select(t => t.Track!).ToList();
        return ListCard(L.T("En çok dinlenen parçalar"), summary.TopTracks.Select((t, i) => StatRow(i + 1, CoverOf(t.Track), false, t.Title, t.Artist, Plays(t.Plays, t.Seconds), t.Track is { } track ? () => PlayFromStatistics(playable, track) : null, t.Track != null ? L.T("Çalmak için tıkla") : L.T("Bu parça artık arşivde değil"))));
    }
    Border TopAlbumsCard(ListeningSummary summary) => ListCard(L.T("En çok dinlenen albümler"), summary.TopAlbums.Select((a, i) => StatRow(i + 1, CoverOf(a.Sample, a.Key), false, a.Title, a.Artist, Plays(a.Plays, a.Seconds), a.InLibrary ? () => { albumKey = a.Key; view = "album"; RefreshView(); } : null, a.InLibrary ? L.T("Albümü aç") : L.T("Bu albüm artık arşivde değil"))));
    Border TopArtistsCard(ListeningSummary summary) => ListCard(L.T("En çok dinlenen sanatçılar"), summary.TopArtists.Select((a, i) => StatRow(i + 1, CoverOf(a.Sample), true, a.Name, ListeningTime(a.Seconds), Plays(a.Plays, a.Seconds), a.InLibrary ? () => OpenArtist(a.Name) : null, a.InLibrary ? L.T("Sanatçı profilini aç") : null)));
    string? CoverOf(Track? track, string? albumKey = null)
    {
        if (track != null && File.Exists(track.Cover))
            return track.Cover;
        string key = albumKey ?? track?.AlbumKey ?? "";
        return key.Length == 0 ? null : library.Where(t => t.AlbumKey == key).Select(t => t.Cover).FirstOrDefault(File.Exists);
    }
    async void PlayFromStatistics(IReadOnlyList<Track> tracks, Track track)
    {
        if (tracks.Count == 0)
            return;
        RememberQueue();
        StopRadio();
        queue.Clear();
        queue.AddRange(tracks);
        queueIndex = queue.IndexOf(track);
        order.Reset(queue.Count, queueIndex);
        await PlayTrack(track);
    }

    // ---- Local radio ----------------------------------------------------------
    sealed class RadioSession(Track origin) { public Track Origin { get; } = origin; public readonly List<Track> History = []; public bool Filling; }
    RadioSession? radio, radioPending;
    const int RadioAhead = 4, RadioBatch = 8;
    Task<List<Track>> PickRadio(Track current, Track origin, IReadOnlyList<Track> recent, int count, bool excludeQueue)
    {
        var snapshot = library.ToArray();
        var history = new Dictionary<string, RadioListening>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, stats) in listening.All)
            if (stats.PlayCount > 0 || stats.LastPlayed != null)
                history[path] = new(stats.PlayCount, stats.LastPlayed);
        var exclude = (excludeQueue ? queue.Select(t => t.Path) : []).Concat(recent.Select(t => t.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recentCopy = recent.ToArray();
        int seed = Random.Shared.Next();
        var time = DateTimeOffset.UtcNow;
        return Task.Run(() => LocalRadio.Pick(snapshot, current, origin, recentCopy, exclude, history, count, new Random(seed), time));
    }
    // Builds the radio queue. Returns the track to start, or null when the
    // seed is already playing (playback continues) or nothing similar was found.
    async Task<Track?> BeginRadio(Track seed)
    {
        if (!libraryReady)
            return null;
        var origin = library.FirstOrDefault(t => t.Path.Equals(seed.Path, StringComparison.OrdinalIgnoreCase)) ?? seed;
        var session = new RadioSession(origin);
        radioPending = session;
        Status.Text = Format("Radyo hazırlanıyor · “{0}”", origin.Title);
        var picks = await PickRadio(origin, origin, [], RadioBatch, false);
        if (closed || !ReferenceEquals(radioPending, session))
            return null;
        radioPending = null;
        if (picks.Count == 0)
        { Status.Text = L.T("Radyo için arşivde benzer parça bulunamadı."); return null; }
        bool continuing = now != null && now.Path.Equals(origin.Path, StringComparison.OrdinalIgnoreCase) && (audio.IsPlaying || audio.IsPaused) && queueIndex >= 0 && queueIndex < queue.Count && queue[queueIndex].Path.Equals(now.Path, StringComparison.OrdinalIgnoreCase);
        session.History.Add(origin);
        Status.Text = Format("Radyo · “{0}” ile benzer parçalar çalacak.", origin.Title);
        if (continuing)
        {
            var head = queue[queueIndex];
            RememberQueue();
            radio = session;
            ChangeQueue(() => { queue.Clear(); queue.Add(head); queue.AddRange(picks); }, remember: false);
            return null;
        }
        RememberQueue();
        radio = session;
        queue.Clear();
        queue.Add(origin);
        queue.AddRange(picks);
        queueIndex = 0;
        order.Reset(queue.Count, 0);
        UpdateNextTrack();
        UpdateQueueTools();
        if (view == "queue")
            RefreshView();
        SaveSession(false);
        return origin;
    }
    async void StartRadio(Track seed)
    {
        try
        { if (await BeginRadio(seed) is { } start) await PlayTrack(start); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { if (!closed) Status.Text = ex.Message; }
    }
    // Keeps at least four tracks ahead of the playing one while radio is on.
    async Task MaintainRadio()
    {
        var session = radio;
        if (session == null || now == null)
            return;
        if (session.History.Count == 0 || !session.History[^1].Path.Equals(now.Path, StringComparison.OrdinalIgnoreCase))
        { session.History.Add(now); if (session.History.Count > 200) session.History.RemoveAt(0); }
        if (session.Filling || queueIndex < 0 || queue.Count - 1 - queueIndex >= RadioAhead)
            return;
        session.Filling = true;
        try
        {
            var picks = await PickRadio(now, session.Origin, session.History, RadioBatch, true);
            if (closed || !ReferenceEquals(radio, session) || picks.Count == 0)
                return;
            // Long sessions drop tracks played long ago so the queue stays small.
            ChangeQueue(() => { queue.AddRange(picks); int drop = queueIndex - 100; if (drop > 0) queue.RemoveRange(0, drop); }, remember: false);
        }
        finally { session.Filling = false; }
    }
    void StopRadio() { if (radio == null && radioPending == null) return; radio = null; radioPending = null; UpdateRadioButton(); }
    void RestoreRadio(string? seed)
    {
        radio = seed == null ? null : library.FirstOrDefault(t => t.Path.Equals(seed, StringComparison.OrdinalIgnoreCase)) is { } origin ? new RadioSession(origin) : null;
        UpdateRadioButton();
    }
    void Radio_Click(object sender, RoutedEventArgs e)
    {
        if (radio != null)
        { StopRadio(); Status.Text = L.T("Radyo durduruldu; kuyruk olduğu gibi kaldı."); if (view == "queue") RefreshView(); SaveSession(false); return; }
        var seed = now ?? (Tracks.SelectedItem as Track);
        if (seed != null)
            StartRadio(seed);
    }
    void UpdateRadioButton()
    {
        if (RadioButton == null)
            return;
        bool on = radio != null;
        RadioButtonText.Text = on ? L.T("Radyoyu durdur") : L.T("Radyo");
        RadioButton.IsEnabled = on || now != null || Tracks.SelectedItem is Track;
        RadioButton.ToolTip = on ? Format("Radyo açık · “{0}” ile başladı. Sıra bitmeden arşivden benzer parçalar eklenir.", radio!.Origin.Title) : L.T("Çalan parçadan radyo başlat: arşivindeki benzer parçalar tür, dönem, sanatçı ve dinleme geçmişine göre kesintisiz çalar.");
        AutomationProperties.SetName(RadioButton, RadioButtonText.Text);
        RadioButton.SetResourceReference(Control.BackgroundProperty, on ? "Accent" : "ControlSurface");
        RadioButton.SetResourceReference(Control.ForegroundProperty, on ? "OnAccent" : "Ink");
    }
    string QueueHeading() => radio != null ? Format("Radyo · “{0}” ve benzerleri · {1} parça sırada", radio.Origin.Title, queue.Count) : L.T($"{queue.Count} parça sırada");
    Track? AlbumRadioSeed(string key)
    {
        var songs = AlbumDiscs.Order(library.Where(t => t.AlbumKey == key)).ToList();
        return songs.OrderByDescending(t => listening.All.TryGetValue(t.Path, out var s) ? s.PlayCount : 0).FirstOrDefault();
    }
}
static class StatisticsUi
{
    public static SvgIcon Themed(this SvgIcon icon) { icon.SetResourceReference(SvgIcon.BrushProperty, "Accent"); return icon; }
}
