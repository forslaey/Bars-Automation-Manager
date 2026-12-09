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
        private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Check(MonitorCatalog.Known("HttpService") && MonitorCatalog.Known("DK.License.Service.Host") &&
                    MonitorCatalog.Known("Bars.AccessControllers.Agent.Service"), "known services");
                Check(!MonitorCatalog.Known("Bars.SyncExternal.WebApiSelfHost") &&
                    !MonitorCatalog.Known("Bars.Terminal.Service.Configurator") && !MonitorCatalog.Known("notepad"), "exclusions");
                var row = new MonitorItem { Key = "service:fixture", Pid = 42, State = "Running" };
                MonitorCatalog.Check(row, new MonitorRule { Enabled = true, Maintenance = true }, System.Threading.CancellationToken.None);
                Check(row.Health == "Обслуживание", "maintenance skips checks");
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
                using (var window = new MonitorWindow(dark))
                {
                    window.Show();
                    Application.DoEvents();
                    var end = DateTime.UtcNow.AddSeconds(12);
                    var grid = Walk(window).OfType<ServiceGrid>().Single();
                    while (grid.Rows.Count == 0 && DateTime.UtcNow < end)
                    {
                        Application.DoEvents();
                        System.Threading.Thread.Sleep(25);
                    }
                    Check(Walk(window).OfType<BrandButton>().Any(button => button.Text == "Перезапустить"), "manual restart");
                    Check(Walk(window).OfType<BrandCheckBox>().Single(box => box.Text.StartsWith("Принудительный запуск службы при старте Windows", StringComparison.Ordinal)).Checked == false,
                        "automatic recovery starts disabled");
                    var flags = Walk(window).OfType<BrandCheckBox>().ToArray();
                    Check(flags.Length == 3 && flags.Max(flag => flag.Width) - flags.Min(flag => flag.Width) <= 2,
                        "check boxes have equal-width columns");
                    Check(flags[2].WrapCaption && flags[2].Text.Contains("служба мониторинга не установлена") == !MonitorHost.IsInstalled(), "disabled startup label wraps");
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
                                if (!MonitorHost.IsRunning() && !MonitorHost.ProcessTrayRunning())
                                {
                                    tray.PerformClick();
                                    var deadline = DateTime.UtcNow.AddSeconds(5);
                                    while (!tray.Enabled && DateTime.UtcNow < deadline)
                                    {
                                        Application.DoEvents();
                                        System.Threading.Thread.Sleep(10);
                                    }
                                    Check(status.Text.StartsWith("Мониторинг не запущен.") &&
                                        status.Font.Bold && status.ForeColor == ThemePalette.Create(dark).Danger &&
                                        !status.Text.EndsWith("."),
                                        "Showing the tray while stopped produces a bold error");
                                    Check(!MonitorHost.ProcessTrayRunning() && !MonitorHost.ServiceTrayRunning(),
                                        "Tray display never starts monitoring");
                                }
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
                    var table = MonitorCatalog.Read();
                    Check(table.All(item => !ServiceDiagnosticRoutes.IsExcluded(item.Path)), "live catalog excludes SyncExternal");
                    string preview = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "monitor-dark.png" : "monitor-light.png");
                    using (var picture = new System.Drawing.Bitmap(window.Width, window.Height))
                    {
                        window.DrawToBitmap(picture, new System.Drawing.Rectangle(0, 0, picture.Width, picture.Height));
                        picture.Save(preview);
                    }
                    window.Close();
                }
                Console.WriteLine("PASS: live service inventory, process identity, worker serialization, maintenance and both UI themes.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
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
