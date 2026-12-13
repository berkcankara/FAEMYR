using System.Windows;
using System.Windows.Controls;

namespace Faemyr;

public partial class MainWindow
{
    // Collection pages share one header: the title on the left and, on the right,
    // the page's own tools followed by its play button, so the button sits in the
    // same place on every page. Tabs stay on the row below.
    void UpdateCollectionHeaderLayout()
    {
        bool compact = view is "albums" or "artists";
        AlbumGroupingButton.Visibility = Visible(view == "albums");
        if (compact)
            SectionTitle.Visibility = Visibility.Collapsed;
        CollectionToolbar.Visibility = Visible(!compact && view is not "album" and not "playlist");
        // Reuse the existing selector so its selection and event handler remain the
        // same when navigating between the collection and an artist's album section.
        bool inHeader = view is "albums" or "favorites";
        Panel host = inHeader ? PageHeaderTools : CollectionToolbar;
        if (!ReferenceEquals(AlbumSortTools.Parent, host))
        {
            (AlbumSortTools.Parent as Panel)?.Children.Remove(AlbumSortTools);
            if (inHeader)
                host.Children.Insert(0, AlbumSortTools);
            else
                host.Children.Add(AlbumSortTools);
        }
        Grid.SetColumn(AlbumSortTools, 1);
        AlbumSortTools.Margin = inHeader ? new Thickness(0, 0, 12, 0) : new Thickness(0);
        AlbumSortTools.HorizontalAlignment = HorizontalAlignment.Right;
        AlbumSortTools.VerticalAlignment = VerticalAlignment.Center;
        UpdatePagePlay();
    }
}
