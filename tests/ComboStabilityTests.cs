using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class ComboStabilityTests
    {
        private const int MouseDown = 0x0201, MouseUp = 0x0202, DoubleClick = 0x0203;
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr key, IntPtr point);
        [DllImport("user32.dll")] private static extern IntPtr SetMessageExtraInfo(IntPtr info);
        [DllImport("user32.dll")] private static extern int GetMessageTime();

        private sealed class PackageWindow : BarsPackagesForm
        {
            private readonly bool services;
            internal bool BlockNextRead;
            internal int Reads;
            internal PackageWindow(bool services, string source) : base(services, source) { this.services = services; }

            protected override IEnumerable<string> ReadLocalPackagePaths(string path, CancellationToken token)
            {
                Interlocked.Increment(ref Reads);
                if (BlockNextRead)
                {
                    BlockNextRead = false;
                    if (!token.WaitHandle.WaitOne(5000))
                        throw new TimeoutException("Test did not cancel its blocked catalog read.");
                    token.ThrowIfCancellationRequested();
                }
                return BarsPackagePaths.LocalFiles(path, services, token);
            }
        }

        private static IEnumerable<Control> Children(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control descendant in Children(child)) yield return descendant;
            }
        }

        private static void Check(bool success, string scenario)
        {
            if (!success) throw new InvalidOperationException(scenario);
        }

        private static void Press(BrandComboBox combo, int message, bool touch)
        {
            int position = (combo.ClientSize.Height / 2 << 16) | (combo.ClientSize.Width - 6);
            IntPtr previous = SetMessageExtraInfo(touch ? (IntPtr)unchecked((int)0xFF515780) : IntPtr.Zero);
            try
            {
                SendMessage(combo.Handle, message, (IntPtr)1, (IntPtr)position);
                SendMessage(combo.Handle, MouseUp, IntPtr.Zero, (IntPtr)position);
            }
            finally { SetMessageExtraInfo(previous); }
        }

        private static ServiceGrid PopupList(BrandComboBox combo, FieldInfo popupField)
        {
            var popup = (ToolStripDropDown)popupField.GetValue(combo);
            return popup.Items.OfType<ToolStripControlHost>().SelectMany(item => Children(item.Control)).OfType<ServiceGrid>().Single();
        }

        private static void Choose(BrandComboBox combo, int row, FieldInfo popupField)
        {
            combo.DroppedDown = true;
            var list = PopupList(combo, popupField);
            typeof(DataGridView).GetMethod("OnCellClick", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(list, new object[] { new DataGridViewCellEventArgs(0, row) });
        }

        private static void PumpUntil(Func<bool> done, string message)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!done() && timer.ElapsedMilliseconds < 5000)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            Check(done(), message);
        }

        private static void CheckPackageTransitions(string fixture, bool services, bool dark, FieldInfo popupField)
        {
            const BindingFlags access = BindingFlags.Instance | BindingFlags.NonPublic;
            using (var form = new PackageWindow(services, fixture))
            {
                form.SetTheme(dark, false);
                var operation = typeof(BarsPackagesForm).GetField("operation", access);
                typeof(BarsPackagesForm).GetField("bundleRoot", access).SetValue(form, fixture);
                Func<bool> idle = () => operation.GetValue(form) == null;
                form.Show();
                PumpUntil(() => form.Reads > 0 && idle(), "Initial catalog did not finish");
                var combo = Children(form).OfType<BrandComboBox>().Single();
                var grid = Children(form).OfType<ServiceGrid>().Single();
                var cancel = Children(form).OfType<BrandButton>().Single(button => button.Text == "Отменить");
                var scan = Children(form).OfType<BrandButton>().Single(button => button.Text == "Проверить в сети");
                var progress = Children(form).OfType<DownloadProgressView>().Single();
                var originalRow = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault();
                Check(originalRow != null, "Catalog fixture must show at least one row.");
                var originalBounds = cancel.Bounds;
                int flashes = 0, brokenFrames = 0, popupChanges = 0;
                foreach (var control in new Control[] { combo, scan, cancel })
                    control.EnabledChanged += delegate { flashes++; };
                progress.Paint += delegate
                {
                    if (progress.Snapshot.Complete && cancel.Enabled) brokenFrames++;
                };
                combo.SelectedIndexChanged += delegate { if (combo.DroppedDown) popupChanges++; };

                int reads = form.Reads;
                Choose(combo, 1, popupField);
                Check(!cancel.Enabled && scan.Enabled && combo.Enabled, form.Text + " flashed on commit");
                PumpUntil(idle, "Fast source switch did not finish");
                Application.DoEvents();
                Check(flashes == 0 && brokenFrames == 0 && popupChanges == 0 && combo.SelectedIndex == 1 &&
                    cancel.Bounds == originalBounds && form.Reads == reads + 1 && progress.Snapshot.Complete,
                    form.Text + " published a busy frame for a quick source switch");

                Choose(combo, 1, popupField);
                Application.DoEvents();
                Check(form.Reads == reads + 1 && idle() && flashes == 0, form.Text + " checked the same source again");

                form.BlockNextRead = true;
                Choose(combo, 0, popupField);
                Check(!cancel.Enabled && !idle(), "The button must wait while a real read is already running");
                PumpUntil(() => cancel.Enabled, "A long source change must allow cancellation");
                Check(!progress.Snapshot.Complete && !scan.Enabled && cancel.Bounds == originalBounds &&
                    originalRow == grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(),
                    "A long source change must preserve the preceding rows and button positions");
                cancel.PerformClick();
                PumpUntil(idle, "Cancelling a source change did not release its pending read");
                Check(!cancel.Enabled && progress.Snapshot.Cancelled && scan.Enabled && combo.Enabled && combo.SelectedIndex == 1 &&
                    brokenFrames == 0 && popupChanges == 0 && originalRow == grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(),
                    "Cancel must restore the previous source and table");
                Console.WriteLine("PASS {0}: quick choice, repeated choice, long read and cancel, dark={1}", form.Text, dark);
            }
        }

        private static void CheckPassiveSelection(Form form, BrandComboBox combo, FieldInfo popupField)
        {
            int oldIndex = combo.SelectedIndex;
            int nextIndex = oldIndex == 0 ? 1 : 0;
            var buttons = Children(form).OfType<BrandButton>().Where(button => button.Visible).ToArray();
            var states = buttons.ToDictionary(button => button, button => button.Enabled);
            var positions = buttons.ToDictionary(button => button, button => button.Bounds);
            var transitions = buttons.ToDictionary(button => button, button => 0);
            EventHandler observe = (sender, args) => transitions[(BrandButton)sender]++;
            foreach (var button in buttons) button.EnabledChanged += observe;
            try
            {
                Choose(combo, nextIndex, popupField);
                Application.DoEvents();
                Check(combo.SelectedIndex == nextIndex && !combo.DroppedDown, form.Text + " did not commit its selection");
                foreach (var button in buttons)
                    Check(button.Bounds == positions[button] &&
                        transitions[button] == (states[button] == button.Enabled ? 0 : 1),
                        form.Text + " flashed or moved a button during selection: " + button.AccessibleName + " " +
                        button.Text + ", bounds " + positions[button] + " → " + button.Bounds +
                        ", enabled " + states[button] + " → " + button.Enabled + ", events " + transitions[button]);
            }
            finally
            {
                foreach (var button in buttons) button.EnabledChanged -= observe;
            }
        }

        private static void CheckRapidInput(ThemePalette palette, FieldInfo popupField)
        {
            foreach (ComboBoxStyle style in new[] { ComboBoxStyle.DropDownList, ComboBoxStyle.DropDown })
            using (var form = new Form { ClientSize = new Size(460, 360) })
            using (var combo = new BrandComboBox
            {
                Palette = palette, UseManagedPopup = true, DropDownStyle = style,
                Location = new Point(24, 24), Width = 260, MaxDropDownItems = 6
            })
            {
                combo.Items.AddRange(Enumerable.Range(0, 40).Select(i => "Пункт " + i).Cast<object>().ToArray());
                combo.SelectedIndex = 0;
                int commits = 0;
                combo.SelectionChangeCommitted += delegate { commits++; };
                form.Controls.Add(combo);
                form.Show();
                Application.DoEvents();

                foreach (bool touch in new[] { false, true })
                {
                    Press(combo, MouseDown, touch);
                    Check(combo.DroppedDown, "A press opens the dropdown immediately.");
                    Press(combo, DoubleClick, touch);
                    Check(!combo.DroppedDown, "The second fast press closes the dropdown once.");
                    Press(combo, DoubleClick, touch);
                    Check(combo.DroppedDown, "The double-click message opens a closed dropdown.");
                    Press(combo, MouseDown, touch);
                    Check(!combo.DroppedDown && combo.SelectedIndex == 0 && commits == 0,
                        "A rapid open/close sequence does not choose an item.");
                }

                var dismissTime = typeof(BrandComboBox).GetField("ownerDismissMessageTime", BindingFlags.Instance | BindingFlags.NonPublic);
                dismissTime.SetValue(combo, (int?)GetMessageTime());
                Press(combo, MouseDown, false);
                Check(!combo.DroppedDown, "The press which already dismissed the popup does not reopen it.");
                dismissTime.SetValue(combo, (int?)unchecked(GetMessageTime() - 1));
                Press(combo, DoubleClick, true);
                Check(combo.DroppedDown, "A later press is not swallowed by an earlier dismissal.");
                Application.DoEvents();

                var list = PopupList(combo, popupField);
                var wheel = typeof(Control).GetMethod("OnMouseWheel", BindingFlags.Instance | BindingFlags.NonPublic);
                wheel.Invoke(list, new object[] { new HandledMouseEventArgs(MouseButtons.None, 0, 12, 12, -120) });
                int afterWheel = list.FirstDisplayedScrollingRowIndex;
                Check(afterWheel > 0 && combo.DroppedDown && commits == 0, "Mouse wheel scrolls without committing.");
                var start = new Point(12, 56);
                list.TouchMouse(MouseDown, start, true);
                list.TouchPan(start, true, false);
                list.TouchPan(new Point(12, -95), false, true);
                list.TouchMouse(MouseUp, new Point(12, -95), true);
                int afterSwipe = list.FirstDisplayedScrollingRowIndex;
                Check(afterSwipe > afterWheel && combo.DroppedDown && commits == 0, "A swipe scrolls without selecting.");

                var rect = list.GetRowDisplayRectangle(afterSwipe, false);
                var tap = new Point(14, rect.Top + rect.Height / 2);
                list.TouchMouse(DoubleClick, tap, true);
                list.TouchMouse(MouseUp, tap, true);
                Check(!combo.DroppedDown && combo.SelectedIndex == afterSwipe && commits == 1, "A tap selects the visible row once.");
                Press(combo, MouseDown, false);
                Check(combo.DroppedDown, "The dropdown reopens immediately after a tap.");
                list = PopupList(combo, popupField);
                var click = typeof(DataGridView).GetMethod("OnCellClick", BindingFlags.Instance | BindingFlags.NonPublic);
                click.Invoke(list, new object[] { new DataGridViewCellEventArgs(0, afterSwipe + 1) });
                Check(!combo.DroppedDown && combo.SelectedIndex == afterSwipe + 1 && commits == 2,
                    "A mouse click selects the clicked row once.");
            }
        }

        [STAThread]
        private static int Main()
        {
            int count = 0, managed = 0, native = 0;
            var popupField = typeof(BrandComboBox).GetField("managedPopup", BindingFlags.Instance | BindingFlags.NonPublic);
            string fixture = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "combo-fixture");
            try
            {
                Directory.CreateDirectory(fixture);
                string executable = Path.Combine(fixture, "Bars.Fixture.exe");
                using (var stub = new BinaryWriter(File.Create(executable)))
                {
                    stub.BaseStream.SetLength(BarsReleaseCatalog.MinimumProgramBytes);
                    stub.Write((ushort)0x5a4d);
                    stub.BaseStream.Position = 60;
                    stub.Write(64);
                    stub.Write(0x4550);
                }
                string archive = Path.Combine(fixture, "Bars.Fixture.Service.zip");
                if (!File.Exists(archive))
                    using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
                    using (var content = new StreamWriter(zip.CreateEntry("fixture.txt").Open()))
                        content.WriteLine("Inert catalog fixture");
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                foreach (bool dark in new[] { false, true })
                {
                    var colors = ThemePalette.Create(dark);
                    CheckRapidInput(colors, popupField);
                    CheckPackageTransitions(fixture, false, dark, popupField);
                    CheckPackageTransitions(fixture, true, dark, popupField);
                    var dates = new List<LogDateFolder> { new LogDateFolder { Name = "2026.11.04", Date = DateTime.Today } };
                    Func<Form>[] factories = {
                        () => new MainForm(null, true),
                        () => new LogArchiveDialog(colors, "Fixture", dates, DateTime.Today),
                        () => new PackageWindow(false, fixture),
                        () => new PackageWindow(true, fixture),
                        () => new ToolsDeploymentForm(true),
                        () => new TimeZoneDialog(colors),
                        () => new SqlBackupEditor(dark, sampleDatabases: true),
                        () => new ServiceAccountDialog(colors, ServiceInstallProfile.Default(Path.Combine(fixture, "Service.exe")), false)
                    };
                    foreach (var factory in factories)
                    using (Form form = factory())
                    {
                        var module = form as ManagerModuleForm;
                        if (module != null) module.SetTheme(dark, false);
                        var services = form as MainForm;
                        if (services != null) services.SetTheme(dark, false);
                        form.Show();
                        Application.DoEvents();
                        foreach (var combo in Children(form).OfType<BrandComboBox>().Where(c => c.Visible && c.Enabled && c.Items.Count > 0))
                        {
                            var bounds = combo.Bounds;
                            var parent = combo.Parent.Bounds;
                            int index = combo.SelectedIndex;
                            for (int i = 0; i < 5; i++)
                            {
                                combo.DroppedDown = true;
                                Application.DoEvents();
                                if (!combo.DroppedDown)
                                    throw new InvalidOperationException("Dropdown did not open: " + form.Text + " / " + dark);
                                if (combo.UseManagedPopup)
                                {
                                    var popup = (ToolStripDropDown)popupField.GetValue(combo);
                                    var list = popup == null ? null : popup.Items.OfType<ToolStripControlHost>()
                                        .SelectMany(item => Children(item.Control)).OfType<ServiceGrid>().SingleOrDefault();
                                    if (list == null || !list.TouchScrollingEnabled ||
                                        list.DefaultCellStyle.SelectionBackColor != combo.Palette.RowSelection)
                                        throw new InvalidOperationException("Dropdown must use the themed touch list: " + form.Text);
                                }
                                combo.DroppedDown = false;
                                Application.DoEvents();
                                if (combo.DroppedDown || combo.Bounds != bounds || combo.Parent.Bounds != parent || combo.SelectedIndex != index)
                                    throw new InvalidOperationException("Dropdown close changed geometry or selection: " + form.Text);
                                count++;
                            }
                            if (!(form is PackageWindow) && combo.Items.Count > 1)
                                CheckPassiveSelection(form, combo, popupField);
                            if (combo.UseManagedPopup) managed++;
                            else native++;
                        }
                        form.Close();
                    }
                }
                if (native != 0) throw new InvalidOperationException("A service or module selector opened a native list.");
                Console.WriteLine("PASS: {0} dropdown cycles, {1} themed lists, {2} native controls, and rapid mouse/touch, selection and scrolling checks in both themes.", count, managed, native);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
