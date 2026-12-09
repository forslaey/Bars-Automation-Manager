using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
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
            internal PackageWindow(bool services, string source) : base(services, source) { }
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
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                foreach (bool dark in new[] { false, true })
                {
                    var colors = ThemePalette.Create(dark);
                    CheckRapidInput(colors, popupField);
                    var dates = new List<LogDateFolder> { new LogDateFolder { Name = "2026.11.04", Date = DateTime.Today } };
                    Func<Form>[] factories = {
                        () => new MainForm(null, true),
                        () => new LogArchiveDialog(colors, "Fixture", dates, DateTime.Today),
                        () => new PackageWindow(false, fixture),
                        () => new PackageWindow(true, fixture),
                        () => new ToolsDeploymentForm(true),
                        () => new TimeZoneDialog(colors),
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
