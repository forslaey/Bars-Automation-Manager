using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
namespace ServiceTool
{
 internal static class BundleTransportTests
 {
  static int count;
  static void Check(bool ok,string name){count++;if(!ok)throw new Exception(name);}
  static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
  [STAThread] static int Main()
  {
   try
   {
    foreach(string mode in new[]{"full","range","ignore","retry","short","malformed","bad","bars"})Run(mode);
    CheckLocalLock();
    Console.WriteLine("PASS: "+count+" loopback transport checks (full, resume, ignored Range, retry, bad hash). No installers.");return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void CheckLocalLock()
  {
   string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"transport-lock-"+Guid.NewGuid().ToString("N"));
   var file=new BundleRemoteFile {Path="/fixture.bin",Size=2,TransferId="locked"};
   string cache=SoftwarePartialDownload.Cache(root,String.Join("|",file.Path,file.TransferId,file.Size));
   Directory.CreateDirectory(cache);
   int requests=0, retries=0;
   var transfer=new BundleTransfer((item,token)=>{requests++;return new Uri("http://127.0.0.1:1/fixture");});
   using(var handle=File.Open(Path.Combine(cache,"download.lock"),FileMode.Create,FileAccess.ReadWrite,FileShare.None))
   {
    bool localFailure=false;
    try
    {
     transfer.Download(file,root,null,_=>{},CancellationToken.None,null,
      stage=>{if(stage.StartsWith("Повтор")||stage=="Ожидание повтора")retries++;});
    }
    catch(IOException error) { localFailure=!(error is BundleTransientException)&&BundleTransfer.IsLocalStorageFailure(error); }
    Check(localFailure&&requests==0&&retries==0,"A locked local cache stops without network requests or retries");
   }
  }

  static void Run(string mode)
  {
   byte[] data=Enumerable.Range(0,65536).Select(i=>(byte)(i%251)).ToArray();
   string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"transport-"+mode+"-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
   var file=new BundleRemoteFile {Path=mode=="bars"?"/_soft/_Bars/Agents/fixture.bin":"/fixture.bin",Size=data.Length,Sha256=Hash(data)};
   string previousHash=null;
   if(mode=="bars")
   {
    string original=BundleFolders.PackageDestination(root,file.Path);
    Directory.CreateDirectory(Path.GetDirectoryName(original));
    File.WriteAllText(original,"old agent");
    previousHash=YandexBundleSource.Hash(original,CancellationToken.None);
   }
   var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;int requests=0;
   var server=Task.Run(()=>{
    int needed=mode=="bad"?4:mode=="retry"||mode=="short"||mode=="malformed"?2:1;
    for(int n=0;n<needed;n++)using(var client=listener.AcceptTcpClient())using(var stream=client.GetStream())
    {
     requests++;string headers="";int b;while((b=stream.ReadByte())>=0){headers+=(char)b;if(headers.EndsWith("\r\n\r\n"))break;}
     bool retry=mode=="retry"&&n==0;int offset=mode=="range"||mode=="malformed"&&n==0?12000:mode=="short"&&n>0?12000:0;
     if(mode=="range")Check(headers.IndexOf("Range: bytes=12000-",StringComparison.OrdinalIgnoreCase)>=0,"Range header");
     string response=retry?"HTTP/1.1 503 Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n":"HTTP/1.1 "+(offset>0?"206 Partial Content":"200 OK")+"\r\nContent-Length: "+(data.Length-offset)+"\r\n"+(offset>0?"Content-Range: bytes "+offset+"-"+(data.Length-1)+"/"+(mode=="malformed"?data.Length+1:data.Length)+"\r\n":"")+"Connection: close\r\n\r\n";
     byte[] prefix=System.Text.Encoding.ASCII.GetBytes(response);stream.Write(prefix,0,prefix.Length);
     if(!retry){byte[] body=(byte[])data.Clone();if(mode=="bad")body[0]^=1;stream.Write(body,offset,mode=="short"&&n==0?12000:body.Length-offset);}
    }
   });
   try
   {
    if(mode=="range"||mode=="ignore"||mode=="malformed"){string part=BundleTransfer.PartPath(root,file);Directory.CreateDirectory(Path.GetDirectoryName(part));File.WriteAllBytes(part,data.Take(12000).ToArray());}
    bool failed=false;long network=0,lastProgress=0;bool earlyComplete=false;
    try{new BundleTransfer((f,t)=>new Uri("http://127.0.0.1:"+port+"/fixture")).Download(file,root,previousHash,x=>{lastProgress=x;if(x==file.Size&&!File.Exists(BundleFolders.PackageDestination(root,file.Path)))earlyComplete=true;},CancellationToken.None,n=>network+=n,null);}catch(IOException){failed=true;}
    Check(server.Wait(10000),"Server completed");
    string target=BundleFolders.PackageDestination(root,file.Path);
    if(mode=="bad")Check(failed&&!File.Exists(target),"Invalid content not published");
    else{Check(!failed&&File.Exists(target),"Published "+mode);Check((mode=="bars" || Path.GetDirectoryName(target)==Path.Combine(root,"_libraries"))&&BundlePublication.Matches(root,file,CancellationToken.None),"Saves and validates the same local package path");Check(YandexBundleSource.Hash(target,CancellationToken.None)==file.Sha256,"Verified "+mode);}
    Check(!earlyComplete,"No completion before verified publication");if(!failed){Check(lastProgress==file.Size,"Final progress complete");Check(network==data.Length-(mode=="range"?12000:0),"Network bytes exclude resumed prefix");}
    if(mode=="bars")
      Check(File.ReadAllText(Path.Combine(root,"_история Барс",previousHash.ToUpperInvariant(),"fixture.bin"))=="old agent","Cloud download keeps the previous same-name Bars agent");
    if(mode=="short")Check(requests==2,"Short response resumed automatically");
    if(mode=="malformed")Check(requests==2,"A malformed range triggers a clean request from zero");
    if(mode=="retry")Check(requests==2,"Retry count");
   }finally{listener.Stop();}
  }
 }
}
