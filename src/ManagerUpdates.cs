using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ServiceTool
{
    internal static class ManagerUpdates
    {
        private const string Repository = "forslaey/Bars-Automation-Manager";
        private const string ReleaseFilePrefix = "Bars.Automation.Manager.";
        internal const string RepositoryUrl = "https://github.com/" + Repository;
        private const string Certificate = "8901B18EC0CAF3F66D0A9601E86473FF342664C9";
        private static bool busy;
        internal static bool CheckInProgress { get { return busy; } }
        private static Version notified;
        private static Form toast;
        private static Version pendingVersion;
        private static Asset pendingAsset;
        internal const string ReadyVariable = "BARS_MANAGER_UPDATE_READY";

        internal static bool ShowPending(Form owner)
        {
            if (pendingAsset == null || busy || owner == null || owner.IsDisposed || !owner.Visible ||
                !owner.Enabled || owner.WindowState == FormWindowState.Minimized) return false;
            if (notified != pendingVersion && !ShowToast(owner, pendingVersion, pendingAsset)) return false;
            notified = pendingVersion;
            pendingAsset = null;
            return true;
        }

        internal static void SignalReady()
        {
            string name = Environment.GetEnvironmentVariable(ReadyVariable);
            if (String.IsNullOrEmpty(name) || !name.StartsWith(@"Local\BARS.Manager.Ready.", StringComparison.Ordinal)) return;
            Environment.SetEnvironmentVariable(ReadyVariable, null);
            try { using (var ready = EventWaitHandle.OpenExisting(name)) ready.Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
        }
        private static Version Current { get { return typeof(ManagerUpdates).Assembly.GetName().Version; } }

        private sealed class Release
        {
            public string tag_name { get; set; }
            public bool draft { get; set; }
            public bool prerelease { get; set; }
            public Asset[] assets { get; set; }
            public string body { get; set; }
        }
        private sealed class Asset
        {
            public string name { get; set; }
            public string browser_download_url { get; set; }
            public long size { get; set; }
            public string digest { get; set; }
            internal string Notes;
        }
        private sealed class Client : WebClient
        {
            public Client()
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Headers[HttpRequestHeader.UserAgent] = "Bars-Automation-Manager";
                Encoding = System.Text.Encoding.UTF8;
            }
            protected override WebRequest GetWebRequest(Uri address)
            {
                var request = base.GetWebRequest(address);
                request.Timeout = 10000;
                var http = request as HttpWebRequest;
                if (http != null) http.ReadWriteTimeout = 15000;
                return request;
            }
        }

        internal const string ManualRequestEvent = Program.ManagerInstanceName + ".CheckUpdates";
        private static string LauncherRecord { get { return Path.Combine(ApplicationStorage.DirectoryPath, "update-launcher.txt"); } }

        internal static void RememberLauncher()
        {
            string directory = Environment.GetEnvironmentVariable("BARS_MANAGER_LAUNCH_DIRECTORY");
            if (String.IsNullOrEmpty(directory)) return;
            try
            {
                using (var parent = Process.GetProcessById(ParentId()))
                {
                    string path = parent.MainModule.FileName;
                    if (!String.Equals(Path.GetDirectoryName(path), directory.TrimEnd(Path.DirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(path).StartsWith(ReleaseFilePrefix, StringComparison.OrdinalIgnoreCase)) return;
                    Directory.CreateDirectory(ApplicationStorage.DirectoryPath);
                    if (!File.Exists(LauncherRecord) || !String.Equals(File.ReadAllText(LauncherRecord), path, StringComparison.OrdinalIgnoreCase))
                        File.WriteAllText(LauncherRecord, path);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        internal static void RequestFromTray()
        {
            try
            {
                using (var request = EventWaitHandle.OpenExisting(ManualRequestEvent)) request.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException) { }

            string remembered = File.Exists(LauncherRecord) ? File.ReadAllText(LauncherRecord).Trim() : null;
            if (!String.IsNullOrEmpty(remembered) && Path.IsPathRooted(remembered))
            {
                string directory = Path.GetDirectoryName(remembered);
                if (Directory.Exists(directory))
                {
                    foreach (string path in Directory.EnumerateFiles(directory, ReleaseFilePrefix + "*.exe")
                        .OrderByDescending(candidate => String.Equals(candidate, remembered, StringComparison.OrdinalIgnoreCase))
                        .ThenByDescending(candidate => LauncherVersion(candidate)))
                    {
                        var version = LauncherVersion(path);
                        if (version == null) continue;
                        try { Verify(path, version); }
                        catch (IOException) { continue; }
                        catch (System.Security.Cryptography.CryptographicException) { continue; }
                        Process.Start(new ProcessStartInfo(path, "--check-manager-updates") { UseShellExecute = true });
                        return;
                    }
                }
            }
            throw new IOException("Открой основной «Менеджер автоматизации Барс» из его подписанного EXE и повтори проверку.");
        }

        private static Version LauncherVersion(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            Version version;
            return name.StartsWith(ReleaseFilePrefix, StringComparison.OrdinalIgnoreCase) &&
                Version.TryParse(name.Substring(ReleaseFilePrefix.Length), out version) ?
                new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision)) : null;
        }

        private sealed class ReleaseNetworkError : IOException
        {
            internal readonly WebExceptionStatus NetworkStatus;
            internal readonly HttpStatusCode? HttpStatus;

            internal ReleaseNetworkError(WebException error, HttpStatusCode? status) : base(error.Message, error)
            {
                NetworkStatus = error.Status;
                HttpStatus = status;
            }
        }

        private static string DownloadReleaseText(WebClient client, string address)
        {
            try { return client.DownloadString(address); }
            catch (WebException error)
            {
                HttpStatusCode? status = null;
                using (var response = error.Response as HttpWebResponse)
                {
                    if (response != null)
                    {
                        try { status = response.StatusCode; }
                        catch (ObjectDisposedException) { }
                    }
                }
                throw new ReleaseNetworkError(error, status);
            }
        }

        internal static async void Check(Form owner, bool manual, string releaseEndpoint = null)
        {
            if (busy)
            {
                if (manual) BrandMessageBox.Show(owner, "Проверка или скачивание уже выполняется.", "Обновление программы");
                return;
            }
            busy = true;
            ApplicationJournal.Event("Обновление программы", "update.check.start", "Начата проверка обновлений.", "manual=" + manual + " | current=" + Current);
            try
            {
                var release = await Task.Run(() =>
                {
                    using (var client = new Client())
                    {
                        string endpoint = releaseEndpoint ?? "https://api.github.com/repos/" + Repository + "/releases";
                        var serializer = new JavaScriptSerializer();
                        try { return serializer.Deserialize<Release>(DownloadReleaseText(client, endpoint + "/latest")); }
                        catch (ReleaseNetworkError error)
                        {
                            if (error.HttpStatus != HttpStatusCode.NotFound) throw;
                            var releases = serializer.Deserialize<Release[]>(DownloadReleaseText(client, endpoint + "?per_page=20"));
                            return releases.FirstOrDefault(item => !item.draft && !item.prerelease);
                        }
                    }
                });
                if (manual && (owner.IsDisposed || !owner.Visible)) return;
                Version version;
                if (release == null || release.draft || release.prerelease ||
                    !TryReleaseVersion(release.tag_name, out version) || version <= Current)
                {
                    ApplicationJournal.Event("Обновление программы", "update.check.current", "Новая версия не найдена.");
                    if (manual) BrandMessageBox.Show(owner, "Обновления не найдены.", "Обновление программы");
                    return;
                }
                string name = ReleaseFileName(version);
                string url = RepositoryUrl + "/releases/download/" + release.tag_name + "/" + name;
                var asset = (release.assets ?? new Asset[0]).SingleOrDefault(item => item.name == name &&
                    item.browser_download_url == url && item.size > 0 && item.size <= 100 * 1024 * 1024);
                ApplicationJournal.Event("Обновление программы", "update.check.result",
                    asset == null ? "Для новой версии отсутствует подходящий установочный файл." : "Доступно обновление " + version.ToString(3) + ".",
                    "version=" + version.ToString(3) + (asset == null ? "" : " | bytes=" + asset.size));
                if (asset != null) asset.Notes = release.body;
                if (manual) await Offer(owner, version, asset);
                else if (asset != null && notified != version)
                {
                    pendingVersion = version;
                    pendingAsset = asset;
                }
            }
            catch (ReleaseNetworkError error)
            {
                string message = error.HttpStatus.HasValue || error.NetworkStatus == WebExceptionStatus.ProtocolError
                    ? "Сервер обновлений не смог выполнить проверку. Попробуй позже."
                    : "Не удаётся установить соединение с сервером обновлений.";
                ApplicationJournal.Event("Обновление программы", "update.check.network", message,
                    "status=" + error.NetworkStatus + (error.HttpStatus.HasValue ? " | HTTP=" + (int)error.HttpStatus.Value : ""));
                if (manual && !owner.IsDisposed && owner.Visible)
                    BrandMessageBox.Show(owner, message, "Обновление программы");
            }
            catch (Exception error)
            {
                ApplicationJournal.Failure("Обновление программы", "update.check.failure", error);
                if (manual && !owner.IsDisposed && owner.Visible)
                    BrandMessageBox.Show(owner, "Не удалось проверить обновления. " + error.Message, "Обновление программы");
            }
            finally { busy = false; }
        }

        internal static bool TryReleaseVersion(string tag, out Version version)
        {
            version = null;
            Version parsed;
            if (String.IsNullOrEmpty(tag) || !Version.TryParse(tag.Substring(1), out parsed) ||
                parsed.Build < 0 || parsed.Revision >= 0 || tag != "v" + parsed.ToString(3)) return false;
            version = new Version(parsed.Major, parsed.Minor, parsed.Build, 0);
            return true;
        }

        private static bool ShowToast(Form owner, Version version, Asset asset)
        {
            if (!HasRoomForToast(owner, VisibleOwnerArea(owner))) return false;
            if (toast != null) toast.Close();
            var colors = ThemePalette.Create(owner.BackColor.GetBrightness() < .5F);
            const int logicalWidth = 426, logicalHeight = 142;
            var window = new UpdateToast(colors) { BackColor = colors.Canvas, ForeColor = colors.Text,
                FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                AutoScaleMode = AutoScaleMode.None, ClientSize = new Size(logicalWidth, logicalHeight), Font = owner.Font };
            toast = window;
            var captionColor = ColorTranslator.FromHtml(colors.Dark ? "#ACE9D8" : "#892A3C");
            var teal = ColorTranslator.FromHtml(colors.Dark ? "#60D7C2" : "#008C80");
            var caption = new HoverFreeLabel { BackColor = Color.Transparent, ForeColor = captionColor,
                Text = "Доступно обновление", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            var title = new HoverFreeLabel { BackColor = Color.Transparent, ForeColor = colors.Text, AutoEllipsis = true,
                Text = "Менеджер автоматизации " + version.ToString(3), TextAlign = ContentAlignment.MiddleLeft };
            var notes = new LinkLabel { BackColor = Color.Transparent, Text = "Что нового?",
                LinkColor = teal, ActiveLinkColor = captionColor, VisitedLinkColor = teal, TextAlign = ContentAlignment.MiddleCenter,
                LinkBehavior = LinkBehavior.HoverUnderline };
            var close = new HoverFreeLabel { BackColor = Color.Transparent, Text = "×", AccessibleName = "Закрыть",
                ForeColor = colors.Muted, TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand };
            var download = new BrandButton { Text = "Скачать", Palette = colors, Primary = true, PaintParentBackground = true };
            var later = new BrandButton { Text = "Позже", Palette = colors, Primary = true, PaintParentBackground = true };
            var captionFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            var titleFont = new Font("Segoe UI Semibold", 10.5F, FontStyle.Regular);
            var compactTitleFont = new Font("Segoe UI Semibold", 8.5F, FontStyle.Regular);
            caption.Font = captionFont;
            title.Font = titleFont;
            window.Controls.AddRange(new Control[] { caption, title, notes, close, download, later });
            window.Layout += delegate
            {
                float scale = WindowScale(window);
                int width = window.ClientSize.Width, height = window.ClientSize.Height;
                int column = UpdateToast.IconColumnWidth(width, scale);
                int contentX = column + (int)Math.Round(16 * scale), right = width - (int)Math.Round(16 * scale);
                int buttonHeight = (int)Math.Round(36 * scale);
                int buttonY = height - (int)Math.Round(16 * scale) - buttonHeight;
                int gap = ModuleNavigation.ScaleGap(scale);
                int split = Math.Max(0, (right - contentX - gap) / 2);
                caption.SetBounds(contentX, Math.Min((int)Math.Round(14 * scale), height / 10),
                    Math.Max(0, right - contentX - (int)Math.Round(18 * scale)), (int)Math.Round(20 * scale));
                int titleY = Math.Min((int)Math.Round(43 * scale), (int)Math.Round(height * .32));
                int titleWidth = Math.Max(0, right - contentX);
                title.Font = TextRenderer.MeasureText(title.Text, titleFont).Width <= titleWidth ? titleFont : compactTitleFont;
                title.SetBounds(contentX, titleY, titleWidth, Math.Max(0, buttonY - titleY - (int)Math.Round(5 * scale)));
                download.SetBounds(contentX, buttonY, split, buttonHeight);
                later.SetBounds(contentX + split + gap, buttonY, Math.Max(0, right - contentX - split - gap), buttonHeight);
                int notesHeight = (int)Math.Round(36 * scale);
                notes.SetBounds(0, height - notesHeight - (int)Math.Round(7 * scale), column, notesHeight);
                close.SetBounds(width - (int)Math.Round(30 * scale), (int)Math.Round(8 * scale), (int)Math.Round(22 * scale), (int)Math.Round(22 * scale));
            };
            close.Click += delegate { window.Close(); };
            notes.LinkClicked += delegate { if (owner.Visible && !owner.IsDisposed) ShowReleaseNotes(window, colors, version, asset.Notes); };
            window.Disposed += delegate { captionFont.Dispose(); titleFont.Dispose(); compactTitleFont.Dispose(); };
            Action position = () =>
            {
                if (owner.IsDisposed || owner.WindowState == FormWindowState.Minimized) return;
                var area = VisibleOwnerArea(owner);
                if (!HasRoomForToast(owner, area)) { window.Close(); return; }
                float scale = WindowScale(owner);
                int inset = (int)Math.Round(12 * scale);
                window.ClientSize = new Size(Math.Min((int)Math.Round(logicalWidth * scale), area.Width - 2 * inset),
                    (int)Math.Round(logicalHeight * scale));
                window.Location = new Point(area.Right - window.Width - inset, area.Bottom - window.Height - inset);
            };
            position();
            window.Opacity = SystemInformation.IsMenuAnimationEnabled ? 0.08 : 1;
            var timer = new Timer { Interval = 30 };
            var elapsed = Stopwatch.StartNew();
            timer.Tick += delegate
            {
                if (window.Opacity < 1) window.Opacity = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / 240);
                else
                {
                    timer.Stop();
                    window.Invalidate(true);
                }
            };
            EventHandler closeWithOwner = (sender, args) => window.Close();
            EventHandler moveWithOwner = (sender, args) => position();
            owner.Disposed += closeWithOwner;
            owner.LocationChanged += moveWithOwner;
            owner.SizeChanged += moveWithOwner;
            window.FormClosed += delegate
            {
                timer.Dispose();
                owner.Disposed -= closeWithOwner;
                owner.LocationChanged -= moveWithOwner;
                owner.SizeChanged -= moveWithOwner;
                toast = null;
            };
            later.Click += delegate { window.Close(); };
            download.Click += async delegate
            {
                window.Close();
                if (busy || owner.IsDisposed) return;
                busy = true;
                try { await Offer(owner, version, asset); }
                finally { busy = false; }
            };
            window.Show(owner);
            position();
            window.PerformLayout();
            if (!window.IsDisposed) timer.Start();
            return !window.IsDisposed;
        }

        private static bool HasRoomForToast(Form owner, Rectangle area)
        {
            float scale = WindowScale(owner);
            return area.Width >= (int)Math.Ceiling(379 * scale) && area.Height >= (int)Math.Ceiling(166 * scale);
        }

        private static float WindowScale(Control window)
        {
            using (var graphics = window.CreateGraphics()) return graphics.DpiX / 96F;
        }

        private static Rectangle VisibleOwnerArea(Form owner)
        {
            return Rectangle.Intersect(owner.RectangleToScreen(owner.ClientRectangle), Screen.FromControl(owner).WorkingArea);
        }

        private static void ShowReleaseNotes(Form owner, ThemePalette colors, Version version, string notes)
        {
            using (var dialog = CreateReleaseNotes(owner.Font, colors, version, notes))
                ScopedDialogs.Show(owner, dialog);
        }

        internal static void ShowInstalledReleaseNotes(Form owner, ThemePalette colors, Version version)
        {
            ShowReleaseNotes(owner, colors, version, ReleaseNotesWindow.InstalledNotes(version));
        }

        internal static Form CreateReleaseNotes(Font font, ThemePalette colors, Version version, string notes)
        {
            return new ReleaseNotesWindow(font, colors, version, notes);
        }

        private sealed class UpdateToast : BrandWindow
        {
            private readonly ThemePalette colors;

            internal UpdateToast(ThemePalette palette)
            {
                colors = palette;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            internal static int IconColumnWidth(int width, float scale)
            {
                return Math.Min((int)Math.Round(96 * scale), width / 4);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                if (ClientSize.Width < 2 || ClientSize.Height < 2) { base.OnPaintBackground(e); return; }
                var start = ColorTranslator.FromHtml(colors.Dark ? "#13423B" : "#F9E1E5");
                using (var fill = new LinearGradientBrush(ClientRectangle, start, colors.Surface, 14F))
                    e.Graphics.FillRectangle(fill, ClientRectangle);
            }
            protected override bool ShowWithoutActivation { get { return true; } }

            private static GraphicsPath Outline(Rectangle rectangle)
            {
                int diameter = Math.Min(24, Math.Min(rectangle.Width, rectangle.Height));
                var path = new GraphicsPath();
                path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180, 90);
                path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270, 90);
                path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
                path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
                path.CloseFigure();
                return path;
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                if (Width < 2 || Height < 2) return;
                var previous = Region;
                using (var path = Outline(ClientRectangle)) Region = new Region(path);
                if (previous != null) previous.Dispose();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (Width < 4 || Height < 4) return;
                var bounds = Rectangle.Inflate(ClientRectangle, -1, -1);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Outline(bounds))
                using (var pen = new Pen(colors.Border)) e.Graphics.DrawPath(pen, path);
                float scale = e.Graphics.DpiX / 96F;
                int column = IconColumnWidth(Width, scale);
                using (var pen = new Pen(colors.Border))
                    e.Graphics.DrawLine(pen, column, 15 * scale, column, Height - 16 * scale);

                float iconScale = Math.Min(scale, Math.Min(column, Height) / 66F);
                if (iconScale <= 0) return;
                var state = e.Graphics.Save();
                e.Graphics.TranslateTransform(column / 2F, Height * .42F);
                e.Graphics.ScaleTransform(iconScale, iconScale);
                var ink = ColorTranslator.FromHtml(colors.Dark ? "#60D7C2" : "#008C80");
                using (var pen = new Pen(ink, 3.2F) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var tray = new GraphicsPath())
                {
                    e.Graphics.DrawLine(pen, 0, -17, 0, 5);
                    e.Graphics.DrawLines(pen, new[] { new Point(-8, -3), new Point(0, 5), new Point(8, -3) });
                    tray.AddLine(-17, 6, -17, 12);
                    tray.AddBezier(-17, 12, -17, 15, -16, 16, -13, 16);
                    tray.AddLine(-13, 16, 13, 16);
                    tray.AddBezier(13, 16, 16, 16, 17, 15, 17, 12);
                    tray.AddLine(17, 12, 17, 6);
                    e.Graphics.DrawPath(pen, tray);
                }
                e.Graphics.Restore(state);
            }
        }

        private sealed class UpdateProgressWindow : BrandWindow { }

        internal static Form CreateUpdateProgress(Font font, ThemePalette colors, out DownloadProgressView bar, out BrandButton stop)
        {
            var window = new UpdateProgressWindow { Text = "Обновление программы", Font = font,
                ClientSize = new Size(620, 178), Icon = BrandAssets.LoadIcon(),
                StartPosition = FormStartPosition.Manual, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                BackColor = colors.Canvas, ForeColor = colors.Text };
            NativeWindowTheme.Bind(window, () => colors.Dark);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Padding = new Padding(24, 16, 24, 16), Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            bar = new DownloadProgressView { Dock = DockStyle.Fill, Palette = colors, SmoothFill = false, Margin = Padding.Empty };
            // Create the footer control now; DownloadPause attaches the real action before the window is shown.
            bar.BindPause(delegate { });
            stop = new BrandButton { Text = "Отменить", Palette = colors };
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            ModuleNavigation.RightAlignedFooter(footer, bar.PauseButton, stop);
            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(footer, 0, 1);
            window.Controls.Add(layout);
            return window;
        }

        private static bool HasDigest(Asset asset)
        {
            return asset.digest!=null&&asset.digest.Length==71&&asset.digest.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase)&&
                asset.digest.Substring(7).All(Uri.IsHexDigit);
        }

        private static async Task Offer(Form owner, Version version, Asset asset)
        {
            const string title = "Обновление программы";
            string directory = null;
            bool handedOff = false;
            try
            {
                if (asset == null) throw new InvalidDataException("В релизе нет подходящего EXE.");
                if (BrandMessageBox.Show(owner, "Скачать версию " + version.ToString(3) + "?", title,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                var parent = ParentId();
                string target;
                using (var launcher = Process.GetProcessById(parent)) target = launcher.MainModule.FileName;
                await Task.Run(() => Verify(target, Current));
                EnsureDestinationAvailable(target, UpdatedPath(target, version));
                if (owner.IsDisposed || !owner.Visible) return;
                directory = Path.Combine(Path.GetTempPath(), "bars-update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                string payload = Path.Combine(directory, "update.exe");
                var colors = ThemePalette.Create(owner.BackColor.GetBrightness() < .5F);
                DownloadProgressView bar;
                BrandButton stop;
                using (var tokenSource = new System.Threading.CancellationTokenSource())
                using (var progress = CreateUpdateProgress(owner.Font, colors, out bar, out stop))
                {
                    var token=tokenSource.Token;
                    using(var pause=new DownloadPause(bar,token))
                    {
                    bar.Report(new TransferProgress {Stage="Соединяемся…",File=asset.name,Total=asset.size});
                    stop.Click += delegate { tokenSource.Cancel(); };
                    FormClosedEventHandler cancel = (sender, args) => tokenSource.Cancel();
                    owner.FormClosed += cancel;
                    progress.FormClosed += cancel;
                    Action center = () => WindowPlacement.Center(progress, Screen.FromControl(owner).WorkingArea);
                    progress.Shown += delegate { center(); };
                    center();
                    try
                    {
                        progress.Show(owner);
                        string identity=String.Join("|",asset.browser_download_url,asset.size,asset.digest??"");
                        await Task.Run(()=>SoftwarePartialDownload.Transfer(asset.name,identity,
                            SoftwarePartialDownload.Cache(ApplicationStorage.DirectoryPath,identity),payload,
                            token,bar.Report,null,(attempt,offset,etag,read)=>SoftwarePartialDownload.Http(
                                new Uri(asset.browser_download_url),attempt,offset,etag,read,null,uri=>
                                {
                                    if(uri.Scheme!=Uri.UriSchemeHttps)throw new InvalidDataException("Неверное перенаправление обновления.");
                                }),asset.size,asset.size,HasDigest(asset)));
                    }
                    finally { owner.FormClosed -= cancel; }
                    }
                }
                await Task.Run(() =>
                {
                    if (new FileInfo(payload).Length != asset.size) throw new InvalidDataException("Файл скачан не полностью.");
                    if(HasDigest(asset)&&!String.Equals(SoftwareCatalog.Hash(payload),asset.digest.Substring(7),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("SHA-256 обновления не совпадает с опубликованным релизом.");
                    Verify(payload, version);
                });
                if (owner.IsDisposed || !owner.Visible) return;
                if (BrandMessageBox.Show(owner, "Версия скачана и проверена. Закрыть менеджер и установить обновление?", title,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                if (Application.OpenForms.Cast<Form>().OfType<IModuleOperation>().Any(module => module.ActiveOperation != null))
                    throw new InvalidOperationException("Дождись завершения текущих операций и повтори обновление.");
                string helper = Path.Combine(directory, "helper.exe");
                File.Copy(Application.ExecutablePath, helper);
                string handshake = @"Local\BARS.Update." + Guid.NewGuid().ToString("N");
                using (var ready = new EventWaitHandle(false, EventResetMode.AutoReset, handshake))
                using (var proceed = new EventWaitHandle(false, EventResetMode.AutoReset, handshake + ".Proceed"))
                using (var current = Process.GetCurrentProcess())
                using (var process = Process.Start(new ProcessStartInfo(helper,
                    "--apply-manager-update " + current.Id + " " + parent + " " + version + " " +
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(target)) + " " + handshake) { UseShellExecute = false }))
                {
                    if (process == null) throw new IOException("Не удалось запустить помощник обновления.");
                    if (!await Task.Run(() => ready.WaitOne(5000)))
                        throw new IOException("Помощник обновления не подтвердил готовность.");
                    handedOff = true;
                    if (Application.OpenForms.Cast<Form>().OfType<IModuleOperation>().Any(module => module.ActiveOperation != null))
                        throw new InvalidOperationException("Началась другая операция. Повтори обновление после её завершения.");
                    Application.Exit();
                    if (Application.OpenForms.Count == 0) proceed.Set();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!owner.IsDisposed)
                    BrandMessageBox.Show(owner, error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (!handedOff && directory != null) Cleanup(directory);
            }
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr handle, int kind, IntPtr[] info, int length, out int written);

        private static int ParentId()
        {
            using (var process = Process.GetCurrentProcess()) return ParentId(process);
        }

        private static int ParentId(Process process)
        {
            var info = new IntPtr[6];
            int written;
            if (NtQueryInformationProcess(process.Handle, 0, info, info.Length * IntPtr.Size, out written) != 0)
                throw new IOException("Не удалось определить путь запускателя.");
            return info[5].ToInt32();
        }

        internal static void VerifyMonitorPayload() { Verify(Application.ExecutablePath, Current); }

        private static void Verify(string path, Version expected)
        {
            using (var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path)))
            {
                if (!String.Equals(cert.Thumbprint, Certificate, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Файл подписан другим сертификатом.");
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    SoftwareTrust.PinnedSignature(path, input, "1190BD71F46B6E895830C1F55F6385D839A71A146AAA8AFEC4BD0E7AAD21E35B");
            }
            var metadata = FileVersionInfo.GetVersionInfo(path);
            if (metadata.ProductName != "Менеджер автоматизации Барс" || new Version(metadata.FileMajorPart,
                metadata.FileMinorPart, metadata.FileBuildPart, metadata.FilePrivatePart) != expected)
                throw new InvalidDataException("Версия или название программы в файле не совпадает.");
        }

        internal static string ReleaseFileName(Version version)
        {
            return ReleaseFilePrefix + version.ToString(3) + ".exe";
        }

        internal static string UpdatedPath(string target, Version version)
        {
            string name = Path.GetFileNameWithoutExtension(target);
            const string previousPrefix = "Менеджер автоматизации Барс ";
            string prefix = name.StartsWith(ReleaseFilePrefix, StringComparison.OrdinalIgnoreCase)
                ? ReleaseFilePrefix : previousPrefix;
            Version old;
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !TryReleaseVersion("v" + name.Substring(prefix.Length), out old)) return target;
            return Path.Combine(Path.GetDirectoryName(target), ReleaseFileName(version));
        }

        private static void EnsureDestinationAvailable(string target, string destination)
        {
            if (!String.Equals(target, destination, StringComparison.OrdinalIgnoreCase) &&
                (File.Exists(destination) || Directory.Exists(destination)))
                throw new IOException("Рядом уже есть файл или папка «" + Path.GetFileName(destination) +
                    "». Освободи это имя и повтори обновление.");
        }

        internal static int Apply(string[] args)
        {
            string directory = Path.GetDirectoryName(Application.ExecutablePath);
            string candidate = null;
            string backup = null;
            string target = null;
            string destination = null;
            bool replaced = false;
            bool oldMoved = false;
            try
            {
                if (args.Length != 6 || !Path.GetFileName(directory).StartsWith("bars-update-", StringComparison.Ordinal) ||
                    Int32.Parse(args[1]) != ParentId()) return 87;
                var version = Version.Parse(args[3]);
                if (version <= Current) return 87;
                target = Path.GetFullPath(Encoding.UTF8.GetString(Convert.FromBase64String(args[4])));
                using (var launcher = Process.GetProcessById(Int32.Parse(args[2])))
                using (var manager = Process.GetProcessById(Int32.Parse(args[1])))
                using (var ready = EventWaitHandle.OpenExisting(args[5]))
                using (var proceed = EventWaitHandle.OpenExisting(args[5] + ".Proceed"))
                {
                    if (!String.Equals(launcher.MainModule.FileName, target, StringComparison.OrdinalIgnoreCase) ||
                        ParentId(manager) != launcher.Id) return 87;
                    ready.Set();
                    if (!proceed.WaitOne(15000)) return 1223;
                    if (!manager.WaitForExit(30000)) throw new IOException("Менеджер ещё работает.");
                    if (!launcher.WaitForExit(30000)) throw new IOException("Запускатель ещё работает.");
                }
                Verify(target, Current);
                destination = UpdatedPath(target, version);
                EnsureDestinationAvailable(target, destination);
                string nonce = Guid.NewGuid().ToString("N");
                candidate = target + "." + nonce + ".new";
                backup = target + "." + nonce + ".bak";
                File.Copy(Path.Combine(directory, "update.exe"), candidate);
                Verify(candidate, version);
                if (String.Equals(target, destination, StringComparison.OrdinalIgnoreCase))
                    File.Replace(candidate, target, backup);
                else
                {
                    File.Move(target, backup);
                    oldMoved = true;
                    File.Move(candidate, destination);
                }
                replaced = true;
                string readyName = @"Local\BARS.Manager.Ready." + nonce;
                using (var ready = new EventWaitHandle(false, EventResetMode.AutoReset, readyName))
                {
                    var start = new ProcessStartInfo(destination)
                    {
                        WorkingDirectory = Path.GetDirectoryName(destination), UseShellExecute = false
                    };
                    start.EnvironmentVariables[ReadyVariable] = readyName;
                    using (var started = Process.Start(start))
                    {
                        if (started == null) throw new IOException("Новая версия не запустилась.");
                        var wait = Stopwatch.StartNew();
                        while (!ready.WaitOne(200))
                        {
                            if (started.HasExited) throw new IOException("Новая версия закрылась до открытия главного окна.");
                            if (wait.Elapsed < TimeSpan.FromSeconds(45)) continue;
                            // A live process may have the replacement open. Keep the recovery copy.
                            replaced = oldMoved = false;
                            throw new IOException("Новая версия не подтвердила запуск. Резервная копия: " + backup);
                        }
                    }
                }
                replaced = oldMoved = false;
                TryDelete(backup);
                if (!String.Equals(target, destination, StringComparison.OrdinalIgnoreCase))
                {
                    string warning = RetargetShortcuts(target, destination, new[]
                    {
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
                    });
                    if (warning != null)
                    {
                        Application.EnableVisualStyles();
                        BrandMessageBox.Show("Обновление установлено. Некоторые ярлыки не удалось проверить или изменить. " + warning,
                            "Обновление программы");
                    }
                }
                return 0;
            }
            catch (Exception error)
            {
                string recovery = "";
                if (replaced || oldMoved)
                    try
                    {
                        if (oldMoved)
                        {
                            if (replaced) File.Delete(destination);
                            File.Move(backup, target);
                        }
                        else File.Replace(backup, target, null);
                    }
                    catch (IOException) { recovery = "\r\nРезервная копия: " + backup; }
                    catch (UnauthorizedAccessException) { recovery = "\r\nРезервная копия: " + backup; }
                Application.EnableVisualStyles();
                BrandMessageBox.Show("Обновление не завершено. " + error.Message + recovery, "Обновление программы");
                return 1;
            }
            finally { TryDelete(candidate); Cleanup(directory); }
        }

        internal static string RetargetShortcuts(string oldTarget, string destination, string[] roots)
        {
            string warning = null;
            object shell = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                var folders = new System.Collections.Generic.Queue<string>(roots.Where(path => !String.IsNullOrWhiteSpace(path)));
                var visited = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (folders.Count > 0)
                {
                    string folder = folders.Dequeue();
                    if (!visited.Add(folder) || !Directory.Exists(folder)) continue;
                    try
                    {
                        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                        foreach (string child in Directory.GetDirectories(folder)) folders.Enqueue(child);
                        foreach (string path in Directory.GetFiles(folder, "*.lnk"))
                        {
                            object link = null;
                            try
                            {
                                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                                link = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
                                var type = link.GetType();
                                const System.Reflection.BindingFlags read = System.Reflection.BindingFlags.GetProperty;
                                const System.Reflection.BindingFlags write = System.Reflection.BindingFlags.SetProperty;
                                string target = Convert.ToString(type.InvokeMember("TargetPath", read, null, link, null));
                                if (!String.Equals(oldTarget, target, StringComparison.OrdinalIgnoreCase)) continue;
                                string icon = Convert.ToString(type.InvokeMember("IconLocation", read, null, link, null));
                                type.InvokeMember("TargetPath", write, null, link, new object[] { destination });
                                if (icon.StartsWith(oldTarget + ",", StringComparison.OrdinalIgnoreCase))
                                    type.InvokeMember("IconLocation", write, null, link, new object[] { destination + icon.Substring(oldTarget.Length) });
                                type.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                            }
                            catch (Exception error) { if (warning == null) warning = Path.GetFileName(path) + ": " + error.Message; }
                            finally { if (link != null) Marshal.FinalReleaseComObject(link); }
                        }
                    }
                    catch (IOException error) { if (warning == null) warning = error.Message; }
                    catch (UnauthorizedAccessException error) { if (warning == null) warning = error.Message; }
                }
            }
            catch (Exception error) { if (warning == null) warning = error.Message; }
            finally { if (shell != null) Marshal.FinalReleaseComObject(shell); }
            return warning;
        }

        private static void TryDelete(string path)
        {
            if (path == null) return;
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void Cleanup(string directory)
        {
            if (String.IsNullOrEmpty(directory) || !Path.GetFileName(directory).StartsWith("bars-update-", StringComparison.Ordinal)) return;
            TryDelete(Path.Combine(directory, "update.exe"));
            TryDelete(Path.Combine(directory, "helper.exe"));
            try { Directory.Delete(directory); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
