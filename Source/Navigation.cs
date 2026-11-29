using System.Windows.Controls;

namespace Faemyr;
public partial class MainWindow
{
 void UpdateNavigation()
 {
  // Settings open beside the library, so the current page stays highlighted.
  var active=view switch{
   "artists" or "artist"=>NavArtists,"tracks"=>NavTracks,"favorites"=>NavFavorites,"playlists" or "playlist"=>NavPlaylists,
   "queue"=>NavQueue,_=>NavAlbums};
  foreach(var button in new[]{NavAlbums,NavArtists,NavTracks,NavFavorites,NavPlaylists,NavQueue,NavSettings})
  {
   button.SetResourceReference(Control.BackgroundProperty,button==active?"Accent":"NavigationSurface");
   button.SetResourceReference(Control.ForegroundProperty,button==active?"OnAccent":"Ink");
  }
  UpdateTopBarState();
 }
}
