using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
namespace ServiceTool
{
 internal sealed class DotNetUpdate
 {
  internal LibraryPackage Local;
  internal string Version,Url,Hash,FileName,SupportInfo;
  internal bool Newer {get{return LibraryVersions.Compare(Version,Local.Version)>0;}}
 }
 internal static class DotNetUpdates
 {
  private static readonly Regex Prerelease = new Regex(@"^\d+\.\d+\.\d+-(rc|preview)\.(?:\d+\.)*\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
  internal static bool Supported(LibraryPackage p)
  {
   Version version;
   return p.Kind == LibraryKind.DotNet && !String.IsNullOrEmpty(p.Version) &&
      Version.TryParse(p.Version.Split('-')[0], out version) && (!p.Preview || Prerelease.IsMatch(p.Version)) &&
      (p.Architecture == "x86" || p.Architecture == "x64") &&
      (p.RuntimeFamily == "Microsoft.NETCore.App" || p.RuntimeFamily == "Microsoft.AspNetCore.App");
  }
  internal static string MissingVersion(LibraryPackage p)
  {
   var channel = new Version(p.Version.Split('-')[0]);
   return channel.Major + "." + channel.Minor + ".0" + (p.Preview ? "-preview.0" : "");
  }
  static Dictionary<string,object> Obj(object x){return (Dictionary<string,object>)x;}
  internal static List<DotNetUpdate> Parse(string json,IEnumerable<LibraryPackage> packages)
  {
   var serializer=new JavaScriptSerializer {MaxJsonLength=32*1024*1024};var root=Obj(serializer.DeserializeObject(json));var output=new List<DotNetUpdate>();
   foreach(var p in packages.Where(Supported)){
    Version local=new Version(p.Version.Split('-')[0]);string channel=local.Major+"."+local.Minor;if(Convert.ToString(root["channel-version"])!=channel)continue;
    foreach(var release in ((object[])root["releases"])){
     var r=Obj(release);object component;if(!r.TryGetValue(p.RuntimeFamily=="Microsoft.NETCore.App"?"runtime":"aspnetcore-runtime",out component))continue;
     var c=Obj(component);string version=Convert.ToString(c["version"]);Version number;if(!Version.TryParse(version.Split('-')[0],out number)||(p.Preview?!Prerelease.IsMatch(version):version.Contains("-"))||number.Major!=local.Major||number.Minor!=local.Minor)continue;
     foreach(var item in (object[])c["files"]){var f=Obj(item);string rid="win-"+p.Architecture;string name=Convert.ToString(f["name"]);
      if(Convert.ToString(f["rid"])!=rid||!name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||name.IndexOf("hosting",StringComparison.OrdinalIgnoreCase)>=0)continue;
      string prefix=p.RuntimeFamily=="Microsoft.NETCore.App"?"dotnet-runtime-":"aspnetcore-runtime-";if(!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
      string url=Convert.ToString(f["url"]),hash=Convert.ToString(f["hash"]);ValidateUrl(url);
      if(hash.Length!=128||!hash.All(Uri.IsHexDigit))throw new InvalidDataException("Некорректная контрольная сумма Microsoft");
      var candidate=new DotNetUpdate {Local=p,Version=version,Url=url,Hash=hash,FileName=prefix+version+"-"+rid+".exe",SupportInfo=Support(root)};
      var old=output.FirstOrDefault(x=>x.Local.Id==p.Id);if(old==null)output.Add(candidate);else if(LibraryVersions.Compare(version,old.Version)>0){output.Remove(old);output.Add(candidate);}
     }
    }
   }return output;
  }
  static string Support(Dictionary<string,object> root){Func<string,string> get=k=>root.ContainsKey(k)?Convert.ToString(root[k]):"Нет сведений";string type=get("release-type");string phase=get("support-phase");return "Тип выпуска: "+(type=="lts"?"Долгосрочная поддержка (LTS)":type=="sts"?"Стандартная поддержка (STS)":type)+"\r\nПоследняя дата выпуска: "+get("latest-release-date")+"\r\nЭтап поддержки: "+(phase=="active"?"Активный":phase=="maintenance"?"Обслуживание":phase=="eol"?"Поддержка завершена":phase=="go-live"?"Go-live":phase)+"\r\nОкончание поддержки: "+get("eol-date");}
  internal static void ValidateUrl(string value){Uri u;if(!Uri.TryCreate(value,UriKind.Absolute,out u)||u.Scheme!="https"||u.Port!=443||u.UserInfo.Length!=0||!(u.Host=="builds.dotnet.microsoft.com"||u.Host=="download.visualstudio.microsoft.com"||u.Host=="dotnetcli.azureedge.net"))throw new InvalidDataException("Неожиданный адрес загрузки Microsoft");}
  private const int MetadataConcurrency = 3;

  static string ReceiveMetadata(string url, int slot, CancellationToken cancel)
  {
   ValidateUrl(url);
   var request = (HttpWebRequest)WebRequest.Create(url);
   request.Timeout = request.ReadWriteTimeout = 20000;
   // Keep the metadata connections separate from installer downloads and the default connection group.
   request.ConnectionGroupName = "Bars.DotNet.Metadata." + slot;
   using (cancel.Register(() => request.Abort()))
   using (var response = (HttpWebResponse)request.GetResponse())
   using (var output = new MemoryStream())
   {
    ValidateUrl(response.ResponseUri.AbsoluteUri);
    using (var input = response.GetResponseStream())
     DownloadTransfer.Copy(input, output, response.ContentLength, 32 * 1024 * 1024,
         cancel.ThrowIfCancellationRequested, null, Path.GetFileName(new Uri(url).AbsolutePath));
    return RustArchiveProjection.MetadataText(output.GetBuffer(), (int)output.Length);
   }
  }

  internal static List<DotNetUpdate> Check(IEnumerable<LibraryPackage> packages,CancellationToken cancel,Action completed=null)
  {
   ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
   return CheckChannels(packages, cancel, completed, ReceiveMetadata);
  }

  internal static List<DotNetUpdate> CheckChannels(IEnumerable<LibraryPackage> packages, CancellationToken cancel,
      Action completed, Func<string, int, CancellationToken, string> receive)
  {
   cancel.ThrowIfCancellationRequested();
   var channels = packages.Where(Supported).GroupBy(p =>
   {
    var version = new Version(p.Version.Split('-')[0]);
    return version.Major + "." + version.Minor;
   }).ToArray();
   var results = new List<DotNetUpdate>[channels.Length];
   int nextChannel = -1;
   var progressGate = new object();
   using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel))
   {
    var workers = Enumerable.Range(0, Math.Min(MetadataConcurrency, channels.Length)).Select(slot => Task.Run(() =>
    {
     try
     {
      int index;
      while ((index = Interlocked.Increment(ref nextChannel)) < channels.Length)
      {
       stop.Token.ThrowIfCancellationRequested();
       var channel = channels[index];
       string url = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/" + channel.Key + "/releases.json";
       results[index] = Parse(receive(url, slot, stop.Token), channel);
       lock (progressGate)
       {
        stop.Token.ThrowIfCancellationRequested();
        if (completed != null) completed();
       }
      }
     }
     catch
     {
      if (stop.IsCancellationRequested) throw new OperationCanceledException(stop.Token);
      stop.Cancel();
      throw;
     }
    }, stop.Token)).ToArray();
    Task.WhenAll(workers).GetAwaiter().GetResult();
   }
   cancel.ThrowIfCancellationRequested();
   return results.SelectMany(channel => channel).ToList();
  }
  internal static bool Download(DotNetUpdate update,string root,CancellationToken cancel,Action<long> progress,Action<TransferProgress> transfer=null,bool preservePreviousInstaller=false,Action<CancellationToken> waitForLibraryPlan=null)
  {
   if(!update.Newer)throw new InvalidOperationException("Обновление не требуется");
   cancel.ThrowIfCancellationRequested();
   root=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
   string old=Path.GetFullPath(Path.Combine(root,update.Local.RelativePath));if(!old.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Путь вне библиотеки");
   string folder=Path.GetDirectoryName(old);
   if(String.IsNullOrEmpty(update.FileName)||Path.GetFileName(update.FileName)!=update.FileName)
    throw new InvalidDataException("Некорректное имя установщика .NET");
   ToolsDeployment.SafePath(folder);
   Directory.CreateDirectory(folder);
   ToolsDeployment.SafePath(folder);
   string destination=Path.Combine(folder,update.FileName),temporary=Path.Combine(folder,".bars-"+Guid.NewGuid().ToString("N")+".exe");
   try{
    ValidateUrl(update.Url);
    string identity=String.Join("|","dotnet",update.FileName,update.Hash);
    SoftwarePartialDownload.Transfer(update.FileName,identity,SoftwarePartialDownload.Cache(folder,identity),temporary,cancel,
        p=>{if(progress!=null)progress(p.Bytes);if(transfer!=null)transfer(p);},null,
        (attempt,offset,etag,read)=>SoftwarePartialDownload.Http(new Uri(update.Url),attempt,offset,etag,read,null,
            uri=>ValidateUrl(uri.AbsoluteUri)),limit:256L*1024*1024,trustedDigest:true);
    using(var output=File.OpenRead(temporary)){
    if(transfer!=null)transfer(new TransferProgress{Stage="Проверяем файл и подпись…",File=update.FileName});
    using(var sha=SHA512.Create())if(!String.Equals(BitConverter.ToString(sha.ComputeHash(output)).Replace("-",""),update.Hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Контрольная сумма SHA-512 не совпадает");
    }
    cancel.ThrowIfCancellationRequested();
    using(var certificate=new System.Security.Cryptography.X509Certificates.X509Certificate2(System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(temporary))){
     string publisher=certificate.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName,false);
     if((publisher!="Microsoft Corporation"&&publisher!=".NET")||!System.Text.RegularExpressions.Regex.IsMatch(certificate.Subject,@"(?:^|,\s*)O=Microsoft Corporation(?:,|$)"))throw new InvalidDataException("Неожиданный подписант .NET");
     SoftwareTrust.Signature(temporary,publisher);
    }
    var described=LibraryDiscovery.Describe(temporary,"Microsoft .NET\\"+update.FileName);
    if(described.Kind!=LibraryKind.DotNet||described.RuntimeFamily!=update.Local.RuntimeFamily||described.Architecture!=update.Local.Architecture||described.Version!=update.Version)throw new InvalidDataException("Метаданные установщика не совпадают с выбранным компонентом");
    cancel.ThrowIfCancellationRequested();
    if(waitForLibraryPlan!=null)waitForLibraryPlan(cancel);
    cancel.ThrowIfCancellationRequested();
    if(File.Exists(destination))throw new IOException("Файл новой версии уже существует: "+destination);
    if(transfer!=null)transfer(new TransferProgress{Stage="Сохраняем проверенный файл…",File=update.FileName});
    File.Move(temporary,destination);
    // Publication is committed first; cancellation never deletes the old installer.
    bool previousRemoved = InstallerRetention.PublishDotNet(described,destination,preservePreviousInstaller);
    described.RelativePath = destination.Substring(root.Length);
    described.Sha256 = SoftwareCatalog.Hash(destination);
    update.Local = described;
    if(transfer!=null)transfer(new TransferProgress{Stage="Готово",File=update.FileName,Complete=true});
    return previousRemoved;
   }finally{if(File.Exists(temporary))try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
  }
  internal static bool IsStagedInstaller(string name)
  {
   Guid stageId;
   return name.Length==42&&name.StartsWith(".bars-",StringComparison.OrdinalIgnoreCase)&&
    name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&Guid.TryParseExact(name.Substring(6,32),"N",out stageId);
  }
  internal static bool CleanupPreviousInstaller(string oldPath,string destination,string expectedHash,CancellationToken cancel,bool preserve)
  {
   if(!File.Exists(oldPath)||String.Equals(oldPath,destination,StringComparison.OrdinalIgnoreCase))return true;
   if(preserve||cancel.IsCancellationRequested)return false;
   try
   {
    using(var old=new FileStream(oldPath,FileMode.Open,FileAccess.Read,FileShare.Read))
     if(!String.Equals(LibraryCancellation.Hash(old,null),expectedHash,StringComparison.OrdinalIgnoreCase))return false;
    if(cancel.IsCancellationRequested)return false;
    File.Delete(oldPath);
    return true;
   }
   catch(IOException){return false;}
   catch(UnauthorizedAccessException){return false;}
  }
 }
}
