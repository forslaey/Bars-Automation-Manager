using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
namespace ServiceTool
{
    internal static class LibraryJournalTests
    {
        static int count;
        static void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
        static IEnumerable<Control> Children(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var nested in Children(child)) yield return nested;
            }
        }
        [STAThread] static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "BARS-journal-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (LibraryOperation action in new[] { LibraryOperation.Install, LibraryOperation.Remove, LibraryOperation.Reinstall, LibraryOperation.Update })
                {
                    string bundle = Path.Combine(root, "bundle"); Directory.CreateDirectory(bundle);
                    var log = new LibraryJournal(bundle, action, new[] { ".NET Runtime x86", "Тестовый компонент x64" }, root);
                    Check(Path.GetDirectoryName(log.FilePath) == LibraryJournal.Folder(root) && Directory.GetFileSystemEntries(bundle).Length == 0, "Logs stay outside the selected bundle");
                    Check(Path.GetFileName(log.FilePath).StartsWith("Журнал от " + Environment.MachineName + " ") && log.FilePath.EndsWith(".txt"), "Human readable filename");
                    log.Append("Компонент установлен. Код завершения: 0");
                    Check(File.ReadAllText(log.FilePath).Contains("Код завершения: 0"), "Saved immediately after step");
                    log.Append("Операция отменена. Проверь систему перед повтором.");
                    Check(File.ReadAllText(log.FilePath).Contains("Действие: " + LibraryJournal.ActionName(action)), "Operation in header");
                    var bytes = File.ReadAllBytes(log.FilePath); Check(bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191, "UTF8 BOM for Notepad");
                    using (var blocked = new FileStream(log.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    { bool failed = false; try { log.Append("Ошибка сохранения не теряет эту запись"); } catch (IOException) { failed = true; } Check(failed, "Write failure reported"); }
                    log.Save(); Check(File.ReadAllText(log.FilePath).Contains("не теряет эту запись"), "Retry keeps failed write");
                }
                Check(Directory.GetFiles(LibraryJournal.Folder(root), "*.txt").Length == 4, "Separate files without overwriting");
                Check(LibraryJournal.Folder().StartsWith(ApplicationJournal.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Default journal is under the application logs");
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                foreach (bool dark in new[] { false, true })
                using (var form = new LibraryManagerForm(true))
                {
                    const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
                    form.SetTheme(dark, false);
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-16000, -16000);
                    form.ShowInTaskbar = false;
                    form.Show(); Application.DoEvents();
                    form.MinimumSize = Size.Empty;
                    form.ClientSize = new Size(1008, 620);
                    Application.DoEvents();
                    var type = typeof(LibraryManagerForm);
                    var report = (Button)type.GetField("report", instance).GetValue(form);
                    var grid = (DataGridView)type.GetField("grid", instance).GetValue(form);
                    var transfer = (DownloadProgressView)type.GetField("transfer", instance).GetValue(form);
                    var height = grid.Height;
                    Check(report.Text == "Журнал" && form.OwnedForms.Length == 0, "Journal is hidden initially");
                    var visible = grid.RectangleToScreen(grid.ClientRectangle);
                    for (Control parent = grid.Parent; parent != null; parent = parent.Parent)
                        visible.Intersect(parent.RectangleToScreen(parent.ClientRectangle));
                    var fourth = grid.RectangleToScreen(grid.GetRowDisplayRectangle(3, false));
                    using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"library-short-"+dark+".png"));}
                    foreach(var layout in Children(form).OfType<TableLayoutPanel>()) Console.WriteLine("LAYOUT "+layout.Bounds+" rows "+String.Join("/",layout.GetRowHeights()));
                    Check(form.ClientSize == new Size(1008, 620) && grid.DisplayedRowCount(false) >= 4 && visible.Contains(fourth),
                        "Short screen shows at least four complete rows. Client " + form.ClientSize + ", grid " + grid.Size +
                        ", visible " + visible.Size + ", header " + grid.ColumnHeadersHeight +
                        ", first rows " + String.Join("/", grid.Rows.Cast<DataGridViewRow>().Take(4).Select(row => row.Height)));
                    Check(grid.Bottom <= grid.Parent.ClientSize.Height && transfer.Bottom <= transfer.Parent.ClientSize.Height &&
                        report.Parent.ClientRectangle.Contains(report.Bounds), "Table, progress and footer remain within the window");
                    transfer.BeginOperation("Имитируем установку", true, 4);
                    report.PerformClick(); Application.DoEvents();
                    var viewer = Children(form.OwnedForms.Single()).OfType<JournalTextBox>().Single();
                    Check(form.OwnedForms.Length == 1 && form.Enabled && grid.Height == height, "Live journal does not block or shrink the main window");
                    type.GetMethod("Log", instance).Invoke(form, new object[] { "Строка появилась во время операции" });
                    Check(viewer.Text.Contains("Строка появилась во время операции") && transfer.Visible, "Live log receives lines with progress visible");
                    form.OwnedForms[0].Close(); Application.DoEvents();
                    report.PerformClick(); Application.DoEvents();
                    viewer = Children(form.OwnedForms.Single()).OfType<JournalTextBox>().Single();
                    Check(viewer.Text.Contains("Строка появилась во время операции") && grid.Height == height, "Reopening journal retains entries");
                }
                foreach (bool dark in new[] { false, true })
                foreach (Func<Form> create in new Func<Form>[] { () => new MainForm(null, true),
                    () => new SoftwareManagerForm(true), () => new ToolsDeploymentForm(true),
                    () => new BarsProgramsForm(), () => new BarsServicesForm() })
                using (var form = create())
                {
                    var module = form as ManagerModuleForm;
                    if (module != null) module.SetTheme(dark, false); else ((MainForm)form).SetTheme(dark, false);
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-16000, -16000);
                    form.ShowInTaskbar = false;
                    form.ClientSize = new Size(1024, 620);
                    form.Show(); Application.DoEvents();
                    form.ClientSize = new Size(1024, 620);
                    for (int i = 0; i < 12; i++) Application.DoEvents();
                    var button = Children(form).OfType<Button>().Single(item =>
                        item.Text == "Журнал" || item.AccessibleName == "Журнал");
                    var grid = Children(form).OfType<ServiceGrid>().Single();
                    int height = grid.Height;
                    if (!form.RectangleToScreen(form.ClientRectangle).Contains(button.RectangleToScreen(button.ClientRectangle)))
                        for (Control parent = button; parent != null; parent = parent.Parent)
                            Console.WriteLine(parent.GetType().Name + " " + parent.RectangleToScreen(parent.ClientRectangle) + " min=" + parent.MinimumSize + " dock=" + parent.Dock);
                    Check(height >= grid.ColumnHeadersHeight + 2 * grid.RowTemplate.Height &&
                        form.RectangleToScreen(form.ClientRectangle).Contains(button.RectangleToScreen(button.ClientRectangle)),
                        form.Text + ": compact grid and footer fit. Client " + form.ClientSize + ", grid " + grid.Size +
                        ", header " + grid.ColumnHeadersHeight + ", row " + grid.RowTemplate.Height + ", footer " + button.RectangleToScreen(button.ClientRectangle) + ", client bounds " + form.RectangleToScreen(form.ClientRectangle));
                    button.PerformClick(); Application.DoEvents();
                    var popup = form.OwnedForms.Single();
                    Check(Children(popup).OfType<JournalTextBox>().Any() && form.Enabled && grid.Height == height,
                        form.Text + ": journal opens without reducing the grid");
                    popup.Close(); Application.DoEvents();
                    if (form is BarsPackagesForm)
                    {
                        float previous = 1F;
                        form.MinimumSize = Size.Empty;
                        foreach (float scale in new[] { 1F, 1.25F, 1.5F, 2F })
                        {
                            if (previous != scale) form.Scale(new SizeF(scale / previous, scale / previous));
                            previous = scale;
                            foreach (var size in new[] { new Size(1024, 620), new Size(1280, 850), new Size(900, 1100) })
                            {
                                form.ClientSize = new Size((int)(size.Width * scale), (int)(size.Height * scale));
                                // Explicit Scale() can leave the docked root at the previous synthetic size.
                                form.PerformLayout();
                                // DeferredContentPanel schedules ArrangeContent and nested footer layout via BeginInvoke.
                                for (int pass = 0; pass < 12; pass++) Application.DoEvents();
                                var bounds = form.RectangleToScreen(form.ClientRectangle);
                                if (!bounds.Contains(button.RectangleToScreen(button.ClientRectangle)))
                                    for (Control parent = button; parent != null; parent = parent.Parent)
                                        Console.WriteLine(parent.GetType().Name + " " + parent.RectangleToScreen(parent.ClientRectangle) + " min=" + parent.MinimumSize);
                                var progress = Children(form).OfType<DownloadProgressView>().Single();
                                Check(bounds.Contains(button.RectangleToScreen(button.ClientRectangle)) &&
                                    bounds.Contains(progress.RectangleToScreen(progress.ClientRectangle)) &&
                                    grid.Height >= grid.ColumnHeadersHeight + 2 * grid.RowTemplate.Height,
                                    form.Text + ": table, progress and footer fit at " + size + " / " + scale +
                                    " actual=" + bounds.Size + " button=" + bounds.Contains(button.RectangleToScreen(button.ClientRectangle)) +
                                    " progress=" + bounds.Contains(progress.RectangleToScreen(progress.ClientRectangle)) +
                                    " grid=" + grid.Height + " required=" + (grid.ColumnHeadersHeight + 2 * grid.RowTemplate.Height));
                            }
                        }
                    }
                }
                foreach (bool dark in new[] { false, true })
                foreach (float scale in new[] { 1F, 1.25F, 1.5F, 2F })
                using (var hub = new ManagerHub())
                {
                    hub.SetTheme(dark, false);
                    hub.ShowInTaskbar = false;
                    hub.Show(); Application.DoEvents();
                    if (scale != 1F) hub.Scale(new SizeF(scale, scale));
                    foreach (var size in new[] { new Size(1024, 620), new Size(1280, 850), new Size(900, 1100) })
                    {
                        hub.MinimumSize = Size.Empty;
                        hub.ClientSize = new Size((int)(size.Width * scale), (int)(size.Height * scale));
                        hub.PerformLayout();
                        for (int i = 0; i < 12; i++) Application.DoEvents();
                        foreach (var caption in new[] { "ИНСТРУМЕНТЫ АВТОМАТИЗАЦИИ", "Инструкция", "Скачать комплект", "Закрыть программу" })
                        {
                            var button = Children(hub).OfType<Button>().Single(item => item.Text == caption);
                            Check(button.Visible && hub.RectangleToScreen(hub.ClientRectangle).Contains(button.RectangleToScreen(button.ClientRectangle)),
                                "Launcher footer remains visible: " + caption + " at " + size);
                        }
                    }
                    var layout = Children(hub).OfType<FillContentPanel>().Single();
                    Check(!Children(layout).OfType<Button>().Any(item => item.Text == "Инструкция"),
                        "Launcher footer is independent of card scrolling.");
                }
                Console.WriteLine("LibraryJournalTests: " + count + " passed; temporary files only, no installers."); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
