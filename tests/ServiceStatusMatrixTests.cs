using System;using System.Linq;using System.Collections.Generic;using System.Threading;using System.Text;
namespace ServiceTool {
 internal static class ServiceStatusMatrixTests {
  static int count;static void Check(bool yes,string s){if(!yes)throw new Exception(s);count++;}
  [STAThread] static int Main(){
   foreach(string lang in new[]{"en","ru"})foreach(string newline in new[]{"\n","\r\n","\r\r\n"})foreach(string wildcard in new[]{"+","*","localhost"}){
    string queue=lang=="en"?"Request queue name":"Имя очереди запросов",process=lang=="en"?"Processes":"Процессы",id=lang=="en"?"ID":"ИД";
    string text=String.Join(newline,new[]{queue+": first"," Controller process:"," ID: 999, image: controller.exe"," "+process+":","  "+id+": 100, image: app.exe","  Services: fixture"," URL groups:","  "+queue+": nested","  HTTP://"+wildcard+":5580/",queue+": other"," "+process+":","  "+id+": 200, image: other.exe"," HTTP://+:8881/",""});
    foreach(var enc in new[]{Encoding.UTF8,Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage)}){
     var decoded=ServiceHttpSys.DecodeSnapshot(enc.GetBytes(text));Check(ServiceHttpSys.Parse(decoded,100).SequenceEqual(new[]{"http://localhost:5580/"}),"Encoding/newline/owner matrix");Check(ServiceHttpSys.Parse(decoded,999).Count==0,"Controller does not own worker queue");Check(ServiceHttpSys.Parse(decoded,10).Count==0,"Partial PID never matches");
    }
   }
   foreach(string state in new[]{"Stopped","Start Pending","Stop Pending","Paused"}){var row=new MonitorItem{Pid=0,State=state};MonitorCatalog.Check(row,new MonitorRule{Enabled=true},CancellationToken.None);Check(row.Health==(state=="Stopped"?"Остановлена":"Переходное состояние"),"SCM state "+state);}
   var item=new MonitorItem{Pid=123,State="Running",Started=DateTime.UtcNow.Ticks};MonitorCatalog.Check(item,new MonitorRule(),CancellationToken.None);Check(item.Health=="Не отслеживается","Disabled monitoring");MonitorCatalog.Check(item,new MonitorRule{Enabled=true,Maintenance=true},CancellationToken.None);Check(item.Health=="Обслуживание","Maintenance");MonitorCatalog.Check(item,new MonitorRule{Enabled=true},CancellationToken.None);Check(item.Health=="Ожидаем готовности","Start grace");MonitorCatalog.Check(item,new MonitorRule{Enabled=true},CancellationToken.None,true,null,"Inventory failed");Check(item.Health=="Проверка недоступна"&&item.Detail=="Inventory failed","Incomplete snapshot cannot claim healthy");
   foreach(string state in new[]{"Stopped","Start Pending","Running"}){var reused=new MonitorItem{Pid=123,State=state,Started=DateTime.UtcNow.Ticks,Detail="Old error"};MonitorCatalog.Check(reused,new MonitorRule{Enabled=true},CancellationToken.None);Check(reused.Detail==null,"Previous error cleared when state changes to "+state);}
   string real=ServiceHttpSys.ReadSnapshot();Check(real.Length>0,"Real netsh output captured");
   bool denied;string warning;var inventory=MonitorCatalog.Read(out warning,out denied);var batch=new ServiceEndpointBatch();
   foreach(var row in inventory){MonitorCatalog.Check(row,new MonitorRule{Enabled=true},CancellationToken.None,false,batch,warning);Console.WriteLine("REAL "+row.Name+" | "+row.State+" | "+row.Health+" | "+row.Detail);Check(row.State!="Stopped"||row.Health=="Остановлена","Stopped service never reported responsive");if(new[]{"Bars.Mobile.Service","Bars.Mobile.CashDesk.Service","Bars.PaymentProcessing.Service"}.Contains(row.Name)&&Environment.GetEnvironmentVariable("BARS_EXPECT_LOCAL_SERVICES")=="1")Check(row.Health=="Отвечает","Real configured service answers: "+row.Name);}
   Console.WriteLine("PASS "+count+" HTTP.sys/status matrix checks and all installed monitored services");return 0;
  }
 }
}
