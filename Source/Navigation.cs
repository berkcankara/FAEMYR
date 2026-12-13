using System.Windows.Controls;

namespace Faemyr;

public partial class MainWindow
{
    void UpdateNavigation()
    {
        // Settings open beside the library, so the current page stays highlighted.
        var active = view switch
        {
            "artists" or "artist" => NavArtists,
            "tracks" => NavTracks,
            "favorites" => NavFavorites,
            "playlists" or "playlist" => NavPlaylists,
            "queue" => NavQueue,
            "stats" => NavStats,
            "browse" => NavBrowse,
            _ => NavAlbums
        };
        foreach (var button in new[] { NavAlbums, NavArtists, NavTracks, NavBrowse, NavFavorites, NavPlaylists, NavQueue, NavStats, NavSettings })
        {
            button.SetResourceReference(Control.BackgroundProperty, button == active ? "Accent" : "NavigationSurface");
            button.SetResourceReference(Control.ForegroundProperty, button == active ? "OnAccent" : "Ink");
            // The highlight is only a color; screen readers hear the same as status.
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, button == active ? L.T("geçerli sayfa") : "");
        }
        UpdateTopBarState();
    }
}
