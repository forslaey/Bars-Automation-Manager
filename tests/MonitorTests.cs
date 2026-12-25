using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class MonitorTests
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 0)
                {
                    if (args[0] == "--monitor-fixture-vm") return TestLifecycleInVm();
                    if (args[0] == "--monitor-admin" || args[0] == "--monitor-service" || args[0] == "--monitor-tray")
                        return MonitorHost.Run(args);
                    return 87;
                }
                string lockedFile = Path.Combine(Path.GetTempPath(), "bars-monitor-cleanup-" + Guid.NewGuid().ToString("N") + ".exe");
                try
                {
                    File.WriteAllText(lockedFile, "fixture");
                    var lockHandle = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.Read);
                    try
                    {
                        var deletion = System.Threading.Tasks.Task.Run(() => MonitorHost.DeleteMonitorFile(lockedFile));
                        Check(!deletion.Wait(350) && File.Exists(lockedFile), "Cleanup waits while the old image is locked");
                        lockHandle.Dispose();
                        Check(deletion.Wait(5000) && !File.Exists(lockedFile), "A single cleanup removes the image after it unlocks");
                    }
                    finally { lockHandle.Dispose(); }
                }
                finally { File.Delete(lockedFile); }
                Check(MonitorHost.IsMonitorStartup("Bars.ServiceMonitor", null), "Current process registration is removed even if broken");
                Check(MonitorHost.IsMonitorStartup("Bars.ServiceMonitor.Tray", null), "Current service tray registration is removed");
                Check(MonitorHost.IsMonitorStartup("Bars.ServiceMonitor.1.11.79", "\"" + Path.Combine(MonitorHost.Local, "Bars.ServiceMonitor.1.11.79.exe") + "\" --monitor-tray"), "Old version startup is removed by owned executable path");
                Check(!MonitorHost.IsMonitorStartup("AnyDesk", "C:\\Other\\AnyDesk.exe"), "Unrelated startup is preserved");
                Check(MonitorHost.IsMonitorStartup("Bars.ServiceMonitor.1.11.79", null) &&
                    MonitorHost.IsMonitorStartup("Bars.ServiceMonitor.1.11.79.exe", null) &&
                    !MonitorHost.IsMonitorStartup("Bars.ServiceMonitor.Unrelated", null), "Broken versioned registrations are recognized precisely");
                string fixture = "Software\\BARS-MonitorCleanup-Test-" + Guid.NewGuid().ToString("N");
                try
                {
                    using (var root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(fixture))
                    {
                        using (var run = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                        { run.SetValue("Bars.ServiceMonitor", "missing"); run.SetValue("Bars.ServiceMonitor.Tray", "missing"); run.SetValue("Other", "keep"); }
                        using(var run = root.CreateSubKey(@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"))
                        {run.SetValue("Bars.ServiceMonitor.1.11.79", "missing");run.SetValue("Other32","keep");}
                        foreach(string branch in new[]{"Run","Run32"})
                        using(var approved=root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\"+branch))
                        {approved.SetValue("Bars.ServiceMonitor.1.11.79",new byte[]{2,0});approved.SetValue("Bars.ServiceMonitor.Tray",new byte[]{2,0});approved.SetValue("Other",new byte[]{2,0});}
                        MonitorHost.RemoveStartupRegistrations(root);
                        MonitorHost.RemoveStartupRegistrations(root);
                        using (var run = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                            Check(run.GetValueNames().SequenceEqual(new[] { "Other" }), "Cleanup is complete and repeatable without touching other startup");
                        using(var run=root.OpenSubKey(@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"))
                            Check(run.GetValueNames().SequenceEqual(new[]{"Other32"}),"32-bit startup is cleared without touching other programs");
                        foreach(string branch in new[]{"Run","Run32"})
                        using(var approved=root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\"+branch))
                            Check(approved.GetValueNames().SequenceEqual(new[]{"Other"}),"Orphaned startup display entries are removed");
                    }
                    using(var root=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(fixture+"-orphan"))
                    {
                        using(var approved=root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
                            approved.SetValue("Bars.ServiceMonitor.1.11.79",new byte[]{2,0});
                        MonitorHost.RemoveStartupRegistrations(root);
                        using(var approved=root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
                            Check(approved.ValueCount==0,"Display entries are removed even when the Run key is absent");
                    }
                }
                finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(fixture, false); Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(fixture+"-orphan", false); }
                Check(MonitorHost.IsAccessDenied(new NssmAccessDeniedException("fixture")) &&
                    MonitorHost.IsAccessDenied(new System.ComponentModel.Win32Exception(5)) &&
                    !MonitorHost.IsAccessDenied(new System.ComponentModel.Win32Exception(2)),
                    "Elevation applies to Windows access denial regardless of the service wrapper");
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Check(MonitorCatalog.Known("HttpService") && MonitorCatalog.Known("DK.License.Service.Host") &&
                    MonitorCatalog.Known("Bars.AccessControllers.Agent.Service"), "known services");
                Check(!MonitorCatalog.Known("Bars.SyncExternal.WebApiSelfHost") &&
                    !MonitorCatalog.Known("Bars.Terminal.Service.Configurator") && !MonitorCatalog.Known("notepad"), "exclusions");
                var row = new MonitorItem { Key = "service:fixture", Pid = 42, State = "Running" };
                MonitorCatalog.Check(row, new MonitorRule { Enabled = true, Maintenance = true }, System.Threading.CancellationToken.None);
                Check(row.Health == "Обслуживание", "maintenance skips checks");
                MonitorCatalog.Check(row, new MonitorRule { Enabled = true }, System.Threading.CancellationToken.None,
                    catalogWarning: "Недоступны данные одной службы");
                Check(row.Health != "Нет отклика" && row.Detail == "Недоступны данные одной службы",
                    "An incomplete inventory keeps the row without declaring an outage");
                Check(MonitorCatalog.RuleFor(new Dictionary<string, MonitorRule>(), row.Key).Enabled, "new services monitored by default");
                var policy = new Dictionary<string, MonitorRule>
                {
                    { row.Key, new MonitorRule { Enabled = true, Maintenance = true, ForceStartup = true } }
                };
                MonitorCatalog.SetTrackingForAll(policy, false);
                Check(!MonitorCatalog.RuleFor(policy, row.Key).Enabled &&
                    !MonitorCatalog.RuleFor(policy, "process:future").Enabled, "Bulk off covers current and future items");
                Check(policy[row.Key].Maintenance && policy[row.Key].ForceStartup, "Bulk tracking preserves other rules");
                var copy = new JavaScriptSerializer().Deserialize<Dictionary<string, MonitorRule>>(new JavaScriptSerializer().Serialize(policy));
                Check(!MonitorCatalog.RuleFor(copy, "service:future").Enabled, "Bulk default survives persistence");
                MonitorCatalog.SetTrackingForAll(policy, true);
                Check(MonitorCatalog.RuleFor(policy, row.Key).Enabled && MonitorCatalog.RuleFor(policy, "service:future").Enabled,
                    "Bulk on restores current and future tracking");
                row.Started = DateTime.UtcNow.Ticks;
                MonitorCatalog.Check(row, new MonitorRule { Enabled = true }, System.Threading.CancellationToken.None);
                Check(row.Health == "Ожидаем готовности", "startup grace applies without probing a fresh process");
                var logMessage = MonitorHost.DescribeChange(
                    new MonitorItem { Name = "Bars.Test.Service", Registered = true, Health = "Нет отклика", Detail = "HTTP 503." },
                    new MonitorItem { Health = "Отвечает" });
                Check(logMessage.Contains("Служба запущена, но штатного отклика нет") &&
                    logMessage.Contains("прежнее состояние: «Отвечает»") && logMessage.EndsWith("HTTP 503."),
                    "Journal message explains the state change and probe result");
                const string oldLine = "2026-12-08 16:45:33  Bars.Test.Service: Отвечает";
                string display = MonitorHost.FormatJournal(oldLine + Environment.NewLine);
                Check(display.Contains("16:45:33  Bars.Test.Service: Получен штатный отклик.") &&
                    MonitorHost.FormatJournal(display) == display, "Existing journal entries become readable without rewriting the file");
                Check(MonitorWindow.StatusCaption("Bars.Test.Service. Отслеживание включено.") ==
                    "Bars.Test.Service. Отслеживание включено", "Color status strips only trailing punctuation");
                var formatter = new JavaScriptSerializer();
                var report = formatter.Deserialize<MonitorHost.Report>(formatter.Serialize(new MonitorHost.Report
                    { Items = new List<MonitorItem> { row }, Time = DateTime.UtcNow }));
                Check(report.Items.Count == 1 && report.Items[0].Pid == 42, "worker report round-trips between sessions");
                using (var request = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, ManagerUpdates.ManualRequestEvent))
                {
                    ManagerUpdates.RequestFromTray();
                    Check(request.WaitOne(1000), "tray dispatches the request to the running manager");
                }
                using (var mine = Process.GetCurrentProcess())
                {
                    var bad = ServiceEndpoints.InspectProcess(mine.MainModule.FileName, (uint)mine.Id, mine.StartTime.ToUniversalTime().Ticks - 1);
                    Check(bad.Pid == 0, "reused PID is rejected");
                }
                foreach (bool dark in new[] { true, false })
                using (var window = new MonitorWindow(dark, preview: true, previewLaunchOperation: caption =>
                {
                    if (caption != "Показать в трее") throw new InvalidOperationException("Unexpected launch action.");
                    throw new InvalidOperationException("Мониторинг не запущен. Сначала запусти службу или процесс.");
                }))
                {
                    window.Show();
                    Application.DoEvents();
                    var grid = Walk(window).OfType<ServiceGrid>().Single();
                    Check(Walk(window).OfType<BrandButton>().Any(button => button.Text == "Перезапустить"), "manual restart");
                    Check(Walk(window).OfType<BrandCheckBox>().Single(box => box.Text.StartsWith("Принудительный запуск службы при старте Windows", StringComparison.Ordinal)).Checked == false,
                        "automatic recovery starts disabled");
                    var flags = Walk(window).OfType<BrandCheckBox>().ToArray();
                    Check(flags.Length == 3 && flags.Max(flag => flag.Width) - flags.Min(flag => flag.Width) <= 2,
                        "check boxes have equal-width columns");
                    Check(flags[2].WrapCaption && flags[2].Text.Contains("служба мониторинга не установлена"), "disabled startup label wraps");
                    Check(flags[0].Text == "Отслеживать выбранную службу", "Tracking identifies the selected service");
                    Check(flags[1].Text == "Отключить принудительный запуск при старте Windows и постоянное отслеживание",
                        "Maintenance shows the requested wording");
                    foreach (int width in new[] { window.Width, window.MinimumSize.Width, 1920 })
                    {
                        window.Width = width;
                        Application.DoEvents();
                        foreach (var flag in flags)
                        using (var graphics = flag.CreateGraphics())
                            Check(ChoiceMark.MeasureWrappedCaption(graphics, flag) <= flag.Height,
                                "Full checkbox caption fits at window width " + width + ": " + flag.Text);
                        int firstGap = flags[1].Left - flags[0].Right;
                        int secondGap = flags[2].Left - flags[1].Right;
                        Check(firstGap > 0 && firstGap == secondGap, "Checkbox columns have identical gaps");
                        var tableBounds = grid.Parent.RectangleToScreen(grid.Parent.ClientRectangle);
                        Check(flags[0].PointToScreen(Point.Empty).X == tableBounds.Left &&
                            flags[2].PointToScreen(new Point(flags[2].Width, 0)).X == tableBounds.Right &&
                            flags[1].CaptionAlignment == HorizontalAlignment.Center && flags[2].CaptionAlignment == HorizontalAlignment.Right,
                            "Checkboxes span the table with centered and right-aligned captions");
                    }
                    Check(grid.ReadOnly && grid.TouchScrollingEnabled && grid.Columns[4].HeaderText == "Реальное состояние", "read-only touch grid");
                    Check(Walk(window).OfType<ThemeToggleButton>().Count() == 1 && Walk(window).OfType<BrandButton>().Any(button => button.Text == "Отслеживать всё"), "theme and bulk watch controls");
                    Check(Walk(window).OfType<BrandButton>().Any(button => button.Text == "Отключить отслеживание"), "Bulk tracking can be disabled");
                    Check(!Walk(window).OfType<BrandButton>().Any(button => button.Text == "Сохранить правило"), "changes apply directly");
                    Exception dialogFailure = null;
                    bool checkedDialog = false;
                    using (var timer = new Timer { Interval = 50 })
                    {
                        timer.Tick += delegate
                        {
                            var dialog = window.OwnedForms.SingleOrDefault(form => form.Text == "Управление запуском мониторинга");
                            if (dialog == null) return;
                            timer.Stop();
                            checkedDialog = true;
                            try
                            {
                                var actions = Walk(dialog).OfType<BrandButton>().ToArray();
                                var back = actions.Single(button => button.Text == "Назад");
                                var tray = actions.Single(button => button.Text == "Показать в трее");
                                var status = Walk(dialog).OfType<Label>().Single(label => label.Name == "LaunchFeedback");
                                var finish = actions.Single(button => button.Text == "Завершить процесс");
                                Check(!finish.IsExitAction && actions.Single(button => button.IsExitAction) == back,
                                    "Only Back uses the exit palette");
                                bool processBefore = MonitorHost.ProcessTrayRunning(), serviceTrayBefore = MonitorHost.ServiceTrayRunning();
                                tray.PerformClick();
                                Check(status.Text.StartsWith("Мониторинг не запущен.") &&
                                    status.Font.Bold && status.ForeColor == ThemePalette.Create(dark).Danger && !status.Text.EndsWith("."),
                                    "Showing the tray while stopped produces a bold error");
                                Check(processBefore == MonitorHost.ProcessTrayRunning() && serviceTrayBefore == MonitorHost.ServiceTrayRunning(),
                                    "The stopped-tray fixture leaves the live processes unchanged");
                                var paired = actions.Where(button => button != back && button != tray).ToArray();
                                Check(paired.GroupBy(button => button.Parent).All(pair => pair.Count() == 2 &&
                                    pair.Max(button => button.Width) - pair.Min(button => button.Width) <= 1),
                                    "Each launch action row has equal button widths");
                                Check(actions.Length == 8 && actions.All(button => button.Parent.ClientRectangle.Contains(button.Bounds)),
                                    "All launch buttons fit");
                                Check(tray.PointToScreen(Point.Empty).Y < status.PointToScreen(Point.Empty).Y &&
                                    status.PointToScreen(new System.Drawing.Point(0, status.Height)).Y <= back.PointToScreen(Point.Empty).Y &&
                                    back.Right == back.Parent.ClientSize.Width && back.Width < tray.Width &&
                                    dialog.CancelButton == back, "Back is in the lower-right system footer after the status");
                                int aboveStatus = status.PointToScreen(Point.Empty).Y - tray.PointToScreen(new Point(0, tray.Height)).Y;
                                int belowStatus = back.PointToScreen(Point.Empty).Y - status.PointToScreen(new Point(0, status.Height)).Y;
                                Check(aboveStatus > 0 && Math.Abs(aboveStatus - belowStatus) <= 3,
                                    "Status panel has matching top and bottom gaps: " + aboveStatus + " / " + belowStatus);
                                Check(back.Parent.Height > back.Height, "Back has a standard padded system footer");
                                string modalPreview = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                                    dark ? "monitor-launch-dark.png" : "monitor-launch-light.png");
                                using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
                                {
                                    dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                                    bitmap.Save(modalPreview);
                                }
                                dialog.ClientSize = new Size(dialog.ClientSize.Width, dialog.ClientSize.Height / 2);
                                Application.DoEvents();
                                var viewport = Walk(dialog).OfType<FillContentPanel>().Single();
                                var visibleBack = dialog.RectangleToClient(back.RectangleToScreen(back.ClientRectangle));
                                Check(dialog.ClientRectangle.Contains(visibleBack) && viewport.VerticalScroll.Visible,
                                    "A short screen scrolls the launch actions and keeps Back in view");
                            }
                            catch (Exception error) { dialogFailure = error; }
                            finally { dialog.Close(); }
                        };
                        timer.Start();
                        Walk(window).OfType<BrandButton>().Single(button => button.Text == "Управление запуском").PerformClick();
                    }
                    if (dialogFailure != null) throw dialogFailure;
                    Check(checkedDialog, "Launch options opened");
                    var openJournal = Walk(window).OfType<BrandButton>().Single(button => button.Text == "Журнал");
                    openJournal.PerformClick();
                    Application.DoEvents();
                    var journalWindow = window.OwnedForms.Single(form => form.Text == "Журнал мониторинга");
                    var reader = Walk(journalWindow).OfType<JournalTextBox>().Single();
                    Check(journalWindow.Icon != null && reader.ReadOnly && reader.Font.Name == "Consolas" &&
                        Walk(journalWindow).OfType<Card>().Count() == 1, "Monitoring journal has the shared branded frame");
                    var journalClose = Walk(journalWindow).OfType<BrandButton>().Single(button => button.Text == "Закрыть");
                    journalClose.PerformClick();
                    Application.DoEvents();
                    Check(journalWindow.IsDisposed, "Journal footer closes the detached window");
                    string preview = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "monitor-dark.png" : "monitor-light.png");
                    using (var picture = new System.Drawing.Bitmap(window.Width, window.Height))
                    {
                        window.DrawToBitmap(picture, new System.Drawing.Rectangle(0, 0, picture.Width, picture.Height));
                        picture.Save(preview);
                    }
                    window.Close();
                }
                string warning;
                Check(MonitorCatalog.Read(out warning).All(item => !ServiceDiagnosticRoutes.IsExcluded(item.Path)),
                    "live catalog excludes SyncExternal");
                Console.WriteLine("PASS: live service inventory, process identity, worker serialization, maintenance and both UI themes.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static int TestLifecycleInVm()
        {
            Check(Environment.GetEnvironmentVariable("BARS_MONITOR_LIFECYCLE_VM") == "1" &&
                Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).StartsWith(@"C:\Lab\BarsMonitorLifecycle-",
                    StringComparison.OrdinalIgnoreCase) && ServiceProbeForm.IsAdministrator(), "Run only in the dedicated, elevated lab.");
            Check(MonitorHost.CanRunProcess() && !MonitorHost.ProcessTrayRunning() && !MonitorHost.ServiceTrayRunning(),
                "The VM must start without a monitor service or tray.");
            Check(!Directory.Exists(MonitorHost.Local) && !Directory.Exists(MonitorHost.Machine),
                "Use a clean fixture whose monitor folders can be deleted after the test.");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var log = ApplicationJournal.Start("monitor-vm-fixture", Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs")))
            using (var window = new MonitorWindow(true, preview: true))
            {
                window.Show();
                Application.DoEvents();
                var journal = (TextBox)typeof(MonitorWindow).GetField("journalText", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(window);
                TestVmAction(window, journal, "Показать в трее", MonitorWindow.ShowExistingTray, "Не удалось выполнить действие.", expectFailure: true);
                TestVmAction(window, journal, "Установить службу", () => MonitorWindow.ChangeService("install"), "Служба мониторинга установлена и запущена.");
                Check(MonitorHost.IsInstalled() && MonitorHost.IsRunning(), "Real SCM status is running after install.");
                TestVmAction(window, journal, "Остановить службу", () => MonitorWindow.ChangeService("stop"), "Служба мониторинга остановлена.");
                Check(MonitorHost.IsInstalled() && !MonitorHost.IsRunning(), "Real SCM status is stopped.");
                TestVmAction(window, journal, "Запустить службу", () => MonitorWindow.ChangeService("start"), "Служба мониторинга запущена.");
                Check(MonitorHost.IsInstalled() && MonitorHost.IsRunning(), "Real SCM status is running after start.");
                MonitorHost.StopTrayAndWait(true);
                TestVmAction(window, journal, "Показать в трее", MonitorWindow.ShowExistingTray, "Значок мониторинга показан в трее.");
                Check(MonitorHost.ServiceTrayRunning(), "The real service tray process restarted.");
                TestVmAction(window, journal, "Удалить службу", () => MonitorWindow.ChangeService("remove"), "Служба мониторинга удалена.");
                Check(MonitorHost.CanRunProcess() && !MonitorHost.ServiceTrayRunning() && !Directory.Exists(MonitorHost.Machine),
                    "Service, tray and machine files were removed.");
                TestVmAction(window, journal, "Запустить процесс", () => MonitorWindow.ChangeProcess(true), "Процесс мониторинга запущен.");
                Check(MonitorHost.ProcessTrayRunning(), "The real user tray holds its session mutex.");
                TestVmAction(window, journal, "Показать в трее", MonitorWindow.ShowExistingTray, "Значок мониторинга уже в трее.");
                TestVmAction(window, journal, "Завершить процесс", () => MonitorWindow.ChangeProcess(false), "Процесс мониторинга завершён.");
                Check(!MonitorHost.ProcessTrayRunning() && !Directory.Exists(MonitorHost.Local),
                    "The user process and staged files were removed.");
                log.Flush();
                string debug = log.ReadFile(log.FileFor("Мониторинг служб", true, DateTime.Now));
                Check(debug.Split(new[] { "monitor.action.start" }, StringSplitOptions.None).Length - 1 == 9 &&
                    debug.Split(new[] { "monitor.action.complete" }, StringSplitOptions.None).Length - 1 == 8 &&
                    debug.Contains("monitor.action.failure"), "The debug log contains all starts, completions and the stopped-tray error.");
                window.Close();
            }
            Console.WriteLine("PASS: real VM service, process, tray and action/technical journals.");
            return 0;
        }

        private static void TestVmAction(MonitorWindow window, TextBox journal, string action,
            Func<System.Threading.Tasks.Task<string>> perform, string expected, bool expectFailure = false)
        {
            int offset = journal.TextLength;
            var clock = Stopwatch.StartNew();
            Console.WriteLine("START " + action);
            var operation = window.RunLaunchOperation(action, perform);
            while (!operation.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(55))
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(10);
            }
            Check(operation.IsCompleted, "Timed out: " + action);
            if (!expectFailure || !operation.IsFaulted) operation.GetAwaiter().GetResult();
            Check(operation.IsFaulted == expectFailure, "Unexpected error status: " + action);
            string update = journal.Text.Substring(offset);
            Check(update.Contains("Нажата кнопка «" + action + "»") && update.Contains("«" + action + "». " + expected),
                action + " journal result: " + update);
            Console.WriteLine("PASS " + action + " " + clock.ElapsedMilliseconds + " ms");
        }

        private static IEnumerable<Control> Walk(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control descendant in Walk(child)) yield return descendant;
            }
        }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }
}
