using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Faemyr;
public sealed record UpdateInfo(Version Version,string Tag,string PageUrl,string? SetupUrl,string? SetupName,long SetupBytes,string? SumsUrl)
{
 // The portable ZIP of the same release, used to update a portable copy in place.
 public string? PortableUrl{get;init;}
 public string? PortableName{get;init;}
 public long PortableBytes{get;init;}
}
public sealed class UpdatePreferences
{
 public bool AutoCheck{get;set;}=true;
 public DateTimeOffset LastCheck{get;set;}
 public string? Latest{get;set;}
 public string? Skipped{get;set;}
 public static string Path=>System.IO.Path.Combine(Paths.Data,"update-settings.json");
 public static UpdatePreferences Load()=>PlayerJson.Read<UpdatePreferences>(Path)??new();
 public void Save()=>PlayerJson.Write(Path,this);
}
// Asks GitHub for the newest Windows release, at most once a day and only when the
// user allows it. Only the release list is requested; nothing about the user,
// the library or the computer is sent. A setup is downloaded only on request
// and run only after its SHA-256 matches the release's SHA256SUMS.txt.
public static class UpdateChecker
{
 public const string Repository="berkcankara/FAEMYR";
 // The repository also carries macOS releases, so "latest" may have no
 // Windows setup; the recent releases are listed and filtered instead.
 public static string ReleasesApi=>$"https://api.github.com/repos/{Repository}/releases?per_page=30";
 public const string SetupSuffix="-Windows-x64-Setup.exe";
 public static string ReleasesPage=>$"https://github.com/{Repository}/releases/latest";
 // Tests replace the network.
 public static Func<HttpMessageHandler>? HandlerFactory{get;set;}
 static HttpClient Client(TimeSpan timeout)
 {
  var client=HandlerFactory is {} factory?new HttpClient(factory(),true):new HttpClient();client.Timeout=timeout;
  // A generic client name, as GitHub requires one; no personal details.
  client.DefaultRequestHeaders.UserAgent.ParseAdd("Faemyr-update-check");client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");return client;
 }
 public static bool InstalledWithSetup=>IsSetupInstall(AppContext.BaseDirectory);
 public static bool IsSetupInstall(string folder)=>File.Exists(System.IO.Path.Combine(folder,"unins000.exe"));
 public static Version Current=>Parse(AppBrand.Version)??new Version(0,0,0);
 public static Version? Parse(string? tag)
 {
  if(string.IsNullOrWhiteSpace(tag))return null;string text=tag.Trim().TrimStart('v','V');int cut=text.IndexOfAny(['-','+',' ']);if(cut>0)text=text[..cut];
  return Version.TryParse(text,out var version)?new Version(version.Major,version.Minor,Math.Max(0,version.Build)):null;
 }
 public static bool IsNewer(Version candidate,Version current)=>candidate>current;
 // Null when there is nothing newer for Windows; throws on network or format problems.
 public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct=default)
 {
  using var client=Client(TimeSpan.FromSeconds(15));
  using var response=await client.GetAsync(ReleasesApi,ct);response.EnsureSuccessStatusCode();
  await using var stream=await response.Content.ReadAsStreamAsync(ct);using var json=await JsonDocument.ParseAsync(stream,cancellationToken:ct);
  if(json.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("The release list is not a list.");
  UpdateInfo? best=null;var current=Current;
  foreach(var release in json.RootElement.EnumerateArray())
   if(Windows(release) is {} info&&IsNewer(info.Version,current)&&(best==null||info.Version>best.Version))best=info;
  return best;
 }
 // A published, final release with a Windows setup from the project's own
 // downloads; anything else (drafts, pre-releases, macOS-only releases,
 // unrecognised tags, foreign hosts) is not a Windows update.
 static UpdateInfo? Windows(JsonElement release)
 {
  if(release.ValueKind!=JsonValueKind.Object)return null;
  if(release.TryGetProperty("draft",out var draft)&&draft.ValueKind!=JsonValueKind.False||release.TryGetProperty("prerelease",out var pre)&&pre.ValueKind!=JsonValueKind.False)return null;
  string tag=release.TryGetProperty("tag_name",out var t)&&t.ValueKind==JsonValueKind.String?t.GetString()??"":"";
  if(Parse(tag) is not {} version)return null;
  string page=release.TryGetProperty("html_url",out var url)&&url.ValueKind==JsonValueKind.String?url.GetString()??ReleasesPage:ReleasesPage;
  string? setupUrl=null,setupName=null,sumsUrl=null,zipUrl=null,zipName=null;long setupBytes=0,zipBytes=0;
  if(release.TryGetProperty("assets",out var assets)&&assets.ValueKind==JsonValueKind.Array)
   foreach(var asset in assets.EnumerateArray())
   {
    if(asset.ValueKind!=JsonValueKind.Object||!asset.TryGetProperty("name",out var n)||!asset.TryGetProperty("browser_download_url",out var l))continue;
    string name=n.GetString()??"",link=l.GetString()??"";
    // Only the project's own GitHub downloads (the repository may be renamed).
    if(!link.StartsWith("https://github.com/"+Repository.Split('/')[0]+"/",StringComparison.OrdinalIgnoreCase))continue;
    if(name.EndsWith(SetupSuffix,StringComparison.OrdinalIgnoreCase)){setupUrl=link;setupName=name;setupBytes=asset.TryGetProperty("size",out var size)&&size.ValueKind==JsonValueKind.Number?size.GetInt64():0;}
    else if(name.EndsWith(PortableSuffix,StringComparison.OrdinalIgnoreCase)){zipUrl=link;zipName=name;zipBytes=asset.TryGetProperty("size",out var size)&&size.ValueKind==JsonValueKind.Number?size.GetInt64():0;}
    else if(name.Equals("SHA256SUMS.txt",StringComparison.OrdinalIgnoreCase))sumsUrl=link;
   }
  return setupUrl==null?null:new(version,tag,page,setupUrl,setupName,setupBytes,sumsUrl){PortableUrl=zipUrl,PortableName=zipName,PortableBytes=zipBytes};
 }
 public const string PortableSuffix="-Windows-x64-Portable.zip";
 // Downloads the setup to a private temporary folder and checks it against
 // SHA256SUMS.txt from the same release. Throws if anything does not match.
 public static Task<string> DownloadAsync(UpdateInfo update,IProgress<double>? progress=null,CancellationToken ct=default)
 {
  if(update.SetupUrl==null||update.SetupName==null||update.SumsUrl==null)throw new InvalidOperationException("This release has no Windows setup with a checksum.");
  return DownloadVerifiedAsync(update.SetupUrl,update.SetupName,update.SetupBytes,update.SumsUrl,progress,ct);
 }
 // The same for the portable ZIP.
 public static Task<string> DownloadPortableAsync(UpdateInfo update,IProgress<double>? progress=null,CancellationToken ct=default)
 {
  if(update.PortableUrl==null||update.PortableName==null||update.SumsUrl==null)throw new InvalidOperationException("This release has no portable Windows ZIP with a checksum.");
  return DownloadVerifiedAsync(update.PortableUrl,update.PortableName,update.PortableBytes,update.SumsUrl,progress,ct);
 }
 // Tests point downloads and unpacking at their own folder.
 public static string? DownloadFolderOverride{get;set;}
 public static string DownloadFolder=>DownloadFolderOverride??System.IO.Path.Combine(System.IO.Path.GetTempPath(),"Faemyr-update");
 static async Task<string> DownloadVerifiedAsync(string url,string name,long bytes,string sumsUrl,IProgress<double>? progress,CancellationToken ct)
 {
  if(name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars())>=0)throw new InvalidDataException("The download has an invalid file name.");
  using var client=Client(TimeSpan.FromMinutes(10));
  string sums=await client.GetStringAsync(sumsUrl,ct);
  string expected=sums.Split('\n').Select(line=>line.Trim().Split(' ',2,StringSplitOptions.RemoveEmptyEntries)).Where(p=>p.Length==2&&p[1].Trim().TrimStart('*').Equals(name,StringComparison.OrdinalIgnoreCase)).Select(p=>p[0].ToLowerInvariant()).FirstOrDefault()??throw new InvalidDataException($"{name} is not listed in SHA256SUMS.txt.");
  string folder=DownloadFolder;Directory.CreateDirectory(folder);
  string target=System.IO.Path.Combine(folder,name),temp=target+".part";
  using(var response=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct))
  {
   response.EnsureSuccessStatusCode();long total=response.Content.Headers.ContentLength??bytes;
   await using var input=await response.Content.ReadAsStreamAsync(ct);await using var output=File.Create(temp);
   var buffer=new byte[81920];long done=0;int read;
   while((read=await input.ReadAsync(buffer,ct))>0){await output.WriteAsync(buffer.AsMemory(0,read),ct);done+=read;if(total>0)progress?.Report((double)done/total);}
  }
  string actual;using(var file=File.OpenRead(temp))actual=Convert.ToHexString(await SHA256.HashDataAsync(file,ct)).ToLowerInvariant();
  if(actual!=expected){File.Delete(temp);throw new InvalidDataException($"The downloaded {name} does not match its published checksum; it was deleted.");}
  File.Move(temp,target,true);return target;
 }
}
