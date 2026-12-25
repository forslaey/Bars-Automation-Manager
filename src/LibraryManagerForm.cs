using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class LibraryManagerForm : ManagerModuleForm, IModuleOperation
    {
        private readonly ModuleJournalPopup liveJournal;
        private readonly LibraryGridScrollBar gridScroll = new LibraryGridScrollBar();
        private readonly ServiceGrid grid = new ServiceGrid();
        private readonly DownloadProgressView transfer = new DownloadProgressView
        {
            CompactEmptyDetails = true,
            AutoFitParentRow = false
        };
        private readonly Label summary, sourceLabel, activity;
        private readonly BrandButton refresh, install, stop, report, selectAll;
        private readonly RefreshToggle monitor = new RefreshToggle();
        private readonly JournalTextBox journal = new JournalTextBox { FollowUpdates = true };
        private readonly Timer timer = new Timer { Interval = 30000 };
        private readonly Dictionary<string, LibraryCheck> checks = new Dictionary<string, LibraryCheck>();
        private readonly HashSet<string> selection = new HashSet<string>();
        private readonly Font headerFont = new Font("Segoe UI", 10.5F, FontStyle.Bold);
        private int measuredGridDpi;
        private float measuredGridFontHeight;
        private readonly bool preview;
        private bool checking, installing, stopRequested, binding, firstScan = true, useFocusedRow;
        private bool explicitSelection;
        private string source, sourceError;
        private LibraryJournal operationJournal;
        private bool journalWriteFailed;
        private LibrarySession activeSession;
        private volatile bool cancelRequested;
        private bool closeAfterCancel;
        private bool rebootRequired, pendingRestart;
        private readonly BrandButton restart;
        private readonly ToolTip restartHelp = new DisabledHoverToolTip();
        private readonly TableLayoutPanel statusLayout;
        private readonly Card tableCard;
        private readonly TableLayoutPanel actions;
        private readonly RowStyle actionsRow = new RowStyle(SizeType.Absolute, 62);
        private readonly RowStyle progressRow = new RowStyle(SizeType.Absolute, 54);
        private RowStyle footerRow = new RowStyle(SizeType.Absolute, 94);
        private readonly RowStyle footerActivityRow = new RowStyle(SizeType.Absolute, 32);
        private readonly BrandButton windowsComponents;
        private Func<bool, DialogResult> confirmCancellation = null;
        internal const string CancelWarning = "Отменить очередь и завершить процессы текущего установщика?\r\n\r\nСначала отправим запрос закрытия; через 2 секунды завершим оставшиеся процессы этой очереди. Принудительное прерывание может оставить компонент установленным частично. Полный откат не гарантирован; после отмены нужна проверка.\r\n\r\nСистемную службу Windows Installer и посторонние установки не завершаем. Windows может продолжить завершение своей операции или откат.";
        private DotNetUpdatesForm dotNetUpdates;
        private string pendingDotNetSource;
        private TaskCompletionSource<bool> libraryPlanReady;
        private bool dotNetOnly=false;
        private IEnumerable<LibraryCheck> VisibleChecks {get{return checks.Values.Where(c=>!dotNetOnly||c.Package.Kind==LibraryKind.DotNet||c.Package.Kind==LibraryKind.Framework);}}
        internal bool MenuRequested { get; private set; }
        internal override void ResumeSession() { MenuRequested=false; base.ResumeSession(); }
        internal bool IsInstalling { get { return installing; } }
        internal string SourceDirectory { get { return source; } }
        public LibraryManagerForm(bool previewMode) : base("Менеджер библиотек", new Size(1120, 912))
        {
            preview = previewMode; MinimumSize = new Size(840, 500);
            if (!preview)
            {
                try { if (File.Exists(LibraryCatalog.CachePath)) LibraryCatalog.Load(LibraryCatalog.CachePath); } catch (Exception ex) { sourceError = "Не удалось прочитать сохранённый каталог: " + ex.Message; }
                source = LibrarySource.AutoDetect(BundleFolders.ExecutableDirectory);
                if (source == null)
                {
                    try { string path = ApplicationStorage.FilePath("library-source.txt"); if (File.Exists(path)) { string saved = File.ReadAllText(path).Trim(); if (Directory.Exists(saved) && !Path.GetFileName(saved.TrimEnd(Path.DirectorySeparatorChar)).Equals("Библиотеки", StringComparison.OrdinalIgnoreCase)) source = LibrarySource.NormalizeRoot(saved); } } catch (Exception) { }
                }
            }
            var body = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            const int titleHeight = 32, monitorRowHeight = 28, sourceRowHeight = 33, cardBottom = 7, cardGap = 9;
            int statusHeight = titleHeight + monitorRowHeight + sourceRowHeight + ModuleHeadingStyle.Top + cardBottom + cardGap;
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, statusHeight)); body.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); body.RowStyles.Add(progressRow); body.RowStyles.Add(footerRow);
            var status = new Card { Dock = DockStyle.Fill, Padding = new Padding(ModuleHeadingStyle.Left,ModuleHeadingStyle.Top,12,cardBottom), Margin = new Padding(0, 0, 0, cardGap) };
            statusLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 4, Margin = Padding.Empty };
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0)); // Theme switch on compact screens.
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
            statusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, titleHeight)); statusLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); statusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, monitorRowHeight)); statusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, sourceRowHeight));
            Label title = ModuleHeading("Менеджер библиотек"); statusLayout.Controls.Add(title, 0, 0);
            monitor.Text = "Проверять каждые 30 с"; monitor.AccessibleName = "Проверять каждые 30 секунд"; monitor.Dock = DockStyle.None; monitor.Anchor = AnchorStyles.Right; monitor.Checked = true; monitor.Height = 28;
            // Balance the card's top inset against the space above the folder button.
            monitor.Margin = new Padding(0, 0, 0, ModuleHeadingStyle.Top - 2);
            monitor.CheckedChanged += delegate { timer.Enabled = Visible && monitor.Checked && !preview; };
            statusLayout.Controls.Add(monitor, 2, 0);
            statusLayout.SetRowSpan(monitor, 3);
            statusLayout.Layout += delegate
            {
                using (Graphics graphics = monitor.CreateGraphics())
                {
                    int textWidth = TextRenderer.MeasureText(graphics, monitor.Text, monitor.Font, Size.Empty,
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                    int desired = (int)Math.Ceiling(54 * graphics.DpiX / 96F) + textWidth;
                    int width = Math.Max(1, Math.Min(desired, statusLayout.GetColumnWidths()[2]));
                    if (monitor.Width != width) monitor.Width = width;
                }
            };
            summary = Label("Проверяем установленные компоненты…", true); ((FlushLabel)title).InkLeft=g=>TextInkMetrics.Left(summary.Text,summary.Font,g,false); statusLayout.Controls.Add(summary, 0, 2);
            statusLayout.SetColumnSpan(summary, 2);
            sourceLabel = new FlushLabel {Text="",Tag="muted",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty,AutoEllipsis=true,InkLeft=g=>TextInkMetrics.Left(summary.Text,summary.Font,g,false)}; sourceLabel.Font = new Font("Segoe UI", 9); statusLayout.Controls.Add(sourceLabel, 0, 3);
            statusLayout.SetColumnSpan(sourceLabel, 2);
            var chooseSource = Button("Выбрать папку", false);
            chooseSource.Margin = new Padding(0, 1, 0, 0);
            chooseSource.Click += async delegate
            {
                if (checking || installing || preview) return;
                using (var dialog = new FolderBrowserDialog { Description = "Выбери папку комплекта Менеджер автоматизации Барс или папку _libraries", ShowNewFolderButton = false, SelectedPath = BundleFolders.PickerStart(source) })
                {

                    if (ScopedDialogs.Show(this, dialog) != DialogResult.OK) return;
                    try
                    {
                        string selected = LibrarySource.NormalizeRoot(dialog.SelectedPath);
                        Directory.CreateDirectory(ApplicationStorage.DirectoryPath);
                        File.WriteAllText(ApplicationStorage.FilePath("library-source.txt"), selected, Encoding.UTF8);
                        if (Path.GetFileName(selected).Equals("_libraries", StringComparison.OrdinalIgnoreCase))
                            BundlePreferences.Save(BundleFolders.BundleRoot(selected));
                        source = selected;
                        UpdateSource();
                    }
                    catch (Exception ex) { WriteLibraryLog("Не удалось открыть выбранную папку установщиков.", ex.ToString()); return; }
                }
                await RefreshAsync(true);
            };


            statusLayout.Controls.Add(chooseSource, 2, 3);
            status.Controls.Add(statusLayout);
            body.Controls.Add(status, 0, 0);
            tableCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 12), Margin = new Padding(0, 0, 0, 12) };
            var tableLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            tableLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tableLayout.RowStyles.Add(actionsRow);
            tableLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
            foreach (int weight in new[] { 1, 1, 1, 1, 1, 1 }) actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F/6)); actions.Padding=new Padding(0,0,14,0);actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            refresh = Button("Сканировать систему", false); refresh.Click += async delegate { await RefreshAsync(true); };
            BrandButton select = Button("Выбрать недостающие", false); select.Click += delegate { if (installing || checking) return; SelectMissing(); RenderRows(); };
            selectAll = Button("Выбрать всё", false); selectAll.Click += delegate { ToggleAll(); };
            install = Button("Установить выбранные", true); install.Click += async delegate { await InstallAsync(); };
            stop = Button("Отменить операцию", false); stop.Margin = Padding.Empty; stop.Enabled = false;
            stop.Click += delegate { if (installing && !cancelRequested && ConfirmCancel(false)) RequestCancellation(false); };
            actions.Controls.Add(install, 0, 0); actions.Controls.Add(select, 1, 0); actions.Controls.Add(selectAll, 2, 0); actions.Controls.Add(refresh, 3, 0); actions.Controls.Add(stop, 5, 0); tableLayout.Controls.Add(actions, 0, 0);
            var network=Button("Обновления .NET",false);network.Margin=new Padding(0,0,10,0);
            network.Click += async delegate { await OpenDotNetUpdates(); };
            actions.Controls.Add(network,4,0);
            ModuleNavigation.FooterWithHeight(actions, false, 52, install, select, selectAll, refresh, network, stop);
            bool actionLayoutQueued = false;
            tableLayout.Layout += delegate
            {
                if (actionLayoutQueued || !tableLayout.IsHandleCreated || IsDisposed) return;
                actionLayoutQueued = true;
                tableLayout.BeginInvoke((MethodInvoker)delegate
                {
                    try
                    {
                        if (IsDisposed || !Visible) return;
                        int height = ModuleNavigation.PreferredFooterHeight(actions) + actions.Margin.Vertical;
                        if (actionsRow.Height != height) actionsRow.Height = height;
                        if (actions.Height + actions.Margin.Vertical != height) tableLayout.PerformLayout();
                    }
                    finally { actionLayoutQueued = false; }
                });
            };
            ConfigureGrid(); var gridSlot = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            gridScroll.LimitTrackToWholeRows=true;gridScroll.UseCardBackground=true; gridScroll.Dock = DockStyle.Right; gridScroll.Width = 14; gridScroll.Bind(grid); gridSlot.Controls.Add(grid); gridSlot.Controls.Add(gridScroll); tableLayout.Controls.Add(gridSlot, 0, 1); tableCard.Controls.Add(tableLayout); body.Controls.Add(tableCard, 0, 1);
            liveJournal = new ModuleJournalPopup(this, journal, () => Colors, "Журнал проверки и установки", OpenJournal);
            transfer.Dock = DockStyle.Fill; transfer.Margin = new Padding(0, 2, 0, 2); body.Controls.Add(transfer, 0, 2);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 2, Padding = new Padding(0, 10, 0, 0), Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140)); footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 0)); footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            restart = Button("Перезагрузка", false); ModuleNavigation.Configure(restart); restart.Margin = new Padding(0, 0, 10, 0); restart.Click += async delegate { if (!installing && !checking) await RestartOffer.Show(this); }; footer.Controls.Add(restart, 3, 1);
            activity = Label("Папка установщиков не нужна для проверки системы", true);
            activity.Font = new Font("Segoe UI", 9);
            activity.AutoEllipsis = false;
            activity.Margin = new Padding(0, 0, 0, ModuleNavigation.ActionGap);
            report = Button("Журнал", false); ModuleNavigation.Configure(report); report.Width=180; report.Margin=new Padding(0,0,10,0); report.Click += delegate { liveJournal.Show(); }; footer.Controls.Add(report, 1, 1);
            BrandButton back = Button("В меню", false); ModuleNavigation.Configure(back); back.Click += delegate { if (ModuleNavigation.ReturnToHub()) return; MenuRequested = true; Close(); }; footer.Controls.Add(back, 4, 1);
            windowsComponents = Button("Компоненты", false); ModuleNavigation.Configure(windowsComponents); windowsComponents.Margin=new Padding(0,0,10,0); windowsComponents.Click += async delegate { await OpenWindowsComponents(); }; footer.Controls.Add(windowsComponents, 2, 1);
            var close = Button("Закрыть", false);
            close.Click += delegate { Close(); };
            ModuleNavigation.RightAlignedFooter(footer, report, windowsComponents, restart, back, close);
            var footerStack = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 2 };
            footerStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footerStack.RowStyles.Add(footerActivityRow);
            footerStack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            footerStack.Controls.Add(activity, 0, 0);
            footerStack.Controls.Add(footer, 0, 1);
            body.Controls.Add(footerStack, 0, 3);
            Root.AutoScroll = false;
            TableWorkspace.FitWholeRows(grid, gridScroll, () => grid.Parent.Controls.OfType<Button>()
                .Where(button => button.Visible && button.Dock == DockStyle.Bottom).Sum(button => button.Height));
            // Progress belongs to the fixed footer, not to the scrolling table.
            body.Controls.Remove(transfer);
            body.RowStyles.RemoveAt(2); body.RowCount = 3; body.SetRow(footerStack, 2);
            footerStack.RowCount = 3;
            footerStack.SetRow(activity, 1); footerStack.SetRow(footer, 2);
            footerStack.RowStyles.Insert(0, progressRow);
            footerStack.Controls.Add(transfer, 0, 0);
            body.RowStyles[2].Height += progressRow.Height;
            var workspace = (TableLayoutPanel)TableWorkspace.WithFooter(body, grid, footerStack, 4);
            TableWorkspace.CompactColumns(grid, Button("Сведения о строке", false),
                (FillContentPanel)workspace.GetControlFromPosition(0, 0), 4, 2, 3, 6);
            footerRow = workspace.RowStyles[1];
            // On short screens use the space alongside the two rows of full-size buttons.
            footerStack.ColumnCount = 2;
            var buttonColumn = new ColumnStyle(SizeType.Absolute, 0);
            footerStack.ColumnStyles.Add(buttonColumn);
            bool beside = false, reserving = false, pendingMeasure = false;
            LayoutEventHandler reserveFooter = null;
            reserveFooter = delegate {
                if (!IsHandleCreated || IsDisposed || reserving) return;
                reserving = true;
                try
                {
                float scale;
                using (var graphics = footerStack.CreateGraphics()) scale = graphics.DpiX / 96F;
                int gap = ModuleNavigation.ScaleGap(scale);
                int buttonWidth = (int)Math.Round(ModuleNavigation.FooterButtonWidth * scale);
                int group = 3 * buttonWidth + gap * 2;
                int available = footerStack.ClientSize.Width;
                bool side = ClientSize.Height <= 560 * scale && available >= group + gap + 210 * scale &&
                    available < 5 * buttonWidth + gap * 4;
                if (side != beside || buttonColumn.Width != (side ? group : 0))
                {
                    beside = side;
                    footerStack.SuspendLayout();
                    try
                    {
                        buttonColumn.Width = side ? group : 0;
                        footerStack.SetCellPosition(footer, new TableLayoutPanelCellPosition(side ? 1 : 0, side ? 0 : 2));
                        footerStack.SetRowSpan(footer, side ? 3 : 1);
                        footerStack.SetRowSpan(activity, side ? 2 : 1);
                        transfer.Margin = new Padding(0, transfer.Margin.Top, side ? gap : 0, transfer.Margin.Bottom);
                        activity.Margin = new Padding(0, 0, side ? gap : 0, activity.Margin.Bottom);
                    }
                    finally { footerStack.ResumeLayout(true); }
                    // TableLayoutPanel can still report the old button column during a move.
                    // Measure once more after WinForms commits the new spans and widths.
                    if (!pendingMeasure)
                    {
                        pendingMeasure = true;
                        BeginInvoke((MethodInvoker)delegate {
                            pendingMeasure = false;
                            if (IsDisposed || Disposing || !IsHandleCreated) return;
                            reserveFooter(footerStack, null);
                            workspace.PerformLayout();
                        });
                    }
                }
                int progressHeight = transfer.RequiredHeight;
                if (progressRow.Height != progressHeight) progressRow.Height = progressHeight;
                int info = progressHeight + (int)Math.Ceiling(footerActivityRow.Height);
                int buttonsHeight = ModuleNavigation.PreferredFooterHeight(footer);
                int minimum = beside ? Math.Max(info, buttonsHeight) : info + buttonsHeight;
                if (footerRow.Height != minimum) footerRow.Height = minimum;
                }
                finally { reserving = false; }
            };
            footerStack.Layout += reserveFooter;
            footer.Layout += reserveFooter;
            Root.Controls.Add(workspace, 0, 1); SetTheme(Colors.Dark, false); UpdateSource();
            ClientSizeChanged += delegate { UpdateBannerHeight(); };
            VisibleChanged += delegate { timer.Enabled = Visible && monitor.Checked && !preview && !installing && !checking; };
            timer.Tick += async delegate { if (!installing && !checking && Visible) await RefreshAsync(false); };
            Shown += async delegate
            {
                UpdateBannerHeight();
                if (preview) { FillPreview(); return; }
                if (!String.IsNullOrEmpty(sourceError)) WriteLibraryLog("Сохранённый каталог не удалось прочитать. Проверяем доступные компоненты.", sourceError);
                await RefreshAsync(true); if (!IsDisposed && !Disposing) timer.Enabled = Visible && monitor.Checked;
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (installing)
                {
                    e.Cancel = true;
                    if (closeAfterCancel && e.CloseReason != CloseReason.WindowsShutDown && e.CloseReason != CloseReason.TaskManagerClosing) return;
                    if (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing)
                    { RequestCancellation(true); e.Cancel = false; return; }
                    if (ModuleNavigation.ExitConfirmed || cancelRequested || ConfirmCancel(true)) RequestCancellation(true); else MenuRequested = false;
                }
                else timer.Stop();
            };
        }

        private void UpdateBannerHeight()
        {
            if (!IsHandleCreated || statusLayout == null || WindowState == FormWindowState.Minimized) return;
            float scale;
            using (var graphics = CreateGraphics())
            {
                scale = graphics.DpiY / 96F;
                MeasureTableColumns(graphics);
            }
            float logicalHeight = ClientSize.Height / scale;
            bool compact = logicalHeight < 770;
            bool shortTable = logicalHeight <= 640;
            Func<int, int> px = value => (int)Math.Round(value * scale);
            int themeWidth = compact ? px(96) : 0;
            if (statusLayout.ColumnStyles[1].Width != themeWidth) statusLayout.ColumnStyles[1].Width = themeWidth;
            SetResponsiveBanner(statusLayout, compact, scale);
            int headerHeight = px(shortTable ? 28 : compact ? 44 : 56);
            if (grid.ColumnHeadersHeight != headerHeight) grid.ColumnHeadersHeight = headerHeight;

            var wrap = shortTable ? DataGridViewTriState.False : DataGridViewTriState.True;
            if (grid.DefaultCellStyle.WrapMode != wrap) grid.DefaultCellStyle.WrapMode = wrap;
            Root.Padding = new Padding(px(26), px(shortTable ? 8 : 12), px(26), px(shortTable ? 8 : 12));
            tableCard.Padding = new Padding(px(12), px(shortTable ? 6 : 10), px(12), px(shortTable ? 6 : 12));
            tableCard.Margin = new Padding(0, 0, 0, px(shortTable ? 6 : 12));
            actions.Margin = new Padding(0, 0, 0, px(10));
            int activityHeight = px(shortTable ? 20 : 32);
            if (footerActivityRow.Height != activityHeight) footerActivityRow.Height = activityHeight;
            activity.Margin = new Padding(0, 0, activity.Margin.Right, shortTable ? 0 : ModuleNavigation.ActionGap);

            if (transfer.InlineDetails != compact)
            {
                transfer.InlineDetails = compact;
                transfer.Invalidate();
            }
            activity.Parent.PerformLayout();
        }
        private void MeasureTableColumns(Graphics graphics)
        {
            int dpi = (int)Math.Round(graphics.DpiX);
            float fontHeight = grid.Font.GetHeight(graphics);
            if (dpi == measuredGridDpi && Math.Abs(fontHeight - measuredGridFontHeight) < .01F) return;
            measuredGridDpi = dpi;
            measuredGridFontHeight = fontHeight;
            int inset = grid.DefaultCellStyle.Padding.Horizontal + (int)Math.Ceiling(8 * dpi / 96F);
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int stateWidth = TextRenderer.MeasureText(graphics, "Установлено", grid.Font, Size.Empty, flags).Width + inset;
            for (int i = 1; i < grid.Columns.Count; i++)
            {
                var column = grid.Columns[i];
                int width = TextRenderer.MeasureText(graphics, column.HeaderText, headerFont, Size.Empty, flags).Width + inset;
                if (i == 3 || i == 5) width = Math.Max(width, stateWidth);
                int minimum = i == 1 ? 140 : (i == 4 ? 116 : 70);
                column.MinimumWidth = Math.Max(minimum, width);
            }
        }

        string IModuleOperation.ActiveOperation { get { return installing ? "Системные библиотеки: операция с компонентами" : null; } }
        private bool ConfirmCancel(bool closing)
        {
            return (confirmCancellation == null ? BrandMessageBox.Show(this, (closing ? (MenuRequested ? "Отменить операцию и вернуться в меню?\r\n\r\n" : "Отменить операцию и закрыть окно?\r\n\r\n") : "") + CancelWarning,
                "Отмена операции", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) : confirmCancellation(closing)) == DialogResult.Yes;
        }
        internal void RequestCancellation(bool closing)
        {
            closeAfterCancel |= closing; cancelRequested = stopRequested = true; stop.Enabled = false;
            if (activeSession != null) activeSession.Cancel();
            activity.Text = closing ? (MenuRequested ? "Отменяем операцию и возвращаемся в меню…" : "Отменяем операцию и закрываем программу…") : "Отменяем текущую операцию…";
            Log("Запрошена отмена: новые пакеты не запускаются; процессы активной установки будут завершены. Полный откат не гарантирован.");
        }
        private void UpdateRestartAvailability()
        {
            string reason=pendingRestart ? "Windows или установщик сообщили о необходимости перезагрузки." : LibraryDetection.RebootPendingReason();
            restart.Enabled=!installing&&!checking;
            restart.AccessibleDescription=reason.Length>0?reason:"Обязательная перезагрузка не запрошена. Можно перезагрузить компьютер вручную.";
            restartHelp.SetToolTip(restart,restart.AccessibleDescription);
        }
        internal void RememberWindowsRestart(bool required)
        {
            pendingRestart |= required;
            UpdateRestartAvailability();
        }
        private async Task OpenWindowsComponents()
        {
            if(installing || checking) return;
            bool wasRunning=timer.Enabled; timer.Stop();
            try
            {
                using (var form = new WindowsFeaturesForm(preview, true))
                {
                    await ModuleNavigation.ShowOwnedAsync(this, form);
                    if (!IsDisposed && !ModuleNavigation.ExitConfirmed)
                    {
                        RememberWindowsRestart(form.RestartRequired);
                        SetTheme(ThemePreference.LoadDark(), false);
                    }
                }
            }
            finally { if(!IsDisposed && !Disposing) { UpdateRestartAvailability(); timer.Enabled=wasRunning && monitor.Checked && !preview; } }
        }
        private void ConfigureGrid()
        {
            grid.Dock = DockStyle.Fill; grid.Margin = Padding.Empty; grid.BackgroundColor = Colors.Surface; grid.BorderStyle = BorderStyle.None;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = grid.AllowUserToResizeColumns = grid.AllowUserToOrderColumns = false;
            grid.RowHeadersVisible = false; grid.MultiSelect = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            grid.EnableHeadersVisualStyles = false; grid.ColumnHeadersHeight = 56; grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersDefaultCellStyle.Font = headerFont; grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.DefaultCellStyle.Padding = new Padding(6, 3, 6, 3); grid.RowTemplate.MinimumHeight = 34;
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True; grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.Single; grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single; grid.ScrollBars = ScrollBars.None;
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Selected", HeaderText = "", ReadOnly = true, Width = 46, MinimumWidth = 46, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
            string[] names = { "Компонент", "Комплект", "В системе", "Разрядность", "Состояние", "Рекомендация" }; int[] weights = { 22, 13, 15, 16, 15, 19 };
            for (int i = 0; i < names.Length; i++) { int index = grid.Columns.Add("c" + i, names[i]); grid.Columns[index].ReadOnly = true; grid.Columns[index].FillWeight = weights[i]; grid.Columns[index].MinimumWidth = i == 0 ? 140 : i == 3 ? 116 : 70; }
            grid.Columns[2].DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.EditMode = DataGridViewEditMode.EditProgrammatically; grid.TouchScrollingEnabled=true;
            TableIcons.Attach(grid, 1, row => TableIcons.Library(row.Tag as LibraryPackage));
            grid.CurrentCellChanged += delegate { if (!binding && grid.Focused && grid.CurrentCell != null && grid.CurrentCell.ColumnIndex > 0) { useFocusedRow = true; UpdateAction(); } };
            grid.CellMouseDown += delegate(object sender, DataGridViewCellMouseEventArgs e)
            { if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.ColumnIndex >= 0) ToggleSelection(e.RowIndex); };
            grid.KeyDown += delegate(object sender, KeyEventArgs e)
            { if (e.KeyCode == Keys.Space && !e.Alt && !e.Control && grid.CurrentRow != null) { ToggleSelection(grid.CurrentRow.Index); e.Handled = e.SuppressKeyPress = true; } };
            grid.CellMouseEnter += delegate(object sender, DataGridViewCellEventArgs e) { grid.Cursor = e.RowIndex >= 0 ? Cursors.Hand : Cursors.Default; };
            grid.CellValueChanged += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (binding || e.RowIndex < 0 || e.ColumnIndex != 0 || e.RowIndex >= grid.Rows.Count) return;
                var package = grid.Rows[e.RowIndex].Tag as LibraryPackage; if (package == null) return;
                explicitSelection = true;
                if (Convert.ToBoolean(grid.Rows[e.RowIndex].Cells[0].Value)) selection.Add(package.Id); else selection.Remove(package.Id); UpdateSummary();
            };
            grid.CellPainting += delegate(object sender, DataGridViewCellPaintingEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex != 0) return;
                e.Paint(e.CellBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground);
                var package = grid.Rows[e.RowIndex].Tag as LibraryPackage;
                LibraryCheck state;
                if (package != null && checks.TryGetValue(package.Id, out state) && state.State != LibraryState.NotApplicable)
                    ChoiceMark.DrawCell(e.Graphics, e.CellBounds, Colors, Convert.ToBoolean(e.Value));
                else
                    ChoiceMark.DrawUnavailable(e.Graphics, e.CellBounds, Colors);
                e.Paint(e.CellBounds, DataGridViewPaintParts.Border);
                e.Handled = true;
            };
        }
        private void ToggleSelection(int rowIndex)
        {
            if (binding || checking || installing || rowIndex < 0 || rowIndex >= grid.Rows.Count) return;
            var row = grid.Rows[rowIndex]; var package = row.Tag as LibraryPackage; LibraryCheck state;
            if (package == null || !checks.TryGetValue(package.Id, out state) || state.State == LibraryState.NotApplicable) return;
            useFocusedRow = false; row.Cells[0].Value = !Convert.ToBoolean(row.Cells[0].Value);
            grid.InvalidateCell(0, rowIndex);
        }
        protected override void OnThemeChanged(){
            transfer.Palette=Colors;transfer.Invalidate();
            if (grid == null) return;
            grid.BackgroundColor = Colors.Surface; grid.GridColor = Colors.Border;
            grid.DefaultCellStyle.BackColor = Colors.Surface; grid.DefaultCellStyle.ForeColor = Colors.Text;
            grid.DefaultCellStyle.SelectionBackColor = Colors.RowSelection; grid.DefaultCellStyle.SelectionForeColor = Colors.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Colors.SurfaceAlt; grid.ColumnHeadersDefaultCellStyle.ForeColor = Colors.Text;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Colors.SurfaceAlt; grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Colors.Text;
            gridScroll.Palette = Colors; gridScroll.BackColor = Colors.Surface;
            foreach (DataGridViewRow row in grid.Rows) StyleLibraryStatus(row);
            if (liveJournal != null) liveJournal.ApplyTheme();
        }
        private void UpdateSource()
        {
            sourceLabel.Text = String.IsNullOrEmpty(source) ? "Папка установщиков не выбрана. Проверка Windows доступна." : "Папка библиотек: " + source;
        }
        private void Log(string text)
        {
            WriteLibraryLog(text, null);
        }

        private void WriteLibraryLog(string text, string details)
        {
            ApplicationJournal.Event("Менеджер библиотек", "libraries.log", text, details);
            if (IsDisposed) return; text = OperationMessage.FinishSentence(text); journal.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + Environment.NewLine); journal.SelectionStart = journal.TextLength; journal.ScrollToCaret();
            if (journal.TextLength > 150000) journal.Text = journal.Text.Substring(journal.TextLength - 100000);
            if (operationJournal != null)
            {
                try { operationJournal.Append(text); journalWriteFailed = false; }
                catch (Exception ex)
                {
                    if (!journalWriteFailed)
                    {
                        ApplicationJournal.Failure("Менеджер библиотек", "libraries.journal.write", ex);
                        journal.AppendText("Не удалось записать журнал на диск. Записи остались в окне. При завершении повторим сохранение." + Environment.NewLine);
                    }
                    journalWriteFailed = true;
                }
            }
        }
        private static string InstallerOutcome(LibraryInstallResult result)
        {
            switch (result.ExitCode)
            {
                case 0: return "Установщик завершил работу.";
                case 3010: case 1641: return "Для завершения изменений требуется перезагрузка.";
                case 1602: case 1223: return "Пользователь отменил операцию.";
                case 1618: return "В Windows уже выполняется другая установка. Дождись её завершения.";
                case 5: return "Windows отказала в доступе. Проверь права на установку.";
                case 1612: return "Windows не нашла исходные файлы установщика.";
                case 1638: return "Windows обнаружила другую версию компонента.";
                default: return "Установщик сообщил об ошибке. Подробности доступны в техническом журнале.";
            }
        }

        private void LogInstallerResult(string package, LibraryOperation step, LibraryInstallResult result)
        {
            string details = "operation=" + step + " | exit=" + result.ExitCode +
                " | hex=0x" + result.ExitCode.ToString("X8") + " | Windows=" + new Win32Exception(result.ExitCode).Message +
                " | state=" + result.State + " | installer=" + result.Message + " | log=" + result.LogPath;
            WriteLibraryLog(package + ". " + InstallerOutcome(result), details);
        }

        private void SelectMissing()
        {
            useFocusedRow = false; explicitSelection = false; selection.Clear(); foreach (LibraryCheck check in VisibleChecks) if (check.Package.Recommended && LibraryVersions.NeedsInstall(check)) selection.Add(check.Package.Id);
        }
        private void ToggleAll()
        {
            if (binding || checking || installing) return;
            var available = VisibleChecks.Where(c => c.State != LibraryState.NotApplicable).ToList();
            bool clear = available.Count > 0 && available.All(c => selection.Contains(c.Package.Id));
            useFocusedRow = false; explicitSelection = true; selection.Clear();
            if (!clear) foreach (var check in available) selection.Add(check.Package.Id);
            RenderRows();
        }
        private List<LibraryCheck> ActionTargets()
        {
            var marked = VisibleChecks.Where(c => selection.Contains(c.Package.Id)).ToList();
            if ((!explicitSelection || marked.Count == 0) && useFocusedRow && grid.CurrentRow != null)
            {
                var package = grid.CurrentRow.Tag as LibraryPackage; LibraryCheck check;
                if (package != null && checks.TryGetValue(package.Id, out check)) return new List<LibraryCheck> { check };
            }
            return marked;
        }
        private void UpdateAction()
        {
            if (install == null) return;
            install.Text = LibraryVersions.BatchCaption(ActionTargets());
            var available = VisibleChecks.Where(c => c.State != LibraryState.NotApplicable).ToList();
            selectAll.Text = available.Count > 0 && available.All(c => selection.Contains(c.Package.Id)) ? "Снять выбор" : "Выбрать всё";
            selectAll.Enabled = !checking && !installing && available.Count > 0;
            install.AccessibleDescription = useFocusedRow && (!explicitSelection || !available.Any(c => selection.Contains(c.Package.Id)))
                ? "Действие для выделенной строки" : "Действие для отмеченных компонентов";
        }
        private void UpdateSummary()
        {
            int updates = checks.Values.Count(c => c.Relation == LibraryRelation.Older);
            int unknown = checks.Values.Count(c => c.State == LibraryState.Unknown);
            string counts = "Выбрано: " + selection.Count + " из " + checks.Count
                + ". Установлено: " + checks.Values.Count(c => c.State == LibraryState.Installed)
                + ". Не найдено: " + checks.Values.Count(c => c.State == LibraryState.Missing && c.Relation != LibraryRelation.Older) + ".";
            if (updates > 0) counts += " Нужно обновить: " + updates + ".";
            if (unknown > 0) counts += " Нужна проверка: " + unknown + ".";
            summary.Text = counts;
            UpdateAction();
        }
        private void RenderRows()
        {
            string active = grid.CurrentRow == null || grid.CurrentRow.Tag == null ? null : ((LibraryPackage)grid.CurrentRow.Tag).Id;
            int scroll = grid.FirstDisplayedScrollingRowIndex; binding = true;
            try
            {
                using (grid.BatchUpdate())
                {
                    grid.Rows.Clear();
                    foreach (LibraryCheck check in LibraryPresentation.Sort(VisibleChecks))
                    {
                        LibraryPackage package = check.Package;
                        string detail = (package.Preview ? "Предварительная версия. " : "") + (package.Interactive ? "С собственным окном установки. " : "") + check.Detail;
                        int index = grid.Rows.Add(selection.Contains(package.Id), package.Name, LibraryVersions.Required(package), LibraryPresentation.SystemVersion(check), package.Architecture == "both" ? "x86 / x64" : package.Architecture, check.Caption, LibraryVersions.Advice(check));
                        foreach (DataGridViewCell cell in grid.Rows[index].Cells)
                        {
                            string value = cell.Value as string;
                            cell.ToolTipText = String.IsNullOrEmpty(value) ? detail : value + Environment.NewLine + detail;
                        }
                        grid.Rows[index].Tag = package; grid.Rows[index].Cells[0].ReadOnly = true;
                        StyleLibraryStatus(grid.Rows[index]);
                        if (package.Id == active) grid.CurrentCell = grid.Rows[index].Cells[1];
                    }
                    if (scroll >= 0 && scroll < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = scroll;
                }
            }
            finally { binding = false; } UpdateSummary();
        }
        private void StyleLibraryStatus(DataGridViewRow row)
        {
            var package = row.Tag as LibraryPackage;
            LibraryCheck check;
            if (package == null || !checks.TryGetValue(package.Id, out check)) return;
            row.DefaultCellStyle.ForeColor = check.State == LibraryState.NotApplicable ? Colors.Muted : Color.Empty;
            TableRowStatus.Apply(row, 5, Colors, check.State == LibraryState.Installed
                ? (check.Relation == LibraryRelation.Newer ? RowStatusTone.Newer : RowStatusTone.Ready) :
                check.State == LibraryState.Missing || check.State == LibraryState.NotApplicable ? RowStatusTone.Unavailable : RowStatusTone.Neutral);
        }
        private async Task OpenDotNetUpdates()
        {
            if (dotNetUpdates != null)
            {
                if (dotNetUpdates.WindowState == FormWindowState.Minimized) dotNetUpdates.WindowState = FormWindowState.Normal;
                dotNetUpdates.Activate();
                return;
            }

            bool parallel = installing || checking;
            string downloadRoot = source;
            if (!parallel) timer.Stop();
            try
            {
                using (var dialog = new DotNetUpdatesForm(() =>
                {
                    if (Directory.Exists(downloadRoot)) return downloadRoot;
                    using (var picker = new FolderBrowserDialog
                    {
                        SelectedPath = BundleFolders.PickerStart(downloadRoot), ShowNewFolderButton = false,
                        Description = "Выбери папку комплекта Менеджер автоматизации Барс или папку _libraries"
                    })
                    {
                        if (ScopedDialogs.Show(dotNetUpdates, picker) != DialogResult.OK) return null;
                        downloadRoot = LibrarySource.NormalizeRoot(picker.SelectedPath);
                        return downloadRoot;
                    }
                }, downloadRoot, preservePreviousInstaller: parallel, waitForLibraryPlan: WaitForLibraryPlan))
                {
                    dotNetUpdates = dialog;
                    dialog.DownloadsSaved += async delegate
                    {
                        pendingDotNetSource = downloadRoot;
                        await RefreshPendingDotNetAsync();
                    };
                    await ModuleNavigation.ShowOwnedAsync(this, dialog, lockOwner: !parallel);
                }
            }
            finally
            {
                dotNetUpdates = null;
                if (!IsDisposed && !Disposing)
                    timer.Enabled = Visible && monitor.Checked && !preview && !installing && !checking;
            }
        }

        private void WaitForLibraryPlan(System.Threading.CancellationToken token)
        {
            var planning = System.Threading.Volatile.Read(ref libraryPlanReady);
            if (planning != null) planning.Task.Wait(token);
        }

        internal async Task RefreshPendingDotNetAsync()
        {
            if (String.IsNullOrEmpty(pendingDotNetSource) || installing || checking ||
                IsDisposed || Disposing || ModuleNavigation.ExitConfirmed) return;
            string downloadedTo = pendingDotNetSource;
            pendingDotNetSource = null;
            if (preview || !Directory.Exists(downloadedTo)) return;
            await CleanupDeferredInstallersAsync();
            if (!Directory.Exists(source))
            {
                source = downloadedTo;
                UpdateSource();
            }
            if (String.Equals(Path.GetFullPath(downloadedTo).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                await RefreshAsync(true);
        }

        internal async Task RefreshAsync(bool refreshSource)
        {
            if (checking || installing || IsDisposed) return;
            bool showProgress=refreshSource&&!firstScan;if(showProgress)transfer.BeginOperation("Проверяем компоненты…",true,LibraryCatalog.All().Count());checking = true;
            var waiting = new DelayedOperationFeedback(() =>
            {
                if (IsDisposed) return;
                windowsComponents.Enabled = refresh.Enabled = install.Enabled = restart.Enabled = false;
                activity.Text = "Проверяем систему…";
            });
            try
            {
                if (!preview) await CleanupDeferredInstallersAsync();
                if (refreshSource && !String.IsNullOrEmpty(source) && Directory.Exists(source))
                {
                    try { using (PerformanceTrace.Begin("libraries.source")) await ReadSourceAsync(); }
                    catch (Exception ex) { WriteLibraryLog("Не удалось обновить источник. Проверяем систему по сохранённому каталогу.", ex.ToString()); }
                }
                List<LibraryCheck> found = await Task.Run(() => PerformanceTrace.Measure("libraries.scan.worker", () => LibraryDetection.Scan((done,total,name)=>{if(showProgress){transfer.SetWork(total);transfer.OperationReporter("Проверен компонент: "+name);transfer.CompleteStep();}})));
                if (IsDisposed || Disposing) return;
                checks.Clear(); foreach (LibraryCheck check in found) checks[check.Package.Id] = check;
                if (firstScan) {
                    SelectMissing(); firstScan = false;
                    if (!preview) try { var saved = PausedLibraryQueue.Load(); if (saved.Count > 0) { selection.Clear(); foreach (var id in saved) if (checks.ContainsKey(id) && checks[id].State != LibraryState.NotApplicable) selection.Add(id); Log("Восстановлен выбор приостановленной очереди. Проверь состояния и выбери действие заново; автоматически ничего не запускается."); } } catch (Exception ex) { WriteLibraryLog("Не удалось восстановить выбор компонентов.", ex.ToString()); }
                }
                waiting.Dispose();
                RenderRows(); Log("Проверка завершена. Подходящих компонентов: " + checks.Values.Count(c => c.State == LibraryState.Installed) + " из " + checks.Count + "; нужно обновить: " + checks.Values.Count(c => c.Relation == LibraryRelation.Older) + "; нужна проверка: " + checks.Values.Count(c => c.State == LibraryState.Unknown) + ".");
                activity.Text = "Проверка работает без папки установщиков.";if(showProgress)transfer.FinishOperation("Проверка компонентов завершена.",success:true);
            }
            catch (Exception ex) { if(showProgress)transfer.FinishOperation("Проверка не завершена",failed:true);WriteLibraryLog("Не удалось завершить проверку компонентов.", ex.ToString()); activity.Text = "Не удалось завершить проверку."; }
            finally
            {
                waiting.Dispose();
                checking = false;
                if (!IsDisposed)
                {
                    windowsComponents.Enabled = !installing; refresh.Enabled = install.Enabled = true;
                    UpdateRestartAvailability(); UpdateAction();
                }
            }
            await RefreshPendingDotNetAsync();
        }
        private async Task CleanupDeferredInstallersAsync()
        {
            var messages = new List<string>();
            await Task.Run(() => InstallerRetention.DrainDotNet(messages.Add));
            foreach (string message in messages)
            {
                int separator = message.IndexOf(": ", StringComparison.Ordinal);
                WriteLibraryLog(separator < 0 ? message : message.Substring(0, separator), message);
            }
        }
        private async Task ReadSourceAsync()
        {
            string external = Path.Combine(source, "libraries.catalog.xml");
            if (File.Exists(external)) LibraryCatalog.Merge(LibraryCatalog.ReadFile(external));
            var warnings = new List<string>();
            List<LibraryPackage> packages = await Task.Run(() => LibraryDiscovery.Scan(source, SafeActivity,
                () => installing && cancelRequested, warnings.Add));
            if (IsDisposed || Disposing) return;
            if (warnings.Count != 0) WriteLibraryLog("При чтении каталога получены предупреждения (" + warnings.Count + "). Подробности по файлам есть в техническом журнале.", String.Join(" | ", warnings));
            LibraryCatalog.MergeDiscovered(packages);
            try { LibraryCatalog.Save(LibraryCatalog.CachePath); } catch (Exception ex) { WriteLibraryLog("Каталог доступен до закрытия программы. Сохранить его на диск не удалось.", ex.ToString()); }
            Log("Каталог обновлён из метаданных: " + packages.Count + " пакетов. Для изменения версий пересборка не нужна.");
        }
        private void SafeActivity(string text)
        {
            if (!installing || IsDisposed || !IsHandleCreated) return;
            transfer.OperationReporter(text);
            try { BeginInvoke((MethodInvoker)delegate { if (!IsDisposed && installing) activity.Text = text; }); } catch (InvalidOperationException) { }
        }
        private async Task InstallAsync()
        {
            if (checking || installing || preview) return;
            grid.EndEdit();
            List<LibraryCheck> targets = ActionTargets();
            if (targets.Count == 0) { activity.Text = "Выбери строку или отметь компоненты в первом столбце"; return; }
            if (targets.All(c => c.State == LibraryState.NotApplicable))
            { await RefreshAsync(false); return; }
            LibraryOperation operation = targets.Any(c => c.Relation == LibraryRelation.Older) ? LibraryOperation.Update : LibraryOperation.Install;
            if (targets.Any(LibraryVersions.OpensActionDialog))
            {
                using (var dialog = new LibraryActionDialog(Colors, Icon, targets))
                {
                    if (await ModuleNavigation.ShowOwnedAsync(this, dialog) != DialogResult.OK) return;
                    if (dialog.CheckAgain) { await RefreshAsync(false); return; }
                    operation = dialog.Operation;
                }
                if (operation == LibraryOperation.Reinstall && targets.Any(c => c.Relation == LibraryRelation.Newer || c.HasNewerParts))
                { activity.Text = "Обнови файлы установщиков: переустановка более старой версией заблокирована"; return; }
            }
            var targetIds = new HashSet<string>(targets.Select(c => c.Package.Id));
            // A library root is also required for removal journals.
            {
            if (String.IsNullOrEmpty(source) || !Directory.Exists(source)) source = LibrarySource.AutoDetect(BundleFolders.ExecutableDirectory);
            if (String.IsNullOrEmpty(source) || !Directory.Exists(source))
            {
                using (var dialog = new FolderBrowserDialog { Description = "Выбери папку комплекта Менеджер автоматизации Барс или папку _libraries", ShowNewFolderButton = false, SelectedPath = BundleFolders.PickerStart(source) })
                { if (ScopedDialogs.Show(this, dialog) != DialogResult.OK) return;
                    try { source = LibrarySource.NormalizeRoot(dialog.SelectedPath); }
                    catch (Exception ex) { WriteLibraryLog("Не удалось открыть выбранную папку.", ex.ToString()); return; } }
            }
            }
            UpdateSource(); transfer.BeginOperation("Подготавливаем выбранные компоненты…"); bool queueComplete=false;
            libraryPlanReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            installing = true; windowsComponents.Enabled = false; stopRequested = cancelRequested = closeAfterCancel = false; timer.Stop(); install.Enabled = refresh.Enabled = selectAll.Enabled = restart.Enabled = false; stop.Enabled = true;
            string archiveStage = null;
            bool attemptedInstall = false;
            var preparedArchives = new Dictionary<string, LibraryPackage>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in grid.Rows) row.Cells[0].ReadOnly = true;
            try
            {
                try
                {
                    string reports = ApplicationJournal.InstallerFolder("LibraryReports"); Directory.CreateDirectory(reports);
                    operationJournal = new LibraryJournal(source, operation, targets.Select(c => c.Package.Name).ToArray());
                    journalWriteFailed = false;
                    WriteLibraryLog("Начата запись журнала операции.", operationJournal.FilePath);
                    foreach (LibraryCheck target in targets) Log(target.Package.Name + ": до начала — " + target.Caption + "; версия в системе: " + (String.IsNullOrEmpty(target.ActualVersion) ? "не обнаружена" : target.ActualVersion) + "; версия в комплекте: " + LibraryVersions.Required(target.Package) + ".");
                    Log("Подготавливаем выбранные компоненты. Они будут обработаны по очереди, один за другим. При отмене уже выполненные изменения могут сохраниться.");
                    if (operation != LibraryOperation.Remove) await ReadSourceAsync();
                    Directory.CreateDirectory(ApplicationStorage.DirectoryPath); if (operation != LibraryOperation.Remove) File.WriteAllText(ApplicationStorage.FilePath("library-source.txt"), source, Encoding.UTF8);
                    List<LibraryPackage> chosen = targetIds.Select(LibraryCatalog.Find).Where(p => p != null).ToList();
                    List<LibraryPackage> plan = operation == LibraryOperation.Remove ? chosen.Where(p => p.Kind != LibraryKind.Composite).OrderByDescending(p => p.Order).ToList() : LibraryPlan.Expand(chosen);
                    libraryPlanReady.TrySetResult(true);
                    foreach (LibraryPackage dependency in plan.Where(p => !targetIds.Contains(p.Id))) Log("Добавлена зависимость: " + dependency.Name);
                    var needed = new List<LibraryPackage>();
                    var beforeQueue = await Task.Run(() => LibraryDetection.CheckSelected(plan, () => cancelRequested));
                    foreach (LibraryCheck state in beforeQueue)
                    {
                        if (stopRequested) break;
                        LibraryPackage package = state.Package;
                        checks[package.Id] = state;
                        bool required = operation != LibraryOperation.Remove && LibraryPlan.RequiredFirst(package);
                        if (operation == LibraryOperation.Remove && !LibraryVersions.CanRemove(state)) { WriteLibraryLog(package.Name + ": подходящий компонент для удаления не найден.", state.Detail); continue; }
                        if (state.State == LibraryState.Installed && (operation == LibraryOperation.Install || operation == LibraryOperation.Update || state.Relation == LibraryRelation.Newer || !targetIds.Contains(package.Id))) { WriteLibraryLog(package.Name + ": подходящая или более новая версия уже установлена.", state.Detail); continue; }
                        if (state.State == LibraryState.NotApplicable || required && state.State == LibraryState.Unknown)
                            throw new InvalidOperationException((required ? "Обязательный компонент «" : "Компонент «") +
                                package.Name + "». " + state.Detail);
                        if (state.State == LibraryState.Unknown && (operation == LibraryOperation.Install || operation == LibraryOperation.Update ||
                            operation == LibraryOperation.Reinstall && !LibraryVersions.CanRemove(state)))
                        {
                            WriteLibraryLog(package.Name + ": пропущено до подтверждения состояния.", state.Detail);
                            continue;
                        }
                        if (operation == LibraryOperation.Reinstall && (state.Relation == LibraryRelation.Newer || state.HasNewerParts))
                            throw new InvalidOperationException(package.Name + ": переустановка старым комплектом заблокирована");
                        if (operation != LibraryOperation.Remove && (package.Kind == LibraryKind.VcBundle || package.Kind == LibraryKind.VcLegacy))
                        {
                            try { await Task.Run(() => LibraryVcProfiles.ValidateNoDowngrade(package, LibraryMaintenance.Inventory())); }
                            catch (InvalidOperationException error)
                            { throw new InvalidOperationException("Обязательный компонент «" + package.Name + "». " + error.Message, error); }
                        }
                        needed.Add(package);
                    }
                    if (!stopRequested && operation != LibraryOperation.Remove)
                        await Task.Run(() => needed.ForEach(LibraryDevExpress.VerifyPrerequisite));
                    if (operation != LibraryOperation.Remove && needed.Any(package => VcArchivePackage.Matches(package.RelativePath)))
                    {
                        archiveStage = Path.Combine(Path.GetTempPath(), "bars-vc-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(archiveStage);
                    }
                    foreach (LibraryPackage package in needed)
                    {
                        if (stopRequested) break;
                        if (operation == LibraryOperation.Remove || operation == LibraryOperation.Reinstall && LibraryVersions.CanRemove(checks[package.Id]))
                        {
                            SafeActivity("Проверяем деинсталлятор: " + package.Name + "…");
                            await Task.Run(() =>
                            {
                                if (LibraryDevExpress.Check(package) != null || LibraryDevExpress.CanRemoveWithoutInstaller(package)) return;
                                LibraryMaintenance.PrepareRemoval(package, LibraryMaintenance.Resolve(package), operation, Path.Combine(reports, "preflight.log"));
                            });
                        }
                        if (operation != LibraryOperation.Remove)
                        {
                            SafeActivity("Проверяем файл: " + package.Name + "…");
                            try
                            {
                                if (VcArchivePackage.Matches(package.RelativePath))
                                {
                                    SafeActivity("Распаковываем Visual C++ и проверяем установщик…");
                                    preparedArchives[package.Id] = await Task.Run(() => VcArchivePackage.Prepare(
                                        LibrarySource.PackagePath(source, package), archiveStage, package, VcArchivePackage.Password, () => cancelRequested));
                                }
                                else await Task.Run(() => LibrarySource.VerifyFile(LibrarySource.PackagePath(source, package), package, () => cancelRequested));
                            }
                            catch (Exception error)
                            {
                                if (error is OperationCanceledException) throw;
                                throw new InvalidOperationException((LibraryPlan.RequiredFirst(package) ? "Обязательный компонент «" : "Компонент «") +
                                    package.Name + "». Не удалось подготовить установщик. " + error.Message, error);
                            }
                        }
                    }
                    if (stopRequested || needed.Count == 0) { transfer.FinishOperation(needed.Count==0?"Для выбранных компонентов нет действий.":"Очередь остановлена до запуска установщиков.");Log(needed.Count == 0 ? "Для выбранных компонентов нет действий в этой очереди." : "Очередь остановлена до запуска установщиков"); return; }
                    transfer.SetWork(needed.Count);PausedLibraryQueue.Save(new string[0], operation);
                    using (LibrarySession session = await Task.Run(() => LibrarySession.Start(() => cancelRequested)))
                    {
                        activeSession = session; if (cancelRequested) session.Cancel();
                        bool foundationVerified = false;
                        for (int i = 0; i < needed.Count && !stopRequested; i++)
                        {
                            LibraryPackage package = needed[i]; string prefix = "[" + (i + 1) + "/" + needed.Count + "] " + package.Name;
                            LibraryOperation step = operation == LibraryOperation.Reinstall && !targetIds.Contains(package.Id) ? LibraryOperation.Install : operation;
                            if ((step == LibraryOperation.Install || step == LibraryOperation.Update) && checks[package.Id].Relation == LibraryRelation.Older) step = LibraryOperation.Update;
                            Log(prefix + (step == LibraryOperation.Remove ? ": удаление…" : step == LibraryOperation.Reinstall ? ": переустановка…" : step == LibraryOperation.Update ? ": обновление…" : ": установка…"));
                            var progress=transfer.OperationReporter;
                            LibraryPackage executable;
                            bool fromArchive = preparedArchives.TryGetValue(package.Id, out executable);
                            LibraryInstallResult result;
                            try
                            {
                                using (await WindowsOperationQueue.EnterAsync(() => SafeActivity(WindowsOperationQueue.WaitingMessage),
                                    () => cancelRequested, owner: package.Name))
                                {
                                    if (step != LibraryOperation.Remove)
                                    {
                                        var dependencies = LibraryPlan.VerifyBefore(package, plan, foundationVerified);
                                        if (dependencies.Length != 0)
                                        {
                                            var current = await Task.Run(() => LibraryDetection.CheckSelected(dependencies, () => cancelRequested));
                                            foreach (var confirmed in current) checks[confirmed.Package.Id] = confirmed;
                                            var blocked = current.FirstOrDefault(item => item.State != LibraryState.Installed);
                                            if (blocked != null)
                                                throw new InvalidOperationException("Перед запуском не подтверждён компонент «" + blocked.Package.Name + "». " + blocked.Detail);
                                        }
                                        if (!LibraryPlan.RequiredFirst(package)) foundationVerified = true;
                                    }
                                    if (stopRequested) break;
                                    attemptedInstall = true;
                                    result = await Task.Run(() => session.Execute(fromArchive ? executable : package,
                                        fromArchive ? archiveStage : source, step, text => progress(prefix + ": " + text)));
                                }
                            }
                            catch (Exception error)
                            {
                                if (error is OperationCanceledException || error is Win32Exception) throw;
                                throw new InvalidOperationException((LibraryPlan.RequiredFirst(package) ? "Обязательный компонент «" : "Компонент «") +
                                    package.Name + "». " + error.Message, error);
                            }
                            LogInstallerResult(prefix, step, result);
                            if (closeAfterCancel && cancelRequested) break;
                            LibraryCheck observed = await Task.Run(() => LibraryDetection.Check(package));
                            checks[package.Id] = observed;
                            RenderRows();
                            Log(prefix + ": после проверки — " + observed.Caption + "; версия в системе: " +
                                (String.IsNullOrEmpty(observed.ActualVersion) ? "не обнаружена" : observed.ActualVersion) + ". " + LibraryVersions.Advice(observed));
                            if (result.Reboot) {
                                transfer.FinishOperation("Нужна перезагрузка. Остаток очереди сохранён.");
                                rebootRequired = pendingRestart = true;
                                PausedLibraryQueue.Save(needed.Skip(i).Select(p => p.Id), operation);
                                Log("Пакет «" + package.Name + "» запросил перезагрузку" +
                                    ". Выбор оставшихся компонентов сохранён. После перезагрузки проверь состояние и подтверди продолжение.");
                                break;
                            }
                            string failure = LibraryPlan.QueueFailure(package, step, result, observed);
                            if (failure != null)
                            {
                                transfer.FinishOperation("Очередь остановлена на пакете «" + package.Name + "».", failed:true);
                                WriteLibraryLog("Очередь остановлена на компоненте «" + package.Name + "». " + (LibraryPlan.Success(result.ExitCode) ? "Повторная проверка не подтвердила ожидаемое состояние." : InstallerOutcome(result)), failure);
                                break;
                            }
                            transfer.CompleteStep();if(i==needed.Count-1)queueComplete=true;
                        }
                    }
                }
                catch (OperationCanceledException) { transfer.FinishOperation("Операция отменена. Проверь состояние компонентов.",cancelled:true);Log("Операция отменена. Запусти проверку системы перед повторной установкой."); }
                catch (Win32Exception ex) { transfer.FinishOperation(ex.NativeErrorCode==1223?"Запрос прав администратора отменён":"Ошибка установки: "+ex.Message,failed:ex.NativeErrorCode!=1223,cancelled:ex.NativeErrorCode==1223);WriteLibraryLog(ex.NativeErrorCode == 1223 ? "Запрос прав администратора отменён. Новые пакеты не запускались." : "Windows не смогла выполнить установку. Подробности в техническом журнале.", "Win32=" + ex.NativeErrorCode + " | " + ex); }
                catch (Exception ex)
                {
                    transfer.FinishOperation("Очередь остановлена. Подробности в журнале.", failed:true);
                    WriteLibraryLog("Очередь остановлена. Выполни повторную проверку компонента. Причина ошибки записана в технических деталях.", ex.ToString());
                }
                if (attemptedInstall && !closeAfterCancel && !IsDisposed)
                {
                    try
                    {
                        var updated = await Task.Run(() => LibraryDetection.CheckSelected(LibraryCatalog.All().ToArray(), () => closeAfterCancel));
                        if (!closeAfterCancel && !IsDisposed)
                        {
                            checks.Clear();
                            foreach (var check in updated) checks[check.Package.Id] = check;
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error)
                    {
                        WriteLibraryLog("Не удалось обновить весь список после очереди. Результаты отдельных проверок сохранены.", error.ToString());
                    }
                }
            }
            finally
            {
                if (archiveStage != null)
                    PackageZipExtraction.CleanupFolder(archiveStage, "Не удалось удалить временную папку Visual C++: ", item => WriteLibraryLog("Временные файлы Visual C++ не удалось удалить.", item.Stage));
                if (!String.IsNullOrWhiteSpace(source))
                    BundleSession.CleanIdle(BundleFolders.BundleRoot(source), detail => WriteLibraryLog("Сведения об очистке временных загрузок записаны.", detail));
                if (operationJournal != null)
                {
                    Log(cancelRequested ? "Работа остановлена по запросу пользователя. Перед повтором нажми «Проверить систему»." : "Обработка очереди завершена. Результат каждого компонента и причины остановки указаны выше.");
                    Log(pendingRestart ? "Windows или установщик сообщили, что нужна перезагрузка. Сохрани работу перед перезагрузкой." : "Установщики не сообщили об обязательной перезагрузке. При необходимости её можно запустить кнопкой «Перезагрузка».");
                    string savedPath = operationJournal.FilePath;
                    try { operationJournal.Save(); journalWriteFailed = false; }
                    catch (Exception ex) { journalWriteFailed = true; if (!IsDisposed) BrandMessageBox.Show(this, "Не удалось сохранить журнал: " + savedPath + "\r\n" + ex.Message + "\r\nЗаписи остаются в окне журнала. Проверь доступность папки и свободное место.", "Журнал не сохранён", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                    operationJournal = null;
                    WriteLibraryLog(journalWriteFailed ? "Журнал не удалось сохранить на диск." : "Журнал операции сохранён.", savedPath);
                }
                if(cancelRequested)transfer.FinishOperation("Операция отменена. Проверь состояние компонентов.",cancelled:true);else if(queueComplete)transfer.FinishOperation("Очередь выполнена. Результаты подтверждены.",success:true);else if(transfer.Snapshot.Active)transfer.FinishOperation("Очередь не завершена — прочитай журнал",failed:true);
                libraryPlanReady.TrySetResult(true);
                System.Threading.Volatile.Write(ref libraryPlanReady, null);
                activeSession = null; installing = false;
                if (!IsDisposed)
                {
                    stop.Enabled = false; refresh.Enabled = install.Enabled = true; timer.Enabled = Visible && monitor.Checked && !closeAfterCancel;
                    activity.Text = cancelRequested ? "Отменено. Проверь состояние компонентов перед повторной установкой." : "Очередь завершена или приостановлена. Подробности в журнале.";
                    RenderRows(); windowsComponents.Enabled = true; UpdateRestartAvailability();
                    if (closeAfterCancel) BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Close(); });
                    else if (!String.IsNullOrEmpty(pendingDotNetSource))
                        BeginInvoke((MethodInvoker)(async () => await RefreshPendingDotNetAsync()));
                }
            }
            if (rebootRequired && !closeAfterCancel && !cancelRequested && !IsDisposed) { rebootRequired = false; await RestartOffer.Show(this); }
        }
        private void OpenJournal(Form owner)
        {
            try
            {
                string folder = LibraryJournal.Folder(); Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch (Exception ex) { WriteLibraryLog("Не удалось открыть папку журналов.", ex.ToString()); }
        }
        private void FillPreview()
        {
            checks.Clear(); int index = 0;
            foreach (LibraryPackage package in LibraryCatalog.All())
            {
                LibraryState state = index++ % 3 == 0 ? LibraryState.Installed : package.Interactive ? LibraryState.Unknown : LibraryState.Missing;
                checks[package.Id] = new LibraryCheck { Package = package, State = state, Relation = state == LibraryState.Installed ? LibraryRelation.Equal : LibraryRelation.Missing, HasProduct = state == LibraryState.Installed, ActualVersion = state == LibraryState.Installed ? LibraryVersions.Required(package) : "", Detail = state == LibraryState.Installed ? "Версия и разрядность подтверждены" : "Папка не нужна для проверки; выбери компонент для установки" };
            }
            SelectMissing(); RenderRows(); UpdateRestartAvailability(); activity.Text = "Проверка системы доступна без установщиков."; Log("Проверка завершена. Путь к библиотекам запросим при начале установки.");
        }
        protected override void Dispose(bool disposing) { if (disposing) { if (installing && activeSession != null) activeSession.Cancel(); timer.Dispose(); restartHelp.Dispose(); } base.Dispose(disposing); if (disposing) headerFont.Dispose(); }
    }
}
