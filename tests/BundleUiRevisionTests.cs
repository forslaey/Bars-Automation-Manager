using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Windows.Forms;
namespace ServiceTool
{
 internal static class BundleUiRevisionTests
 {
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr handle, int index);
  static int count;static void Check(bool ok,string message){if(!ok)throw new Exception(message);count++;}
  static System.Collections.Generic.IEnumerable<Control> Children(Control p){foreach(Control c in p.Controls){yield return c;foreach(var child in Children(c))yield return child;}}
  [STAThread] static int Main(){try{
   foreach(bool dark in new[]{false,true})using(var form=new BundleDownloadForm()){
    form.SetTheme(dark,false);form.Show();Application.DoEvents();var controls=Children(form).ToArray();
    Check(form.Text=="Скачать комплект","Downloader uses its module title");
    var journalButton=controls.OfType<BrandButton>().Single(b=>b.Text=="Журнал");
    var exitButton=controls.OfType<BrandButton>().Single(b=>b.Text=="Закрыть");
    Check(journalButton.Parent==exitButton.Parent && journalButton.Left<exitButton.Left && !controls.OfType<Button>().Any(b=>b.Text=="Открыть журнал"),"Journal entry is in the footer only");
    journalButton.PerformClick();Application.DoEvents();
    var popup=form.OwnedForms.Single(f=>f.Text=="Журнал загрузки комплекта");
    Check(Children(popup).OfType<BrandButton>().Any(b=>b.Text=="Открыть журнал"),"Journal file action remains in the separate window");
    popup.Close();Application.DoEvents();
    Check(!controls.OfType<ServiceGrid>().Any(),"No per-file grid in primary module");Check(!controls.OfType<NumericUpDown>().Any(),"No concurrency selector");
    var choices=controls.OfType<BrandCheckBox>().OrderBy(c=>c.Top).ThenBy(c=>c.Left).ToArray();
    Check(choices.Select(c=>c.Text).SequenceEqual(new[]{"Компоненты менеджера","Библиотеки и .NET","SQL server и SSMS","Драйверы ККТ","Программы, службы и агенты Барс","Прикладные программы","Утилиты и прошивки","Обои для рабочего стола","Драйверы банковских терминалов"}),"Nine logically grouped sections in row order");
    Check(choices[0].Checked&&choices.Skip(1).All(c=>!c.Checked),"Only manager components selected by default");
    Check(choices.All(c=>c.Enabled),"BARS downloads and all other sections are available");
    Check((GetWindowLong(form.Handle,-16)&0x00050000)==0,"Window policy blocks manual resize and maximize");Check(controls.OfType<BrandButton>().Any(b=>b.Text=="Результаты"),"Reopen results button");Check(controls.OfType<JournalTextBox>().Count()==1,"Embedded journal");Check(controls.OfType<BundleProgressBar>().Count()==1&&!controls.OfType<ProgressBar>().Any(),"Branded progress only");
    var buttons=controls.OfType<BrandButton>().Where(b=>new[]{"Проверить","Скачать","Результаты","Отменить","В меню","Закрыть"}.Contains(b.Text)).ToArray();Check(buttons.Length==6&&buttons.Where(b=>b.Visible).GroupBy(b=>b.Parent).All(row=>row.Max(b=>b.Height)-row.Min(b=>b.Height)<=1),"Equal heights within visible rows (DPI rounding <=1px)");
    var pause=controls.OfType<BrandButton>().Single(b=>b.Text=="Пауза");
    var progress=controls.OfType<BundleProgressBar>().Single();
    var stop=buttons.Single(b=>b.Text=="Отменить");
    Check(pause.Parent==progress && stop.Parent==progress && !pause.Visible && !stop.Visible &&
        progress.PauseLowerButton.Text=="Закрыть","Transfer controls stay in the progress area and are hidden while idle");
    controls.OfType<BrandButton>().Single(b=>b.Text=="В меню").PerformClick();Check(form.MenuRequested,"Module menu request");
   }
   using(var sqlOnly=new BundleDownloadForm(sqlOnly:true)){
    var selected=Children(sqlOnly).OfType<BrandCheckBox>().Where(c=>c.Checked).ToArray();
    Check(selected.Select(c=>c.Text).SequenceEqual(new[]{"Компоненты менеджера","SQL server и SSMS"}),"SQL entry point selects SQL and default manager components");
   }
   var noGroups=new HashSet<string>();
   var sqlGroup=new HashSet<string>{"SQL"};
   var sqlChoice=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"SQL 2022"};
   var softwareGroup=new HashSet<string>{"Программы"};
   foreach(string path in new[]{"/_soft/_Bars/Soft/168/CashDesk.exe","/_soft/_Bars/Services/Agent.7z",
       "/_soft/_Bars/Android/Test.apk","/_soft/_Soft/Bandicam.7z",
       "/_soft/AnyDesk.exe","/_soft/Readme.txt"})
   {
    var file=new BundleRemoteFile {Path=path};
    Check(BundleDownloadForm.IncludesFile(file,noGroups,true,null),"BARS includes "+path);
    Check(!BundleDownloadForm.IncludesFile(file,sqlGroup,false,sqlChoice),"SQL excludes "+path);
    Check(BundleDownloadForm.IncludesFile(file,softwareGroup,false,null)==(path.Count(ch=>ch=='/')==2),
     "Individual software selection includes only root files "+path);
   }
   foreach(string path in new[]{"/_soft/_SQL/SQL 2022/ISO/setup.exe","/_sql/SQL 2022/setup.exe","/SQL/SQL 2022/setup.exe"})
   {
    var file=new BundleRemoteFile {Path=path};
    Check(!BundleDownloadForm.IncludesFile(file,noGroups,true,sqlChoice),"BARS excludes SQL "+path);
    Check(BundleDownloadForm.IncludesFile(file,sqlGroup,false,sqlChoice),"SQL still includes selected set "+path);
    Check(!BundleDownloadForm.IncludesFile(file,sqlGroup,true,new HashSet<string>()),"No group bypasses SQL folder selection");
   }
   var libraryGroup=new HashSet<string>{"Библиотеки"};
   var launcherFile=new BundleRemoteFile{Path="/_barsmanager/launcher.zip"};
   var componentGroup=new HashSet<string>{"Запускатель"};
   var driverGroup=new HashSet<string>{"Драйверы ККТ"};
   foreach(var path in new[]{"/_soft/_Drivers/ATOL/setup.exe","/_soft/_drivers/Vendor/nested/readme.txt"})
   {
    var driver=new BundleRemoteFile{Path=path};
    Check(BundleDownloadForm.IncludesFile(driver,driverGroup,false,null),"Driver selection includes "+path);
    Check(!BundleDownloadForm.IncludesFile(driver,noGroups,true,null),"BARS excludes "+path);
    Check(!BundleDownloadForm.IncludesFile(driver,softwareGroup,false,null),"Applications exclude "+path);
   }
   Check(BundleDownloadForm.IncludesFile(launcherFile,componentGroup,false,null),"Manager components include launcher files");
   Check(!BundleDownloadForm.IncludesFile(launcherFile,libraryGroup,false,null),"Libraries exclude launcher files");
   Check(!BundleDownloadForm.IncludesFile(launcherFile,noGroups,true,null),"BARS does not select launcher without libraries");
   Check(!BundleDownloadForm.IncludesFile(launcherFile,sqlGroup,false,sqlChoice),"SQL does not select launcher");
   Check(!BundleDownloadForm.IncludesFile(new BundleRemoteFile{Path="/_libraries/fixture.exe"},noGroups,true,null),
    "Downloading _soft does not select other branches");
   string temporary=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"bars-logs-path-"+Guid.NewGuid().ToString("N"));
   try {
    string folder=System.IO.Directory.CreateDirectory(System.IO.Path.Combine(temporary,"Program")).FullName;
    string setting=System.IO.Path.Combine(temporary,"settings","logs.txt");
    ApplicationLogsForm.RememberFolder(setting,folder);
    ApplicationLogsForm.RememberFolder(setting,System.IO.Path.Combine(temporary,"missing"));
    Check(ApplicationLogsForm.ReadFolderPreference(setting)==folder,"Last valid folder survives reopening");
    string admin = Path.Combine(folder, "Installed", "2026", "Administrator");
    string cashDesk = Path.Combine(folder, "CashDesk");
    string adminExe = Path.Combine(admin, "Bars.Administrator.exe");
    string cashExe = Path.Combine(cashDesk, "Bars.CashDesk.exe");
    Directory.CreateDirectory(Path.Combine(admin, "Logs"));
    Directory.CreateDirectory(Path.Combine(cashDesk, "Logs"));
    File.WriteAllText(adminExe, "discovery fixture");
    File.WriteAllText(cashExe, "discovery fixture");
    File.WriteAllText(Path.Combine(cashDesk, "unins000.exe"), "ignored");
    File.WriteAllText(Path.Combine(cashDesk, "CamCapture.exe"), "ignored");
    File.WriteAllText(Path.Combine(cashDesk, "Logs", "Bars.FakeLog.exe"), "ignored");
    string services = Directory.CreateDirectory(Path.Combine(folder, "Services", "Logs")).Parent.FullName;
    File.WriteAllText(Path.Combine(services, "Bars.Mobile.Service.exe"), "ignored");
    string archiveShelf = Directory.CreateDirectory(Path.Combine(folder, "Packages")).FullName;
    File.WriteAllText(Path.Combine(archiveShelf, "Bars.CashDesk_v2.12.2.168.exe"), "ignored");
    int skipped;
    Check(ApplicationLogsForm.FolderApplications(folder, System.Threading.CancellationToken.None, out skipped)
        .Select(program => program.Path).SequenceEqual(new[] { cashExe, adminExe }) && skipped == 0, "Only installed clients are found across nested folders");
    using (var cancelled = new System.Threading.CancellationTokenSource())
    {
     cancelled.Cancel();
     bool interrupted = false;
     try { ApplicationLogsForm.FolderApplications(folder, cancelled.Token, out skipped); }
     catch (OperationCanceledException) { interrupted = true; }
     Check(interrupted, "Folder scan honors cancellation");
    }

    using(var logs=new ApplicationLogsForm()){
     var buttons=Children(logs).OfType<BrandButton>().ToArray();
     Check(buttons.Any(button=>button.Text=="Выбрать папку")&&!buttons.Any(button=>button.Text=="Выбрать файл…"),"Logs expose only a folder picker");
     logs.Show();
     var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
     var scan = typeof(ApplicationLogsForm).GetMethod("ScanFolder", flags);
     var old = (System.Threading.Tasks.Task)scan.Invoke(logs, new object[] { admin });
     var pending = (System.Threading.Tasks.Task)scan.Invoke(logs, new object[] { folder });
     var watch = System.Diagnostics.Stopwatch.StartNew();
     while ((!pending.IsCompleted || !old.IsCompleted) && watch.ElapsedMilliseconds < 5000)
     { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
     Check(pending.IsCompleted && old.IsCompleted, "Folder scans finish");
     pending.GetAwaiter().GetResult();
     old.GetAwaiter().GetResult();
     var grid = Children(logs).OfType<DataGridView>().Single();
     var collect = buttons.Single(button => button.Text == "Собрать логи");
     Check(grid.Rows.Count == 2 && !collect.Enabled && grid.SelectedRows.Count == 0, "Multiple sources require an explicit selection. Rows: " + grid.Rows.Count +
        "; selected: " + grid.SelectedRows.Count + "; collect: " + collect.Enabled);
     var selectedPath = Children(logs).OfType<BrandTextBox>().Single();
     var cashRow = grid.Rows.Cast<DataGridViewRow>().Single(row => Convert.ToString(row.Cells[1].Value) == cashExe);
     var adminRow = grid.Rows.Cast<DataGridViewRow>().Single(row => Convert.ToString(row.Cells[1].Value) == adminExe);
     grid.CurrentCell = cashRow.Cells[0];
     Check(selectedPath.Text == cashExe && collect.Enabled &&
        Children(logs).OfType<Label>().Any(label => label.Text.Contains(Path.Combine(cashDesk, "Logs"))),
        "A row transition updates the executable and its Logs folder synchronously");
     Directory.Move(Path.Combine(admin, "Logs"), Path.Combine(admin, "Logs-removed"));
     for (int click = 0; click < 20; click++)
     {
        grid.CurrentCell = adminRow.Cells[0];
        Check(selectedPath.Text == adminExe && collect.Enabled, "Selection uses the scan snapshot without querying disk");
        grid.CurrentCell = cashRow.Cells[0];
        Check(selectedPath.Text == cashExe && collect.Enabled, "Switching back keeps the highlighted path in sync");
     }
     var touch = (ServiceGrid)grid;
     Rectangle adminCell = grid.GetCellDisplayRectangle(0, adminRow.Index, true);
     var point = new Point(adminCell.Left + adminCell.Width / 2, adminCell.Top + adminCell.Height / 2);
     touch.TouchMouse(0x201, point, true);
     var moved = new Point(point.X, point.Y - 30);
     touch.TouchMouse(0x200, moved, true);
     touch.TouchMouse(0x202, moved, true);
     Check(selectedPath.Text == cashExe, "Touch scroll does not change the selected program");
     touch.TouchMouse(0x201, point, true);
     touch.TouchMouse(0x202, point, true);
     Check(selectedPath.Text == adminExe, "A touch tap shows the corresponding path");
     logs.Close();
    }
   }finally{if(System.IO.Directory.Exists(temporary))System.IO.Directory.Delete(temporary,true);}
   string customRoot=Path.Combine(Path.GetTempPath(),"Комплект в другой папке");
   Check(BarsPackagesForm.PackageFolder(customRoot,false)==Path.Combine(customRoot,"_soft","_Bars","Soft"),"BARS programs use the selected bundle root");
   Check(BarsPackagesForm.PackageFolder(customRoot,true)==Path.Combine(customRoot,"_soft","_Bars","Services"),"BARS services use the selected bundle root");
   Check(BarsPackagePaths.Branch(false)=="/_soft/_Bars/Soft" && BarsPackagePaths.Branch(true)=="/_soft/_Bars/Services" &&
         BarsPackagePaths.AndroidBranch=="/_soft/_Bars/Android","published BARS branches");
   string fixtureRoot=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
   try{
    string legacyBranch=Directory.CreateDirectory(Path.Combine(fixtureRoot,"_soft","_Bars","_Soft")).FullName;
    Check(BarsPackagesForm.PackageFolder(fixtureRoot,false)==legacyBranch,"legacy bundle");
    string currentBranch=Directory.CreateDirectory(Path.Combine(fixtureRoot,"_soft","_Bars","Soft")).FullName;
    Check(BarsPackagesForm.PackageFolder(fixtureRoot,false)==currentBranch,"current branch takes precedence");
    string atolRoot=Path.Combine(fixtureRoot,"_soft","_Drivers","ATOL");
    foreach(string edition in new[]{"Standard","TS_PIOT","unknown",""})
    foreach(string bits in new[]{"32","64"})
     File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(atolRoot,edition)).FullName,"KKT10-10.42.33.999-windows"+bits+"-setup.exe"),"");
    var foundDrivers=BarsPackagePaths.DriverFiles(atolRoot).ToArray();
    Check(foundDrivers.Length==4 && foundDrivers.Count(p=>p.Contains("TS_PIOT"))==2 && foundDrivers.Count(p=>p.Contains("Standard"))==2,"same driver names remain distinct by edition and architecture");
   }finally{if(Directory.Exists(fixtureRoot))Directory.Delete(fixtureRoot,true);}
   var nextVersion=new Version(2,3,104,0);
   string standard=Path.Combine(customRoot,"Bars.Automation.Manager.2.3.103.exe");
   string renamed=Path.Combine(customRoot,"Менеджер автоматизации Барс 2.3.102.exe");
   string custom=Path.Combine(customRoot,"My portable manager.exe");
   string next=Path.Combine(customRoot,"Bars.Automation.Manager.2.3.104.exe");
   Check(ManagerUpdates.ReleaseFileName(nextVersion)==Path.GetFileName(next),"Canonical release asset name");
   Check(ManagerUpdates.UpdatedPath(standard,nextVersion)==next,"Standard executable advances its version");
   Check(ManagerUpdates.UpdatedPath(renamed,nextVersion)==next,"Previous Russian executable is renamed to the standard");
   Check(ManagerUpdates.UpdatedPath(custom,nextVersion)==custom,"Custom executable names remain unchanged");
   Check(BundleFolders.DefaultRoot==@"C:\Менеджер автоматизации Барс","Renamed default bundle folder");
   Check(BundleFolders.PackageDestination(BundleFolders.DefaultRoot,"/_barsmanager/NDP48-x86-x64-AllOS-ENU.exe")==Path.Combine(BundleFolders.DefaultRoot,"_barsmanager","NDP48-x86-x64-AllOS-ENU.exe"),"Framework uses the new installer folder");
   using(var hub=new ManagerHub()){
    Check(hub.Text=="Менеджер автоматизации Барс","Launcher title matches the new product name");
    hub.Show();Application.DoEvents();var all=Children(hub).ToArray();Check(!all.OfType<Label>().Any(l=>l.Text.StartsWith("Версия ")),"No launcher version label");
    var bundle=all.OfType<BrandButton>().Single(b=>b.Text=="Скачать комплект");var guide=all.OfType<BrandButton>().Single(b=>b.Text=="Инструкция");var about=all.OfType<Button>().Single(b=>b.AccessibleName=="О программе");var exit=all.OfType<BrandButton>().Single(b=>b.Text=="Закрыть программу");Check(about.Text=="ИНСТРУМЕНТЫ АВТОМАТИЗАЦИИ"&&about.Width>about.Height,"The launcher title opens About");Check(about.PointToScreen(Point.Empty).Y<guide.PointToScreen(Point.Empty).Y&&guide.Left<bundle.Left&&bundle.Left<exit.Left,"About is above the cards and footer actions retain their order");Check(Math.Abs(bundle.Width-guide.Width)<=1&&Math.Abs(guide.Width-exit.Width)<=1,"Equal text button widths");Check((GetWindowLong(hub.Handle,-16)&0x00050000)==0,"Launcher keeps the fixed native window policy");
    string fixture=Path.Combine(Path.GetTempPath(),"bars-downloader-navigation-"+Guid.NewGuid().ToString("N"));
    try {
     string libraries=Directory.CreateDirectory(Path.Combine(fixture,"_libraries")).FullName;
     Directory.CreateDirectory(Path.Combine(fixture,"_tools"));
     File.WriteAllText(Path.Combine(libraries,"fixture.msi"),"navigation fixture");
     BundlePreferences.UseDiscoveredRoot(BundleSection.Any,fixture);
     bundle.PerformClick();
     var wait=System.Diagnostics.Stopwatch.StartNew();
     while(hub.Visible&&wait.ElapsedMilliseconds<5000){Application.DoEvents();System.Threading.Thread.Sleep(10);}
     Check(hub.RequestedModuleType==typeof(BundleDownloadForm)&&!hub.Visible,"Launcher opens downloader after background bundle lookup");
     using(var downloader=hub.RequestedModule())
      Check(Children(downloader).OfType<BrandTextBox>().Any(field=>field.Text==fixture),"Downloader receives the matched bundle root");
    }finally{
     BundlePreferences.UseDiscoveredRoot(BundleSection.Any,null);
     if(Directory.Exists(fixture))Directory.Delete(fixture,true);
    }
   }
   using(var software=new SoftwareManagerForm(true)){Check((GetWindowLong(software.Handle,-16)&0x00050000)==0,"Software follows the fixed native window policy");Check(!Children(software).OfType<Label>().Any(l=>l.Cursor==Cursors.Hand&&l.Text.Contains("комплект")),"No clickable software status");}
   using(var tools=new ToolsDeploymentForm(true)){Check((GetWindowLong(tools.Handle,-16)&0x00050000)==0,"Tools follows the fixed native window policy");}
   using(var library=new LibraryManagerForm(true)){library.Show();Application.DoEvents();var all=Children(library).ToArray();Check(!all.OfType<Label>().Any(l=>l.Cursor==Cursors.Hand&&l.Text.Contains("комплект")),"No clickable library status");var journal=all.OfType<BrandButton>().Single(b=>b.Text=="Журнал");var exit=all.OfType<BrandButton>().Single(b=>b.Text=="Закрыть");Check(journal.Parent==exit.Parent&&journal.Left<exit.Left,"Journal and close are in the same footer");}
   using(var result=new BundleDifferencesForm(new[]{new[]{"test.exe","Нет в папке — скачать"}})){result.Show();Application.DoEvents();Check((GetWindowLong(result.Handle,-16)&0x00050000)==0,"Results follows the fixed native window policy");Check(Children(result).OfType<ServiceGrid>().Single().Rows.Count==1,"Only supplied differences appear");}
   Console.WriteLine("PASS: "+count+" compact downloader/navigation/window policy checks. No network.");return 0;
  }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
 }
}
