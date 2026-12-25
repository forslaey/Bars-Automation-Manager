using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace ServiceTool
{
 internal static class BundleTests
 {
  static int count;
  static void Check(bool ok,string message)
  {
    count++;
    if (!ok) throw new Exception(message);
    if (Environment.GetEnvironmentVariable("BARS_TRACE_TESTS") == "1")
      Console.WriteLine(count + " " + message);
  }
  private sealed class FixtureBarsPackages : BarsPackagesForm
  {
    internal FixtureBarsPackages(bool services, string root) : base(services, root) { }
  }

  private static void WaitForPackageScan(Func<bool> finished)
  {
    var timer = System.Diagnostics.Stopwatch.StartNew();
    while (!finished() && timer.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(5); }
    Check(finished(), "Package scan completed");
  }

  internal static void CheckBarsShortcutRows(string root)
  {
    Check(BarsPackagePaths.DisplayVersion("Bars.PaymentProcessing.Service.0.14.1.win-x64.zip", null)=="0.14.1","Dotted version before platform");
    Check(BarsPackagePaths.DisplayVersion("HttpService.1.24.zip",null)=="1.24","Two-part service version");
    Check(BarsPackagePaths.DisplayVersion("Bars_AccessControllers_Agent_Service_v1_3_0_build_242_win_x64.zip",null)=="1.3.0\r\nСборка 242","Agent version and build");
    Check(BarsPackagePaths.DisplayVersion("DKLinkMark_1.3.0.build.76_win-x64.zip",null)=="1.3.0\r\nСборка 76","Separate vendor build");
    Check(BarsPackagePaths.DisplayVersion("Bars.Service_win-x64.zip", null)=="Не указана","Architecture is not a version");
    Check(BarsPackagePaths.DisplayVersion("Bars.CashDesk_v2.12.2.168.exe",null)=="2.12.2.168","Release retained");
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var type = typeof(BarsPackagesForm);
    var toggle = type.GetMethod("Toggle", flags);
    foreach (bool services in new[] { false, true })
    {
      string source = Path.Combine(root, services ? "services" : "programs");
      Directory.CreateDirectory(source);
      string package = services ? "Bars.Agent.zip" : "Bars.Administrator_v2.12.2.168.exe";
      string packagePath = Path.Combine(source, package);
      if (services)
      {
        using (var stream = File.Create(packagePath))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
          archive.CreateEntry("fixture.txt");
      }
      else
        File.Copy(Assembly.GetExecutingAssembly().Location, packagePath);
      if (!services)
      {
        string android = Directory.CreateDirectory(Path.Combine(root,"Android")).FullName;
        using (var stream = File.Create(Path.Combine(android,"Bars Terminal.apk")))
        using (var apk = new ZipArchive(stream,ZipArchiveMode.Create))
          apk.CreateEntry("AndroidManifest.xml");
        BarsAndroidPackages.Copy(Path.Combine(android,"Bars Terminal.apk"),Path.Combine(root,"apk-output"),
          "Bars Terminal.apk",CancellationToken.None,null);
        Check(File.Exists(Path.Combine(root,"apk-output","Bars Terminal.apk")),"Local APK is copied to the selected folder");
      }
      using (var form = new FixtureBarsPackages(services, source))
      {
        type.GetField("bundleRoot", flags).SetValue(form, root);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new System.Drawing.Point(-18000, -18000);
        form.ShowInTaskbar = false;
        form.Show();
        Application.DoEvents();
        var grid = (ServiceGrid)type.GetField("grid", flags).GetValue(form);
        int uiThread = Thread.CurrentThread.ManagedThreadId;
        grid.RowsRemoved += delegate {
          if (Thread.CurrentThread.ManagedThreadId != uiThread) throw new InvalidOperationException("Catalogue changed outside the UI thread");
        };
        var operation = type.GetField("operation", flags);
        WaitForPackageScan(() => operation.GetValue(form) == null);
        var refreshMethod = type.GetMethod("RefreshRows", flags);
        Action refreshRows = () =>
        {
          var refresh = (Task)refreshMethod.Invoke(form, new object[] { CancellationToken.None, false });
          WaitForPackageScan(() => refresh.IsCompleted);
          refresh.GetAwaiter().GetResult();
        };
        if (!services)
        {
          Check(grid.Rows.Count == 2 && Equals(grid.Rows[0].Cells[1].Value, "Приложения для Windows") &&
            Equals(grid.Rows[1].Cells[1].Value, "Приложения для Android"), "Programs start with two platform roots");
          toggle.Invoke(form,new object[]{1,1});
          Check(Equals(grid.Rows[2].Cells[1].Value,"Bars Terminal.apk"),"Expanding Android lists the local APK");
          toggle.Invoke(form,new object[]{2,1});
          var apply = (BrandButton)type.GetField("apply",flags).GetValue(form);
          Check(apply.Enabled && apply.Text=="Копировать APK" && Equals(grid.Rows[2].Cells[5].Value,false),
            "The selected APK offers copying and no shortcut");
          toggle.Invoke(form,new object[]{2,1});
          toggle.Invoke(form,new object[]{1,1});
        }
        int index = 0;
        while (index < grid.Rows.Count && !Equals(grid.Rows[index].Cells[1].Value, package))
        {
          toggle.Invoke(form, new object[] { index, 1 });
          index++;
        }
        Check(index < grid.Rows.Count, "Fixture package row is displayed");
        var row = grid.Rows[index];
        toggle.Invoke(form, new object[] { index, 1 });
        Check(Equals(row.Cells[0].Value, true) && Equals(row.Cells[5].Value, true), "Row selection requests a shortcut");
        refreshRows();
        Check(Object.ReferenceEquals(grid.Rows[index], row) && Equals(row.Cells[5].Value, true), "A repeated scan keeps the expanded row and shortcut");
        toggle.Invoke(form, new object[] { index, 5 });
        Check(Equals(row.Cells[0].Value, true) && Equals(row.Cells[5].Value, false), "Shortcut can be disabled separately");
        toggle.Invoke(form, new object[] { index, 1 });
        Check(Equals(row.Cells[0].Value, false) && Equals(row.Cells[5].Value, false), "Row deselection clears the shortcut");
        refreshRows();
        Check(Object.ReferenceEquals(grid.Rows[index], row) && Equals(row.Cells[5].Value, false), "A repeated scan keeps the cleared shortcut");
        toggle.Invoke(form, new object[] { index, 5 });
        Check(Equals(row.Cells[0].Value, true) && Equals(row.Cells[5].Value, true), "Clicking the shortcut also selects the unmarked row");
        toggle.Invoke(form, new object[] { index, 1 });
        Check(Equals(row.Cells[0].Value, false) && Equals(row.Cells[5].Value, false), "Deselecting a marked row clears both marks");
        Check(grid.TouchScrollingEnabled, "BARS catalogue supports touch scrolling");
        var bounds = grid.GetCellDisplayRectangle(1, index, true);
        var point = new System.Drawing.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        Check(bounds.Width > 0 && bounds.Height > 0 && grid.TouchMouse(0x201, point, true), "Package row receives a touch press");
        grid.TouchMouse(0x202, point, true);
        Check(Equals(row.Cells[0].Value, true) && Equals(row.Cells[5].Value, true), "A single touch selects the row and shortcut");
        var end = new System.Drawing.Point(point.X, point.Y - 80);
        grid.TouchMouse(0x201, point, true);
        grid.TouchPan(point, true, false);
        grid.TouchPan(end, false, false);
        grid.TouchMouse(0x202, end, true);
        Check(Equals(row.Cells[0].Value, true) && Equals(row.Cells[5].Value, true), "A gesture starting on the row preserves both checks");

        var selectedSource = (BrandComboBox)type.GetField("sourcePicker", flags).GetValue(form);
        Func<string, DataGridViewRow> findRow = name =>
        {
          var found = grid.Rows.Cast<DataGridViewRow>().SingleOrDefault(item => Equals(item.Cells[1].Value, name));
          if (found == null) throw new InvalidOperationException("Missing package " + name + " in " + form.Text + ", " +
            selectedSource.Text + ". Rows: " + String.Join(", ", grid.Rows.Cast<DataGridViewRow>().Select(item => item.Cells[1].Value)));
          return found;
        };
        Check(Equals(row.Cells[3].Value, "Локальный комплект"), "An unchecked network source is omitted");

        selectedSource.SelectedIndex = 1;
        WaitForPackageScan(() => operation.GetValue(form) == null);
        Check(Equals(findRow(package).Cells[3].Value, "Локальный комплект"), "Picking Yandex does not claim that a file is available there");
        string onlineOnly = services ? "Bars.OtherAgent.zip" : "Bars.Exporter_v2.12.2.168.exe";
        string branch = BarsPackagePaths.Branch(services);
        var localRow = findRow(package);
        var yandexFiles = new List<BundleRemoteFile> { new BundleRemoteFile { Path = branch + "/" + package, Size = 4000000 } };
        type.GetField("yandexFiles", flags).SetValue(form, yandexFiles);
        refreshRows();
        Check(Object.ReferenceEquals(localRow, findRow(package)) &&
            Equals(localRow.Cells[3].Value, "Локальный комплект / Яндекс Диск") &&
            localRow.Cells[3].ToolTipText.Contains("не подтверждено"),
            "Matching Yandex catalogue updates the existing row without assuming identical content");

        yandexFiles.Add(new BundleRemoteFile { Path = branch + "/" + onlineOnly, Size = 4000000 });
        if (!services)
        {
          type.GetField("androidFiles", flags).SetValue(form, new List<BundleRemoteFile>
          {
            new BundleRemoteFile { Path = BarsPackagePaths.AndroidBranch + "/Bars Terminal.apk" },
            new BundleRemoteFile { Path = BarsPackagePaths.AndroidBranch + "/Bars Mobile.apk" }
          });
        }
        refreshRows();
        Check(Equals(findRow(package).Cells[3].Value, "Локальный комплект / Яндекс Диск") &&
            Equals(findRow(onlineOnly).Cells[3].Value, "Яндекс Диск"), "Yandex displays a second source only for matching local packages");
        Check(Equals(findRow(package).Cells[0].Value, true) && Equals(findRow(package).Cells[5].Value, true),
            "A catalogue update preserves both package marks");

        if (!services)
        {
          toggle.Invoke(form, new object[] { findRow("Приложения для Android").Index, 1 });
          Check(Equals(findRow("Bars Terminal.apk").Cells[3].Value, "Локальный комплект / Яндекс Диск") &&
              Equals(findRow("Bars Mobile.apk").Cells[3].Value, "Яндекс Диск"), "APK source reflects the checked Yandex listing");
        }
        selectedSource.SelectedIndex = 0;
        WaitForPackageScan(() => operation.GetValue(form) == null);
        Check(Equals(findRow(package).Cells[3].Value, "Локальный комплект") &&
            !grid.Rows.Cast<DataGridViewRow>().Any(item => Equals(item.Cells[1].Value, onlineOnly)),
            "Changing source clears the previous network result");
        var officialFiles = new List<BarsReleaseCatalog.Artifact>
        {
          new BarsReleaseCatalog.Artifact { fileName = package, sizeBytes = 4000000, Channel = "stable" },
          new BarsReleaseCatalog.Artifact { fileName = onlineOnly, sizeBytes = 4000000, Channel = "stable" }
        };
        type.GetField("remote", flags).SetValue(form, officialFiles);
        refreshRows();
        Check(Equals(findRow(package).Cells[3].Value, "Локальный комплект / Официальный репозиторий") &&
            Equals(findRow(onlineOnly).Cells[3].Value, "Официальный репозиторий"), "The official repository displays the same local/network format");

        if (!services)
        {
          if (!grid.Rows.Cast<DataGridViewRow>().Any(item => Equals(item.Cells[1].Value, "Bars Terminal.apk")))
            toggle.Invoke(form, new object[] { findRow("Приложения для Android").Index, 1 });
          Check(Equals(findRow("Bars Terminal.apk").Cells[3].Value, "Локальный комплект") &&
              !grid.Rows.Cast<DataGridViewRow>().Any(r => Equals(r.Cells[1].Value, "Bars Mobile.apk")), "Changing source clears Android cloud data");
        }
      }
    }
    string target = Directory.CreateDirectory(Path.Combine(root, "Agent")).FullName;
    string desktop = Path.Combine(root, "Desktop");
    ToolsDeployment.FolderShortcutAt(target, desktop);
    Check(File.Exists(Path.Combine(desktop, "Agent.lnk")), "The extracted folder gets a desktop shortcut");
  }

  internal static void CheckInstallDestinationAndProgress(string root)
  {
    string[] single = { "Administrator" };
    string[] multiple = { "Administrator", "CashDesk" };
    string bars = Path.Combine(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), "Bars");
    Check(BarsPackagesForm.InstallStart(single) == Path.Combine(bars, "Administrator"), "Single setup opens at the installer's full path");
    Check(BarsPackagesForm.InstallStart(multiple) == bars, "Batch installation opens at the shared parent");
    Check(BarsPackagesForm.ApplyTargets(BarsPackagesForm.InstallStart(single), single, false).Single() == Path.Combine(bars, "Administrator"),
        "An existing product suffix is not duplicated");
    Check(BarsPackagesForm.ApplyTargets(root, multiple, false).SequenceEqual(multiple.Select(folder => Path.Combine(root, folder))),
        "Each program uses its own subfolder of the custom parent");
    foreach (bool dark in new[] { false, true })
    {
        string missing = Path.Combine(root, "new-bars", "Administrator");
        using (var picker = new BrandPathDialog("Выбери папку для установки", missing, null, null, null, true, false, true, suggestNewFolder: true))
        {
            picker.SetTheme(dark, false);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            picker.StartPosition = FormStartPosition.Manual;
            picker.Location = new System.Drawing.Point(-20000, -20000);
            var accept = (Control)picker.AcceptButton;
            using (var submit = new System.Windows.Forms.Timer { Interval = 30 })
            {
                submit.Tick += delegate
                {
                    if (accept.Enabled && accept.CanSelect && timer.ElapsedMilliseconds >= 100)
                        picker.AcceptButton.PerformClick();
                    if (timer.ElapsedMilliseconds < 10000) return;
                    submit.Stop();
                    picker.Close();
                };
                submit.Start();
                DialogResult result = picker.ShowDialog();
                Check(result == DialogResult.OK && picker.SelectedPath == missing && !Directory.Exists(missing),
                    "The brand picker accepts a new default without creating it before installation. Result=" +
                    result + ", selected=" + picker.SelectedPath + ", expected=" + missing);
            }
        }
    }
    using (var progress = new DownloadProgressView())
    {
        progress.BeginOperation("Выполняется тихая установка…", tasks: 2, showElapsed: true);
        progress.Report(new TransferProgress { Stage = "[1/2] Выполняется тихая установка…", File = "Administrator.exe" });
        var first = progress.Snapshot;
        Check(first.StartedAt >= 0 && DownloadProgressView.StatusText(first, 8) ==
            "[1/2] Выполняется тихая установка… Прошло 00:00:08. Файл: Administrator.exe", "Live installation status includes package, index and elapsed time");
        progress.CompleteStep();
        progress.Report(new TransferProgress { Stage = "[2/2] Выполняется распаковка…", File = "Agent.zip", Bytes = 25, Total = 100 });
        var second = progress.Snapshot;
        Check(second.StartedAt == first.StartedAt && Math.Abs(second.Overall - .625) < .001 &&
            DownloadProgressView.StatusText(second, 12).Contains("00:00:12. Файл: Agent.zip"), "The elapsed clock and item count survive another step and byte reports");
        Check(DownloadProgressView.StatusText(second, 12, inlineDetails: true).Contains("Выполнено задач: 1 из 2. Прошло"),
            "Inline task count reads as a separate phrase");
        progress.Stage("Готово", complete: true);
        Check(progress.Snapshot.Complete && progress.Snapshot.StartedAt < 0, "Finish stops the elapsed indicator");
    }
  }
  [STAThread] static int Main()
  {
    // Match the launcher message loop. DoEvents alone can resume an awaited scan on a pool thread.
    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
    int result = 1;
    EventHandler start = null;
    start = delegate {
      Application.Idle -= start;
      try { result = RunTests(); } finally { Application.ExitThread(); }
    };
    Application.Idle += start;
    Application.Run();
    return result;
  }

  static int RunTests()
  {
   string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"bundle-fixtures-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
   try
   {
    foreach(string bad in new[]{"/../escape.exe","/a/../../escape.exe","/a:stream","/CON.exe","/a./b","/a//b","relative.exe","/LPT1.txt"})
    {bool denied=false;try{YandexBundleSource.LocalPath(root,bad);}catch(InvalidDataException){denied=true;}Check(denied,"Unsafe path accepted: "+bad);}
    string local=BundleFolders.PackageDestination(root,"/Microsoft .NET/test.exe");Check(local.StartsWith(root,StringComparison.OrdinalIgnoreCase),"Path containment");Directory.CreateDirectory(Path.GetDirectoryName(local));File.WriteAllText(local,"fixture only");
    string hash=YandexBundleSource.Hash(local,CancellationToken.None);Check(hash.Length==64,"SHA256");
    var file=new BundleRemoteFile {Path="/Microsoft .NET/test.exe",Sha256=hash,Size=new FileInfo(local).Length};var receipts=new BundleReceipts(root);
    Check(!receipts.CanReplace(file,hash),"Unknown file must not be replaceable");receipts.Record(file);Check(receipts.CanReplace(file,hash),"Unchanged managed installer");
    Check(BundlePublication.Matches(root,file,CancellationToken.None),"Legacy cloud path checks the published library copy");
    var canonical=new BundleRemoteFile {Path="/_libraries"+file.Path,Sha256=hash,Size=file.Size};
    Check(BundlePublication.Matches(root,canonical,CancellationToken.None)&&receipts.CanReplace(canonical,hash),"Canonical and legacy cloud paths share destination and receipt");
    Check(!receipts.CanReplace(file,new string('0',64)),"Edited managed installer protected");
    var config=new BundleRemoteFile {Path="/_tools/test.ini",Sha256=hash};receipts.Record(config);Check(!receipts.CanReplace(config,hash),"Configuration protected");
    var utility=new BundleRemoteFile {Path="/_tools/tool.exe",Sha256=hash};receipts.Record(utility);Check(!receipts.CanReplace(utility,hash),"Utility tree protected");
    var revised = new BundleRemoteFile { Path=file.Path, Sha256=new string('a',64), Size=file.Size };
    Check(BundleTransfer.PartPath(root,file)!=BundleTransfer.PartPath(root,revised),"Part keyed by remote content at any path length");
    string deep = Path.Combine(root, new string('d', Math.Max(8, 153 - root.Length)));
    string deepPart = BundleTransfer.PartPath(deep, new BundleRemoteFile { Path="/fixture.exe", Sha256=hash, Size=file.Size });
    Directory.CreateDirectory(Path.GetDirectoryName(deepPart));
    File.Copy(local, deepPart);
    BundlePackageIdentity.Read(deepPart, "/fixture.exe");
    Check(File.Exists(deepPart) && deepPart.Length < 230,"Checking metadata retains content in a long directory");
    var legacyFile = new BundleRemoteFile { Path="/legacy.zip", Sha256=hash, Size=file.Size };
    string legacyRoot = Path.Combine(root, new string('l', Math.Max(8, 156 - root.Length)));
    string legacyRelative = "/.bars-download/" + hash + "/legacy.zip.part";
    string legacyPart = YandexBundleSource.LocalPath(legacyRoot, legacyRelative);
    if (legacyPart.Length > 230 && legacyPart.Length < 260)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPart));
        File.Copy(local, legacyPart);
        new BundleTransfer(new YandexBundleSource()).Download(legacyFile, legacyRoot, null, _ => { }, CancellationToken.None);
        Check(!File.Exists(legacyPart) && File.Exists(BundleFolders.PackageDestination(legacyRoot, legacyFile.Path)),
            "Existing partial download migrates without network");
    }
    var discoveredRoot = Directory.CreateDirectory(Path.Combine(root, "adjacent")).FullName;
    for (int n = 0; n < 65; n++) Directory.CreateDirectory(Path.Combine(discoveredRoot, "folder-" + n.ToString("D3")));
    string foundAfterOldLimit = Directory.EnumerateDirectories(discoveredRoot).Skip(64).First();
    Directory.CreateDirectory(Path.Combine(foundAfterOldLimit, "_tools"));
    File.WriteAllText(Path.Combine(foundAfterOldLimit, "_tools", "fixture.zip"), "fixture");
    Check(BundleDiscovery.Find(BundleSection.Tools,null,null,null,new[] { discoveredRoot },CancellationToken.None)
        .Any(candidate => candidate.Root == foundAfterOldLimit), "Finds a bundle beyond the previous 64-folder limit");
    var same=new BundleRemoteFile {Path="/another.exe",Sha256=hash,Size=file.Size};
    Check(BundleTransfer.PartPath(root,file)!=BundleTransfer.PartPath(root,same),"Identical content independent parts");
    string part=BundleTransfer.PartPath(root,same);Directory.CreateDirectory(Path.GetDirectoryName(part));File.Copy(local,part);
    new BundleTransfer(new YandexBundleSource()).Download(same,root,null,bytes=>{},CancellationToken.None);
    Check(File.Exists(BundleFolders.PackageDestination(root,same.Path)),"Verified part published without network");
    var conflict=new BundleRemoteFile {Path="/conflict.exe",Sha256=hash,Size=file.Size};
    string target=BundleFolders.PackageDestination(root,conflict.Path);File.WriteAllText(target,"user changed");
    string conflictPart=BundleTransfer.PartPath(root,conflict);Directory.CreateDirectory(Path.GetDirectoryName(conflictPart));File.Copy(local,conflictPart);
    bool blocked=false;try{new BundleTransfer(new YandexBundleSource()).Download(conflict,root,hash,bytes=>{},CancellationToken.None);}catch(IOException){blocked=true;}
    Check(blocked&&File.ReadAllText(target)=="user changed","Destination conflict preserves original");
    Check(File.Exists(conflictPart),"Conflict preserves verified replacement");
    bool appeared = false;
    try { BundlePublication.Publish(conflictPart, target, null, CancellationToken.None, null); }
    catch(IOException) { appeared = true; }
    Check(appeared && File.ReadAllText(target) == "user changed" && File.Exists(conflictPart),
        "Publication preserves a file created after the queue snapshot");
    var versions = new[] { "Bars.Administrator_v2.12.2.168.exe", "Bars.Administrator_v2.12.1.166.exe" };
    Check(BarsPackagesForm.ApplyFolders(versions.Take(1), false).Single() == "Administrator", "Single installer retains its folder");
    CheckInstallDestinationAndProgress(root);
    CheckBarsShortcutRows(root);
    bool duplicatePrograms = false, duplicateServices = false;
    try { BarsPackagesForm.ApplyFolders(versions, false); } catch (IOException) { duplicatePrograms = true; }
    try { BarsPackagesForm.ApplyFolders(new[] { "Agent.zip", "agent.rar" }, true); } catch (IOException) { duplicateServices = true; }
    Check(duplicatePrograms && duplicateServices, "Install and extract plans reject shared target folders");
    using(var cancel=new CancellationTokenSource()){cancel.Cancel();bool cancelled=false;try{new BundleTransfer(new YandexBundleSource()).Download(file,root,hash,bytes=>{},cancel.Token);}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"Cancelled before network");}
    using(var form=new BundleDownloadForm()){form.Show();System.Windows.Forms.Application.DoEvents();Check(form.Visible,"Window opens without network");}
    BundleSession.Save(root,new[]{file,same});var saved=BundleSession.Load(root);Check(saved.Contains(file.Path+"|"+hash)&&saved.Count==2,"Queue persists content identity");
    BundleSession.Save(root,new BundleRemoteFile[0]);Check(BundleSession.Load(root).Count==0,"Completed queue cleared atomically");
    string owned=BundleTransfer.PartPath(root,new BundleRemoteFile {Path="/cleanup.bin",Sha256=hash});Directory.CreateDirectory(Path.GetDirectoryName(owned));File.WriteAllText(owned,"partial");
    string unrelated=Path.Combine(root,".bars-download","keep.txt");File.WriteAllText(unrelated,"user");
    Check(BundleMaintenance.Parts(root).Contains(owned),"Owned partial found");BundleMaintenance.CleanParts(root);
    Check(!File.Exists(owned)&&File.Exists(unrelated),"Cleanup preserves unknown service files");
    Check(receipts.CanReplace(file,hash),"Cleanup preserves receipts");
    var msi=new BundleRemoteFile {Path="/fixture.msi",Sha256=hash};receipts.Record(msi);Check(receipts.CanReplace(msi,hash),"Managed MSI eligible for metadata validation");
    bool unknownDenied=false;try{BundlePackageIdentity.ValidateUpgrade(local,local,file.Path);}catch(IOException){unknownDenied=true;}Check(unknownDenied,"Unknown installer identity cannot authorize replacement");
    Console.WriteLine("PASS: "+count+" bundle path/receipt/UI checks. Temporary fixtures only; no network/installers.");return 0;
   }
   catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
 }
}
