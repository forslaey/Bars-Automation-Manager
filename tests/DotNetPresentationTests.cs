using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
namespace ServiceTool
{
 internal static class DotNetPresentationTests
 {
  static int count;static void Check(bool ok,string text){if(!ok)throw new Exception(text);count++;}
  [STAThread]static int Main(){try{
   foreach(string family in new[]{"Microsoft.NETCore.App","Microsoft.AspNetCore.App"})foreach(string arch in new[]{"x86","x64"})foreach(int major in new[]{7,8,9,10,11}){
    var package=new LibraryPackage {Kind=LibraryKind.DotNet,RuntimeFamily=family,Architecture=arch,Version=major+".0.1"};var check=new LibraryCheck {Package=package,State=LibraryState.Missing,Relation=LibraryRelation.Incompatible,ActualVersion="6.0.36, 8.0.33, 9.0.22, 10.0.14, 11.0.0-rc.1"};
    string before=check.ActualVersion;var expected=before.Split(',').Select(v=>v.Trim()).Where(v=>LibraryVersions.Compatible(package,v)).ToArray();Check(LibraryPresentation.SystemVersion(check)==(expected.Length==0?"Не установлено":String.Join(", ",expected)),"Only compatible displayed "+major+family+arch);Check(check.ActualVersion==before&&check.Relation==LibraryRelation.Incompatible,"Presentation leaves detection unchanged");
    check.ActualVersion=major+".0.2, "+major+".0.3";Check(LibraryPresentation.SystemVersion(check)==check.ActualVersion,"Matching patches retained");
    package.Version=major+".0.0-rc.1";check.ActualVersion=major+".0.0-preview.1, "+major+".0.0-rc.1, "+major+".0.0-rc.2, "+major+".0.1";Check(LibraryPresentation.SystemVersion(check)==major+".0.0-rc.1","Preview/stable and RC series separated");
    check.ActualVersion="";check.State=LibraryState.Unknown;Check(LibraryPresentation.SystemVersion(check)=="Нужна проверка","Unconfirmed not called missing");
   }
   Check(LibraryPresentation.SystemVersion(new LibraryCheck {Package=new LibraryPackage {Kind=LibraryKind.Msi},ActualVersion="12.0"})=="12.0","Other package display unchanged");
   Check(DotNetUpdates.IsStagedInstaller(".bars-"+Guid.NewGuid().ToString("N")+".exe")&&
    !DotNetUpdates.IsStagedInstaller(".bars-current.exe"),"Only downloader staging filenames are excluded from catalog scans");
   string folder=System.IO.Directory.CreateDirectory(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dotnet-previous-"+Guid.NewGuid().ToString("N"))).FullName;
   string previous=System.IO.Path.Combine(folder,"previous.exe"),downloaded=System.IO.Path.Combine(folder,"downloaded.exe");
   try
   {
    System.IO.File.WriteAllText(previous,"active installer");
    System.IO.File.WriteAllText(downloaded,"verified update");
    string hash;
    using(var input=System.IO.File.OpenRead(previous))hash=LibraryCancellation.Hash(input);
    var token=System.Threading.CancellationToken.None;
    Check(!DotNetUpdates.CleanupPreviousInstaller(previous,downloaded,hash,token,true)&&System.IO.File.Exists(previous)&&System.IO.File.Exists(downloaded),
     "Downloading during a queue publishes the new installer and keeps the planned file");
    Check(DotNetUpdates.CleanupPreviousInstaller(previous,downloaded,hash,token,false)&&!System.IO.File.Exists(previous)&&System.IO.File.Exists(downloaded),
     "Ordinary cleanup removes only the old copy after verified publication");
   }
   finally { System.IO.Directory.Delete(folder,true); }
   Application.EnableVisualStyles();
   foreach (bool dark in new[] {false,true})
   using (var form = new DotNetUpdatesForm(() => null))
   {
    form.SetTheme(dark, false);
    form.StartPosition = FormStartPosition.Manual;
    form.Location = new Point(-16000, -16000);
    form.Show();
    float scale = form.DeviceDpi / 96F;
    WindowPlacement.Center(form, new Rectangle(-16000, -16000, (int)Math.Round(720 * scale), (int)Math.Round(336 * scale)));
    var grid = (DataGridView)typeof(DotNetUpdatesForm).GetField("grid", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
    var settle = System.Diagnostics.Stopwatch.StartNew();
    do
    {
     Application.DoEvents();
     System.Threading.Thread.Sleep(10);
    }
    while (settle.ElapsedMilliseconds < 1500 && grid.Height < grid.ColumnHeadersHeight + grid.Rows[0].Height);
    Check(grid.Height >= grid.ColumnHeadersHeight + grid.Rows[0].Height,
     "A compact .NET window must show a complete row. DPI " + form.DeviceDpi +
     ", grid " + grid.Height + ", header " + grid.ColumnHeadersHeight + ", row " + grid.Rows[0].Height);
    form.Close();
   }
   Console.WriteLine("PASS: "+count+" .NET presentation and compact-window assertions; no system reads or installers.");return 0;
  }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
 }
}
