using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class SqlManagerTests
    {
        static int checks;
        static void Check(bool result, string detail) { if (!result) throw new Exception(detail); checks++; }
        static IEnumerable<Control> ControlsUnder(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var nested in ControlsUnder(child)) yield return nested;
            }
        }

        private static void WriteManifestFixture(string folder, SqlInstallStep[] steps)
        {
            string path = WindowsFilePath.ForIo(Path.Combine(folder, SqlInstallPackages.ManifestName));
            File.WriteAllText(path, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new { steps }));
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--wizard-fixture")
            {
                using (var signal = System.Threading.EventWaitHandle.OpenExisting(args[1]))
                    return signal.WaitOne(15000) ? 17 : 1;
            }
            string fixture = Path.Combine(Path.GetTempPath(), "bars-sql-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Application.EnableVisualStyles();
                string software = Path.Combine(fixture, "_soft");
                string express = Path.Combine(software, "_SQL", "SQL Server Express");
                Directory.CreateDirectory(express);
                File.WriteAllText(Path.Combine(express, "SQLEXPRESS_x64_RUS.exe"), "inert");
                File.WriteAllText(Path.Combine(express, "SQLServer2019_Update-KB5063757-x64.exe"), "inert");
                string knownName=BundleSqlFolders.Name(BundleCloudSource.Baseline().Single(file=>file.Path.EndsWith("/SQLEXPRESS_x64_RUS.exe",StringComparison.OrdinalIgnoreCase)));
                string partial=Path.Combine(software,"_SQL",knownName);
                Directory.CreateDirectory(partial);
                File.WriteAllText(Path.Combine(partial,"SQLServer2019_Update-KB5063757-x64.exe"),"inert");
                var partialSteps=SqlInstallPackages.Read(partial);
                var missingExpress=partialSteps.Single(step=>step.file=="SQLEXPRESS_x64_RUS.exe");
                Check(!File.Exists(Path.Combine(partial,missingExpress.file)),"Known partial SQL 2019 set shows missing Express installer");
                File.Delete(Path.Combine(partial,"SQLServer2019_Update-KB5063757-x64.exe"));
                Directory.Delete(partial);
                var steps = SqlInstallPackages.Read(express);
                Check(steps.Length == 2 && steps[0].file == "SQLEXPRESS_x64_RUS.exe", "Express installer precedes update");
                WriteManifestFixture(express, steps);
                Check(SqlInstallPackages.Read(express).Select(step => step.file).SequenceEqual(steps.Select(step => step.file)), "Manifest order round-trips");
                string studio = Path.Combine(fixture, "SSMS-fixture");
                string layout = Path.Combine(studio, "Offline Setup", "SSMS_22");
                string payload = Path.Combine(layout, "payload");
                Directory.CreateDirectory(payload);
                File.WriteAllText(Path.Combine(layout, "Layout.json"), "{}");
                File.WriteAllText(Path.Combine(layout, "Catalog.json"), "{}");
                File.WriteAllText(Path.Combine(layout, "vs_SSMS_22.exe"), "inert launcher");
                File.WriteAllText(Path.Combine(payload, "SSMS-Setup-unrelated.exe"), "inert cached file");
                Check(SqlInstallPackages.Read(studio).Single().file.EndsWith("SSMS_22/vs_SSMS_22.exe"),
                    "SSMS discovers the offline launcher and does not descend into the Visual Studio cache");
                string sql2022 = Path.Combine(fixture, "SQL Server 2022");
                Directory.CreateDirectory(sql2022);
                string installer2022 = Path.Combine(sql2022, "SQLServer2022-x64-RUS.iso");
                string key = Path.Combine(sql2022, "ket.txt");
                File.WriteAllText(key, "Test-only key", System.Text.Encoding.UTF8);
                Check(SqlInstallPackages.KeyFile(sql2022,installer2022) == key && SqlInstallPackages.ReadKeys(key) == "Test-only key",
                    "Edition keys are read from the selected suite");
                Check(!SqlInstallPackages.ShowsKeys(partial, Path.Combine(partial, "SQLEXPRESS_x64_RUS.exe")) &&
                    !SqlInstallPackages.ShowsKeys(sql2022, Path.Combine(sql2022, "SQLServer2022-KB5023127.exe")),
                    "2019 Express and SQL updates do not list keys");
                Check(SqlInstallPackages.RequiresShortPath(@"C:\SQL\" + new string('s',185) + "\\setup.exe") &&
                    !SqlInstallPackages.RequiresShortPath(@"C:\SQL\SQLServer2022-x64-RUS.iso"), "SQL reserves headroom for bootstrapper paths");
                string longFolder = Path.Combine(fixture, "long", new string('a',100), new string('b',100), new string('c',70));
                Directory.CreateDirectory(WindowsFilePath.ForIo(longFolder));
                Check(BundleFolders.PickerStart(longFolder) == longFolder, "The picker opens the requested long folder");
                string newFolder = NewFolderNameDialog.CreateAt(longFolder, "new folder");
                Check(WindowsFilePath.Directories(longFolder).Contains(newFolder), "The picker can create a folder beyond MAX_PATH");
                string longIso = Path.Combine(longFolder, "SQLServer2022-x64-RUS.iso");
                File.WriteAllText(WindowsFilePath.ForIo(longIso), "inert ISO payload");
                var longSteps = SqlInstallPackages.Read(longFolder);
                var longStep = longSteps.Single(step => step.file == Path.GetFileName(longIso));
                Check(SqlInstallPackages.Resolve(longFolder, longStep.file) == longIso, "Discover and resolve an ISO beyond MAX_PATH");
                WriteManifestFixture(longFolder, new[] { longStep });
                Check(SqlInstallPackages.Read(longFolder).Single().file == longStep.file, "Existing manifests can be read beyond MAX_PATH");
                string shortFolder = Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "sql-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
                try
                {
                    string staged = SqlInstallPackages.StageMedia(longIso, shortFolder, System.Threading.CancellationToken.None);
                    Check(longIso.Length > 260 && staged.Length < longIso.Length &&
                        Path.GetDirectoryName(staged) == shortFolder && File.ReadAllText(staged) == "inert ISO payload",
                        "Media beyond MAX_PATH is staged unchanged in the shorter directory");
                    System.Diagnostics.ProcessStartInfo launch = null;
                    using (SqlInstallPackages.LaunchInstaller(staged, "", info => { launch = info; return new System.Diagnostics.Process(); })) { }
                    Check(launch != null && launch.FileName == staged && launch.Verb == "runas" &&
                        launch.WorkingDirectory == shortFolder, "Launching SQL does not wait for the installer process");
                }
                finally { Directory.Delete(shortFolder, true); }
                string signalName = @"Local\Bars.SqlTest." + Guid.NewGuid().ToString("N");
                using (var finishWizard = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, signalName))
                {
                    int wizardCode = -1;
                    var running = SqlInstallPackages.RunInInstallerQueue(async () =>
                    {
                        var process = SqlInstallPackages.LaunchInstaller(Application.ExecutablePath, "--wizard-fixture " + signalName, info =>
                        {
                            info.Verb = "";
                            info.UseShellExecute = false;
                            info.CreateNoWindow = true;
                            return System.Diagnostics.Process.Start(info);
                        });
                        wizardCode = await SqlInstallPackages.WaitForInstaller(process);
                    }, System.Threading.CancellationToken.None, _ => { });
                    try
                    {
                        IDisposable lease;
                        Check(!running.IsCompleted && !WindowsOperationQueue.TryEnterForRestart(out lease),
                            "Restart is unavailable while an installer is running");
                        Check(!WindowsOperationQueue.TryEnter(out lease), "Other installers wait for the wizard");
                        Check(!WindowsOperationQueue.TryEnter(out lease, WindowsOperationQueue.Resource.BarsPrograms),
                            "Bars program installers wait for the wizard");
                    }
                    finally
                    {
                        finishWizard.Set();
                        var waiting = System.Diagnostics.Stopwatch.StartNew();
                        while (!running.IsCompleted && waiting.ElapsedMilliseconds < 10000)
                        {
                            Application.DoEvents();
                            System.Threading.Thread.Sleep(10);
                        }
                        Check(running.IsCompleted, "Installer completion is reported");
                        running.GetAwaiter().GetResult();
                    }
                    Check(wizardCode == 17, "The process exit code is retained by the SQL manager");
                }
                IDisposable restartLease;
                Check(WindowsOperationQueue.TryEnterForRestart(out restartLease), "The queue is released after wizard completion");
                restartLease.Dispose();

                foreach (bool dark in new[] { false, true })
                {
                    string copied = null;
                    using (var window = new SqlKeysForm(ThemePalette.Create(dark), "SQL Server 2022",
                        String.Join("\r\n", Enumerable.Repeat("Standard:  TEST-STANDARD \r\nEnterprise Core: TEST-CORE\r\nБез ключа\r\nWeb:   ", 20)),
                        value => copied = value))
                    {
                        window.StartPosition = FormStartPosition.Manual;
                        window.Location = new Point(-16000, -16000);
                        window.ShowInTaskbar = false;
                        window.Show();
                        Application.DoEvents();
                        var lines = ControlsUnder(window).OfType<ServiceGrid>().Single();
                        var scrollbar = ControlsUnder(window).OfType<LibraryGridScrollBar>().Single();
                        var palette = ThemePalette.Create(dark);
                        Check(lines.SelectionMark == Color.Empty && scrollbar.Palette.Accent == palette.Accent,
                            "SQL key selection and controls use the app palette");
                        Check(lines.ReadOnly && !lines.MultiSelect && lines.TouchScrollingEnabled &&
                            Convert.ToString(lines.Rows[1].Cells[0].Value) == "Enterprise Core: TEST-CORE",
                            "SQL keys are selectable on the themed touch list");
                        Check(lines.ScrollBars == ScrollBars.None && scrollbar.Visible && scrollbar.Width >= 12 &&
                            scrollbar.Left >= lines.Right && scrollbar.ThumbBounds.Width > 0 && scrollbar.Palette.Dark == dark &&
                            lines.DefaultCellStyle.SelectionBackColor == palette.RowSelection &&
                            lines.DefaultCellStyle.SelectionForeColor == palette.Text,
                            "SQL keys use the branded scrollbar and selection in both themes");
                        var buttons = ControlsUnder(window).OfType<BrandButton>().ToArray();
                        Check(buttons.Select(button => button.Text).SequenceEqual(new[] { "Скопировать ключ", "Закрыть" }),
                            "SQL key window has only copy and close");
                        var copyKey = buttons[0];
                        Check(!copyKey.Enabled, "No key is copied without a selection");
                        lines.CurrentCell = lines.Rows[1].Cells[0];
                        copyKey.PerformClick();
                        Check(copied == "TEST-CORE", "Only the selected key, without its edition name, is copied");
                        lines.CurrentCell = lines.Rows[0].Cells[0];
                        copyKey.PerformClick();
                        Check(copied == "TEST-STANDARD", "Extra whitespace after the delimiter is discarded");
                        Check(ControlsUnder(window).OfType<Label>().Any(label => label.Text == "Ключ скопирован"),
                            "A successful copy is confirmed in the dialog");
                        var doubleClick = typeof(DataGridView).GetMethod("OnCellMouseDoubleClick",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        copied = null;
                        doubleClick.Invoke(lines, new object[] { new DataGridViewCellMouseEventArgs(0, 1, 0, 0,
                            new MouseEventArgs(MouseButtons.Left, 2, 0, 0, 0)) });
                        Check(copied == "TEST-CORE", "Double-click copies the key from the clicked row");
                        var bounds = lines.GetCellDisplayRectangle(0, 0, false);
                        var tap = new Point(bounds.Left + 8, bounds.Top + 8);
                        Action touchTap = () => { lines.TouchMouse(0x201, tap, true); lines.TouchMouse(0x202, tap, true); };
                        copied = null;
                        touchTap();
                        Check(copied == null, "A single tap only selects the key");
                        lines.TouchPan(tap, true, false);
                        lines.TouchPan(tap, false, true);
                        touchTap();
                        Check(copied == null, "A pan interrupts the first tap");
                        touchTap();
                        Check(copied == "TEST-STANDARD" && ControlsUnder(window).OfType<Label>()
                            .Any(label => label.Text == "Ключ скопирован"), "Double-tap copies only the key and confirms success");
                        foreach (int row in new[] { 2, 3 })
                        {
                            lines.CurrentCell = lines.Rows[row].Cells[0];
                            Check(!copyKey.Enabled, "A line with no key cannot be copied");
                        }
                    }
                }
                string sqlFolder = Path.Combine(fixture, "updated-structure", "_SQL");
                var baseline = BundleCloudSource.Baseline();
                string server2022 = Path.Combine(fixture, "legacy-cu", "_SQL", BundleSqlFolders.Names(baseline).Single(name => name.Contains("2022")));
                string update = "SQLServer2022-KB5023127-x64.exe";
                Directory.CreateDirectory(server2022);
                File.WriteAllText(Path.Combine(server2022, "SQLServer2022-x64-RUS.iso"), "inert");
                File.WriteAllText(Path.Combine(server2022, update), "inert");
                Check(SqlInstallPackages.Read(server2022).Select(step => step.file)
                    .SequenceEqual(new[] { "SQLServer2022-x64-RUS.iso", update }), "Flat SQL 2022 shows ISO then CU without a stale nested row");
                string oldCu = Directory.CreateDirectory(Path.Combine(server2022, "CU2 (16.0.4015.1, March 2023)")).FullName;
                File.Move(Path.Combine(server2022, update), Path.Combine(oldCu, update));
                Check(SqlInstallPackages.Read(server2022).Last().file.EndsWith("/" + update) &&
                    SqlInstallPackages.Read(server2022).Length == 2, "Legacy nested CU remains launchable without a duplicate");
                string current2019 = Directory.CreateDirectory(Path.Combine(sqlFolder, "Microsoft® SQL Server® 2019")).FullName;
                string current2022 = Directory.CreateDirectory(Path.Combine(sqlFolder, "Microsoft® SQL Server® 2022")).FullName;
                string current2025 = Directory.CreateDirectory(Path.Combine(sqlFolder, "Microsoft® SQL Server® 2025")).FullName;
                Check(SqlInstallPackages.Read(current2019).Select(step => step.file).SequenceEqual(new[]
                    { "SQLEXPRESS_x64_RUS.exe", "SQLServer2019-x64-RUS.iso", "SQLServer2019_Update-KB5063757-x64.exe" }),
                    "Shared SQL 2019 folder lists both installers and the update in a partial kit");
                File.WriteAllText(Path.Combine(current2019, "key.txt"), "Standard: TEST-LOCAL");
                Check(SqlInstallPackages.KeyFile(current2019, Path.Combine(current2019, "SQLEXPRESS_x64_RUS.exe")) == null &&
                    SqlInstallPackages.KeyFile(current2019, Path.Combine(current2019, "SQLServer2019-x64-RUS.iso")) != null,
                    "Shared SQL 2019 keys apply to the ISO only");
                foreach (var kit in new[] {
                    new { Folder = current2022, Iso = "SQLServer2022-x64-RUS.iso", Update = "SQLServer2022-KB5125472-x64.exe" },
                    new { Folder = current2025, Iso = "SQLServer2025-x64-RUS.iso", Update = "sqlserver2025-kb5129223-x64.exe" }
                })
                {
                    File.WriteAllText(Path.Combine(kit.Folder, kit.Iso), "inert");
                    Check(SqlInstallPackages.Read(kit.Folder).Select(step => step.file).SequenceEqual(new[] { kit.Iso, kit.Update }),
                        "A missing update is shown for " + Path.GetFileName(kit.Folder));
                    string replacement = kit.Update.Split('-')[0] + "-KB9000000-x64.exe";
                    File.WriteAllText(Path.Combine(kit.Folder, replacement), "inert");
                    Check(SqlInstallPackages.Read(kit.Folder).Select(step => step.file).SequenceEqual(new[] { kit.Iso, replacement }),
                        "A present SQL update hides the old missing-file hint");
                }
                string studioFolder = Directory.CreateDirectory(Path.Combine(sqlFolder, "SQL Server Management Studio")).FullName;
                string newZip = Path.Combine(studioFolder, "SSMS 22.zip");
                using (var stream = File.Create(newZip))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                    foreach (string name in new[] { "Layout.json", "Catalog.json", "vs_SSMS.exe" })
                        using (var writer = new StreamWriter(archive.CreateEntry("SSMS 22/" + name).Open())) writer.Write("inert");
                Check(SqlInstallPackages.Read(studioFolder).Single().file == "SSMS 22.zip", "Current SSMS ZIP replaces stale cloud rows");
                string extractedStudio = PackageZipExtraction.Extract(newZip);
                File.Delete(newZip);
                Check(File.Exists(Path.Combine(extractedStudio, "Layout.json")) &&
                    SqlInstallPackages.Read(studioFolder).Single().file == "SSMS 22/vs_SSMS.exe",
                    "Opening the extracted layout does not require the original archive");
                Directory.Delete(extractedStudio, true);
                File.WriteAllText(Path.Combine(studioFolder, "SSMS_22.zip"), "inert");
                Check(SqlInstallPackages.Read(studioFolder).Single().file == "SSMS_22.zip", "Old underscore ZIP is still recognized");
                File.WriteAllText(Path.Combine(studioFolder, "SSMS-23.4.zip"), "inert");
                Check(SqlInstallPackages.Read(studioFolder).Select(step => step.file).OrderBy(name => name)
                    .SequenceEqual(new[] { "SSMS_22.zip", "SSMS-23.4.zip" }.OrderBy(name => name)),
                    "Two local SSMS versions stay selectable");
                File.Delete(Path.Combine(studioFolder, "SSMS_22.zip"));
                Check(SqlInstallPackages.Read(studioFolder).Single().file == "SSMS-23.4.zip",
                    "The newer SSMS version suppresses the obsolete missing-file hint");
                bool rejected = false;
                try { SqlInstallPackages.Resolve(express, "../other.exe"); } catch (InvalidDataException) { rejected = true; }
                Check(rejected, "Manifest cannot escape the package");
                string zip = Path.Combine(express, "SSMS_21.zip");
                using (var stream = File.Create(zip))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                using (var entry = new StreamWriter(archive.CreateEntry("SSMS_21/nested/readme.txt").Open())) entry.Write("fixture");
                using(var cancel=new System.Threading.CancellationTokenSource()){
                    cancel.Cancel();
                    bool cancelled=false;
                    try{PackageZipExtraction.Extract(zip,cancel.Token);}catch(OperationCanceledException){cancelled=true;}
                    Check(cancelled&&!Directory.GetDirectories(express,".s????????").Any()&&!Directory.Exists(Path.Combine(express,"SSMS_21")),"Cancelled ZIP leaves no staging or published folder");
                }
                TransferProgress progress=null;
                string unpacked = PackageZipExtraction.Extract(zip,report: value=>progress=value);
                Check(progress!=null&&progress.Bytes==7&&progress.Total==7&&!progress.Complete,"Extraction reports actual bytes before publication");
                Check(File.Exists(zip) && File.ReadAllText(Path.Combine(unpacked, "nested", "readme.txt")) == "fixture", "ZIP extraction preserves archive and nested files");

                File.WriteAllText(Path.Combine(unpacked,"obsolete.txt"),"old");
                using(var cancelReplace=new System.Threading.CancellationTokenSource())
                {
                    bool interrupted=false;
                    try{PackageZipExtraction.Extract(zip,cancelReplace.Token,_=>cancelReplace.Cancel(),replace:true);}
                    catch(OperationCanceledException){interrupted=true;}
                    Check(interrupted&&File.Exists(Path.Combine(unpacked,"obsolete.txt"))&&
                        !Directory.GetDirectories(express,".s????????").Any(),"Cancellation before replacement preserves the prior complete folder");
                }
                PackageZipExtraction.Extract(zip,replace:true);
                Check(!File.Exists(Path.Combine(unpacked,"obsolete.txt"))&&File.Exists(Path.Combine(unpacked,"nested","readme.txt")),"Repeat SQL extraction fully replaces existing folder");
                Check(BundleFolders.PickerStart(Path.Combine(unpacked,"missing","nested"))==unpacked,"Folder picker starts at nearest existing ancestor");
                Check(SoftwarePackageStorage.Folder(Path.Combine(fixture,"Менеджер автоматизации Барс"))==Path.Combine(fixture,"Менеджер автоматизации Барс","_soft"),"Software default stays directly under bundle root");
                string toolsSource=Path.Combine(fixture,"source","_tools"),toolsTarget=Path.Combine(fixture,"target","_tools");
                Directory.CreateDirectory(Path.Combine(toolsSource,"WinSCP v6.6.2"));
                Directory.CreateDirectory(Path.Combine(toolsSource,"Piglet_V0.12"));
                File.WriteAllText(Path.Combine(toolsSource,"WinSCP v6.6.2","WinSCP.exe"),"inert");
                File.WriteAllText(Path.Combine(toolsSource,"Piglet_V0.12","DK-QStart.exe"),"inert");
                var selectedTools=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"WinSCP v6.6.2"};
                ToolsDeployment.CopyToTarget(toolsSource,toolsTarget,delegate{},()=>false,selectedTools);
                Check(ToolsDeployment.Launchers(toolsSource,selectedTools).Single().Name=="WinSCP"&&
                    File.Exists(Path.Combine(toolsTarget,"WinSCP v6.6.2","WinSCP.exe"))&&!Directory.Exists(Path.Combine(toolsTarget,"Piglet_V0.12")),
                    "Only the selected tool is deployed and gets launcher metadata");
                string newTool=Path.Combine(toolsSource,"Termite");
                Directory.CreateDirectory(Path.Combine(newTool,"bin"));
                File.WriteAllText(Path.Combine(newTool,"bin","Termite.exe"),"inert");
                File.WriteAllText(Path.Combine(newTool,"_shortcut.txt"),@"bin\Termite.exe");
                var termite=new HashSet<string>{"Termite"};
                Check(ToolsDeployment.Launchers(toolsSource,termite).Single().Executable=="bin/Termite.exe","Nested declared shortcut");
                Check(ToolsDeployment.Launchers(toolsSource,termite,includeDeclared:false).Count==0,"Declared shortcut does not request administrator mode");
                File.WriteAllText(Path.Combine(newTool,"_shortcut.txt"),@"..\outside.exe");
                bool escaped=false;
                try{ToolsDeployment.Launchers(toolsSource,termite);}catch(InvalidDataException){escaped=true;}
                Check(escaped,"Shortcut cannot escape its own package");
                Check(ToolsDeployment.ShortcutExecutable("TurboWriter V9.zip")=="TurboWriter.exe"&&
                    ToolsDeployment.ShortcutExecutable("R-Tool's.zip")=="R-Tool.exe"&&
                    ToolsDeployment.ShortcutExecutable("Fiddler.zip")=="Fiddler.exe"&&
                    ToolsDeployment.ShortcutExecutable("Termite.zip")=="Termite.exe"&&
                    ToolsDeployment.MatchesShortcutExecutable("termite-3.4.exe","Termite.exe")&&
                    ToolsDeployment.ShortcutExecutable("STU-430.zip")==null,"Shortcut identities ignore archive version and exclude STU");
                Check(ToolsDeployment.ShortcutCandidates(newTool,"termite.exe").Single()==Path.Combine("bin","Termite.exe"),"Shortcut finds nested executable regardless of case");
                using(var picker=new ToolsPickerForm(new[]{"Termite.zip","STU-430.zip"}))
                {
                    var pickerGrid=(ServiceGrid)typeof(BundleDifferencesForm).GetField("grid",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(picker);
                    var click=typeof(DataGridView).GetMethod("OnCellMouseDown",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,null,new[]{typeof(DataGridViewCellMouseEventArgs)},null);
                    Action<int,int> toggle=(column,row)=>click.Invoke(pickerGrid,new object[]{new DataGridViewCellMouseEventArgs(column,row,0,0,new MouseEventArgs(MouseButtons.Left,1,0,0,0))});
                    Check(picker.Packages.Length==2&&picker.Shortcuts.Count==0,"Per-package shortcuts start clear");
                    toggle(2,1);toggle(2,0);
                    Check(picker.Shortcuts.SetEquals(new[]{"Termite.zip"}),"Only eligible package receives shortcut");
                    toggle(0,0);
                    Check(picker.Shortcuts.Count==0&&picker.Packages.SequenceEqual(new[]{"STU-430.zip"}),"Removing a package clears its shortcut");
                }
                var toolFiles=new Dictionary<string,string>
                {
                    {"TurboWriter V9","TurboWriter.exe"},{"Termite","termite-3.4.exe"},
                    {"R-Tool's","R-Tool.exe"},{"mfgtools","MfgTool2.exe"}
                };
                foreach(var item in toolFiles)
                {
                    string nested=Path.Combine(toolsSource,item.Key,"version");
                    Directory.CreateDirectory(nested);
                    File.WriteAllText(Path.Combine(nested,item.Value),"inert");
                }
                var allTools=new HashSet<string>(toolFiles.Keys.Concat(new[]{"WinSCP v6.6.2","Piglet_V0.12"}),StringComparer.OrdinalIgnoreCase);
                Directory.CreateDirectory(Path.Combine(toolsTarget,"Unrelated"));
                ToolsDeployment.CopyToTarget(toolsSource,toolsTarget,delegate{},()=>false,allTools);
                Check(ToolsDeployment.Installed(toolsTarget).Count==6&&Directory.Exists(Path.Combine(toolsTarget,"Unrelated")),"All six tools are removable while unrelated folders are preserved");
                Check(toolFiles.All(item=>File.ReadAllText(Path.Combine(toolsTarget,item.Key,"desktop.ini")).Contains(item.Value)),"Nested main executables provide folder icons");
                Check(Directory.GetDirectories(Path.GetDirectoryName(toolsTarget)).Length==1,"Deployment does not leave a backup folder");
                string variant=Path.Combine(toolsSource,"R-Tool's","variant 2");
                Directory.CreateDirectory(variant);
                File.WriteAllText(Path.Combine(variant,"R-Tool.exe"),"inert");
                var operation=new System.Threading.Tasks.TaskCompletionSource<int>();
                bool cancelledWorkspace=false;
                string selectiveTarget=Path.Combine(fixture,"selective","_tools");
                ToolsDeployment.CopyToTarget(toolsSource,selectiveTarget,delegate{},()=>false,
                    new HashSet<string>{"R-Tool's"},new[]{"R-Tool's/variant 2"});
                Check(File.Exists(Path.Combine(selectiveTarget,"R-Tool's","version","R-Tool.exe"))&&
                    !Directory.Exists(Path.Combine(selectiveTarget,"R-Tool's","variant 2")),"Filtered deployment copies only the selected version");
                foreach(bool dark in new[]{false,true})
                foreach(bool waitForListing in new[]{false,true})
                using(var picker=new BrandPathDialog("Выбери папку с установщиками SQL",fixture,null,null,null,true,false,false))
                {
                    picker.SetTheme(dark,false);picker.ShowInTaskbar=false;picker.Show();Application.DoEvents();
                    var pathField=ControlsUnder(picker).OfType<BrandTextBox>().Single(field=>field.AccessibleName=="Путь к папке");
                    var choose=ControlsUnder(picker).OfType<BrandButton>().Single(button=>button.Text=="Выбрать папку");
                    if (!waitForListing)
                    {
                        using(var bitmap=new Bitmap(picker.Width,picker.Height))
                        {
                            picker.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
                            bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"bundle-picker-"+dark+".png"));
                        }
                    }
                    // Finish on the UI thread after typing, even when the directory is already cached.
                    const System.Reflection.BindingFlags instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var reading = typeof(BrandPathDialog).GetField("readingFolder", instance);
                    typeof(BrandPathDialog).GetMethod("Navigate", instance).Invoke(picker, new object[]{fixture, -1, null, null});
                    Check((bool)reading.GetValue(picker), "Folder read is still pending");
                    if (waitForListing)
                    {
                        pathField.Text = Path.Combine(fixture, "Несуществующая папка SQL");
                        choose.PerformClick();
                        Check(picker.Visible && picker.SelectedPath == null &&
                            ((Label)typeof(BrandPathDialog).GetField("status", instance).GetValue(picker)).Text == "Выбранный путь не найден.",
                            "A nonexistent typed path reports an error even while the list is loading");
                    }
                    // A programmatic assignment of identical text does not simulate retyping it.
                    if (pathField.Text == express) pathField.Clear();
                    pathField.Text = express;
                    if (waitForListing)
                    {
                        var wait = System.Diagnostics.Stopwatch.StartNew();
                        while ((bool)reading.GetValue(picker) && wait.ElapsedMilliseconds < 5000)
                        {
                            Application.DoEvents();
                            System.Threading.Thread.Sleep(10);
                        }
                        Check(!(bool)reading.GetValue(picker) && pathField.Text == express, "Completed folder read preserves the address being entered");
                    }
                    choose.PerformClick();
                    Check(picker.DialogResult == DialogResult.OK && picker.SelectedPath == express,
                        "SQL folder picker accepts a typed absolute path before or after the listing arrives");
                }
                // Earlier modeless dialogs can clear the context in this message-pump fixture.
                System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                using(var workspace=new BundleDownloadForm(Path.GetDirectoryName(toolsSource),toolsOnly:true,localSource:toolsSource,
                    deploy:(path,packages,links,bar)=>operation.Task,cancelDeployment:()=>{cancelledWorkspace=true;operation.TrySetResult(0);}))
                {
                    workspace.SetTheme(true,false);
                    workspace.ShowInTaskbar=false;
                    workspace.StartPosition=FormStartPosition.Manual;
                    workspace.Location=new Point(-15000,-15000);
                    workspace.Show();Application.DoEvents();
                    var workspaceGrid=(ToolsWorkspaceGrid)typeof(BundleDownloadForm).GetField("toolGrid",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(workspace);
                    var table=workspaceGrid.Controls.OfType<ServiceGrid>().Single();
                    var mainRow=table.Rows.Cast<DataGridViewRow>().Single(row=>Convert.ToString(row.Cells[1].Value).EndsWith("R-Tool's",StringComparison.Ordinal));
                    var variants=table.Rows.Cast<DataGridViewRow>().Where(row=>Convert.ToString(row.Cells[1].Value).Trim().EndsWith("/R-Tool.exe")).ToArray();
                    Check(table.Columns[0].HeaderText==""&&variants.Length==2,"Workspace has unlabeled checkbox column and shows nested R-Tool versions");
                    var mouse=typeof(DataGridView).GetMethod("OnCellMouseDown",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,null,new[]{typeof(DataGridViewCellMouseEventArgs)},null);
                    Action<int,int> click=(column,row)=>mouse.Invoke(table,new object[]{new DataGridViewCellMouseEventArgs(column,row,0,0,new MouseEventArgs(MouseButtons.Left,1,0,0,0))});
                    Check(variants.All(row=>!row.Visible)&&table.Columns.Count==4&&table.Columns[2].HeaderText=="Источник","Variants start collapsed in four-column table");
                    click(0,mainRow.Index);click(0,mainRow.Index);
                    Check(workspaceGrid.Deployment.Length==0&&variants.All(row=>!row.Visible),"Two immediate checks toggle back without expanding");
                    click(0,mainRow.Index);click(1,mainRow.Index);
                    Check(variants.All(row=>Equals(row.Cells[3].Value,true)), "Selecting a package marks the shortcuts of its versions");
                    click(1,variants[0].Index);
                    Check(Equals(variants[0].Cells[3].Value,false), "Deselecting a version clears its shortcut");
                    click(3,variants[1].Index);
                    Check(!workspaceGrid.Shortcuts.ContainsKey("R-Tool's"), "Shortcut can be disabled independently");
                    click(3,variants[1].Index);
                    Check(variants.All(row=>row.Visible)&&workspaceGrid.Variants["R-Tool's"].SetEquals(new[]{"version/R-Tool.exe"}),"Name click reveals versions and child checkbox controls extraction");
                    click(1,mainRow.Index);
                    Check(variants.All(row=>!row.Visible),"Second name click collapses versions");
                    click(1,mainRow.Index);
                    Check(workspaceGrid.Deployment.SequenceEqual(new[]{"R-Tool's"})&&workspaceGrid.Shortcuts["R-Tool's"].SetEquals(new[]{"version/R-Tool.exe"}),
                        "Workspace deploys one package and selects only the chosen version shortcut");
                    var workspaceButtons=ControlsUnder(workspace).OfType<BrandButton>().ToArray();
                    var deployButton=workspaceButtons.Single(button=>button.Text=="Распаковать");
                    var stopButton=workspaceButtons.Single(button=>button.Text=="Отменить");
                    var destinationField=ControlsUnder(workspace).OfType<BrandTextBox>().Single(field=>!field.ReadOnly);
                    deployButton.PerformClick();Application.DoEvents();
                    Check(!stopButton.Visible&&!deployButton.Enabled&&!destinationField.Enabled,"Active extraction hides download actions and locks conflicting controls");
                    var escape = typeof(BundleDownloadForm).GetMethod("ProcessCmdKey",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    Check((bool)escape.Invoke(workspace, new object[] { new Message(), Keys.Escape }), "Esc cancels extraction in place");
                    var cancelWait = System.Diagnostics.Stopwatch.StartNew();
                    while ((!cancelledWorkspace || !deployButton.Enabled || !destinationField.Enabled) && cancelWait.ElapsedMilliseconds < 5000)
                    {
                        Application.DoEvents();
                        System.Threading.Thread.Sleep(10);
                    }
                    Check(cancelledWorkspace&&deployButton.Enabled&&destinationField.Enabled&&
                        workspaceGrid.Deployment.SequenceEqual(new[]{"R-Tool's"})&&workspaceGrid.Variants["R-Tool's"].SetEquals(new[]{"version/R-Tool.exe"}),"Cancellation restores actions without discarding selected tools: cancelled="+cancelledWorkspace+", deploy="+deployButton.Enabled+", destination="+destinationField.Enabled+", selected="+workspaceGrid.Deployment.Length);
                    foreach(bool dark in new[]{true,false})
                    using(var bitmap=new Bitmap(workspace.Width,workspace.Height))
                    {
                        workspace.SetTheme(dark,false);Application.DoEvents();
                        workspace.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
                        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tools-workspace-"+dark+".png"));
                    }
                }
                var toolReference=new[]{
                    new BundleRemoteFile{Path="/_tools/Piglet_V0.12/a.exe"},
                    new BundleRemoteFile{Path="/_tools/Piglet_V0.12/b.ini"},
                    new BundleRemoteFile{Path="/_tools/WinSCP.zip"}
                };
                int missing;
                var confirmed=BundleDownloadForm.ConfirmedToolPackages(toolReference,file=>!file.Path.EndsWith(".ini"),out missing);
                Check(missing==1&&confirmed.Count==1&&confirmed[0]==toolReference[2],"A partially mirrored tool is not available from Google");
                Check(BundleDownloadForm.ConfirmedToolPackages(toolReference,file=>false,out missing).Count==0&&missing==2,"Empty Google mirror does not present reference packages as downloadable");
                Check(BundleDownloadForm.ToolPackage(new BundleRemoteFile{Path="/_tools/Piglet_V0.12/nested/test.txt"})=="Piglet_V0.12"&&
                    BundleDownloadForm.ToolPackage(new BundleRemoteFile{Path="/_tools/WinSCP.zip"})=="WinSCP.zip","Cloud recognizes nested packages and ZIP files");
                foreach (bool dark in new[] {false,true})
                foreach (float scale in new[] {1F,1.25F,1.5F,2F})
                using (var form = new Form {ClientSize=new Size(1070,730), ShowInTaskbar=false, StartPosition=FormStartPosition.Manual, Location=new Point(-15000,-15000)})
                using (var page = new SqlManagerPage(form,()=>software,delegate{},ThemePalette.Create(dark)))
                {
                    form.Controls.Add(page);
                    form.Scale(new SizeF(scale,scale));
                    form.Show();
                    var load=page.RefreshLocal(software);
                    while(!load.IsCompleted){Application.DoEvents();System.Threading.Thread.Sleep(2);}
                    load.GetAwaiter().GetResult();
                    Application.DoEvents();
                    var bar=ControlsUnder(page).OfType<DownloadProgressView>().Single();
                    Check(!bar.Visible,"SQL progress stays hidden before extraction");
                    var palette = ThemePalette.Create(dark);
                    typeof(SqlManagerPage).GetMethod("ShowInstalled", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(page, new object[] { new[] { "SQL Server 2022" } });
                    var installed = ControlsUnder(page).OfType<Label>().Single(label => label.Text.StartsWith("В системе: "));
                    Check(installed.Font.Bold && installed.ForeColor.ToArgb() == palette.Good.ToArgb(), "Detected SQL summary is bold and green");
                    var topButtons = ControlsUnder(page.GetControlFromPosition(0, 2)).OfType<BrandButton>()
                        .OrderBy(button => button.Left).ToArray();
                    Check(topButtons.Length == 3 && topButtons[0].Text == "Запустить мастер установки" &&
                        topButtons[1].Text == "Проверить локально" && topButtons[2].Text == "Скачать наборы",
                        "Install, local check and download appear left to right");
                    var firstLower = ControlsUnder(page.GetControlFromPosition(0, 5)).OfType<BrandButton>().First();
                    int upperGap = installed.PointToScreen(Point.Empty).Y - topButtons[0].PointToScreen(new Point(0, topButtons[0].Height)).Y;
                    int lowerGap = firstLower.PointToScreen(Point.Empty).Y - installed.PointToScreen(new Point(0, installed.Height)).Y;
                    Check(upperGap > 0 && Math.Abs(upperGap - lowerGap) <= 2, "Balanced gaps around the SQL summary: " + upperGap + " / " + lowerGap + " at " + scale);
                    var gridBefore = ControlsUnder(page).OfType<ServiceGrid>().Single().Height;
                    typeof(SqlManagerPage).GetMethod("SetExtractionProgressVisible", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(page, new object[] { true });
                    page.PerformLayout();Application.DoEvents();
                    Check(bar.Visible && bar.Height>0 && page.ClientRectangle.Contains(bar.Bounds),"Extraction progress fits in the SQL workspace");
                    var grid=ControlsUnder(page).OfType<ServiceGrid>().Single();
                    Check(grid.Rows.Count==2 && grid.TouchScrollingEnabled, "SQL rows and touch input");
                    Check(grid.Columns[0].HeaderText == "Выпуск" && grid.Columns[1].HeaderText == "Имя пакета", "SQL package headings");
                    var packages = grid.Rows.Cast<DataGridViewRow>().Select(row => new { Row = row, Name = Convert.ToString(row.Cells[1].Value) }).ToArray();
                    Check(packages.Any(row => row.Name.EndsWith(" / Основной пакет")) &&
                        packages.Single(row => row.Name.EndsWith(" / Пакет обновления")).Row.Cells[1].Style.ForeColor == palette.Warning,
                        "Primary files are labelled and the update name is yellow in both themes");
                    Check(SqlInstallPackages.IsUpdate("sqlserver2025-kb5129223-x64.exe") &&
                        SqlInstallPackages.IsUpdate("SQLServer_Update.exe") &&
                        !SqlInstallPackages.IsUpdate("SQLServer2025-x64-RUS.iso"), "Update detection is case insensitive");
                    var buttons=ControlsUnder(page).OfType<BrandButton>().ToArray();
                    Check(buttons.Length==6 && buttons.All(button=>button.Height>0 && button.Parent.ClientRectangle.Contains(button.Bounds)), "SQL buttons stay within footer panels");
                    Check(buttons.GroupBy(button=>button.Parent).All(group=>group.Select(button=>button.Height).Distinct().Count()==1), "SQL buttons match heights within each row");
                    var menu=buttons.Single(button=>button.Text=="В меню");
                    var close=buttons.Single(button=>button.Text=="Закрыть");
                    var showJournal=buttons.Single(button=>button.Text=="Журнал");
                    Check(showJournal.Parent==menu.Parent && menu.Parent==close.Parent &&
                        showJournal.Right<menu.Left && menu.Right<close.Left &&
                        showJournal.Top==menu.Top && menu.Top==close.Top,"SQL footer buttons follow the expected order");
                    Check(grid.Height < gridBefore && grid.Parent.Bottom<=page.GetControlFromPosition(0,2).Top,"Only active progress takes space away from the table");
                    var journal = (JournalTextBox)typeof(SqlManagerPage)
                        .GetField("journal", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(page);
                    journal.AppendText("Проверка окна журнала\r\n");
                    showJournal.PerformClick();Application.DoEvents();
                    var popup=form.OwnedForms.Single(window=>window.Text=="Журнал текущего сеанса");
                    var viewer=ControlsUnder(popup).OfType<JournalTextBox>().Single();
                    Check(viewer.Text==journal.Text && !journal.Visible,"SQL journal opens with the current entries");
                    Check(popup.BackColor.ToArgb()==ThemePalette.Create(dark).Canvas.ToArgb(),"SQL journal uses the active theme");
                    var changedTheme=ThemePalette.Create(!dark);
                    page.ApplyTheme(changedTheme);
                    Check(popup.BackColor.ToArgb()==changedTheme.Canvas.ToArgb(),"Open SQL journal follows theme changes");
                    page.ApplyTheme(ThemePalette.Create(dark));
                    popup.Close();
                    foreach (var size in new[] { new Size(683, 384), new Size(768, 1024) })
                    {
                        form.ClientSize = new Size((int)(size.Width * scale), (int)(size.Height * scale));
                        Application.DoEvents();
                        Check(grid.DisplayedRowCount(false)>0 && bar.Bottom<=page.GetControlFromPosition(0,5).Top,
                            "SQL table and progress remain visible in a compact workspace");
                        Check(buttons.All(button=>button.Parent.ClientRectangle.Contains(button.Bounds)), "SQL compact footer remains visible");
                        foreach (var action in topButtons)
                        using (var graphics = action.CreateGraphics())
                            Check(action.Height >= action.MeasureCaptionHeight(graphics), "SQL action caption fits on compact screens: " + action.Text);
                    }
                    if(scale==1F)using(var image=new Bitmap(page.Width,page.Height)){
                        page.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                        image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"sql-page-"+dark+".png"));
                    }
                }
                using(var hub=new ManagerHub())
                {
                    hub.Show(); Application.DoEvents();
                    var buttons=ControlsUnder(hub).OfType<BrandButton>().ToArray();
                    Check(buttons.Count(button=>button.Text=="SQL Server и SSMS")==1, "One standalone SQL launcher action");
                    Check(buttons.Any(button=>button.Text=="Программы и приложения") && buttons.Any(button=>button.Text=="СЛУЖБЫ И АГЕНТЫ"),
                        "BARS program and service cards have separate launcher actions");
                    var headings=ControlsUnder(hub).OfType<Label>().Select(label=>label.Text).ToArray();
                    Check(headings.Contains("ПРОГРАММЫ И ПРИЛОЖЕНИЯ") &&
                        headings.Contains("СЛУЖБЫ И АГЕНТЫ") && headings.Any(text=>text.Contains("драйверы ККТ") && text.Contains("приложений Android")),
                        "The launcher card includes Android applications");
                }
                using(var form=new SoftwareManagerForm(true))
                    Check(!ControlsUnder(form).OfType<BrandButton>().Any(button=>button.Text.StartsWith("SQL Server")),
                        "Applied software has no embedded SQL entry");
                using(var form=new SqlModuleForm())
                {
                    Check(form.ClientSize == new Size(1100, 470), "SQL opens at the compact reference size");
                    form.Show(); Application.DoEvents();
                    var page=ControlsUnder(form).OfType<SqlManagerPage>().Single();
                    var timer=System.Diagnostics.Stopwatch.StartNew();
                    while(page.Busy&&timer.ElapsedMilliseconds<10000){Application.DoEvents();System.Threading.Thread.Sleep(2);}
                    Check(!page.Busy,"Standalone SQL page loaded");
                    var back=ControlsUnder(page).OfType<BrandButton>().Single(button=>button.Text=="В меню");
                    back.PerformClick();
                    Application.DoEvents();
                    Check(form.IsDisposed,"Standalone SQL menu button closes a window with no launcher context");
                }
                foreach(bool dark in new[]{false,true})
                using(var tools=new ToolsDeploymentForm(true))
                {
                    tools.SetTheme(dark,false);tools.Show();Application.DoEvents();
                    var labels=new[]{"Распаковать","Удалить","Отменить","В меню","Закрыть"};
                    var buttons=ControlsUnder(tools).OfType<BrandButton>().Where(button=>labels.Contains(button.Text)).ToArray();
                    Check(buttons.Length==5&&buttons.GroupBy(button=>button.Parent).All(group=>group.Select(button=>button.Size).Distinct().Count()==1),"Tools buttons match within each action row");
                    tools.Close();
                }
                Console.WriteLine("PASS: "+checks+" SQL manifest, archive and layout checks. No setup, cloud download, or Windows changes.");
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally
            {
                if(Directory.Exists(fixture))
                {
                    string testRoot = WindowsFilePath.ForIo(fixture, true);
                    foreach (string entry in Directory.EnumerateFileSystemEntries(testRoot, "*", SearchOption.AllDirectories))
                        File.SetAttributes(entry, FileAttributes.Normal);
                    Directory.Delete(testRoot, true);
                }
            }
        }
    }
}
