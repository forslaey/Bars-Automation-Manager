using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class ServiceToolsWindowTests
    {
        [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
        [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length != 0 && args[0] == "--password-stdin")
            {
                using (var input = Console.OpenStandardInput())
                using (var received = new MemoryStream())
                {
                    input.CopyTo(received);
                    byte[] expected = System.Text.Encoding.UTF8.GetBytes("  Тест ключа  \n");
                    if (!expected.SequenceEqual(received.ToArray())) return 100;
                    if (args.Length == 2 && args[1] == "--check-password") return 0;
                    if (args.Length != 1) return 64;
                    string marker = Assembly.GetExecutingAssembly().Location + ".started";
                    File.WriteAllText(marker + ".tmp", "started");
                    File.Move(marker + ".tmp", marker);
                    return 0;
                }
            }
            if (args.Length == 3 && args[0] == "--installer-fixture")
            {
                File.WriteAllText(args[1], "ready");
                var elapsed = Stopwatch.StartNew();
                while (!File.Exists(args[2]) && elapsed.Elapsed < TimeSpan.FromSeconds(15)) Thread.Sleep(20);
                return File.Exists(args[2]) ? 0 : 1;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                string messageOne = ServiceToolsShortcut.ExitMessage(1);
                Check(!messageOne.Contains("код 1") && messageOne.Contains("Возможно, антивирус") && !ServiceToolsShortcut.ExitMessage(37).Contains("антивирус"), "Antivirus hint is conditional and specific to code 1");
                Check(ServiceToolsShortcut.IsShortcut(Keys.Control | Keys.Shift | Keys.V), "Expected shortcut");
                Check(!ServiceToolsShortcut.IsShortcut(Keys.Control | Keys.V), "Ordinary paste");
                Check(!ServiceToolsShortcut.IsShortcut(Keys.Control | Keys.Shift | Keys.Alt | Keys.V), "Extra modifier");
                Check(ServiceToolsPassword.ReadEmbeddedVerifier() == null, "Development build has no default password");
                CheckCashDeskInput();
                string launcher = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher-fixture-" + Guid.NewGuid().ToString("N") + ".exe");
                bool missing = false, different = false;
                try { using (ServiceToolsShortcut.OpenVerifiedCashDeskLauncher(launcher)) { } }
                catch (FileNotFoundException) { missing = true; }
                try
                {
                    File.WriteAllText(launcher, "different launcher");
                    try { using (ServiceToolsShortcut.OpenVerifiedCashDeskLauncher(launcher)) { } }
                    catch (InvalidDataException) { different = true; }
                }
                finally { File.Delete(launcher); }
                Check(missing && different, "Missing and different launchers are rejected");
                string approvedWinac = Environment.GetEnvironmentVariable("BARS_TEST_APPROVED_WINAC");
                if (!String.IsNullOrEmpty(approvedWinac))
                {
                    using (ServiceToolsShortcut.OpenVerifiedCashDeskLauncher(approvedWinac)) { }
                    string previousWinac = Environment.GetEnvironmentVariable("BARS_TEST_PREVIOUS_WINAC");
                    bool previousRejected = false;
                    try { using (ServiceToolsShortcut.OpenVerifiedCashDeskLauncher(previousWinac)) { } }
                    catch (InvalidDataException) { previousRejected = true; }
                    Check(previousRejected, "The previous publisher is rejected after certificate rotation");
                }
                string signatures = Environment.GetEnvironmentVariable("BARS_LAUNCHER_SIGNATURE_FIXTURES");
                if (!String.IsNullOrEmpty(signatures))
                {
                    foreach (string version in new[] { "version-a.exe", "version-b.exe", "winac.exe" })
                        using (ServiceToolsShortcut.OpenVerifiedCashDeskLauncher(Path.Combine(signatures, version))) { }
                    foreach (string rejected in new[] { "foreign.exe", "tampered.exe", "unsigned.exe" })
                    {
                        bool blocked = false;
                        try { using (ServiceToolsShortcut.OpenVerifiedCashDeskLauncher(Path.Combine(signatures, rejected))) { } }
                        catch (InvalidDataException) { blocked = true; }
                        Check(blocked, "Signature check should reject " + rejected);
                    }
                    Console.WriteLine("PASS: launcher certificate, new versions, unsigned/wrong publisher and tampered executables");
                }
                using (var context = new ManagerApplicationContext(() => new ManagerHub()))
                using (var shortcut = new ServiceToolsShortcut(value => value == "fixture-only", value => value == "installer-fixture"))
                {
                    var hub = context.CurrentWindow;
                    context.OpenModule(typeof(LibraryManagerForm), () => new LibraryManagerForm(true));
                    var libraries = context.CurrentWindow;
                    context.OpenModule(typeof(MainForm), () => new MainForm(null, true));
                    var services = context.CurrentWindow;
                    string marker = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "installer-" + Guid.NewGuid().ToString("N"));
                    string done = marker + ".done";
                    var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                        "--installer-fixture " + LibraryPlan.Quote(marker) + " " + LibraryPlan.Quote(done));
                    var work = Task.Run(() => LibraryProcess.Run(start, _ => { }, () => false));
                    var installState = typeof(LibraryManagerForm).GetField("installing", BindingFlags.Instance | BindingFlags.NonPublic);
                    try
                    {
                        WaitFor(() => File.Exists(marker) || work.IsCompleted);
                        Check(!work.IsCompleted, "Installer fixture is running through LibraryProcess");
                        installState.SetValue(libraries, true);
                        OpenAndCheckLock(shortcut, hub);
                        DispatchShortcut(shortcut, libraries);
                        var libraryWindow = Application.OpenForms.OfType<ServiceToolsWindow>().Single();
                        Check(libraryWindow.Owner == libraries && ((LibraryManagerForm)libraries).IsInstalling,
                            "Opens over the library module while installer is running");
                        Unlock(libraryWindow);
                        libraryWindow.Close();
                        DispatchShortcut(shortcut, libraries);
                        var installerPrompt = Application.OpenForms.OfType<ServiceToolsWindow>().Single();
                        EnterPassword(installerPrompt, "installer-fixture");
                        WaitFor(() => Application.OpenForms.OfType<SoftwareManagerForm>().Any(f => f.Owner == libraries));
                        using (var installerWindow = Application.OpenForms.OfType<SoftwareManagerForm>().Single(f => f.Owner == libraries))
                        {
                            Check(!work.IsCompleted && libraries.Enabled, "Opening the separate installer does not stop or disable libraries");
                            var catalog = FindControl<ServiceGrid>(installerWindow);
                            Check(catalog.Rows.Cast<DataGridViewRow>().Select(row => Convert.ToString(row.Tag))
                                .SequenceEqual(SoftwareCatalog.ServiceApps.Select(app => app.Id)),
                                "The service catalog contains only its verified installer profiles");
                            Check(FindButton(installerWindow, "Настроить удалённый доступ") == null &&
                                !FindControl<BrandCheckBox>(installerWindow).Visible, "Remote access options are hidden");
                            Check(FindButton(installerWindow, "Журнал").Visible &&
                                FindButton(installerWindow, "Выбрать папку").Visible, "Normal installer and journal controls are present");
                            var network = FindButton(installerWindow, "Проверить в сети");
                            Check(network.Visible && FindButton(installerWindow, "В меню").Visible &&
                                FindButton(installerWindow, "Приложения по умолчанию")==null, "Service installer has network check and menu without Default Apps");
                            if(Environment.GetEnvironmentVariable("BARS_TEST_SERVICE_YANDEX")=="1")
                            {
                                WaitFor(()=>network.Enabled);
                                network.PerformClick();
                                WaitFor(()=>network.Enabled);
                                var progress=FindControl<DownloadProgressView>(installerWindow).Snapshot;
                                Check(progress.Complete && progress.WorkText.Contains("5 из 5"),"Successful network scan completes its five real steps");
                                Check(catalog.Rows.Cast<DataGridViewRow>().All(row=>Convert.ToString(row.Cells[3].Value).Contains("Яндекс Диск")),
                                    "All three verified packages show the real cloud source");
                            }
                            var installButton = FindButton(installerWindow, "Установить");
                            var removeButton = FindButton(installerWindow, "Удалить");
                            SavePreview(installerWindow, ThemePreference.LoadDark(), "empty-installer");
                            Check(Math.Abs(installButton.Width - removeButton.Width) <= 1 &&
                                installButton.Right < removeButton.Left && removeButton.Right == removeButton.Parent.ClientSize.Width,
                                "Installer action row stays aligned across the width: " + installButton.Bounds +
                                ", " + removeButton.Bounds + ", panel " + removeButton.Parent.ClientSize);
                            installerWindow.Close();
                        }
                        Check(libraries.Visible && libraries.Enabled && !work.IsCompleted, "Closing the installer returns to the running library module");
                        DispatchShortcut(shortcut, services);
                        var window = Application.OpenForms.OfType<ServiceToolsWindow>().Single();
                        Check(window.Owner == services && services.Enabled, "Owner stays usable");
                        Check(shortcut.HandleShortcut(libraries, true) && shortcut.HandleShortcut(libraries, false),
                            "Holding and pressing again is handled");
                        Check(Application.OpenForms.OfType<ServiceToolsWindow>().Single() == window, "Single window");
                        Unlock(window);
                        Check(!work.IsCompleted && libraries.Enabled && services.Enabled, "Background operation and both modules remain active");
                        window.Close();
                        OpenAndCheckLock(shortcut, services);
                        using (var dialog = new Form())
                        {
                            dialog.Shown += delegate
                            {
                                OpenAndCheckLock(shortcut, dialog);
                                dialog.Close();
                            };
                            dialog.ShowDialog(services);
                        }
                    }
                    finally
                    {
                        installState.SetValue(libraries, false);
                        File.WriteAllText(done, "done");
                        try { Check(work.Wait(TimeSpan.FromSeconds(5)) && work.Result == 0, "Installer fixture finished normally"); }
                        finally { File.Delete(marker); File.Delete(done); }
                    }
                }
                foreach (bool dark in new[] { false, true })
                using (var owner = new Form())
                using (var launched = new ManualResetEventSlim())
                using (var release = new ManualResetEventSlim())
                using (var window = new ServiceToolsWindow(ThemePalette.Create(dark), value => value == "fixture-only", () =>
                    {
                        launched.Set();
                        release.Wait(TimeSpan.FromSeconds(5));
                    }))
                {
                    owner.Show();
                    window.Show(owner);
                    Rectangle area = Screen.FromControl(owner).WorkingArea;
                    Check(window.Bounds == WindowPlacement.CenterBounds(window.Bounds, area), "Initial window centers on the owner's working area");
                    var panel = ContentLayout(window);
                    var entry = window.Controls.Find("ServiceToolsPassword", true).OfType<BrandTextBox>().Single();
                    Check(entry.BackColor == ThemePalette.Create(dark).SurfaceAlt, "Password background uses the theme");
                    Check(panel.GetControlFromPosition(0, 1).Top - panel.GetControlFromPosition(0, 0).Bottom >= 8,
                        "Password frame has space under caption");
                    var frame = window.Controls.OfType<Card>().Single();
                    Check(frame.BorderColor == ThemePalette.Create(dark).SeaWave && frame.BorderWidth == 2F,
                        "The sign-in and CashDesk views share a continuous turquoise frame");
                    int originalWidth = window.ClientSize.Width;
                    SavePreview(window, dark, "password");
                    Unlock(window);
                    CheckServiceButtonColors(window, dark);
                    Check(window.ClientSize.Width == originalWidth, "CashDesk uses the same width as the password dialog");
                    var intro = (TableLayoutPanel)panel.GetControlFromPosition(0, 0);
                    Check(intro.GetControlFromPosition(0, 0).Text == "Установка установочной установки..." &&
                        intro.GetControlFromPosition(0, 1).Text == "Лучше бы тебе уйти ОТ СУУУУУДА!!!",
                        "The CashDesk view shows a short title and instruction above the action");
                    var launchButton = (BrandButton)FindButton(window, "НИ НААААДА");
                    var closeButton = (BrandButton)FindButton(window, "Закрыть");
                    Check(launchButton.Right == closeButton.Parent.Right && closeButton.Right == closeButton.Parent.ClientSize.Width,
                        "Main action and footer share one right edge");
                    Check(launchButton.Top > intro.Bottom && closeButton.Parent.Top > launchButton.Bottom,
                        "The button occupies the input row and stays clear of the footer");
                    int upperGap = closeButton.Parent.Top - launchButton.Bottom;
                    int lowerGap = frame.Padding.Bottom + panel.Padding.Bottom;
                    Check(Math.Abs(upperGap + (int)Math.Round(2F * window.DeviceDpi / 96F) - lowerGap) <= 1,
                        "The area above Close matches the lower frame inset after accounting for the button strokes");
                    using (var graphics = launchButton.CreateGraphics())
                        Check(launchButton.MeasureCaptionHeight(graphics) <= launchButton.Height, "CashDesk caption fits in the action button");
                    Check(window.Bounds == WindowPlacement.CenterBounds(window.Bounds, area), "Unlock retains centered window bounds");
                    Check(panel.GetControlFromPosition(0, 1).Top - panel.GetControlFromPosition(0, 0).Bottom >= 8,
                        "Program button has space under caption");
                    SavePreview(window, dark, "program");
                    var program = FindButton(window, "НИ НААААДА");
                    Check(!program.Focused && window.AcceptButton == null && !((BrandButton)program).Primary &&
                        ((BrandButton)program).HideFocusOutline, "Launch has no selection, default action or focus outline");
                    Check(window.SelectNextControl(null, true, true, true, true) && program.Focused, "Tab reaches the launch button");
                    var close = FindButton(window, "Закрыть");
                    program.PerformClick();
                    try
                    {
                        WaitFor(() => launched.IsSet);
                        Check(program.Focused && !close.Focused, "Starting the launcher does not move focus to Close");
                    }
                    finally { release.Set(); }
                    WaitFor(() => panel.GetControlFromPosition(0, 2).Text == "Команда передана. Открытие окна не подтверждено.");
                    Check(!close.Focused, "Completing the launch does not focus Close");
                    Check(owner.Enabled && window.Visible, "Launching keeps both windows usable");
                    Check(window.ClientRectangle.Contains(window.Controls[0].Bounds), "Panel stays in window");
                }
                foreach (bool dark in new[] { false, true }) CheckRecoveryWindow(dark);
                foreach (bool dark in new[] { false, true }) CheckRecoveryRetry(dark);
                foreach (bool dark in new[] { false, true }) CheckKeyFailureWindow(dark);
                foreach (bool dark in new[] { false, true }) CheckRecoveryCancellation(dark);
                foreach (float scale in new[] { 1F, 1.25F, 1.5F, 2F, 2.5F })
                foreach (Rectangle area in new[] { new Rectangle(0, 0, 800, 560), new Rectangle(-1024, 0, 1024, 728),
                    new Rectangle(1920, -900, 600, 900), new Rectangle(0, 0, 3840, 2100) })
                {
                    int frame = (int)Math.Round(16 * scale);
                    int width = ServiceToolsWindow.ContentWidthFor(area.Width, frame, scale) + frame;
                    Rectangle centered = WindowPlacement.CenterBounds(new Rectangle(0, 0, width, Math.Min(area.Height, (int)(240 * scale))), area);
                    Check(area.Contains(centered) && Math.Abs(centered.Left + centered.Right - area.Left - area.Right) <= 1 &&
                        Math.Abs(centered.Top + centered.Bottom - area.Top - area.Bottom) <= 1, "Scaled dialog is fully centered in the monitor");
                    Check(width <= area.Width - (int)Math.Round(32 * scale), "Dialog leaves the same scaled screen margins");
                }
                Console.WriteLine("PASS: shortcut during an isolated LibraryProcess installer, password flow, window reuse and CashDesk dispatch in both themes");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        private static void CheckCashDeskInput()
        {
            byte[] encrypted = SqlKeyEnvelope.Seal(System.Text.Encoding.UTF8.GetBytes("  launcher-fixture  \r\n"), "master-fixture");
            byte[] opened = CashDeskLauncherKey.Open(encrypted, "master-fixture");
            try { Check(System.Text.Encoding.UTF8.GetString(opened) == "  launcher-fixture  ", "Dedicated launcher key is preserved and differs from master"); }
            finally { Array.Clear(opened, 0, opened.Length); }
            bool rejected = false;
            try { CashDeskLauncherKey.Open(encrypted, "wrong-master-fixture"); }
            catch (CashDeskLauncherKeyException) { rejected = true; }
            Check(rejected, "Wrong envelope password has a key-specific error");
            string executable = Assembly.GetExecutingAssembly().Location;
            string started = executable + ".started";
            byte[] key = System.Text.Encoding.UTF8.GetBytes("  Тест ключа  ");
            try
            {
                Check(ServiceToolsShortcut.SendCashDeskKey(executable, key, true) == 0, "Winac receives the exact UTF-8 key");
                Check(ServiceToolsShortcut.SendCashDeskKey(executable, new byte[] { 65 }, true) == 100, "Wrong key is rejected");
                Check(!File.Exists(started), "Check-only does not start the program");
                ServiceToolsShortcut.SendCashDeskKey(executable, key, false);
                WaitFor(() => File.Exists(started));
            }
            finally { File.Delete(started); }
        }

        private static void CheckRecoveryWindow(bool dark)
        {
            using (var owner = new Form())
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            using (var window = new ServiceToolsWindow(ThemePalette.Create(dark), p => p == "fixture-only",
                () => { throw new InvalidDataException("fixture corruption"); },
                (report, token) => {
                    report(new TransferProgress { Stage = "Скачивание", Bytes = 5, Total = 10, Overall = .5, Active = true });
                    started.Set(); release.Wait(TimeSpan.FromSeconds(4));
                    token.ThrowIfCancellationRequested();
                }))
            {
                owner.Show(); window.Show(owner); Unlock(window);
                Size initialSize = window.ClientSize;
                CheckServiceButtonColors(window, dark);
                FindButton(window, "НИ НААААДА").PerformClick();
                WaitFor(() => FindButton(window, "Скачать") != null && FindButton(window, "Скачать").Visible);
                var panel = ContentLayout(window);
                var message = (Label)panel.GetControlFromPosition(0, 2);
                Check(message.Text == ServiceToolsWindow.MissingFileMessage && !message.AutoEllipsis, "Exact complete recovery message without ellipsis");
                Size textSize = TextRenderer.MeasureText(message.Text, message.Font, new Size(message.ClientSize.Width, Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                Check(textSize.Height <= message.Height, "Recovery message fits its visible area");
                var download = FindButton(window, "Скачать"); var close = FindButton(window, "Закрыть");
                Check(download.Parent == close.Parent && download.Right < close.Left && download.Top == close.Top, "Download is on the left of Close");
                Check(window.ClientRectangle.Contains(panel.Bounds), "Expanded recovery layout fits window");
                Check(window.ClientSize.Width == initialSize.Width, "Missing file reveals download without changing the window width");
                CheckServiceButtonColors(window, dark);
                SavePreview(window, dark, "recovery");
                download.PerformClick();
                Check(download.Enabled && FindButton(window, "НИ НААААДА").Enabled, "Starting a download does not flash the action buttons");
                WaitFor(() => started.IsSet && !download.Enabled);
                Check(window.ClientSize.Width == initialSize.Width, "Download progress does not change window width");
                Check(!download.Enabled && !FindButton(window, "НИ НААААДА").Enabled && close.Enabled, "Download disables repeated operations but keeps Close");
                var progress = (DownloadProgressView)panel.GetControlFromPosition(0, 3);
                Check(progress.Visible && progress.Snapshot.Bytes == 5 && progress.Snapshot.Total == 10, "Real download progress is shown");
                CheckServiceButtonColors(window, dark);
                SavePreview(window, dark, "download");
                release.Set(); WaitFor(() => !download.Visible);
                Check(message.Text == "Файл скачан и проверен. Можно запускать." && FindButton(window, "НИ НААААДА").Enabled,
                    "Successful recovery restores launch and clears the error");
                Check(window.ClientSize.Width == initialSize.Width, "Successful download retains the initial width");
                CheckMessageFits(message);
                CheckServiceButtonColors(window, dark);
                SavePreview(window, dark, "recovered");
                window.Close();
            }
        }

        private static void CheckKeyFailureWindow(bool dark)
        {
            using (var owner = new Form())
            using (var window = new ServiceToolsWindow(ThemePalette.Create(dark), p => p == "fixture-only",
                () => { throw new CashDeskLauncherKeyException("Тестовая ошибка специального ключа."); },
                (report, token) => { throw new Exception("Recovery should not be offered for a key error"); }))
            {
                owner.Show(); window.Show(owner); Unlock(window);
                FindButton(window, "НИ НААААДА").PerformClick();
                var message = (Label)ContentLayout(window).GetControlFromPosition(0, 2);
                WaitFor(() => message.Text == "Тестовая ошибка специального ключа.");
                Check(!FindButton(window, "Скачать").Visible, "A key error does not report a corrupt file or offer download");
                CheckMessageFits(message); window.Close();
            }
        }

        private static void CheckRecoveryRetry(bool dark)
        {
            int attempts = 0;
            using (var owner = new Form())
            using (var window = new ServiceToolsWindow(ThemePalette.Create(dark), p => p == "fixture-only",
                () => { throw new FileNotFoundException("fixture missing"); },
                (report, token) => { if (Interlocked.Increment(ref attempts) == 1) throw new IOException("Источник временно недоступен. Повтори скачивание через несколько секунд."); }))
            {
                owner.Show(); window.Show(owner); Unlock(window);
                Size initialSize = window.ClientSize;
                FindButton(window, "НИ НААААДА").PerformClick();
                WaitFor(() => FindButton(window, "Скачать") != null && FindButton(window, "Скачать").Visible);
                var download = FindButton(window, "Скачать"); download.PerformClick();
                var panel = ContentLayout(window); var message = (Label)panel.GetControlFromPosition(0, 2);
                WaitFor(() => message.Text.StartsWith("Не удалось скачать файл с Яндекс Диска:"));
                Check(download.Visible && download.Enabled && FindButton(window, "НИ НААААДА").Enabled, "Failed recovery can be retried");
                Size textSize = TextRenderer.MeasureText(message.Text, message.Font, new Size(message.ClientSize.Width, Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                Check(!message.AutoEllipsis && textSize.Height <= message.Height, "Long network error fits without truncation");
                Check(window.ClientSize.Width == initialSize.Width, "Failed download retains the initial width");
                CheckServiceButtonColors(window, dark);
                SavePreview(window, dark, "recovery-error");
                download.PerformClick(); WaitFor(() => !download.Visible);
                Check(attempts == 2 && message.Text == "Файл скачан и проверен. Можно запускать.", "Successful retry recovers the window");
                Check(window.ClientSize.Width == initialSize.Width, "Successful retry keeps the original width");
                CheckMessageFits(message);
                CheckServiceButtonColors(window, dark);
                SavePreview(window, dark, "retry-success");
                window.Close();
            }
        }

        private static void CheckMessageFits(Label message)
        {
            Size measured = TextRenderer.MeasureText(message.Text, message.Font, new Size(message.ClientSize.Width, Int32.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            Check(!message.AutoEllipsis && measured.Height <= message.ClientSize.Height, "Complete message remains readable after resize: required=" + measured + ", actual=" + message.ClientSize);
        }

        private static TableLayoutPanel ContentLayout(ServiceToolsWindow window)
        {
            return window.Controls.OfType<Card>().Single().Controls.OfType<TableLayoutPanel>().Single();
        }

        private static bool Near(Color actual, Color expected)
        {
            return Math.Abs(actual.R - expected.R) <= 18 && Math.Abs(actual.G - expected.G) <= 18 && Math.Abs(actual.B - expected.B) <= 18;
        }

        private static void CheckServiceButtonColors(ServiceToolsWindow window, bool dark)
        {
            var program = (BrandButton)FindButton(window, "НИ НААААДА");
            var close = (BrandButton)FindButton(window, "Закрыть");
            var palette = ThemePalette.Create(true);
            Check(program.FillOverride == palette.SurfaceAlt && program.BorderOverride == palette.SeaWave &&
                !program.GradientEndOverride.HasValue && program.TextOverride == palette.Text,
                "The CashDesk action keeps its dark input style in both themes");
            var closeFill = Color.FromArgb(198, 51, 11);
            var download = (BrandButton)FindButton(window, "Скачать");
            foreach (var footer in new[] { close, download }.Where(b => b != null))
                Check(!footer.FillOverride.HasValue && !footer.TextOverride.HasValue && !footer.BorderOverride.HasValue,
                    "The footer takes its colors from the shared button roles");
            Check(!close.Primary && (download == null || download.Primary) && close.HideFocusOutline && program.HideFocusOutline,
                "Footer uses standard secondary and primary button styles");
            foreach (var button in new[] { program, close })
            using (var bitmap = new Bitmap(button.Width, button.Height))
            {
                button.DrawToBitmap(bitmap, new Rectangle(Point.Empty, button.Size));
                Color sample = bitmap.GetPixel(Math.Max(2, button.Width - 18), button.Height / 2);
                Check(Near(sample, button == close ? closeFill : palette.SurfaceAlt),
                    "The rendered fill matches the corresponding themed surface");
            }
        }

        private static void CheckRecoveryCancellation(bool dark)
        {
            using (var owner = new Form())
            using (var started = new ManualResetEventSlim())
            using (var cancelled = new ManualResetEventSlim())
            using (var window = new ServiceToolsWindow(ThemePalette.Create(dark), p => p == "fixture-only",
                () => { throw new FileNotFoundException("fixture missing"); },
                (report, token) => {
                    started.Set();
                    if (!token.WaitHandle.WaitOne(4000)) throw new TimeoutException("Cancellation was not received");
                    cancelled.Set(); token.ThrowIfCancellationRequested();
                }))
            {
                owner.Show(); window.Show(owner); Unlock(window);
                FindButton(window, "НИ НААААДА").PerformClick();
                WaitFor(() => FindButton(window, "Скачать") != null && FindButton(window, "Скачать").Visible);
                FindButton(window, "Скачать").PerformClick(); WaitFor(() => started.IsSet);
                CheckServiceButtonColors(window, dark);
                SavePreview(window, dark, "cancel-download");
                window.Close(); WaitFor(() => cancelled.IsSet);
                Check(owner.Enabled && window.IsDisposed, "Closing cancels download without blocking the owner");
            }
        }

        private static void SavePreview(Form window, bool dark, string stage)
        {
            string directory = Environment.GetEnvironmentVariable("BARS_SERVICE_TOOLS_PREVIEW_DIRECTORY");
            if (String.IsNullOrEmpty(directory)) return;
            using (var bitmap = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size));
                bitmap.Save(Path.Combine(directory, (dark ? "dark-" : "light-") + stage + ".png"));
            }
        }

        private static T FindControl<T>(Control parent) where T : Control
        {
            foreach (Control child in parent.Controls)
            {
                var match = child as T ?? FindControl<T>(child);
                if (match != null) return match;
            }
            return null;
        }

        private static void EnterPassword(ServiceToolsWindow window, string value)
        {
            var input = window.Controls.Find("ServiceToolsPassword", true).OfType<BrandTextBox>().Single();
            input.Text = value;
            FindButton(window, "Войти").PerformClick();
        }

        private static void DispatchShortcut(ServiceToolsShortcut shortcut, Form owner)
        {
            var original = new byte[256];
            Check(GetKeyboardState(original), "Read test thread keyboard state");
            try
            {
                var pressed = (byte[])original.Clone();
                pressed[(int)Keys.ControlKey] = pressed[(int)Keys.ShiftKey] = 128;
                pressed[(int)Keys.Menu] = 0;
                Check(SetKeyboardState(pressed), "Set test thread keyboard state");
                var message = Message.Create(owner.Handle, 0x0100, (IntPtr)Keys.V, IntPtr.Zero);
                Check(shortcut.PreFilterMessage(ref message), "Dispatch shortcut from a service module message");
            }
            finally { SetKeyboardState(original); }
        }

        private static void OpenAndCheckLock(ServiceToolsShortcut shortcut, Form owner)
        {
            Check(shortcut.HandleShortcut(owner, false), "Shortcut handled");
            var window = Application.OpenForms.OfType<ServiceToolsWindow>().Single();
            Check(window.Owner == owner && owner.Enabled && FindButton(window, "НИ НААААДА") == null, "Modeless and locked");
            window.Close();
        }

        private static void Unlock(ServiceToolsWindow window)
        {
            var entry = window.Controls.Find("ServiceToolsPassword", true).OfType<BrandTextBox>().Single();
            var signIn = FindButton(window, "Войти");
            entry.Text = "incorrect-fixture";
            signIn.PerformClick();
            WaitFor(() => !entry.ReadOnly);
            Check(entry.TextLength == 0 && FindButton(window, "НИ НААААДА") == null, "Wrong password keeps window locked");
            entry.Text = "fixture-only";
            signIn.PerformClick();
            WaitFor(() => FindButton(window, "НИ НААААДА") != null);
            Check(entry.IsDisposed && FindButton(window, "Закрыть") != null, "Password screen replaced after successful login");
            Check(FindButton(window, "Установка программ") == null,
                "CashDesk access cannot bypass the separate installer password");
        }

        private static Button FindButton(Control control, string text)
        {
            var button = control as Button;
            if (button != null && button.Text == text) return button;
            return control.Controls.Cast<Control>().Select(child => FindButton(child, text)).FirstOrDefault(candidate => candidate != null);
        }

        private static void WaitFor(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.ElapsedMilliseconds > 4000) throw new TimeoutException("Timed out waiting for the window.");
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
