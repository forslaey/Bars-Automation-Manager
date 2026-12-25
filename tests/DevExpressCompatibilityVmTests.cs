using System;using System.IO;using System.Linq;
namespace ServiceTool {
 internal static class DevExpressCompatibilityVmTests {
  static int Main(){
   if(Environment.GetEnvironmentVariable("BARS_VM_DEVEXPRESS")!="1"||Environment.MachineName!="BARS-LAB-01"){Console.WriteLine("SKIP dedicated VM required");return 0;}
   try {
    string root=Environment.GetEnvironmentVariable("BARS_COMPAT_ROOT");
    if(Environment.GetEnvironmentVariable("BARS_COMPAT_MODE")=="remove13"){
     var target=LibraryDevExpress.DefaultPackages().Single(p=>p.Version=="13.2.7");
     var result=LibraryDevExpress.Remove(target,Console.WriteLine);
     if(result!=null&&!LibraryPlan.Success(result.ExitCode))throw new Exception("Remove 13 failed");
     var after=LibraryDevExpress.Check(target);if(after!=null&&after.HasProduct)throw new Exception("13 still registered");
     foreach(var p in LibraryDevExpress.DefaultPackages().Where(p=>p.Version=="15.1.4"||p.Version=="22.1.4"))if(LibraryDevExpress.Check(p).State!=LibraryState.Installed)throw new Exception("Peer damaged "+p.Version);
     Console.WriteLine("PASS removed 13.2.7; 15.1.4 and 22.1.4 preserved");return 0;
    }
    foreach(var p in LibraryDevExpress.DefaultPackages()) {
     var before=LibraryDevExpress.Check(p);
     Console.WriteLine("BEFORE "+p.Version+" "+(before==null?"Absent":before.State.ToString()));
     if(p.Version=="8.2") {if(before!=null&&before.HasProduct)throw new Exception("VM must start without DevExpress 8.2");continue;}
     if(before!=null&&before.State==LibraryState.Installed)continue;
     string archive=Directory.GetFiles(Path.Combine(root,"Libraries"),"*.7z").Single(f=>LibraryDevExpress.DescribeArchives(Path.GetFileName(f)).Any(x=>x.Version==p.Version));
     var result=LibraryDevExpress.Install(p,archive,Console.WriteLine,()=>null);
     if(!LibraryPlan.Success(result.ExitCode)||LibraryDevExpress.Check(p).State!=LibraryState.Installed)throw new Exception("Registration verification failed "+p.Version);
     Console.WriteLine("PASS installed "+p.Version);
    }
    Console.WriteLine("PASS compatibility prerequisites ready without DevExpress 8.2");return 0;
   }catch(Exception e){Console.Error.WriteLine(e);return 1;}finally{EmbeddedHelpers.Cleanup();}
  }
 }
}
