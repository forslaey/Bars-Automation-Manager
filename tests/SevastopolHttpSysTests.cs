using System;using System.Linq;using System.IO;using System.Collections.Generic;
namespace ServiceTool {
 internal static class SevastopolHttpSysTests {
  static int count;static void Check(bool yes,string s){if(!yes)throw new Exception(s);count++;}
  [STAThread] static int Main(){
   string path=Environment.GetEnvironmentVariable("BARS_SITE_PORT_REPORT");
   string report;
   if(!String.IsNullOrEmpty(path)) report=File.ReadAllText(path);
   else {
    var sample=new System.Text.StringBuilder();
    foreach(var item in new[]{new[]{11956,8881},new[]{6644,15580},new[]{4596,8080},new[]{4596,8081},new[]{4596,8082}})
     sample.AppendFormat("Request queue name: fixture-{0}\n Process IDs:\n  {1}\n HTTP://+:{0}/\n",item[1],item[0]);
    report=sample.ToString();
   }
   foreach(string newline in new[]{"\n","\r\n","\r\r\n"}){
    string text=System.Text.RegularExpressions.Regex.Replace(report,@"\r?\n",newline);
    Check(ServiceHttpSys.Parse(text,11956).SequenceEqual(new[]{"http://localhost:8881/"}),"Actual CashDesk worker owns 8881");
    Check(ServiceHttpSys.Parse(text,6644).SequenceEqual(new[]{"http://localhost:15580/"}),"Actual HttpService worker owns 15580");
    Check(ServiceHttpSys.Parse(text,4596).OrderBy(x=>x).SequenceEqual(new[]{"http://localhost:8080/","http://localhost:8081/","http://localhost:8082/"}),"Actual BServer owns all three HTTP.sys queues");
    foreach(int wrong in new[]{4,6424,1884,1195,664,459})Check(ServiceHttpSys.Parse(text,wrong).Count==0,"Never attribute worker ports to kernel/wrapper/partial PID");
   }
   foreach(string heading in new[]{"Process IDs","Идентификаторы процессов"})foreach(string newline in new[]{"\n","\r\n","\r\r\n"}){
    string shared="Request queue name: shared"+newline+" "+heading+":"+newline+"  100"+newline+"  200"+newline+" HTTP://+:8881/"+newline;
    Check(ServiceHttpSys.Parse(shared,100).Count==0&&ServiceHttpSys.Parse(shared,200).Count==0,"Shared legacy queue remains ambiguous");
    string one=shared.Replace("  200"+newline,"");Check(ServiceHttpSys.Parse(one,100).Single()=="http://localhost:8881/","English/Russian PID-only format");
   }
   var info=new ServiceEndpointInfo();ServiceEndpoints.SelectChecks(info,"Info/Ping",new List<string>{"http://localhost:8881/"},ServiceHttpSys.Parse(report,11956));Check(info.Checks.Single()=="http://localhost:8881/Info/Ping"&&!info.NoOwnedPort,"CashDesk proceeds to real Ping instead of false closed-port state");
   Console.WriteLine("PASS "+count+(String.IsNullOrEmpty(path)?" synthetic site replay":" actual site report")+", legacy formats and endpoint checks");return 0;
  }
 }
}
