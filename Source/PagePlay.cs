using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Faemyr;
// The play button in the header of the albums, artists, all tracks, browse and
// favorites pages: it plays the page's tracks in a random order. The order is
// shuffled once into the queue, so the shuffle setting itself is left as it is.
public partial class MainWindow
{
    bool PagePlayAvailable => view is "albums" or "artists" or "tracks" or "browse" or "favorites";
    // The tracks the page shows or stands for: the whole library on the album and
    // artist galleries and the browse overview, the rows All tracks shows after its
    // smart and rating filters, the chosen genre, year, composer or folder inside
    // browse, and the favorite tracks or albums of the open tab.
    List<Track> PagePlayTracks() => view switch
    {
        "albums" or "artists" => library.ToList(),
        "tracks" => Tracks.Items.OfType<Track>().ToList(),
        "browse" => browseValue.Length > 0 ? BrowseSelection() : library.ToList(),
        "favorites" => favoritesTab == "albums" ? library.Where(t => favorites.IsAlbumFavorite(t.AlbumKey)).ToList() : library.Where(t => favorites.IsTrackFavorite(t.Path)).ToList(),
        _ => []
    };
    bool PagePlayHasTracks() => view switch
    {
        "albums" or "artists" => library.Count > 0,
        "tracks" => Tracks.Items.OfType<Track>().Any(),
        "browse" => browseValue.Length > 0 ? library.Any(t => LibraryBrowser.Matches(t, browseTab, browseValue)) : library.Count > 0,
        "favorites" => favoritesTab == "albums" ? library.Any(t => favorites.IsAlbumFavorite(t.AlbumKey)) : library.Any(t => favorites.IsTrackFavorite(t.Path)),
        _ => false
    };
    public static List<Track> Shuffled(IEnumerable<Track> tracks, Random random)
    {
        var list = tracks.ToList();
        for (int i = list.Count - 1; i > 0; i--)
        { int j = random.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); }
        return list;
    }
    bool pageHeaderHooked, fittingPageHeader;
    void UpdatePagePlay()
    {
        if (!pageHeaderHooked)
        { pageHeaderHooked = true; PageHeader.SizeChanged += (_, e) => { if (e.WidthChanged) FitPageHeader(); }; }
        bool shown = PagePlayAvailable;
        PagePlayButton.Visibility = Visible(shown);
        if (shown)
        {
            PagePlayButton.IsEnabled = PagePlayHasTracks();
            string hint = L.T("Bu sayfadaki parçaları karışık sırayla çalar");
            PagePlayButton.ToolTip = hint;
            AutomationProperties.SetName(PagePlayButton, L.T("Karışık oynat"));
            AutomationProperties.SetHelpText(PagePlayButton, hint);
        }
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, FitPageHeader);
    }
    // The title keeps its full width first. When the header is too narrow for the
    // title and the tools, the tools give way in steps: the "Sort" captions go,
    // then the sort boxes narrow, then the play button becomes a round icon in the
    // same place. Only after all that would the title shorten.
    void FitPageHeader()
    {
        if (fittingPageHeader || PageHeader.ActualWidth <= 0)
            return;
        fittingPageHeader = true;
        try
        {
            var captions = new[] { AlbumSortTools, ArtistSortTools }.Select(p => p.Children.OfType<TextBlock>().FirstOrDefault()).OfType<TextBlock>().ToArray();
            foreach (var c in captions)
                c.Visibility = Visibility.Visible;
            AlbumSort.Width = ArtistSort.Width = FullSortWidth;
            CompactPagePlay(false);
            if (PageHeader.Visibility != Visibility.Visible)
                return;
            var title = new FormattedText(PageTitle.Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(PageTitle.FontFamily, PageTitle.FontStyle, PageTitle.FontWeight, PageTitle.FontStretch), PageTitle.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            // A parent keeps its last measurement until the next layout pass, so the tools are marked for measuring again first.
            double Overflow()
            { Invalidate(PageHeaderTools); PageHeaderTools.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return title.WidthIncludingTrailingWhitespace + 16 + PageHeaderTools.DesiredSize.Width - PageHeader.ActualWidth; }
            double over = Overflow();
            if (over > 0)
            { foreach (var c in captions) c.Visibility = Visibility.Collapsed; over = Overflow(); }
            // Whole pixels with a pixel to spare, so layout rounding cannot tip a fitting header over.
            if (over > 0)
            { AlbumSort.Width = ArtistSort.Width = Math.Max(MinimumSortWidth, Math.Floor(FullSortWidth - over - 1)); over = Overflow(); }
            if (over > .5)
                CompactPagePlay(true);
        }
        finally { fittingPageHeader = false; }
    }
    const double FullSortWidth = 235, MinimumSortWidth = 150;
    static void Invalidate(DependencyObject element) { if (element is UIElement ui) ui.InvalidateMeasure(); for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++) Invalidate(VisualTreeHelper.GetChild(element, i)); }
    void CompactPagePlay(bool compact)
    {
        PagePlayLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        // The triangle sits slightly right of the middle so it looks centered.
        PagePlayIcon.Margin = compact ? new Thickness(2, 0, 0, 0) : new Thickness(0, 0, 8, 0);
        if (compact)
        { PagePlayButton.MinWidth = 0; PagePlayButton.SetResourceReference(WidthProperty, "UiAlbumButtonHeight"); PagePlayButton.Padding = new Thickness(0); }
        else
        { PagePlayButton.ClearValue(MinWidthProperty); PagePlayButton.ClearValue(WidthProperty); PagePlayButton.ClearValue(PaddingProperty); }
    }
    void PagePlay_Click(object sender, RoutedEventArgs e)
    {
        var tracks = PagePlayTracks();
        if (tracks.Count == 0)
            return;
        var shuffled = Shuffled(tracks, Random.Shared);
        PlayFromStatistics(shuffled, shuffled[0]);
    }
}
