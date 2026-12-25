using System;using System.Linq;using System.Reflection;using System.Windows.Forms;using System.IO;
namespace ServiceTool {
 internal static class ServiceDiagnosticJournalTests {
  static BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic;
  [STAThread] static int Main(){Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);string marker="fixture-"+Guid.NewGuid().ToString("N");
   foreach(bool dark in new[]{true,false}){
    using(var form=new ServiceProbeForm("Bars.Test.Service",true)){form.SetTheme(dark,false);string received=null;form.DiagnosticMessage+=s=>received=s;typeof(ServiceProbeForm).GetMethod("WriteJournal",F).Invoke(form,new object[]{marker+" закрытый порт"});if(!form.DiagnosticText.Contains(marker)||received==null||!received.Contains(marker))throw new Exception("Diagnostic result missing in window or parent journal");}
    using(var form=new MonitorWindow(dark)){typeof(MonitorWindow).GetMethod("RecordDiagnostic",F).Invoke(form,new object[]{marker+" результат проверки","PID=12345"});var buffer=(TextBox)typeof(MonitorWindow).GetField("journalText",F).GetValue(form);if(!buffer.Text.Contains(marker)||buffer.Text.Contains("PID=12345"))throw new Exception("Manual monitoring result or diagnostics mixed");typeof(MonitorWindow).GetMethod("RefreshJournalAsync",F).Invoke(form,null);Application.DoEvents();if(!buffer.Text.Contains(marker))throw new Exception("Session result lost during background journal refresh");}
   }
   string file=Path.Combine(ServiceDiagnosticJournal.Folder,DateTime.Now.ToString("yyyy-MM-dd")+".log");if(!File.ReadAllText(file).Contains(marker))throw new Exception("Diagnostic log missing on disk");Console.WriteLine("PASS both journals, parent forwarding, refresh persistence, both themes and UTF-8 disk log");return 0;
  }
 }
}
