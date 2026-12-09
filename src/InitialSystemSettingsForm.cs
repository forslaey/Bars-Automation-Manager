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
        private const int SettingsButtonHeight = 46;
        private readonly bool preview;
        private bool kioskBackup, kioskAvailable=true, powerBackup, smartScreenBackup, firewallBackup;
        private int removableCertificates;
        private readonly ServiceGrid grid=new ServiceGrid();
        private readonly LibraryGridScrollBar gridScroll=new LibraryGridScrollBar();
        private readonly JournalTextBox journal=new JournalTextBox();
        private readonly BrandButton refresh,applyButton,standardButton,wallpaper,applyAll,rollbackAll,wifi,sqlBackup,cancelOperation;
        private readonly Func<string, Task<LibraryInstallResult>> querySettings;
        private Task settingsCheck = Task.CompletedTask;
        private bool wallpaperOpen, adminRestartPending, adminRowChosen;
        private readonly AdminSetupGuide adminGuide;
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

        // Current-user changes are handled separately in the same apply-all action.
        internal static readonly string[] BatchSystemGroups = { "passwords", "firewall", "smartscreen", "folders", "power" };
        internal InitialSystemSettingsForm(bool previewMode=false, Func<string, Task<LibraryInstallResult>> querySettings=null,
            Task<StartupSettingsSnapshot> startupSettings=null, AdminSetupGuide adminGuide=null)
            :base("Первичные системные настройки",new Size(1080,840))
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            preview = previewMode;
            this.adminGuide = adminGuide;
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
            sqlBackup = Button("Резервное копирование БД", false);
            sqlBackup.Click += delegate
            {
                if (Busy || ClosingAfterOperation) return;
                using (var dialog = new SqlBackupEditor(Colors.Dark, sampleDatabases: preview, allowScheduling: !preview))
                    ScopedDialogs.Show(this, dialog);
            };
            cancelOperation = Button("Отменить действие", false);
            cancelOperation.Click += delegate { RequestSettingsCancellation(); UpdateButtons(); };
            applyButton=Button("Применить",true);applyButton.Click+=async delegate{await Apply(SelectedGroup,false);};
            standardButton=Button("Откатить",false);standardButton.Click+=async delegate{await Apply(SelectedGroup,true);};
            refresh=Button("Проверить",false);refresh.Click+=async delegate{string group = SelectedGroup; if (!String.IsNullOrEmpty(group)) await Check(group);};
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
                        var warning = WallpaperForm.Preview(this, Colors, files, QueueWallpaperProfiles);
                        if (!IsDisposed && !String.IsNullOrEmpty(warning))
                        {
                            Log(warning);
                            BrandMessageBox.Show(this, warning, "Применить обои", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            ModuleNavigation.FooterWithHeight(generalActions, false, SettingsButtonHeight, wifi, sqlBackup, wallpaper, timeZone);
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
            Shown += delegate { scheduleRows(); };
            grid.SelectionChanged+=delegate{UpdateButtons();};grid.CurrentCellChanged+=delegate{UpdateButtons();};SetTheme(Colors.Dark,false);UpdateButtons();
            if (adminGuide != null) BindAdminGuide();
            Shown += async delegate
            {
                if (preview)
                    foreach (DataGridViewRow row in grid.Rows) row.Cells[2].Value = "Демонстрация. Настройка не проверена.";
                else if (startupSettings != null) await WaitForStartupSettings(startupSettings);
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
            bool opened = false;
            Shown += delegate { opened = true; };
            Activated += async delegate
            {
                changed();
                if (opened && !Busy && !preview) await adminGuide.Refresh();
            };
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
                for (int i = 0; i < 2; i++)
                    height = Math.Max(height, TextRenderer.MeasureText(Convert.ToString(row.Cells[i].Value), grid.Font,
                        new Size(Math.Max(1, grid.Columns[i].Width - (i == 0
                            ? TableIcons.TextPadding(grid.DefaultCellStyle.Padding, grid.DeviceDpi)
                            : grid.DefaultCellStyle.Padding).Horizontal - 4), Int32.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + grid.DefaultCellStyle.Padding.Vertical + 3);
            foreach (DataGridViewRow row in grid.Rows) if (row.Height != height) row.Height = height;
        }
        private void UpdateButtons()
        {
            if(applyButton==null)return;
            string group = SelectedGroup;
            bool selected = !Busy && !wallpaperOpen && group.Length != 0;
            refresh.Enabled = selected;
            applyAll.Enabled = rollbackAll.Enabled = !Busy && !wallpaperOpen;
            wifi.Enabled = sqlBackup.Enabled = !Busy && !wallpaperOpen && !ClosingAfterOperation;
            cancelOperation.Enabled = Busy && !CancelRequested;
            wallpaper.Enabled = !preview && !wallpaperOpen && (!Busy || Scanning) && !ClosingAfterOperation;
            standardButton.Enabled = selected && CanRollback(group);
            applyButton.Enabled = selected && (group != "kiosk" || kioskAvailable) &&
                (group != "certificates" || !Equals(grid.CurrentRow.Cells[2].Value, SystemSettingsPresentation.AllMintsifryCertificates));
        }

        private bool CanRollback(string group)
        {
            switch (group)
            {
                case "folders": return false;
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
            if (Equals(row.Tag, "certificates")) removableCertificates = 0;
            if (Equals(row.Tag, "smartscreen")) smartScreenBackup = false;
            if (Equals(row.Tag, "firewall")) firewallBackup = false;
            row.Cells[2].Value = "Проверка не выполнена";
            SetRowMatch(row, SystemSettingMatch.Unknown);
            if (adminGuide != null && Equals(row.Tag, "admin")) adminGuide.Observe(AdminSetupGuide.AdminValues(null), keepConfirmedOnFailure: true);
        }
        private void Lock(bool value){if(IsDisposed)return;if(value)CancelRequested=false;if(value&&!Scanning)OperationView.BeginOperation("Применяем настройки…");else if(!value&&(OperationView.Snapshot.Active||Scanning))OperationView.FinishOperation(CancelRequested?"Проверка отменена.":Activity.Text,cancelled:CancelRequested);Busy=value;Back.Enabled=!value||Scanning||ManagerApplicationContext.ActiveContext!=null;UpdateButtons();if(adminGuideAnimation!=null)adminGuideAnimation.Refresh();}
        protected override bool CancelSettingsOnClose { get { return true; } }

        private Task<string> QueueWallpaperProfiles(string path)
        {
            Log("Обои применены для текущего пользователя. Обновляем остальные профили в фоне.");
            UpdateWallpaperProfilesInBackground(path);
            return Task.FromResult(String.Empty);
        }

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
        private void Log(string text){if(IsDisposed)return;journal.AppendText(DateTime.Now.ToString("HH:mm:ss")+"  "+OperationMessage.FinishSentence(text)+Environment.NewLine);journal.SelectionStart=journal.TextLength;journal.ScrollToCaret();}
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
            if (!pending.IsCompleted)
            {
                Scanning = true;
                Lock(true);
                OperationView.BeginOperation("Проверяем настройки Windows…");
            }
            try
            {
                var snapshot = await pending;
                if (!IsDisposed && !CancelRequested) ShowStartupSettings(snapshot);
            }
            catch (Exception error)
            {
                if (IsDisposed || CancelRequested) return;
                Log("Не удалось получить результаты запуска. " + SystemSettingsPresentation.Error(error.Message));
                Activity.Text = "Проверка не завершена.";
                OperationView.FinishOperation(Activity.Text, failed: true);
            }
            finally
            {
                if (Scanning)
                {
                    Scanning = false;
                    Lock(false);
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
            Activity.Text = success ? "Проверка завершена при запуске." : "При запуске часть настроек не проверена. Подробности в журнале.";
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
            row.Cells[2].Value = group == "smartscreen" ? status :
                status.Replace("\\r", "").Replace("\\n", "; ").Replace("\r\n", "; ").Replace("\r", "; ").Replace("\n", "; ");
            SetRowMatch(row, group == "admin" && adminRestartPending
                ? SystemSettingMatch.Unknown : SystemSettingsPresentation.Match(group, values));
            Log(Settings.First(s => s[0] == group)[1] + ": " + status.Replace(Environment.NewLine, ". ").Replace("\n", ". "));
            if (values.TryGetValue(group + ".Error", out error)) Log(SystemSettingsPresentation.JournalError(group, error));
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

        private Task Check(string group = null)
        {
            if (Busy || preview || wallpaperOpen) return Task.CompletedTask;
            settingsCheck = CheckSettings(group);
            return settingsCheck;
        }

        private async Task CheckSettings(string group)
        {
            Scanning = true;
            Lock(true);
            var row = group == null ? null : grid.Rows.Cast<DataGridViewRow>().First(item => Convert.ToString(item.Tag) == group);
            string checking = row == null ? "Проверяем настройки Windows… Прошло " : "Проверяем выбранную настройку… Прошло ";
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            OperationView.BeginOperation(checking + "00:00:00", tasks: 0);
            var report = OperationView.OperationReporter;
            bool success = false;
            using (var clock = new Timer { Interval = 250 })
            {
                clock.Tick += delegate { if (!IsDisposed) report(checking + elapsed.Elapsed.ToString(@"hh\:mm\:ss")); };
                clock.Start();
                try
                {
                    if (group == "smartscreen")
                    {
                        var values = await ReadSmartScreen();
                        if (IsDisposed || CancelRequested) return;
                        ShowRowState(row, values);
                        success = !values.ContainsKey("smartscreen.Error") && !values.ContainsKey("attachments.Error");
                    }
                    else if (group == "desktop")
                    {
                        var values = await Task.Run(() => InitialSystemSettings.QueryCurrentUserSetting(group));
                        if (IsDisposed || CancelRequested) return;
                        ShowRowState(row, values);
                        success = !values.ContainsKey(group + ".Error");
                    }
                    else if (group == "certificates")
                    {
                        var result = await Task.Run(() => MintsifryCertificates.Run("query", null));
                        if (IsDisposed || CancelRequested) return;
                        var values = WindowsComponents.Parse(result.Message);
                        ShowRowState(row, values);
                        UpdateButtons();
                        success = !values.ContainsKey("certificates.Error");
                    }
                    else if (row == null)
                        success = await ReadOpeningSettings(() => checking = "Проверяем права папок… Прошло ");
                    else
                    {
                        LibraryInstallResult result;
                        using (PerformanceTrace.Begin("settings.scan.roundtrip"))
                            result = await (querySettings == null ? Execute("initial-settings", "query:" + group, "") : querySettings(group));
                        if (IsDisposed || CancelRequested) return;
                        ShowCheckedRow(row, group, result);
                        success = true;
                    }
                    if (IsDisposed || CancelRequested) return;
                    Activity.Text = success ? "Проверка завершена." : "Проверка не завершена.";
                }
                catch (Exception ex)
                {
                    if (IsDisposed || CancelRequested) return;
                    if (row == null)
                    {
                        foreach (DataGridViewRow item in grid.Rows) ClearUnverifiedRow(item);
                        Log("Не удалось проверить настройки. " + SystemSettingsPresentation.Error(ex.Message));
                    }
                    else ShowRowState(row, new Dictionary<string, string> { { group + ".Error", ex.Message } });
                    Activity.Text = "Проверка не завершена.";
                }
                finally
                {
                    Scanning = false;
                    if (!IsDisposed)
                    {
                        OperationView.FinishOperation(CancelRequested ? "Проверка отменена." : Activity.Text,
                            success: success, failed: !success && !CancelRequested, cancelled: CancelRequested);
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

        private async Task<bool> ReadOpeningSettings(Action indicateFolders)
        {
            if (querySettings != null) return await ReadOpeningSettings(querySettings, indicateFolders);
            using (var session = await Task.Run(() => LibrarySession.Start(() => CancelRequested)))
            {
                Session = session;
                try
                {
                    if (CancelRequested) session.Cancel();
                    return await ReadOpeningSettings(group => Task.Run(() =>
                        session.ExecuteSystem("initial-settings", "query:" + group, "", ignored => { })), indicateFolders);
                }
                finally { Session = null; }
            }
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
                ShowStateCore(fast.Message, includeFolders: false);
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

        private async Task Apply(string group,bool defaults)
        {
            if (Busy || preview || wallpaperOpen || string.IsNullOrEmpty(group) || (defaults && !CanRollback(group))) return;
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
                try
                {
                    DesktopComputerIcon.Change(!defaults);
                    ShowRowState(grid.Rows.Cast<DataGridViewRow>().First(row => Convert.ToString(row.Tag) == group),
                        new Dictionary<string, string> { { "desktop.Visible", defaults ? "0" : "1" } });
                }
                catch (Exception error) { Log("Не удалось изменить видимость значка «Этот компьютер». " + error.Message); }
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
            if(group=="folders")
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
                Log(Settings.First(s=>s[0]==group)[1]+": "+(defaults?((group=="kiosk"||group=="power"||group=="firewall")?"восстанавливаем прежние настройки…":"возвращаем стандартные настройки…"):"применяем выбранные настройки…"));
                var steps = new List<string[]>();
                if (group == "firewall") steps.Add(new[] { "initial-settings", "query:firewall", "" });
                steps.Add(new[] { "initial-settings", (defaults ? "defaults:" : "apply:") + group, "" });
                steps.Add(new[] { "initial-settings", "query:all", "" });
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
                var values = WindowsComponents.Parse(verification.Message);
                bool confirmed = applied && checkedState && !values.ContainsKey(group + ".Error");
                string ethernetNote;
                if (group == "power" && WindowsComponents.Parse(first.Message).TryGetValue("Ethernet", out ethernetNote))
                    Log(ethernetNote);
                if (checkedState) ShowState(verification.Message);
                else
                {
                    DataGridViewRow row = grid.Rows.Cast<DataGridViewRow>().First(item => Convert.ToString(item.Tag) == group);
                    ClearUnverifiedRow(row);
                    Log("Не удалось перепроверить настройки. " + SystemSettingsPresentation.Error(verification.Message));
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

        internal static string[] BatchRollbackGroups(bool firewall, bool power)
        {
            return BatchSystemGroups.Where(group => group != "folders" &&
                (group != "firewall" || firewall) && (group != "power" || power)).ToArray();
        }

        private async Task ApplyAll(bool rollback)
        {
            if (Busy || preview || wallpaperOpen) return;
            string prompt = rollback
                ? "Вернуть стандартные требования к локальным паролям, восстановить сохранённые настройки SmartScreen, брандмауэра, питания и предупреждений при открытии программ, скрыть значок «Этот компьютер»? Права папок и отдельно применяемые настройки сохранятся."
                : "Изменить требования к локальным паролям, брандмауэр и SmartScreen, выдать полный доступ к папкам Bars и DataKrat, " +
                "включить схему питания Барс, изменить предупреждение при открытии программ и показать значок «Этот компьютер»?\r\n\r\n" +
                "Во время настройки Ethernet сеть может ненадолго отключиться. Права суперадминистратора и сенсорный режим КСО применяются отдельно.";
            if (BrandMessageBox.Show(this,prompt,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            Lock(true);
            try
            {
                var groups = rollback ? BatchRollbackGroups(firewallBackup, powerBackup) : BatchSystemGroups;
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
                var verification = results.Last();
                bool confirmed = LibraryPlan.Success(verification.ExitCode);
                var state = WindowsComponents.Parse(verification.Message);
                string failure = await Task.Run(() => ChangeOpeningWarning(rollback));
                if (IsDisposed) return;
                if (CancelRequested) throw new OperationCanceledException();
                if (failure != null) { confirmed = false; Log("Предупреждение при открытии программ. " + failure); }
                foreach (var value in await Task.Run(() => AttachmentWarningSettings.Query())) state[value.Key] = value.Value;
                if (LibraryPlan.Success(verification.ExitCode)) ShowStateValues(state, includeFolders: true);
                else Log("Не удалось перепроверить настройки. " + SystemSettingsPresentation.Error(verification.Message));
                for (int i = 0; i < groups.Length; i++)
                {
                    string group = groups[i];
                    var issues = SystemSettingsPresentation.Unconfirmed(group,rollback,WindowsComponents.Parse(results[i].Message),state).ToArray();
                    foreach (string issue in issues) Log(Settings.First(item => item[0] == group)[1] + ". " + issue);
                    confirmed &= LibraryPlan.Success(results[i].ExitCode) && !state.ContainsKey(group + ".Error") && issues.Length == 0;
                }
                if (CancelRequested) throw new OperationCanceledException();
                try
                {
                    DesktopComputerIcon.Change(!rollback);
                    ShowRowState(grid.Rows.Cast<DataGridViewRow>().First(row => Convert.ToString(row.Tag) == "desktop"),
                        new Dictionary<string, string> { { "desktop.Visible", rollback ? "0" : "1" } });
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
