using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ServiceTool
{
    internal static class Program
    {
        private const string ElevatedStartup = "--manager-startup-elevated";
        internal static bool StartupElevationDeclined { get; private set; }
        internal const string ManagerInstanceName = @"Local\BARS.AutomationManager.Interactive";
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            string mode = args.Length == 0 ? "Менеджер" :
                new[] { "--monitor-tray", "--monitor-service", "--monitor-admin", "--apply-manager-update", "--library-worker", "--cleanup-helpers", ElevatedStartup }
                    .FirstOrDefault(argument => argument == args[0]) ?? "Менеджер";
            using (var journal = ApplicationJournal.Start(mode))
            using (var retention = args.Length == 0 || mode == ElevatedStartup || mode == "--monitor-service" || mode == "--monitor-tray"
                ? JournalRetention.Schedule(journal.DirectoryPath) : null)
            using (var uiEvents = new JournalUiEvents())
            {
                UnhandledExceptionEventHandler crash = (sender, error) =>
                {
                    ApplicationJournal.Failure("Программа", "app.unhandled", error.ExceptionObject as Exception);
                    journal.Flush();
                };
                AppDomain.CurrentDomain.UnhandledException += crash;
                try
                {
                    int code = RunEntry(args);
                    ApplicationJournal.Result("Программа", "app.exit", code, "Завершение Менеджера Барс");
                    return code;
                }
                catch (Exception error) { ApplicationJournal.Failure("Программа", "app.failure", error); throw; }
                finally { AppDomain.CurrentDomain.UnhandledException -= crash; }
            }
        }

        private static int RunEntry(string[] args)
        {
            if (args.Length > 0 && args[0].StartsWith("--monitor-", StringComparison.Ordinal))
            {
                if (args[0] == "--monitor-tray") { Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); }
                return MonitorHost.Run(args);
            }
            if (args.Length > 0 && args[0] == "--apply-manager-update") return ManagerUpdates.Apply(args);
            if (args.Length > 0 && args[0] == "--library-worker") return LibrarySession.RunWorker(args);
            if (args.Length > 0 && args[0] == "--cleanup-helpers")
                return args.Length == 2 ? EmbeddedHelpers.RunCleanupWatcher(args[1]) : 87;
            using (PerformanceTrace.Start(ref args)) return Run(args);
        }

        internal static bool TryStartElevated(string[] args, Action<string> launch)
        {
            string arguments = String.Join(" ", new[] { ElevatedStartup }.Concat(args.Select(argument =>
                "x" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(argument)))));
            try { launch(arguments); return true; }
            catch (Win32Exception error)
            {
                ApplicationJournal.Failure("Программа", "startup.elevation", error);
                System.Diagnostics.Trace.WriteLine("Барс: Windows elevation declined or unavailable (" + error.NativeErrorCode + ").");
                return false;
            }
        }

        internal static string[] DecodeStartupArguments(System.Collections.Generic.IEnumerable<string> args)
        {
            return args.Select(argument => System.Text.Encoding.UTF8.GetString(
                Convert.FromBase64String(argument.Substring(1)))).ToArray();
        }

        private static bool ManagerIsRunning()
        {
            Mutex existing;
            try
            {
                if (!Mutex.TryOpenExisting(ManagerInstanceName, System.Security.AccessControl.MutexRights.Synchronize, out existing))
                    return false;
                existing.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
        }

        private static void StartElevatedManager(string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, arguments)
                { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory }))
            {
                if (process == null) throw new Win32Exception(31);
                // This bootstrap owns no UI or instance mutex. Keep its native
                // parent alive until the elevated child releases the extracted EXE.
                process.WaitForExit();
            }
        }

        private static int Run(string[] args)
        {
            bool elevationHandoff = args.Length > 0 && args[0] == ElevatedStartup;
            if (elevationHandoff)
            {
                if (!ServiceProbeForm.IsAdministrator()) return 5;
                args = DecodeStartupArguments(args.Skip(1));
            }
            try { SetProcessDPIAware(); } catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            PerformanceTrace.StartUi();
            try
            {
                if (args.Length == 3 && args[0] == "--system-info-preview")
                {
                    int variant;
                    if (!Int32.TryParse(args[1], out variant) || variant < 1 || variant > 10) return 87;
                    using (var form = new SystemInformationForm(variant))
                    {
                        form.SetTheme(args[2] == "dark", false);
                        WindowPlacement.Center(form, Screen.FromPoint(Cursor.Position).WorkingArea);
                        Application.Run(form);
                    }
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "--sql-backup-preview")
                {
                    bool sample = !args.Contains("real");
                    using (var preview = new SqlBackupEditor(!args.Contains("light"), sample))
                    {
                        WindowPlacement.Center(preview, Screen.FromPoint(Cursor.Position).WorkingArea);
                        Application.Run(preview);
                    }
                    return 0;
                }
                if (args.Length > 0 && args[0] == "--open-monitor-elevated")
                {
                    if (args.Length != 3 || !ServiceProbeForm.IsAdministrator()) return 5;
                    using (var monitor = new MonitorWindow(args[1] == "dark", args[2] == "service"))
                    {
                        WindowPlacement.Center(monitor, Screen.FromPoint(Cursor.Position).WorkingArea);
                        Application.Run(monitor);
                    }
                    return 0;
                }
                if (args.Length > 0 && args[0] == "--diagnose-service-elevated")
                {
                    if (args.Length != 3 || !ServiceProbeForm.IsAdministrator()) return 5;
                    string service = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(args[1]));
                    if (String.IsNullOrWhiteSpace(service)) return 87;
                    using (var diagnostic = new ServiceProbeForm(service))
                    {
                        diagnostic.SetTheme(args[2] == "dark", false);
                        WindowPlacement.Center(diagnostic, Screen.FromPoint(Cursor.Position).WorkingArea);
                        Application.Run(diagnostic);
                    }
                    return 0;
                }
                if (args.Length > 0 && args[0] == "--manage-service") return ServiceManagement.RunHelper(args);
                if (args.Length > 0 && args[0] == "--install-profile-helper") return ServiceProfileInstaller.RunHelper(args);
                if ((args.Length == 2 || args.Length == 3) && args[0] == "--preview")
                {
                    using (MainForm form = new MainForm(null, true))
                    {
                        form.SetTheme(args.Length == 3 && args[2] == "dark", false);
                        form.ShowInTaskbar = false;
                        form.StartPosition = FormStartPosition.Manual;
                        form.Location = new Point(-20000, -20000);
                        form.Show();
                        Application.DoEvents();
                        using (Bitmap bitmap = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                            bitmap.Save(Path.GetFullPath(args[1]), System.Drawing.Imaging.ImageFormat.Png);
                        }
                        form.Close();
                    }
                    return 0;
                }
                if ((args.Length == 2 || args.Length == 3) && (args[0] == "--preview-hub" || args[0] == "--preview-libraries" || args[0] == "--preview-windows" || args[0] == "--preview-tools" || args[0] == "--preview-software"))
                {
                    using (ManagerModuleForm form = args[0] == "--preview-hub" ? (ManagerModuleForm)new ManagerHub() : args[0] == "--preview-windows" ? (ManagerModuleForm)new WindowsFeaturesForm(true) : args[0] == "--preview-tools" ? (ManagerModuleForm)new ToolsDeploymentForm(true) : args[0] == "--preview-software" ? (ManagerModuleForm)new SoftwareManagerForm(true) : new LibraryManagerForm(true))
                    {
                        form.SetTheme(args.Length == 3 && args[2] == "dark", false); form.ShowInTaskbar = false;
                        form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-20000, -20000); form.Show(); Application.DoEvents();
                        using (Bitmap bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size)); bitmap.Save(Path.GetFullPath(args[1]), System.Drawing.Imaging.ImageFormat.Png); }
                        form.Close();
                    }
                    return 0;
                }
                if (!elevationHandoff && !ServiceProbeForm.IsAdministrator() && !ManagerIsRunning())
                {
                    if (TryStartElevated(args, StartElevatedManager)) return 0;
                    StartupElevationDeclined = true;
                }
                using (var activation = new EventWaitHandle(false, EventResetMode.AutoReset, ManagerInstanceName + ".Activate"))
                using (var updateRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ManagerUpdates.ManualRequestEvent))
                using (var instance = new Mutex(false, ManagerInstanceName))
                {
                    bool acquired;
                    try { acquired = instance.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                    {
                        if (args.Length == 1 && args[0] == "--check-manager-updates") updateRequest.Set();
                        else activation.Set();
                        return 0;
                    }
                    try
                    {
                        ManagerUpdates.RememberLauncher();
                        if (args.Length == 1 && args[0] == "--check-manager-updates") updateRequest.Set();
                        NotificationSounds.Enable();
                        Rectangle workingArea = Screen.FromPoint(Cursor.Position).WorkingArea;
                        ManagerApplicationContext context;
                        using (var splash = new StartupSplash(workingArea, ThemePreference.LoadDark(), scanSettings: true))
                        {
                            bool resumeScanSplash = false;
                            // Stale helpers have their own lease. Serialize cleanup with new sessions.
                            Task.Run(() =>
                            {
                                try { using (PerformanceTrace.Begin("startup.cleanup")) EmbeddedHelpers.CleanupBeforeUse(); }
                                catch (Exception ex) { ApplicationJournal.Failure("Программа", "startup.cleanup", ex); }
                            });
                            using (PerformanceTrace.Begin("startup.migration")) ApplicationStorage.MigrateLegacy();
                            using (PerformanceTrace.Begin("startup.reset-template")) UserProfileReset.EnsureAvailable();
                            if (PerformanceTrace.Measure("startup.access", () => WorkstationMasterPassword.Read(verifyPassword: true)) == null)
                            {
                                var control = WorkstationAuthorization.Find(WorkstationMasterPassword.SavedControlPath());
                                if (!WorkstationMasterPassword.Migrate(control))
                                {
                                    splash.Dispose();
                                    resumeScanSplash = true;
                                    using (new WindowActionKeyFilter())
                                    using (var setup = new WorkstationPasswordDialog(ThemePalette.Create(ThemePreference.LoadDark()),
                                        requireAccess: true, control: control))
                                    {
                                        WindowPlacement.Center(setup, workingArea);
                                        if (StartupPasswordPrompt.Show(setup, activation) != DialogResult.OK ||
                                            WorkstationMasterPassword.Read() == null) return 0;
                                    }
                                }
                            }
                            using (var resumedSplash = resumeScanSplash
                                ? new StartupSplash(workingArea, ThemePreference.LoadDark(), scanSettings: true) : null)
                            {
                                var activeSplash = resumedSplash ?? splash;
                                var startupSettings = PerformanceTrace.Measure("startup.settings-dispatch", () => StartupSettingsSnapshot.Start());
                                var adminGuide = new AdminSetupGuide();
                                Func<ManagerHub> createHub = () => new ManagerHub(null, adminGuide, startupSettings);
                                context = new ManagerApplicationContext(() =>
                                {
                                    Form window = args.Length == 1 && (args[0] == "--services" || File.Exists(args[0]))
                                        ? (Form)new MainForm(args[0] == "--services" ? null : args[0], false)
                                        : createHub();
                                    WindowPlacement.Center(window, workingArea);
                                    return window;
                                }, createHub, beforeShow: activeSplash.DismissForWindow);
                                PerformanceTrace.Mark("app.initial-window-shown");
                            }
                        }
                        using (context)
                        using (var actionKeys = new WindowActionKeyFilter())
                using (var serviceTools = new ServiceToolsShortcut(ServiceToolsPassword.ReadEmbeddedVerifier(),
                    ServiceToolsPassword.ReadInstallerVerifier()))
                        using (var activationTimer = new System.Windows.Forms.Timer { Interval = 150 })
                        using (var updateTimer = new System.Windows.Forms.Timer { Interval = 5000 })
                        {
                            updateTimer.Tick += delegate
                            {
                                var window = context.CurrentWindow;
                                if (window == null || window.IsDisposed || !window.Visible || !window.Enabled ||
                                    window.WindowState == FormWindowState.Minimized || context.ExitConfirmed) return;
                                if (ManagerUpdates.CheckInProgress) return;
                                updateTimer.Interval = 60 * 60 * 1000;
                                ManagerUpdates.Check(window, false);
                            };
                            updateTimer.Start();
                            var initial = context.CurrentWindow;
                            if (initial != null)
                                initial.BeginInvoke((MethodInvoker)async delegate
                                {
                                    if (initial.IsDisposed || !initial.Visible) return;
                                    bool updated = !String.IsNullOrEmpty(Environment.GetEnvironmentVariable(ManagerUpdates.ReadyVariable));
                                    ManagerUpdates.SignalReady();
                                    if (updated) await MonitorHost.UpdateInstalled(initial);
                                });
                            activationTimer.Tick += delegate
                            {
                                if (activation.WaitOne(0)) context.ShowHub();
                                var owner = context.CurrentWindow;
                                if (!context.ExitConfirmed && owner != null && owner.Enabled && owner.Visible && updateRequest.WaitOne(0))
                                {
                                    if (owner.WindowState == FormWindowState.Minimized) owner.WindowState = FormWindowState.Normal;
                                    owner.Activate();
                                    ManagerUpdates.Check(owner, true);
                                }
                                if (!context.ExitConfirmed && context.CurrentWindow != null && context.CurrentWindow.Enabled)
                                    ManagerUpdates.ShowPending(context.CurrentWindow);
                            };
                            activationTimer.Start();
                            Application.Run(context);
                        }
                        return 0;
                    }
                    finally
                    {
                        try { EmbeddedHelpers.CleanupAfterExit(Application.ExecutablePath); }
                        finally { instance.ReleaseMutex(); }
                    }
                }
            }
            catch (Exception ex)
            {
                BrandMessageBox.Show("Не удалось открыть утилиту.\r\n\r\n" + ex.Message,
                    "Менеджер автоматизации Барс", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }

    internal sealed class Card : Panel
    {
        public Color BorderColor = Color.FromArgb(178, 196, 184);
        internal float BorderWidth = 1F;
        internal Action<PaintEventArgs> Adornment { get; set; }
        private bool accented;
        public Card()
        {
            BackColor = Color.White;
            Padding = new Padding(18);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        internal static Card CreateDialogFrame(ThemePalette palette)
        {
            return new Card { Dock = DockStyle.Fill, BackColor = palette.Canvas, BorderColor = palette.SeaWave,
                BorderWidth = 2F, Padding = new Padding(8) };
        }

        internal void SetAccent(bool value)
        {
            if (accented == value) return;
            accented = value;
            if (Visible && IsHandleCreated)
            {
                Invalidate();
                Update();
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var background = new SolidBrush(Parent == null ? BackColor : Parent.BackColor))
                e.Graphics.FillRectangle(background, e.ClipRectangle);
            float scale = e.Graphics.DpiX / 96F;
            float stroke = accented || BorderWidth > 1F ? Math.Max(2F, (float)Math.Round((accented ? 2F : BorderWidth) * scale)) : 1F;
            int inset = Math.Max(1, (int)Math.Ceiling(stroke / 2F));
            Color edge = accented ? ThemePalette.SeaWaveColor(BackColor.GetBrightness() < .5F) : BorderColor;
            using (var path = BrandButton.RoundRect(new Rectangle(inset, inset, Math.Max(1, Width - 2 * inset - 1),
                Math.Max(1, Height - 2 * inset - 1)), 10F * scale))
            using (Pen pen = new Pen(edge, stroke))
            using (Brush brush = new SolidBrush(BackColor))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(pen, path);
            }
            if (Adornment != null) Adornment(e);
        }
    }

    internal sealed class PathFieldFrame : Panel
    {
        internal Color EdgeColor;
        internal Color FocusColor;
        internal PathFieldFrame()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        internal PathFieldFrame(BrandTextBox editor) : this()
        {
            Dock=editor.Dock;
            Anchor=editor.Anchor;
            Margin=editor.Margin;
            editor.BorderStyle=BorderStyle.None;
            editor.AutoSize=true;
            editor.Dock=DockStyle.None;
            editor.Anchor=AnchorStyles.Top|AnchorStyles.Left;
            editor.Margin=Padding.Empty;
            Controls.Add(editor);
            Height=editor.PreferredHeight+8;
            Action refresh=delegate
            {
                var colors=editor.Palette??ThemePalette.Create(false);
                BackColor=editor.BackColor;
                EdgeColor=colors.InputBorder;
                FocusColor=colors.SeaWave;
                Invalidate();
            };
            Layout+=delegate
            {
                using(var graphics=CreateGraphics())
                {
                    int inset=Math.Max(1,(int)Math.Round(8F*graphics.DpiX/96F));
                    int height=editor.PreferredHeight;
                    editor.Bounds=new Rectangle(inset,Math.Max(1,(ClientSize.Height-height)/2),
                        Math.Max(1,ClientSize.Width-2*inset),height);
                }
            };
            Click+=delegate{editor.Focus();};
            editor.GotFocus+=delegate{Invalidate();};
            editor.LostFocus+=delegate{Invalidate();};
            editor.FontChanged+=delegate{PerformLayout();};
            editor.BackColorChanged+=delegate{refresh();};
            editor.PaletteChanged+=delegate{refresh();};
            refresh();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            bool focused = Enabled && ContainsFocus;
            ThemePalette.DrawInputFrame(e.Graphics, ClientSize, focused ? FocusColor : EdgeColor);
        }
    }

    internal sealed class MainForm : BrandWindow, IModuleOperation
    {
        internal bool MenuRequested { get; private set; }
        internal void SuspendSession() { closing=false; timer.Stop(); }
        internal void ResumeSession() { MenuRequested=false; closing=false; SetTheme(ThemePreference.LoadDark(),false); UpdateRefreshTimer(); }
        [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        private readonly Color ink = Color.FromArgb(26, 39, 60);
        private readonly Color muted = Color.FromArgb(91, 107, 128);
        private readonly Color blue = Color.FromArgb(37, 99, 235);
        private readonly Font serviceHeaderFont = new Font("Segoe UI", 10.5F, FontStyle.Bold);
        private readonly TextBox pathBox = new BrandTextBox { KeepCaretOnFocus = true };
        private readonly PathFieldFrame pathField = new PathFieldFrame();
        private readonly FlushLabel fileTitle = new FlushLabel();
        private readonly Label statusTitle = new FlushLabel();
        private readonly Label statusDetail = new FlushLabel();
        private readonly Label hint = new FlushLabel();
        private readonly Label activity = new FlushLabel();
        private readonly LibraryGridScrollBar serviceScroll = new LibraryGridScrollBar();
        private readonly RefreshToggle autoRefreshToggle = new RefreshToggle();
        private DateTime? lastChecked;
        private readonly Button chooseButton;
        private readonly Button serviceSqlButton;
        private bool serviceSqlOpening;
        private readonly Button installButton;
        private readonly Button removeButton;
        private readonly Button refreshButton;
        private readonly Button themeToggleButton;
        private readonly Button installProfileButton;
        private readonly ToolTip toolTips = new DisabledHoverToolTip();
        private readonly Button startButton;
        private readonly Button stopButton;
        private readonly Button collectLogsButton;
        private readonly ComboBox startupCombo = new BrandComboBox { UseManagedPopup = true, SelectOnlyFromPopup = true };
        private readonly PictureBox brandImage = new SnowBanner();
        private readonly Image lightBrandLogo;

        private ThemePalette palette = ThemePalette.Create(false);
        private string statusTone = "neutral";
        private bool bindingServices;
        private readonly ServiceGrid servicesGrid = new ServiceGrid();
        private readonly Dictionary<Tuple<string, Font, int>, string> wrappedText = new Dictionary<Tuple<string, Font, int>, string>();
        private Dictionary<string, List<ServiceEntry>> indexedServices = new Dictionary<string, List<ServiceEntry>>(StringComparer.OrdinalIgnoreCase);
        private readonly TextBox log = new JournalTextBox { FollowUpdates = true };
        private readonly Timer timer = new Timer();
        private readonly bool preview;
        private readonly Func<ServiceSnapshot> readCatalog;
        private readonly Func<string, string, string, Task<int>> runServiceHelper;
        private readonly ManagedServiceStore managedStore;
        private readonly ServiceInstallProfileStore installProfiles;
        private readonly HashSet<string> knownExecutables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> servicePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> currentServiceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<ServiceEntry> managedRows = new List<ServiceEntry>();
        private ServiceSnapshot lastSnapshot;
        private bool catalogCurrent;
        private string loggedStoreWarning = String.Empty;
        private bool focusSelectedExecutable;
        private string selectedPath;
        private ServiceFileKind selectedFileKind;
        private int revision;
        private bool refreshing;
        private bool operationRunning, closeAfterServiceAction, changingStartupMode;
        string IModuleOperation.ActiveOperation { get { return !operationRunning ? null : logArchiveRunning ? "Службы и агенты: сбор логов" : "Службы и агенты: действие со службой"; } }
        private CancellationTokenSource procedureWaitCancellation;
        private CancellationTokenSource serviceCommandCancellation;
        private Button cancelServiceWait;
        private bool logArchiveRunning, closeAfterLogArchive;
        private CancellationTokenSource logArchiveCancellation;
        private bool verified;
        private List<ServiceEntry> matches = new List<ServiceEntry>();
        private bool closing;
        private Func<DialogResult> confirmBusyClose;
        private Func<DialogResult> confirmServiceCommandClose;
        internal const string BusyCloseMessage = "Я ещё работаю со службой.\r\n\r\nПосле закрытия проверь результат установки, удаления или другого действия в оснастке «Службы» Windows.\r\n\r\nЗакрыть окно после завершения действия?";
        private const string CommandCloseMessage = "Закрыть окно и отменить ожидание?\r\n\r\nЕсли команда уже передана Windows, она может продолжить выполняться.";

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closing = true;
                if (serviceCommandCancellation != null) serviceCommandCancellation.Cancel();
                brandImage.Image = null;
                if (lightBrandLogo != null) lightBrandLogo.Dispose();

                timer.Dispose();
                toolTips.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) serviceHeaderFont.Dispose();
        }

        public MainForm(string initialPath, bool previewMode)
            : this(initialPath, previewMode, ServiceCatalog.ReadSnapshot,
                previewMode ? ManagedServiceStore.CreateMemory() : ManagedServiceStore.CreateDefault(),
                previewMode ? ServiceInstallProfileStore.CreateMemory() : ServiceInstallProfileStore.CreateDefault()) { }

        internal MainForm(string initialPath, bool previewMode, Func<ServiceSnapshot> catalogReader)
            : this(initialPath, previewMode, catalogReader, ManagedServiceStore.CreateMemory()) { }

        internal MainForm(string initialPath, bool previewMode, Func<ServiceSnapshot> catalogReader, ManagedServiceStore store)
            : this(initialPath, previewMode, catalogReader, store, ServiceInstallProfileStore.CreateMemory()) { }

        internal MainForm(string initialPath, bool previewMode, Func<ServiceSnapshot> catalogReader, ManagedServiceStore store, ServiceInstallProfileStore profiles,
            Func<string, string, string, Task<int>> serviceHelper = null)
        {
            if (catalogReader == null) throw new ArgumentNullException("catalogReader");
            if (store == null) throw new ArgumentNullException("store");
            if (profiles == null) throw new ArgumentNullException("profiles");
            SuspendLayout();
            readCatalog = catalogReader;
            runServiceHelper = serviceHelper ?? RunServiceHelperAsync;
            managedStore = store;
            installProfiles = profiles;
            foreach (string executable in store.GetExecutablePaths()) knownExecutables.Add(executable);
            preview = previewMode;
            confirmBusyClose = delegate { return BrandMessageBox.Show(this, BusyCloseMessage, "Процедура ещё выполняется",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2); };
            confirmServiceCommandClose = () => BrandMessageBox.ConfirmStop(this, CommandCloseMessage);
            DoubleBuffered = true;
            Text = "Менеджер служб";
            Font = new Font("Segoe UI", 10F);
            ForeColor = ink;
            BackColor = Color.FromArgb(244, 247, 251);
            ClientSize = new Size(1080, 790);
            MinimumSize = new Size(840, 500);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Icon = BrandAssets.LoadIcon() ?? SystemIcons.Application;

            TableLayoutPanel layout = new BufferedLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.MinimumSize = Size.Empty;
            layout.Padding = new Padding(26, 12, 26, 12);
            layout.ColumnCount = 1;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowCount = 5;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));


            TableLayoutPanel header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 12), Padding = new Padding(0, 8, 0, 0) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Panel brandSlot = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, 6, 0, 6) };
            lightBrandLogo = BrandAssets.LoadLogoResource("BARS.NewYear.png") ?? BrandAssets.LoadLogo(false);

            brandImage.Image = lightBrandLogo;
            brandImage.SizeMode = PictureBoxSizeMode.Zoom;
            brandImage.SetBounds(0, 0, 310, 76);
            brandImage.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            brandImage.Margin = new Padding(0);
            brandImage.BorderStyle = BorderStyle.None;
            BrandAssets.BindWebsite(brandImage, toolTips, this);
            brandImage.Tag = "brand";
            brandSlot.Controls.Add(brandImage);
            bool brandLayoutPending=false;
            brandSlot.Layout += delegate
            {
                if(brandLayoutPending||!IsHandleCreated||IsDisposed)return;
                brandLayoutPending=true;
                BeginInvoke((MethodInvoker)delegate{brandLayoutPending=false;if(!IsDisposed&&!brandSlot.IsDisposed)LayoutBrandImage(brandSlot);});
            };
            header.Controls.Add(brandSlot, 1, 0);
            TableLayoutPanel themeSelector = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
            themeSelector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            themeSelector.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            themeSelector.RowStyles.Add(new RowStyle(SizeType.Absolute, ThemeToggleButton.StandardSize(1F).Height));
            themeSelector.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            themeToggleButton = new ThemeToggleButton { AccessibleName = "Переключить светлую и тёмную тему", Anchor = AnchorStyles.None, Margin = Padding.Empty };
            themeToggleButton.Click += delegate { SetTheme(!palette.Dark, true); };
            themeSelector.Controls.Add(themeToggleButton, 0, 1);
            header.Controls.Add(themeSelector, 2, 0);
            layout.Controls.Add(header, 0, 0);

            Card fileCard = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) };
            fileCard.Padding = new Padding(ModuleHeadingStyle.Left, ModuleHeadingStyle.Top, 12, 10);
            TableLayoutPanel fileLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            fileLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            fileLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            fileLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            fileLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            fileCard.Controls.Add(fileLayout);
            fileTitle.Text = "Перетащи сюда .exe-файл службы BARS или выбери файл кнопкой.";
            fileTitle.Font = new Font(Font, FontStyle.Bold);
            fileTitle.Dock = DockStyle.Fill;
            fileTitle.AutoEllipsis = true;
            fileTitle.SingleLine = true;
            fileTitle.TextAlign = ContentAlignment.MiddleLeft;
            fileTitle.Margin = new Padding(0);
            var moduleTitle = ModuleHeadingStyle.Create("Менеджер служб", true);
            fileTitle.InkLeft = g => moduleTitle.PointToScreen(Point.Empty).X - fileTitle.PointToScreen(Point.Empty).X;
            ((FlushLabel)statusTitle).InkLeft = g => moduleTitle.PointToScreen(Point.Empty).X - statusTitle.PointToScreen(Point.Empty).X;
            fileLayout.Controls.Add(moduleTitle,0,0);
            TableLayoutPanel fileInput = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 3, Margin = Padding.Empty };
            fileInput.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            fileInput.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 192));
            fileInput.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 224));
            fileInput.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            fileInput.RowStyles.Add(new RowStyle(SizeType.Absolute, ModuleNavigation.ActionGap));
            fileInput.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            fileInput.Controls.Add(fileTitle, 0, 0);
            fileInput.SetColumnSpan(fileTitle, 2);
            fileLayout.Controls.Add(fileInput, 0, 2);
            pathBox.ReadOnly = true;
            pathBox.AutoSize = true;
            pathBox.Multiline = false;
            pathBox.WordWrap = false;
            pathBox.BackColor = Color.FromArgb(248, 250, 253);
            pathBox.BorderStyle = BorderStyle.None;
            pathBox.Dock = DockStyle.None;
            pathBox.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            pathBox.Margin = Padding.Empty;
            pathBox.TabStop = false;
            pathBox.Text = ".exe пока не выбран";
            pathField.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            pathField.Margin = new Padding(0, 0, ModuleNavigation.ActionGap, 0);
            pathField.Controls.Add(pathBox);
            pathField.Layout += delegate { ApplyPathTextInset(); };
            pathField.Click += delegate { pathBox.Focus(); };
            pathBox.GotFocus += delegate { pathField.Invalidate(); };
            pathBox.LostFocus += delegate { pathField.Invalidate(); };
            pathBox.HandleCreated += delegate { ApplyPathTextInset(); };
            pathBox.SizeChanged += delegate { ApplyPathTextInset(); };
            pathBox.FontChanged += delegate
            {
                if (pathBox.IsHandleCreated && !pathBox.IsDisposed)
                    pathBox.BeginInvoke((MethodInvoker)ApplyPathTextInset);
            };
            fileInput.Controls.Add(pathField, 0, 2);
            chooseButton = MakeButton("Выбрать службу…", false);
            chooseButton.Dock = DockStyle.Fill;
            chooseButton.Margin = new Padding(0);
            chooseButton.Click += delegate { SelectFile(); };
            fileInput.Controls.Add(chooseButton, 1, 2);
            serviceSqlButton = MakeButton("Подключение к базе данных", false);
            serviceSqlButton.Name = "ConfigureServiceSql";
            serviceSqlButton.Dock = DockStyle.Fill;
            serviceSqlButton.Margin = new Padding(ModuleNavigation.ActionGap, 0, 0, 0);
            serviceSqlButton.Click += async delegate { await ConfigureServiceSql(); };
            fileInput.Controls.Add(serviceSqlButton, 2, 2);
            layout.Controls.Add(fileCard, 0, 1);

            Card registered = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(12) };
            TableLayoutPanel serviceLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 5 };
            serviceLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            serviceLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            serviceLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            serviceLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            serviceLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            serviceLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            registered.Controls.Add(serviceLayout);
            TableLayoutPanel statusLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
            statusLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            statusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            statusTitle.Text = "Службы и агенты";
            statusTitle.Font = new Font("Segoe UI", 12F, FontStyle.Bold);
            statusTitle.Dock = DockStyle.Fill;
            statusTitle.Margin = Padding.Empty;
            statusTitle.TextAlign = ContentAlignment.MiddleLeft;
            statusTitle.AutoEllipsis = true;
            statusDetail.Text = "Читаем службы Windows…";
            statusDetail.Dock = DockStyle.Fill;
            statusDetail.Font = new Font("Segoe UI", 9F);
            statusDetail.Margin = Padding.Empty;
            statusDetail.TextAlign = ContentAlignment.TopLeft;
            statusDetail.AutoEllipsis = true;
            statusDetail.Tag = "muted";
            statusDetail.Visible = false;
            statusLayout.Controls.Add(statusTitle, 0, 0);
            statusLayout.Controls.Add(statusDetail, 0, 1);
            statusLayout.SetColumnSpan(statusDetail, 2);
            autoRefreshToggle.Text = "Проверять каждые 10 с.";
            autoRefreshToggle.AccessibleName = "Автообновление каждые 10 секунд";
            autoRefreshToggle.AccessibleDescription = "По умолчанию включено; обновление каждые 10 секунд";
            autoRefreshToggle.Checked = true;
            autoRefreshToggle.Dock = DockStyle.None;
            autoRefreshToggle.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            autoRefreshToggle.Margin = Padding.Empty;
            autoRefreshToggle.Font = new Font("Segoe UI", 8.5F);
            autoRefreshToggle.Size = new Size(54 + TextRenderer.MeasureText(autoRefreshToggle.Text, autoRefreshToggle.Font,
                new Size(Int32.MaxValue, Int32.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width, 28);
            autoRefreshToggle.CheckedChanged += delegate { UpdateRefreshTimer(); UpdateRefreshActivity(); };
            var refreshSlot=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
            refreshSlot.Controls.Add(autoRefreshToggle);statusLayout.Controls.Add(refreshSlot,1,0);
            refreshSlot.Layout+=delegate
            {
                if(installButton==null||servicesGrid.Parent==null)return;using(var graphics=autoRefreshToggle.CreateGraphics())
                {
                    int prefix=1+(int)Math.Round(42*graphics.DpiX/96F)+(int)(8*graphics.DpiX/96F);
                    int text=TextRenderer.MeasureText(graphics,autoRefreshToggle.Text,autoRefreshToggle.Font,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width;
                    int width=prefix+text;
                    int height=Math.Min(refreshSlot.ClientSize.Height,(int)Math.Round(28*graphics.DpiY/96F));
                    int end=refreshSlot.PointToClient(servicesGrid.PointToScreen(new Point(servicesGrid.ClientSize.Width,0))).X;
                    int above=refreshSlot.PointToClient(installButton.PointToScreen(new Point(0,installButton.Height))).Y;
                    int below=refreshSlot.PointToClient(servicesGrid.PointToScreen(Point.Empty)).Y;
                    width = Math.Min(width, refreshSlot.ClientSize.Width);
                    autoRefreshToggle.Bounds = new Rectangle(Math.Max(0, Math.Min(end, refreshSlot.ClientSize.Width) - width),
                        Math.Max(0, Math.Min((above + below - height) / 2, refreshSlot.ClientSize.Height - height)), width, height);
                }
            };
            serviceLayout.Controls.Add(statusLayout, 0, 2);

            Panel actions = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 7, 0, 7) };
            TableLayoutPanel actionButtons = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), ColumnCount = 5, RowCount = 1 };
            actionButtons.Padding=new Padding(0,0,14,0);actionButtons.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < actionButtons.ColumnCount; i++) actionButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / actionButtons.ColumnCount));
            installButton = MakeButton("Установить службу", true);
            removeButton = MakeButton("Удалить службу", false);
            refreshButton = MakeButton("Обновить статус", false);
            installProfileButton = MakeButton("Настройка установки", false);
            installButton.Dock = removeButton.Dock = refreshButton.Dock = DockStyle.Fill;
            installButton.Margin = removeButton.Margin = refreshButton.Margin = new Padding(0, 0, 10, 0);
            installProfileButton.Dock = DockStyle.Fill;
            installProfileButton.Margin = new Padding(0, 0, 10, 0);
            installProfileButton.Click += async delegate { await ConfigureInstallProfile(); };
            installButton.Click += async delegate { await RunOperationAsync(true); };
            removeButton.Click += async delegate { await RunOperationAsync(false); };
            refreshButton.Click += async delegate
            {
                if (procedureWaitCancellation != null) { procedureWaitCancellation.Cancel(); activity.Text = "Прекращаем ожидание и проверяем регистрацию…"; }
                else await RefreshStatusAsync(false);
            };
            actionButtons.Controls.Add(installButton, 0, 0);
            actionButtons.Controls.Add(removeButton, 1, 0);
            actionButtons.Controls.Add(installProfileButton, 2, 0);
            actionButtons.Controls.Add(refreshButton, 3, 0);
            var diagnostics = MakeButton("Диагностика", false);
            diagnostics.Dock = DockStyle.Fill;
            diagnostics.Margin = Padding.Empty;
            diagnostics.Click += async delegate
            {
                var service = SelectedService();
                string path = service != null ? service.Name : File.Exists(pathBox.Text) ? pathBox.Text : null;
                if (path == null)
                {
                    using (var picker = new OpenFileDialog { Filter = "Приложения (*.exe)|*.exe",
                        Title = "Выбери службу или консольное приложение" })
                    {
                        if (ScopedDialogs.Show(this, picker) != DialogResult.OK) return;
                        path = picker.FileName;
                    }
                }
                using (var dialog = new ServiceProbeForm(path))
                {
                    dialog.DiagnosticMessage += AppendLog;
                    await ModuleNavigation.ShowOwnedAsync(this, dialog);
                }
            };
            actionButtons.Controls.Add(diagnostics, 4, 0);
            var monitorServices = MakeButton("Мониторинг служб", false);
            monitorServices.Dock = DockStyle.Fill;
            monitorServices.Margin = serviceSqlButton.Margin;
            monitorServices.Click += async delegate
            {
                using (var window = new MonitorWindow(palette.Dark))
                    await ModuleNavigation.ShowOwnedAsync(this, window);
            };
            fileInput.Controls.Add(monitorServices, 2, 0);
            ModuleNavigation.EqualButtons(actionButtons, serviceScroll);
            // Match the right header slot to the actual last action column, including DPI rounding.
            EventHandler alignRefresh = delegate
            {
                int required=Math.Max(diagnostics.Width,autoRefreshToggle.PreferredSize.Width+serviceScroll.Width+30);
                if(statusLayout.ColumnStyles[1].Width!=required)statusLayout.ColumnStyles[1].Width=required;
            };
            servicesGrid.SizeChanged+=delegate{refreshSlot.PerformLayout();};
            diagnostics.SizeChanged += alignRefresh;
            actionButtons.Layout += delegate { alignRefresh(null, EventArgs.Empty); };
            actions.Controls.Add(actionButtons);
            serviceLayout.Controls.Add(actions, 0, 0);
            hint.Dock = DockStyle.Fill;
            hint.Tag = "muted";
            hint.ForeColor = muted;
            hint.Font = new Font("Segoe UI", 9F);
            hint.Text = String.Empty;
            hint.Visible = false;
            hint.AutoSize = true;
            hint.Margin = Padding.Empty;
            serviceLayout.SizeChanged += delegate { hint.MaximumSize = new Size(Math.Max(1, serviceLayout.ClientSize.Width), 0); };
            serviceLayout.Controls.Add(hint, 0, 1);

            servicesGrid.Dock = DockStyle.Fill;
            servicesGrid.BackgroundColor = Color.White;
            servicesGrid.BorderStyle = BorderStyle.None;
            servicesGrid.ReadOnly = true;((ServiceGrid)servicesGrid).TouchScrollingEnabled=true;
            servicesGrid.AllowUserToAddRows = false;
            servicesGrid.AllowUserToDeleteRows = false;
            servicesGrid.AllowUserToResizeRows = false;
            servicesGrid.AllowUserToResizeColumns = false;
            servicesGrid.AllowUserToOrderColumns = false;
            servicesGrid.RowHeadersVisible = false;
            servicesGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            servicesGrid.MultiSelect = false;
            servicesGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            servicesGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            servicesGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            servicesGrid.RowHeadersWidthSizeMode = DataGridViewRowHeadersWidthSizeMode.DisableResizing;
            servicesGrid.ColumnHeadersHeight = 42;
            servicesGrid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            servicesGrid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            servicesGrid.ColumnHeadersDefaultCellStyle.Font = serviceHeaderFont;
            servicesGrid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            servicesGrid.CellBorderStyle = DataGridViewCellBorderStyle.Single;
            servicesGrid.EnableHeadersVisualStyles = false;
            servicesGrid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(237, 242, 249);
            servicesGrid.ColumnHeadersDefaultCellStyle.ForeColor = ink;
            servicesGrid.DefaultCellStyle.Padding = new Padding(5);
            servicesGrid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            servicesGrid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            servicesGrid.DefaultCellStyle.SelectionBackColor = palette.RowSelection;
            servicesGrid.DefaultCellStyle.SelectionForeColor = palette.Text;
            servicesGrid.GridColor = Color.FromArgb(235, 239, 245);

            servicesGrid.Columns.Add("DisplayName", "Название службы");
            servicesGrid.Columns.Add("Name", "Системное имя службы");
            servicesGrid.Columns.Add("State", "Состояние");
            servicesGrid.Columns.Add("StartMode", "Режим запуска");
            servicesGrid.Columns[0].FillWeight = 37;
            servicesGrid.Columns[1].FillWeight = 28;
            servicesGrid.Columns[2].FillWeight = 20;
            servicesGrid.Columns[3].FillWeight = 15;
            int[] minWidths = { 185, 185, 100, 285 };
            for (int i = 0; i < servicesGrid.Columns.Count; i++)
            {
                servicesGrid.Columns[i].Resizable = DataGridViewTriState.False;
                servicesGrid.Columns[i].SortMode = DataGridViewColumnSortMode.NotSortable;
                servicesGrid.Columns[i].MinimumWidth = minWidths[i];
            }
            float[] columnWeights = { 30, 27, 12, 31 };
            for (int i = 0; i < servicesGrid.Columns.Count; i++) servicesGrid.Columns[i].FillWeight = columnWeights[i];
            servicesGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            TableIcons.Attach(servicesGrid, 0, row => TableIcon.CommandPrompt);
            servicesGrid.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Value == null) return;
                DataGridViewCell cell = servicesGrid.Rows[e.RowIndex].Cells[e.ColumnIndex];
                int width = cell.Size.Width - e.CellStyle.Padding.Horizontal - 8;
                e.Value = WrapCellText(Convert.ToString(e.Value), e.CellStyle.Font ?? servicesGrid.Font, Math.Max(30, width));
                e.FormattingApplied = true;
            };
            servicesGrid.CurrentCellChanged += delegate
            {
                if (bindingServices) return;
                SelectServiceExecutable();
                UpdateServiceControls();
            };
            servicesGrid.CellClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (!bindingServices && e.RowIndex >= 0) SelectServiceExecutable();
            };
            TableLayoutPanel management = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 70, Padding = new Padding(0, 6, 0, 0), RowCount = 2, ColumnCount = 5 };
            foreach (float share in new[] { 16F, 16F, 16F, 16F, 36F })
                management.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, share));
            management.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            management.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label managementLabel = new FlushLabel { Text = "Действия для выбранной службы", Tag = "muted", Font = new Font("Segoe UI", 9F, FontStyle.Bold), Dock = DockStyle.Fill, Margin = Padding.Empty, InkLeft = g => 3 };
            management.Controls.Add(managementLabel, 0, 0);
            management.SetColumnSpan(managementLabel, 4);
            Label startupLabel = new InputCaptionLabel { Text = "Режим запуска:", Tag = "muted", Font = new Font("Segoe UI", 9F, FontStyle.Bold), Dock = DockStyle.Fill, Margin = Padding.Empty };
            management.Controls.Add(startupLabel, 4, 0);
            startButton = MakeButton("Запустить", false);
            stopButton = MakeButton("Остановить", false);
            collectLogsButton = MakeButton("Собрать логи", false);
            collectLogsButton.Dock = DockStyle.Fill;
            collectLogsButton.Margin = new Padding(0, 0, ModuleNavigation.ActionGap, 0);
            collectLogsButton.Click += async delegate { await CollectLogsAsync(); };
            startButton.Dock = stopButton.Dock = DockStyle.Fill;
            startButton.Margin = stopButton.Margin = new Padding(0, 0, ModuleNavigation.ActionGap, 0);
            startupCombo.Dock = DockStyle.None;
            startupCombo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            startupCombo.Margin = Padding.Empty;
            startupCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            startupCombo.FlatStyle = FlatStyle.Flat;
            startupCombo.DrawMode = DrawMode.OwnerDrawFixed;
            ((BrandComboBox)startupCombo).HoverHighlight=false;
            startupCombo.ItemHeight=startupCombo.Font.Height+8;
            startupCombo.FontChanged+=delegate{startupCombo.ItemHeight=startupCombo.Font.Height+8;};
            Action matchPathField = delegate
            {
                if (!pathBox.Font.Equals(startupCombo.Font)) pathBox.Font = new Font(startupCombo.Font, startupCombo.Font.Style);
                pathField.Height = startupCombo.Height;
                ApplyPathTextInset();
            };
            startupCombo.SizeChanged += delegate { matchPathField(); };
            startupCombo.FontChanged += delegate { matchPathField(); };
            matchPathField();
            startupCombo.Items.AddRange(new object[] { "Автоматически", "Автоматически (отложенный запуск)", "Вручную", "Отключена" });
            startupCombo.DrawItem += DrawStartupItem;
            startupCombo.SelectionChangeCommitted += async delegate
            {
                ServiceEntry entry = SelectedService();
                int index = startupCombo.SelectedIndex;
                if (preview || bindingServices || !startupCombo.Enabled || entry == null ||
                    !entry.StartupKnown || index < 0 || index == StartupIndex(entry)) return;
                await RunServiceCommandAsync("startup", StartupValue(index));
            };
            startButton.Click += async delegate { await RunServiceCommandAsync("start", "none"); };
            stopButton.Click += async delegate { await RunServiceCommandAsync("stop", "none"); };
            management.Controls.Add(startButton, 0, 1);
            management.Controls.Add(stopButton, 1, 1);
            management.Controls.Add(collectLogsButton, 2, 1);
            var servicesButton = MakeButton("Открыть службы", false);
            servicesButton.Dock = DockStyle.Fill;
            servicesButton.Margin = new Padding(0, 0, ModuleNavigation.ActionGap, 0);
            servicesButton.Click += delegate { OpenServices(); };
            management.Controls.Add(servicesButton, 3, 1);
            Panel startupSlot = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            startupSlot.Controls.Add(startupCombo);
            startupSlot.Layout += delegate
            {
                int width = startupSlot.ClientSize.Width;
                startupCombo.SetBounds(0, (startupSlot.ClientSize.Height - startupCombo.Height) / 2, width, startupCombo.Height);
                int dropWidth=width;foreach(object item in startupCombo.Items)dropWidth=Math.Max(dropWidth,TextRenderer.MeasureText(Convert.ToString(item),startupCombo.Font).Width+40);
                startupCombo.DropDownWidth=dropWidth;
            };
            management.Controls.Add(startupSlot, 4, 1);
            servicesGrid.Margin = Padding.Empty;
            management.Margin = Padding.Empty;
            management.Dock = DockStyle.Fill;
            var serviceSlot=new Panel {Dock=DockStyle.Fill,Margin=Padding.Empty};servicesGrid.ScrollBars=ScrollBars.None;serviceScroll.UseCardBackground=true;serviceScroll.MaximumThumbLength=80;serviceScroll.Dock=DockStyle.Right;serviceScroll.Width=14;serviceScroll.Bind(servicesGrid);serviceSlot.Controls.Add(servicesGrid);serviceSlot.Controls.Add(serviceScroll);serviceLayout.Controls.Add(serviceSlot,0,3);
            serviceLayout.Controls.Add(management, 0, 4);
            layout.Controls.Add(registered, 0, 2);

            log.Dock = DockStyle.Fill;
            log.ReadOnly = true;
            log.Multiline = true;
            log.ScrollBars = ScrollBars.None;
            log.BorderStyle = BorderStyle.None;
            log.BackColor = Color.White;
            log.Font = new Font("Consolas", 9F);
            var liveJournal = new ModuleJournalPopup(this, log, () => palette);
            activity.Dock = DockStyle.Fill;
            activity.Margin = new Padding(12, 0, 0, 0);
            activity.TextAlign = ContentAlignment.MiddleLeft;
            activity.Font = new Font("Segoe UI", 8.5F);
            activity.Tag = "muted";
            activity.ForeColor = muted;
            activity.Text = "Локальный компьютер; автообновление каждые 10 с.";
            TableLayoutPanel footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), Padding = new Padding(0, 8, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var footerStatus = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            cancelServiceWait = MakeButton("Отменить ожидание", false);
            cancelServiceWait.Dock = DockStyle.Right;
            cancelServiceWait.AutoSize = true;
            cancelServiceWait.Padding = new Padding(8, 0, 8, 0);
            cancelServiceWait.Visible = false;
            cancelServiceWait.Click += delegate
            {
                if (serviceCommandCancellation != null) serviceCommandCancellation.Cancel();
            };
            footerStatus.Controls.Add(activity);
            footerStatus.Controls.Add(cancelServiceWait);
            footer.Controls.Add(footerStatus, 0, 0);
            Button menuButton = MakeButton("В меню", false);
            ModuleNavigation.Configure(menuButton);
            menuButton.Click += delegate { if (ModuleNavigation.ReturnToHub()) return; MenuRequested = true; Close(); };
            footer.Controls.Add(menuButton, 1, 0);
            Button showJournal = MakeButton("Журнал", false);
            showJournal.Click += delegate { liveJournal.Show(); };
            Button close = MakeButton("Закрыть", false);
            close.Click += delegate { Close(); };
            ModuleNavigation.StandardFooter(footer, showJournal, menuButton, close);
            TableWorkspace.CompactColumns(servicesGrid, (BrandButton)MakeButton("Сведения о строке", false), 1, 3);
            layout.Controls.Add(footer, 0, 4);
            var surface = TableWorkspace.WithFooter(layout, servicesGrid, footer);
            surface.Padding = layout.Padding;
            layout.Padding = Padding.Empty;
            Controls.Add(surface);
            Action fitHeight = delegate
            {
                if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
                float scale;
                int headingHeight, hintHeight, inputHeight, actionsHeight, managementButtonHeight;
                using (var graphics = CreateGraphics())
                {
                    scale = graphics.DpiY / 96F;
                    if (fileInput.ClientSize.Width > 0)
                    {
                        int chooseWidth = Math.Min((int)Math.Round(192 * scale), fileInput.ClientSize.Width * 28 / 100);
                        int sqlWidth = Math.Min((int)Math.Round(224 * scale), fileInput.ClientSize.Width * 34 / 100);
                        if (fileInput.ColumnStyles[1].Width != chooseWidth) fileInput.ColumnStyles[1].Width = chooseWidth;
                        if (fileInput.ColumnStyles[2].Width != sqlWidth) fileInput.ColumnStyles[2].Width = sqlWidth;
                    }
                    const TextFormatFlags labelFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                    headingHeight = Math.Max((int)Math.Round(32 * scale), TextRenderer.MeasureText(graphics, moduleTitle.Text, moduleTitle.Font, Size.Empty, labelFlags).Height);
                    hintHeight = Math.Max((int)Math.Round(22 * scale), TextRenderer.MeasureText(graphics, fileTitle.Text, fileTitle.Font, Size.Empty, labelFlags).Height);
                    inputHeight = Math.Max((int)Math.Round(38 * scale), Math.Max(pathField.Height,
                        Math.Max(((BrandButton)chooseButton).MeasureCaptionHeight(graphics),
                            Math.Max(((BrandButton)serviceSqlButton).MeasureCaptionHeight(graphics),
                                ((BrandButton)monitorServices).MeasureCaptionHeight(graphics)))));
                    actionsHeight = 0;
                    foreach (BrandButton button in actionButtons.Controls)
                        if (button.Width > 16)
                            actionsHeight = Math.Max(actionsHeight, button.MeasureCaptionHeight(graphics) + button.Margin.Vertical);
                    actionsHeight += actions.Padding.Vertical;
                    managementButtonHeight = management.Controls.OfType<BrandButton>().Where(button => button.Width > 16)
                        .Select(button => button.MeasureCaptionHeight(graphics)).DefaultIfEmpty(0).Max();
                }
                bool compact = ClientSize.Height / scale < 770;
                int banner = (int)Math.Round((compact ? 48 : 96) * scale);
                Size toggleSize = ThemeToggleButton.StandardSize(scale);
                int buttonGap = ModuleNavigation.ScaleGap(scale);
                int fileInputHeight = Math.Max(hintHeight, inputHeight) * 2 + buttonGap;
                int fileHeight = headingHeight + fileInputHeight + fileCard.Margin.Vertical + fileCard.Padding.Vertical
                    + (int)Math.Round((compact ? 4 : 10) * scale);
                actionsHeight = Math.Max(actionsHeight, (int)Math.Round((compact ? 46 : 56) * scale));
                int statusHeight = (int)Math.Round((compact ? 36 : 52) * scale);
                int managementHeight = Math.Max((int)Math.Round((compact ? 68 : 70) * scale),
                    Math.Max(startupCombo.Height, managementButtonHeight) + management.Padding.Vertical + (int)Math.Ceiling(management.RowStyles[0].Height));
                if (layout.RowStyles[0].Height == banner && layout.RowStyles[1].Height == fileHeight &&
                    themeSelector.RowStyles[1].Height == toggleSize.Height && themeToggleButton.Size == toggleSize &&
                    fileLayout.RowStyles[0].Height == headingHeight && fileLayout.RowStyles[2].Height == fileInputHeight &&
                    fileInput.RowStyles[1].Height == buttonGap && serviceLayout.RowStyles[0].Height == actionsHeight &&
                    serviceLayout.RowStyles[2].Height == statusHeight && serviceLayout.RowStyles[4].Height == managementHeight) return;
                layout.SuspendLayout();
                try
                {
                    layout.RowStyles[0].Height = banner;
                    layout.RowStyles[1].Height = fileHeight;
                    fileLayout.RowStyles[0].Height = headingHeight;
                    fileLayout.RowStyles[2].Height = fileInputHeight;
                    fileInput.RowStyles[1].Height = buttonGap;
                    serviceLayout.RowStyles[0].Height = actionsHeight;
                    serviceLayout.RowStyles[2].Height = statusHeight;
                    serviceLayout.RowStyles[4].Height = managementHeight;
                    management.Height = managementHeight;
                    header.Margin = new Padding(0, 0, 0, (int)Math.Round((compact ? 4 : 12) * scale));
                    header.Padding = new Padding(0, (int)Math.Round((compact ? 0 : 8) * scale), 0, 0);
                    themeSelector.RowStyles[1].Height = toggleSize.Height;
                    themeToggleButton.Size = toggleSize;
                    brandSlot.Visible = !compact;
                }
                finally { layout.ResumeLayout(true); }
            };
            bool fitHeightPending = false;
            Action scheduleFitHeight = delegate
            {
                if (fitHeightPending || !IsHandleCreated || IsDisposed || Disposing) return;
                fitHeightPending = true;
                BeginInvoke((MethodInvoker)delegate
                {
                    fitHeightPending = false;
                    if (!IsDisposed && !Disposing) fitHeight();
                });
            };
            ClientSizeChanged += delegate { scheduleFitHeight(); };
            DpiChanged += delegate { scheduleFitHeight(); };
            actionButtons.Layout += delegate { scheduleFitHeight(); };
            refreshButton.TextChanged += delegate { scheduleFitHeight(); };
            Shown += delegate { fitHeight(); };

            timer.Interval = 10000;
            timer.Tick += async delegate { if (autoRefreshToggle.Checked && !startupCombo.DroppedDown) await RefreshStatusAsync(true); };
            Shown += async delegate
            {
                if (preview) return;
                if (!String.IsNullOrWhiteSpace(initialPath)) await SetExecutableAsync(initialPath);
                else await RefreshStatusAsync(false);
                UpdateRefreshTimer();
            };
            VisibleChanged += delegate { UpdateRefreshTimer(); };
            FormClosing += OnFormClosing;
            FormClosed += delegate { closing = true; timer.Dispose(); toolTips.Dispose(); };
            AppendLog("Готово. Общий список служб BARS загрузится автоматически. Для новой службы выбери .exe службы BARS.");
            if (!String.IsNullOrEmpty(ApplicationStorage.MigrationWarning)) AppendLog(ApplicationStorage.MigrationWarning);
            if (!String.IsNullOrEmpty(managedStore.Warning))
            {
                AppendLog(managedStore.Warning);
                loggedStoreWarning = managedStore.Warning;
            }
            EnableDrop(this);
            SetTheme(!preview && ThemePreference.LoadDark(), false);
            UpdateActions();
            ResumeLayout(true);
        }

        protected override void OnLoad(EventArgs e)
        {
            Rectangle area=Screen.FromControl(this).WorkingArea;
            MinimumSize=new Size(Math.Min(MinimumSize.Width,area.Width),Math.Min(MinimumSize.Height,area.Height));
            if(WindowState==FormWindowState.Normal)Size=new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
            WindowPlacement.Constrain(this);
            base.OnLoad(e);
        }
        protected override void OnShown(EventArgs e)
        {
            WindowPlacement.Constrain(this);
            LayoutBrandImage(brandImage.Parent);
            base.OnShown(e);
        }

        private void UpdateRefreshTimer()
        {
            if (Visible && !closing && !operationRunning && !preview && autoRefreshToggle.Checked) timer.Start();
            else timer.Stop();
        }

        private void UpdateRefreshActivity()
        {
            activity.Text = "Локальный компьютер" + (lastChecked.HasValue ? "; проверено в " + lastChecked.Value.ToString("HH:mm:ss") : "") +
                (autoRefreshToggle.Checked ? "; автообновление каждые 10 с." : "; автообновление выключено.");
        }

        private Label MakeLabel(string text, float size, Color color, Rectangle bounds)
        {
            Label label = new FlushLabel { Text = text, Font = new Font("Segoe UI", size), ForeColor = color };
            label.Bounds = bounds;
            return label;
        }

        private Button MakeButton(string text, bool primary)
        {
            return new BrandButton { Text = text, Primary = primary, Palette = palette };
        }

        private void ApplyPathTextInset()
        {
            if (pathBox.IsDisposed || pathField.IsDisposed) return;
            int inset;
            using (Graphics graphics = pathField.CreateGraphics())
                inset = Math.Max(1, (int)Math.Round(8F * graphics.DpiX / 96F));
            // Center the actual native edit window, including its caret and selection.
            // Its normal single-line height prevents native text from sticking to the top
            // of the taller outer frame. Never paint over the edit's text.
            int height = pathBox.PreferredHeight;
            Rectangle bounds = new Rectangle(inset,
                Math.Max(1, (pathField.ClientSize.Height - height) / 2),
                Math.Max(1, pathField.ClientSize.Width - inset * 2), height);
            if (pathBox.Bounds != bounds) pathBox.Bounds = bounds;
        }
        private void LayoutBrandImage(Control slot)
        {
            if (slot.ClientSize.Width < 1 || slot.ClientSize.Height < 1 || brandImage.Image == null) return;
            double aspect = (double)brandImage.Image.Width / brandImage.Image.Height;
            int height = Math.Max(1, slot.ClientSize.Height - slot.Padding.Vertical);
            int width = Math.Max(1, (int)Math.Round(height * aspect));
            if (width > slot.ClientSize.Width - slot.Padding.Horizontal)
            {
                width = slot.ClientSize.Width - slot.Padding.Horizontal;
                height = Math.Max(1, (int)Math.Round(width / aspect));
            }
            width = Math.Min(slot.ClientSize.Width - slot.Padding.Horizontal, width + height * 3);
            Rectangle bounds = new Rectangle((slot.ClientSize.Width - width) / 2,
                (slot.ClientSize.Height - height) / 2, width, height);
            if (brandImage.Bounds != bounds) brandImage.Bounds = bounds;
        }

        internal void SetTheme(bool dark, bool persist)
        {
            palette = ThemePalette.Create(dark);
            serviceScroll.Palette=palette;serviceScroll.BackColor=palette.Surface;
            SuspendLayout();
            ApplyThemeTree(this, palette.Canvas);
            brandImage.Image = lightBrandLogo;
            ((ThemeToggleButton)themeToggleButton).Dark = dark;
            ((ThemeToggleButton)themeToggleButton).Palette = palette;
            themeToggleButton.AccessibleDescription = dark ? "Сейчас тёмная тема. Нажми, чтобы включить светлую." : "Сейчас светлая тема. Нажми, чтобы включить тёмную.";
            toolTips.SetToolTip(themeToggleButton, dark ? "Включить светлую тему" : "Включить тёмную тему");
            servicesGrid.BackgroundColor = palette.Surface;
            servicesGrid.GridColor = palette.Border;
            servicesGrid.DefaultCellStyle.BackColor = palette.Surface;
            servicesGrid.DefaultCellStyle.ForeColor = palette.Text;
            servicesGrid.DefaultCellStyle.SelectionBackColor = palette.RowSelection;
            servicesGrid.DefaultCellStyle.SelectionForeColor = palette.Text;
            servicesGrid.AlternatingRowsDefaultCellStyle.BackColor = palette.SurfaceAlt;
            servicesGrid.AlternatingRowsDefaultCellStyle.ForeColor = palette.Text;
            servicesGrid.AlternatingRowsDefaultCellStyle.SelectionBackColor = palette.RowSelection;
            servicesGrid.AlternatingRowsDefaultCellStyle.SelectionForeColor = palette.Text;
            servicesGrid.ColumnHeadersDefaultCellStyle.BackColor = palette.SurfaceAlt;
            servicesGrid.ColumnHeadersDefaultCellStyle.ForeColor = palette.Text;
            servicesGrid.ColumnHeadersDefaultCellStyle.SelectionBackColor = palette.SurfaceAlt;
            servicesGrid.ColumnHeadersDefaultCellStyle.SelectionForeColor = palette.Text;
            foreach (DataGridViewRow row in servicesGrid.Rows) StyleServiceRow(row);
            startupCombo.BackColor = palette.SurfaceAlt;
            startupCombo.ForeColor = palette.Text;
            ((BrandComboBox)startupCombo).Palette = palette;
            autoRefreshToggle.Palette = palette;
            ApplyStatusColor();
            ApplyNativeTheme();
            ResumeLayout(true);
            if (brandImage.Parent != null) LayoutBrandImage(brandImage.Parent);
            Invalidate(true);
            if (persist && !preview && !ThemePreference.TrySave(dark))
                AppendLog("Тема применена, но сохранить выбор для следующего запуска не удалось.");
        }

        private void ApplyThemeTree(Control control, Color background)
        {
            Card card = control as Card;
            if (card != null)
            {
                background = Convert.ToString(card.Tag) == "brand" ? Color.FromArgb(247, 250, 245) : palette.Surface;
                card.BorderColor = Convert.ToString(card.Tag) == "brand" ? palette.Accent : palette.Border;
            }
            control.BackColor = background;
            control.ForeColor = Convert.ToString(control.Tag) == "muted" ? palette.Muted : palette.Text;
            BrandButton button = control as BrandButton;
            if (button != null)
            {
                button.Palette = palette;
                button.BackColor = button.Primary || button.Selected ? palette.Accent : background;
                button.ForeColor = button.Primary || button.Selected ? palette.AccentText : palette.Text;
            }
            BrandTextBox input = control as BrandTextBox;
            if (input != null) input.Palette = palette;
            if (control == pathField)
            {
                background = palette.SurfaceAlt;
                control.BackColor = background;
                pathField.EdgeColor = palette.InputBorder;
                pathField.FocusColor = palette.SeaWave;
                pathField.Invalidate();
            }
            if (control == pathBox) control.BackColor = palette.SurfaceAlt;
            foreach (Control child in control.Controls) ApplyThemeTree(child, background);
        }

        private string WrapCellText(string text, Font font, int width)
        {
            var key = Tuple.Create(text, font, width);
            string formatted;
            if (wrappedText.TryGetValue(key, out formatted)) return formatted;
            if (wrappedText.Count >= 2048) wrappedText.Clear();
            formatted = WrapLongTokens(text, font, width);
            wrappedText.Add(key, formatted);
            return formatted;
        }

        private static string WrapLongTokens(string text, Font font, int width)
        {
            string[] words = text.Split(' ');
            for (int i = 0; i < words.Length; i++)
            {
                string word = words[i];
                if (TextRenderer.MeasureText(word, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width <= width) continue;
                var formatted = new System.Text.StringBuilder();
                string line = String.Empty;
                var elements = System.Globalization.StringInfo.GetTextElementEnumerator(word);
                while (elements.MoveNext())
                {
                    string element = elements.GetTextElement();
                    if (line.Length > 0 && TextRenderer.MeasureText(line + element, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width > width)
                    {
                        formatted.Append(line).Append('\n');
                        line = String.Empty;
                    }
                    line += element;
                }
                formatted.Append(line);
                words[i] = formatted.ToString();
            }
            return String.Join(" ", words);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyNativeTheme();
        }

        private void ApplyNativeTheme()
        {
            NativeWindowTheme.Apply(this, palette.Dark);
        }

        private void ApplyStatusColor()
        {
            statusTitle.ForeColor = statusTone == "error" ? palette.Danger :
                statusTone == "warning" ? palette.Warning :
                statusTone == "success" || statusTone == "info" ? palette.Good : palette.Text;
        }

        private void DrawStartupItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color background = selected ? palette.RowSelection : palette.SurfaceAlt;
            Color foreground = selected ? palette.Text : palette.Text;
            using (Brush brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, Convert.ToString(startupCombo.Items[e.Index]), startupCombo.Font,
                new Rectangle(e.Bounds.X + 7, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 12), e.Bounds.Height), foreground,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        }

        private ServiceEntry SelectedService()
        {
            return servicesGrid.CurrentRow == null ? null : servicesGrid.CurrentRow.Tag as ServiceEntry;
        }

        private void SelectServiceExecutable()
        {
            ServiceEntry entry = SelectedService();
            string executable;
            if (entry == null) return;
            if (!servicePaths.TryGetValue(entry.Name, out executable)) executable = null;
            if (String.Equals(selectedPath, executable, StringComparison.OrdinalIgnoreCase)) return;
            selectedPath = executable;
            selectedFileKind = ServiceFileKind.Unknown;
            revision++;
            pathBox.Text = executable ?? "Путь .exe этой службы недоступен";
            fileTitle.Text = executable == null ? "Выбери .exe для установки" : ExecutableArchitecture.FileCaption(executable);
            toolTips.SetToolTip(fileTitle,fileTitle.Text);
            SetSelectedMatches();
            ShowRegistrationStatus();
            ShowCatalogWarning();
            UpdateActions();
        }

        private void SetSelectedMatches()
        {
            List<ServiceEntry> found;
            matches = !String.IsNullOrEmpty(selectedPath) && indexedServices.TryGetValue(selectedPath, out found)
                ? new List<ServiceEntry>(found) : new List<ServiceEntry>();
            verified = catalogCurrent && !String.IsNullOrEmpty(selectedPath) &&
                (lastSnapshot.Complete || matches.Count > 0);
        }

        private void AcceptSnapshot(ServiceSnapshot snapshot)
        {
            if (snapshot == null || snapshot.Entries == null)
                throw new InvalidOperationException("Не удалось прочитать список служб Windows.");
            var index = new Dictionary<string, List<ServiceEntry>>(StringComparer.OrdinalIgnoreCase);
            var executableByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ServiceEntry entry in snapshot.Entries)
            {
                string executable;
                if (entry == null || String.IsNullOrEmpty(entry.Name) || !ExecutablePaths.TryGetExecutable(entry.BinaryPath, out executable)) continue;
                executableByName[entry.Name] = executable;
                List<ServiceEntry> group;
                if (!index.TryGetValue(executable, out group)) index.Add(executable, group = new List<ServiceEntry>());
                group.Add(entry);
            }
            indexedServices = index;
            lastSnapshot = snapshot;
            catalogCurrent = true;
            SetSelectedMatches();
            if (!String.IsNullOrEmpty(selectedPath) && matches.Count > 0)
            {
                knownExecutables.Add(selectedPath);
                managedStore.Remember(selectedPath);
            }

            var paths = new HashSet<string>(knownExecutables, StringComparer.OrdinalIgnoreCase);
            if (!String.IsNullOrEmpty(selectedPath)) paths.Add(selectedPath);
            var rows = new List<ServiceEntry>();
            var mappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            currentServiceNames.Clear();
            foreach (ServiceEntry entry in snapshot.Entries)
            {
                if (entry == null || String.IsNullOrEmpty(entry.Name)) continue;
                string executable;
                bool mapped = executableByName.TryGetValue(entry.Name, out executable);
                bool recognized =
                    mapped && Path.GetFileName(executable).Equals("HttpService.exe", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.Equals("HttpService", StringComparison.OrdinalIgnoreCase) ||
                    entry.DisplayName != null && entry.DisplayName.Equals("HttpService", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.StartsWith("DK.", StringComparison.OrdinalIgnoreCase) || entry.Name.StartsWith("Bars.", StringComparison.OrdinalIgnoreCase);
                if (!(recognized || mapped && paths.Contains(executable)) || !currentServiceNames.Add(entry.Name)) continue;
                rows.Add(entry);
                if (mapped) mappings[entry.Name] = executable;
            }
            // An incomplete read cannot establish that a previously known registration is gone.
            if (!snapshot.Complete)
                foreach (ServiceEntry entry in managedRows)
                {
                    string executable;
                    if (!currentServiceNames.Contains(entry.Name))
                    {
                        rows.Add(entry);
                        if (servicePaths.TryGetValue(entry.Name, out executable)) mappings[entry.Name] = executable;
                    }
                }
            managedRows = rows;
            servicePaths.Clear();
            foreach (KeyValuePair<string, string> mapping in mappings) servicePaths.Add(mapping.Key, mapping.Value);
            ShowMatches();
        }

        private void ShowCatalogWarning()
        {
            string warning = lastSnapshot == null ? String.Empty : lastSnapshot.Warning;
            string storeWarning = managedStore.Warning;
            if (!String.IsNullOrEmpty(storeWarning))
                warning = (String.IsNullOrEmpty(warning) ? "" : warning + " ") + storeWarning;
            if (storeWarning != loggedStoreWarning)
            {
                if (!String.IsNullOrEmpty(storeWarning)) AppendLog(storeWarning);
                loggedStoreWarning = storeWarning;
            }
            if (!String.IsNullOrEmpty(warning))
            {
                toolTips.SetToolTip(statusTitle, warning);
                if (!log.Text.Contains(warning)) AppendLog(warning);
            }
        }

        private static string StartupValue(int index)
        {
            string[] values = { "auto", "auto-delayed", "manual", "disabled" };
            return index >= 0 && index < values.Length ? values[index] : "none";
        }

        private static int StartupIndex(ServiceEntry entry)
        {
            if (!entry.StartupKnown) return -1;
            if (entry.StartMode == "Auto") return entry.DelayedAutoStart ? 1 : 0;
            if (entry.StartMode == "Manual") return 2;
            if (entry.StartMode == "Disabled") return 3;
            return -1;
        }

        private void UpdateServiceControls()
        {
            ServiceEntry entry = SelectedService();
            bool available = entry != null && catalogCurrent && currentServiceNames.Contains(entry.Name) && (!operationRunning || changingStartupMode);
            bool pending = entry != null && (entry.State ?? String.Empty).EndsWith("Pending", StringComparison.Ordinal);
            startButton.Enabled = available && !pending && entry.State == "Stopped" && entry.StartMode != "Disabled";
            stopButton.Enabled = available && !pending && (entry.State == "Running" || entry.State == "Paused") && entry.CanStop;
            startupCombo.Enabled = available && entry.StartupKnown && !changingStartupMode;
            if (!changingStartupMode) startupCombo.SelectedIndex = entry == null ? -1 : StartupIndex(entry);
            collectLogsButton.Text = logArchiveRunning ? "Отменить сбор" : "Собрать логи";
            collectLogsButton.Enabled = logArchiveRunning
                ? logArchiveCancellation != null && !logArchiveCancellation.IsCancellationRequested
                : available && servicePaths.ContainsKey(entry.Name);
        }

        private void EnableDrop(Control control)
        {
            control.AllowDrop = true;
            control.DragEnter += delegate(object sender, DragEventArgs e)
            {
                e.Effect = !operationRunning && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            };
            control.DragDrop += async delegate(object sender, DragEventArgs e)
            {
                if (operationRunning) return;
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || paths.Length == 0) return;
                if (paths.Length != 1)
                {
                    BrandMessageBox.Show(this, "Перетащи один .exe службы BARS. Утилита выполняет процедуры для одного .exe за раз.", "Выбор службы", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                await SetExecutableAsync(paths[0]);
            };
            foreach (Control child in control.Controls) EnableDrop(child);
        }

        private async void SelectFile()
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "Выбери службу Барса";
                dialog.Filter = ".exe службы BARS (*.exe)|*.exe";
                dialog.CheckFileExists = true;
                dialog.Multiselect = false;
                dialog.InitialDirectory = ServiceFilePickerDirectory.Read();
                if (ScopedDialogs.Show(this, dialog) == DialogResult.OK)
                {
                    await SetExecutableAsync(dialog.FileName);
                    if (String.Equals(selectedPath, Path.GetFullPath(dialog.FileName), StringComparison.OrdinalIgnoreCase))
                        ServiceFilePickerDirectory.Save(Path.GetDirectoryName(selectedPath));
                }
            }
        }

        private async Task SetExecutableAsync(string path)
        {
            if (operationRunning) return;
            try
            {
                string fullPath = Path.GetFullPath(path);
                if (!String.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                    throw new ArgumentException("Выбери существующий файл с расширением .exe.");
                if (String.Equals(ExecutablePaths.Normalize(fullPath), ExecutablePaths.Normalize(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Выбери .exe-файл службы, а не сам Менеджер автоматизации Барс.");
                selectedPath = fullPath;
                selectedFileKind = ServiceFileInspection.Identify(fullPath, installProfiles.Get(fullPath).Mode == ServiceInstallMode.ManagedDotNet);
                revision++;
                verified = false;
                focusSelectedExecutable = true;
                SetHint(String.Empty);
                matches.Clear();
                bindingServices = true;
                try { servicesGrid.ClearSelection(); servicesGrid.CurrentCell = null; }
                finally { bindingServices = false; }
                UpdateServiceControls();
                pathBox.Text = fullPath;
                fileTitle.Text = ExecutableArchitecture.FileCaption(fullPath);
                toolTips.SetToolTip(fileTitle,fileTitle.Text);
                SetStatus("Проверяем регистрацию…", "Читаем список служб локального компьютера…", muted);
                AppendLog("Выбран файл: " + fullPath);
                UpdateActions();
                await RefreshStatusAsync(false);
            }
            catch (Exception ex)
            {
                BrandMessageBox.Show(this, ex.Message, "Не удалось выбрать .exe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private async Task RefreshStatusAsync(bool quiet)
        {
            if (preview || closing || operationRunning || refreshing) return;
            refreshing = true;
            int currentRevision = revision;
            UpdateActions();
            try
            {
                ServiceSnapshot snapshot = await Task.Run(() => PerformanceTrace.Measure("services.catalog.worker", readCatalog));
                if (closing) return;
                if (currentRevision != revision) return;
                AcceptSnapshot(snapshot);
                if (!String.IsNullOrEmpty(selectedPath) && !snapshot.Complete && matches.Count == 0)
                    SetStatus("Статус регистрации неизвестен", snapshot.Warning, Color.DarkOrange);
                else
                {
                    ShowRegistrationStatus();
                }
                ShowCatalogWarning();
                lastChecked = DateTime.Now;
                UpdateRefreshActivity();
                if (!quiet)
                {
                    AppendLog("Проверка завершена. Служб: " + managedRows.Count + ". Для выбранного .exe: " + matches.Count + ".");
                    if (!String.IsNullOrEmpty(snapshot.Warning)) AppendLog(snapshot.Warning);
                }
            }
            catch (Exception ex)
            {
                if (!closing && currentRevision == revision)
                {
                    verified = false;
                    catalogCurrent = false;
                    currentServiceNames.Clear();
                    matches.Clear();
                    SetStatus("Статус не удалось проверить", ex.Message, Color.Firebrick);
                    if (!quiet) AppendLog("Ошибка проверки: " + ex.Message);
                    SetHint(String.Empty);
                    activity.Text = "Ошибка чтения служб. Отображается последнее известное состояние. Повтори проверку.";
                }
            }
            finally
            {
                refreshing = false;
                if (!closing)
                {
                    UpdateActions();
                    if (currentRevision != revision)
                        BeginInvoke((Action)(async delegate { await RefreshStatusAsync(false); }));
                }
            }
        }

        private void ShowMatches()
        {
            ServiceEntry previous = SelectedService();
            string previousName = previous == null ? null : previous.Name;
            string desiredName = focusSelectedExecutable ? null : previousName;
            if (focusSelectedExecutable)
                foreach (ServiceEntry entry in managedRows)
                {
                    string executable;
                    if (servicePaths.TryGetValue(entry.Name, out executable) &&
                        String.Equals(executable, selectedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        desiredName = entry.Name;
                        break;
                    }
                }
            bool unchanged;
            bool rebuild = !GridRowIdentitiesUnchanged(out unchanged);
            if (unchanged && !focusSelectedExecutable)
            {
                UpdateServiceControls();
                return;
            }
            int scrollRow = servicesGrid.FirstDisplayedScrollingRowIndex;
            bindingServices = true;
            try
            {
                using (servicesGrid.BatchUpdate())
                {
                    if (rebuild)
                    {
                        servicesGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
                        servicesGrid.Rows.Clear();
                        foreach (ServiceEntry entry in managedRows)
                        {
                            int index = servicesGrid.Rows.Add(entry.DisplayName, entry.Name,
                                currentServiceNames.Contains(entry.Name) ? StateText(entry.State) : "Не проверено", RenderedStartupMode(entry));
                            DataGridViewRow row = servicesGrid.Rows[index];
                            row.Tag = entry;
                            row.Cells[0].ToolTipText = entry.DisplayName + Environment.NewLine + entry.BinaryPath;
                            foreach (DataGridViewCell cell in row.Cells)
                                if (cell.ColumnIndex != 0) cell.ToolTipText = Convert.ToString(cell.Value);
                            StyleServiceRow(row);
                        }
                    }
                    else for (int i = 0; i < managedRows.Count; i++)
                    {
                        ServiceEntry entry = managedRows[i];
                        DataGridViewRow row = servicesGrid.Rows[i];
                        row.Tag = entry;
                        string state = currentServiceNames.Contains(entry.Name) ? StateText(entry.State) : "Не проверено";
                        bool stateChanged = !String.Equals(row.Cells[2].Value as string, state, StringComparison.Ordinal);
                        string[] values = { entry.DisplayName, entry.Name, state, RenderedStartupMode(entry) };
                        for (int column = 0; column < values.Length; column++)
                        {
                            DataGridViewCell cell = row.Cells[column];
                            if (Convert.ToString(cell.Value) != values[column]) cell.Value = values[column];
                            string tip = column == 0 ? entry.DisplayName + Environment.NewLine + entry.BinaryPath : values[column];
                            if (cell.ToolTipText != tip) cell.ToolTipText = tip;
                        }
                        if (stateChanged) StyleServiceRow(row);
                    }
                    if (rebuild || focusSelectedExecutable)
                    {
                        servicesGrid.ClearSelection();
                        servicesGrid.CurrentCell = null;
                        if (desiredName != null)
                            foreach (DataGridViewRow row in servicesGrid.Rows)
                                if (String.Equals(((ServiceEntry)row.Tag).Name, desiredName, StringComparison.OrdinalIgnoreCase))
                                { servicesGrid.CurrentCell = row.Cells[0]; row.Selected = true; break; }
                    }
                    if (rebuild) servicesGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
                    if (rebuild && scrollRow >= 0 && scrollRow < servicesGrid.Rows.Count)
                        servicesGrid.FirstDisplayedScrollingRowIndex = scrollRow;
                }
            }
            finally
            {
                bindingServices = false;
                focusSelectedExecutable = false;
            }
            UpdateServiceControls();
        }

        private static string RenderedStartupMode(ServiceEntry entry)
        {
            return !entry.StartupKnown ? "Не удалось прочитать" :
                entry.StartMode == "Auto" && entry.DelayedAutoStart ? "Автоматически (отложенный запуск)" : ModeText(entry.StartMode);
        }

        private bool GridRowIdentitiesUnchanged(out bool unchanged)
        {
            unchanged = false;
            if (servicesGrid.Rows.Count != managedRows.Count) return false;
            unchanged = true;
            for (int i = 0; i < managedRows.Count; i++)
            {
                ServiceEntry entry = managedRows[i];
                DataGridViewRow row = servicesGrid.Rows[i];
                if (Convert.ToString(row.Cells[1].Value) != entry.Name) { unchanged = false; return false; }
                if (!unchanged) continue;
                var cells = row.Cells;
                string state = currentServiceNames.Contains(entry.Name) ? StateText(entry.State) : "Не проверено";
                unchanged = cells[0].Value as string == entry.DisplayName &&
                    cells[2].Value as string == state && cells[3].Value as string == RenderedStartupMode(entry) &&
                    cells[0].ToolTipText == entry.DisplayName + Environment.NewLine + entry.BinaryPath;
            }
            // PID and permissions may have changed without changing the displayed columns.
            if (unchanged)
            {
                for (int i = 0; i < managedRows.Count; i++) servicesGrid.Rows[i].Tag = managedRows[i];
            }
            return true;
        }

        private void ShowRegistrationStatus()
        {
            if (String.IsNullOrEmpty(selectedPath))
                SetStatus("Службы и агенты", managedRows.Count > 0
                    ? "Зарегистрированных служб: " + managedRows.Count + ". Выбери строку для управления или .exe-файл для установки."
                    : "Выбери .exe службы BARS. Найденные регистрации сохранятся в общем списке.", muted);
            else if (!verified)
                SetStatus("Статус регистрации неизвестен", lastSnapshot == null ? "Обнови список служб." : lastSnapshot.Warning, Color.DarkOrange);
            else if (matches.Count == 0)
            {
                if (selectedFileKind == ServiceFileKind.OrdinaryProgram)
                    SetStatus("Выбрана обычная программа", "Открой модуль «Прикладные программы».", muted);
                else if (selectedFileKind == ServiceFileKind.Unknown)
                    SetStatus("Поддержка установки как службы не подтверждена", "Проверь инструкцию к выбранному файлу.", muted);
                else if (ServiceInstallProfile.IsDkLinkMark(selectedPath))
                    SetStatus("DKLinkMark готова к регистрации", "Выбери учётную запись Windows. Запуск будет отложенным автоматическим.", muted);
                else if (selectedFileKind == ServiceFileKind.WindowsWidget)
                    SetStatus("Виджет можно зарегистрировать средствами Windows", "Для установки проверь пути IndexPath и PublicPath в appsettings.json.", muted);
                else
                    SetStatus("Распознан установщик службы", "Регистрация по выбранному пути пока отсутствует.", muted);
            }
            else
            {
                string title = matches.Count == 1 ? RegistrationText(matches[0].State)
                    : "Зарегистрировано служб: " + matches.Count;
                SetStatus(title, String.Empty, Color.FromArgb(21, 128, 85));
            }
            SetHint(matches.Count > 1
                ? "Процедура -u относится к .exe службы и может удалить все связанные с ним службы."
                : String.Empty);
        }

        private void SetHint(string text)
        {
            hint.Text = String.Empty;
            hint.Visible = false;
            toolTips.SetToolTip(removeButton, text);
        }

        private async Task ConfigureInstallProfile()
        {
            if (operationRunning || String.IsNullOrEmpty(selectedPath)) return;
            using (ServiceAccountDialog dialog = new ServiceAccountDialog(palette, installProfiles.Get(selectedPath), false))
            {
                if (await ModuleNavigation.ShowOwnedAsync(this, dialog) != DialogResult.OK) return;
                if (!installProfiles.Save(dialog.Profile)) AppendLog(installProfiles.Warning);
                else AppendLog("Настройки установки .exe службы BARS сохранены.");
            }
            ShowRegistrationStatus();
            ShowCatalogWarning();
            UpdateActions();
        }

        private bool TryGetSelectedLogSource(out string serviceName, out string executable)
        {
            serviceName = executable = null;
            ServiceEntry entry = SelectedService();
            if (entry == null || !catalogCurrent || !currentServiceNames.Contains(entry.Name) || operationRunning || refreshing) return false;
            if (!servicePaths.TryGetValue(entry.Name, out executable) || String.IsNullOrEmpty(executable)) return false;
            serviceName = entry.Name;
            return true;
        }

        private async Task CollectLogsAsync()
        {
            if (logArchiveRunning)
            {
                if (logArchiveCancellation != null) logArchiveCancellation.Cancel();
                UpdateActions();
                return;
            }
            string serviceName, executable;
            if (!TryGetSelectedLogSource(out serviceName, out executable)) return;
            logArchiveCancellation = new CancellationTokenSource();
            CancellationToken token = logArchiveCancellation.Token;
            logArchiveRunning = operationRunning = true;
            timer.Stop();
            UpdateActions();
            try
            {
                activity.Text = "Читаем папки логов выбранной службы…";
                List<LogDateFolder> folders = await Task.Factory.StartNew(delegate
                {
                    ServiceLogArchive.ValidateSource(executable, new LogArchiveSelection(), token);
                    return ServiceLogArchive.ListDateFolders(executable, token);
                });
                token.ThrowIfCancellationRequested();
                LogArchiveSelection selection;
                using (LogArchiveDialog dialog = new LogArchiveDialog(palette, serviceName, folders, DateTime.Today))
                {
                    if (await ModuleNavigation.ShowOwnedAsync(this, dialog) != DialogResult.OK) return;
                    selection = dialog.Selection;
                }
                string destination;
                using (SaveFileDialog dialog = new SaveFileDialog
                {
                    Title = "Сохрани логи службы " + serviceName,
                    Filter = "ZIP-архив (*.zip)|*.zip", DefaultExt = "zip", AddExtension = true,
                    OverwritePrompt = true, CheckPathExists = true,
                    FileName = ServiceLogArchive.BuildSuggestedFileName(serviceName, selection, DateTime.Now)
                })
                {
                    if (ScopedDialogs.Show(this, dialog) != DialogResult.OK) return;
                    destination = dialog.FileName;
                }
                token.ThrowIfCancellationRequested();
                SetStatus("Собираем логи…", serviceName + ": ZIP создаётся без остановки службы.", blue);
                AppendLog("Сбор TXT/LOG-логов службы " + serviceName + ".");
                activity.Text = "Создаём ZIP… Для отмены нажми «Отменить сбор».";
                LogArchiveResult result = await Task.Factory.StartNew(delegate
                    { return ServiceLogArchive.Create(executable, serviceName, destination, selection, token); });
                if (closing) return;
                SetStatus("Логи собраны", "Файлов: " + result.FileCount + ". Архив: " + destination, Color.FromArgb(21, 128, 85));
                AppendLog("Логи службы " + serviceName + " сохранены: " + destination + ". Файлов: " + result.FileCount + ".");
                activity.Text = "Архив сохранён в " + DateTime.Now.ToString("HH:mm:ss") + ".";
            }
            catch (OperationCanceledException)
            {
                if (!closing) { SetStatus("Сбор логов отменён", "Незавершённый ZIP-архив не сохранён.", muted); AppendLog("Сбор логов службы " + serviceName + " отменён."); }
            }
            catch (Exception ex)
            {
                if (!closing) { SetStatus("Не удалось собрать логи", ex.Message, Color.Firebrick); AppendLog("Ошибка сбора логов службы " + serviceName + ": " + ex.Message); }
            }
            finally
            {
                logArchiveRunning = operationRunning = false;
                logArchiveCancellation.Dispose();
                logArchiveCancellation = null;
                if (!closing)
                {
                    UpdateRefreshTimer();
                    UpdateActions();
                    if (closeAfterLogArchive) BeginInvoke((Action)Close);
                }
            }
        }

        private async Task RunOperationAsync(bool install)
        {
            if (operationRunning || refreshing || !verified || String.IsNullOrEmpty(selectedPath)) return;
            string executable = selectedPath;
            ServiceInstallProfile installProfile = installProfiles.Get(executable);
            ServiceFileKind fileKind = ServiceFileInspection.Identify(executable, installProfile.Mode == ServiceInstallMode.ManagedDotNet);
            if (install && fileKind == ServiceFileKind.OrdinaryProgram)
            {
                SetStatus("Выбрана обычная программа", "Открой модуль «Прикладные программы».", muted);
                return;
            }
            if (install && fileKind == ServiceFileKind.Unknown &&
                BrandMessageBox.Show(this,
                    "Поддержка установки как службы не подтверждена. Продолжай, только если в инструкции к этому файлу указан ключ -i. Запустить штатную установку?",
                    "Проверка файла", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            if (install && fileKind == ServiceFileKind.WindowsWidget &&
                BrandMessageBox.Show(this,
                    "Зарегистрировать службу Bars.BackendWidget средствами Windows? Перед этим проверь, что IndexPath и PublicPath в appsettings.json содержат полный путь до папки widgets.",
                    "Установка виджета", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            if (install && FiscalAgentPrerequisites.AppliesTo(executable) &&
                BrandMessageBox.Show(this, FiscalAgentPrerequisites.Warning(executable),
                    "Проверка совместимости", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            string accountPassword = null;
            operationRunning = true;
            timer.Stop();
            UpdateActions();
            SetStatus(install ? "Устанавливаем службу…" : "Удаляем регистрацию…", "Подтверди запрос Windows на права администратора, если он появится.", blue);
            activity.Text = "Выполняется процедура…";
            IDisposable systemOperation = null;
            Task detachedProcedure = null;
            try
            {
                if (install && installProfile.Mode == ServiceInstallMode.ManagedDotNet &&
                    (installProfile.UsesServiceControlManager || installProfile.Account == InstallAccountKind.User))
                {
                    string warning;
                    bool savedPassword = installProfile.TryGetSavedPassword(out accountPassword, out warning);
                    if (!String.IsNullOrEmpty(warning)) AppendLog(warning);
                    if (installProfile.UsesServiceControlManager || !installProfiles.HasStoredProfile(executable) || !savedPassword)
                    {
                        using (ServiceAccountDialog dialog = new ServiceAccountDialog(palette, installProfile, true))
                        {
                            if (await ModuleNavigation.ShowOwnedAsync(this, dialog) != DialogResult.OK)
                            {
                                SetStatus("Установка отменена", "Учётная запись не подтверждена. Служба не изменена.", muted);
                                return;
                            }
                            installProfile = dialog.Profile;
                            accountPassword = dialog.Password;
                            if (!installProfiles.Save(installProfile)) AppendLog(installProfiles.Warning);
                        }
                    }
                }
                procedureWaitCancellation = new CancellationTokenSource();
                if (closeAfterServiceAction) procedureWaitCancellation.Cancel();
                CancellationToken waitCancellation = procedureWaitCancellation.Token;
                waitCancellation.ThrowIfCancellationRequested();
                UpdateActions();
                systemOperation = await WindowsOperationQueue.EnterAsync(
                    () => activity.Text = WindowsOperationQueue.WaitingFor(WindowsOperationQueue.Resource.Services),
                    () => closing || waitCancellation.IsCancellationRequested, WindowsOperationQueue.Resource.Services,
                    Path.GetFileName(executable));
                waitCancellation.ThrowIfCancellationRequested();
                activity.Text = "Выполняется процедура…";
                if (install && String.Equals(Path.GetFileName(executable), "Bars.PaymentProcessing.Service.exe", StringComparison.OrdinalIgnoreCase))
                {
                    ServiceSnapshot snapshot = await Task.Factory.StartNew<ServiceSnapshot>(readCatalog);
                    if (closing) return;
                    AcceptSnapshot(snapshot);
                    ServiceEntry registered = snapshot.Entries.Find(entry =>
                        String.Equals(entry.Name, "Bars.PaymentProcessing.Service", StringComparison.OrdinalIgnoreCase) ||
                        String.Equals(entry.DisplayName, "Барс. Служба платежей", StringComparison.OrdinalIgnoreCase));
                    if (registered != null)
                    {
                        string detail = "Windows уже содержит регистрацию «" + registered.Name + "». " +
                            "Путь текущей службы: " + registered.BinaryPath + ". Для замены версии сначала удали текущую регистрацию.";
                        SetStatus("Служба платежей уже зарегистрирована", detail, Color.DarkOrange);
                        AppendLog(detail);
                        activity.Text = "Установка не запущена.";
                        return;
                    }
                    if (!snapshot.Complete)
                        throw new InvalidOperationException("Не удалось проверить все регистрации Windows. Обнови статус и повтори установку.");
                }
                var removal = new RemovalProcesses();
                if(!NssmServiceProcess.IsWrapper(executable)) removal.Paths.Add(executable);
                if (!install)
                {
                    if (installProfile.UsesServiceControlManager)
                    {
                        var before = await Task.Run(readCatalog);
                        if (closing) return;
                        AcceptSnapshot(before);
                        await CaptureRemovalAsync(removal,before);
                    }
                    else if (!await PrepareTrackedRemovalAsync(executable,waitCancellation,removal)) return;
                }
                waitCancellation.ThrowIfCancellationRequested();
                string[] removalNames=install?new string[0]:matches.ConvertAll(entry=>entry.Name).ToArray();
                var selectedRemoval=install?null:SelectedService();
                string selectedRemovalName=selectedRemoval==null?null:selectedRemoval.Name;
                string recoveredRemovalName=null;
                int exitCode;
                bool processStillRunning = false;
                int procedureProcessId = 0;
                var detachedExit = new TaskCompletionSource<int>();
                ProcedureWaitReason waitReason = ProcedureWaitReason.Exited;
                string executionDetail = String.Empty;
                if (fileKind == ServiceFileKind.WindowsWidget)
                {
                    if (!install && matches.Count != 1)
                        throw new InvalidOperationException("Для удаления виджета выбери файл с одной зарегистрированной службой.");
                    ProcessStartInfo startInfo = install ? ServiceFileInspection.CreateWidget(executable) :
                        ServiceManagement.BuildHelperStartInfo(Application.ExecutablePath, matches[0].Name, "delete", "none");
                    AppendLog(install ? "Регистрируем виджет средствами Windows…" : "Удаляем регистрацию виджета средствами Windows…");
                    exitCode = await Task.Factory.StartNew(delegate
                    {
                        using (Process process = Process.Start(startInfo))
                        {
                            if (process == null) throw new InvalidOperationException("Windows не запустила процедуру регистрации.");
                            return WaitForServiceCommand(process, waitCancellation);
                        }
                    });
                }
                else if (installProfile.Mode == ServiceInstallMode.ManagedDotNet)
                {
                    AppendLog((install ? "Установка" : "Удаление") +
                        (installProfile.UsesServiceControlManager ? " DKLinkMark средствами Windows: " : " службы BARS в особом режиме .NET: ") +
                        executable + ".");
                    ProfileInstallResult result = await Task.Factory.StartNew(delegate
                        { return ServiceProfileInstaller.Execute(Application.ExecutablePath, installProfile, accountPassword, !install, waitCancellation); });
                    exitCode = result.ExitCode;
                    executionDetail = result.Message;
                    if (!String.IsNullOrEmpty(executionDetail)) AppendLog(executionDetail);
                }
                else
                {
                    if(install&&String.Equals(Path.GetFileName(executable),"HttpService.exe",StringComparison.OrdinalIgnoreCase))
                    {
                        AppendLog("Подготавливаем полный путь к расширению HttpService…");
                        int prepareCode=await Task.Factory.StartNew(delegate
                        {
                            using(var helper=Process.Start(ServiceManagement.BuildHelperStartInfo(
                                Application.ExecutablePath,executable,"prepare-http","none")))
                                return WaitForServiceCommand(helper,waitCancellation);
                        });
                        if(prepareCode!=0)throw new IOException("Не удалось подготовить конфиг HttpService. Код "+prepareCode+".");
                        waitCancellation.ThrowIfCancellationRequested();
                    }
                    AppendLog("Запуск .exe службы BARS: \"" + executable + "\" " + (install ? "-i" : "-u"));
                    ProcessStartInfo startInfo = ServiceActions.BuildStartInfo(executable, install);
                    ProcedureWaitResult completion = await Task.Factory.StartNew(delegate
                    {
                        Process process = Process.Start(startInfo);
                        if (process == null) throw new InvalidOperationException("Windows не вернула процесс службы BARS.");
                        try
                        {
                            procedureProcessId = process.Id;
                            var result = ProcedureWait.Run(process.WaitForExit, delegate { return process.ExitCode; },
                                readCatalog, executable, install, waitCancellation,
                                delegate(int seconds) { PostLog("Ждём завершения процедуры (" + seconds + " с)…"); });
                            if (!result.Exited)
                            {
                                RemovalProcesses.Procedure(process,executable,install,PostLog);
                                Process pending = process;
                                detachedProcedure = Task.Run(() => { using (pending) {
                                    pending.WaitForExit();
                                    detachedExit.TrySetResult(pending.ExitCode);
                                    PostLog("Процедура PID " + pending.Id + " завершена. Код выхода: " + pending.ExitCode);
                                } });
                                process = null;
                            }
                            return result;
                        }
                        finally { if (process != null) process.Dispose(); }
                    });
                    exitCode = completion.ExitCode;
                    processStillRunning = !completion.Exited;
                    waitReason = completion.Reason;
                }
                if (closing || closeAfterServiceAction) return;
                AppendLog(processStillRunning
                    ? "Ожидание завершено. Процесс процедуры " + procedureProcessId + " ещё не завершился. Проверяем регистрацию…"
                    : "Выполнение работы со службой BARS завершено. Код выхода: " + exitCode + ".");
                if (detachedProcedure != null && PaymentInstallerRegistered(executable, install, waitReason))
                {
                    // This vendor installer stays open after creating the SCM entry.
                    // Continue tracking its process while releasing the queue for other SCM commands.
                    ObserveServiceTask(detachedProcedure);
                    detachedProcedure = null;
                    systemOperation.Dispose();
                    systemOperation = null;
                    AppendLog("Служба платежей зарегистрирована. Команды Windows доступны, хотя процесс установки ещё открыт.");
                }
                if(!install&&!processStillRunning&&exitCode!=1602&&exitCode!=unchecked((int)0x80008096)&&
                    (exitCode==1060||removalNames.Length>0))
                {
                    var current=await Task.Factory.StartNew<ServiceSnapshot>(readCatalog);
                    waitCancellation.ThrowIfCancellationRequested();
                    if(closing||closeAfterServiceAction)return;
                    AcceptSnapshot(current);
                    var target=ServiceRemovalRecovery.Resolve(current,executable,removalNames,selectedRemovalName);
                    if(target==null&&exitCode==1060)
                    {
                        exitCode=0;
                        AppendLog("Процедура вернула 1060, повторная проверка подтвердила отсутствие регистрации выбранного EXE.");
                    }
                    else if(target!=null)
                    {
                        string question="После штатной процедуры Windows по-прежнему показывает регистрацию «"+
                            target.Name+"» для выбранного EXE:\r\n"+executable+
                            "\r\n\r\nУдалить эту регистрацию средствами Windows? Файлы программы и настройки сохранятся.";
                        if(BrandMessageBox.Show(this,question,"Удаление регистрации службы",MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                            throw new OperationCanceledException();
                        waitCancellation.ThrowIfCancellationRequested();
                        if(closing||closeAfterServiceAction)return;
                        recoveredRemovalName=target.Name;
                        string expectedPath=ServiceManagement.EncodeExpectedExecutable(executable);
                        AppendLog("Удаляем подтверждённую регистрацию Windows: "+target.Name+". Путь: "+executable+".");
                        exitCode=await Task.Factory.StartNew(delegate
                        {
                            using(var helper=Process.Start(ServiceManagement.BuildHelperStartInfo(
                                Application.ExecutablePath,target.Name,"delete-matching",expectedPath)))
                                return WaitForServiceCommand(helper,waitCancellation);
                        });
                        executionDetail="Удаление регистрации «"+target.Name+"» средствами Windows. Код "+exitCode+".";
                        AppendLog(executionDetail);
                    }
                }
                if(exitCode==unchecked((int)0x80008096))
                {
                    AppendLog("Не удалось найти совместимую версию фреймворка. Программа службы не дошла до выполнения ключа установки/удаления.");
                    AppendLog("Что проверить: рядом с EXE открой .runtimeconfig.json и проверь требуемую ветку .NET и разрядность службы. Установи обычный .NET Runtime и ASP.NET Core Runtime нужной ветки и той же разрядности. Более новые основные ветки (например .NET 9/10) не заменяют .NET 8.");
                    AppendLog("Важно: патч обычного .NET Runtime должен соответствовать требованиям установленного ASP.NET Core. Например, ASP.NET Core 8.0.33 требует .NET Runtime 8.0.33; 8.0.32 недостаточно. После установки совместимого runtime повтори операцию. Удалять старые runtime и менять конфиг службы не требуется.");
                    if(!install&&verified&&matches.Count==1&&BrandMessageBox.Show(this,"EXE не запускается из-за отсутствующего .NET. Удалить регистрацию службы «"+matches[0].Name+"» средствами Windows?\r\n\r\nМенеджер остановит эту службу и удалит её регистрацию. Файлы и настройки останутся; дополнительные действия штатного деинсталлятора не выполняются.","Удаление службы без .NET",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                    {
                        string name=matches[0].Name;AppendLog("Удаляем регистрацию средствами Windows без запуска EXE: "+name);
                        exitCode=await Task.Factory.StartNew(delegate{using(var helper=Process.Start(ServiceManagement.BuildHelperStartInfo(Application.ExecutablePath,name,"delete-matching",
                            ServiceManagement.EncodeExpectedExecutable(executable)))){return WaitForServiceCommand(helper,waitCancellation);}});
                        AppendLog(exitCode==0?"Windows приняла запрос удаления регистрации. Если служба ещё видна, закрой оснастку служб и обнови список: удаление может ожидать освобождения системных дескрипторов.":"Windows не смогла удалить регистрацию. Код: "+exitCode+". Проверь права администратора и возможность остановки службы.");
                    }
                    else if(!install)AppendLog("Без запуска EXE можно удалить регистрацию средствами Windows; это требует однозначно найденной службы. Выбери установленную службу в таблице и повтори удаление. Файлы при таком удалении не стираются.");
                }
                SetStatus("Проверяем результат…", "Повторно читаем регистрацию службы после выполнения процедуры…", blue);
                Exception lastError = null;
                verified = false;
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    if (closing) return;
                    try
                    {
                        ServiceSnapshot snapshot = await Task.Factory.StartNew<ServiceSnapshot>(readCatalog);
                        if (closing) return;
                        AcceptSnapshot(snapshot);
                        lastError = null;
                        if (!snapshot.Complete) lastError = new InvalidOperationException(snapshot.Warning);
                        if (verified && ((install && matches.Count > 0) ||
                            (!install&&ServiceRemovalRecovery.Removed(snapshot,executable,recoveredRemovalName)))) break;
                    }
                    catch (Exception ex) { lastError = ex; verified = false; catalogCurrent = false; currentServiceNames.Clear(); }
                    if (attempt < 5) await Task.Delay(1000);
                }
                if (closing) return;
                bool expected = verified && (install ? matches.Count > 0 :
                    recoveredRemovalName==null?matches.Count==0:!currentServiceNames.Contains(recoveredRemovalName));
                if(!install&&exitCode==1060&&expected)exitCode=0;
                bool clean = true;
                if (!install && expected)
                {
                    clean = await VerifyRemovalProcessesAsync(removal,waitCancellation);
                    if (closing) return;
                    if (processStillRunning && detachedProcedure != null && detachedProcedure.Status == TaskStatus.RanToCompletion)
                    {
                        AppendLog("Процедура завершилась во время проверки процессов. См. код выхода в журнале.");
                        processStillRunning=false;
                        exitCode=await detachedExit.Task;
                    }
                }
                if (!clean)
                    SetStatus("Удаление подтверждено частично", "Проверь процессы в журнале.", Color.DarkOrange);
                else if (processStillRunning)
                {
                    string reason = waitReason == ProcedureWaitReason.RegistrationObserved ? "Регистрация изменилась" :
                        waitReason == ProcedureWaitReason.TimedOut ? "Истекли 2 минуты ожидания" : "Ожидание остановлено";
                    string title = expected
                        ? (install ? "Служба зарегистрирована. Процесс установки завершается…" : "Регистрация службы удалена. Процесс удаления завершается…")
                        : reason + ". " + (install ? "Установка пока не подтверждена." : "Удаление пока не подтверждено.");
                    SetStatus(title,
                        "Процесс " + procedureProcessId + " может продолжать работу. Код выхода пока неизвестен.", Color.DarkOrange);
                }
                else if (install && (exitCode == 1072 || exitCode == 1073 || exitCode == 1078))
                {
                    string detail = exitCode == 1072
                        ? "Windows ещё завершает удаление прежней регистрации. Проверь, что служба остановлена, закрой оснастку «Службы» и обнови список."
                        : "Системное имя или отображаемое имя уже занято. Проверь, какая версия зарегистрирована, прежде чем менять её.";
                    SetStatus("Имя службы уже занято", detail, Color.DarkOrange);
                    AppendLog(detail);
                }
                else if (exitCode != 0)
                {
                    SetStatus(exitCode==unchecked((int)0x80008096)?"Не удалось найти совместимую версию фреймворка.":"Процедура вернула ошибку с кодом " + exitCode,
                        !String.IsNullOrEmpty(executionDetail) ? executionDetail : verified ? "Наблюдаемое состояние регистрации показано ниже. Проверь конфигурацию службы и её журнал." : "Дополнительно не удалось проверить регистрацию службы.", Color.Firebrick);
                }
                else if (!verified)
                    SetStatus("Процедура завершена, но статус не проверен", lastError == null ? "Повтори проверку статуса." : lastError.Message, Color.DarkOrange);
                else if (expected)
                    SetStatus(install ? "Установка подтверждена" : "Удаление подтверждено",
                        install ? "Служба найдена в регистрации Windows. Установка не означает автоматический запуск." :
                            recoveredRemovalName==null?"Прямые ссылки на выбранный .exe в списке служб больше не найдены.":
                            "Регистрация «"+recoveredRemovalName+"» удалена. Файлы программы и настройки сохранены.", Color.FromArgb(21, 128, 85));
                else
                    SetStatus(install ? "Установка не подтверждена. Проверь конфигурацию службы." : "Результат не подтверждён",
                        install ? "Команда установки завершилась с кодом 0, но Windows не показывает службу с выбранным путём. Проверь конфигурацию службы, её журнал за время установки и список служб Windows." : "Процедура вернула 0, но связанные службы ещё присутствуют. Возможно, удаление ожидает остановки службы или закрытия оснастки.", Color.DarkOrange);
                AppendLog(!install && expected && (!clean || processStillRunning) ? "Регистрация снята. Полное завершение процессов не подтверждено." :
                    expected ? "Ожидаемое состояние регистрации подтверждено." : "Ожидаемое состояние не подтверждено. Обнови статус и проверь журнал службы BARS.");
                if (lastError != null) AppendLog("Ошибка проверки: " + lastError.Message);
                ShowCatalogWarning();
                activity.Text = "Проверка после процедуры завершена в " + DateTime.Now.ToString("HH:mm:ss") + ".";
            }
            catch (OperationCanceledException) { if (!closing) SetStatus("Операция отменена", String.Empty, muted); }
            catch (Win32Exception ex)
            {
                if (closing) return;
                if (ex.NativeErrorCode == 1223)
                {
                    SetStatus("Операция отменена", "Запрос прав администратора был отменён. Процедура не выполнена.", muted);
                    AppendLog("Запрос UAC отменён пользователем.");
                }
                else HandleOperationError(ex);
            }
            catch (Exception ex) { if (!closing) HandleOperationError(ex); }
            finally
            {
                if (systemOperation != null) WindowsOperationQueue.ReleaseAfter(systemOperation, detachedProcedure, Path.GetFileName(executable));
                accountPassword = null;
                if (procedureWaitCancellation != null) { procedureWaitCancellation.Dispose(); procedureWaitCancellation = null; }
                operationRunning = false;
                if (closeAfterServiceAction && !IsDisposed) BeginInvoke((MethodInvoker)Close);
                if (!closing) { UpdateRefreshTimer(); UpdateActions(); }
            }
        }

        internal static bool PaymentInstallerRegistered(string executable, bool install, ProcedureWaitReason reason)
        {
            return install && reason == ProcedureWaitReason.RegistrationObserved &&
                String.Equals(Path.GetFileName(executable), "Bars.PaymentProcessing.Service.exe", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<bool> PrepareServiceRemovalAsync(string executable, CancellationToken cancellation)
        {
            return await PrepareTrackedRemovalAsync(executable,cancellation,new RemovalProcesses());
        }

        private async Task CaptureRemovalAsync(RemovalProcesses removal,ServiceSnapshot snapshot)
        {
            var targets = matches.ToArray();
            await Task.Run(() => removal.Capture(snapshot,targets));
            if (!closing) foreach(var note in removal.Notes) AppendLog(note);
        }

        private async Task<bool> VerifyRemovalProcessesAsync(RemovalProcesses removal,CancellationToken token)
        {
            bool clean = !removal.Uncertain;
            try
            {
                AppendLog("Регистрация снята. Проверяем выход связанных процессов, ожидание до 5 секунд.");
                var live = await Task.Run(() => removal.Remaining(token));
                if (closing) return false;
                foreach(var note in removal.Other) AppendLog(note);
                if(removal.Other.Count>0) clean=false;
                foreach(var id in removal.Items.Except(live)) AppendLog("Завершён: " + id);
                foreach(var id in live)
                {
                    token.ThrowIfCancellationRequested();
                    AppendLog("Остался процесс: " + id);
                    if (BrandMessageBox.Show(this,"После удаления остался процесс.\r\n" + id +
                        "\r\n\r\nЗавершить принудительно? Незавершённые операции могут быть потеряны.",
                        "Остаточный процесс",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                    {
                        AppendLog("Пользователь оставил процесс PID " + id.Pid + "."); clean=false; continue;
                    }
                    AppendLog("Подтверждено завершение PID " + id.Pid + ". Повторно проверяем принадлежность.");
                    token.ThrowIfCancellationRequested();
                    bool alive=await Task.Run(()=>id.Alive(true));
                    if (closing) return false;
                    AppendLog("PID " + id.Pid + (alive ? " ещё работает." : " больше не активен."));
                    if (alive) clean=false;
                }
            }
            catch(OperationCanceledException) { throw; }
            catch(Exception e)
            {
                if(!closing) AppendLog("Проверка процессов не завершена: " + e.Message + " (0x" + e.HResult.ToString("X8") + ")");
                return false;
            }
            return clean;
        }

        private async Task<bool> PrepareTrackedRemovalAsync(string executable, CancellationToken cancellation,RemovalProcesses removal)
        {
            cancellation.ThrowIfCancellationRequested();
            ServiceSnapshot snapshot = await Task.Factory.StartNew<ServiceSnapshot>(readCatalog);
            cancellation.ThrowIfCancellationRequested();
            if (closing) return false;
            AcceptSnapshot(snapshot);
            if (!snapshot.Complete)
                throw new InvalidOperationException("Не удалось полностью проверить список служб. Обнови статус и повтори удаление.");

            await CaptureRemovalAsync(removal,snapshot);
            cancellation.ThrowIfCancellationRequested();
            if(closing) return false;
            List<ServiceEntry> active = matches.FindAll(entry => entry.State != "Stopped");
            if (active.Count > 0)
            {
                if (matches.Count != 1)
                    throw new InvalidOperationException("Этот файл связан с несколькими службами. Останови их по отдельности и повтори удаление.");

                string name = active[0].Name;
                SetStatus("Останавливаем службу перед удалением…", name, blue);
                AppendLog("Перед удалением останавливаем службу: " + name + ".");
                ProcessStartInfo startInfo = ServiceManagement.BuildHelperStartInfo(Application.ExecutablePath, name, "stop", "none");
                int result = await Task.Factory.StartNew(delegate
                {
                    using (Process process = Process.Start(startInfo))
                    {
                        if (process == null) throw new InvalidOperationException("Windows не запустила процедуру остановки службы.");
                        return WaitForServiceCommand(process, cancellation);
                    }
                });
                if (closing) return false;

                cancellation.ThrowIfCancellationRequested();
                snapshot = await Task.Factory.StartNew<ServiceSnapshot>(readCatalog);
                if (closing) return false;
                cancellation.ThrowIfCancellationRequested();
                AcceptSnapshot(snapshot);
                if (!snapshot.Complete || matches.Exists(entry => entry.State != "Stopped") ||
                    (matches.Count > 0 && (result != 0 || matches.Count != 1 || matches[0].Name != name)))
                {
                    string detail = result == 0 ? "Windows не подтвердила остановку выбранной службы." : new Win32Exception(result).Message;
                    SetStatus("Удаление не запущено", detail, Color.Firebrick);
                    AppendLog("Удаление не запущено: " + detail);
                    activity.Text = "Проверка остановки службы завершена.";
                    return false;
                }
                if (matches.Count > 0) AppendLog("Остановка подтверждена: " + name + ".");
            }

            if (matches.Count > 0) return true;
            if(!await VerifyRemovalProcessesAsync(removal,cancellation))
            {
                if(!closing) SetStatus("Удаление подтверждено частично","Проверь процессы в журнале.",Color.DarkOrange);
                return false;
            }
            SetStatus("Регистрация службы удалена.", "Служба больше не числится в Windows.", Color.FromArgb(21, 128, 85));
            AppendLog("Служба больше не числится в Windows. Повторное удаление не требуется.");
            activity.Text = "Проверка регистрации завершена.";
            return false;
        }

        private void HandleOperationError(Exception ex)
        {
            verified = false;
            SetStatus("Не удалось выполнить процедуру", ex.Message, Color.Firebrick);
            AppendLog("Ошибка выполнения: " + ex.Message);
        }

        private void UpdateActions()
        {
            bool locked = operationRunning && !changingStartupMode;
            bool ready = !locked && verified && !String.IsNullOrEmpty(selectedPath);
            chooseButton.Enabled = !locked;
            serviceSqlButton.Enabled = !locked && !serviceSqlOpening && ServiceSqlConfiguration.Supports(selectedPath);
            installProfileButton.Enabled = !locked && !String.IsNullOrEmpty(selectedPath);
            installButton.Enabled = ready && matches.Count == 0 && selectedFileKind != ServiceFileKind.OrdinaryProgram;
            removeButton.Enabled = ready && matches.Count > 0;
            refreshButton.Text = procedureWaitCancellation == null ? "Обновить статус" : "Прекратить ожидание";
            refreshButton.Enabled = !locked || procedureWaitCancellation != null;
            servicesGrid.Enabled = !locked;
            UpdateServiceControls();
        }

        private async Task ConfigureServiceSql()
        {
            string executable = selectedPath;
            if (operationRunning || serviceSqlOpening || !ServiceSqlConfiguration.Supports(executable)) return;
            serviceSqlOpening = true;
            UpdateActions();
            try
            {
                var service = SelectedService();
                string systemName = service != null && ExecutablePaths.Matches(service.BinaryPath, executable)
                    ? service.Name : matches.Count == 1 ? matches[0].Name : null;
                var configuration = await Task.Run(() => ServiceSqlConfiguration.OpenForService(executable, systemName));
                if (closing || IsDisposed || operationRunning || !String.Equals(executable, selectedPath, StringComparison.OrdinalIgnoreCase)) return;
                using (var dialog = new ServiceSqlDialog(palette, Icon, executable, configuration))
                    await ModuleNavigation.ShowOwnedAsync(this, dialog, centerOnDisplay: true);
            }
            catch (Exception error)
            {
                if (closing || IsDisposed) return;
                string message = error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException
                    ? error.Message : "Не удалось прочитать файл конфигурации.";
                BrandMessageBox.Show(this, message, "Подключение к базе данных", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                serviceSqlOpening = false;
                if (!closing && !IsDisposed) UpdateActions();
            }
        }

        private static string EndMessage(string message)
        {
            if (String.IsNullOrWhiteSpace(message)) return String.Empty;
            message = message.TrimEnd();
            if (message.EndsWith("…", StringComparison.Ordinal))
                return message;
            return message.EndsWith(".", StringComparison.Ordinal) ? message : message + ".";
        }

        private void SetStatus(string title, string detail, Color color)
        {
            if (title != "Службы и агенты") title = EndMessage(title);
            detail = EndMessage(detail);
            bool changed = statusTitle.Text != title || statusDetail.Text != detail;
            statusTitle.Text = title;
            statusTone = color == Color.Firebrick ? "error" : color == Color.DarkOrange ? "warning" :
                color == Color.FromArgb(21, 128, 85) ? "success" : color == blue ? "info" : "neutral";
            ApplyStatusColor();
            statusDetail.Text = detail;
            statusDetail.Visible = false;
            toolTips.SetToolTip(statusTitle, detail);
            if (changed && (statusTone == "error" || statusTone == "warning") && !String.IsNullOrEmpty(detail))
                AppendLog(title.TrimEnd('.') + ": " + detail);
        }

        private async Task RunServiceCommandAsync(string action, string mode)
        {
            ServiceEntry entry = SelectedService();
            if (entry == null || operationRunning || refreshing || !catalogCurrent || !currentServiceNames.Contains(entry.Name)) return;
            string serviceName = entry.Name;
            var commandCancellation = new CancellationTokenSource();
            serviceCommandCancellation = commandCancellation;
            CancellationToken cancellation = commandCancellation.Token;
            changingStartupMode = action == "startup";
            operationRunning = true;
            timer.Stop();
            UpdateActions();
            string description = action == "start" ? "Запускаем службу…" : action == "stop" ? "Останавливаем службу…" : "Изменяем режим запуска…";
            SetStatus(description, entry.DisplayName + ", имя службы: " + serviceName, blue);
            AppendLog(ServiceActionMessage(entry,action,mode));
            activity.Text = "Выполняется действие для выбранной службы…";
            int result = -1;
            Exception failure = null;
            bool cancelled = false;
            Task<int> command = null;
            IDisposable lease = null;
            using (new DelayedOperationFeedback(() =>
            {
                if (!closing && serviceCommandCancellation == commandCancellation && !cancellation.IsCancellationRequested)
                    cancelServiceWait.Enabled = cancelServiceWait.Visible = true;
            }))
            {
                try
                {
                    if (action != "stop") lease = await WindowsOperationQueue.EnterAsync(
                        () =>
                        {
                            string waiting = WindowsOperationQueue.WaitingFor(WindowsOperationQueue.Resource.Services);
                            SetStatus("Команда ожидает в очереди", waiting, blue);
                            activity.Text = waiting;
                        },
                        () => cancellation.IsCancellationRequested, WindowsOperationQueue.Resource.Services, serviceName);
                    cancellation.ThrowIfCancellationRequested();
                    SetStatus(description, entry.DisplayName + ", имя службы: " + serviceName, blue);
                    activity.Text = "Выполняется действие для выбранной службы…";
                    if(action=="start")
                    {
                        string registeredExecutable;
                        if(ExecutablePaths.TryGetExecutable(entry.BinaryPath,out registeredExecutable))
                        {
                            try
                            {
                                if (await UntilServiceWaitCancelled(Task.Run(() =>
                                    HttpServiceConfiguration.Prepare(registeredExecutable, validateOnly: true)), cancellation))
                                    AppendLog("Перед запуском будет сохранён полный путь к расширению HttpService и резервная копия конфига.");
                            }
                            catch(UnauthorizedAccessException){AppendLog("Конфиг будет проверен помощником с правами администратора.");}
                            catch(System.Security.SecurityException){AppendLog("Конфиг будет проверен помощником с правами администратора.");}
                            List<string> portMessages;
                            try { portMessages = await UntilServiceWaitCancelled(
                                Task.Run(() => ServiceStartupPorts.Check(registeredExecutable, entry.ProcessId)), cancellation); }
                            catch (Exception error)
                            {
                                if (!(error is IOException || error is ArgumentException || error is UnauthorizedAccessException ||
                                    error is Win32Exception || error is System.Security.SecurityException || error is NotSupportedException)) throw;
                                portMessages = new List<string> { "Не удалось выполнить проверку портов службы." };
                            }
                            cancellation.ThrowIfCancellationRequested();
                            foreach (string message in portMessages) AppendLog(entry.Name + ". " + message);
                        }
                        else AppendLog(entry.Name + ". Проверка портов недоступна: путь к файлу службы не определён.");
                    }
                    cancellation.ThrowIfCancellationRequested();
                    command = runServiceHelper(serviceName, action, mode);
                    result = await UntilServiceWaitCancelled(command, cancellation);
                }
                catch (OperationCanceledException) { cancelled = true; }
                catch (Win32Exception ex) { cancelled = ex.NativeErrorCode == 1223; if (!cancelled) failure = ex; }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    if (lease != null) WindowsOperationQueue.ReleaseAfter(lease, command);
                    serviceCommandCancellation = null;
                    commandCancellation.Dispose();
                    operationRunning = false;
                    if (!closing)
                    {
                        cancelServiceWait.Visible = false;
                        UpdateRefreshTimer();
                        if (cancellation.IsCancellationRequested) changingStartupMode = false;
                        if (!changingStartupMode) UpdateActions();
                    }
                }
            }
            if (closing) return;
            if (cancellation.IsCancellationRequested)
            {
                string message = command == null ? "Команда Windows не отправлена." :
                    "Если Windows уже приняла команду, она может продолжить выполняться.";
                SetStatus("Ожидание отменено", message, muted);
                activity.Text = message;
                AppendLog(serviceName + ". " + message);
                return;
            }
            try { await RefreshStatusAsync(false); }
            finally { changingStartupMode = false; if (!closing) UpdateActions(); }
            if (closing) return;
            if (cancelled)
            {
                SetStatus("Операция отменена", "Запрос прав администратора отменён. Процедура не выполнена.", muted);
                AppendLog("Запрос UAC отменён пользователем.");
                return;
            }
            if (failure != null) { HandleOperationError(failure); UpdateActions(); return; }
            if (result != 0)
            {
                var latest = managedRows.Find(item => item.Name == serviceName);
                if (action == "start" && result == 1460 && catalogCurrent && latest != null)
                {
                    if (latest.State == "Running")
                    {
                        SetStatus("Служба запущена", latest.DisplayName, Color.FromArgb(21, 128, 85));
                        AppendLog("Служба " + serviceName + " подтвердила запуск после ожидания.");
                        return;
                    }
                    if (latest.State == "Start Pending")
                    {
                        string pending = "Windows продолжает запуск. Менеджер обновит состояние в таблице.";
                        SetStatus("Служба ещё запускается", pending, Color.DarkOrange);
                        AppendLog(serviceName + ". " + pending);
                        return;
                    }
                }
                if(result==1053){string explanation="Windows не получила вовремя ответ от службы на команду запуска или управления. Это может быть связано с ошибкой конфигурации, отсутствующей зависимостью, недоступным оборудованием или долгим запуском. Проверь журнал службы за время этой попытки, её конфигурацию, требуемые .NET Runtime / ASP.NET Core Runtime нужной разрядности и подключение оборудования. Сначала обнови статус: после тайм-аута запуск мог продолжиться. Код Windows: 1053.";SetStatus("Служба не ответила вовремя на команду Windows",explanation,Color.Firebrick);AppendLog(serviceName+": "+explanation);return;}
                if (result == 1064)
                {
                    string title = action == "start" ? "Служба не запустилась из-за внутренней ошибки" :
                        action == "stop" ? "Служба не остановилась из-за внутренней ошибки" :
                        "Служба сообщила о внутренней ошибке";
                    string explanation = "Служба столкнулась с ошибкой при обработке команды Windows. " +
                        "Чтобы узнать причину, нажми «Собрать логи» и проверь записи за время этой попытки. " +
                        "Если записей нет, проверь журнал «Приложение» в просмотре событий Windows. Код Windows 1064.";
                    SetStatus(title, explanation, Color.Firebrick);
                    AppendLog(serviceName + " — " + explanation);
                    return;
                }
                string message = action == "startup" && result == 1003
                    ? "Изменение не завершено; восстановить прежние настройки тоже не удалось. Проверь режим запуска в оснастке Windows."
                    : new Win32Exception(result).Message;
                SetStatus("Действие завершилось с ошибкой, код " + result, message, Color.Firebrick);
                AppendLog("Ошибка " + result + ": " + message);
                return;
            }
            ServiceEntry observed = managedRows.Find(delegate(ServiceEntry item) { return item.Name == serviceName; });
            bool confirmed = catalogCurrent && currentServiceNames.Contains(serviceName) && observed != null &&
                (action == "start" ? observed.State == "Running" : action == "stop" ? observed.State == "Stopped" :
                observed.StartupKnown && StartupValue(StartupIndex(observed)) == mode);
            if (confirmed)
            {
                string title = action == "start" ? "Служба запущена" : action == "stop" ? "Служба остановлена" : "Режим запуска сохранён";
                SetStatus(title, observed.DisplayName + ", имя службы: " + serviceName, Color.FromArgb(21, 128, 85));
                AppendLog(title + ": " + serviceName + ". Состояние проверено.");
            }
            else
            {
                SetStatus("Процедура выполнена, но результат не подтверждён", "Обнови статус: ожидаемое состояние выбранной службы пока не удалось подтвердить.", Color.DarkOrange);
                AppendLog("Код выхода 0, но ожидаемое состояние службы не подтверждено.");
            }
        }

        private static async Task<T> UntilServiceWaitCancelled<T>(Task<T> work, CancellationToken cancellation)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellation.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(work, cancelled.Task) == work) return await work;
            }
            ObserveServiceTask(work);
            throw new OperationCanceledException(cancellation);
        }

        private static void ObserveServiceTask(Task work)
        {
            work.ContinueWith(task => Trace.WriteLine(task.Exception), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        private Task<int> RunServiceHelperAsync(string serviceName, string action, string mode)
        {
            ProcessStartInfo startInfo = ServiceManagement.BuildHelperStartInfo(Application.ExecutablePath, serviceName, action, mode);
            return Task.Run(delegate
            {
                using (Process process = Process.Start(startInfo))
                {
                    if (process == null) throw new InvalidOperationException("Windows не вернула процесс выполнения процедуры.");
                    int seconds = 0;
                    while (!process.WaitForExit(1000))
                    {
                        if (++seconds >= 120) return 1460;
                        if (seconds % 15 == 0) PostLog("Ожидаем изменения состояния службы (" + seconds + " с)…");
                    }
                    return process.ExitCode;
                }
            });
        }

        internal static string ServiceActionMessage(ServiceEntry entry,string action,string mode)
        {
            string verb=action=="start"?"Запрос на запуск":action=="stop"?"Запрос на остановку":"Изменение режима запуска";
            string startup=mode=="auto"?"автоматически":mode=="auto-delayed"?"автоматически, с задержкой":mode=="manual"?"вручную":mode=="disabled"?"отключена":mode;
            return verb+" службы «"+entry.DisplayName+"» ("+entry.Name+")"+(action=="startup"?": "+startup:"")+".";
        }

        private void AppendLog(string message)
        {
            if (log.TextLength > 60000) log.Text = log.Text.Substring(log.TextLength - 40000);
            ApplicationJournal.Event("Менеджер служб", "services.log", message);
            log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + EndMessage(message) + Environment.NewLine);
            log.SelectionStart=log.TextLength;log.SelectionLength=0;
            ((JournalTextBox)log).ScrollToLine(Int32.MaxValue);
        }

        private void PostLog(string message)
        {
            if (closing || IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)delegate { if (!closing) AppendLog(message); }); }
            catch (InvalidOperationException) { }
        }

        private static int WaitForServiceCommand(Process process, CancellationToken cancellation)
        {
            var elapsed = Stopwatch.StartNew();
            while (!process.WaitForExit(200))
            {
                cancellation.ThrowIfCancellationRequested();
                if (elapsed.ElapsedMilliseconds >= 120000) return 1460;
            }
            return process.ExitCode;
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (logArchiveRunning)
            {
                if (!ModuleNavigation.ExitConfirmed && BrandMessageBox.ConfirmStop(this, "Отменить сбор логов и закрыть окно?") != DialogResult.Yes) { e.Cancel = true; return; }
                closeAfterLogArchive = true;
                if (logArchiveCancellation != null) logArchiveCancellation.Cancel();
                activity.Text = "Отменяем сбор логов перед закрытием…";
                e.Cancel = true;
                return;
            }
            if (operationRunning)
            {
                if (serviceCommandCancellation != null)
                {
                    if (!ModuleNavigation.ExitConfirmed && confirmServiceCommandClose() != DialogResult.Yes)
                    {
                        e.Cancel = true;
                        MenuRequested = false;
                        return;
                    }
                    closing = true;
                    serviceCommandCancellation.Cancel();
                    return;
                }
                e.Cancel = true;
                if (closeAfterServiceAction) return;
                if (ModuleNavigation.ExitConfirmed || confirmBusyClose() == DialogResult.Yes)
                {
                    closeAfterServiceAction = true;
                    if (procedureWaitCancellation != null) procedureWaitCancellation.Cancel();
                }
                else MenuRequested = false;
                return;
            }
            closing = true;
        }

        private void OpenServices()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "mmc.exe"), "\"" + Path.Combine(Environment.SystemDirectory, "services.msc") + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { BrandMessageBox.Show(this, ex.Message, "Не удалось открыть службы", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        internal static ProcessStartInfo BuildBrandLinkStartInfo()
        {
            return BrandAssets.WebsiteStartInfo();
        }

        internal static string RegistrationText(string state)
        {
            switch (state)
            {
                case "Running": return "Служба зарегистрирована и работает";
                case "Stopped": return "Служба зарегистрирована и остановлена";
                case "Start Pending": return "Служба зарегистрирована и запускается";
                case "Stop Pending": return "Служба зарегистрирована и останавливается";
                case "Paused": return "Служба зарегистрирована и приостановлена";
                case "Pause Pending": return "Служба зарегистрирована и приостанавливается";
                case "Continue Pending": return "Служба зарегистрирована и возобновляет работу";
                default: return "Служба зарегистрирована, состояние неизвестно";
            }
        }

        private void StyleServiceRow(DataGridViewRow row)
        {
            var entry = row.Tag as ServiceEntry;
            bool known = entry != null && currentServiceNames.Contains(entry.Name);
            TableRowStatus.Apply(row, 2, palette, known && entry.State == "Running" ? RowStatusTone.Ready :
                known && entry.State == "Stopped" ? RowStatusTone.Unavailable : RowStatusTone.Neutral);
        }

        private static string StateText(string state)
        {
            switch (state)
            {
                case "Running": return "Работает";
                case "Stopped": return "Остановлена";
                case "Start Pending": return "Запускается";
                case "Stop Pending": return "Останавливается";
                case "Paused": return "Приостановлена";
                case "Pause Pending": return "Приостанавливается";
                case "Continue Pending": return "Возобновляется";
                default: return String.IsNullOrEmpty(state) ? "Неизвестно" : state;
            }
        }

        private static string ModeText(string mode)
        {
            switch (mode)
            {
                case "Auto": return "Автоматически";
                case "Manual": return "Вручную";
                case "Disabled": return "Отключена";
                default: return mode;
            }
        }
    }
}
