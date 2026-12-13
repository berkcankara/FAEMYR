using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Faemyr;
// Top-bar search shows its results in an enlarged panel below the search box.
// The page the user is on is never filtered by it.
public partial class MainWindow
{
    const int SearchArtistLimit = 4, SearchAlbumLimit = 6, SearchPlaylistLimit = 3, SearchTrackPreview = 8, SearchTrackLimit = 200;
    Popup searchPopup = null!; Border searchPanel = null!; StackPanel searchResultsList = null!; ScrollViewer searchResultsScroll = null!;
    List<Track> searchTrackMatches = []; List<ArtistCard>? searchArtistCards; string searchResultsQuery = ""; bool searchShowAllTracks;
    internal bool SearchResultsOpen => searchPopup.IsOpen;
    void InitializeSearchResults()
    {
        searchResultsList = new StackPanel();
        // Up/Down move between result rows; Tab leaves the panel normally.
        KeyboardNavigation.SetDirectionalNavigation(searchResultsList, KeyboardNavigationMode.Contained);
        searchResultsScroll = new ScrollViewer { Content = searchResultsList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        searchPanel = new Border
        {
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(14, 0, 14, 26),
            Child = searchResultsScroll,
            Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 8, Direction = 270, Opacity = .32, Color = Colors.Black, RenderingBias = RenderingBias.Performance }
        };
        searchPanel.SetResourceReference(Border.BackgroundProperty, "Surface");
        searchPanel.SetResourceReference(Border.BorderBrushProperty, "Line");
        searchPanel.SetResourceReference(Border.CornerRadiusProperty, "UiPanelRadius");
        searchPanel.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        searchPanel.SetResourceReference(TextElement.FontFamilyProperty, "UiFontFamily");
        searchPopup = new Popup { Child = searchPanel, PlacementTarget = TopSearchHost, Placement = PlacementMode.Bottom, HorizontalOffset = -14, VerticalOffset = 2, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, StaysOpen = true, Focusable = false };
        AutomationProperties.SetName(searchPanel, L.T("Arama sonuçları"));
        Search.GotKeyboardFocus += (_, _) => ShowSearchResults();
        Search.LostKeyboardFocus += (_, _) => CloseSearchResultsUnlessFocused();
        searchPanel.LostKeyboardFocus += (_, _) => CloseSearchResultsUnlessFocused();
        Search.PreviewKeyDown += SearchBox_PreviewKeyDown;
        searchPanel.PreviewKeyDown += SearchPanel_PreviewKeyDown;
        // Popup clicks arrive in the popup's own window, so this only sees clicks
        // on the page, outside the search box.
        PreviewMouseDown += (_, _) => { if (searchPopup.IsOpen && !TopSearchHost.IsMouseOver) CloseSearchResults(); };
        Deactivated += (_, _) => CloseSearchResults();
        LocationChanged += (_, _) => CloseSearchResults();
        StateChanged += (_, _) => CloseSearchResults();
        SizeChanged += (_, _) => { if (searchPopup.IsOpen) { SizeSearchPanel(); searchPopup.HorizontalOffset += .01; searchPopup.HorizontalOffset -= .01; } };
        Closed += (_, _) => searchPopup.IsOpen = false;
    }
    bool SearchFocused() => Search.IsKeyboardFocusWithin || searchPanel.IsKeyboardFocusWithin;
    void CloseSearchResultsUnlessFocused() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (!SearchFocused()) CloseSearchResults(); });
    void ShowSearchResults()
    {
        if (!libraryReady || closed || fullscreenPlayer || Search.Text.Trim().Length == 0)
            return;
        if (searchResultsQuery != Search.Text.Trim())
            BuildSearchResults();
        SizeSearchPanel();
        searchPopup.IsOpen = true;
    }
    // Called after the typing delay. Opens only while the user is in the search box.
    void UpdateSearchResults()
    {
        if (!libraryReady || closed)
            return;
        if (Search.Text.Trim().Length == 0)
        { CloseSearchResults(); return; }
        searchShowAllTracks = false;
        BuildSearchResults();
        if (SearchFocused() && !fullscreenPlayer)
        { SizeSearchPanel(); searchPopup.IsOpen = true; }
    }
    void CloseSearchResults()
    {
        if (searchPopup == null || !searchPopup.IsOpen)
            return;
        searchPopup.IsOpen = false;
        searchArtistCards = null;
        searchShowAllTracks = false;
        topSearchDelay.Stop();
        topSearchDelay.Start();
    }
    void SizeSearchPanel()
    {
        searchPanel.Width = Math.Clamp(TitleBar.ActualWidth * .42, 400, 640);
        searchResultsScroll.MaxHeight = Math.Clamp((ActualHeight > 0 ? ActualHeight : Height) * .72, 260, 680);
    }
    static int Rank(string text, string folded) { var value = SearchText.Fold(text); return value.StartsWith(folded, StringComparison.Ordinal) ? 0 : value.Contains(folded, StringComparison.Ordinal) ? 1 : 2; }
    void BuildSearchResults()
    {
        string query = Search.Text.Trim();
        searchResultsQuery = query;
        searchResultsList.Children.Clear();
        searchResultsScroll.ScrollToTop();
        var match = TrackQuery.Compile(query, listening, out string error);
        if (error.Length > 0)
        { AddSearchNote(error, true); searchTrackMatches = []; return; }
        string folded = SearchText.Fold(query);
        // Same order as the All tracks page, with title matches first.
        var tracks = library.Where(match).OrderBy(t => Rank(t.Title, folded) == 2 ? 1 : 0).ThenBy(t => t.Artist).ThenBy(t => t.Album).ThenBy(t => t.Disc).ThenBy(t => t.Number).ToList();
        searchTrackMatches = tracks;
        searchArtistCards ??= ArtistCatalog.Cards(library);
        var artistNames = ArtistCatalog.Cards(tracks).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var artists = searchArtistCards.Where(c => artistNames.Contains(c.Name)).OrderBy(c => Rank(c.Name, folded)).ThenByDescending(c => c.Tracks).Take(SearchArtistLimit).ToList();
        var albums = AlbumCards(tracks).OrderBy(a => Math.Min(Rank(a.Title, folded), Rank(a.Artist, folded) + 1)).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).Take(SearchAlbumLimit).ToList();
        var lists = playlists.Items.Where(p => SearchText.Contains(p.Name + " " + p.Description, query)).OrderBy(p => Rank(p.Name, folded)).Take(SearchPlaylistLimit).ToList();
        if (artists.Count + albums.Count + lists.Count + tracks.Count == 0)
        { AddSearchNote(L.T("Sonuç bulunamadı."), false); return; }
        if (artists.Count > 0)
        { AddSearchHeading(L.T("Sanatçılar")); foreach (var a in artists) AddSearchRow(a.Cover, true, a.Name, a.Detail, null, () => OpenArtist(a.Name)); }
        if (albums.Count > 0)
        { AddSearchHeading(L.T("Albümler")); foreach (var a in albums) AddSearchRow(a.Cover, false, a.Title, a.Artist + (a.Year > 0 ? " · " + a.Year : ""), null, () => OpenSearchAlbum(a.Key)); }
        if (lists.Count > 0)
        { AddSearchHeading(L.T("Çalma listeleri")); foreach (var p in lists) { if (p.SmartQuery != null) p.SmartCount = PlaylistStore.Resolve(p, library, listening).Count; AddSearchRow(p.Cover, false, p.Name, p.Detail, null, () => OpenSearchPlaylist(p.Id)); } }
        if (tracks.Count > 0)
        { AddSearchHeading(L.T("Parçalar")); AddSearchTracks(); }
    }
    void AddSearchTracks()
    {
        int shown = Math.Min(searchTrackMatches.Count, searchShowAllTracks ? SearchTrackLimit : SearchTrackPreview);
        foreach (var t in searchTrackMatches.Take(shown))
        { var track = t; AddSearchRow(track.Cover, false, track.Title, track.Artist + " · " + track.Album, track.Duration, async () => await PlaySearchTrack(track)); }
        if (!searchShowAllTracks && searchTrackMatches.Count > shown)
        {
            var more = new Button { Style = (Style)FindResource("SearchResultButton"), Content = new TextBlock { Text = L.T("Tüm parçaları göster") + " · " + searchTrackMatches.Count.ToString("N0"), Margin = new Thickness(4, 2, 0, 2) } };
            more.SetResourceReference(ForegroundProperty, "Accent");
            more.Click += (_, _) => { int index = searchResultsList.Children.IndexOf(more); searchShowAllTracks = true; searchResultsList.Children.Remove(more); AddSearchTracksAfter(index); if (searchResultsList.Children.Count > index) (searchResultsList.Children[index] as UIElement)?.Focus(); };
            searchResultsList.Children.Add(more);
        }
        else if (searchShowAllTracks && searchTrackMatches.Count > SearchTrackLimit)
            AddSearchNote(L.T("Daha fazla sonuç için aramayı daralt."), false);
    }
    // Expands the track list in place, after the rows already shown.
    void AddSearchTracksAfter(int index)
    {
        var extra = new List<UIElement>();
        foreach (var t in searchTrackMatches.Skip(SearchTrackPreview).Take(SearchTrackLimit - SearchTrackPreview))
        { var track = t; extra.Add(SearchRow(track.Cover, false, track.Title, track.Artist + " · " + track.Album, track.Duration, async () => await PlaySearchTrack(track))); }
        if (searchTrackMatches.Count > SearchTrackLimit)
            extra.Add(SearchNote(L.T("Daha fazla sonuç için aramayı daralt."), false));
        for (int i = 0; i < extra.Count; i++)
            searchResultsList.Children.Insert(index + i, extra[i]);
    }
    void AddSearchHeading(string text)
    {
        var heading = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, searchResultsList.Children.Count == 0 ? 4 : 14, 8, 6) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        heading.SetResourceReference(TextBlock.FontSizeProperty, "UiFont12");
        searchResultsList.Children.Add(heading);
    }
    void AddSearchNote(string text, bool error) => searchResultsList.Children.Add(SearchNote(text, error));
    static TextBlock SearchNote(string text, bool error)
    {
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 10, 8, 10) };
        note.SetResourceReference(TextBlock.ForegroundProperty, error ? "Accent" : "Muted");
        note.SetResourceReference(TextBlock.FontSizeProperty, "UiFont14");
        return note;
    }
    void AddSearchRow(string? cover, bool round, string title, string detail, string? trailing, Action open) => searchResultsList.Children.Add(SearchRow(cover, round, title, detail, trailing, open));
    Button SearchRow(string? cover, bool round, string title, string detail, string? trailing, Action open)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var art = new Border { Width = 40, Height = 40, Margin = new Thickness(0, 0, 12, 0), ClipToBounds = true };
        art.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
        art.SetResourceReference(Border.CornerRadiusProperty, round ? "UiArtistRadius" : "UiCardRadius");
        var image = new ThumbnailImage { Path = string.IsNullOrEmpty(cover) ? null : cover, Stretch = Stretch.UniformToFill };
        image.SetResourceReference(ThumbnailImage.RadiusProperty, round ? "UiArtistRadiusValue" : "UiCardRadiusValue");
        art.Child = new Grid { Children = { new TextBlock { Text = "♫", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray }, image } };
        var name = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.FontSizeProperty, "UiFont15");
        var sub = new TextBlock { Text = detail, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        sub.SetResourceReference(TextBlock.FontSizeProperty, "UiFont12");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, sub } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(art);
        grid.Children.Add(text);
        if (trailing != null)
        { var end = new TextBlock { Text = trailing, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0) }; end.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); end.SetResourceReference(TextBlock.FontSizeProperty, "UiFont12"); Grid.SetColumn(end, 2); grid.Children.Add(end); }
        var row = new Button { Style = (Style)FindResource("SearchResultButton"), Content = grid, ToolTip = title + "\n" + detail };
        AutomationProperties.SetName(row, title + ", " + detail);
        row.Click += (_, _) => open();
        return row;
    }
    void OpenSearchAlbum(string key) { CloseSearchResults(); if (fullscreenPlayer) ExitFullscreenPlayer(); albumKey = key; view = "album"; RefreshView(); }
    void OpenSearchPlaylist(string id) { CloseSearchResults(); if (fullscreenPlayer) ExitFullscreenPlayer(); playlistId = id; view = "playlist"; RefreshView(); }
    // Plays the chosen track with all matching tracks as the queue, like
    // starting a track from a list.
    async Task PlaySearchTrack(Track track)
    {
        CloseSearchResults();
        RememberQueue();
        StopRadio();
        queue.Clear();
        queue.AddRange(searchTrackMatches);
        queueIndex = queue.IndexOf(track);
        order.Reset(queue.Count, queueIndex);
        await PlayTrack(track);
        SyncPlaybackVisuals();
        UpdateDesktopPlayback();
        if (view == "queue")
            RefreshView();
    }
    IEnumerable<Button> SearchResultRows() => searchResultsList.Children.OfType<Button>();
    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled)
            return;
        if (e.Key == Key.Down && searchPopup.IsOpen && SearchResultRows().FirstOrDefault() is { } first)
        { first.Focus(); first.BringIntoView(); e.Handled = true; }
        else if (e.Key == Key.Enter)
        {
            if (!searchPopup.IsOpen || searchResultsQuery != Search.Text.Trim())
            { searchDelay.Stop(); UpdateSearchResults(); }
            SearchResultRows().FirstOrDefault()?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            e.Handled = true;
        }
    }
    void SearchPanel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        { CloseSearchResults(); Search.Focus(); e.Handled = true; }
        else if (e.Key == Key.Up && ReferenceEquals(Keyboard.FocusedElement, SearchResultRows().FirstOrDefault()))
        { Search.Focus(); Search.CaretIndex = Search.Text.Length; e.Handled = true; }
    }
}
