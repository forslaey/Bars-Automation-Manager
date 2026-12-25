using System;using System.Linq;using System.IO;using System.Reflection;using System.Collections.Generic;using System.Threading.Tasks;using System.Windows.Forms;using System.Drawing;
namespace ServiceTool {
 internal static class CleanKitVmTests {
  static readonly BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic;
  static string root,output;
  static T Field<T>(object o,string n){return (T)o.GetType().GetField(n,F).GetValue(o);}
  static void Write(string s){Console.WriteLine(DateTime.Now.ToString("HH:mm:ss ")+s);Console.Out.Flush();}
  static List<LibraryCheck> Scan(){return LibraryDetection.Scan();}
  static void Save(string tag,List<LibraryCheck> values){File.WriteAllText(Path.Combine(output,tag+".json"),new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(values.Select(c=>new {c.Package.Id,c.Package.Name,c.Package.Version,Kind=c.Package.Kind.ToString(),State=c.State.ToString(),c.Detail,c.ActualVersion}).ToArray()));}
  [STAThread] static int Main(string[] args){if(args.Length>0&&args[0]=="--library-worker")return LibrarySession.RunWorker(args);
   if(Environment.GetEnvironmentVariable("BARS_CLEAN_KIT_VM")!="1"||!Environment.MachineName.StartsWith("BARS-LAB")){Write("SKIP: dedicated disposable VM required");return 0;}
   try{root=args[1];output=args[2];Directory.CreateDirectory(output);string mode=args[0];Write("BEGIN "+mode);Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
    var before=Scan();Save("before",before);
    if(mode=="probe")return 0;
    if(mode=="reset"){
     foreach(var p in LibraryCatalog.All().OrderByDescending(p=>LibraryPlan.RequiredFirst(p)?0:1).ThenByDescending(p=>p.Order)){
      var records=LibraryMaintenance.Inventory().Where(r=>LibraryMaintenance.Matches(p,r)).ToList();var managedState=LibraryDevExpress.IsPackage(p)?LibraryDevExpress.Check(p):null;bool managed=managedState!=null&&managedState.State==LibraryState.Installed;if(records.Count==0&&!managed)continue;
      Write("REMOVE "+p.Name);if(p.Kind==LibraryKind.Framework){int exit=LibraryProcess.Run(new System.Diagnostics.ProcessStartInfo(Path.Combine(root,p.RelativePath),"/uninstall /quiet /norestart /log "+LibraryPlan.Quote(Path.Combine(output,"framework-reset.log"))){UseShellExecute=false,CreateNoWindow=true},Write);if(!LibraryPlan.Success(exit))throw new Exception("Developer Pack reset failed: "+exit);continue;}
      var result=LibrarySession.InstallVerified(p,root,Guid.NewGuid().ToString("N"),Write,()=>true,LibraryOperation.Remove);Write("REMOVE RESULT "+result.ExitCode+" "+result.Message);if(!LibraryPlan.Success(result.ExitCode))throw new Exception("Removal failed: "+p.Name);if(result.Reboot){Save("after",Scan());return 3010;}
     }Save("after",Scan());return 0;
    }
    int status=1;
    using(var form=new LibraryManagerForm(true)){
     form.SetTheme(true,false);form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-20000,-20000);form.ShowInTaskbar=false;
     form.Shown+=async delegate{try{
      var actual=await Task.Run(()=>Scan());Save("queue-before",actual);var checks=Field<Dictionary<string,LibraryCheck>>(form,"checks");checks.Clear();foreach(var c in actual)checks[c.Package.Id]=c;
      var selection=Field<HashSet<string>>(form,"selection");selection.Clear();foreach(var c in actual.Where(c=>c.State!=LibraryState.Installed&&(mode=="queue"||mode=="vc"&&(c.Package.Kind==LibraryKind.VcLegacy||c.Package.Kind==LibraryKind.VcBundle)||mode=="framework"&&c.Package.Kind==LibraryKind.Framework)))selection.Add(c.Package.Id);
      typeof(LibraryManagerForm).GetField("source",F).SetValue(form,root);typeof(LibraryManagerForm).GetMethod("RenderRows",F).Invoke(form,null);
      typeof(LibraryManagerForm).GetField("preview",F).SetValue(form,false);
      // The fixture requests the recommended install action, not removal/repair choices.
      foreach(var c in checks.Values.Where(c=>selection.Contains(c.Package.Id)&&c.State==LibraryState.Missing)){c.HasProduct=false;c.Relation=LibraryRelation.Missing;}
      typeof(LibraryManagerForm).GetField("explicitSelection",F).SetValue(form,true);typeof(LibraryManagerForm).GetField("useFocusedRow",F).SetValue(form,false);
      if(selection.Count==0){Write("Nothing missing");status=0;return;}
      var action=(Task)typeof(LibraryManagerForm).GetMethod("InstallAsync",F).Invoke(form,null);string last="";using(var timer=new Timer{Interval=500}){timer.Tick+=delegate{var p=Field<DownloadProgressView>(form,"transfer").Snapshot;if(p.Stage!=last){last=p.Stage;Write(last);}};timer.Start();await action;timer.Stop();}
      File.WriteAllText(Path.Combine(output,"queue-journal.txt"),Field<JournalTextBox>(form,"journal").Text);
      using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,form.Size));bitmap.Save(Path.Combine(output,"queue-completed.png"));}
      var after=await Task.Run(()=>Scan());Save("queue-after",after);var expected=after.Where(c=>mode=="queue"||mode=="vc"&&(c.Package.Kind==LibraryKind.VcLegacy||c.Package.Kind==LibraryKind.VcBundle)||mode=="framework"&&c.Package.Kind==LibraryKind.Framework).ToList();
      if(expected.Any(c=>c.State!=LibraryState.Installed))throw new Exception("Not all requested components confirmed: "+String.Join("; ",expected.Where(c=>c.State!=LibraryState.Installed).Select(c=>c.Package.Name+": "+c.Detail)));
      if(!Field<DownloadProgressView>(form,"transfer").Snapshot.Complete)throw new Exception("UI queue did not complete successfully");status=0;Write("PASS "+mode);
     }catch(Exception e){Write("FAIL "+e);}finally{form.Close();}};Application.Run(form);
    }EmbeddedHelpers.Cleanup();return status;
   }catch(Exception error){Write("FAIL "+error);return 1;}
  }
 }
}
