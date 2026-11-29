using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
namespace Faemyr;
// The settings window is modeless: the library stays usable while settings
// are open, so changes can be tried anywhere before saving or cancelling.
public static class SettingsWindowTests
{
 [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
 static T Field<T>(MainWindow window,string name)=>(T)typeof(MainWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
 static object? Call(MainWindow window,string name,params object[] args)=>typeof(MainWindow).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,args);
 static IEnumerable<DependencyObject> Nodes(DependencyObject node){yield return node;foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())foreach(var item in Nodes(child))yield return item;}
 static void Click(ButtonBase button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
 public static async Task Run(string directory)
 {
  Directory.CreateDirectory(directory);var results=new List<object>();bool allPassed=true;
  void Check(bool passed,string name,object? details=null){results.Add(new{name,passed,details});allPassed&=passed;}
  Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;Themes.Load();MainWindow? window=null;
  try
  {
   var tracks=Enumerable.Range(1,6).Select(i=>{string path=Path.Combine(directory,$"t{i}.flac");File.WriteAllText(path,"Metadata fixture, never decoded or played.");return new Track{Path=path,Title="Track "+i,Artist=i<4?"Alpha":"Beta",AlbumArtist=i<4?"Alpha":"Beta",Album=i<4?"One":"Two",Number=(uint)i,Seconds=60,SampleRate=44100,Bits=16,Channels=2,Codec="flac"};}).ToList();
   using(var db=new LibraryStore())db.SaveMany(tracks);PlayerJson.Write(Path.Combine(Paths.Data,"session.json"),new PlayerSession{View="albums"});
   window=new MainWindow{Opacity=0,ShowInTaskbar=false};window.Show();for(int i=0;i<400&&!Field<bool>(window,"sessionReady");i++)await Task.Delay(10);window.UpdateLayout();
   double originalSidebar=InterfaceSettings.Current.SidebarWidth;
   // A modal dialog would block here until closed; a timer guarantees the test cannot hang.
   var guard=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};guard.Tick+=(_,_)=>{guard.Stop();Field<Window?>(window,"settingsWindow")?.Close();};guard.Start();
   var watch=Stopwatch.StartNew();Call(window,"OpenSettings","layout");double openMs=watch.Elapsed.TotalMilliseconds;guard.Stop();
   var dialog=Field<Window?>(window,"settingsWindow");
   Check(dialog!=null&&dialog.IsVisible&&openMs<2000&&ReferenceEquals(dialog.Owner,window),"Opening settings returns at once and keeps the window owned by the player",new{openMs});
   var hwnd=new WindowInteropHelper(window).Handle;Check(IsWindowEnabled(hwnd)&&window.IsEnabled,"Windows does not disable the player while settings are open");
   // Try a layout change, then browse the library with the preview applied.
   var slider=Nodes(dialog!).OfType<Slider>().Single(s=>AutomationProperties.GetName(s)=="Sol menü genişliği");slider.Value=230;await Task.Delay(150);window.UpdateLayout();
   Check(Field<Grid>(window,"WindowRoot").ColumnDefinitions[0].ActualWidth==230,"Settings preview applies to the player immediately");
   Click(Field<Button>(window,"NavArtists"));window.UpdateLayout();
   Check(Field<string>(window,"view")=="artists"&&Field<Grid>(window,"WindowRoot").ColumnDefinitions[0].ActualWidth==230&&dialog!.IsVisible,"The library can be browsed while settings stay open, with the preview applied");
   Check(Field<Button>(window,"NavArtists").Background==Application.Current.Resources["Accent"]&&Field<Button>(window,"NavSettings").Background!=Application.Current.Resources["Accent"],"The sidebar highlights the page being browsed");
   Check(Field<Button>(window,"BackButton").IsEnabled,"Back is available while settings are open");Call(window,"NavigateBack");Check(Field<string>(window,"view")=="albums","Back navigation works while settings are open");
   Call(window,"EnterFullscreenPlayer");Check(Field<bool>(window,"fullscreenPlayer")&&dialog!.IsVisible,"Fullscreen can be tried while settings are open");Call(window,"ExitFullscreenPlayer");
   Click(Nodes(dialog!).OfType<Button>().Single(b=>Equals(b.Content,"Vazgeç")));window.UpdateLayout();
   Check(!dialog!.IsVisible&&Field<Window?>(window,"settingsWindow")==null&&InterfaceSettings.Current.SidebarWidth==originalSidebar,"Cancel closes settings and reverts the preview",new{InterfaceSettings.Current.SidebarWidth,originalSidebar});
   Call(window,"OpenSettings","layout");dialog=Field<Window?>(window,"settingsWindow");Nodes(dialog!).OfType<Slider>().Single(s=>AutomationProperties.GetName(s)=="Sol menü genişliği").Value=240;await Task.Delay(150);
   Click(Field<Button>(window,"NavTracks"));Click(Nodes(dialog!).OfType<Button>().Single(b=>Equals(b.Content,"Kaydet")));window.UpdateLayout();
   Check(!dialog!.IsVisible&&Field<Window?>(window,"settingsWindow")==null&&InterfaceSettings.Current.SidebarWidth==240&&InterfacePreferences.Load(InterfaceSettings.Path).SidebarWidth==240&&Field<string>(window,"view")=="tracks","Save closes settings, keeps the change and the page the user moved to");
   Call(window,"OpenSettings","appearance");Call(window,"OpenSettings","audio");Check(Application.Current.Windows.OfType<Window>().Count(w=>w.Title=="Faemyr — Ayarlar")==1,"Opening settings again reuses the open window");
   Check(!Field<AudioEngine>(window,"audio").DeviceStarted,"Settings window tests never open audio output");
   dialog=Field<Window?>(window,"settingsWindow");Exception? closing=null;try{window.Close();}catch(Exception ex){closing=ex;}window=null;
   Check(closing==null&&!dialog!.IsVisible&&!Application.Current.Windows.OfType<Window>().Any(w=>w.Title=="Faemyr — Ayarlar"),"Closing the player with settings open closes both without errors",new{closing=closing?.Message});
  }
  finally{window?.Close();}
  await File.WriteAllTextAsync(Path.Combine(directory,"settings-window-results.json"),JsonSerializer.Serialize(new{version=AppBrand.Version,passed=allPassed,results},new JsonSerializerOptions{WriteIndented=true}));
  if(!allPassed)throw new Exception("Settings window tests failed; see settings-window-results.json");
 }
}
