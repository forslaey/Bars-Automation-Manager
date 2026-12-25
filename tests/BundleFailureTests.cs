using System;
using System.IO;
using System.Linq;
using System.Threading;
namespace ServiceTool
{
 internal static class BundleFailureTests
 {
  static int count;static string root;

  // Set directory metadata using Windows sharing flags compatible with an active change notification.
  [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, SetLastError=true)]
  static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share,
      IntPtr security, uint disposition, uint flags, IntPtr template);
  [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError=true)]
  static extern bool SetFileTime(Microsoft.Win32.SafeHandles.SafeFileHandle file, IntPtr created, IntPtr accessed, ref long written);
  static void RestoreDirectoryTime(string directory, DateTime timestamp)
  {
   const uint writeAttributes=0x100, shareReadWriteDelete=7, openExisting=3, backupSemantics=0x02000000;
   using (var handle=CreateFile(directory,writeAttributes,shareReadWriteDelete,IntPtr.Zero,openExisting,backupSemantics,IntPtr.Zero))
   {
    long time=timestamp.ToFileTimeUtc();
    if(handle.IsInvalid || !SetFileTime(handle,IntPtr.Zero,IntPtr.Zero,ref time))
     throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
   }
  }
  static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;}
  static void Reject(Action action,string name){bool denied=false;try{action();}catch(IOException){denied=true;}catch(UnauthorizedAccessException){denied=true;}catch(OperationCanceledException){denied=true;}Check(denied,name);}
  static string FileIn(string name,string text){string p=Path.Combine(root,name);Directory.CreateDirectory(Path.GetDirectoryName(p));File.WriteAllText(p,text);return p;}
  [STAThread] static int Main(){root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"failures-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);try{
   foreach(string failure in new[]{"before-publish","before-new-rename"})foreach(bool cancel in new[]{false,true}){
    string old=FileIn(Guid.NewGuid()+"/file.exe","original"),part=FileIn(Guid.NewGuid()+"/file.part","new");string hash=YandexBundleSource.Hash(old,CancellationToken.None);
    using(var cts=new CancellationTokenSource())Reject(()=>BundlePublication.Publish(part,old,hash,cts.Token,stage=>{if(stage==failure){if(cancel)cts.Cancel();else throw new IOException("Injected volume failure");}}),"Failure/cancel at "+failure);
    Check(File.ReadAllText(old)=="original"&&File.ReadAllText(part)=="new","Rollback preserves both copies");
   }
   string indexed = Path.Combine(root,"indexed");
   Directory.CreateDirectory(indexed);
   using (var cache = new BundleMaintenance.IdentityCache())
   {
    Check(!BundleMaintenance.PackageFiles(indexed,CancellationToken.None,cache).Any(),"Fresh publication index");
    DateTime timestamp = Directory.GetLastWriteTimeUtc(indexed);
    string added = FileIn(Path.Combine("indexed", "newer.exe"), "new member");
    RestoreDirectoryTime(indexed,timestamp);
    Check(BundleMaintenance.PackageFiles(indexed,CancellationToken.None,cache).Contains(added),"New file is found even with restored directory time");
    File.Delete(added);
    RestoreDirectoryTime(indexed,timestamp);
    Check(!BundleMaintenance.PackageFiles(indexed,CancellationToken.None,cache).Any(),"Deleted file leaves the publication index");
   }
   string destination=FileIn("locked/file.exe","original"),source=FileIn("locked/file.part","new");string expected=YandexBundleSource.Hash(destination,CancellationToken.None);
   using(var held=new FileStream(destination,FileMode.Open,FileAccess.Read,FileShare.Read))Reject(()=>BundlePublication.Publish(source,destination,expected,CancellationToken.None,null),"Locked destination rejected");
   Check(File.ReadAllText(destination)=="original"&&File.Exists(source),"Lock preserves files");
   Reject(()=>BundlePublication.Publish(source,destination,new string('0',64),CancellationToken.None,null),"Changed destination rejected");
   File.Delete(destination);Reject(()=>BundlePublication.Publish(source,destination,expected,CancellationToken.None,null),"Removed destination rejected");
   BundlePublication.Publish(source,destination,null,CancellationToken.None,null);Check(File.ReadAllText(destination)=="new","Fresh publication succeeds");
   string deniedSource=FileIn("denied/source.part","new"),deniedTarget=FileIn("denied/destination.exe","old");string deniedHash=YandexBundleSource.Hash(deniedTarget,CancellationToken.None);
   Reject(()=>BundlePublication.Publish(deniedSource,deniedTarget,deniedHash,CancellationToken.None,s=>{if(s=="before-new-rename")throw new UnauthorizedAccessException("Injected access denied");}),"Access loss rolls back publication");
   Check(File.ReadAllText(deniedTarget)=="old"&&File.Exists(deniedSource),"Access loss preserves original and stage");
   string fullSource=FileIn("full/source.part","new"),fullTarget=Path.Combine(root,"full","destination.exe");
   Reject(()=>BundlePublication.Publish(fullSource,fullTarget,null,CancellationToken.None,s=>{throw new IOException("Injected disk full");}),"Disk full prevents fresh publication");
   Check(!File.Exists(fullTarget)&&File.Exists(fullSource),"Disk full preserves stage");
   string barsTarget=FileIn("_soft/_Bars/test/agent.zip","original");
   string barsHash=YandexBundleSource.Hash(barsTarget,CancellationToken.None);
   string barsStage=FileIn("incoming/agent.part","updated");
   string history=Path.Combine(root,"_история Барс",barsHash.ToUpperInvariant(),"agent.zip");
   Reject(()=>BundlePublication.Publish(barsStage,barsTarget,barsHash,CancellationToken.None,s=>{if(s=="before-new-rename")throw new IOException("test");},root),"Bars replacement rollback");
   Check(File.ReadAllText(barsTarget)=="original" && File.Exists(barsStage),"Bars same-name rollback keeps original");
   BundlePublication.Publish(barsStage,barsTarget,barsHash,CancellationToken.None,null,root);
   Check(File.ReadAllText(barsTarget)=="updated" && File.ReadAllText(history)=="original","Both same-name Bars versions remain available");
   File.WriteAllText(barsTarget,"original");File.WriteAllText(barsStage,"updated");
   BundlePublication.Publish(barsStage,barsTarget,barsHash,CancellationToken.None,null,root);
   Check(Directory.GetFiles(Path.Combine(root,"_история Барс"),"*",SearchOption.AllDirectories).Length==1,"Matching Bars history is reused");
   File.WriteAllText(history,"modified");File.WriteAllText(barsTarget,"original");File.WriteAllText(barsStage,"updated");
   Reject(()=>BundlePublication.Publish(barsStage,barsTarget,barsHash,CancellationToken.None,null,root),"Never overwrite a changed archived copy");
   Check(File.ReadAllText(barsTarget)=="original" && File.ReadAllText(history)=="modified","Modified history preserves both original local files");
   string receiptRoot=Path.Combine(root,"receipts");Directory.CreateDirectory(receiptRoot);
   var file=new BundleRemoteFile {Path="/package.exe",Size=3,Sha256=YandexBundleSource.Hash(destination,CancellationToken.None)};
   string receiptTarget=BundleFolders.PackageDestination(receiptRoot,file.Path);
   Directory.CreateDirectory(Path.GetDirectoryName(receiptTarget));
   File.Copy(destination,receiptTarget);
   string receiptState=BundleSession.StateFolder(receiptRoot);
   foreach(string phase in new[]{"before-receipt-write","before-receipt-publish"}){
    string warning=BundlePublication.Record(receiptRoot,file,s=>{if(s==phase)throw new IOException("Injected disk full");});
    Check(warning!=null&&BundlePublication.Matches(receiptRoot,file,CancellationToken.None),"Receipt failure leaves published content intact");
    Check(!Directory.GetFiles(receiptState,"*.tmp",SearchOption.AllDirectories).Any(),"Receipt temporary file cleaned");
   }
   Check(BundlePublication.Record(receiptRoot,file,null)==null,"Receipt recovery succeeds");Check(new BundleReceipts(receiptRoot).CanReplace(file,file.Sha256),"Recovered ownership");
   string receipt=Directory.GetFiles(receiptState,"*.xml",SearchOption.AllDirectories).Single();File.WriteAllText(receipt,"<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///C:/Windows/win.ini'>]><file>&e;</file>");
   Check(!new BundleReceipts(receiptRoot).CanReplace(file,file.Sha256),"Malicious receipt denied");
   File.WriteAllText(receipt,"broken");Check(!new BundleReceipts(receiptRoot).CanReplace(file,file.Sha256),"Corrupt receipt denied");
   string repaired=BundlePublication.Record(receiptRoot,file,null);Check(repaired==null,"Corrupt receipt repair: "+repaired);
   FileIn("nested/other/new.exe","fixture");FileIn("_tools/private/tool.exe","keep");FileIn(".bars-download/hidden.exe","keep");FileIn(".bars-resume/hidden.exe","keep");
   var files=BundleMaintenance.PackageFiles(root,CancellationToken.None).ToArray();Check(files.Any(p=>p.EndsWith("new.exe")),"Recursive package discovery");Check(!files.Any(p=>p.Contains("_tools")||p.Contains(".bars-download")||p.Contains(".bars-resume")),"Reserved trees excluded");
   using(var cts=new CancellationTokenSource()){cts.Cancel();Reject(()=>BundleMaintenance.PackageFiles(root,cts.Token).ToArray(),"Cancelled recursive traversal");}
   Console.WriteLine("PASS: "+count+" deterministic publication/receipt/media failure assertions. Inert temporary files only.");return 0;
  }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
 }
}
