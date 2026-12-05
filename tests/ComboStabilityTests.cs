using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class ComboStabilityTests
    {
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
                                        list.DefaultCellStyle.SelectionBackColor != combo.Palette.Selection)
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
                Console.WriteLine("PASS: {0} dropdown cycles; {1} themed touch lists, {2} native dropdown controls across both themes.", count, managed, native);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
