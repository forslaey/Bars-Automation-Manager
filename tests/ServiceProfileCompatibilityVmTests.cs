using System;using System.IO;using System.Linq;using System.ServiceProcess;using System.Threading;using Microsoft.Win32;
namespace ServiceTool {
 internal static class ServiceProfileCompatibilityVmTests {
  static string Image(string name){using(var k=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+name))return k==null?"":Convert.ToString(k.GetValue("ImagePath"));}
  static int Main(){
   string exe=Environment.GetEnvironmentVariable("BARS_TEST_SERVICE_PATH");
   if(Environment.MachineName!="BARS-LAB-01"||String.IsNullOrEmpty(exe)||!Path.GetFullPath(exe).StartsWith(@"C:\Lab\DependencyCompat-20261210\",StringComparison.OrdinalIgnoreCase)){Console.WriteLine("SKIP lab guard");return 0;}
   var profile=ServiceInstallProfile.Default(exe);profile.Mode=ServiceInstallMode.ManagedDotNet;
   exe=profile.ExecutablePath;
   try {
    var before=ServiceController.GetServices().Select(s=>s.ServiceName).ToArray();
    var result=ServiceProfileInstaller.ApplyProfile(profile,"",false);Console.WriteLine("INSTALL exit="+result.ExitCode);
    var created=ServiceController.GetServices().Where(s=>!before.Contains(s.ServiceName)&&Image(s.ServiceName).IndexOf(exe,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
    if(created.Length==0)throw new Exception("Registered service could not be matched to the normalized lab executable");
    foreach(var service in created)using(service){
     Console.WriteLine("REGISTERED "+service.ServiceName+" serviceArgument="+(Image(service.ServiceName).IndexOf(" -",StringComparison.OrdinalIgnoreCase)>=0));
     try {service.Start();Thread.Sleep(4000);service.Refresh();Console.WriteLine("STATUS "+service.Status);}catch(Exception e){Console.WriteLine("START "+e.GetType().Name);}
     finally{try {service.Refresh();if(service.Status!=ServiceControllerStatus.Stopped){service.Stop();service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(5));}}catch{}}
    }
    return 0;
   }catch(Exception e){Console.WriteLine("ERROR "+e.GetType().Name+" "+e.Message);return 1;}
   finally{try{ServiceProfileInstaller.ApplyProfile(profile,"",true);Console.WriteLine("UNINSTALL completed");}catch(Exception e){Console.WriteLine("UNINSTALL "+e.GetType().Name);}}
  }
 }
}
