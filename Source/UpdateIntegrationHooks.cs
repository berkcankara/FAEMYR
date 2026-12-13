#if UPDATE_INTEGRATION_TEST
using System.IO;
using System.Text.Json;

namespace Faemyr;

// Compiled only into the isolated integration fixture, never a release build.
internal static class UpdateIntegrationHooks
{
 static string? root,report;
 internal static bool Enabled=>root!=null;
 internal static bool IsFixture(string path)=>root!=null&&UpdateFiles.Within(path,root);

 internal static void Configure()
 {
  string? candidate=Environment.GetEnvironmentVariable("FAEMYR_UPDATE_TEST_ROOT");
  if(string.IsNullOrWhiteSpace(candidate)||!File.Exists(Path.Combine(candidate,"fixture-root.marker"))||
     !UpdateFiles.Within(AppContext.BaseDirectory,candidate))return;
  root=Path.GetFullPath(candidate);
  report=Environment.GetEnvironmentVariable("FAEMYR_UPDATE_TEST_REPORT");
  if(report==null||!IsFixture(report)){root=null;return;}
  Directory.CreateDirectory(report);
  UpdateChecker.DownloadFolderOverride=Path.Combine(root,"downloads");
  if(int.TryParse(Environment.GetEnvironmentVariable("FAEMYR_UPDATE_TEST_WAIT"),out int delay))
   AppUpdater.ExitWaitMilliseconds=delay;
  if(Environment.GetEnvironmentVariable("FAEMYR_UPDATE_TEST_SPACE")=="0")UpdateFiles.AvailableBytesForTest=_=>0;
  string? pause=Environment.GetEnvironmentVariable("FAEMYR_UPDATE_TEST_PAUSE");
  string? fault=Environment.GetEnvironmentVariable("FAEMYR_UPDATE_TEST_FAULT");
  string? second=Environment.GetEnvironmentVariable("FAEMYR_UPDATE_TEST_SECOND_FAULT");
  PortableUpdateTransaction.Checkpoint=(phase,path)=>
  {
   if(pause==phase)
   {
    File.WriteAllText(Path.Combine(report,phase+".checkpoint"),path);
    if(!SpinWait.SpinUntil(()=>File.Exists(Path.Combine(report,"continue.marker")),TimeSpan.FromMinutes(2)))
     throw new IOException("Integration harness did not release the checkpoint.");
   }
   if(fault==phase||second==phase)throw new IOException("Integration fixture disk failure at "+phase);
  };
 }

 internal static bool CrashStartup(string[] args)=>Enabled&&args.FirstOrDefault()==AppUpdater.StartupArgument&&
  Environment.GetEnvironmentVariable("FAEMYR_UPDATE_TEST_CRASH_STARTUP")=="1";

 internal static int Unpack(string archive)
 {
  try
  {
   if(!IsFixture(archive))throw new IOException("Integration archives must be isolated.");
   string unpacked=AppUpdater.Unpack(archive,UpdateChecker.Current);
   File.WriteAllText(Path.Combine(report!,"unpacked.txt"),unpacked);
   return 0;
  }
  catch(Exception ex){File.WriteAllText(Path.Combine(report!,"fixture-error.txt"),ex.ToString());return 1;}
 }

 internal static async Task<int> TestNetwork()
 {
  try{await UpdateDownloadIntegrationTests.Run();return 0;}
  catch(Exception ex){File.WriteAllText(Path.Combine(report!,"fixture-error.txt"),ex.ToString());return 1;}
 }

 internal static void Started()
 {
  if(report==null||!Enabled)return;
  UpdateFiles.WriteJson(Path.Combine(report,$"startup-{Environment.ProcessId}.json"),new
  {
   pid=Environment.ProcessId,version=AppBrand.Version,data=Paths.Data,workingDirectory=Environment.CurrentDirectory,
   faemyr=Environment.GetEnvironmentVariable("FAEMYR_DATA_DIRECTORY"),
   lyra=Environment.GetEnvironmentVariable("LYRA_DATA_DIRECTORY"),ahenk=Environment.GetEnvironmentVariable("AHENK_DATA_DIRECTORY")
  });
 }

 internal static void Seed()
 {
  if(!IsFixture(Paths.Data))throw new IOException("Integration data must be isolated.");
  Directory.CreateDirectory(Paths.Data);
  string track=Path.Combine(Paths.Data,"fixture-track.flac");
  File.WriteAllText(track,"Synthetic updater fixture - never played.");
  using(var library=new LibraryStore())library.Save(new Track{Path=track,Title="İşlem Testi",Artist="Fixture",
   Album="Recovery",AlbumArtist="Fixture",Seconds=60,Codec="flac"});
  var favorites=new FavoriteStore(Paths.Data);favorites.SetTrackFavorite(track,true);favorites.SetRating(track,4);
  favorites.SetAlbumFavorite("Fixture\u001fRecovery",true);
  var playlists=new PlaylistStore(Paths.Data);playlists.Items.Add(new LocalPlaylist{Name="Güncelleme Testi",Tracks=[track]});playlists.Save();
  PlayerJson.Write(Path.Combine(Paths.Data,"player-settings.json"),new PlayerPreferences{AutoPlayOnStartup=false,Volume=.22});
  PlayerJson.Write(Path.Combine(Paths.Data,"output-fixture.json"),new{track,data=Paths.Data});
 }
}
#endif
