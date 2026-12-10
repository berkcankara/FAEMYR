using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace Faemyr;
// Updates started from inside Faemyr.
//
// A copy installed with the setup downloads the new setup, checks it against the
// release's SHA256SUMS.txt and runs it silently; the setup closes Faemyr, keeps
// the data folder and, given /RELAUNCH, opens Faemyr again.
//
// A portable copy downloads the portable ZIP, checks it the same way and unpacks
// it into a temporary folder. The new Faemyr.exe from there waits for this one to
// exit and then replaces the program files in place: only files that the new
// version ships are moved aside, so the data folder and anything else the user
// keeps beside Faemyr is never touched. If anything fails, the old files are put
// back. The moved-aside files are deleted on the next successful start.
public static class AppUpdater
{
 public enum Method{Setup,Portable,Page}
 public const string PreviousFolder=".faemyr-previous";
 public const string ApplyArgument="--apply-update";
 public static readonly string[] SetupArguments=["/SP-","/SILENT","/SUPPRESSMSGBOXES","/NORESTART","/CLOSEAPPLICATIONS","/RELAUNCH"];
 // How this copy of Faemyr can take the update.
 public static Method For(UpdateInfo update,string folder)
 {
  if(update.SumsUrl==null)return Method.Page;
  if(UpdateChecker.IsSetupInstall(folder))return update.SetupUrl!=null?Method.Setup:Method.Page;
  return update.PortableUrl!=null&&CanWrite(folder)?Method.Portable:Method.Page;
 }
 static bool CanWrite(string folder)
 {
  try{string probe=Path.Combine(folder,".faemyr-write-test-"+Guid.NewGuid().ToString("N"));using(File.Create(probe,1,FileOptions.DeleteOnClose)){}return true;}
  catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
 }
 public static ProcessStartInfo SetupStart(string setup)
 {
  var start=new ProcessStartInfo(setup){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(setup)!};
  start.Arguments=string.Join(' ',SetupArguments);return start;
 }
 // Unpacks the checked ZIP and returns the folder that holds the new Faemyr.exe.
 public static string Unpack(string zip,Version version)
 {
  string root=Path.Combine(UpdateChecker.DownloadFolder,"portable-"+version.ToString(3));
  if(Directory.Exists(root))Directory.Delete(root,true);Directory.CreateDirectory(root);
  string full=Path.GetFullPath(root)+Path.DirectorySeparatorChar;
  using(var archive=ZipFile.OpenRead(zip))
   foreach(var entry in archive.Entries)
   {
    string destination=Path.GetFullPath(Path.Combine(root,entry.FullName));
    if(!destination.StartsWith(full,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("The update archive contains a path outside its folder.");
    if(entry.FullName.EndsWith('/')||entry.FullName.EndsWith('\\')){Directory.CreateDirectory(destination);continue;}
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);entry.ExtractToFile(destination,true);
   }
  string app=Path.Combine(root,"Faemyr");
  if(!File.Exists(Path.Combine(app,AppBrand.Executable))||!File.Exists(Path.Combine(app,"Faemyr.dll")))throw new InvalidDataException("The update archive does not contain Faemyr.");
  if(Directory.Exists(Path.Combine(app,"data")))throw new InvalidDataException("The update archive contains a data folder.");
  string? shipped=FileVersionInfo.GetVersionInfo(Path.Combine(app,"Faemyr.dll")).ProductVersion;
  if(UpdateChecker.Parse(shipped) is not {} found||found!=version)throw new InvalidDataException($"The update archive holds Faemyr {shipped}, not {version.ToString(3)}.");
  return app;
 }
 // The command the unpacked Faemyr runs to replace this copy after it exits.
 public static ProcessStartInfo PortableStart(string unpacked,string target,int waitFor)
 {
  var start=new ProcessStartInfo(Path.Combine(unpacked,AppBrand.Executable)){UseShellExecute=false,WorkingDirectory=unpacked};
  start.ArgumentList.Add(ApplyArgument);start.ArgumentList.Add(target);start.ArgumentList.Add(waitFor.ToString());
  // The helper reads the user's language and writes its log where this copy does.
  start.Environment["FAEMYR_DATA_DIRECTORY"]=Paths.Data;
  start.Environment["FAEMYR_UPDATE_KEEP_DATA_VARIABLE"]=Environment.GetEnvironmentVariable("FAEMYR_DATA_DIRECTORY") is {Length:>0}?"1":"0";
  return start;
 }
 // Tests make a copy fail part-way to prove the rollback.
 internal static Func<string,bool>? FailCopy{get;set;}
 // Replaces the program files in target with those in source. Returns normally
 // only when every file is in place; on failure the old files are restored first.
 public static void Apply(string source,string target)
 {
  source=Path.GetFullPath(source);target=Path.GetFullPath(target);
  if(!File.Exists(Path.Combine(source,AppBrand.Executable)))throw new InvalidDataException("The new version is incomplete.");
  if(!File.Exists(Path.Combine(target,AppBrand.Executable)))throw new InvalidDataException("The folder to update is not a Faemyr folder.");
  if(string.Equals(source.TrimEnd('\\'),target.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("The new version cannot replace itself.");
  string previous=Path.Combine(target,PreviousFolder);
  if(Directory.Exists(previous))Directory.Delete(previous,true);
  Directory.CreateDirectory(previous);
  // File by file, like the setup: only what the new version ships is replaced,
  // so files the user added anywhere (also inside tools) stay where they are.
  var files=Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories).Select(f=>Path.GetRelativePath(source,f))
   .Where(r=>!Under(r,"data")&&!Under(r,PreviousFolder)).ToList();
  var moved=new List<string>();var placed=new List<string>();var created=new List<string>();
  try
  {
   foreach(string file in files)
   {
    string old=Path.Combine(target,file);
    if(File.Exists(old)){string aside=Path.Combine(previous,file);Directory.CreateDirectory(Path.GetDirectoryName(aside)!);File.Move(old,aside);moved.Add(file);}
   }
   foreach(string file in files)
   {
    string to=Path.Combine(target,file);string folder=Path.GetDirectoryName(to)!;
    if(!Directory.Exists(folder)){for(string? f=folder;f!=null&&!Directory.Exists(f)&&f.Length>target.Length;f=Path.GetDirectoryName(f))created.Add(f);Directory.CreateDirectory(folder);}
    if(FailCopy?.Invoke(to)==true)throw new IOException("Simulated copy failure: "+to);
    File.Copy(Path.Combine(source,file),to,false);placed.Add(file);
   }
  }
  catch
  {
   // Put everything back as it was.
   foreach(string file in placed)try{File.Delete(Path.Combine(target,file));}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
   foreach(string file in moved)File.Move(Path.Combine(previous,file),Path.Combine(target,file),true);
   foreach(string folder in created.OrderByDescending(f=>f.Length))try{if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
   try{Directory.Delete(previous,true);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
   throw;
  }
 }
 static bool Under(string relative,string top)=>relative.Equals(top,StringComparison.OrdinalIgnoreCase)||relative.StartsWith(top+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
 // Runs in the unpacked Faemyr: wait for the old copy, swap, open the result.
 public static int RunApply(string target,int waitFor,bool relaunch)
 {
  try{using var old=Process.GetProcessById(waitFor);if(!old.WaitForExit(60000))throw new TimeoutException("Faemyr did not close.");}
  catch(ArgumentException){}catch(InvalidOperationException){}
  int code=0;
  try{Apply(AppContext.BaseDirectory,target);}
  catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or TimeoutException)
  {
   code=1;ErrorLog.Write("Update",ex);
   if(relaunch)System.Windows.MessageBox.Show(L.T("Güncelleme tamamlanamadı; Faemyr'in önceki sürümü olduğu gibi duruyor. Ayrıntılar hata günlüğünde.")+"\n\n"+ex.Message,"Faemyr",System.Windows.MessageBoxButton.OK,System.Windows.MessageBoxImage.Warning);
  }
  if(relaunch)
  {
   var start=new ProcessStartInfo(Path.Combine(target,AppBrand.Executable)){UseShellExecute=false,WorkingDirectory=target};
   if(Environment.GetEnvironmentVariable("FAEMYR_UPDATE_KEEP_DATA_VARIABLE")!="1")start.Environment.Remove("FAEMYR_DATA_DIRECTORY");
   start.Environment.Remove("FAEMYR_UPDATE_KEEP_DATA_VARIABLE");
   try{Process.Start(start);}catch(System.ComponentModel.Win32Exception ex){ErrorLog.Write("Update restart",ex);code=1;}
  }
  return code;
 }
 // After a successful start: remove the old program files and the unpacked copy.
 public static void CleanUp(string folder)
 {
  foreach(string path in new[]{Path.Combine(folder,PreviousFolder)}.Concat(Directory.Exists(UpdateChecker.DownloadFolder)?Directory.EnumerateDirectories(UpdateChecker.DownloadFolder,"portable-*"):[]))
   try{if(Directory.Exists(path))Directory.Delete(path,true);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
 }
}
