using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class ServiceToolsShortcut : IMessageFilter, IDisposable
    {
        private readonly Func<string, bool> verifyPassword;
        private readonly Func<string, bool> verifyInstallerPassword;
        private ServiceToolsWindow window;
        private SoftwareManagerForm installer;
        private bool disposed;

        internal ServiceToolsShortcut(Func<string, bool> verifyPassword, Func<string, bool> verifyInstallerPassword = null)
        {
            this.verifyPassword = verifyPassword;
            this.verifyInstallerPassword = verifyInstallerPassword;
            if (verifyPassword != null || verifyInstallerPassword != null) Application.AddMessageFilter(this);
        }

        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg != 0x0100 ||
                !IsShortcut((Keys)message.WParam.ToInt32() | Control.ModifierKeys)) return false;
            var control = Control.FromChildHandle(message.HWnd);
            return HandleShortcut(control == null ? null : control.FindForm(),
                (message.LParam.ToInt64() & (1L << 30)) != 0);
        }

        internal static bool IsShortcut(Keys keys)
        {
            return keys == (Keys.Control | Keys.Shift | Keys.V);
        }

        internal bool HandleShortcut(Form owner, bool repeat)
        {
            if (disposed || (verifyPassword == null && verifyInstallerPassword == null) || owner == null || !owner.Visible ||
                owner.IsDisposed || !Application.OpenForms.Cast<Form>().Contains(owner)) return false;
            if (repeat) return true;
            if (window != null)
            {
                window.Activate();
                return true;
            }
            window = new ServiceToolsWindow(ThemePalette.Create(ThemePreference.LoadDark()), verifyPassword,
                OpenCashDeskLauncher, (progress, token) => new ServiceToolsDownload().Restore(BundleFolders.DefaultRoot, progress, token),
                verifyInstallerPassword, () => OpenInstaller(owner));
            window.FormClosed += delegate { window = null; };
            window.Show(owner);
            return true;
        }

        private void OpenInstaller(Form owner)
        {
            if (installer != null)
            {
                if (installer.WindowState == FormWindowState.Minimized) installer.WindowState = FormWindowState.Normal;
                installer.Activate();
                return;
            }
            if (owner.IsDisposed || !owner.Visible) return;
            installer = new SoftwareManagerForm(false, SoftwareSources.Latest, true)
            {
                StartPosition = FormStartPosition.CenterParent
            };
            installer.FormClosed += delegate { installer = null; };
            installer.Show(owner);
        }

        private static void OpenCashDeskLauncher()
        {
            string directory = Path.Combine(BundleFolders.DefaultRoot, "_barsmanager");
            string file = Path.Combine(directory, "winac.exe");
            using (OpenVerifiedCashDeskLauncher(file))
            {
                byte[] key = ReadCashDeskKey();
                try
                {
                    if (SendCashDeskKey(file, key, true) != 0)
                        throw new InvalidDataException("winac.exe не подтвердил ключ кассира.");
                    SendCashDeskKey(file, key, false);
                }
                finally { Array.Clear(key, 0, key.Length); }
            }
        }

        private static byte[] ReadCashDeskKey()
        {
            using (var resource = typeof(ServiceToolsShortcut).Assembly.GetManifestResourceStream("BARS_CASHDESK_KEY"))
            {
                if (resource == null) throw new InvalidDataException("В сборке отсутствует ключ кассира.");
                var keyLine = new byte[resource.Length];
                try
                {
                    int offset = 0;
                    while (offset < keyLine.Length)
                    {
                        int count = resource.Read(keyLine, offset, keyLine.Length - offset);
                        if (count == 0) throw new EndOfStreamException();
                        offset += count;
                    }
                    return keyLine;
                }
                catch { Array.Clear(keyLine, 0, keyLine.Length); throw; }
            }
        }

        internal static int SendCashDeskKey(string file, byte[] key, bool checkOnly)
        {
            var start = new ProcessStartInfo(file, checkOnly ? "--password-stdin --check-password" : "--password-stdin")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                CreateNoWindow = checkOnly,
                WorkingDirectory = Path.GetDirectoryName(file)
            };
            using (var process = Process.Start(start))
            {
                if (process == null) throw new InvalidOperationException("Не удалось запустить winac.exe.");
                using (var input = process.StandardInput.BaseStream)
                {
                    input.Write(key, 0, key.Length);
                    input.WriteByte(10);
                }
                if (!checkOnly) return 0;
                if (!process.WaitForExit(10000))
                {
                    try { process.Kill(); }
                    catch (InvalidOperationException) { }
                    throw new InvalidDataException("winac.exe не ответил на проверку ключа.");
                }
                return process.ExitCode;
            }
        }

        internal static FileStream OpenVerifiedCashDeskLauncher(string file)
        {
            if (!File.Exists(file)) throw new FileNotFoundException("Файл winac.exe не найден в _barsmanager.", file);
            var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                const string winacCertificateHash = "B2A8C8E3607A6578632D3B712B21AC1820DCCB2F3AF13CB669B2483E51373197";
                SoftwareTrust.PinnedSignature(file, input, winacCertificateHash);
                return input;
            }
            catch { input.Dispose(); throw; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (verifyPassword != null || verifyInstallerPassword != null) Application.RemoveMessageFilter(this);
            if (window != null) window.Dispose();
            window = null;
            if (installer != null) installer.Dispose();
            installer = null;
        }
    }

    internal static class ServiceToolsPassword
    {
        internal const int Iterations = 210000;
        internal const int SaltSize = 16, HashSize = 32;

        internal static Func<string, bool> ReadEmbeddedVerifier()
        {
            return ReadVerifier("BARS_SERVICE_TOOLS_PASSWORD");
        }

        internal static Func<string, bool> ReadInstallerVerifier()
        {
            return ReadVerifier("BARS_SERVICE_INSTALLER_PASSWORD");
        }

        private static Func<string, bool> ReadVerifier(string name)
        {
            using (var stream = typeof(ServiceToolsPassword).Assembly.GetManifestResourceStream(name))
            {
                if (stream == null || stream.Length != SaltSize + HashSize) return null;
                using (var reader = new BinaryReader(stream))
                {
                    var salt = reader.ReadBytes(SaltSize);
                    var expected = reader.ReadBytes(HashSize);
                    return password => Matches(password, salt, expected);
                }
            }
        }

        internal static bool Matches(string password, byte[] salt, byte[] expected)
        {
            using (var key = new Rfc2898DeriveBytes(password, salt, Iterations, HashAlgorithmName.SHA256))
            {
                byte[] actual = key.GetBytes(HashSize);
                int difference = 0;
                for (int i = 0; i < actual.Length; i++) difference |= actual[i] ^ expected[i];
                Array.Clear(actual, 0, actual.Length);
                return difference == 0;
            }
        }
    }

    internal sealed class ServiceToolsWindow : BrandWindow
    {
        private const int ControlGap = 10;
        private readonly BrandTextBox password;
        internal const string MissingFileMessage = "Секретный файл не найден или повреждён";
        private readonly BrandButton signIn, close, download;
        private BrandButton program;
        private readonly Label caption, status;
        private readonly TableLayoutPanel layout;
        private readonly Card frame;
        private readonly ThemePalette colors;
        private readonly Func<string, bool> verifyPassword;
        private readonly Func<string, bool> verifyInstallerPassword;
        private readonly Action openInstaller;
        private readonly Action openProgram;
        private readonly Action<Action<TransferProgress>, CancellationToken> downloadProgram;
        private readonly TableLayoutPanel buttons;
        private readonly DownloadProgressView progress;
        private CancellationTokenSource downloadCancel;
        private bool unlocked, checking, launching, downloading, fitting;

        internal ServiceToolsWindow(ThemePalette colors, Func<string, bool> verifyPassword, Action openProgram)
            : this(colors, verifyPassword, openProgram, null) { }

        internal ServiceToolsWindow(ThemePalette colors, Func<string, bool> verifyPassword, Action openProgram,
            Action<Action<TransferProgress>, CancellationToken> downloadProgram,
            Func<string, bool> verifyInstallerPassword = null, Action openInstaller = null)
        {
            this.colors = colors;
            this.verifyPassword = verifyPassword;
            this.verifyInstallerPassword = verifyInstallerPassword;
            this.openInstaller = openInstaller;
            this.openProgram = openProgram;
            this.downloadProgram = downloadProgram;
            Text = "Служебные программы";
            Font = new Font("Segoe UI", 10F);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(552, 212);
            Padding = new Padding(8);
            BackColor = colors.Canvas;
            ForeColor = colors.Text;
            Icon = BrandAssets.LoadIcon();
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            NativeWindowTheme.Bind(this, () => colors.Dark);

            frame = Card.CreateDialogFrame(colors);
            layout = new BufferedLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 8), ColumnCount = 1, RowCount = 5, AutoScroll = true };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            caption = new InputCaptionLabel { Text = "Введи пароль:", Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft };
            password = new BrandTextBox { Name = "ServiceToolsPassword", Palette = colors, BackColor = colors.SurfaceAlt,
                ForeColor = colors.Text, UseSystemPasswordChar = true, AccessibleName = "Пароль", MaxLength = 256 };
            var input = new PathFieldFrame(password) { Dock = DockStyle.Fill, Margin = new Padding(0, ControlGap, 0, 0) };
            status = new Label { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3),
                AutoEllipsis = false, TextAlign = ContentAlignment.MiddleLeft };
            status.TextChanged += delegate { FitContent(); };
            buttons = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty, TabIndex = 2 };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ModuleNavigation.ActionGap));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            signIn = Button("Войти", true);
            close = Button("Отмена", false);
            download = Button("Скачать", true);
            download.Visible = false;
            download.Click += delegate { DownloadFile(); };
            progress = new DownloadProgressView { Dock = DockStyle.Fill, Palette = colors, InlineDetails = true, AutoFitParentRow = false,
                Margin = Padding.Empty, PauseLowerButton = close, Visible = false };
            signIn.Enabled = false;
            password.TextChanged += delegate { signIn.Enabled = !checking && password.TextLength != 0; };
            signIn.Click += delegate { SignIn(); };
            close.Click += delegate { Close(); };
            buttons.Controls.Add(signIn, 0, 0);
            buttons.Controls.Add(close, 2, 0);
            layout.Controls.Add(caption, 0, 0);
            layout.Controls.Add(input, 0, 1);
            layout.Controls.Add(status, 0, 2);
            layout.Controls.Add(progress, 0, 3);
            layout.Controls.Add(buttons, 0, 4);
            frame.Controls.Add(layout);
            Controls.Add(frame);
            AcceptButton = signIn;
            CancelButton = close;
            Shown += delegate { password.Focus(); };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            FitContent();
            WindowPlacement.Center(this, (Owner == null ? Screen.FromPoint(Cursor.Position) : Screen.FromControl(Owner)).WorkingArea);
        }

        private BrandButton Button(string text, bool primary)
        {
            return new BrandButton { Text = text, Primary = primary, Palette = colors, Dock = DockStyle.Fill, Margin = Padding.Empty, Font = Font, HideFocusOutline = true };
        }

        private void SignIn()
        {
            if (checking || unlocked || password.TextLength == 0) return;
            checking = true;
            string value = password.Text;
            password.Clear();
            password.ReadOnly = true;
            status.ForeColor = colors.Muted;
            status.Text = "Проверяю пароль…";
            Task.Run(delegate
            {
                bool accepted, installerAccepted;
                try
                {
                    accepted = verifyPassword != null && verifyPassword(value);
                    installerAccepted = !accepted && openInstaller != null && verifyInstallerPassword != null && verifyInstallerPassword(value);
                }
                catch (CryptographicException)
                {
                    PostResult(() => FinishCheck("Не удалось проверить пароль."));
                    return;
                }
                PostResult(delegate
                {
                    if (accepted) ShowPrograms();
                    else if (installerAccepted) { Close(); openInstaller(); }
                    else FinishCheck("Неверный пароль.");
                });
            });
        }

        private void ShowPrograms()
        {
            checking = false;
            unlocked = true;
            status.Text = String.Empty;
            caption.Dispose();
            var intro = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 2 };
            intro.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            intro.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            intro.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            intro.Controls.Add(CashDeskLabel("Установка установочной установки...", colors.SeaWave), 0, 0);
            intro.Controls.Add(CashDeskLabel("Лучше бы тебе уйти ОТ СУУУУУДА!!!", colors.Text), 0, 1);
            layout.Controls.Add(intro, 0, 0);

            var input = layout.GetControlFromPosition(0, 1);
            Padding margin = input.Margin;
            input.Dispose();
            layout.RowStyles[0].Height = ScaleDialogSize(61);
            layout.RowStyles[1].Height = ScaleDialogSize(43);
            var launch = Button("НИ НААААДА", false);
            var actionColors = ThemePalette.Create(true);
            launch.FillOverride = actionColors.SurfaceAlt;
            launch.BorderOverride = actionColors.SeaWave;
            launch.TextOverride = actionColors.Text;
            program = launch;
            launch.Margin = margin;
            launch.TabIndex = 0;
            launch.Click += delegate { Launch(); };
            layout.Controls.Add(launch, 0, 1);
            close.Text = "Закрыть";
            AcceptButton = null;
            signIn.Dispose();
            buttons.Controls.Add(download, 0, 0);
            ActiveControl = null;
            FitContent();
        }

        private int ScaleDialogSize(int size)
        {
            return (int)Math.Round(size * DeviceDpi / 96F);
        }

        private static Label CashDeskLabel(string text, Color color)
        {
            return new FlushLabel { Text = text, ForeColor = color, Dock = DockStyle.Fill,
                Margin = Padding.Empty, InkLeft = graphics => 0, TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false, WrapLines = true };
        }

        private void FinishCheck(string message)
        {
            if (IsDisposed) return;
            checking = false;
            password.ReadOnly = false;
            signIn.Enabled = password.TextLength != 0;
            status.Text = message;
            status.ForeColor = colors.Danger;
            password.Focus();
        }

        private void Launch()
        {
            if (!unlocked || launching || downloading) return;
            launching = true;
            download.Visible = false;
            status.ForeColor = colors.Muted;
            status.Text = "Запускаю winac.exe…";
            Task.Run(delegate
            {
                string error = null;
                bool recoverable = false;
                try { openProgram(); }
                catch (FileNotFoundException) { error = MissingFileMessage; recoverable = true; }
                catch (InvalidDataException) { error = MissingFileMessage; recoverable = true; }
                catch (Exception) { error = "Не удалось запустить winac.exe."; }
                PostResult(delegate
                {
                    launching = false;
                    status.ForeColor = error == null ? colors.Good : colors.Danger;
                    status.Text = error ?? "ЗРРЯЯЯЯ…";
                    download.Visible = recoverable && downloadProgram != null;
                    FitContent();
                });
            });
        }

        private void FitContent()
        {
            if (layout == null || fitting || IsDisposed) return;
            fitting = true;
            try
            {
                float scale = DeviceDpi / 96F;
                Rectangle area = Screen.FromControl(Owner ?? this).WorkingArea;
                Size chrome = Size - ClientSize;
                int outerWidth = Padding.Horizontal + frame.Padding.Horizontal;
                int outerHeight = Padding.Vertical + frame.Padding.Vertical;
                int desiredWidth = ContentWidthFor(area.Width, chrome.Width, scale);
                int availableHeight = Math.Max(1, area.Height - chrome.Height - (int)Math.Round(16 * scale));
                int contentWidth = Math.Max(1, desiredWidth - outerWidth - layout.Padding.Horizontal - status.Margin.Horizontal);
                int statusHeight = MeasureStatusHeight(contentWidth, scale);
                layout.RowStyles[3].Height = progress.Visible ? (float)Math.Round(88 * scale) : 0;
                int fixedHeight = layout.Padding.Vertical + (int)Math.Ceiling(layout.RowStyles[0].Height + layout.RowStyles[1].Height +
                    layout.RowStyles[3].Height + layout.RowStyles[4].Height);
                if (outerHeight + fixedHeight + statusHeight > availableHeight)
                    statusHeight = MeasureStatusHeight(Math.Max(1, contentWidth - SystemInformation.VerticalScrollBarWidth), scale);
                layout.RowStyles[2].Height = statusHeight;
                int desiredHeight = fixedHeight + statusHeight;
                layout.AutoScrollMinSize = desiredHeight > availableHeight ? new Size(0, desiredHeight) : Size.Empty;
                ClientSize = new Size(desiredWidth, Math.Min(outerHeight + desiredHeight, availableHeight));
                if (IsHandleCreated) WindowPlacement.Center(this, area);
            }
            finally { fitting = false; }
        }

        internal static int ContentWidthFor(int workingWidth, int frameWidth, float scale)
        {
            return Math.Max(1, Math.Min((int)Math.Round(552 * scale),
                workingWidth - frameWidth - (int)Math.Round(32 * scale)));
        }

        private int MeasureStatusHeight(int contentWidth, float scale)
        {
            int gap = (int)Math.Round(ControlGap * scale);
            if (unlocked && String.IsNullOrEmpty(status.Text))
                return Math.Max(0, frame.Padding.Bottom + layout.Padding.Bottom - ScaleDialogSize(2));
            int textHeight = TextRenderer.MeasureText(status.Text ?? "", status.Font,
                new Size(contentWidth, Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int height = textHeight + Math.Max(2 * gap, status.Margin.Vertical);
            return unlocked ? height : Math.Max((int)Math.Round(56 * scale), height);
        }

        private void DownloadFile()
        {
            if (downloading || launching || downloadProgram == null) return;
            downloading = true; download.Enabled = false; program.Enabled = false;
            progress.Visible = true; status.ForeColor = colors.Muted; status.Text = "Скачиваю файл с Яндекс Диска…";
            var cancel = new CancellationTokenSource(); downloadCancel = cancel;
            var pause=new DownloadPause(progress,cancel.Token);
            progress.Report(new TransferProgress { Stage = "Яндекс Диск: подключение", Active = true });
            FitContent();
            Task.Run(delegate
            {
                string error = null; bool cancelled = false;
                try { downloadProgram(value => progress.Report(value), cancel.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                catch (Exception ex) { error = "Не удалось скачать файл с Яндекс Диска: " + ex.Message; }
                finally { pause.Dispose();cancel.Dispose(); }
                PostResult(delegate
                {
                    downloading = false; downloadCancel = null; download.Enabled = true; program.Enabled = true;
                    progress.Visible = false;
                    status.ForeColor = error == null && !cancelled ? colors.Good : colors.Danger;
                    status.Text = cancelled ? "Скачивание отменено." : error ?? "Файл скачан и проверен. Можно запускать.";
                    download.Visible = error != null || cancelled;
                    FitContent();
                });
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (downloadCancel != null) { try { downloadCancel.Cancel(); } catch (ObjectDisposedException) { } }
            base.OnFormClosing(e);
        }

        private void PostResult(Action action)
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate { if (!IsDisposed && !Disposing) action(); });
            }
            catch (InvalidOperationException)
            {
                if (IsHandleCreated && !IsDisposed && !Disposing) throw;
            }
        }
    }
}
