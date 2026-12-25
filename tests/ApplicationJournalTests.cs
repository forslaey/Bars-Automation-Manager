using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class ApplicationJournalTests
    {
        [STAThread] private static int Main(string[] args)
        {
            var root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "journal-fixture-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (args.Length == 1 && args[0] == "--storage")
                {
                    CheckRecovery(root);
                    Console.WriteLine("PASS: 2500 parallel records restored in order after lock and restart, long UTF-8 line preserved.");
                    return 0;
                }
                Application.EnableVisualStyles();
                using (var journal = ApplicationJournal.Start("Тестовый сеанс", root))
                using (var events = new JournalUiEvents())
                using (var owner = new Form { Text = "Проверка журналов" })
                {
                    var source = new JournalTextBox();
                    var colors = ThemePalette.Create(true);
                    var popup = new ModuleJournalPopup(owner, source, () => colors, "Журнал проверки");
                    var action = new BrandButton { Text = "Начать операцию", Dock = DockStyle.Top };
                    var field = new TextBox { Dock = DockStyle.Bottom };
                    owner.Controls.Add(action); owner.Controls.Add(field);
                    Task response = null;
                    action.Click += delegate
                    {
                        response = Task.Run(() =>
                        {
                            ApplicationJournal.Event("Диалоги", "fixture.async", "Операция завершена.", "ms=24");
                            ApplicationJournal.Failure("Диалоги", "fixture.error", new Win32Exception(32));
                        });
                    };
                    owner.Show(); events.Attach(owner); Pump();
                    field.Text = "FIXTURE-NOT-LOGGED";
                    action.PerformClick();
                    Require(response != null && response.Wait(5000), "Async click operation finished.");
                    ApplicationJournal.Event("Диалоги", "fixture.redact", "password=FIXTURE-PASSWORD");
                    ApplicationJournal.Event("Диалоги", "fixture.url", null, "GET https://example.test/temporary/FIXTURE-TOKEN?sig=FIXTURE-SIG");
                    journal.Flush();
                    string userPath, debugPath, mainPath;
                    string user = journal.Read("Диалоги", false, out userPath);
                    string debug = journal.Read("Диалоги", true, out debugPath);
                    string main = journal.Read(null, false, out mainPath);
                    Require(user.Contains("Начать операцию") && user.Contains("Операция завершена") && main.Contains("Запуск Менеджера Барс"), "Events are saved in human and general journals.");
                    Require(debug.Contains("Win32=32") && debug.Contains("HRESULT=") && debug.Contains("ms=24"), "Technical error and timing are preserved.");
                    var actionId = System.Text.RegularExpressions.Regex.Match(debug.Split('\n').Single(line => line.Contains("Начать операцию")), @"\[[0-9a-f]{12}\]").Value;
                    Require(actionId.Length > 0 && debug.Split('\n').Single(line => line.Contains("fixture.async")).Contains(actionId), "One operation ID links the click with an asynchronous result.");
                    Require(!user.Contains(actionId) && !main.Contains(actionId) && !user.Contains("#") && !main.Contains("#"),
                        "Internal event and operation identifiers belong only to debug logs.");
                    Require(MonitorHost.FormatJournal("12:53:11.123  #125 [f12a3456789b]  Проверка #17.").TrimEnd() ==
                        "12:53:11  Проверка #17.", "Legacy user history hides only the internal prefix.");
                    Require(!String.Concat(user, debug, main).Contains("FIXTURE-"), "Input and secrets are excluded from logs.");
                    Require(new[] { userPath, debugPath, mainPath }.All(path => path.StartsWith(root + Path.DirectorySeparatorChar) && File.Exists(path)), "Files live in the log directory.");
                    foreach (bool dark in new[] { true, false })
                    {
                        colors = ThemePalette.Create(dark);
                        popup.Show(); popup.ApplyTheme(); Pump();
                        var dialog = owner.OwnedForms.Single();
                        var viewer = Walk(dialog).OfType<JournalTextBox>().Single();
                        var buttons = Walk(dialog).OfType<BrandButton>().ToArray();
                        var details = buttons.Single(button => button.Text == "Технические детали");
                        var open = buttons.Single(button => button.Text == "Открыть журнал");
                        var card = Walk(dialog).OfType<Card>().Single();
                        var heading = Walk(dialog).OfType<FlushLabel>().Single();
                        Require(buttons.Length == 3 && heading.Left == card.Left && heading.Bottom < card.Top, "Heading is aligned and there are no upper tabs.");
                        int top = open.PointToScreen(Point.Empty).Y - card.PointToScreen(new Point(0, card.Height)).Y;
                        int bottom = dialog.PointToScreen(new Point(0, dialog.ClientSize.Height)).Y - open.PointToScreen(new Point(0, open.Height)).Y;
                        Require(Math.Abs(top - bottom) <= 1 && top >= 10, "Footer clearance is symmetric.");
                        WaitFor(() => viewer.Text.Contains("Операция завершена"), "Human journal shows saved actions.");
                        using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
                        {
                            dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                            bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "journal-real-actions-" + (dark ? "dark" : "light") + ".png"));
                        }
                        details.PerformClick(); Pump();
                        WaitFor(() => viewer.Text.Contains("Win32=32") && details.Text == "К журналу действий", "Details switch shows the matching technical data.");
                        using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
                        {
                            dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                            bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "journal-real-debug-" + (dark ? "dark" : "light") + ".png"));
                        }
                        dialog.Close(); Pump();
                    }
                }
                CheckRecovery(root);
                Console.WriteLine("PASS: storage, redaction, click-to-result correlation, both themes, working journal toggle, footer geometry and saved output.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static void CheckRecovery(string root)
        {
            string target, debug;
            using (var journal=ApplicationJournal.Start("Recovery",root))
            {
                ApplicationJournal.Event("Recovery","initial","Начало");
                journal.Flush(); target=journal.FileFor("Recovery",false,DateTime.Today);
                debug=journal.FileFor("Recovery",true,DateTime.Today);
                using (var locked=new FileStream(target,FileMode.Open,FileAccess.Read,FileShare.None))
                {
                    Parallel.For(0,2500,i=>ApplicationJournal.Event("Recovery","test",i.ToString()));
                    journal.Flush(); journal.Dispose();
                    Require(Directory.GetFiles(Path.Combine(root,".pending"),"*.queue").Length>0,"Durable queue exists while file is locked.");
                }
            }
            using (var journal=ApplicationJournal.Start("Recover",root))
            {
                journal.Flush();
                string[] expected=File.ReadAllLines(debug).Skip(1).Select(line=>line.Substring(line.LastIndexOf(" | ")+3)).ToArray();
                string[] actual=File.ReadAllLines(target).Skip(1).Select(line=>line.Substring(line.IndexOf("  ")+2)).ToArray();
                Require(actual.Length==2500 && actual.Distinct().Count()==2500 && actual.SequenceEqual(expected),"Parallel output recovered completely in debug order.");
                ApplicationJournal.Event("Long","long",new string('я',270000)); journal.Flush();
                string file; string tail=journal.Read("Long",false,out file);
                Require(tail.Length>120000 && tail.IndexOf('\uFFFD')<0,"Large UTF-8 line remains visible.");
            }
        }

        private static void WaitFor(Func<bool> ready, string message)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && clock.ElapsedMilliseconds < 8000)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(10);
            }
            Require(ready(), message);
        }

        private static void Pump() { for (int i = 0; i < 12; i++) Application.DoEvents(); }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static System.Collections.Generic.IEnumerable<Control> Walk(Control parent)
        { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Walk(child)) yield return nested; } }
    }
}
