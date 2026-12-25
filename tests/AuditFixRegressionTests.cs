using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class AuditFixRegressionTests
    {
        private sealed class Window : BrandWindow { }
        private static int checks;
        private static void Check(bool value, string name) { if (!value) throw new Exception(name); checks++; }
        private static T Field<T>(object instance, string name)
        { return (T)instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(instance); }
        private static int Ink(Control control)
        {
            using (var picture = new Bitmap(control.Width, control.Height))
            {
                control.DrawToBitmap(picture, control.ClientRectangle);
                int ink = 0;
                Color text = control.ForeColor;
                for (int y = 0; y < picture.Height; y++)
                for (int x = 0; x < picture.Width; x++)
                {
                    Color pixel = picture.GetPixel(x, y);
                    if (Math.Abs(pixel.R - text.R) + Math.Abs(pixel.G - text.G) + Math.Abs(pixel.B - text.B) <= 48) ink++;
                }
                return ink;
            }
        }

        private static Color ButtonFill(BrandButton button)
        {
            Color fill, text, edge;
            Color? end;
            button.ResolveColors(out fill, out text, out edge, out end);
            return fill;
        }

        private static void VerifyOwnerContrast(bool dark)
        {
            var palette = ThemePalette.Create(dark);
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "contrast-fixture");
            Directory.CreateDirectory(root);
            using (var owner = new Window { ClientSize = new Size(840, 530), BackColor = palette.Canvas })
            using (var sql = new SqlManagerPage(owner, () => root, () => { }, palette))
            using (var download = new BundleDownloadForm(root, sqlOnly: true))
            using (var source = new BundleCloudDialog(true))
            {
                sql.Dock = DockStyle.Fill;
                owner.Controls.Add(sql);
                download.SetTheme(dark, false);
                owner.Show(); Application.DoEvents();
                typeof(SqlManagerPage).GetMethod("ShowInstalled", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(sql, new object[] { new[] { "SQL Server Management Studio 22.13.0" } });
                var installed = Field<Label>(sql, "installed");
                int normal = Ink(installed);
                var downloadButton = Field<BrandButton>(sql, "download");
                Color originalFill = ButtonFill(downloadButton);
                var downloadClosed = ModuleNavigation.ShowOwnedAsync(owner, download);
                Application.DoEvents();
                Check(!owner.Enabled && download.Enabled && normal > 0 && Ink(installed) >= normal / 2,
                    "SQL installed status retains visible palette ink behind the download window");
                Check(!downloadButton.Enabled && ButtonFill(downloadButton) == originalFill,
                    "Opening a modal keeps the owner's action color while disabling input");
                var folder = Field<TextBox>(download, "folder");
                var journal = Field<JournalTextBox>(download, "journal");
                journal.Text = "Строка журнала загрузки";
                int folderInk = Ink(folder), journalInk = Ink(journal);
                var sourceClosed = ModuleNavigation.ShowOwnedAsync(download, source);
                Application.DoEvents();
                Check(!download.Enabled && source.Enabled && Ink(installed) >= normal / 2 &&
                    Ink(folder) >= Math.Max(20, folderInk / 2) && Ink(journal) >= Math.Max(20, journalInk / 2),
                    "Folder and journal stay readable when the download window is locked");
                source.Close();
                Application.DoEvents();
                Check(sourceClosed.IsCompleted && download.Enabled && !owner.Enabled, "Closing the picker restores only its owner");
                download.Close();
                Application.DoEvents();
                Check(downloadClosed.IsCompleted && owner.Enabled && Ink(installed) >= normal / 2, "SQL owner restores controls and readable text");
                using (var modal = new BundleDownloadForm(root, sqlOnly: true))
                {
                    bool keptContrast = false;
                    modal.Shown += delegate
                    {
                        modal.BeginInvoke((MethodInvoker)delegate
                        {
                            keptContrast = !owner.Enabled && modal.Enabled && Ink(installed) >= normal / 2;
                            modal.Close();
                        });
                    };
                    ScopedDialogs.Show(owner, modal);
                    Check(keptContrast && owner.Enabled, "Synchronous modal preserves owner text ink and restores the owner");
                }
                using (var first = new Window())
                using (var second = new Window())
                {
                    var firstClosed = ModuleNavigation.ShowOwnedAsync(owner, first);
                    var secondClosed = ModuleNavigation.ShowOwnedAsync(owner, second);
                    first.Dispose();
                    Application.DoEvents();
                    Check(firstClosed.IsCompleted && !owner.Enabled, "Disposing one child cannot unlock a second active modal child");
                    second.Close();
                    Application.DoEvents();
                    Check(secondClosed.IsCompleted && owner.Enabled, "The final child restores its owner even after an out-of-order close");
                }
            }
        }

        private static void VerifyGridBatch()
        {
            using (var owner = new Window())
            using (var grid = new ServiceGrid { Dock = DockStyle.Fill, AllowUserToAddRows = false })
            {
                grid.Columns.Add("item", "Строка");
                grid.Rows.Add("Старая строка");
                owner.Controls.Add(grid);
                owner.Show();
                Application.DoEvents();
                int events = 0, frames = 0;
                grid.CurrentCellChanged += delegate { events++; };
                grid.Paint += delegate { frames++; };
                using (grid.BatchUpdate())
                {
                    grid.Rows.Clear();
                    grid.Invalidate(); grid.Update();
                    using (grid.BatchUpdate()) grid.Rows.Add("Новая строка");
                    grid.CurrentCell = grid.Rows[0].Cells[0];
                    Check(events == 0 && frames == 0, "Empty and partial table states do not reach paint or selection handlers");
                }
                grid.Update();
                Check(events == 1 && frames > 0 && (string)grid.CurrentCell.Value == "Новая строка",
                    "Selection and painting see the completed rows once the batch closes");
            }
        }

        [STAThread] private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                using (var keys = new WindowActionKeyFilter())
                using (var first = new Window())
                using (var second = new Window())
                {
                    var button = new BrandButton(); first.Controls.Add(button);
                    var checkbox = new CheckBox(); second.Controls.Add(checkbox);
                    first.Show(); second.Show(); Application.DoEvents();
                    foreach (Keys key in new[] { Keys.Enter, Keys.Space })
                    {
                        var fresh = Message.Create(button.Handle, 0x100, (IntPtr)key, IntPtr.Zero);
                        Check(!keys.PreFilterMessage(ref fresh), "Fresh action key is allowed");
                        var held = Message.Create(checkbox.Handle, 0x100, (IntPtr)key, new IntPtr(1L << 30));
                        Check(keys.PreFilterMessage(ref held), "Held action cannot confirm a different window");
                        var returned = Message.Create(button.Handle, 0x100, (IntPtr)key, new IntPtr(1L << 30));
                        Check(keys.PreFilterMessage(ref returned), "Returning to origin cannot rearm a held key");
                        var released = Message.Create(checkbox.Handle, 0x101, (IntPtr)key, IntPtr.Zero);
                        Check(!keys.PreFilterMessage(ref released), "Release clears carried key");
                        fresh = Message.Create(checkbox.Handle, 0x100, (IntPtr)key, IntPtr.Zero);
                        Check(!keys.PreFilterMessage(ref fresh), "New press works in the new window");
                        Check(!keys.PreFilterMessage(ref held), "Normal same-window key repeat allowed");
                    }
                }
                foreach (bool dark in new[] { true, false })
                using (var form = new Window())
                using (var label = new HoverFreeLabel { Text = new string('W', 200), AutoEllipsis = true, Width = 70, Height = 25 })
                using (var progress = new DownloadProgressView())
                {
                    form.BackColor = ThemePalette.Create(dark).Canvas;
                    form.Controls.Add(label); form.Show(); Application.DoEvents();
                    bool enter = false; label.MouseEnter += delegate { enter = true; };
                    using (var image = new Bitmap(100, 50)) label.DrawToBitmap(image, label.Bounds);
                    typeof(HoverFreeLabel).GetMethod("OnMouseEnter", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(label, new object[] { EventArgs.Empty });
                    Check(enter && label.AutoEllipsis, "Hover suppression preserves event and ellipsis");
                    var tooltip = typeof(Label).GetField("textToolTip", BindingFlags.NonPublic | BindingFlags.Instance);
                    if (tooltip != null && tooltip.GetValue(label) != null)
                        Check(((ToolTip)tooltip.GetValue(label)).GetToolTip(label) == "", "No internal label tooltip assigned");
                    Check(!progress.SmoothFill, "Progress uses current fraction immediately");
                }
                VerifyOwnerContrast(false);
                VerifyOwnerContrast(true);
                VerifyGridBatch();
                Check(SystemInformationReader.WindowsName("Windows 10 Pro", 26300) == "Windows 11 Pro", "Windows 11 legacy registry name");
                Check(SystemInformationReader.WindowsName("Windows 10 Pro", 19045) == "Windows 10 Pro", "Windows 10 retained");
                Check(SystemInformationReader.WindowsName("Windows Server 2025", 26100) == "Windows Server 2025", "Server name retained");
                Check(SystemInformationReader.Manufacturer("NVMe", "Micron_2450") == "Micron", "Interface is not manufacturer");
                Check(SystemInformationReader.Manufacturer("ATA", "Unknown 512") == "Не определён", "Unknown manufacturer not invented");
                int section; string value;
                Check(SystemInformationReader.TryParseHardwareLine("{\"section\":\"cpu\",\"lines\":[\"Модель: Fixture\"]}", out section, out value)
                    && section == 0 && value.Contains("Fixture"), "Processor card can be published independently");
                Check(SystemInformationReader.TryParseHardwareLine("{\"section\":\"memory\",\"lines\":[\"Объём: 24 ГБ [8+16]\"]}", out section, out value)
                    && section == 1 && value.Contains("[8+16]"), "Memory card preserves the module grouping");
                Check(SystemInformationReader.TryParseHardwareLine("{\"section\":\"disks\",\"lines\":[\"Диск: Micron_2450\",\"Производитель: NVMe\"]}", out section, out value)
                    && section == 2 && value.Contains("Производитель: Micron"), "Storage card preserves manufacturer normalization");
                Check(!SystemInformationReader.TryParseHardwareLine("unavailable", out section, out value)
                    && !SystemInformationReader.TryParseHardwareLine("{\"section\":\"bogus\",\"lines\":[\"garbage\"]}", out section, out value), "Unrecognized output cannot replace a section");
                Check(SystemInformationReader.ReadHardware(new CancellationToken(true), (i, text) =>
                    { throw new Exception("Cancelled read published hardware"); }).All(item => item == null), "Cancelled snapshot launches no query");
                int uploadBytes = 0;
                string speed = InternetSpeedCheck.Run(CancellationToken.None, text => { }, (upload, bytes, token) => {
                    if (upload) uploadBytes = bytes;
                    return new InternetSpeedCheck.Measurement { Bytes = upload ? bytes : bytes == 0 ? 0 : 100000, Milliseconds = bytes == 0 ? 40 : 10000 };
                });
                Check(uploadBytes < 4000000 && uploadBytes >= 8192, "Slow connection uses smaller upload");
                Check(speed.Contains("0,1") || speed.Contains("0.1"), "Speed uses actual transferred bytes, not requested size");
                string root = Path.Combine(Path.GetTempPath(), "bars-audit-fix-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var journal = new LibraryJournal(root, LibraryOperation.Install, new[] { "fixture" });
                    using (var locked = new FileStream(journal.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    { try { journal.Append("first-failed"); } catch (IOException) { } }
                    journal.Append("second-success");
                    string saved = File.ReadAllText(journal.FilePath);
                    Check(saved.Contains("first-failed") && saved.Contains("second-success"), "Append after failed write recovers both lines");
                    Check(Directory.GetFiles(Path.GetDirectoryName(journal.FilePath), "*.tmp").Length == 0, "No journal recovery staging left");
                }
                finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
                foreach (bool dark in new[] { true, false })
                using (var form = new SystemInformationForm())
                {
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    form.SetTheme(dark, false); form.Show(); Application.DoEvents();
                    var initialDeadline = DateTime.UtcNow.AddSeconds(25);
                    while (Field<bool>(form, "reading") && DateTime.UtcNow < initialDeadline) { Application.DoEvents(); Thread.Sleep(10); }
                    var read = (Task)typeof(SystemInformationForm).GetMethod("Read", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, null);
                    Check(!Field<BrandButton>(form, "save").Enabled, "No mixed report during refresh");
                    var until = DateTime.UtcNow.AddSeconds(25);
                    while (!read.IsCompleted && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(10); }
                    Check(read.IsCompleted && !read.IsFaulted, "Hardware refresh completes");
                    Check(Field<string[]>(form, "reportSections").All(item => !String.IsNullOrWhiteSpace(item)), "Complete coherent report snapshot");
                    using (var image = new Bitmap(form.Width, form.Height))
                    { form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "system-fixed-" + dark + ".png")); }
                    Check(Field<BrandButton>(form, "save").Enabled, "Save restored after reading");
                }
                Console.WriteLine("PASS " + checks + " audit fixes: keyboard, hover, progress, OS/disk metadata, report snapshots, slow link, journal recovery, both themes");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
