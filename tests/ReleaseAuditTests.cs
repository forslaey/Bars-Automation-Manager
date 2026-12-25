using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows.Forms;
namespace ServiceTool {
 internal static class ReleaseAuditTests {
  private sealed class Fixture : BarsPackagesForm {
   internal Fixture(bool services, string directory) : base(services,directory) {}
  }
  static void Assert(bool value,string label){if(!value)throw new Exception(label);}
  static void Pump(Func<bool> done){
   var s=System.Diagnostics.Stopwatch.StartNew();
   do{Application.DoEvents();Thread.Sleep(10);}while(!done()&&s.ElapsedMilliseconds<15000);
   Assert(done(),"timeout");
  }
  static void Capture(Form f,string name,bool dark){
   if(!f.Visible)f.Show();
   Application.DoEvents();f.Refresh();
   using(var b=new Bitmap(f.Width,f.Height)){
    f.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));
    b.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"qa-"+name+(dark?"-dark":"-light")+".png"));
   }
  }
  static bool Found(string root){
   return (bool)typeof(BundleDiscovery).GetMethod("TryCandidate",BindingFlags.Static|BindingFlags.NonPublic)
     .Invoke(null,new object[]{root,BundleSection.BarsPrograms,CancellationToken.None,null});
  }
  [STAThread] public static int Main(){
   try{
    Application.EnableVisualStyles();
    Assert(ApplicationStorage.DirectoryPath.Contains("test-profile"),"test profile isolation");
    string root=Directory.CreateDirectory(Path.Combine(ApplicationStorage.DirectoryPath,"sample")).FullName;
    var bars=Directory.CreateDirectory(Path.Combine(root,"_soft","_Bars")).FullName;
    var soft=Directory.CreateDirectory(Path.Combine(bars,"Soft")).FullName;
    var android=Directory.CreateDirectory(Path.Combine(bars,"Android")).FullName;
    var apk=Path.Combine(android,"BarsTerminal v1.1.4.apk");
    Assert(!Found(root),"empty");File.WriteAllText(apk,"fixture");Assert(Found(root),"Android discovery");File.Delete(apk);
    string folder=Directory.CreateDirectory(Path.Combine(root,"_soft","_Drivers","ATOL","Standard")).FullName;
    var driver=Path.Combine(folder,"KKT10-12.31.0.2-windows32-setup.exe");
    File.WriteAllText(driver,"fixture");Assert(Found(root),"ATOL discovery");File.Delete(driver);
    var old=Directory.CreateDirectory(Path.Combine(bars,"_Services")).FullName;
    var current=Directory.CreateDirectory(Path.Combine(bars,"Services")).FullName;
    File.WriteAllText(Path.Combine(old,"Bars.Agent.zip"),"fixture");
    Assert(BarsPackagePaths.LocalBranch(bars,"Services")==old,"empty new branch");
    File.WriteAllText(Path.Combine(root,"service.dtk"),"empty");
    var nested=Directory.CreateDirectory(Path.Combine(root,"_barsmanager")).FullName;
    File.WriteAllText(Path.Combine(nested,"service.dtk"),"empty");
    Assert(WorkstationAuthorization.HasConflict(root)&&!WorkstationAuthorization.HasConflict(nested),"conflict");
    foreach(bool dark in new[]{true,false}){
     var colors=ThemePalette.Create(dark);
     using(var f=WorkstationPasswordDialog.ControlChoice(colors)){
      Capture(f,"control",dark);Assert(((Button)f.AcceptButton).DialogResult==DialogResult.Cancel,"safe default");
     }
     using(var f=new BrandMessageDialog(BarsPackagesForm.BranchQuestion("Services"),"Выбор каталога Барс",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1,colors))Capture(f,"branch",dark);
     var version=typeof(AboutDialog).Assembly.GetName().Version;
     using(var font=new Font("Segoe UI",10F))
     using(var f=ManagerUpdates.CreateReleaseNotes(font,colors,version,ReleaseNotesWindow.InstalledNotes(version)))Capture(f,"notes",dark);
     foreach(bool services in new[]{false,true})using(var form=new Fixture(services,services?current:soft)){
      form.SetTheme(dark,false);form.Show();
      const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
      var t=typeof(BarsPackagesForm);
      var grid=(ServiceGrid)t.GetField("grid",flags).GetValue(form);
      var op=t.GetField("operation",flags);
      Pump(()=>op.GetValue(form)==null);
      if(services){Capture(form,"services",dark);continue;}
      var source=(BrandComboBox)t.GetField("sourcePicker",flags).GetValue(form);
      source.SelectedIndex=1;Pump(()=>op.GetValue(form)==null);
      var files=(List<BundleRemoteFile>)t.GetField("driverFiles",flags).GetValue(form);
      foreach(var variant in new[]{"Standard","TS_PIOT"})foreach(var bits in new[]{"32","64"})
       files.Add(new BundleRemoteFile{Path="/_soft/_Drivers/ATOL/"+variant+"/KKT10-12.31.0.2-windows"+bits+"-setup.exe",Size=4567890});
      var scan=(Task)t.GetMethod("RefreshRows",flags).Invoke(form,new object[]{CancellationToken.None,false});
      Pump(()=>scan.IsCompleted);scan.GetAwaiter().GetResult();
      var group=grid.Rows.Cast<DataGridViewRow>().Single(r=>Equals(r.Cells[1].Value,"Драйверы ККТ"));
      var toggle=t.GetMethod("Toggle",flags);
      toggle.Invoke(form,new object[]{group.Index,1});
      var rows=grid.Rows.Cast<DataGridViewRow>().Where(r=>Equals(r.Cells[3].Value,"Яндекс Диск")).ToArray();
      Assert(rows.Length==4,"cloud rows");
      for(int i=0;i<4;i++){
       var r=rows[i];string name=r.Cells[1].Value.ToString();
       Assert(name.Contains(i<2?"Стандартный":"ТС ПИоТ")&&name.Contains(i%2==0?"x86":"x64"),"driver ordering");
       toggle.Invoke(form,new object[]{r.Index,1});Assert(!Equals(r.Cells[0].Value,true),"cloud cannot be installed");
      }
      Capture(form,"atol",dark);
     }
    }
    Console.WriteLine("PASS branch discovery, authorization conflicts, release notes, cloud-only ATOL and both themes");return 0;
   }catch(Exception e){Console.Error.WriteLine(e);return 1;}
  }
 }
}
