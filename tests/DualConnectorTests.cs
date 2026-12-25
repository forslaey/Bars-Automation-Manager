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
 internal static class DualConnectorTests {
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
  static IEnumerable<Control> Descendants(Control parent){
   foreach(Control c in parent.Controls){yield return c;foreach(var child in Descendants(c))yield return child;}
  }
  static void GuestUi(string pax){
   Console.OutputEncoding=System.Text.Encoding.UTF8;
   var type=typeof(BarsPackagesForm);
   const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
   using(var form=new Fixture(false,@"C:\DCLab\_soft\_Bars\Soft")){
    type.GetField("bundleRoot",flags).SetValue(form,@"C:\DCLab");
    form.Show();
    form.Hide();form.Show();
    var op=type.GetField("operation",flags);
    Pump(()=>op.GetValue(form)==null);
    var grid=(ServiceGrid)type.GetField("grid",flags).GetValue(form);
    var toggle=type.GetMethod("Toggle",flags);
    Func<string,DataGridViewRow> row=name=>grid.Rows.Cast<DataGridViewRow>().Single(r=>Convert.ToString(r.Cells[1].Value).Contains(name));
    toggle.Invoke(form,new object[]{row("банковских").Index,1});
    toggle.Invoke(form,new object[]{row("PAX "+pax).Index,0});
    var button=(BrandButton)type.GetField("apply",flags).GetValue(form);
    Assert(button.Enabled,"install enabled");
    bool accepted=false;
    using(var timer=new System.Windows.Forms.Timer{Interval=100}){
     timer.Tick+=delegate{
      var dialog=Application.OpenForms.OfType<BrandMessageDialog>().FirstOrDefault();
      if(dialog==null)return;
      timer.Stop();
      var yes=Descendants(dialog).OfType<BrandButton>().Single(b=>b.DialogResult==DialogResult.Yes);
      accepted=true;yes.PerformClick();
     };
     timer.Start();
     Console.WriteLine("form visible "+form.Visible+" install "+button.Visible+" canselect "+button.CanSelect);
     button.PerformClick();
     Application.DoEvents();
    }
    Assert(accepted,"confirmation");
    var progress=(DownloadProgressView)type.GetField("progress",flags).GetValue(form);
    string last="";
    var clock=System.Diagnostics.Stopwatch.StartNew();
    do{
      Application.DoEvents();Thread.Sleep(30);
      string stage=progress.Snapshot.Stage;
      if(last!=stage){Console.WriteLine(stage);last=stage;}
    }while(op.GetValue(form)!=null&&clock.Elapsed.TotalSeconds<150);
    Assert(op.GetValue(form)==null,"install timeout");
    Console.WriteLine("FINAL "+progress.Snapshot.Stage);
    Assert(!progress.Snapshot.Failed && progress.Snapshot.Complete,"install result");
   }
  }
  [STAThread] public static int Main(string[] args){
   try{
    if(args.Length==2 && args[0]=="--vm-dc" && AppDomain.CurrentDomain.BaseDirectory==@"C:\DCLab\" && new[]{"fixture","empty"}.Contains(Environment.GetEnvironmentVariable("BARS_DC_GUEST"))){
     Console.OutputEncoding=System.Text.Encoding.UTF8;
     Console.WriteLine(DualConnector.Install(@"C:\DCLab\_soft\_Drivers\DualConnector",args[1],Console.WriteLine,CancellationToken.None));
     return 0;
    }
    Application.EnableVisualStyles();
    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
    int status=1;
    EventHandler start=null;
    start=delegate {
     Application.Idle-=start;
     try {
      if(args.Length==2 && args[0]=="--guest-ui" && AppDomain.CurrentDomain.BaseDirectory==@"C:\DCLab\" && Environment.GetEnvironmentVariable("BARS_DC_GUEST")=="empty")
       GuestUi(args[1]);
      else RunUi();
      status=0; } finally { Application.ExitThread(); }
    };
    Application.Idle+=start;
    Application.Run();
    return status;
   }catch(Exception e){Console.Error.WriteLine(e);return 1;}
  }
  static void RunUi(){
    Assert(ApplicationStorage.DirectoryPath.Contains("test-profile"),"isolation");
    Assert(DualConnector.FreePort(new byte[]{16},new[]{"COM6"})==7,"skip reserved");
    Assert(DualConnector.Identify(@"USB\VID_1234&PID_0101\X","mouse")==null,"unknown manufacturer");
    Assert(DualConnector.Identify(@"USB\VID_2FB8&PID_21B5&MI_01\X","PAX COM")== "VID_2FB8&PID_21B5&MI_01","PayDroid");
    string root=Directory.CreateDirectory(Path.Combine(ApplicationStorage.DirectoryPath,"dc")).FullName;
    string folder=Directory.CreateDirectory(Path.Combine(root,"_soft","_Drivers","DualConnector")).FullName;
    string soft=Directory.CreateDirectory(Path.Combine(root,"_soft","_Bars","Soft")).FullName;
    string kit=Environment.GetEnvironmentVariable("BARS_TEST_PAX_SOURCE");
    bool real=!String.IsNullOrEmpty(kit);
    foreach(var name in new[]{DualConnector.Archive,DualConnector.Source("2.52"),DualConnector.Source("2.42"),DualConnector.JavaMsi}){
     if(real) File.Copy(Path.Combine(kit,name),Path.Combine(folder,name),true);
     else File.WriteAllText(Path.Combine(folder,name),"fixture");
    }
    var groups=new HashSet<string>{DualConnector.BankGroup};
    foreach(string name in new[]{DualConnector.Archive,DualConnector.Source("2.52"),DualConnector.Source("2.42"),DualConnector.JavaMsi}){
     var file=new BundleRemoteFile{Path=DualConnector.Branch+"/"+name};
     Assert(BundleDownloadForm.IncludesFile(file,groups,false,null),"bank includes "+name);
     Assert(!BundleDownloadForm.IncludesFile(file,new HashSet<string>{"Драйверы ККТ"},true,null),"ATOL/Bars excludes "+name);
    }
    Assert(!BundleDownloadForm.IncludesFile(new BundleRemoteFile{Path="/_soft/7z2606-x64.exe"},groups,false,null),"no external 7z");
    Assert(!DualConnector.Supported(DualConnector.Branch+"/USB Drivers 1.0.0.5.exe"),"no legacy SFX");
    Assert(DualConnector.Source("2.42")=="USBDriver_v2.42_20230804.zip","PAX ZIP");
    DualConnector.CheckFiles(folder,"2.42");
    Assert(!BundleDownloadForm.IncludesFile(new BundleRemoteFile{Path="/_soft/_Drivers/ATOL/setup.exe"},groups,false,null),"bank excludes ATOL");
    foreach(bool dark in new[]{true,false}){
     using(var bundle=new BundleDownloadForm()){
      bundle.SetTheme(dark,false);bundle.Show();Application.DoEvents();
      var bank=Descendants(bundle).OfType<BrandCheckBox>().Single(b=>b.Text==DualConnector.BankGroup);
      bank.Checked=true;Capture(bundle,"dc-bundle",dark);
     }
     using(var guide=new UserGuideForm()){
      guide.SetTheme(dark,false);guide.Show();
      var list=(ListBox)typeof(UserGuideForm).GetField("sections",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(guide);
      list.SelectedIndex=Enumerable.Range(0,list.Items.Count).Single(i=>list.Items[i].ToString()=="DualConnector и PAX");
      Capture(guide,"dc-guide",dark);
     }
     using(var f=new BrandMessageDialog(DualConnector.Question("2.52"),"Программы Барс",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2,ThemePalette.Create(dark)))Capture(f,"dc-confirm",dark);
     using(var form=new Fixture(false,soft)){
      form.SetTheme(dark,false);form.Show();
      const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
      var t=typeof(BarsPackagesForm);
      var grid=(ServiceGrid)t.GetField("grid",flags).GetValue(form);
      var op=t.GetField("operation",flags);
      Pump(()=>op.GetValue(form)==null);
      var group=grid.Rows.Cast<DataGridViewRow>().Single(r=>Equals(r.Cells[1].Value,"Драйверы банковских терминалов"));
      var toggle=t.GetMethod("Toggle",flags);
      toggle.Invoke(form,new object[]{group.Index,1});
      var rows=grid.Rows.Cast<DataGridViewRow>().Where(r=>Convert.ToString(r.Cells[1].Value).Contains("PAX")).ToArray();
      Assert(rows.Length==2,"two versions");
      for(int i=0;i<2;i++){
       Assert(rows[i].Cells[1].Value.ToString().Contains(DualConnector.Versions[i]),"order");
       Assert(Equals(rows[i].Cells[4].Value,real?"Готов к работе":"Повреждён DualConnector"),"ready only after validation");
      }
      if(!real)continue;
      toggle.Invoke(form,new object[]{rows[0].Index,0});
      Capture(form,"dc",dark);
      toggle.Invoke(form,new object[]{rows[0].Index,0});
      var source=(BrandComboBox)t.GetField("sourcePicker",flags).GetValue(form);
      source.SelectedIndex=1;Pump(()=>op.GetValue(form)==null);
      var files=(List<BundleRemoteFile>)t.GetField("driverFiles",flags).GetValue(form);
      Action refresh=()=>{
       var scan=(Task)t.GetMethod("RefreshRows",flags).Invoke(form,new object[]{CancellationToken.None,false});
       Pump(()=>scan.IsCompleted);scan.GetAwaiter().GetResult();
      };
      foreach(string name in new[]{DualConnector.Archive,DualConnector.Source("2.52")})
       files.Add(new BundleRemoteFile{Path=DualConnector.Branch+"/"+name,Size=new FileInfo(Path.Combine(folder,name)).Length});
      refresh();
      Assert(Equals(rows[0].Cells[3].Value,"Локальный комплект / Яндекс Диск") && Equals(rows[1].Cells[3].Value,"Локальный комплект"),"per variant");
      files.Add(new BundleRemoteFile{Path=DualConnector.Branch+"/"+DualConnector.Source("2.42"),Size=new FileInfo(Path.Combine(folder,DualConnector.Source("2.42"))).Length});
      refresh();Capture(form,"dc-cloud",dark);
      Assert(Equals(rows[1].Cells[3].Value,"Локальный комплект / Яндекс Диск"),"2.42 cloud");
      foreach(string name in new[]{DualConnector.Source("2.42"),DualConnector.Source("2.52"),DualConnector.JavaMsi,DualConnector.Archive}){
       int selected=name==DualConnector.Source("2.42")?1:0;
       toggle.Invoke(form,new object[]{rows[selected].Index,0});
       Assert(Equals(rows[selected].Cells[0].Value,true),"selected before damage");
       string damaged=Path.Combine(folder,name);
       using(var file=File.Open(damaged,FileMode.Open,FileAccess.ReadWrite)){
        int b=file.ReadByte();file.Position=0;file.WriteByte((byte)(b^1));
       }
       refresh();
       for(int i=0;i<2;i++){
        bool bad=name==DualConnector.Archive || name==DualConnector.JavaMsi || name==DualConnector.Source(DualConnector.Versions[i]);
        Assert(Convert.ToString(rows[i].Cells[4].Value).StartsWith("Повреждён")==bad,"same-size damage "+name);
        if(bad)Assert(Equals(rows[i].Cells[3].Value,"Яндекс Диск"),"invalid local source");
       }
       Assert(Equals(rows[selected].Cells[0].Value,false),"invalid selection cleared");
       toggle.Invoke(form,new object[]{rows[selected].Index,0});
       Assert(Equals(rows[selected].Cells[0].Value,false),"invalid row blocked");
       if(name==DualConnector.Source("2.42"))Capture(form,"dc-corrupt",dark);
       File.Copy(Path.Combine(kit,name),damaged,true);refresh();
       Assert(rows.All(r=>Equals(r.Cells[4].Value,"Готов к работе")),"restored");
      }
      source.SelectedIndex=0;Pump(()=>op.GetValue(form)==null);
      Assert(Equals(rows[0].Cells[3].Value,"Локальный комплект"),"clear cloud");
     }
    }
    Console.WriteLine("PASS DualConnector");
  }
 }
}
