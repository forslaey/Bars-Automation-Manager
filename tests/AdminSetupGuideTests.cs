using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class AdminSetupGuideTests
    {
        private const long Boot = 638900000000000000;
        private const long NextBoot = Boot + TimeSpan.TicksPerHour;
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr context, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        private static void Check(bool result, string detail)
        {
            if (!result) throw new InvalidOperationException(detail);
        }

        private static Dictionary<string, string> Sample(bool applied, long boot)
        {
            var values = InitialSystemSettings.AdminPolicies.ToDictionary(p => "admin." + p.Name, p => InitialSystemSettings.Value(p.Bars));
            if (!applied) values["admin.EnableLUA"] = "1";
            values["admin.Boot"] = boot.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return values;
        }

        private static void Flow(string path)
        {
            var guide = new AdminSetupGuide(path);
            Check(!guide.HasCue && !guide.TakeReward(), "Unknown settings must remain quiet.");
            guide.Observe(Sample(true, Boot));
            Check(!guide.HasCue && !guide.TakeReward(), "Already applied at startup must remain quiet.");
            guide.Observe(Sample(false, Boot));
            Check(guide.HasCue, "A confirmed unapplied setting must be highlighted.");
            guide.BeginWrite();
            Check(!guide.HasCue, "The hint must pause while the operation runs.");
            guide.AwaitRestart(Boot, false);
            guide.EndWrite();
            var resumed = new AdminSetupGuide(path);
            resumed.Observe(Sample(true, Boot));
            Check(resumed.State == AdminSetupState.RestartPending && !resumed.HasCue && !resumed.TakeReward(),
                "A new process in the same Windows boot must not count as restart.");
            resumed.Observe(Sample(true, NextBoot));
            Check(resumed.State == AdminSetupState.Applied && !resumed.TakeReward(),
                "A cancelled or unverified change must not celebrate.");
            guide = new AdminSetupGuide(path);
            guide.AwaitRestart(Boot, true);
            guide = new AdminSetupGuide(path);
            guide.Observe(AdminSetupGuide.AdminValues(null));
            Check(!guide.HasCue && !guide.TakeReward() && File.Exists(path), "An unavailable read must preserve pending restart.");
            guide.Observe(Sample(true, NextBoot));
            Check(!guide.TakeReward() && !File.Exists(path), "Startup after reboot must never celebrate a previous session write.");
            guide = new AdminSetupGuide(path);
            guide.Observe(Sample(true, NextBoot));
            Check(!guide.TakeReward(), "Application restart must not repeat success.");
            guide.AwaitRestart(Boot, true);
            guide.Observe(Sample(false, NextBoot));
            Check(guide.HasCue && !guide.TakeReward() && !File.Exists(path), "Failed verification after reboot must invite retry.");
            var check = new LibraryInstallResult { ExitCode = 0, Message = "Boot=" + Boot + "\r\nEnableLUA=1" };
            Check(AdminSetupGuide.BootFrom(AdminSetupGuide.AdminValues(check)) == Boot, "Individual query keys must be normalized.");
        }

        private static IEnumerable<Control> Descendants(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }

        private static void Pump(int milliseconds)
        {
            var until = System.Diagnostics.Stopwatch.StartNew();
            while (until.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(15); }
        }

        private static void Capture(Form window, string path)
        {
            window.Refresh();
            using (var bitmap = new Bitmap(window.Width, window.Height))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    var dc = graphics.GetHdc();
                    try { Check(PrintWindow(window.Handle,dc,2), "Native screenshot failed."); }
                    finally { graphics.ReleaseHdc(dc); }
                }
                bitmap.Save(path);
            }
        }

        private static LibraryInstallResult Query(bool applied, string group)
        {
            bool prefixed = group == "quick" || group == "quick-profile";
            var values = Sample(applied, Boot);
            return new LibraryInstallResult { ExitCode = 0, Message = String.Join("\r\n",
                values.Select(item => (prefixed ? item.Key : item.Key.Substring(6)) + "=" + item.Value)) };
        }

        private static void NavigateAfterCancellation(string path)
        {
            var guide = new AdminSetupGuide(path, () => new LibraryInstallResult { ExitCode = 1, Message = "Fixture: delayed status unavailable" });
            guide.Observe(Sample(false, Boot));
            var startup = System.Threading.Tasks.Task.FromResult(StartupSettingsSnapshot.Capture(group => Query(false, group)));
            ManagerHub hub = null;
            using (var context = new ManagerApplicationContext(() => hub = new ManagerHub(null, guide, startup)))
            {
                context.OpenModule(typeof(InitialSystemSettingsForm), () => new InitialSystemSettingsForm(
                    querySettings: group => System.Threading.Tasks.Task.FromResult(Query(false, group)),
                    startupSettings: startup, adminGuide: guide));
                var settings = (InitialSystemSettingsForm)context.CurrentWindow;
                var buttons = Descendants(settings).OfType<BrandButton>().ToDictionary(button => button.Text);
                var cardButton = Descendants(hub).OfType<BrandButton>().Single(button => button.Text == "Открыть настройки");
                var table = Descendants(settings).OfType<DataGridView>().Single();
                Pump(170);
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    buttons["Применить"].PerformClick();
                    Pump(100);
                    var pending = settings.OwnedForms.OfType<BrandMessageDialog>().SingleOrDefault(dialog => dialog.Visible);
                    Check(pending != null && !settings.Enabled, "An explicit Apply must create one owned confirmation.");
                    if (attempt % 2 == 0)
                    {
                        Descendants(pending).OfType<BrandButton>().Single(button => button.DialogResult == DialogResult.No).PerformClick();
                        Pump(30);
                        if (context.CurrentWindow != hub) buttons["В меню"].PerformClick();
                    }
                    else context.ShowHub();
                    Pump(100);
                    Check(context.CurrentWindow == hub && guide.HasCue, "Cancellation/return must keep the launcher and the prior confirmed cue.");
                    Check(pending.IsDisposed && settings.Enabled, "Returning to the launcher must dispose the old confirmation.");
                    if (attempt % 2 == 0) cardButton.PerformClick();
                    else ClickCardSurface(cardButton.Parent.Parent);
                    Pump(110);
                    Check(context.CurrentWindow == settings && settings.Visible && settings.Enabled && settings.ActiveControl == table &&
                        !settings.OwnedForms.OfType<BrandMessageDialog>().Any(dialog => dialog.Visible),
                        "Reopening from the same card must focus the table without replaying Apply.");
                }

                guide.BeginWrite();
                settings.LeaveForLauncher();
                context.ShowHub();
                Check(!guide.HasCue, "In-flight action must pause the cue.");
                var completion = guide.EndWrite();
                Pump(180);
                Check(completion.IsCompleted && guide.HasCue, "Cue must recover after a cancelled in-flight operation and an unavailable read.");
                Check(!File.Exists(path) && !guide.TakeReward(), "Cancelled confirmations must not record a write or celebrate.");
            }
        }


        private static void ClickCardSurface(Control card)
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var input = new MouseEventArgs(MouseButtons.Left, 1, 16, 16, 0);
            typeof(Control).GetMethod("OnMouseDown", flags).Invoke(card, new object[] {input});
            typeof(Control).GetMethod("OnMouseUp", flags).Invoke(card, new object[] {input});
        }

        private static bool LooksLikeOrange(Color color, bool dark)
        {
            return dark ? color.R >= 235 && color.G >= 110 && color.G <= 180 && color.B >= 45 && color.B <= 95 :
                color.R >= 140 && color.R <= 180 && color.G >= 50 && color.G <= 95 && color.B <= 36;
        }

        private static void VerifyPaint(ManagerHub hub, InitialSystemSettingsForm module, string output, string theme, bool dark)
        {
            var card = Descendants(hub).OfType<BrandButton>().Single(button => button.Text == "Открыть настройки").Parent.Parent;
            var corner = card.PointToScreen(Point.Empty);
            var hubOrigin = hub.Location;
            int x = corner.X - hubOrigin.X, y = corner.Y - hubOrigin.Y;
            using (var shot = new Bitmap(Path.Combine(output, "admin-hub-" + theme + ".png")))
            {
                int center = x + card.Width / 2;
                Check(Enumerable.Range(Math.Max(0, y - 53), Math.Min(50, y)).Any(row =>
                    LooksLikeOrange(shot.GetPixel(center, row), dark)), "The launcher arrow must stay centered.");
                Check(shot.GetPixel(x + 12, y + 20) == shot.GetPixel(x + 30, y + 20),
                    "The dashed outline must leave the same background inside and outside the inner layout.");
            }
            var table = Descendants(module).OfType<DataGridView>().Single();
            var tableOrigin = table.PointToScreen(Point.Empty) - new Size(module.Location);
            using (var shot = new Bitmap(Path.Combine(output, "admin-row-" + theme + ".png")))
            {
                int pixels = 0;
                for (int xx = tableOrigin.X + 15; xx < tableOrigin.X + 70; xx++)
                    for (int yy = tableOrigin.Y + 4; yy < tableOrigin.Y + table.ColumnHeadersHeight - 3; yy++)
                        if (LooksLikeOrange(shot.GetPixel(xx, yy), dark)) pixels++;
                Check(pixels == 0, "Primary settings must show a dashed row without an arrow in the header.");
            }
        }

        private static void Visuals(string path)
        {
            string output = AppDomain.CurrentDomain.BaseDirectory;
            foreach (bool dark in new[] {true, false})
            {
                string theme = dark ? "dark" : "light";
                var guide = new AdminSetupGuide(path);
                guide.Observe(Sample(false, Boot));
                using (var hub = new ManagerHub(null, guide))
                using (var module = new InitialSystemSettingsForm(previewMode: true, adminGuide: guide))
                {
                    hub.SetTheme(dark, false); hub.Show(); hub.Activate(); Pump(230);
                    Capture(hub, Path.Combine(output, "admin-hub-" + theme + ".png"));
                    hub.Hide();
                    module.SetTheme(dark,false); module.Show(); module.Activate(); Pump(230);
                    Capture(module, Path.Combine(output, "admin-row-" + theme + ".png"));
                    VerifyPaint(hub, module, output, theme, dark);
                    var table = Descendants(module).OfType<DataGridView>().Single();
                    var click = typeof(DataGridView).GetMethod("OnCellClick", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic);
                    click.Invoke(table, new object[] {new DataGridViewCellEventArgs(0,0)});
                    Pump(150);
                    Capture(module, Path.Combine(output, "admin-apply-" + theme + ".png"));
                    var foreground = module.ActiveControl;
                    guide.Observe(Sample(true, Boot));
                    guide.VerifiedWithoutRestart(true);
                    Pump(130);
                    var splash = module.OwnedForms.OfType<AdminSuccessSplash>().SingleOrDefault();
                    Check(splash != null && splash.Visible && module.ContainsFocus && !splash.ContainsFocus, "Splash must leave focus in its owner.");
                    Check(splash.Controls.Count == 0 &&
                        SendMessage(splash.Handle, 0x84, IntPtr.Zero, IntPtr.Zero).ToInt32() == -1, "Splash must pass mouse hit tests through.");
                    Check(foreground == module.ActiveControl && splash.AccessibleName == AdminSuccessSplash.Caption, "Splash must leave the active control in place.");
                    Capture(splash, Path.Combine(output, "admin-success-" + theme + ".png"));
                    Pump(2150);
                    Check(splash.IsDisposed && !guide.TakeReward(), "Splash must close by itself and show once.");
                }
            }
        }

        [STAThread]
        private static void Main()
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // This harness pumps messages manually; its dispatcher must outlive each fixture form.
            WindowsFormsSynchronizationContext.AutoInstall = false;
            using (var dispatcher = new Control())
            {
            var dispatcherHandle = dispatcher.Handle;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            string dir = Path.Combine(Path.GetTempPath(), "bars-admin-guide-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, AdminSetupGuide.RestartFile);
                Flow(path);
                NavigateAfterCancellation(path);
                Visuals(path);
                Console.WriteLine("PASS: admin guide states, cancellation and repeated launcher entry, card and row pixels, reboot verification and splash in both themes.");
            }
            finally { Directory.Delete(dir, true); }
            }
        }
    }
}
