using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace ServiceTool
{
    internal sealed class InitialSystemSettingsForm : UtilityModuleForm
    {
        private const int SettingsButtonHeight = ModuleNavigation.FooterButtonHeight;
        private readonly bool preview;
        private bool kioskBackup, kioskAvailable=true, powerBackup, smartScreenBackup, firewallBackup, folderBackup;
        private int removableCertificates;
        private readonly ServiceGrid grid=new ServiceGrid();
        private readonly LibraryGridScrollBar gridScroll=new LibraryGridScrollBar();
        private readonly JournalTextBox journal=new JournalTextBox { FollowUpdates = true };
        private readonly BrandButton refresh,applyButton,standardButton,wallpaper,applyAll,rollbackAll,wifi,sqlBackup,cancelOperation,sberbank;
        private readonly Func<string, Task<LibraryInstallResult>> querySettings;
        private Task settingsCheck = Task.CompletedTask;
        private TaskCompletionSource<bool> stopStartupWait;
        private bool wallpaperOpen, adminRestartPending, adminRowChosen;
        private readonly AdminSetupGuide adminGuide;
        private readonly SessionState settingsSession;
        private bool hasCompletedCheck;
        private AdminGuideAnimation adminGuideAnimation;
        private BrandMessageDialog adminConfirmation;
        private int launcherNavigation;
        private readonly Font headerFont=new Font("Segoe UI",10.5F,FontStyle.Bold);
        private static readonly string[][] Settings={
            new[]{"admin","Администратор — уровня Бог","Разрешает запускать любые приложения, применять различные настройки в системе с полными правами без запроса подтверждения. Требуется обязательная перезагрузка перед применением других настроек."},
            new[]{"smartscreen","SmartScreen при открытии программ","Отключает встроенную защиту от фишинга и вредоносных файлов для приложений и снимает предупреждение об открытии исполняемых файлов, скачанных из интернета, для текущего пользователя."},
            new[]{"firewall","Брандмауэр Windows","Включает или отключает встроенный межсетевой экран Windows для доменных, частных и общедоступных сетей."},
            new[]{"power","Изменение настроек производительности","При питании от сети повышает производительность работы процессора, отключает автоматический уход в сон и гасит экран после двух часов бездействия."},
            new[]{"passwords","Политика паролей Windows","Снимает требования к длине, сложности и сроку действия локальных паролей. Особенно актуально для Windows Server."},
            new[]{"desktop","Значок «Этот компьютер»","Показывает или скрывает системный значок «Этот компьютер» на рабочем столе текущего пользователя."},
            new[]{"certificates","Сертификаты Минцифры России","Устанавливает необходимые сертификаты Национального удостоверяющего центра Минцифры России для всего компьютера."},
            new[]{"folders","Полные права на папки DataKrat и Bars","Даёт всем пользователям полный доступ к папкам DataKrat и Bars на локальных дисках, включая вложенные файлы."},
            new[]{"kiosk","Защищённый режим жестов для КСО","Отключает жесты от краёв экрана и центр уведомлений в целях недопущения несанкционированного доступа в систему Windows. Прокрутка внутри программ сохраняется. Актуально для касс самообслуживания."}
        };

        internal sealed class SessionState
        {
            private readonly Func<Task<StartupSettingsSnapshot>> start;
            private Task<StartupSettingsSnapshot> startup;
            internal Task<StartupSettingsSnapshot> Startup
            {
                get { return startup ?? (startup = start == null ? StartupSettingsSnapshot.Start() : start()); }
            }

            private string[] statuses;
            private SystemSettingMatch[] matches;
            private bool kioskBackup, kioskAvailable, powerBackup, smartScreenBackup, firewallBackup, adminRestartPending, folderBackup;
            private int removableCertificates;
            private string activity;
            private TransferProgress progress;

            internal void Save(InitialSystemSettingsForm form)
            {
                var cells = form.grid.Rows.Cast<DataGridViewRow>().Select(row => row.Cells[2]).ToArray();
                statuses = cells.Select(cell => Convert.ToString(cell.Value)).ToArray();
                matches = cells.Select(cell => cell.Tag is SystemSettingMatch
                    ? (SystemSettingMatch)cell.Tag : SystemSettingMatch.Unknown).ToArray();
                kioskBackup = form.kioskBackup;
                kioskAvailable = form.kioskAvailable;
                powerBackup = form.powerBackup;
                smartScreenBackup = form.smartScreenBackup;
                firewallBackup = form.firewallBackup;
                folderBackup = form.folderBackup;
                adminRestartPending = form.adminRestartPending;
                removableCertificates = form.removableCertificates;
                activity = form.Activity.Text;
                progress = form.OperationView.Snapshot;
            }

            internal bool Restore(InitialSystemSettingsForm form)
            {
                if (statuses == null) return false;
                for (int i = 0; i < statuses.Length; i++)
                {
                    var row = form.grid.Rows[i];
                    row.Cells[2].Value = statuses[i];
                    form.SetRowMatch(row, matches[i]);
                }
                form.kioskBackup = kioskBackup;
                form.kioskAvailable = kioskAvailable;
                form.powerBackup = powerBackup;
                form.smartScreenBackup = smartScreenBackup;
                form.firewallBackup = firewallBackup;
                form.folderBackup = folderBackup;
                form.adminRestartPending = adminRestartPending;
                form.removableCertificates = removableCertificates;
                form.Activity.Text = activity;
                form.OperationView.Report(progress);
                form.UpdateButtons();
                return true;
            }

            internal SessionState(Func<Task<StartupSettingsSnapshot>> start) { this.start = start; }
        }

        // Current-user changes are handled separately in the same apply-all action.
        internal static readonly string[] BatchSystemGroups = { "passwords", "firewall", "smartscreen", "folders", "power" };
        internal InitialSystemSettingsForm(bool previewMode=false, Func<string, Task<LibraryInstallResult>> querySettings=null,
            Task<StartupSettingsSnapshot> startupSettings=null, AdminSetupGuide adminGuide=null, SessionState settingsSession=null)
            :base("Первичные системные настройки",new Size(1080,840))
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            preview = previewMode;
            this.adminGuide = adminGuide;
            this.settingsSession = settingsSession;
            this.querySettings = querySettings;
            MinimumSize = new Size(620, 460);
            Root.AutoScroll = false;
            var heading = Body.GetControlFromPosition(0, 0);
            var headingRow = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
            headingRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            headingRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            headingRow.Controls.Add(heading, 0, 0);
            Body.Controls.Add(headingRow, 0, 0);
            EnableCompactBanner(72, headingRow);
            Body.RowCount=5;Body.RowStyles.Clear();
            Body.RowStyles.Add(new RowStyle(SizeType.Absolute,42));Body.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            Body.RowStyles.Add(new RowStyle(SizeType.Absolute,2 * SettingsButtonHeight + 3 * ModuleNavigation.ActionGap));Body.RowStyles.Add(new RowStyle(SizeType.Absolute,68));Body.RowStyles.Add(new RowStyle(SizeType.Absolute,ModuleNavigation.FooterButtonHeight + ModuleNavigation.ActionGap));
            var oldFooter = Body.GetControlFromPosition(0, 3);
            var close = Back.Parent.Controls.OfType<Button>().Single(button => button != Back);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 10, 0, 0) };
            Activity.AutoEllipsis = true;
            Activity.Margin = Padding.Empty;
            Activity.TextAlign = ContentAlignment.MiddleLeft;
            footer.Controls.Add(Activity);
            var liveJournal = new ModuleJournalPopup(this, journal, () => Colors);
            var showJournal = Button("Журнал", false);
            showJournal.Click += delegate { liveJournal.Show(); };
            ModuleNavigation.RightAlignedFooter(footer, showJournal, Back, close);
            oldFooter.Dispose();
            Body.Controls.Add(footer, 0, 4);
            ConfigureGrid();
            var slot = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            gridScroll.Dock = DockStyle.Right;
            gridScroll.Width = 14;
            gridScroll.AlignToRows = true;
            gridScroll.AutoHideWhenUnused = true;
            gridScroll.Bind(grid);
            slot.Controls.Add(grid);
            slot.Controls.Add(gridScroll);
            Body.Controls.Add(slot, 0, 1);
            var actions = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Margin = new Padding(0, ModuleNavigation.ActionGap, 0, ModuleNavigation.ActionGap) };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            actions.RowStyles.Add(new RowStyle(SizeType.Absolute, ModuleNavigation.ActionGap));
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            var selectedActions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var generalActions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            actions.Controls.Add(selectedActions, 0, 0);
            actions.Controls.Add(generalActions, 0, 2);
            applyAll = Button("Применить всё", true);
            applyAll.Click += async delegate { await ApplyAll(false); };
            rollbackAll = Button("Откатить всё", false);
            rollbackAll.Click += async delegate { await ApplyAll(true); };
            wifi = Button("Подключение по Wi-Fi", false);
            wifi.Click += delegate
            {
                if (Busy || ClosingAfterOperation) return;
                using (var dialog = new TenantHostsDialog(Colors, Log))
                    ScopedDialogs.Show(this, dialog);
            };
            sqlBackup = Button("Бэкап базы данных", false);
            sqlBackup.Click += delegate
            {
                if (Busy || ClosingAfterOperation) return;
                using (var dialog = new SqlBackupEditor(Colors.Dark, sampleDatabases: preview, allowScheduling: !preview))
                    ScopedDialogs.Show(this, dialog);
            };
            sberbank = Button("Библиотеки Сбербанка", false);
            sberbank.Click += async delegate { await RegisterSberbank(); };
            cancelOperation = Button("Отменить действие", false);
            cancelOperation.Click += delegate
            {
                RequestSettingsCancellation();
                if (stopStartupWait != null) stopStartupWait.TrySetResult(true);
                UpdateButtons();
            };
            applyButton=Button("Применить",true);applyButton.Click+=async delegate{await Apply(SelectedGroup,false);};
            standardButton=Button("Откатить",false);standardButton.Click+=async delegate{await Apply(SelectedGroup,true);};
            refresh=Button("Проверить всё",false);refresh.Click+=async delegate{await Check();};
            wallpaper = Button("Применить обои", false);
            wallpaper.Click+=async delegate
            {
                if (preview || wallpaperOpen || (Busy && !Scanning) || ClosingAfterOperation) return;
                wallpaperOpen = true;
                UpdateButtons();
                using (var search = new System.Threading.CancellationTokenSource())
                {
                    FormClosedEventHandler closed = (sender, args) => search.Cancel();
                    FormClosed += closed;
                    try
                    {
                        string category;
                        using (var dialog = new WallpaperForm(Colors))
                        {
                            if (ScopedDialogs.Show(this, dialog) != DialogResult.OK) return;
                            category = dialog.Category;
                        }
                        string root = await BundleChoiceDialog.Choose(this, Colors, BundleSection.Wallpapers, search.Token);
                        if (IsDisposed || ClosingAfterOperation) return;
                        if (root != null) BundlePreferences.UseDiscoveredRoot(BundleSection.Wallpapers, root);
                        string wallpaperRoot = root == null ? BundleFolders.FindSibling("_wallpers") :
                            System.IO.Path.Combine(root, "_wallpers");
                        var files = await Task.Run(() => WallpaperForm.Images(wallpaperRoot, category), search.Token);
                        if (IsDisposed || ClosingAfterOperation) return;
                        var saved = WallpaperForm.Preview(this, Colors, files);
                        if (!IsDisposed && saved != null)
                        {
                            Log("Обои применены для текущего пользователя. Обновляем остальные профили в фоне.");
                            UpdateWallpaperProfilesInBackground(saved);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error)
                    {
                        if (!IsDisposed)
                        {
                            string message = "Не удалось показать обои. " + error.GetBaseException().Message;
                            Log(message);
                            BrandMessageBox.Show(this, message, "Применить обои", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                    finally
                    {
                        FormClosed -= closed;
                        wallpaperOpen = false;
                        if (!IsDisposed) UpdateButtons();
                    }
                }
            };
            var timeZone=Button("Часовой пояс",false);
            timeZone.Click+=async delegate
            {
                if(preview || (Busy && !Scanning))return;
                using(var dialog=new TimeZoneDialog(Colors))
                {
                    if(ScopedDialogs.Show(this,dialog)!=DialogResult.OK || IsDisposed)return;
                    timeZone.Enabled=false;
                    try
                    {
                        await Task.Run(()=>TimeZoneDialog.Apply(dialog.ZoneId));
                        if(!IsDisposed)Log("Часовой пояс изменён.");
                    }
                    catch(Exception ex){if(!IsDisposed)Log("Не удалось изменить часовой пояс. "+ex.Message);}
                    finally{if(!IsDisposed)timeZone.Enabled=true;}
                }
            };
            ModuleNavigation.FooterWithHeight(selectedActions, false, SettingsButtonHeight,
                applyButton, standardButton, applyAll, rollbackAll, refresh, cancelOperation);
            ModuleNavigation.FooterWithHeight(generalActions, false, SettingsButtonHeight, wifi, sqlBackup, sberbank, wallpaper, timeZone);
            ModuleNavigation.FitSingleLineCaptions(generalActions);
            bool actionLayoutPending = false;
            LayoutEventHandler fitActions = delegate {
                if (!actions.IsHandleCreated || actionLayoutPending) return;
                actionLayoutPending = true;
                actions.BeginInvoke((MethodInvoker)delegate {
                    try
                    {
                        if (actions.IsDisposed || Body.IsDisposed) return;
                        for (int pass = 0; pass < 2; pass++)
                        {
                            int selected = ModuleNavigation.PreferredFooterHeight(selectedActions);
                            int general = ModuleNavigation.PreferredFooterHeight(generalActions);
                            actions.RowStyles[0].SizeType = actions.RowStyles[2].SizeType = SizeType.Absolute;
                            if (actions.RowStyles[0].Height != selected) actions.RowStyles[0].Height = selected;
                            if (actions.RowStyles[2].Height != general) actions.RowStyles[2].Height = general;
                            int height = selected + general + (int)Math.Ceiling(actions.RowStyles[1].Height) + actions.Margin.Vertical;
                            if (Body.RowStyles[2].Height != height) Body.RowStyles[2].Height = height;
                            Body.PerformLayout(actions, "PreferredSize"); actions.PerformLayout();
                            selectedActions.PerformLayout(); generalActions.PerformLayout();
                        }
                    }
                    finally { actionLayoutPending = false; }
                });
            };
            actions.Layout += fitActions;
            selectedActions.Layout += fitActions;
            generalActions.Layout += fitActions;
            Body.Controls.Add(actions,0,2);
            OperationView = new DownloadProgressView { Dock = DockStyle.Fill, InlineDetails = true, Margin = Padding.Empty };
            Body.Controls.Add(OperationView, 0, 3);
            TableWorkspace.FitWholeRows(grid, gridScroll);
            Root.Controls.Add(TableWorkspace.WithFooter(Body, grid, footer), 0, 1);
            bool rowsPending = false;
            Action scheduleRows = delegate
            {
                if (rowsPending || !grid.IsHandleCreated || grid.IsDisposed) return;
                rowsPending = true;
                grid.BeginInvoke((MethodInvoker)delegate
                {
                    rowsPending = false;
                    if (!grid.IsDisposed) FitSettingsRows();
                });
            };
            grid.ColumnWidthChanged += delegate { scheduleRows(); };
            grid.CellValueChanged += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.ColumnIndex == 2) scheduleRows();
            };
            grid.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.ColumnIndex == 2 && e.RowIndex >= 0)
                    e.Value = DisplayStatus(grid.Rows[e.RowIndex]);
            };
            Shown += delegate { scheduleRows(); };
            grid.SelectionChanged+=delegate{UpdateButtons();};grid.CurrentCellChanged+=delegate{UpdateButtons();};SetTheme(Colors.Dark,false);UpdateButtons();
            if (adminGuide != null) BindAdminGuide();
            Shown += async delegate
            {
                if (preview)
                    foreach (DataGridViewRow row in grid.Rows) row.Cells[2].Value = "Демонстрация. Настройка не проверена.";
                else if (settingsSession != null && settingsSession.Restore(this)) hasCompletedCheck = true;
                else if (settingsSession != null || startupSettings != null)
                    await WaitForStartupSettings(startupSettings ?? settingsSession.Startup);
                else await Check();
            };
        }
        private string SelectedGroup {get{return grid.CurrentRow==null?"":Convert.ToString(grid.CurrentRow.Tag);}}

        private void BindAdminGuide()
        {
            Func<bool> showCue = () => adminGuide.HasCue && !Busy;
            Func<bool> showApply = () => showCue() && adminRowChosen && SelectedGroup == "admin" && applyButton.Enabled;
            var adminRow = grid.Rows.Cast<DataGridViewRow>().First(row => Equals(row.Tag, "admin"));
            Action redraw = delegate
            {
                if (adminRow.Displayed)
                {
                    var bounds = grid.GetRowDisplayRectangle(adminRow.Index, true);
                    grid.Invalidate(new Rectangle(0, 0, grid.ClientSize.Width, bounds.Bottom));
                }
                applyButton.Invalidate();
            };
            adminGuideAnimation = new AdminGuideAnimation(this,
                () => showCue() && Visible && ContainsFocus && Enabled && WindowState != FormWindowState.Minimized &&
                    (adminRow.Displayed || showApply()), redraw);
            grid.RowPostPaint += (sender, e) =>
            {
                if (e.RowIndex != adminRow.Index || !showCue() || showApply()) return;
                var bounds = grid.GetRowDisplayRectangle(e.RowIndex, true);
                AdminGuideDrawing.Outline(e.Graphics, bounds, Colors.Dark, adminGuideAnimation.Seconds);
            };

            applyButton.Adornment = e =>
            {
                if (showApply()) AdminGuideDrawing.Outline(e.Graphics, applyButton.ClientRectangle, Colors.Dark, adminGuideAnimation.Seconds);
            };
            grid.CellClick += (sender, e) =>
            {
                if (e.RowIndex != adminRow.Index || !showCue()) return;
                adminRowChosen = true;
                redraw();
            };
            grid.KeyDown += (sender, e) =>
            {
                if (SelectedGroup != "admin" || !showCue() || (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Space)) return;
                adminRowChosen = true;
                redraw();
            };
            grid.SelectionChanged += delegate
            {
                if (SelectedGroup != "admin") adminRowChosen = false;
                redraw();
            };
            grid.Scroll += delegate { adminGuideAnimation.Refresh(); };
            Action changed = delegate
            {
                if (!adminGuide.HasCue) adminRowChosen = false;
                adminGuideAnimation.Refresh();
                AdminSuccessSplash.ShowReward(this, adminGuide);
            };
            adminGuide.Changed += changed;
            Disposed += delegate { adminGuide.Changed -= changed; };
            Activated += delegate { changed(); };
        }
        private void ConfigureGrid()
        {
            grid.Dock=DockStyle.Fill;grid.Margin=Padding.Empty;grid.BorderStyle=BorderStyle.None;grid.ReadOnly=true;grid.RowHeadersVisible=false;grid.ShowCellToolTips=false;
            grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=grid.AllowUserToResizeColumns=grid.AllowUserToOrderColumns=false;
            grid.MultiSelect=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;grid.EnableHeadersVisualStyles=false;grid.ColumnHeadersHeight=44;grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersDefaultCellStyle.Font=headerFont;grid.ColumnHeadersDefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
            grid.Font=new Font("Segoe UI",9F);grid.DefaultCellStyle.Padding=new Padding(8,3,8,3);grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;grid.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleLeft;
            grid.CellBorderStyle=DataGridViewCellBorderStyle.Single;grid.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single;grid.ScrollBars=ScrollBars.None;grid.TouchScrollingEnabled=true;
            string[] names={"Настройка","Описание","Состояние"};int[] weights={29,49,22};
            for(int i=0;i<names.Length;i++){int index=grid.Columns.Add("c"+i,names[i]);grid.Columns[index].FillWeight=weights[i];grid.Columns[index].MinimumWidth=140;grid.Columns[index].SortMode=DataGridViewColumnSortMode.NotSortable;}
            grid.Columns[2].DefaultCellStyle.WrapMode=DataGridViewTriState.True;grid.RowTemplate.MinimumHeight=44;
            TableIcons.Attach(grid, 0, row => TableIcons.WindowsSetting(row.Tag as string));
            foreach(var setting in Settings){int index=grid.Rows.Add(setting[1],setting[2],"Не проверено");grid.Rows[index].Tag=setting[0];}
        }
        private void FitSettingsRows()
        {
            if (!grid.IsHandleCreated || grid.ColumnCount < 3) return;
            int height = Math.Max(grid.RowTemplate.MinimumHeight, grid.Font.Height * 2 + grid.DefaultCellStyle.Padding.Vertical + 3);
            foreach (DataGridViewRow row in grid.Rows)
                for (int i = 0; i < 3; i++)
                    height = Math.Max(height, TextRenderer.MeasureText(i == 2 ? DisplayStatus(row) : Convert.ToString(row.Cells[i].Value), grid.Font,
                        new Size(Math.Max(1, grid.Columns[i].Width - (i == 0
                            ? TableIcons.TextPadding(grid.DefaultCellStyle.Padding, grid.DeviceDpi)
                            : grid.DefaultCellStyle.Padding).Horizontal - 4), Int32.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + grid.DefaultCellStyle.Padding.Vertical + 3);
            foreach (DataGridViewRow row in grid.Rows) if (row.Height != height) row.Height = height;
        }
        private bool keepCheckActions;

        private void UpdateButtons()
        {
            if(applyButton==null)return;
            string group = SelectedGroup;
            bool blocked = Busy && !keepCheckActions;
            bool selected = !blocked && !wallpaperOpen && group.Length != 0;
            refresh.Enabled = !blocked && !wallpaperOpen;
            applyAll.Enabled = !Busy && !wallpaperOpen && BatchPlan(false).Length != 0;
            rollbackAll.Enabled = !Busy && !wallpaperOpen && BatchPlan(true).Length != 0;
            wifi.Enabled = sqlBackup.Enabled = sberbank.Enabled = !blocked && !wallpaperOpen && !ClosingAfterOperation;
            cancelOperation.Enabled = Busy && !CancelRequested;
            wallpaper.Enabled = !preview && !wallpaperOpen && (!Busy || Scanning) && !ClosingAfterOperation;
            standardButton.Enabled = selected && !Busy && Eligible(group,true);
            applyButton.Enabled = selected && !Busy && Eligible(group,false);
        }

        private bool Eligible(string group,bool rollback)
        {
            var row=grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r=>Equals(r.Tag,group));
            if(row==null || !(row.Cells[2].Tag is SystemSettingMatch)) return false;
            var state=(SystemSettingMatch)row.Cells[2].Tag;
            if(group=="kiosk" && !kioskAvailable) return false;
            if(group=="folders" && folderBackup) return rollback;
            if(state==SystemSettingMatch.Unknown) return false;
            return rollback ? state==SystemSettingMatch.Applied && CanRollback(group)
                : state==SystemSettingMatch.NotApplied;
        }

        private string RollbackReason(DataGridViewRow row)
        {
            string group = Convert.ToString(row.Tag);
            if (group == "admin" && adminRestartPending) return "требуется перезагрузка";
            if (group == "kiosk" && !kioskAvailable) return "Windows не поддерживает этот режим";
            if (group == "folders" && folderBackup) return "";
            var state = row.Cells[2].Tag;
            if (!(state is SystemSettingMatch) || (SystemSettingMatch)state == SystemSettingMatch.Unknown)
                return "состояние не подтверждено";
            if ((SystemSettingMatch)state == SystemSettingMatch.NotApplied)
            {
                if (group == "desktop") return "значок уже скрыт";
                if (group == "certificates") return "полный комплект не установлен";
                if (group == "folders") return "нет копии исходных прав";
                if (group == "power") return "профиль не применён";
                if (group == "kiosk") return "режим не применён";
                if (group == "firewall") return "не все профили отключены";
                if (group == "passwords") return "не все ограничения сняты";
                if (group == "smartscreen") return "не все предупреждения отключены";
                if (group == "admin") return "режим суперадминистратора не применён";
                return "настройка не применена полностью";
            }
            if (CanRollback(group)) return "";
            if (group == "certificates") return "нет сертификатов, доступных для удаления";
            if (group == "folders") return "нет копии исходных прав";
            return "нет копии исходных настроек";
        }

        private string DisplayStatus(DataGridViewRow row)
        {
            string status = Convert.ToString(row.Cells[2].Value);
            if (row.Cells[2].Tag == null || (Equals(row.Tag, "folders") && !folderBackup &&
                Equals(row.Cells[2].Tag, SystemSettingMatch.Applied))) return status;
            string reason = RollbackReason(row);
            return reason.Length == 0 ? status : status + "\nОткат недоступен — " + reason + ".";
        }

        private string RollbackPrompt(string[] plan)
        {
            var skipped = new List<string>();
            foreach (var setting in Settings)
            {
                string key = setting[0];
                if (plan.Contains(key)) continue;
                var row = grid.Rows.Cast<DataGridViewRow>().First(r => Equals(r.Tag, key));
                string reason = RollbackReason(row);
                bool separate = key != "desktop" && !BatchSystemGroups.Contains(key);
                if (separate) reason = reason.Length == 0 ? "откатывается отдельно" : "отдельная операция, " + reason;
                skipped.Add("• " + setting[1] + " — " + reason + ".");
            }
            var warnings = new List<string>();
            if (plan.Contains("power")) warnings.Add("Возможен короткий перерыв связи Ethernet.");
            if (plan.Contains("folders")) warnings.Add("Будут восстановлены исходные разрешения.");
            if (plan.Contains("passwords")) warnings.Add("Для паролей будут заданы стандартные требования.");
            return "Откатить следующие настройки?\r\n" +
                String.Join("\r\n", plan.Select(g => "• " + Settings.First(x => x[0] == g)[1])) +
                (warnings.Count == 0 ? "" : "\r\n\r\n" + String.Join("\r\n", warnings)) +
                "\r\n\r\nБудут пропущены\r\n" + String.Join("\r\n", skipped);
        }

        private string[] BatchPlan(bool rollback)
        {
            return BatchSystemGroups.Concat(new[]{"desktop"}).Where(g=>Eligible(g,rollback)).ToArray();
        }

        private async Task RegisterSberbank()
        {
            if (Busy || wallpaperOpen || ClosingAfterOperation) return;
            string folder;
            string initial = new[] { @"C:\sc552", @"C:\sc5000" }.FirstOrDefault(System.IO.Directory.Exists)
                ?? System.IO.Path.GetPathRoot(Environment.SystemDirectory);
            using (var dialog = new BrandPathDialog("Выбери папку программы Сбербанка", initial, null, null, null, true, false, false))
            {
                if (ScopedDialogs.Show(this, dialog) != DialogResult.OK) return;
                folder = dialog.SelectedPath;
            }
            if (preview) { Activity.Text = "Тестовый режим. Регистрация не выполняется."; return; }
            Lock(true);
            OperationView.BeginOperation("Регистрируем библиотеки Сбербанка…");
            Log("Регистрация библиотек Сбербанка. Папка: " + folder);
            try
            {
                Action<string> progress = text =>
                {
                    Progress(text);
                    if (!IsDisposed && IsHandleCreated)
                        try { BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Log(text); }); }
                        catch (InvalidOperationException) { }
                };
                using (await WindowsOperationQueue.EnterAsync(() => Progress(WindowsOperationQueue.WaitingMessage), () => CancelRequested))
                using (var session = await Task.Run(() => LibrarySession.Start(() => CancelRequested)))
                {
                    Session = session;
                    var result = await Task.Run(() => session.ExecuteSystem(SberbankRegistration.Action, "", folder, progress));
                    if (IsDisposed) return;
                    Log(result.Message);
                    if (CancelRequested || result.ExitCode == 1602) throw new OperationCanceledException();
                    bool ok = LibraryPlan.Success(result.ExitCode);
                    Activity.Text = ok ? "Библиотеки Сбербанка зарегистрированы." : "Регистрация не завершена. Проверь журнал.";
                    OperationView.FinishOperation(Activity.Text, success: ok, failed: !ok);
                }
            }
            catch (OperationCanceledException) { Log("Регистрация отменена. Уже выполненные изменения могли сохраниться."); FinishCancellation(); }
            catch (Exception error)
            {
                if (!IsDisposed) { Log(error.Message); Activity.Text = "Регистрация не завершена. Проверь журнал."; OperationView.FinishOperation(Activity.Text, failed: true); }
            }
            finally { Session = null; if (!IsDisposed) Lock(false); }
        }

        private bool CanRollback(string group)
        {
            switch (group)
            {
                case "folders": return folderBackup;
                case "kiosk": return kioskBackup;
                case "power": return powerBackup;
                case "smartscreen": return smartScreenBackup;
                case "firewall": return firewallBackup;
                case "certificates": return removableCertificates > 0;
                default: return true;
            }
        }
        protected override void OnThemeChanged(){
            base.OnThemeChanged();
            if(journal!=null){journal.BackColor=Colors.Surface;journal.ForeColor=Colors.Text;}
            if(grid==null)return;grid.BackgroundColor=Colors.Canvas;grid.GridColor=Colors.Border;gridScroll.MaximumThumbLength=80;gridScroll.Palette=Colors;gridScroll.BackColor=Colors.Surface;
            grid.DefaultCellStyle.BackColor=Colors.Surface;grid.DefaultCellStyle.ForeColor=Colors.Text;
            grid.DefaultCellStyle.SelectionBackColor = Colors.RowSelection;
            grid.DefaultCellStyle.SelectionForeColor=Colors.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Colors.SurfaceAlt;grid.ColumnHeadersDefaultCellStyle.ForeColor=Colors.Text;grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=Colors.SurfaceAlt;grid.ColumnHeadersDefaultCellStyle.SelectionForeColor=Colors.Text;
            foreach (DataGridViewRow row in grid.Rows) ApplyStatusColors(row);
            grid.Invalidate();
        }
        private void SetRowMatch(DataGridViewRow row, SystemSettingMatch match)
        {
            row.Cells[2].Tag = match;
            ApplyStatusColors(row);
        }

        private void ApplyStatusColors(DataGridViewRow row)
        {
            var status = row.Cells[2];
            var match = status.Tag is SystemSettingMatch ? (SystemSettingMatch)status.Tag : SystemSettingMatch.Unknown;
            TableRowStatus.Apply(row, 2, Colors, match == SystemSettingMatch.Applied ? RowStatusTone.Ready :
                match == SystemSettingMatch.NotApplied ? RowStatusTone.Unavailable : RowStatusTone.Neutral);
        }

        private void ClearUnverifiedRow(DataGridViewRow row)
        {
            if (Equals(row.Tag, "folders")) folderBackup = false;
            if (Equals(row.Tag, "certificates")) removableCertificates = 0;
            if (Equals(row.Tag, "smartscreen")) smartScreenBackup = false;
            if (Equals(row.Tag, "firewall")) firewallBackup = false;
            row.Cells[2].Value = "Проверка не выполнена";
            SetRowMatch(row, SystemSettingMatch.Unknown);
            if (adminGuide != null && Equals(row.Tag, "admin")) adminGuide.Observe(AdminSetupGuide.AdminValues(null), keepConfirmedOnFailure: true);
        }
        private void Lock(bool value)
        {
            if (IsDisposed) return;
            if (value) CancelRequested = false;
            if (value && !Scanning) OperationView.BeginOperation("Применяем настройки…");
            else if (!value && (OperationView.Snapshot.Active || Scanning))
                OperationView.FinishOperation(CancelRequested ? "Проверка отменена." : Activity.Text, cancelled: CancelRequested);
            Busy = value;
            Back.Enabled = !value || Scanning || ManagerApplicationContext.ActiveContext != null;
            UpdateButtons();
            if (adminGuideAnimation != null) adminGuideAnimation.Refresh();
            if (!value && hasCompletedCheck && !CancelRequested && settingsSession != null)
                settingsSession.Save(this);
        }
        protected override bool CancelSettingsOnClose { get { return true; } }

        private async void UpdateWallpaperProfilesInBackground(string path)
        {
            try
            {
                var result = await ApplyWallpaperProfiles(path);
                if (IsDisposed) return;
                Log(LibraryPlan.Success(result.ExitCode) && String.IsNullOrEmpty(result.Message)
                    ? "Обои для остальных профилей обновлены." : result.Message);
            }
            catch (Exception error)
            {
                if (!IsDisposed) Log("Не удалось обновить обои для остальных профилей. " + error.Message);
            }
        }

        protected override bool UseHelperProgress { get { return !Scanning; } }
        private void Log(string text){if(IsDisposed)return;ApplicationJournal.Event(Text,"settings.log",text);journal.AppendText(DateTime.Now.ToString("HH:mm:ss")+"  "+OperationMessage.FinishSentence(text)+Environment.NewLine);journal.SelectionStart=journal.TextLength;journal.ScrollToCaret();}
        private void ShowState(string text)
        { ShowStateCore(text, includeFolders: true); }

        private void ShowStateCore(string text, bool includeFolders, bool readCurrentUser = true)
        {
            var values=WindowsComponents.Parse(text);
            if (!preview && readCurrentUser)
            {
                foreach (string group in new[] { "attachments", "desktop" })
                    foreach (var value in InitialSystemSettings.QueryCurrentUserSetting(group)) values[value.Key] = value.Value;
            }
            ShowStateValues(values, includeFolders);
        }

        private void ShowStateValues(IDictionary<string, string> values, bool includeFolders)
        {
            foreach (DataGridViewRow row in grid.Rows)
                if (includeFolders || !Equals(row.Tag, "folders")) ShowRowState(row, values);
            UpdateButtons();
        }

        private async Task WaitForStartupSettings(Task<StartupSettingsSnapshot> pending)
        {
            using (var limit = new System.Threading.CancellationTokenSource())
            using (var clock = new Timer { Interval = 250 })
            {
                var abort = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool waiting = !pending.IsCompleted;
                if (waiting)
                {
                    Scanning = true;
                    Lock(true);
                    stopStartupWait = abort;
                    OperationView.BeginOperation("Проверяем настройки Windows…", tasks: 0, showElapsed: true);
                    clock.Tick += delegate
                    {
                        if (IsDisposed || CancelRequested) abort.TrySetResult(true);
                    };
                    clock.Start();
                }
                try
                {
                    if (waiting)
                    {
                        var deadline = Task.Delay(TimeSpan.FromSeconds(30), limit.Token);
                        var completed = await Task.WhenAny(pending, abort.Task, deadline);
                        if (IsDisposed) return;
                        if (completed != pending || CancelRequested)
                        {
                            bool cancelled = CancelRequested || completed == abort.Task;
                            string detail;
                            var partial = StartupSettingsSnapshot.Partial(pending, out detail);
                            if (partial != null) ShowStartupSettings(partial);
                            if (detail != null) Log(detail);
                            Activity.Text = cancelled ? "Ожидание стартовой проверки отменено." :
                                "Время ожидания стартовой проверки истекло. Можно проверить настройки вручную.";
                            Log(Activity.Text);
                            OperationView.FinishOperation(Activity.Text, failed: !cancelled, cancelled: cancelled);
                            return;
                        }
                    }
                    var snapshot = await pending;
                    if (IsDisposed || CancelRequested) return;
                    ShowStartupSettings(snapshot);
                    hasCompletedCheck = true;
                }
                catch (Exception error)
                {
                    if (IsDisposed || CancelRequested) return;
                    Log("Не удалось получить результаты запуска. " + SystemSettingsPresentation.Error(error.Message));
                    Activity.Text = "Проверка не завершена.";
                    OperationView.FinishOperation(Activity.Text, failed: true);
                    hasCompletedCheck = true;
                }
                finally
                {
                    limit.Cancel();
                    if (waiting)
                    {
                        stopStartupWait = null;
                        Scanning = false;
                        Lock(false);
                    }
                    else if (!IsDisposed && hasCompletedCheck && settingsSession != null) settingsSession.Save(this);
                }
            }
        }

        private void ShowStartupSettings(StartupSettingsSnapshot snapshot)
        {
            Log("Показаны результаты проверки при запуске Барса.");
            bool success = LibraryPlan.Success(snapshot.Quick.ExitCode) && LibraryPlan.Success(snapshot.Folders.ExitCode);
            if (LibraryPlan.Success(snapshot.Quick.ExitCode))
            {
                ShowStateCore(snapshot.Quick.Message, includeFolders: false, readCurrentUser: false);
                success &= !WindowsComponents.Parse(snapshot.Quick.Message).Keys.Any(key => key.EndsWith(".Error", StringComparison.OrdinalIgnoreCase));
                if (PerformanceTrace.Enabled) RecordSettingsTimings(snapshot.Quick.Message);
            }
            else
            {
                foreach (DataGridViewRow row in grid.Rows)
                    if (!Equals(row.Tag, "folders")) ClearUnverifiedRow(row);
                Log("Часть настроек при запуске не проверена. " + SystemSettingsPresentation.Error(snapshot.Quick.Message));
            }
            DataGridViewRow folderRow = grid.Rows.Cast<DataGridViewRow>().First(row => Equals(row.Tag, "folders"));
            if (LibraryPlan.Success(snapshot.Folders.ExitCode))
            {
                ShowCheckedRow(folderRow, "folders", snapshot.Folders);
                string errors;
                success &= WindowsComponents.Parse(snapshot.Folders.Message).TryGetValue("Errors", out errors) && errors == "0";
            }
            else
                ShowRowState(folderRow, new Dictionary<string, string> { { "folders.Error", snapshot.Folders.Message } });
            Activity.Text = success ? "Проверка завершена при запуске." : "Стартовая проверка завершена с ограничениями. Причины указаны в журнале.";
            OperationView.FinishOperation(Activity.Text, success: success, failed: !success);
            UpdateButtons();
        }

        private void ShowRowState(DataGridViewRow row, IDictionary<string, string> values)
        {
            string group = Convert.ToString(row.Tag);
            string error;
            if (group == "certificates")
            {
                string count;
                if (!values.TryGetValue("certificates.Removable", out count) ||
                    !Int32.TryParse(count, out removableCertificates))
                    removableCertificates = 0;
            }
            if (group == "smartscreen")
                smartScreenBackup = (values.TryGetValue("smartscreen.Backup", out error) && error == "1") ||
                    (values.TryGetValue("attachments.Backup", out error) && error == "1");
            if (group == "firewall")
                firewallBackup = values.TryGetValue("firewall.Backup", out error) && error == "1";
            if (group == "power")
                powerBackup = values.TryGetValue("power.Backup", out error) && error == "1";
            if (group == "kiosk")
            {
                kioskBackup = values.TryGetValue("kiosk.Backup", out error) && error == "1";
                kioskAvailable = !values.TryGetValue("kiosk.Support", out error) || error != "Unavailable";
            }
            if (group == "admin" && adminGuide != null)
            {
                adminGuide.Observe(values, keepConfirmedOnFailure: true);
                adminRestartPending = adminGuide.State == AdminSetupState.RestartPending;
            }
            string status = SystemSettingsPresentation.Status(group, values, adminRestartPending);
            if(group=="folders")
            {
                folderBackup=values.TryGetValue("folders.Backup",out error) && error=="1";
                if(!folderBackup && SystemSettingsPresentation.FolderAccessConfirmed(values))
                    status+=". Нет копии для отката";
                if(folderBackup && !SystemSettingsPresentation.FolderAccessConfirmed(values))
                    status+=". Доступно восстановление";
            }
            row.Cells[2].Value = group == "smartscreen" ? status :
                status.Replace("\\r", "").Replace("\\n", "; ").Replace("\r\n", "; ").Replace("\r", "; ").Replace("\n", "; ");
            SetRowMatch(row, group == "admin" && adminRestartPending
                ? SystemSettingMatch.Unknown : SystemSettingsPresentation.Match(group, values));
            Log(Settings.First(s => s[0] == group)[1] + ": " + status.Replace(Environment.NewLine, ". ").Replace("\n", ". "));
            if (values.TryGetValue(group + ".Error", out error)) Log(SystemSettingsPresentation.JournalError(group, error));
            if (group == "admin" && values.TryGetValue("admin.BootWarning", out error)) Log(error);
            foreach (string detail in SystemSettingsPresentation.Details(group, values)) Log(detail);
        }
        private static void RecordSettingsTimings(string response)
        {
            var values = WindowsComponents.Parse(response);
            long total = 0, groups = 0;
            foreach (string group in new[] { "admin", "passwords", "firewall", "smartscreen", "folders", "powershell", "kiosk", "power" })
            {
                string value;
                long milliseconds;
                if (!values.TryGetValue("BARS_PROFILE." + group, out value) || !Int64.TryParse(value, out milliseconds) || milliseconds < 0) continue;
                PerformanceTrace.Duration("settings.scan." + group, milliseconds);
                if (group == "powershell") total = milliseconds;
                else if (group != "kiosk" && group != "power" && group != "folders") groups += milliseconds;
            }
            if (total >= groups && total != 0)
                PerformanceTrace.Duration("settings.scan.powershell-overhead", total - groups);
        }

        private Task Check()
        {
            if (Busy || preview || wallpaperOpen) return Task.CompletedTask;
            settingsCheck = CheckSettings();
            return settingsCheck;
        }

        private async Task CheckSettings()
        {
            Scanning = true;
            keepCheckActions = true;
            Lock(true);
            const string checking = "Проверяем настройки Windows…";
            const string checkingFolders = "Проверяем права папок…";
            Activity.Text = checking;
            OperationView.BeginOperation(checking, tasks: 0, showElapsed: true);
            var report = OperationView.OperationReporter;
            bool success = false;
            using (new DelayedOperationFeedback(() =>
            {
                if (IsDisposed || CancelRequested) return;
                keepCheckActions = false;
                UpdateButtons();
            }))
            {
                try
                {
                    success = await ReadOpeningSettings(() =>
                    {
                        Activity.Text = checkingFolders;
                        report(checkingFolders);
                    });
                    if (IsDisposed || CancelRequested) return;
                    hasCompletedCheck = true;
                    Activity.Text = success ? "Проверка завершена." : "Проверка не завершена.";
                }
                catch (Exception ex)
                {
                    if (IsDisposed || CancelRequested) return;
                    foreach (DataGridViewRow item in grid.Rows) ClearUnverifiedRow(item);
                    Log("Не удалось проверить настройки. " + SystemSettingsPresentation.Error(ex.Message));
                    Activity.Text = "Проверка не завершена.";
                    hasCompletedCheck = true;
                }
                finally
                {
                    keepCheckActions = false;
                    Scanning = false;
                    if (!IsDisposed)
                    {
                        if (CancelRequested) Activity.Text = "Проверка отменена.";
                        OperationView.FinishOperation(Activity.Text, success: success, failed: !success && !CancelRequested, cancelled: CancelRequested);
                        Lock(false);
                    }
                }
            }
        }

        private void ShowCheckedRow(DataGridViewRow row, string group, LibraryInstallResult result)
        {
            if (!LibraryPlan.Success(result.ExitCode)) throw new System.IO.IOException(result.Message);
            string prefix = group + ".";
            var values = WindowsComponents.Parse(result.Message).ToDictionary(
                pair => pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? pair.Key : prefix + pair.Key,
                pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            ShowRowState(row, values);
        }

        private Task<bool> ReadOpeningSettings(Action indicateFolders)
        {
            return ReadOpeningSettings(querySettings ?? ReadSettingsInBackground, indicateFolders);
        }

        private Task<LibraryInstallResult> ReadSettingsInBackground(string group)
        {
            return Task.Run(() =>
            {
                var previous = LibraryCancellation.Current;
                LibraryCancellation.Current = () => CancelRequested;
                try
                {
                    LibraryCancellation.Check();
                    return StartupSettingsSnapshot.ReadSettings(group);
                }
                finally { LibraryCancellation.Current = previous; }
            });
        }

        private async Task<bool> ReadOpeningSettings(Func<string, Task<LibraryInstallResult>> fetch, Action indicateFolders)
        {
            var folderRow = grid.Rows.Cast<DataGridViewRow>().First(row => Equals(row.Tag, "folders"));
            bool success = true;
            try
            {
                LibraryInstallResult fast;
                using (PerformanceTrace.Begin("settings.scan.roundtrip"))
                    fast = await fetch(PerformanceTrace.Enabled ? "quick-profile" : "quick");
                if (IsDisposed || CancelRequested) return false;
                if (!LibraryPlan.Success(fast.ExitCode)) throw new System.IO.IOException(fast.Message);
                if (PerformanceTrace.Enabled) RecordSettingsTimings(fast.Message);
                ShowStateCore(fast.Message, includeFolders: false, readCurrentUser: querySettings != null);
                success &= !WindowsComponents.Parse(fast.Message).Keys.Any(key => key.EndsWith(".Error", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception error)
            {
                if (IsDisposed || CancelRequested) return false;
                foreach (DataGridViewRow row in grid.Rows)
                    if (row != folderRow) ClearUnverifiedRow(row);
                Log("Не удалось проверить настройки. " + SystemSettingsPresentation.Error(error.Message));
                success = false;
            }
            if (IsDisposed || CancelRequested) return false;
            indicateFolders();
            folderRow.Cells[2].Value = "Проверяем права папок…";
            try
            {
                LibraryInstallResult folders;
                using (PerformanceTrace.Begin("settings.scan.folders"))
                    folders = await fetch("folders");
                if (IsDisposed || CancelRequested) return false;
                ShowCheckedRow(folderRow, "folders", folders);
                string folderErrors;
                success &= WindowsComponents.Parse(folders.Message).TryGetValue("Errors", out folderErrors) && folderErrors == "0";
            }
            catch (Exception error)
            {
                if (IsDisposed || CancelRequested) return false;
                ShowRowState(folderRow, new Dictionary<string, string> { { "folders.Error", error.Message } });
                return false;
            }
            return success;
        }
        private static string DescribeAffectedServices()
        {
            var snapshot = ServiceCatalog.ReadSnapshot();
            var affected = new List<string>();
            foreach (var service in snapshot.Entries)
            {
                string executable;
                if (!ExecutablePaths.TryGetExecutable(service.BinaryPath, out executable)) continue;
                string root = System.IO.Path.GetPathRoot(executable);
                if (String.IsNullOrEmpty(root) || root.Length != 3) continue;
                string relative = executable.Substring(root.Length);
                if (relative.StartsWith("DataKrat\\", StringComparison.OrdinalIgnoreCase) ||
                    relative.StartsWith("Bars\\", StringComparison.OrdinalIgnoreCase))
                    affected.Add(service.DisplayName + " — " + executable);
            }
            string details = affected.Count == 0 ? "\r\nСлужбы с исполняемыми файлами в этих папках не найдены." :
                "\r\nСлужбы, чьи файлы могут стать доступны на запись:\r\n" + String.Join("\r\n", affected.Take(5));
            if (affected.Count > 5) details += "\r\nЕщё служб: " + (affected.Count - 5) + ".";
            if (!snapshot.Complete) details += "\r\nКаталог служб прочитан частично.";
            return details;
        }

        private async Task<Dictionary<string, string>> ReadSmartScreen(LibraryInstallResult machine = null)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (machine == null)
                    machine = await (querySettings == null ? Execute("initial-settings", "query:smartscreen", "") : querySettings("smartscreen"));
                if (LibraryPlan.Success(machine.ExitCode))
                {
                    foreach (var value in WindowsComponents.Parse(machine.Message))
                        values[value.Key.StartsWith("smartscreen.", StringComparison.OrdinalIgnoreCase) ||
                            value.Key.StartsWith("attachments.", StringComparison.OrdinalIgnoreCase)
                            ? value.Key : "smartscreen." + value.Key] = value.Value;
                }
                else values["smartscreen.Error"] = machine.Message;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { values["smartscreen.Error"] = error.Message; }
            if (!preview && querySettings == null)
                foreach (var value in await Task.Run(() => AttachmentWarningSettings.Query())) values[value.Key] = value.Value;
            return values;
        }

        internal static string ChangeOpeningWarning(bool restore, AttachmentWarningSettings.Store store = null)
        {
            try
            {
                if (restore)
                {
                    var state = AttachmentWarningSettings.Query(store);
                    string value;
                    if (state.TryGetValue("attachments.Error", out value)) return value;
                    if (!state.TryGetValue("attachments.Backup", out value) || value != "1") return null;
                }
                AttachmentWarningSettings.Change(restore, store);
                return null;
            }
            catch (Exception error) { return error.Message; }
        }

        private async Task ApplySmartScreen(bool restore)
        {
            string warning = restore
                ? "Вернуть сохранённые настройки SmartScreen и предупреждения при открытии программ?"
                : "Отключить SmartScreen для программ на компьютере и снять предупреждение при их открытии для текущей учётной записи? Политики организации могут ограничить изменения.";
            if (BrandMessageBox.Show(this, warning, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Lock(true);
            try
            {
                var results = await ExecuteAll(new[]
                {
                    new[] { "initial-settings", restore ? "defaults:smartscreen" : "apply:smartscreen", "" },
                    new[] { "initial-settings", "query:smartscreen", "" }
                });
                if (IsDisposed) return;
                if (CancelRequested) throw new OperationCanceledException();
                string failure = await Task.Run(() => ChangeOpeningWarning(restore));
                var values = await ReadSmartScreen(results[1]);
                if (IsDisposed) return;
                var row = grid.Rows.Cast<DataGridViewRow>().First(item => Equals(item.Tag, "smartscreen"));
                ShowRowState(row, values);
                if (CancelRequested) throw new OperationCanceledException();
                bool machineOk = LibraryPlan.Success(results[0].ExitCode);
                if (!machineOk) Log("SmartScreen. " + results[0].Message);
                if (failure != null) Log("Предупреждение при открытии программ. " + failure);
                var issues = SystemSettingsPresentation.Unconfirmed("smartscreen", restore,
                    WindowsComponents.Parse(results[0].Message), values).ToArray();
                foreach (string issue in issues) Log(issue);
                bool confirmed = machineOk && failure == null && issues.Length == 0;
                Activity.Text = confirmed ? (restore ? "Сохранённые настройки восстановлены." : "Обе настройки применены.")
                    : "Не удалось подтвердить обе настройки. Проверь журнал.";
                OperationView.FinishOperation(Activity.Text, success: confirmed, failed: !confirmed);
            }
            catch (OperationCanceledException) { FinishCancellation(); }
            catch (Exception error)
            {
                if (!IsDisposed) { Log(error.Message); OperationView.FinishOperation("Не удалось завершить изменение настроек.", failed: true); }
            }
            finally
            {
                if (!IsDisposed) Lock(false);
            }
        }

        private async Task ChangeMintsifryCertificates(bool remove)
        {
            if (remove && removableCertificates == 0) return;
            string prompt = remove
                ? "Удалить установленные сертификаты из комплекта Минцифры для всего компьютера? " +
                    "Сайты и программы, которые используют эти сертификаты, могут потерять доверие."
                : "Установить недостающие сертификаты Минцифры в хранилища доверия всего компьютера?";
            if (BrandMessageBox.Show(this, prompt,
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            Lock(true);
            try
            {
                var result = (await ExecuteAll(new[] { new[] { "initial-settings", remove ? "remove:certificates" : "apply:certificates", "" } })).Single();
                if (IsDisposed) return;
                var values = WindowsComponents.Parse(result.Message);
                if (result.ExitCode != 0 && !values.ContainsKey("certificates.Error"))
                    values["certificates.Error"] = result.Message;
                ShowRowState(grid.Rows.Cast<DataGridViewRow>().First(row => Equals(row.Tag, "certificates")), values);
                string count;
                bool complete = result.ExitCode == 0 && !values.ContainsKey("certificates.Error") &&
                    values.TryGetValue(remove ? "certificates.Removable" : "certificates.Present", out count) &&
                    count == (remove ? "0" : MintsifryCertificates.Count.ToString());
                if (remove)
                    Activity.Text = !complete ? "Удаление подтверждено не полностью. Проверь журнал." :
                        values.TryGetValue("certificates.Present", out count) && count != "0"
                            ? "Локальные копии удалены. Другие копии доступны Windows. Подробности в журнале."
                            : "Локальные сертификаты из комплекта Минцифры удалены.";
                else Activity.Text = complete ? "Все сертификаты Минцифры подтверждены." : "Установка подтверждена не полностью. Проверь журнал.";
                OperationView.FinishOperation(Activity.Text, success: complete, failed: !complete);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) OperationView.FinishOperation("Операция остановлена. Проверь текущее состояние.", cancelled: true);
            }
            catch (Exception error)
            {
                if (!IsDisposed) Failure(error);
            }
            finally { if (!IsDisposed) Lock(false); }
        }

        internal static BrandMessageDialog CreateKioskConfirmation(ThemePalette colors)
        {
            const string text = "Режим предназначен для касс самообслуживания с сенсорным экраном. " +
                "Он ограничивает системные жесты у краёв экрана, которыми посетитель может свернуть полноэкранное приложение.";
            var dialog = new BrandMessageDialog(text, "Сенсорный режим КСО", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, colors, true);
            dialog.SetButtonText(DialogResult.OK, "Применить");
            return dialog;
        }

        internal void LeaveForLauncher()
        {
            launcherNavigation++;
            adminRowChosen = false;
            var confirmation = adminConfirmation;
            if (confirmation != null && !confirmation.IsDisposed)
            {
                confirmation.DialogResult = DialogResult.No;
                confirmation.Close();
            }
            if (adminGuideAnimation != null) adminGuideAnimation.Refresh();
        }

        internal void PrepareLauncherEntry()
        {
            LeaveForLauncher();
            if (!Busy && Enabled && grid.CanSelect) ActiveControl = grid;
        }

        private bool StillInSettings(int navigation)
        {
            var context = ManagerApplicationContext.ActiveContext;
            return !IsDisposed && Visible && !ClosingAfterOperation && launcherNavigation == navigation &&
                (context == null || context.CurrentWindow == this);
        }

        private async Task<bool> ConfirmAdminAction(string warning, int navigation)
        {
            if (adminConfirmation != null || !StillInSettings(navigation)) return false;
            NotificationSounds.Request(NotificationSound.Attention);
            using (var confirmation = new BrandMessageDialog(warning, Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, Colors))
            {
                adminConfirmation = confirmation;
                try
                {
                    var answer = await ModuleNavigation.ShowOwnedAsync(this, confirmation, reactivateOwner: false);
                    if (!StillInSettings(navigation)) return false;
                    Activate();
                    return answer == DialogResult.Yes;
                }
                finally { adminConfirmation = null; }
            }
        }

        private void FinishDesktopChange(bool visible, IDictionary<string,string> values, Exception failure)
        {
            var row = grid.Rows.Cast<DataGridViewRow>().First(r => Equals(r.Tag, "desktop"));
            ShowRowState(row, values);
            var match = SystemSettingsPresentation.Match("desktop", values);
            bool confirmed = failure == null && match == (visible ? SystemSettingMatch.Applied : SystemSettingMatch.NotApplied);
            if (failure != null) Log("Ошибка изменения значка «Этот компьютер». " + failure.Message);
            Activity.Text = confirmed
                ? (visible ? "Значок «Этот компьютер» отображается." : "Значок «Этот компьютер» скрыт.")
                : "Изменение значка «Этот компьютер» не подтверждено. Проверь журнал.";
            Log(Activity.Text);
            OperationView.FinishOperation(Activity.Text, success: confirmed, failed: !confirmed);
            UpdateButtons();
            if (settingsSession != null && hasCompletedCheck) settingsSession.Save(this);
        }

        private async Task Apply(string group,bool defaults)
        {
            if (Busy || preview || wallpaperOpen || string.IsNullOrEmpty(group) || !Eligible(group,defaults)) return;
            int navigation = launcherNavigation;
            if (group == "certificates")
            {
                await ChangeMintsifryCertificates(defaults);
                return;
            }
            if (group == "smartscreen")
            {
                await ApplySmartScreen(defaults);
                return;
            }
            if (group == "desktop")
            {
                OperationView.BeginOperation("Изменяем значок «Этот компьютер»", animated: false);
                Exception failure = null;
                try { DesktopComputerIcon.Change(!defaults); }
                catch (Exception error) { failure = error; }
                FinishDesktopChange(!defaults, InitialSystemSettings.QueryCurrentUserSetting("desktop"), failure);
                return;
            }
            string warning=defaults?"Применить стандартные значения Windows в этой группе? Это не восстановление прежней конфигурации.":"Применить выбранные настройки Windows?";
            if(group=="kiosk" && defaults)warning="Восстановить прежние настройки краевых жестов и центра уведомлений для всех пользователей? Будут восстановлены значения, сохранённые перед первым применением.";
            if (group == "power")
                warning = defaults ? "Вернуть схему питания, которая действовала до применения?"
                    : "Включить схему «Максимальная производительность (Барс)»? Менеджер сохранит прежнюю схему. Энергопотребление при работе от сети может вырасти.";
            if (group == "power") warning += "\r\nПри перезапуске проводного адаптера Ethernet сеть может ненадолго отключиться.";
            if(group=="admin")warning+="\r\nДействующие администраторы смогут запускать программы с полными правами без подтверждения. Потребуется перезагрузка.";
            if(group=="folders")warning+="\r\nПолный доступ группе Пользователи, Администраторам и SYSTEM: существующие папки DataKrat и Bars в корне локальных дисков, включая вложенные файлы. Пользователи смогут заменять программы и изменять разрешения. Существующие запреты не удаляются. Ссылки и неподдерживаемые файловые системы пропускаются.";
            if(group=="folders" && defaults) warning="Восстановить исходные разрешения DataKrat и Bars из копии этого компьютера? При конфликте с более поздними изменениями восстановление остановится.";
            if(group=="folders" && !defaults)
            {
                Lock(true);
                try { warning += await Task.Run(() => DescribeAffectedServices()); }
                catch (Exception ex) { warning += "\r\nНе удалось проверить пути служб: " + ex.Message; }
                finally { Lock(false); }
                if (IsDisposed || CancelRequested || ClosingAfterOperation) return;
            }
            if(group=="passwords")warning+="\r\nМеняются требования к локальным паролям, существующие пароли не меняются. Доменные политики имеют приоритет.";
            if(group=="firewall")warning+="\r\nОперация меняет защиту Windows. Действующие политики организации могут ограничить изменение.";
            if (group == "kiosk" && !defaults)
            {
                NotificationSounds.Request(NotificationSound.Attention);
                using (var confirmation = CreateKioskConfirmation(Colors))
                    if (ScopedDialogs.Show(this, confirmation) != DialogResult.OK) return;
            }
            else if (group == "admin")
            {
                if (!await ConfirmAdminAction(warning, navigation) || !StillInSettings(navigation) || Busy) return;
            }
            else if(BrandMessageBox.Show(this,warning,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            var currentGuide = group == "admin" ? adminGuide : null;
            bool followedGuide = currentGuide != null && currentGuide.HasCue && !defaults;
            long beforeBoot = currentGuide == null ? 0 : currentGuide.Boot;
            bool wasNotApplied = false;
            if (currentGuide != null) currentGuide.BeginWrite();
            Task guideRefresh = Task.CompletedTask;
            Lock(true);bool offer=false;
            try
            {
                Log(Settings.First(s=>s[0]==group)[1]+": "+(defaults?((group=="kiosk"||group=="power"||group=="firewall"||group=="folders")?"восстанавливаем прежние настройки…":"возвращаем стандартные настройки…"):"применяем выбранные настройки…"));
                var steps = new List<string[]>();
                if (group == "firewall") steps.Add(new[] { "initial-settings", "query:firewall", "" });
                steps.Add(new[] { "initial-settings", (defaults ? "defaults:" : "apply:") + group, "" });
                steps.Add(new[] { "initial-settings", group == "admin" ? "query:admin" : "query:all", "" });
                Action<int, LibraryInstallResult> observeAdmin = null;
                if (currentGuide != null)
                {
                    steps.Insert(0, new[] { "initial-settings", "query:admin", "" });
                    observeAdmin = (index, result) =>
                    {
                        if (index == 0)
                        {
                            var before = AdminSetupGuide.AdminValues(result);
                            long boot = AdminSetupGuide.BootFrom(before);
                            if (boot != 0) beforeBoot = boot;
                            wasNotApplied = SystemSettingsPresentation.Match("admin", before) == SystemSettingMatch.NotApplied;
                        }
                        else if (index == 1 && LibraryPlan.Success(result.ExitCode) && result.Reboot)
                            currentGuide.AwaitRestart(beforeBoot, false);
                    };
                }
                var results = await ExecuteAll(steps, observed: observeAdmin);
                if (group == "firewall")
                {
                    var before = results[0];
                    var profiles = WindowsComponents.Parse(before.Message);
                    var snapshot = profiles.ToDictionary(pair => "firewall." + pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
                    Log("Брандмауэр до изменения: " + (LibraryPlan.Success(before.ExitCode)
                        ? SystemSettingsPresentation.FirewallDetails(snapshot).Replace("\n", ", ")
                        : "не удалось прочитать состояние"));
                }
                var first = results[results.Count-2];
                var verification = results.Last();
                bool applied = LibraryPlan.Success(first.ExitCode);
                bool checkedState = LibraryPlan.Success(verification.ExitCode);
                offer = applied && first.Reboot;
                if (group == "admin" && offer) adminRestartPending = true;
                var values = group == "admin" ? AdminSetupGuide.AdminValues(verification) : WindowsComponents.Parse(verification.Message);
                bool confirmed = applied && checkedState && !values.ContainsKey(group + ".Error");
                string ethernetNote;
                if (group == "power" && WindowsComponents.Parse(first.Message).TryGetValue("Ethernet", out ethernetNote))
                    Log(ethernetNote);
                if (checkedState && group == "admin")
                    ShowRowState(grid.Rows.Cast<DataGridViewRow>().First(item => Equals(item.Tag, group)), values);
                else if (checkedState) ShowState(verification.Message);
                else
                {
                    DataGridViewRow row = grid.Rows.Cast<DataGridViewRow>().First(item => Convert.ToString(item.Tag) == group);
                    ClearUnverifiedRow(row);
                    Log("Не удалось перепроверить настройки. " + SystemSettingsPresentation.JournalError(group, verification.Message));
                }
                if (!applied) Log("Настройки применены не полностью. " + SystemSettingsPresentation.JournalError(group, first.Message));
                if (checkedState && (applied || group == "firewall"))
                {
                    var issues = SystemSettingsPresentation.Unconfirmed(group, defaults,
                        WindowsComponents.Parse(first.Message), values).ToArray();
                    foreach (string issue in issues) Log(issue);
                    confirmed &= issues.Length == 0;
                }
                if (currentGuide != null && confirmed)
                {
                    long checkedBoot = AdminSetupGuide.BootFrom(values);
                    bool celebrate = followedGuide && wasNotApplied && !CancelRequested && !ClosingAfterOperation &&
                        SystemSettingsPresentation.Match("admin", values) == SystemSettingMatch.Applied;
                    if (offer) currentGuide.AwaitRestart(checkedBoot != 0 ? checkedBoot : beforeBoot, celebrate);
                    else currentGuide.VerifiedWithoutRestart(celebrate);
                }
                Activity.Text = confirmed ? "Настройки подтверждены." : "Результат не подтверждён полностью — проверь журнал.";
                string maximum;
                if (!confirmed && !defaults && group == "power" && values.TryGetValue("power.Maximum", out maximum) && maximum == "1")
                    Activity.Text = "Схема производительности активна. Подробности неполного применения в журнале.";
                if (confirmed && !defaults && group == "power")
                    Activity.Text = "Схема производительности активна. Сведения об Ethernet — в журнале.";
                if (confirmed && offer) Activity.Text = "Настройки записаны. Требуется перезагрузка.";
                if (confirmed && group == "kiosk" && !defaults)
                    Activity.Text = "Настройки КСО записаны. Проверь жесты на КСО" + (offer ? " после перезагрузки." : ".");
                OperationView.FinishOperation(Activity.Text, success:confirmed, failed:!confirmed);
                offer = offer && confirmed && group == "admin";
            }
            catch (OperationCanceledException) { FinishCancellation(); }
            catch(Exception ex){if(!IsDisposed){Log("Операция не подтверждена. "+SystemSettingsPresentation.JournalError(group,ex.Message));Activity.Text="Не выполнено полностью — проверь журнал.";OperationView.FinishOperation(Activity.Text,failed:true);}}
            finally
            {
                Lock(false);
                if (currentGuide != null) guideRefresh = currentGuide.EndWrite();
            }
            await guideRefresh;
            if (offer && !CancelRequested && StillInSettings(navigation)) await Restart();
        }
        private void FinishCancellation()
        {
            if (IsDisposed) return;
            Activity.Text = "Оставшиеся шаги отменены. Выполненные настройки сохранены.";
            Log(Activity.Text);
            OperationView.FinishOperation(Activity.Text, cancelled:true);
        }

        private async Task ApplyAll(bool rollback)
        {
            if (Busy || preview || wallpaperOpen) return;
            var plan=BatchPlan(rollback);
            if(plan.Length==0)return;
            var groups=plan.Where(g=>g!="desktop").ToArray();
            string prompt=rollback ? RollbackPrompt(plan) : "Применить настройки?\r\n"+
                String.Join("\r\n",plan.Select(g=>"• "+Settings.First(x=>x[0]==g)[1]))+
                "\r\n\r\nСуперадминистратор, КСО и сертификаты изменяются отдельно.";
            if(!rollback && plan.Contains("power")) prompt+="\r\nВозможен короткий перерыв связи Ethernet.";
            if(!rollback && plan.Contains("folders")) prompt+="\r\nПользователи получат полный доступ, включая замену программ.";
            if (BrandMessageBox.Show(this,prompt,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            Lock(true);
            try
            {
                Log((rollback?"Откат: ":"Применение: ")+String.Join(", ",plan.Select(g=>Settings.First(x=>x[0]==g)[1])));
                var steps = groups.Select(group => new[] { "initial-settings", (rollback ? "defaults:" : "apply:") + group, "" }).ToList();
                steps.Add(new[] { "initial-settings", "query:all", "" });
                int completed = 0;
                var results = await ExecuteAll(steps, result =>
                {
                    if (completed < groups.Length)
                    {
                        string group = groups[completed];
                        var note = WindowsComponents.Parse(result.Message);
                        string detail;
                        if (!LibraryPlan.Success(result.ExitCode)) detail = SystemSettingsPresentation.JournalError(group, result.Message);
                        else if (!note.TryGetValue("Ethernet", out detail)) detail = "Команда выполнена. Проверяем состояние после очереди.";
                        Log(Settings.First(item => item[0] == group)[1] + ". " + detail);
                    }
                    completed++;
                });
                if (CancelRequested) throw new OperationCanceledException();
                if(results.Count!=steps.Count || !LibraryPlan.Success(results.Last().ExitCode))
                {
                    foreach(DataGridViewRow row in grid.Rows)
                        if(groups.Contains(Convert.ToString(row.Tag)))ClearUnverifiedRow(row);
                    throw new InvalidOperationException("Проверка очереди не завершена. Нажми «Проверить всё».");
                }
                var verification = results.Last();
                bool confirmed = true;
                var state = WindowsComponents.Parse(verification.Message);
                int screenIndex=Array.IndexOf(groups,"smartscreen");
                string failure = screenIndex>=0 && LibraryPlan.Success(results[screenIndex].ExitCode)
                    ? await Task.Run(() => ChangeOpeningWarning(rollback)) : null;
                if (IsDisposed) return;
                if (CancelRequested) throw new OperationCanceledException();
                if (failure != null) { confirmed = false; Log("Предупреждение при открытии программ. " + failure); }
                foreach (var value in await Task.Run(() => AttachmentWarningSettings.Query())) state[value.Key] = value.Value;
                foreach (var value in InitialSystemSettings.QueryCurrentUserSetting("desktop")) state[value.Key]=value.Value;
                ShowStateValues(state, includeFolders: true);
                for (int i = 0; i < groups.Length && i < results.Count; i++)
                {
                    string group = groups[i];
                    var issues = SystemSettingsPresentation.Unconfirmed(group,rollback,WindowsComponents.Parse(results[i].Message),state).ToArray();
                    foreach (string issue in issues) Log(Settings.First(item => item[0] == group)[1] + ". " + issue);
                    confirmed &= LibraryPlan.Success(results[i].ExitCode) && !state.ContainsKey(group + ".Error") && issues.Length == 0;
                }
                if (CancelRequested) throw new OperationCanceledException();
                if(plan.Contains("desktop")) try
                {
                    DesktopComputerIcon.Change(!rollback);
                    var desktop=InitialSystemSettings.QueryCurrentUserSetting("desktop");
                    confirmed &= SystemSettingsPresentation.Match("desktop",desktop)==(rollback?SystemSettingMatch.NotApplied:SystemSettingMatch.Applied);
                    ShowRowState(grid.Rows.Cast<DataGridViewRow>().First(row => Convert.ToString(row.Tag) == "desktop"),
                        desktop);
                }
                catch (Exception error) { confirmed = false; Log("Значок «Этот компьютер». " + error.Message); }
                Activity.Text = confirmed ? (rollback ? "Откат настроек подтверждён." : "Настройки применены.")
                    : "Часть настроек не подтверждена. Подробности в журнале.";
                OperationView.FinishOperation(Activity.Text, success:confirmed, failed:!confirmed);
            }
            catch (OperationCanceledException) { FinishCancellation(); }
            catch (Exception error)
            {
                if (!IsDisposed)
                {
                    Log("Очередь настроек прервана. " + error.Message);
                    Activity.Text = "Очередь не завершена. Подробности в журнале.";
                    OperationView.FinishOperation(Activity.Text, failed:true);
                }
            }
            finally { Lock(false); }
        }

        protected override void Dispose(bool disposing){base.Dispose(disposing);if(disposing)headerFont.Dispose();}
    }
}
