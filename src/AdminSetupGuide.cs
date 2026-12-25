using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Security;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal enum AdminSetupState { Unknown, NotApplied, RestartPending, Applied }

    internal sealed class AdminSetupGuide
    {
        internal const string RestartFile = "admin-setup-restart.txt";
        private readonly string path;
        private readonly Func<LibraryInstallResult> read;
        private long pendingBoot, revision, lastCheck;
        private bool pendingReward, reward, refreshing, mutating, refreshRequested;

        internal AdminSetupGuide(string storage = null, Func<LibraryInstallResult> read = null)
        {
            path = storage ?? Path.Combine(ApplicationStorage.DirectoryPath, RestartFile);
            this.read = read ?? (() => InitialSystemSettings.Run("query:admin", null));
            try
            {
                if (!File.Exists(path)) return;
                string[] fields = File.ReadAllText(path).Split('|');
                if (fields.Length == 2 && Int64.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out pendingBoot) &&
                    pendingBoot > 0 && pendingBoot <= DateTime.MaxValue.Ticks)
                    pendingReward = false; // A prior session must never display a success splash on startup.
                else pendingBoot = 0;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }

        internal AdminSetupState State { get; private set; }
        internal long Boot { get; private set; }
        internal bool HasCue { get { return !mutating && State == AdminSetupState.NotApplied; } }
        internal event Action Changed;

        internal static IDictionary<string, string> AdminValues(LibraryInstallResult result)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (result == null || !LibraryPlan.Success(result.ExitCode)) return values;
            foreach (var pair in WindowsComponents.Parse(result.Message ?? ""))
                values[pair.Key.StartsWith("admin.", StringComparison.OrdinalIgnoreCase) ? pair.Key : "admin." + pair.Key] = pair.Value;
            return values;
        }

        internal static long BootFrom(IDictionary<string, string> values)
        {
            string raw;
            long ticks;
            return values.TryGetValue("admin.Boot", out raw) &&
                Int64.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out ticks) &&
                ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? ticks : 0;
        }

        internal async Task Refresh(Task<StartupSettingsSnapshot> startup = null, bool force = false)
        {
            if (refreshing || mutating)
            {
                refreshRequested |= force;
                return;
            }
            if (!force && startup == null && lastCheck != 0 &&
                Stopwatch.GetTimestamp() - lastCheck < 4L * Stopwatch.Frequency) return;
            refreshing = true;
            try
            {
                do
                {
                    refreshRequested = false;
                    long expected = revision;
                    LibraryInstallResult result;
                    try { result = startup != null ? (await startup).Quick : await Task.Run(read); }
                    catch (Exception) { result = null; }
                    startup = null;
                    if (revision == expected && !mutating) Observe(AdminValues(result), keepConfirmedOnFailure: true);
                }
                while (refreshRequested && !mutating);
            }
            finally { refreshing = false; }
        }

        internal void BeginWrite()
        {
            mutating = true;
            revision++;
            Notify();
        }

        internal Task EndWrite()
        {
            mutating = false;
            revision++;
            Notify();
            return refreshRequested ? Refresh(force: true) : Task.CompletedTask;
        }

        internal void AwaitRestart(long boot, bool celebrate)
        {
            if (boot <= 0) return;
            pendingBoot = boot;
            pendingReward = celebrate;
            reward = false;
            State = AdminSetupState.RestartPending;
            Save();
            Notify();
        }

        internal void Observe(IDictionary<string, string> values, bool keepConfirmedOnFailure = false)
        {
            revision++;
            lastCheck = Stopwatch.GetTimestamp();
            var match = SystemSettingsPresentation.Match("admin", values);
            if (keepConfirmedOnFailure && pendingBoot == 0 && match == SystemSettingMatch.Unknown &&
                (State == AdminSetupState.NotApplied || State == AdminSetupState.Applied)) return;
            Boot = BootFrom(values);
            if (pendingBoot != 0 && (Boot == 0 || Boot == pendingBoot || match == SystemSettingMatch.Unknown))
                State = AdminSetupState.RestartPending;
            else
            {
                State = match == SystemSettingMatch.Applied ? AdminSetupState.Applied :
                    match == SystemSettingMatch.NotApplied ? AdminSetupState.NotApplied : AdminSetupState.Unknown;
                if (pendingBoot != 0)
                {
                    reward = pendingReward && State == AdminSetupState.Applied;
                    pendingBoot = 0;
                    pendingReward = false;
                    Save();
                }
                if (State == AdminSetupState.NotApplied) reward = false;
            }
            Notify();
        }

        internal void VerifiedWithoutRestart(bool celebrate)
        {
            if (!celebrate || State != AdminSetupState.Applied) return;
            reward = true;
            Notify();
        }

        internal bool TakeReward()
        {
            if (!reward || mutating || State != AdminSetupState.Applied) return false;
            reward = false;
            return true;
        }

        private void Notify()
        {
            var changed = Changed;
            if (changed != null) changed();
        }

        private void Save()
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (pendingBoot == 0) { File.Delete(path); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temp, pendingBoot.ToString(CultureInfo.InvariantCulture) + (pendingReward ? "|1" : "|0"));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
            }
        }


    }

    internal static class AdminGuideDrawing
    {
        internal static Color Orange(bool dark)
        {
            return dark ? Color.FromArgb(255, 148, 67) : Color.FromArgb(161, 68, 14);
        }

        internal static void Outline(Graphics graphics, Rectangle bounds, bool dark, double seconds)
        {
            if (bounds.Width < 12 || bounds.Height < 12) return;
            float dpi = graphics.DpiX / 96f;
            float pulse = (float)((1 - Math.Cos(seconds * Math.PI * 2 / 2.3)) / 2);
            int inset = Math.Max(2, (int)Math.Ceiling(dpi * 2));
            bounds.Inflate(-inset, -inset);
            Color ink = Orange(dark);
            var previous = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = BrandButton.RoundRect(bounds, 8 * dpi))
            using (var pen = new Pen(Color.FromArgb(200 + (int)(55 * pulse), ink), 2.2f * dpi)
                { DashPattern = new[] { 5f, 2.8f }, DashOffset = (float)(-seconds * 5 % 7.8) })
                graphics.DrawPath(pen, path);
            graphics.SmoothingMode = previous;
        }

        internal static void Arrow(Graphics graphics, float x, float tipY, float height, bool dark, double seconds)
        {
            if (height < 11) return;
            float scale = Math.Min(graphics.DpiX / 96f, height / 34f);
            tipY -= (float)((1 - Math.Cos(seconds * Math.PI * 2 / 2.3)) * 2) * scale;
            float head = tipY - 16 * scale, start = tipY - 34 * scale;
            float stem = 4.5f * scale, wing = 14 * scale;
            var points = new[] { new PointF(x - stem, start), new PointF(x + stem, start), new PointF(x + stem, head),
                new PointF(x + wing, head), new PointF(x, tipY), new PointF(x - wing, head), new PointF(x - stem, head) };
            var previous = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var fill = new SolidBrush(Orange(dark))) graphics.FillPolygon(fill, points);
            graphics.SmoothingMode = previous;
        }
    }

    internal sealed class AdminGuideAnimation : IDisposable
    {
        private readonly Timer timer = new Timer { Interval = 55 };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Form owner;
        private readonly Func<bool> visible;
        private readonly Action redraw;

        internal AdminGuideAnimation(Form owner, Func<bool> visible, Action redraw)
        {
            this.owner = owner;
            this.visible = visible;
            this.redraw = redraw;
            timer.Tick += delegate { if (CanAnimate) redraw(); else timer.Stop(); };
            owner.Activated += Update;
            owner.Deactivate += Update;
            owner.VisibleChanged += Update;
            owner.Resize += Update;
            owner.Disposed += delegate { Dispose(); };
        }

        private bool CanAnimate { get { return visible() && SystemInformation.IsMenuAnimationEnabled; } }
        internal double Seconds { get { return CanAnimate ? clock.Elapsed.TotalSeconds : 0.62; } }
        internal void Refresh() { Update(this, EventArgs.Empty); }

        private void Update(object sender, EventArgs args)
        {
            if (owner.IsDisposed) return;
            timer.Enabled = CanAnimate;
            redraw();
        }

        public void Dispose()
        {
            timer.Dispose();
        }
    }

    internal sealed class AdminSuccessSplash : Form
    {
        internal const string Caption = "МОЛОДЕЦ ! ! !";
        internal static readonly Color RustDarkBlue = Color.FromArgb(30, 38, 80);
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private readonly Timer life = new Timer { Interval = 33 };
        private readonly Image crab = BrandAssets.LoadLogoResource("BARS.FerrisHappy.png");
        private readonly Form anchor;

        private AdminSuccessSplash(Form owner)
        {
            anchor = owner;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            AccessibleName = Caption;
            BackColor = RustDarkBlue;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            FitToOwner();
            owner.LocationChanged += LayoutChanged;
            owner.SizeChanged += LayoutChanged;
            owner.Deactivate += OwnerDeactivated;
            owner.VisibleChanged += OwnerVisibilityChanged;
            life.Tick += delegate
            {
                if (elapsed.ElapsedMilliseconds >= 2100) { Close(); return; }
                if (SystemInformation.IsMenuAnimationEnabled) Invalidate();
            };
        }

        internal static void ShowReward(Form owner, AdminSetupGuide guide)
        {
            if (guide == null || owner.IsDisposed || !owner.Visible || !owner.ContainsFocus ||
                owner.WindowState == FormWindowState.Minimized || !guide.TakeReward()) return;
            var splash = new AdminSuccessSplash(owner);
            splash.Show(owner);
            splash.elapsed.Restart();
            splash.life.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x08000000 | 0x00000020 | 0x00000080; // no activation, transparent hit tests, tool window
                return parameters;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x84) { message.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            base.WndProc(ref message);
        }

        private void LayoutChanged(object sender, EventArgs args) { FitToOwner(); }
        private void OwnerDeactivated(object sender, EventArgs args) { Close(); }
        private void OwnerVisibilityChanged(object sender, EventArgs args) { if (!anchor.Visible) Close(); }

        private void FitToOwner()
        {
            if (anchor.WindowState == FormWindowState.Minimized) { if (Visible) Close(); return; }
            var area = anchor.RectangleToScreen(anchor.ClientRectangle);
            float dpi = anchor.DeviceDpi / 96f;
            float scale = Math.Min(dpi, Math.Min(Math.Max(1, area.Width - 20) / 328f, Math.Max(1, area.Height - 20) / 191f));
            Size = new Size((int)Math.Round(328 * scale), (int)Math.Round(191 * scale));
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
            var old = Region;
            using (var outline = BrandButton.RoundRect(ClientRectangle, 18 * scale)) Region = new Region(outline);
            if (old != null) old.Dispose();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            var graphics = args.Graphics;
            float scale = Width / 328f;
            float center = Width / 2f, middle = 65 * scale;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using (var outline = BrandButton.RoundRect(Rectangle.Inflate(ClientRectangle, -1, -1), 18 * scale))
            using (var edge = new Pen(Color.FromArgb(180, 190, 216, 232), Math.Max(1, 1.8f * scale)))
            using (var lines = new Pen(Color.FromArgb(107, 190, 216, 232), Math.Max(1, scale)))
            {
                graphics.DrawPath(edge, outline);
                graphics.DrawLine(lines, center - 104 * scale, middle, center - 70 * scale, middle);
                graphics.DrawLine(lines, center + 70 * scale, middle, center + 104 * scale, middle);
            }
            if (crab != null)
            {
                float pulse = SystemInformation.IsMenuAnimationEnabled ?
                    1 + 0.07f * (float)((1 - Math.Cos(elapsed.ElapsedMilliseconds * Math.PI * 2 / 1000)) / 2) : 1;
                float width = 108 * pulse * scale, height = 72 * pulse * scale;
                graphics.DrawImage(crab, new RectangleF(center - width / 2, middle - height / 2, width, height));
            }
            var textBounds = new RectangleF(18 * scale, 125 * scale, Width - 36 * scale, 58 * scale);
            var flags = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap };
            using (flags)
            using (var font = new Font("Segoe UI", Math.Max(1, 35 * scale), FontStyle.Bold, GraphicsUnit.Pixel))
                graphics.DrawString(Caption, font, Brushes.White, textBounds, flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anchor.LocationChanged -= LayoutChanged;
                anchor.SizeChanged -= LayoutChanged;
                anchor.Deactivate -= OwnerDeactivated;
                anchor.VisibleChanged -= OwnerVisibilityChanged;
                life.Dispose();
                if (crab != null) crab.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
