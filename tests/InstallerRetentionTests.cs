using System;using System.IO;using System.Linq;using System.Collections.Generic;
namespace ServiceTool {
 internal static class InstallerRetentionTests {
  static int count;static void Check(bool yes,string s){if(!yes)throw new Exception(s);count++;}
  static int Main(){string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"retention-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);try{
   string parent=Path.Combine(root,".bars-resume"),empty=Path.Combine(parent,new string('A',32)),partial=Path.Combine(parent,new string('B',32));Directory.CreateDirectory(empty);Directory.CreateDirectory(partial);File.WriteAllText(Path.Combine(partial,"download.part"),"incomplete");SoftwarePartialDownload.CleanupEmptyCache(empty,_=>{});Check(!Directory.Exists(empty)&&File.Exists(Path.Combine(partial,"download.part")),"Empty cache removed; genuine resumable data retained");File.Delete(Path.Combine(partial,"download.part"));SoftwarePartialDownload.CleanupEmptyCache(partial,_=>{});Check(!Directory.Exists(parent),"No empty resume root remains");
   string stale=Path.Combine(parent,new string('C',32)),fresh=Path.Combine(parent,new string('D',32)),trigger=Path.Combine(parent,new string('E',32));Directory.CreateDirectory(stale);Directory.CreateDirectory(fresh);Directory.CreateDirectory(trigger);File.WriteAllBytes(Path.Combine(stale,"download.lock"),new byte[0]);Directory.SetLastWriteTimeUtc(stale,DateTime.UtcNow.AddHours(-1));SoftwarePartialDownload.CleanupEmptyCache(trigger,_=>{});Check(!Directory.Exists(stale)&&Directory.Exists(fresh),"Legacy empty lock removed; concurrently created cache retained");Directory.Delete(fresh);Directory.Delete(parent);
   string samples=Environment.GetEnvironmentVariable("BARS_RETENTION_SAMPLES");if(!String.IsNullOrEmpty(samples)){
    string area=Path.Combine(root,"_libraries","Microsoft .NET",".NET 10");Directory.CreateDirectory(area);foreach(string source in Directory.GetFiles(samples,"*.exe"))File.Copy(source,Path.Combine(area,Path.GetFileName(source)));
    string latest=Path.Combine(area,"dotnet-runtime-10.0.16-win-x64.exe"),old=Path.Combine(area,"dotnet-runtime-10.0.15-win-x64.exe"),peer=Path.Combine(area,"aspnetcore-runtime-10.0.15-win-x64.exe");var package=LibraryDiscovery.Describe(latest,"Microsoft .NET\\"+Path.GetFileName(latest));var pending=new InstallerRetention.Pending{File=latest,Hash=SoftwareCatalog.Hash(latest),Id=LibraryDiscovery.Id(package),Version=package.Version};
    string prefix="/_libraries/Microsoft .NET/.NET 10/";
    Check(BundleMaintenance.HasVersionSibling(root,new BundleRemoteFile{Path=prefix+Path.GetFileName(old)},true,System.Threading.CancellationToken.None),"A newer local version blocks downgrade");
    Check(BundleMaintenance.HasVersionSibling(root,new BundleRemoteFile{Path=prefix+Path.GetFileName(latest)},false,System.Threading.CancellationToken.None),"Already downloaded installer detects stale siblings");
    Check(InstallerRetention.CleanupDotNet(pending,_=>{}),"Verified replacement cleanup succeeds");Check(!File.Exists(old)&&File.Exists(latest)&&File.Exists(peer),"Only older matching runtime removed; ASP.NET family preserved");
    File.Copy(Path.Combine(samples,Path.GetFileName(old)),old);pending.Hash=new string('0',64);Check(!InstallerRetention.CleanupDotNet(pending,_=>{})&&File.Exists(old),"Changed replacement cannot trigger deletion");pending.Hash=SoftwareCatalog.Hash(latest);
    using(var locked=new FileStream(old,FileMode.Open,FileAccess.Read,FileShare.None)){Check(!InstallerRetention.CleanupDotNet(pending,_=>{})&&File.Exists(old),"Locked active installer retained for retry");}
    Check(InstallerRetention.CleanupDotNet(pending,_=>{})&&!File.Exists(old),"Retry after queue release removes previous installer");
   }
   Console.WriteLine("PASS "+count+" installer retention and temporary-cache assertions; isolated copies only");return 0;
  }finally{Directory.Delete(root,true);}}
 }
}
