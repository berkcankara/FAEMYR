#if UPDATE_INTEGRATION_TEST
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Faemyr;

internal static class UpdateDownloadIntegrationTests
{
 const string Tag="v1.0.3";
 const string Name="Faemyr-1.0.3-Windows-x64-Setup.exe";
 const string BaseUrl="https://github.com/"+UpdateChecker.Repository+"/releases/download/"+Tag+"/";
 static readonly byte[] Payload=Encoding.ASCII.GetBytes("Faemyr download integration fixture");
 static readonly byte[] Manifest=Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(Payload))+"  "+Name+"\n");
 static readonly UpdateInfo Update=new(new Version(1,0,3),Tag,"",BaseUrl+Name,Name,Payload.Length,BaseUrl+"SHA256SUMS.txt"){SignatureUrl=BaseUrl+UpdateSignature.FileName};
 // A throwaway key that only this fixture run trusts.
 static readonly ECDsa ReleaseKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
 static readonly byte[] Signature=Encoding.ASCII.GetBytes(UpdateSignature.Sign(Tag,Manifest,ReleaseKey));

 internal static async Task Run()
 {
  using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
  using var server=new TcpListener(IPAddress.Loopback,0);
  server.Start();
  using var handler=new LoopbackHandler(((IPEndPoint)server.LocalEndpoint).Port);
  UpdateChecker.HandlerFactory=()=>handler;
  UpdateSignature.TrustedKeysOverride=[Convert.ToBase64String(ReleaseKey.ExportSubjectPublicKeyInfo())];
  var jobs=Enumerable.Range(0,5).Select(_=>Serve(server,deadline.Token)).ToArray();
  try
  {
   await Fails("drop",false,deadline.Token);
   await Fails("cancel",true,deadline.Token);
   TimeSpan idle=UpdateChecker.IdleTimeout;
   try{UpdateChecker.IdleTimeout=TimeSpan.FromMilliseconds(350);await Fails("timeout",false,deadline.Token);}
   finally{UpdateChecker.IdleTimeout=idle;}
   var both=await Task.WhenAll(
    UpdateChecker.DownloadAsync(Update,ct:deadline.Token),UpdateChecker.DownloadAsync(Update,ct:deadline.Token));
   if(both[0]==both[1]||both.Any(path=>!File.ReadAllBytes(path).SequenceEqual(Payload)))
    throw new IOException("Concurrent downloads did not produce two complete independent assets.");
   foreach(string path in both)UpdateChecker.DiscardWorkspace(Path.GetDirectoryName(path));
   AssertNoParts();
  }
  finally
  {
   deadline.Cancel();server.Stop();
   try{await Task.WhenAll(jobs);}catch(OperationCanceledException){}
   UpdateChecker.HandlerFactory=null;UpdateSignature.TrustedKeysOverride=null;
  }
 }

 static async Task Fails(string mode,bool cancel,CancellationToken deadline)
 {
  using var stop=CancellationTokenSource.CreateLinkedTokenSource(deadline);
  string testName=mode+"-"+Name;
  LoopbackHandler.Mode=mode;
  try
  {
   await UpdateChecker.DownloadAsync(Update,new DownloadProgress(()=>{if(cancel)stop.Cancel();}),stop.Token);
   throw new InvalidOperationException(testName+" unexpectedly succeeded.");
  }
  catch(OperationCanceledException)when(cancel&&stop.IsCancellationRequested&&!deadline.IsCancellationRequested){}
  catch(IOException)when(!cancel&&!deadline.IsCancellationRequested){}
  catch(HttpRequestException)when(!cancel&&!deadline.IsCancellationRequested){}
  finally{LoopbackHandler.Mode="success";}
  AssertNoParts();
 }

 static void AssertNoParts()
 {
  if(Directory.EnumerateFiles(UpdateChecker.DownloadFolder,"*.part",SearchOption.AllDirectories).Any())
   throw new IOException("An interrupted download left a partial file.");
 }

 sealed class DownloadProgress(Action onProgress):IProgress<double>
 {
  public void Report(double value)=>onProgress();
 }

 sealed class LoopbackHandler(int port):DelegatingHandler(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false})
 {
  internal static string Mode="success";
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
  {
   request.RequestUri=new Uri($"http://127.0.0.1:{port}/{Mode}/{Path.GetFileName(request.RequestUri!.AbsolutePath)}");
   return base.SendAsync(request,token);
  }
 }

 static async Task Serve(TcpListener server,CancellationToken token)
 {
  try
  {
   while(true)
   {
    using var peer=await server.AcceptTcpClientAsync(token);
    await using var stream=peer.GetStream();
    using var request=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
    string line=await request.ReadLineAsync(token)??"";
    while(await request.ReadLineAsync(token) is {Length:>0}){}
    bool signature=line.Contains(UpdateSignature.FileName,StringComparison.Ordinal);
    bool sums=signature||line.Contains("SHA256SUMS.txt",StringComparison.Ordinal);
    byte[] content=signature?Signature:sums?Manifest:Payload;
    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n"),token);
    bool stop=!sums&&(line.Contains("/cancel/")||line.Contains("/timeout/"));
    int length=stop||!sums&&line.Contains("/drop/")?4:content.Length;
    await stream.WriteAsync(content.AsMemory(0,length),token);
    if(stop)await Task.Delay(Timeout.Infinite,token);
   }
  }
  catch(Exception ex)when(token.IsCancellationRequested&&ex is OperationCanceledException or SocketException or ObjectDisposedException){}
 }
}
#endif
