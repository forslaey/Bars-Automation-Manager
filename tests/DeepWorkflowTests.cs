using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class DeepWorkflowTests
    {
        private static int passed;
        private static void Check(bool result, string message)
        {
            if (!result) throw new Exception(message);
            passed++;
        }

        // A real 7z archive containing readme.txt with the text "test".
        private static readonly byte[] Archive = Convert.FromBase64String(
            "N3q8ryccAAPDbRPhDgAAAAAAAABsAAAAAAAAAJ6PYE0AOhlKziZyg5//+xOAAAEEBgABCQ4ABwsBAAEjAwEBBV0AAIAADAQACAoBDH5/2AAABQERFwByAGUAYQBkAG0AZQAuAHQAeAB0AAAAFAoBAOewJjrUfd0BEgoBAOewJjrUfd0BEwoBAOewJjrUfd0BFQYBACCAtoEAAA==");

        private static void ArchivePublication(string root)
        {
            string path = Path.Combine(root, "package.7z"), target = Path.Combine(root, "package");
            string marker = Path.Combine(target, "existing.txt");
            File.WriteAllBytes(path, Archive);
            bool refused = false;
            try
            {
                ToolArchives.Extract(path, CancellationToken.None, ignored =>
                {
                    Directory.CreateDirectory(target);
                    File.WriteAllText(marker, "someone else's folder");
                }, false);
            }
            catch (IOException) { refused = true; }
            Check(refused && File.Exists(marker) && !File.Exists(Path.Combine(target, "readme.txt")), "Folder created during extraction must survive without replace permission");

            using (var cancelled = new CancellationTokenSource())
            {
                bool stopped = false;
                try { ToolArchives.Extract(path, cancelled.Token, ignored => cancelled.Cancel(), true); }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped && File.Exists(marker), "Cancellation must preserve the previous destination");
            }

            string backup = Path.Combine(root, "backup");
            bool rolledBack = false;
            try { PackageZipExtraction.PublishDirectory(Path.Combine(root, "missing-stage"), target, backup, true, CancellationToken.None, null); }
            catch (IOException) { rolledBack = true; }
            Check(rolledBack && File.Exists(marker) && !Directory.Exists(backup), "Failed promotion restores the original folder");
            ToolArchives.Extract(path, CancellationToken.None, null, true);
            Check(!File.Exists(marker) && File.ReadAllText(Path.Combine(target,"readme.txt")) == "test", "Explicit replace publishes the unpacked folder");
        }

        private static void LibraryAccess(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "libraries")).FullName;
            string locked = Path.Combine(folder, "DevExpress 15.1.4.7z"), good = Path.Combine(folder, "DevExpress 22.1.4.7z");
            File.WriteAllBytes(locked, Archive);
            File.WriteAllBytes(good, Archive);
            var messages = new List<string>();
            using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(LibraryDiscovery.Scan(folder, ignored => { }, null, messages.Add).Single().Version == "22.1.4", "A locked archive cannot abort the rest of the scan");
            Check(messages.Any(message => message.Contains(Path.GetFileName(locked))), "Read error identifies the package");
            Check(LibraryDiscovery.Scan(folder, messages.Add).Count == 2, "Unlocking an archive makes it eligible on the next scan");
        }

        private static Dictionary<string,object> Page(int offset, int count, int total)
        {
            var items = new List<object>();
            for (int i = 0; i < count; i++)
                items.Add(new Dictionary<string,object> { {"path","/file-" + (offset+i)}, {"type","file"}, {"sha256", new string('a',64)}, {"size",1} });
            return new Dictionary<string,object> { {"_embedded", new Dictionary<string,object> {{"items",items.ToArray()},{"total",total}}} };
        }

        private static void CloudPages()
        {
            var offsets = new List<int>();
            var files = YandexBundleSource.ScanPages("/", path => path != "/file-0", (directory, offset) =>
            {
                offsets.Add(offset);
                return Page(offset, Math.Min(2, 5-offset), 5);
            }, CancellationToken.None);
            Check(offsets.SequenceEqual(new[] {0,2,4}) && files.Count == 4 && files.Any(f => f.Path == "/file-4"), "Filtered short pages preserve all remaining files");
            bool incomplete = false;
            try { YandexBundleSource.ScanPages("/", null, (name, offset) => Page(offset, 0, 3), CancellationToken.None); }
            catch (InvalidDataException) { incomplete = true; }
            Check(incomplete, "An incomplete empty page must not publish an apparently complete listing");
            offsets.Clear();
            var publicFiles = YandexBundleSource.ScanPages("/", null, (name, offset) =>
            {
                offsets.Add(offset);
                var page = Page(offset, offset == 0 ? 0 : 1, 8);
                var list = (Dictionary<string,object>)page["_embedded"];
                list["offset"] = offset;
                list["limit"] = 3;
                return page;
            }, CancellationToken.None);
            Check(offsets.SequenceEqual(new[]{0,3,6}) && publicFiles.Select(f => f.Path).SequenceEqual(new[]{"/file-3","/file-6"}),
                "Public pages advance by the server's range even when slots are hidden or an entire page is empty");
            bool changed = false;
            try { YandexBundleSource.ScanPages("/", null, (name, offset) => Page(offset, 1, offset == 0 ? 4 : 2), CancellationToken.None); }
            catch (InvalidDataException) { changed = true; }
            Check(changed, "A changing total invalidates the scan before partial results are returned");
        }

        private static void VanishingPackages(string root)
        {
            string area = Directory.CreateDirectory(Path.Combine(root, "moving-packages")).FullName;
            string sub = Directory.CreateDirectory(Path.Combine(area, "another")).FullName;
            var names = new[] { "one.exe", "two.msi", "three.exe" }.Select(n => Path.Combine(area, n)).ToArray();
            foreach (var name in names) File.WriteAllText(name, "fixture");
            using (var files = BundleMaintenance.PackageFiles(area, CancellationToken.None).GetEnumerator())
            {
                Check(files.MoveNext(), "Scan begins before a directory change");
                var remaining = names.Where(n => n != files.Current).ToArray();
                File.Delete(remaining[0]); Directory.Delete(sub);
                Check(files.MoveNext() && files.Current == remaining[1] && !files.MoveNext(), "Removed entries do not hide remaining installers");
            }
        }

        private static void TouchOwnership()
        {
            using (var form = new Form { ShowInTaskbar=false, StartPosition=FormStartPosition.Manual, Location=new Point(-18000,-18000) })
            using (var left = new Panel())
            using (var right = new Panel())
            {
                var a = new FillContentPanel(left);
                var b = new FillContentPanel(right);
                form.Controls.Add(a); form.Controls.Add(b);
                var group = new Panel();
                var button = new Button();
                group.Controls.Add(button); left.Controls.Add(group);
                form.Show(); Application.DoEvents();
                var field = typeof(FillContentPanel).GetField("touchHandlers", BindingFlags.Instance | BindingFlags.NonPublic);
                var first = (Dictionary<Control,TouchScrollSupport>)field.GetValue(a);
                var second = (Dictionary<Control,TouchScrollSupport>)field.GetValue(b);
                var old = first[button];
                right.Controls.Add(group);
                Check(!first.ContainsKey(group) && !first.ContainsKey(button) && old.Handle == IntPtr.Zero, "Moving controls detaches the original native gesture handler");
                Check(second.ContainsKey(button), "Moved controls acquire their new scroll owner");
                group.Dispose();
                Check(!second.ContainsKey(group) && !second.ContainsKey(button), "Disposed controls leave no entries in their parent's gesture dictionary");
            }
        }

        private static IEnumerable<Control> Descendants(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }

        private static void JournalOwnership()
        {
            var journal = new JournalTextBox();
            using (var form = new Form())
            {
                new ModuleJournalPopup(form, journal, () => ThemePalette.Create(false));
                journal.AppendText("test");
                Check(form.Contains(journal) && !journal.Visible && !journal.TabStop, "A hidden live journal belongs to its module without taking table space");
            }
            Check(journal.IsDisposed && !journal.IsHandleCreated, "Closing the module destroys the native journal buffer");
        }

        private static void CloseDuringSqlDiscovery()
        {
            var target = new BarsSqlConfiguration.Target("Test", "fixture.config", null);
            using (var dialog = new BarsSqlDialog(ThemePalette.Create(false), null, new[]{ target }))
            {
                dialog.StartPosition = FormStartPosition.Manual; dialog.Location = new Point(-18000,-18000); dialog.ShowInTaskbar = false;
                dialog.Show(); Application.DoEvents();
                var release = new System.Threading.Tasks.TaskCompletionSource<bool>();
                CancellationToken observed = CancellationToken.None;
                Func<string[], Action<string>, CancellationToken, System.Threading.Tasks.Task> search = (known, report, token) =>
                {
                    observed = token;
                    return release.Task;
                };
                var find = typeof(BarsSqlDialog).GetMethod("FindServers", BindingFlags.NonPublic | BindingFlags.Instance);
                var operation = (System.Threading.Tasks.Task)find.Invoke(dialog, new object[]{ search, new string[0] });
                try
                {
                    dialog.Close();
                    Check(observed.IsCancellationRequested && observed.WaitHandle.WaitOne(0),
                        "Closing SQL settings cancels discovery and keeps its token usable until it finishes");
                }
                finally { release.TrySetResult(true); }
                Check(operation.Wait(3000), "Pending discovery exits after the window closes");
            }
        }

        private static void FolderAndFileNames(string root)
        {
            string area = Directory.CreateDirectory(Path.Combine(root, "picker")).FullName;
            string file = Path.Combine(area, "▸  report.txt");
            string folder = Directory.CreateDirectory(Path.Combine(area, "release.txt")).FullName;
            File.WriteAllText(file, "fixture");
            using (var picker = new BrandPathDialog("Test", area, null, "Text|*.txt", null, false, false, false))
            {
                picker.StartPosition = FormStartPosition.Manual; picker.Location = new Point(-18000,-18000); picker.ShowInTaskbar = false;
                picker.Show();
                var grid = Descendants(picker).OfType<DataGridView>().Single();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (grid.RowCount != 2 && watch.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(5); }
                Check(grid.RowCount == 2, "Both a folder and a file are listed");
                var method = typeof(BrandPathDialog).GetMethod("IsFolderRow", BindingFlags.NonPublic | BindingFlags.Instance);
                Check((bool)method.Invoke(picker, new object[]{folder}) && !(bool)method.Invoke(picker, new object[]{file}), "File type is independent of the displayed name and extension");
                typeof(BrandPathDialog).GetMethod("OpenRow", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(picker, new object[]{file});
                Check(picker.SelectedPath == file, "File named with a triangle opens normally");
            }
        }

        private static void AttachAfterShow()
        {
            using (var first = new Form { Location = new Point(-18000,-18000), StartPosition = FormStartPosition.Manual, ShowInTaskbar = false })
            using (var second = new Form { Location = new Point(-19000,-19000), StartPosition = FormStartPosition.Manual, ShowInTaskbar = false })
            {
                first.ClientSize = new Size(640,400); second.ClientSize = new Size(720,480);
                first.Show(); second.Show(); Application.DoEvents();
                var content = new Panel();
                var frame = new BoundedContentPanel(content, new Size(360,240));
                first.Controls.Add(frame); Application.DoEvents();
                Check(content.Size == new Size(360,240) && content.Left == (frame.ClientSize.Width-360)/2,
                    "Compact surface added after Form.Load is sized and centered");
                second.Controls.Add(frame); Application.DoEvents(); first.Dispose();
                second.ClientSize = new Size(610,380); Application.DoEvents();
                Check(content.Left == (frame.ClientSize.Width-360)/2 && content.Top == (frame.ClientSize.Height-240)/2,
                    "Moved surface lays out against its current window");
            }
        }

        private static void ResizeOpenWindow()
        {
            var sizes = new[] { new Size(1280,720), new Size(768,1024), new Size(1024,700), new Size(1280,720) };
            var scales = new[] { 1F, 1.5F, 2F, 1F };
            Func<Form>[] create = { () => new ManagerHub(), () => new MainForm(null, true), () => new LibraryManagerForm(true),
                () => new SoftwareManagerForm(true), () => new ToolsDeploymentForm(true), () => new InitialSystemSettingsForm(true) };
            foreach (var factory in create)
            using (var form = factory())
            {
                form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-18000, -18000); form.ShowInTaskbar = false;
                form.Show(); Application.DoEvents();
                float previous;
                using (var graphics = form.CreateGraphics()) previous = graphics.DpiX / 96F;
                for (int i = 0; i < sizes.Length; i++)
                {
                    float ratio = scales[i] / previous;
                    form.Scale(new SizeF(ratio, ratio));
                    previous = scales[i];
                    form.MinimumSize = Size.Empty; form.ClientSize = sizes[i];
                    form.PerformLayout(); Application.DoEvents();
                    var footer = Descendants(form).OfType<BrandButton>().Single(b => b.Text == "В меню" || b.Text == "Закрыть программу");
                    Rectangle button = footer.RectangleToScreen(footer.ClientRectangle);
                    string label = form.Text + " at " + sizes[i] + " scale " + scales[i];
                    Check(footer.Visible && button.Width > 0 && button.Height > 0 && form.RectangleToScreen(form.ClientRectangle).Contains(button), "Navigation after repeated scale changes: " + label);
                    foreach (var grid in Descendants(form).OfType<DataGridView>().Where(g => g.Visible))
                    {
                        Rectangle visible = grid.RectangleToScreen(grid.ClientRectangle);
                        for (Control ancestor = grid.Parent; ancestor != null; ancestor = ancestor.Parent)
                            visible.Intersect(ancestor.RectangleToScreen(ancestor.ClientRectangle));
                        Check(visible.Height >= grid.ColumnHeadersHeight + grid.RowTemplate.Height, "Table after repeated scale changes: " + label);
                        if (form is LibraryManagerForm)
                        {
                            using (var graphics = grid.CreateGraphics())
                            {
                                const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                                var summary = Descendants(form).OfType<Label>().Single(l => l.Text.StartsWith("Выбрано: ", StringComparison.Ordinal));
                                string selectedCount = summary.Text.Split('.')[0];
                                Check(summary.Visible && selectedCount.Contains(" из ") && TextRenderer.MeasureText(graphics, selectedCount, summary.Font, Size.Empty, flags).Width <= summary.ClientSize.Width,
                                    "The selected and total package counts are visible before optional details / " + label);
                                foreach (DataGridViewColumn col in grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible && c.Index > 0))
                                {
                                    int text = TextRenderer.MeasureText(graphics, col.HeaderText, grid.ColumnHeadersDefaultCellStyle.Font, Size.Empty, flags).Width;
                                    Check(col.Width >= text + grid.DefaultCellStyle.Padding.Horizontal, "Complete library header " + col.HeaderText + " / " + label);
                                }
                                int word = TextRenderer.MeasureText(graphics, "Установлено", grid.Font, Size.Empty, flags).Width;
                                Check(grid.Columns[5].Width >= word + grid.DefaultCellStyle.Padding.Horizontal, "Whole status word in portrait and landscape");
                                var example = grid.Rows.Cast<DataGridViewRow>().Select(row => row.Cells[2])
                                    .FirstOrDefault(cell => !String.IsNullOrEmpty(Convert.ToString(cell.Value)));
                                if (example != null)
                                    Check(example.ToolTipText.StartsWith(Convert.ToString(example.Value) + Environment.NewLine, StringComparison.Ordinal),
                                        "A shortened version retains its full value and component details");
                            }
                        }
                    }
                }
            }
        }

        [STAThread] private static int Main()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "deep-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                ArchivePublication(root); LibraryAccess(root); CloudPages(); VanishingPackages(root);
                Application.EnableVisualStyles(); TouchOwnership(); JournalOwnership(); CloseDuringSqlDiscovery(); FolderAndFileNames(root); AttachAfterShow(); ResizeOpenWindow();
                Console.WriteLine("PASS: " + passed + " deep workflow checks for races, rollback, retry, pagination, touch ownership and live viewport changes.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { Directory.Delete(root, true); }
        }
    }
}
