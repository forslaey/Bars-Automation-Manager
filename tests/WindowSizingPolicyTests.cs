using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class WindowSizingPolicyTests
    {
        private const int Style = -16, ThickFrame = 0x40000, MaximizeBox = 0x10000;
        private const int Command = 0x112, HitTest = 0x84, CaptionDoubleClick = 0xa3;
        private const int SizeCommand = 0xF000, Minimize = 0xF020, Maximize = 0xF030, Restore = 0xF120;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowStyle(IntPtr window, int index);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr first, IntPtr second);

        [STAThread]
        private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                foreach (bool dark in new[] { false, true }) CheckWindows(dark);
                Console.WriteLine("PASS: native command, title double-click, minimize/restore and portrait checks on 24 window types in both themes.");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        private static void CheckWindows(bool dark)
        {
            var colors = ThemePalette.Create(dark);
            string agentFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "window-policy-agent");
            Directory.CreateDirectory(agentFolder);
            File.WriteAllText(Path.Combine(agentFolder, "appsettings.json"),
                "{\"BarsDbConnectionString\":\"Server=TEST;Database=Bars;Integrated Security=true\"}");
            string executable = Path.Combine(agentFolder, "Bars.Access.Service.exe");
            Func<Form>[] windows =
            {
                () => new ManagerHub(),
                () => new MainForm(null, true),
                () => new LibraryManagerForm(true),
                () => new InitialSystemSettingsForm(true),
                () => new SoftwareManagerForm(true),
                () => new ToolsDeploymentForm(true),
                () => new SqlModuleForm(),
                () => new MonitorWindow(dark),
                () => new BrandPathDialog("Выбрать папку", Path.GetTempPath(), null, null, null, true, false, false),
                () => ManagerUpdates.CreateReleaseNotes(SystemFonts.MessageBoxFont, colors,
                    new Version(1, 11, 86), "Тестовый текст списка изменений."),
                () => new TenantHostsDialog(colors, _ => { }),
                () => new SqlBackupEditor(dark, true),
                () => new TimeZoneDialog(colors),
                () => new WallpaperForm(colors),
                () => new WindowsFeaturesForm(true),
                () => new BarsSqlDialog(colors, null, new[] { new BarsSqlConfiguration.Target("Пакет Барса", "", null) },
                    services: true, initialPassword: () => null),
                () => new ServiceSqlDialog(colors, null, executable, ServiceSqlConfiguration.Open(executable)),
                () => new ServiceToolsWindow(colors, _ => false, () => { }),
                () => new BundleDownloadForm(),
                () => new BundleCloudDialog(true),
                () => new BundleCloudDialog(false),
                () => new BundleDifferencesForm(new BundleDifferenceItem[0]),
                () => new BrandMessageDialog("Тест", "Обновление программы", MessageBoxButtons.OK,
                    MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, colors),
                () => new AboutDialog(colors, null)
            };
            foreach (var make in windows)
            using (var form = make())
            {
                var module = form as ManagerModuleForm;
                if (module != null) module.SetTheme(dark, false);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents();
                string title = form.Text;
                int style = GetWindowStyle(form.Handle, Style);
                Check((style & ThickFrame) == 0, title + " has no native resizing frame");
                Check((style & MaximizeBox) == 0 && !form.MaximizeBox, title + " has no maximize button");
                var initial = form.Bounds;
                var point = new IntPtr(((initial.Left + 1) & 0xffff) | (((initial.Top + 1) & 0xffff) << 16));
                long hit = SendMessage(form.Handle, HitTest, IntPtr.Zero, point).ToInt64();
                Check(hit < 10 || hit > 17, title + " has no drag resize at its corner");
                SendMessage(form.Handle, Command, new IntPtr(SizeCommand), IntPtr.Zero);
                Check(form.Bounds == initial, title + " ignores the Size command");
                SendMessage(form.Handle, Command, new IntPtr(Maximize), IntPtr.Zero);
                Check(!IsZoomed(form.Handle) && form.Bounds == initial, title + " rejects Windows maximize");
                SendMessage(form.Handle, CaptionDoubleClick, new IntPtr(2), point);
                Check(!IsZoomed(form.Handle) && form.Bounds == initial, title + " rejects a title double-click");
                if (form.MinimizeBox)
                {
                    SendMessage(form.Handle, Command, new IntPtr(Minimize), IntPtr.Zero);
                    Check(IsIconic(form.Handle), title + " supports minimizing");
                    SendMessage(form.Handle, Command, new IntPtr(Restore), IntPtr.Zero);
                    Application.DoEvents();
                    Check(!IsIconic(form.Handle) && !IsZoomed(form.Handle) && form.Size == initial.Size,
                        title + " returns to normal from minimized");
                }
                if (form is AboutDialog) CheckPortrait(form, dark);
                form.Close();
            }
        }

        private static System.Collections.Generic.IEnumerable<Control> Descendants(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (Control nested in Descendants(child)) yield return nested;
            }
        }

        private static void CheckPortrait(Form form, bool dark)
        {
            var picture = Descendants(form).OfType<PictureBox>().Single(p => p.AccessibleName == "Портрет Полины");
            var portrait = (Bitmap)picture.Image;
            const int headroom = 35;
            Check(portrait.Height < 1.45 * portrait.Width &&
                portrait.GetPixel(portrait.Width / 2, 0).A == 0 &&
                portrait.GetPixel(portrait.Width / 2, headroom).A == 255 &&
                portrait.GetPixel(portrait.Width / 2, headroom).GetBrightness() > 0.7F &&
                portrait.GetPixel(0, portrait.Height / 2).A == 0 &&
                portrait.GetPixel(portrait.Width / 2, portrait.Height - 1).A == 0,
                "The restored crown has visible background above it and the outside edges fade");
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "about-dark.png" : "about-light.png"));
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
