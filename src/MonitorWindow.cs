using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ServiceTool
{
    internal sealed class MonitorTray : ApplicationContext
    {
        private readonly NotifyIcon icon;
        private readonly Icon ownedIcon;
        private readonly Timer timer = new Timer { Interval = 4000 };
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly HashSet<string> incidents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<MonitorItem> previous = new List<MonitorItem>();
        private readonly DateTime start = DateTime.UtcNow;
        private readonly bool machine;
        private MonitorWindow window;
        private bool busy, resourcesDisposed;

        internal MonitorTray(bool machine)
        {
            this.machine = machine;
            ownedIcon = BrandAssets.LoadIcon();
            var menu = new ContextMenuStrip { ShowItemToolTips = false };
            menu.Items.Add("Открыть", null, delegate { Open(); });
            menu.Items.Add("Проверить обновления", null, async delegate
            {
                try { await Task.Run((Action)ManagerUpdates.RequestFromTray); }
                catch (Exception error) { if (!stop.IsCancellationRequested) icon.ShowBalloonTip(5000, MonitorHost.Caption, error.Message, ToolTipIcon.Info); }
            });
            menu.Items.Add("Закрыть", null, async delegate
            {
                try { if (!machine || !MonitorHost.IsRunning() || await MonitorHost.Elevated("stop") == 0) ExitThread(); }
                catch (Exception error) { if (!stop.IsCancellationRequested) icon.ShowBalloonTip(5000, MonitorHost.Caption, error.Message, ToolTipIcon.Info); }
            });
            icon = new NotifyIcon { Icon = ownedIcon, Text = MonitorHost.Caption, ContextMenuStrip = menu, Visible = true };
            icon.DoubleClick += delegate { Open(); };
            icon.BalloonTipClicked += delegate { Open(); };
            timer.Tick += async delegate { await Poll(); };
            timer.Start();
            var _ = Poll();
        }

        private void Open()
        {
            if (window == null || window.IsDisposed) { window = new MonitorWindow(ThemePreference.LoadDark(), machine); window.Show(); }
            window.Activate();
        }

        private async Task Poll()
        {
            if (MonitorHost.Read<DateTime>(false, machine ? "stop-service-tray.json" : "stop.json") > start) { ExitThread(); return; }
            if (busy) return;
            busy = true;
            try
            {
                if (MonitorHost.Read<DateTime>(false, machine ? "stop-service-tray.json" : "stop.json") > start) { ExitThread(); return; }
                if (!machine && !await Task.Run((Func<bool>)MonitorHost.CanRunProcess))
                {
                    if (!stop.IsCancellationRequested) ExitThread();
                    return;
                }
                var report = machine ? MonitorHost.Read<MonitorHost.Report>(true, "status.json") :
                    await Task.Run(() => MonitorHost.Scan(false, stop.Token), stop.Token);
                if (stop.IsCancellationRequested || report == null || report.Items == null || report.Warning != null ||
                    (machine && DateTime.UtcNow - report.Time > TimeSpan.FromSeconds(45))) return;
                var rules = MonitorHost.ReadRules(machine);
                var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in report.Items)
                {
                    if (item.Health == "Нет отклика" || item.Health == "Есть замечания" || item.Health == "Остановлена")
                        Notify(item, current, item.Health);
                }
                foreach (var item in previous.Where(row => !row.Registered &&
                    !report.Items.Any(other => other.Key == row.Key && other.Pid == row.Pid && other.Started == row.Started)))
                {
                    MonitorRule rule;
                    rule = MonitorCatalog.RuleFor(rules, item.Key);
                    if (rule.Enabled && !rule.Maintenance)
                        Notify(item, current, "Консольный процесс завершился");
                }
                incidents.Clear();
                incidents.UnionWith(current);
                if (!machine) MonitorHost.RecordChanges(false, previous, report.Items);
                previous = report.Items;
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidOperationException) { }
            finally { busy = false; }
        }

        private void Notify(MonitorItem item, HashSet<string> current, string warning)
        {
            string id = item.Key + "|" + (item.Registered ? "" : item.Pid.ToString()) + "|" + warning;
            if (!current.Add(id) || incidents.Contains(id)) return;
            icon.ShowBalloonTip(5500, MonitorHost.Caption, item.Name + ": " + warning, ToolTipIcon.Warning);
        }

        protected override void ExitThreadCore()
        {
            stop.Cancel();
            timer.Stop();
            icon.Visible = false;
            if (window != null) window.Close();
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !resourcesDisposed)
            {
                resourcesDisposed = true;
                timer.Dispose();
                var menu = icon.ContextMenuStrip;
                icon.Dispose();
                if (menu != null) menu.Dispose();
                if (ownedIcon != null) ownedIcon.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class MonitorWindow : BrandWindow
    {
        private readonly ServiceGrid grid = new ServiceGrid();
        private readonly FlushLabel status = new FlushLabel { Name = "MonitorStatus", WrapLines = true, WrapLongWords = true, Margin = new Padding(0, 5, 0, 5) };
        private readonly Font statusBold;
        private RowStatusTone feedbackTone;
        private bool hasFeedback;
        private readonly BrandCheckBox watch, maintenance, automatic;
        private readonly BrandButton restart, folder, check, journal;
        private readonly Timer timer = new Timer { Interval = 10000 };
        private readonly JournalTextBox journalText = new JournalTextBox { FollowUpdates = true, Font = new Font("Consolas", 9F) };
        private readonly ModuleJournalPopup journalPopup;
        private bool readingJournal;
        private string backgroundJournal;
        private readonly System.Text.StringBuilder sessionJournal = new System.Text.StringBuilder();
        private readonly Dictionary<string,string> loggedResults = new Dictionary<string,string>();
        private void RecordDiagnostic(string message, string detail = null)
        {
            string error = ServiceDiagnosticJournal.Append("Мониторинг", message, detail);
            AppendSessionJournal(error == null ? message : message + Environment.NewLine + error);
        }

        private void AppendSessionJournal(string message)
        {
            if (IsDisposed || Disposing) return;
            if (sessionJournal.Length > 120000) sessionJournal.Remove(0, sessionJournal.Length - 80000);
            sessionJournal.AppendLine(DateTime.Now.ToString("HH:mm:ss") + "  " + ApplicationJournal.SafeText(message));
            RenderJournal();
        }

        private void RenderJournal()
        {
            string background = backgroundJournal == null ? "" : "События фонового мониторинга" +
                Environment.NewLine + backgroundJournal.TrimEnd() + Environment.NewLine + Environment.NewLine;
            string current = sessionJournal.Length == 0 ? "" : "Текущий сеанс" + Environment.NewLine + sessionJournal;
            string text = background + current;
            if (journalText.Text == text) return;
            if (text.StartsWith(journalText.Text, StringComparison.Ordinal))
            {
                int start = journalText.SelectionStart;
                int length = journalText.SelectionLength;
                journalText.AppendText(text.Substring(journalText.TextLength));
                journalText.Select(start, length);
            }
            else journalText.Text = text;
        }

        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private ThemePalette colors;
        private readonly bool machine;
        private readonly bool preview;
        private readonly Func<string, Task<string>> previewLaunchOperation;
        private bool busy, elevationRequested;
        private bool useService, updatingSelection, loadingRule, dirty, restarting;
        private Dictionary<string, MonitorRule> rules = new Dictionary<string, MonitorRule>(StringComparer.OrdinalIgnoreCase);

        internal MonitorWindow(bool dark, bool machine = false, bool preview = false, Func<string, Task<string>> previewLaunchOperation = null)
        {
            this.machine = machine;
            this.preview = preview;
            this.previewLaunchOperation = preview ? previewLaunchOperation : null;
            colors = ThemePalette.Create(dark);
            Text = MonitorHost.Caption;
            BackColor = colors.Canvas;
            ForeColor = colors.Text;
            Icon = BrandAssets.LoadIcon();
            NativeWindowTheme.Bind(this, () => colors.Dark);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(1020, 590);
            MinimumSize = new Size(760, 490);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 10F);
            statusBold = new Font(Font, FontStyle.Bold);
            var root = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(18) };
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            var body = new BufferedLayoutPanel { ColumnCount = 1, RowCount = 5, Margin = Padding.Empty };
            foreach (int height in new[] { 45, 58, -1, 72, 42 })
                body.RowStyles.Add(new RowStyle(height < 0 ? SizeType.Percent : SizeType.Absolute, height < 0 ? 100 : height));
            var heading = new InputCaptionLabel { Text = MonitorHost.Caption, Margin = Padding.Empty, Font = new Font(Font.FontFamily, 16F, FontStyle.Bold),
                ForeColor = colors.Text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            var header = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            var theme = new ThemeToggleButton { Dark = dark, Palette = colors, Anchor = AnchorStyles.Right,
                Size = ThemeToggleButton.StandardSize(1F), AccessibleName = "Переключить тему" };
            theme.Click += delegate { SetMonitorTheme(!colors.Dark, theme); };
            header.Controls.Add(heading, 0, 0);
            header.Controls.Add(theme, 1, 0);
            body.Controls.Add(header, 0, 0);
            var actionsRow = Bar(Button("Управление запуском", OpenLaunchOptions),
                Button("Отслеживать всё", () => SetTrackingForAll(true)),
                Button("Отключить отслеживание", () => SetTrackingForAll(false)), Button("Обновить список", RefreshList));
            body.Controls.Add(actionsRow, 0, 1);
            ConfigureGrid();
            var scroll = new LibraryGridScrollBar { Dock = DockStyle.Right, Width = 16, Palette = colors };
            scroll.Bind(grid);
            var area = new BufferedPanel { Dock = DockStyle.Fill, BackColor = colors.Canvas, Margin = new Padding(0, 4, 0, 6) };
            area.Controls.Add(grid);
            area.Controls.Add(scroll);
            body.Controls.Add(area, 0, 2);
            watch = Choice("Отслеживать выбранную службу");
            maintenance = Choice("Отключить принудительный запуск при старте Windows и постоянное отслеживание");
            automatic = Choice("Принудительный запуск службы при старте Windows");
            watch.WrapCaption = maintenance.WrapCaption = automatic.WrapCaption = true;

            maintenance.CaptionAlignment = HorizontalAlignment.Center;
            automatic.CaptionAlignment = HorizontalAlignment.Right;
            var rulesRow = new BufferedLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                Padding = new Padding(0, 5, 0, 5), ColumnCount = 5, RowCount = 1 };
            for (int i = 0; i < rulesRow.ColumnCount; i++)
                rulesRow.ColumnStyles.Add(i % 2 == 0 ? new ColumnStyle(SizeType.Percent, 100F / 3)
                    : new ColumnStyle(SizeType.Absolute, ModuleNavigation.ActionGap));
            rulesRow.Controls.Add(watch, 0, 0);
            rulesRow.Controls.Add(maintenance, 2, 0);
            rulesRow.Controls.Add(automatic, 4, 0);
            body.Controls.Add(rulesRow, 0, 3);
            bool fitPending = false;
            Action fitRuleCaptions = delegate
            {
                if (fitPending || !IsHandleCreated || IsDisposed) return;
                fitPending = true;
                BeginInvoke((MethodInvoker)delegate
                {
                    fitPending = false;
                    if (IsDisposed || Disposing || automatic.Width <= 20) return;
                    using (var graphics = rulesRow.CreateGraphics())
                    {
                        int actionsRequired = ModuleNavigation.PreferredFooterHeight(actionsRow);
                        if (body.RowStyles[1].Height != actionsRequired) body.RowStyles[1].Height = actionsRequired;
                        int textHeight = rulesRow.Controls.OfType<BrandCheckBox>().Max(flag => ChoiceMark.MeasureWrappedCaption(graphics, flag));
                        int required = Math.Max((int)Math.Round(56 * graphics.DpiY / 96F), textHeight + rulesRow.Padding.Vertical + 6);
                        if (body.RowStyles[3].Height != required) body.RowStyles[3].Height = required;
                    }
                });
            };
            actionsRow.Layout += delegate { fitRuleCaptions(); };
            rulesRow.Layout += delegate { fitRuleCaptions(); };
            automatic.TextChanged += delegate { fitRuleCaptions(); };
            FontChanged += delegate { fitRuleCaptions(); };
            DpiChanged += delegate { fitRuleCaptions(); };
            Shown += delegate { fitRuleCaptions(); };
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.ForeColor = colors.Text;
            body.Controls.Add(status, 0, 4);
            WrappedStatusLayout.Bind(body, 4, status, 32);
            restart = Button("Перезапустить", Restart);
            folder = Button("Папка службы", OpenFolder);
            var close = Button("Закрыть", () => { Close(); return Task.FromResult(0); });
            check = Button("Проверить отклик", CheckSelected);
            journal = Button("Журнал", OpenJournal);
            var footer = new BufferedLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                Padding = new Padding(0, 5, 0, 5) };
            var footerButtons = new[] { check, restart, folder, journal, close };
            ModuleNavigation.StandardFooterWithLastPair(footer, footerButtons);
            var viewport = TableWorkspace.Scroll(body, grid, 3);
            viewport.BackColor = colors.Canvas;
            body.Layout += delegate { viewport.PerformLayout(); };
            root.Controls.Add(viewport, 0, 0);
            root.Controls.Add(footer, 0, 1);
            Controls.Add(root);
            Load += delegate
            {
                using (var graphics = footer.CreateGraphics())
                {
                    float scale = graphics.DpiX / 96F;
                    int buttonWidth = (int)Math.Round(ModuleNavigation.FooterButtonWidth * scale);
                    int required = footerButtons.Length * buttonWidth +
                        (footerButtons.Length - 1) * ModuleNavigation.ScaleGap(scale);
                    var workArea = Screen.FromControl(Owner ?? this).WorkingArea;
                    int available = ClientSize.Width - root.Padding.Horizontal;
                    int width = Math.Min(workArea.Width, Width + Math.Max(0, required - available));
                    if (width > Width) Bounds = WindowPlacement.Fit(
                        new Rectangle(Left - (width - Width) / 2, Top, width, Height), workArea);
                }
            };
            journalPopup = new ModuleJournalPopup(this, journalText, () => colors, "Журнал мониторинга", owner =>
            {
                Directory.CreateDirectory(ServiceDiagnosticJournal.Folder);
                Process.Start(new ProcessStartInfo(ServiceDiagnosticJournal.Folder) { UseShellExecute = true });
            });
            CancelButton = close;
            grid.SelectionChanged += delegate { if (!updatingSelection && !dirty) LoadRule(); };
            foreach (var choice in new[] { watch, maintenance, automatic })
                choice.CheckedChanged += async delegate
                {
                    if (loadingRule || dirty) return;
                    dirty = true;
                    try { await SaveRule(choice, choice.Checked); }
                    catch (Exception error) { if (!IsDisposed) { SetFeedback(error.Message, RowStatusTone.Unavailable); } }
                    finally { dirty = false; if (!IsDisposed) LoadRule(); }
                };
            LoadRule();
            Shown += async delegate { if (!preview) await RefreshList(); };
            timer.Tick += async delegate
            {
                var refresh = RefreshList();
                if (journalPopup.IsOpen) await RefreshJournalAsync();
                await refresh;
            };
            if (!preview) timer.Start();
            FormClosed += delegate { stop.Cancel(); timer.Dispose(); statusBold.Dispose(); heading.Font.Dispose(); };
        }

        private void SetMonitorTheme(bool dark, ThemeToggleButton toggle)
        {
            colors = ThemePalette.Create(dark);
            ThemePreference.TrySave(dark);
            toggle.Dark = dark;
            toggle.Palette = colors;
            NativeWindowTheme.Apply(this, dark);
            PaintControls(this);
            grid.BackgroundColor = colors.Canvas;
            grid.GridColor = colors.Border;
            grid.DefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.BackColor = colors.SurfaceAlt;
            grid.DefaultCellStyle.ForeColor = grid.DefaultCellStyle.SelectionForeColor = colors.Text;
            grid.DefaultCellStyle.SelectionBackColor = colors.RowSelection;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = colors.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = colors.Text;
            foreach (DataGridViewRow row in grid.Rows) StyleRow(row, (MonitorItem)row.Tag);
            Invalidate(true);
        }

        private void PaintControls(Control control)
        {
            control.BackColor = colors.Canvas;
            control.ForeColor = control == status ? FeedbackColor() : colors.Text;
            var button = control as BrandButton;
            if (button != null) button.Palette = colors;
            var choice = control as BrandCheckBox;
            if (choice != null) choice.Palette = colors;
            var scroll = control as LibraryGridScrollBar;
            if (scroll != null) scroll.Palette = colors;
            foreach (Control child in control.Controls) PaintControls(child);
        }

        private async Task SetTrackingForAll(bool enabled)
        {
            if (dirty) return;
            dirty = true;
            try
            {
                bool currentMode = machine || await Task.Run((Func<bool>)MonitorHost.IsInstalled);
                if (currentMode)
                {
                    int code = await MonitorHost.Elevated(enabled ? "all" : "none");
                    if (code != 0) throw new IOException(MonitorHost.CommandError(code));
                }
                else await Task.Run(() => MonitorHost.TrackAll(false, enabled));
                if (IsDisposed) return;
                useService = currentMode;
                rules = MonitorHost.ReadRules(currentMode);
                SetFeedback(enabled ? "Отслеживание включено для всех." : "Отслеживание отключено для всех.", RowStatusTone.Ready);
                LoadRule();
            }
            finally { dirty = false; }
            await RefreshList();
        }

        private async Task OpenLaunchOptions()
        {
            bool refreshNeeded = false;
            using (var icon = BrandAssets.LoadIcon())
            using (var bold = new Font(Font, FontStyle.Bold))
            using (var options = new MonitorJournal { Text = "Управление запуском мониторинга", Icon = icon,
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(544, 306),
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                BackColor = colors.Canvas, ForeColor = colors.Text, Padding = new Padding(12, 12, 12, 18), Font = Font,
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.None })
            {
                options.SuspendLayout();
                NativeWindowTheme.Bind(options, () => colors.Dark);
                int actionRowHeight = ModuleNavigation.FooterButtonHeight + ModuleNavigation.ActionGap;
                var layout = new BufferedLayoutPanel { RowCount = 5, ColumnCount = 1,
                    MinimumSize = new Size(0, 4 * actionRowHeight + 36) };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, actionRowHeight));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                var feedback = new FlushLabel { Name = "LaunchFeedback", Text = "Выбери действие.", WrapLines = true,
                    WrapLongWords = true,
                    Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft, ForeColor = colors.Text };
                bool running = false, trayOnly = false;
                var back = new BrandButton { Text = "Назад", Palette = colors, DialogResult = DialogResult.Cancel };
                back.Click += delegate { if (!running || trayOnly) options.Close(); };
                Func<string, Func<Task<string>>, BrandButton> action = (caption, operation) =>
                {
                    var button = new BrandButton { Text = caption, Palette = colors, Dock = DockStyle.Fill };
                    button.Click += async delegate
                    {
                        if (running) return;
                        running = true;
                        trayOnly = caption == "Показать в трее";
                        refreshNeeded |= !trayOnly;
                        using (new DelayedOperationFeedback(() =>
                        {
                            if (options.IsDisposed || options.Disposing) return;
                            feedback.ForeColor = colors.Muted;
                            feedback.Font = Font;
                            feedback.Text = caption + "…";
                        }))
                        {
                            try
                            {
                                var message = await RunLaunchOperation(caption,
                                    () => previewLaunchOperation == null ? operation() : previewLaunchOperation(caption));
                                if (options.IsDisposed || options.Disposing) return;
                                feedback.Text = StatusCaption(message);
                                feedback.ForeColor = colors.Good;
                                feedback.Font = bold;
                            }
                            catch (Exception error)
                            {
                                if (options.IsDisposed || options.Disposing) return;
                                feedback.Text = StatusCaption(error.Message);
                                feedback.ForeColor = colors.Danger;
                                feedback.Font = bold;
                            }
                            finally
                            {
                                running = false;
                            }
                        }
                    };
                    return button;
                };
                Action<int, BrandButton[]> addActions = (index, buttons) =>
                {
                    var row = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                        Padding = new Padding(0, 0, 0, ModuleNavigation.ActionGap) };
                    ModuleNavigation.StandardFooter(row, buttons);
                    layout.Controls.Add(row, 0, index);
                };
                addActions(0, new[] { action("Установить службу", () => ChangeService("install")),
                    action("Удалить службу", () => ConfirmRemoveService(options)) });
                addActions(1, new[] { action("Запустить службу", () => ChangeService("start")),
                    action("Остановить службу", () => ChangeService("stop")) });
                addActions(2, new[] { action("Запустить процесс", () => ChangeProcess(true)),
                    action("Завершить процесс", () => ChangeProcess(false)) });
                addActions(3, new[] { action("Показать в трее", ShowExistingTray) });
                layout.Controls.Add(feedback, 0, 4);
                WrappedStatusLayout.Bind(layout, 4, feedback, 36);
                var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                    Padding = new Padding(0, ModuleNavigation.ActionGap, 0, 0) };
                ModuleNavigation.RightAlignedFooter(footer, back);
                var viewport = new FillContentPanel(layout) { BackColor = colors.Canvas, Margin = Padding.Empty };
                options.CancelButton = back;
                options.Controls.Add(TableWorkspace.PinActions(viewport, footer, actionRowHeight));
                bool fitting = false;
                int lastAutoHeight = 0;
                Action fitContent = delegate
                {
                    if (fitting || !options.IsHandleCreated || options.IsDisposed) return;
                    fitting = true;
                    try
                    {
                        int height = layout.RowStyles.Cast<RowStyle>().Sum(row => (int)Math.Ceiling(row.Height));
                        if (layout.MinimumSize.Height != height) layout.MinimumSize = new Size(0, height);
                        int required = height + footer.Height + options.Padding.Vertical;
                        int available = Screen.FromControl(options).WorkingArea.Height - (options.Height - options.ClientSize.Height);
                        int target = Math.Min(required, available);
                        if (!options.Visible || lastAutoHeight == 0 || options.ClientSize.Height == lastAutoHeight)
                        {
                            lastAutoHeight = target;
                            if (options.ClientSize.Height != target) options.ClientSize = new Size(options.ClientSize.Width, target);
                        }
                    }
                    finally { fitting = false; }
                };
                options.Load += delegate { fitContent(); };
                options.Shown += delegate { fitContent(); };
                layout.Layout += delegate { fitContent(); };
                footer.SizeChanged += delegate { fitContent(); };
                options.FormClosing += delegate(object sender, FormClosingEventArgs args) { if (running && !trayOnly) args.Cancel = true; };
                options.AutoScaleMode = AutoScaleMode.Dpi;
                options.AutoScaleDimensions = new SizeF(96, 96);
                options.PerformAutoScale();
                options.ResumeLayout(true);
                ScopedDialogs.Show(this, options);
            }
            if (!preview && refreshNeeded) await RefreshList();
        }

        internal async Task<string> RunLaunchOperation(string caption, Func<Task<string>> operation)
        {
            const string module = "Мониторинг служб";
            string started = "Нажата кнопка «" + caption + "». Начинаем действие.";
            ApplicationJournal.Event(module, "monitor.action.start", started);
            AppendSessionJournal(started);
            try
            {
                string message = await operation();
                string completed = "«" + caption + "». " + OperationMessage.FinishSentence(message);
                ApplicationJournal.Event(module, "monitor.action.complete", completed);
                AppendSessionJournal(completed);
                return message;
            }
            catch (Exception error)
            {
                string outcome = error is OperationCanceledException ? "Действие отменено." :
                    "Не удалось выполнить действие. " + OperationMessage.FinishSentence(error.Message);
                AppendSessionJournal("«" + caption + "». " + outcome);
                ApplicationJournal.Failure(module, "monitor.action.failure", error, caption);
                throw;
            }
        }

        internal static async Task<string> ShowExistingTray()
        {
            bool serviceRunning = await Task.Run(() =>
            {
                if (MonitorHost.IsRunning() && MonitorHost.IsInstalled()) return true;
                if (MonitorHost.ProcessTrayRunning()) return false;
                throw new InvalidOperationException("Мониторинг не запущен. Сначала запусти службу или процесс.");
            });
            if (!serviceRunning) return "Значок мониторинга уже в трее.";

            await Task.Run(() => MonitorHost.StartTray(true));
            for (int i = 0; i < 20; i++)
            {
                if (await Task.Run((Func<bool>)MonitorHost.ServiceTrayRunning)) return "Значок мониторинга показан в трее.";
                await Task.Delay(250);
            }
            throw new IOException("Не удалось показать значок мониторинга.");
        }

        internal static async Task<string> ChangeProcess(bool start)
        {
            if (!start) return await Task.Run(() => MonitorHost.CloseProcess());
            await Task.Run((Action)MonitorHost.InstallProcess);
            for (int i = 0; i < 48; i++)
            {
                if (MonitorHost.ProcessTrayRunning()) return "Процесс мониторинга запущен.";
                await Task.Delay(250);
            }
            throw new IOException("Не удалось подтвердить запуск процесса.");
        }

        private static Task<string> ConfirmRemoveService(Form owner)
        {
            MonitorHost.RequireSeparateManagerForCleanup();
            if (BrandMessageBox.Show(owner, "Удалить службу мониторинга?", MonitorHost.Caption,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                throw new OperationCanceledException("Удаление службы отменено.");
            return ChangeService("remove");
        }

        internal static async Task<string> ChangeService(string command)
        {
            bool remove = command == "remove";
            if (remove) MonitorHost.RequireSeparateManagerForCleanup();
            bool wasAbsent = remove && await Task.Run(() => MonitorHost.CanRunProcess());
            bool resumeProcess = command == "install" && MonitorHost.ProcessTrayRunning();
            if (resumeProcess) await Task.Run(() => MonitorHost.StopTrayAndWait(false));
            int code;
            try { code = await MonitorHost.Elevated(command); }
            finally
            {
                if (resumeProcess && MonitorHost.CanRunProcess()) MonitorHost.StartTray(false);
            }
            if (remove && (code == 0 || code == MonitorHost.RemovalIncomplete) && await Task.Run(() => MonitorHost.CanRunProcess()))
            {
                string state = wasAbsent ? "Служба мониторинга уже отсутствовала." : "Служба мониторинга удалена.";
                try { await Task.Run((Action)MonitorHost.DisableServiceTray); }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                    throw new IOException(state + " Очистка в текущем профиле не завершена.\r\n" + error.Message, error);
                }
                if (code != 0) throw new System.ComponentModel.Win32Exception(code, MonitorHost.CommandError(code));
                return state + " Процессы и автозапуск текущего профиля очищены. Файлы мониторинга удалены.";
            }
            if (code == 1223) throw new OperationCanceledException(MonitorHost.CommandError(code),
                new System.ComponentModel.Win32Exception(code));
            if (code != 0) throw new System.ComponentModel.Win32Exception(code, MonitorHost.CommandError(code));
            if (command == "install" || command == "start")
            {
                if (!MonitorHost.IsInstalled() || !MonitorHost.IsRunning())
                    throw new IOException("Windows не подтвердила запуск службы мониторинга.");
                await Task.Run((Action)MonitorHost.EnableServiceTray);
                return command == "install" ? "Служба мониторинга установлена и запущена." : "Служба мониторинга запущена.";
            }
            if (remove) throw new IOException("Windows не подтвердила отсутствие службы мониторинга. Повтори проверку через несколько секунд.");
            if (MonitorHost.IsRunning()) throw new IOException("Windows ещё завершает остановку службы.");
            return "Служба мониторинга остановлена. Автозапуск сохранён.";
        }

        private void StyleRow(DataGridViewRow row, MonitorItem item)
        {
            if (item == null) return;
            var tone = item.Health == "Нет отклика" || item.Health == "Остановлена" ? RowStatusTone.Unavailable :
                item.Health == "Есть замечания" ? RowStatusTone.Warning :
                item.Health == "Отвечает" ? RowStatusTone.Ready : RowStatusTone.Neutral;
            TableRowStatus.Apply(row, 4, colors, tone);
        }

        private void ConfigureGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.EditMode = DataGridViewEditMode.EditProgrammatically;
            grid.TouchScrollingEnabled = true;
            grid.MultiSelect = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.RowHeadersVisible = false;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.Single;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.DefaultCellStyle.Padding = new Padding(5, 0, 5, 0);
            grid.AllowUserToResizeRows = grid.AllowUserToResizeColumns = grid.AllowUserToOrderColumns = false;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.ScrollBars = ScrollBars.None;
            grid.BackgroundColor = colors.Canvas;
            grid.GridColor = colors.Border;
            grid.DefaultCellStyle.BackColor = colors.Surface;
            grid.DefaultCellStyle.ForeColor = colors.Text;
            grid.DefaultCellStyle.SelectionBackColor = colors.RowSelection;
            grid.DefaultCellStyle.SelectionForeColor = colors.Text;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = colors.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = colors.Text;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = colors.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = colors.Text;
            grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.RowTemplate.MinimumHeight = 32;
            grid.RowTemplate.Height = 32;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            foreach (var column in new[] { "Служба или процесс", "Тип", "PID", "Состояние", "Реальное состояние" })
                grid.Columns.Add(column, column);
            grid.Columns[0].FillWeight = 175;
            var pid = grid.Columns[2];
            pid.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            pid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            EventHandler fitPid = delegate
            {
                if (!grid.IsHandleCreated || grid.IsDisposed) return;
                using (var graphics = grid.CreateGraphics())
                {
                    int width = TextRenderer.MeasureText(graphics, UInt32.MaxValue.ToString(), grid.Font).Width +
                        grid.DefaultCellStyle.Padding.Horizontal + 2;
                    if (pid.Width != width) pid.Width = width;
                }
            };
            grid.HandleCreated += fitPid;
            grid.FontChanged += fitPid;
            DpiChanged += (sender, args) => fitPid(sender, args);
        }

        private BrandButton Button(string caption, Func<Task> action)
        {
            var button = new BrandButton { Text = caption, Palette = colors, Dock = DockStyle.Fill };
            button.Click += async delegate
            {
                try { await action(); }
                catch (OperationCanceledException) { }
                catch (Exception error) { if (!IsDisposed) SetFeedback(error.Message, RowStatusTone.Unavailable); }
            };
            return button;
        }

        private BrandCheckBox Choice(string text)
        {
            return new BrandCheckBox { Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty, Palette = colors, ForeColor = colors.Text, BackColor = colors.Canvas };
        }

        private static Control Bar(params Control[] controls)
        {
            var row = new BufferedLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = controls.Length, Margin = Padding.Empty,
                Padding = new Padding(0, 5, 0, 5) };
            for (int i = 0; i < controls.Length; i++)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / controls.Length));
                controls[i].Margin = new Padding(0, 0, i == controls.Length - 1 ? 0 : ModuleNavigation.ActionGap, 0);
                row.Controls.Add(controls[i], i, 0);
            }
            if (controls.All(control => control is Button))
                ModuleNavigation.StandardFooter(row, controls.Cast<Button>().ToArray());
            return row;
        }

        private MonitorItem Selected { get { return grid.CurrentRow == null ? null : grid.CurrentRow.Tag as MonitorItem; } }
        private bool ServiceMode { get { return useService; } }

        private void LoadRule()
        {
            var item = Selected;
            watch.Enabled = maintenance.Enabled = folder.Enabled = item != null;
            check.Enabled = item != null && item.Pid != 0;
            bool service = item != null && item.Registered;
            automatic.Enabled = service && ServiceMode;
            automatic.AccessibleDescription = "Запускает выбранную службу при старте Windows. В режиме обслуживания пропускается.";
            automatic.Text = "Принудительный запуск службы при старте Windows" +
                (ServiceMode ? "" : " (служба мониторинга не установлена)");
            restart.Enabled = service && item.State == "Running" && item.CanRestart;
            MonitorRule rule = null;
            if (dirty) return;
            if (item != null) rule = MonitorCatalog.RuleFor(rules, item.Key);
            loadingRule = true;
            watch.Checked = rule != null && rule.Enabled;
            maintenance.Checked = rule != null && rule.Maintenance;
            automatic.Checked = rule != null && rule.ForceStartup && automatic.Enabled;
            loadingRule = false;

        }

        private bool TryElevateMonitoring(bool serviceMode)
        {
            if (elevationRequested || Program.StartupElevationDeclined || ServiceProbeForm.IsAdministrator()) return false;
            elevationRequested = true;
            try
            {
                string arguments = "--open-monitor-elevated " + (colors.Dark ? "dark" : "light") +
                    (serviceMode ? " service" : " process");
                using (var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, arguments)
                    { UseShellExecute = true, Verb = "runas" }))
                {
                    if (process == null) throw new InvalidOperationException("Windows не запустила мониторинг.");
                }
                Close();
                return true;
            }
            catch (Exception error)
            {
                var native = error as System.ComponentModel.Win32Exception;
                SetFeedback(native != null && native.NativeErrorCode == 1223 ?
                    "Повышение прав отменено" : "Не удалось повысить права. " + error.Message, RowStatusTone.Unavailable);
                return false;
            }
        }

        private async Task RefreshList()
        {
            if (busy || dirty || restarting || IsDisposed) return;
            busy = true;
            try
            {
                bool currentMode = false;
                Dictionary<string, MonitorRule> newRules = null;
                var report = await Task.Run(() =>
                {
                    currentMode = machine || MonitorHost.IsInstalled();
                    newRules = MonitorHost.ReadRules(currentMode);
                    if (currentMode)
                    {
                        var cached = MonitorHost.Read<MonitorHost.Report>(true, "status.json");
                        if (MonitorHost.IsRunning() && cached != null && !cached.AccessDenied && DateTime.UtcNow - cached.Time < TimeSpan.FromSeconds(45))
                            return cached;
                    }
                    return MonitorHost.Scan(currentMode, stop.Token);
                }, stop.Token);
                if (IsDisposed || stop.IsCancellationRequested || dirty) return;
                if (report.AccessDenied && TryElevateMonitoring(currentMode)) return;
                if (report.Items == null) { SetFeedback(report.Error, RowStatusTone.Unavailable); return; }
                useService = currentMode;
                rules = newRules;
                var selected = Selected;
                updatingSelection = true;
                try
                {
                    using (grid.BatchUpdate())
                    {
                        var old = grid.Rows.Cast<DataGridViewRow>().Select(row => row.Tag as MonitorItem).ToArray();
                        bool same = old.Length == report.Items.Count &&
                            old.Zip(report.Items, SameIdentity).All(equal => equal);
                        if (!same) grid.Rows.Clear();
                        for (int i = 0; i < report.Items.Count; i++)
                        {
                            var item = report.Items[i];
                            string diagnostic = item.Name + ": " + item.Kind + (item.Registered ? "; Windows=" : "; процесс=") + item.State + "; PID=" + item.Pid +
                                "; запуск UTC (ticks)=" + item.Started + "; файл=" + item.Path +
                                "; результат=" + item.Health + "; " + item.Detail;
                            string prior;
                            if (!loggedResults.TryGetValue(item.Key, out prior) || prior != diagnostic)
                            { RecordDiagnostic(item.Name + " (" + item.Kind + "): " + item.Health + ".", diagnostic); loggedResults[item.Key] = diagnostic; }
                            if (!MonitorCatalog.RuleFor(rules, item.Key).Enabled)
                            {
                                item.Health = "Не отслеживается";
                                item.Detail = String.Empty;
                            }
                            object[] cells = { item.Name, item.Kind,
                                item.Pid == 0 ? "—" : item.Pid.ToString(), StateLabel(item.State), item.Health };
                            var row = same ? grid.Rows[i] : grid.Rows[grid.Rows.Add(cells)];
                            if (same)
                                for (int col = 0; col < cells.Length; col++)
                                    if (!Equals(row.Cells[col].Value, cells[col])) row.Cells[col].Value = cells[col];
                            row.Tag = item;
                            row.Cells[4].ToolTipText = item.Detail ?? String.Empty;
                            if (!same || old[i].Health != item.Health) StyleRow(row, item);
                            if (!same && SameIdentity(selected, item)) grid.CurrentCell = row.Cells[0];
                        }
                    }
                }
                finally { grid.ResumeLayout(); updatingSelection = false; }
                if (selected == null || Selected == null || Selected.Key != selected.Key) dirty = false;
                if (report.Warning != null)
                {
                    SetFeedback(report.Warning, RowStatusTone.Warning);
                    hasFeedback = false;
                }
                else if (!hasFeedback) status.Text = (useService ? "Режим службы Windows" : "Режим процесса") +
                    ". Проверено в " + report.Time.ToLocalTime().ToString("HH:mm:ss");
                LoadRule();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!IsDisposed) SetFeedback(error.Message, RowStatusTone.Unavailable); }
            finally { busy = false; }
        }

        private static bool SameIdentity(MonitorItem first, MonitorItem second)
        {
            return first != null && second != null && first.Key == second.Key &&
                (second.Registered || first.Pid == second.Pid && first.Started == second.Started);
        }

        private static string StateLabel(string state)
        {
            return state == "Running" ? "Работает" : state == "Stopped" ? "Остановлена" : "Переходное состояние";
        }

        private async Task SaveRule(BrandCheckBox choice, bool value)
        {
            var item = Selected;
            if (item == null) return;
            if (ServiceMode)
            {
                int code = await MonitorHost.Elevated("rule", Convert.ToBase64String(Encoding.UTF8.GetBytes(item.Key)),
                    watch.Checked ? "1" : "0", maintenance.Checked ? "1" : "0", automatic.Checked ? "1" : "0");
                if (code != 0) throw new IOException(MonitorHost.CommandError(code));
            }
            else
            {
                var rule = new MonitorRule { Enabled = watch.Checked, Maintenance = maintenance.Checked };
                await Task.Run(() => MonitorHost.SaveRule(false, item.Key, rule));
            }
            if (!IsDisposed)
            {
                rules = MonitorHost.ReadRules(ServiceMode);
                string result = choice == watch ? (value ? "Отслеживание включено" : "Отслеживание отключено") :
                    choice == maintenance ? (value ? "Режим обслуживания включён" : "Режим обслуживания выключен") :
                    (value ? "Принудительный запуск включён" : "Принудительный запуск отключён");
                SetFeedback(result + " для «" + item.Name + "».", RowStatusTone.Ready);
            }
        }

        private async Task Restart()
        {
            var item = Selected;
            if (item == null || !item.Registered || !item.CanRestart || item.State != "Running") return;
            if (BrandMessageBox.Show(this, "Перезапустить «" + item.Name + "» и снова проверить отклик?",
                MonitorHost.Caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            restart.Enabled = false;
            restarting = true;
            try
            {
                await Task.Run(() =>
                {
                    using (var process = Process.Start(ServiceManagement.BuildHelperStartInfo(Application.ExecutablePath,
                        item.Name, "restart-matching", ServiceManagement.EncodeExpectedExecutable(item.Path))))
                    {
                        process.WaitForExit();
                        if (process.ExitCode != 0) throw new IOException("Windows не смогла перезапустить службу. Код: " + process.ExitCode);
                    }
                });
                if (IsDisposed) return;
                SetFeedback("Служба запускается. Ждём штатного отклика до 60 с…", RowStatusTone.Neutral);
                var latest = await Task.Run(() => MonitorCatalog.WaitAfterRestart(item.Key, stop.Token), stop.Token);
                if (!IsDisposed) ShowProbeResult(latest);
            }
            finally { restarting = false; if (!IsDisposed) LoadRule(); }
        }

        private Color FeedbackColor()
        {
            return feedbackTone == RowStatusTone.Ready ? colors.Good :
                feedbackTone == RowStatusTone.Unavailable ? colors.Danger : colors.Text;
        }

        private void SetFeedback(string message, RowStatusTone tone, string userMessage = null)
        {
            if (!String.Equals(status.Text, message, StringComparison.Ordinal))
                ApplicationJournal.Event("Мониторинг служб", "monitor.status", userMessage ?? message,
                    "tone=" + tone + (userMessage == null ? "" : " | " + message));
            hasFeedback = true;
            feedbackTone = tone;
            status.Text = tone == RowStatusTone.Ready || tone == RowStatusTone.Unavailable ? StatusCaption(message) : message;
            status.ForeColor = FeedbackColor();
            status.Font = tone == RowStatusTone.Ready || tone == RowStatusTone.Unavailable ? statusBold : Font;
        }

        internal static string StatusCaption(string message)
        {
            return (message ?? String.Empty).TrimEnd().TrimEnd('.');
        }

        private void ShowProbeResult(MonitorItem item)
        {
            if (item == null) { SetFeedback("Служба исчезла из списка.", RowStatusTone.Unavailable); return; }
            var tone = item.Health == "Отвечает" ? RowStatusTone.Ready : item.Health == "Нет отклика" ||
                item.Health == "Остановлена" || item.Health == "Проверка недоступна" ? RowStatusTone.Unavailable : RowStatusTone.Neutral;
            string summary = item.Name + ": " + item.Health + ".";
            SetFeedback(summary + " " + item.Detail, tone, summary);
        }

        private async Task CheckSelected()
        {
            var item = Selected;
            if (item == null) return;
            RecordDiagnostic("Проверяем " + item.Name + ".", "PID=" + item.Pid + "; путь=" + item.Path);
            check.Enabled = false;
            try
            {
                await Task.Run(() => MonitorCatalog.Check(item, new MonitorRule { Enabled = true }, stop.Token), stop.Token);
                RecordDiagnostic(item.Name + ": " + item.Health + ".", item.Detail);
                if (!IsDisposed) ShowProbeResult(item);
            }
            catch (OperationCanceledException) { RecordDiagnostic("Проверка отменена: " + item.Name); }
            catch (Exception error) { RecordDiagnostic("Ошибка проверки " + item.Name + ": " + error.Message); }
            finally { if (!IsDisposed) check.Enabled = true; }
        }

        private async Task OpenJournal()
        {
            if (journalText.TextLength == 0) journalText.Text = "Загружаем журнал…";
            journalPopup.Show();
            await RefreshJournalAsync();
        }

        private async Task RefreshJournalAsync()
        {
            if (readingJournal || IsDisposed) return;
            readingJournal = true;
            string text;
            try { text = await Task.Run(() => MonitorHost.ReadJournal(machine || MonitorHost.IsInstalled())); }
            catch (IOException error) { text = "Не удалось прочитать журнал. " + error.Message; }
            catch (UnauthorizedAccessException error) { text = "Не удалось прочитать журнал. " + error.Message; }
            finally { readingJournal = false; }
            if (IsDisposed || Disposing) return;
            backgroundJournal = text;
            RenderJournal();
        }

        private Task OpenFolder()
        {
            var item = Selected;
            if (item != null && Directory.Exists(Path.GetDirectoryName(item.Path)))
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(item.Path)) { UseShellExecute = true });
            return Task.FromResult(0);
        }

        private sealed class MonitorJournal : BrandWindow { }
    }
}
