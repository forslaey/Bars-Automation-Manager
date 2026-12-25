using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class SqlManagerPage : TableLayoutPanel
    {
        sealed class Item
        {
            internal string Folder;
            internal SqlInstallStep Step;
            internal bool Available, Update;
        }

        readonly Form owner;
        readonly ServiceGrid grid = new ServiceGrid();
        readonly LibraryGridScrollBar scroll = new LibraryGridScrollBar();
        readonly JournalTextBox journal = new JournalTextBox { FollowUpdates = true, Multiline = true, ReadOnly = true };
        readonly BrandButton run, scan, download, back, close, showJournal;
        readonly Label installed;
        readonly Font installedFont;
        readonly ModuleJournalPopup liveJournal;
        ThemePalette colors;
        bool showExtractionProgress, installedFound;
        internal TableLayoutPanel Heading { get; private set; }
        readonly DownloadProgressView extractionProgress=new DownloadProgressView{AccessibleName="Ход распаковки",Visible=false};
        internal bool Busy { get; private set; }
        internal bool WizardRunning { get { return wizardRunning; } }
        private SqlKeysForm keysWindow;
        bool closeWhenFinished, extracting, preparingIso, wizardRunning;
        System.Threading.CancellationTokenSource operation;
        internal bool CanClose(bool exitConfirmed)
        {
            if (!Busy) return true;
            if (wizardRunning)
            {
                closeWhenFinished = true;
                Log("Окно закроется после завершения мастера установки.");
                return false;
            }
            if (operation != null) operation.Cancel();
            if (!extracting && !preparingIso) return true;
            closeWhenFinished = true;
            return false;
        }

        internal SqlManagerPage(Form owner, Func<string> softwareFolder, Action returnToPrograms, ThemePalette palette)
        {
            this.owner = owner;
            Font=owner.Font;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            ColumnCount = 1;
            RowCount = 6;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            int buttonRow = ModuleNavigation.FooterButtonHeight + ModuleNavigation.ActionGap;
            foreach (int height in new[] { buttonRow, 30, 0, buttonRow }) RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            Heading = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
            Heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Heading.Controls.Add(ModuleHeadingStyle.Create("SQL Server и SSMS", true), 0, 0);
            Controls.Add(Heading, 0, 0);

            var slot = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            grid.Dock = DockStyle.Fill;
            grid.Margin = Padding.Empty;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.Single;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.RowHeadersVisible = false;
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            grid.ColumnHeadersHeight = 38;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersDefaultCellStyle.Font=new Font(Font,FontStyle.Bold);
            grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.DefaultCellStyle.Padding = new Padding(6, 4, 6, 4);
            grid.ScrollBars = ScrollBars.None;
            grid.TouchScrollingEnabled = true;
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Выпуск", FillWeight = ReleaseWeight, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Имя пакета", FillWeight = PackageWeight, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Состояние", FillWeight = 100 - ReleaseWeight - PackageWeight, SortMode = DataGridViewColumnSortMode.NotSortable });
            TableIcons.Attach(grid, 0, row => TableIcons.SqlPackage(row.Cells[0].Value as string));
            grid.CellFormatting += FormatPackageCell;
            grid.SizeChanged += delegate { FitReleaseColumn(); };
            grid.HandleCreated += delegate { FitReleaseColumn(); };
            grid.ColumnWidthChanged += delegate { if (grid.Rows.Count > 0) grid.AutoResizeRows(); };
            scroll.Dock = DockStyle.Right;
            scroll.Width = 14;
            scroll.AlignToRows = true;
            scroll.AutoHideWhenUnused = true;
            scroll.Bind(grid);
            slot.Controls.Add(grid);
            slot.Controls.Add(scroll);
            Controls.Add(slot, 0, 1);
            scan = NewButton("Проверить локально");
            download = NewButton("Скачать наборы");
            run = NewButton("Запустить мастер установки", true);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, ModuleNavigation.ActionGap, 0, 0) };
            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                Margin = new Padding(0, 0, 0, ModuleNavigation.ActionGap) };
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var actionButtons = new[] { run, scan, download };
            for (int column = 0; column < actionButtons.Length; column++)
            {
                actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / actionButtons.Length));
                var button = actionButtons[column];
                button.Dock = DockStyle.Fill;
                button.Margin = new Padding(0, 0, column == actionButtons.Length - 1 ? 0 : ModuleNavigation.ActionGap, 0);
                actions.Controls.Add(button, column, 0);
            }
            Controls.Add(actions, 0, 2);
            bool fitPending = false;
            Action fitActions = delegate
            {
                if (fitPending || !IsHandleCreated || IsDisposed) return;
                fitPending = true;
                BeginInvoke((MethodInvoker)delegate
                {
                    fitPending = false;
                    if (IsDisposed || Disposing || actions.ClientSize.Width == 0) return;
                    using (var graphics = actions.CreateGraphics())
                    {
                        int standard = (int)Math.Round(ModuleNavigation.FooterButtonHeight * graphics.DpiY / 96F);
                        int height = Math.Max(standard, actionButtons.Max(button => button.MeasureCaptionHeight(graphics)));
                        int gap = actions.Margin.Bottom;
                        int required = height + gap;
                        if (RowStyles[2].Height != required) RowStyles[2].Height = required;
                        int footerHeight = standard + gap;
                        if (RowStyles[5].Height != footerHeight) RowStyles[5].Height = footerHeight;
                        if (footer.Margin.Top != gap) footer.Margin = new Padding(0, gap, 0, 0);
                    }
                });
            };
            actions.Layout += delegate { fitActions(); };
            actions.HandleCreated += delegate { fitActions(); };
            run.TextChanged += delegate { fitActions(); };
            DpiChangedAfterParent += delegate { fitActions(); };
            installed = new HoverFreeLabel { Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, Font = new Font(Font, FontStyle.Bold) };
            installedFont = installed.Font;
            Controls.Add(installed, 0, 3);
            extractionProgress.Dock = DockStyle.Fill;
            extractionProgress.Margin = Padding.Empty;
            Controls.Add(extractionProgress, 0, 4);
            SizeChanged += delegate { FitExtractionProgress(); };
            DpiChangedAfterParent += delegate { FitExtractionProgress(); };
            liveJournal = new ModuleJournalPopup(owner, journal, () => colors);
            showJournal = NewButton("Журнал");
            showJournal.Click += delegate { liveJournal.Show(); };
            back = NewButton("В меню");
            close = NewButton("Закрыть");
            ModuleNavigation.RightAlignedFooter(footer, showJournal, back, close);
            Controls.Add(footer, 0, 5);

            grid.SelectionChanged += delegate { UpdateActions(); };
            scan.Click += async delegate { await RefreshLocal(softwareFolder()); };
            download.Click += async delegate
            {
                if (Busy) return;
                string folder = softwareFolder();
                string root = String.IsNullOrEmpty(folder) ? BundleFolders.DefaultRoot : Path.GetDirectoryName(folder);
                using (var dialog = new BundleDownloadForm(root, sqlOnly: true))
                {
                    await ModuleNavigation.ShowOwnedAsync(owner, dialog);
                    if (!IsDisposed && dialog.RootAccepted) selectedSoftwareFolder = Path.Combine(dialog.LibraryRoot, "_soft");
                }
                if (!IsDisposed) await RefreshLocal(softwareFolder());
            };
            run.Click += async delegate { if(extracting || preparingIso){operation.Cancel();UpdateActions();return;}await RunSelected(); };
            back.Click += delegate { returnToPrograms(); };
            close.Click += delegate { owner.Close(); };
            ApplyTheme(palette);
            UpdateActions();
        }

        string selectedSoftwareFolder;
        static BrandButton NewButton(string text, bool primary = false) { return new BrandButton { Text = text, Primary = primary }; }
        void Log(string text) { if(IsDisposed)return;ApplicationJournal.Event("SQL Server и SSMS","sql.log",text);journal.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + Environment.NewLine); }
        Item SelectedItem { get { return grid.CurrentRow == null ? null : grid.CurrentRow.Tag as Item; } }
        void UpdateActions()
        {
            if (IsDisposed || scan == null) return;
            scan.Enabled = download.Enabled = !Busy;
            back.Enabled = !Busy || wizardRunning;
            var item = SelectedItem;
            run.Text=item!=null&&item.Step!=null&&SqlInstallPackages.IsArchive(item.Step.file)?"Распаковать комплект":"Запустить мастер установки";
            if(preparingIso){run.Text="Отменить подготовку";run.Enabled=operation!=null && !operation.IsCancellationRequested;return;}
            if(extracting){run.Text="Отменить распаковку";run.Enabled=true;return;}
            run.Enabled = !Busy && item != null && item.Step != null && item.Available;
        }

        internal void ApplyTheme(ThemePalette palette)
        {
            colors = palette;
            BackColor = palette.Canvas; ForeColor = palette.Text;
            foreach (var button in new[] { run, scan, download, back, close, showJournal }) button.Palette = palette;
            installed.ForeColor = installedFound ? palette.Good : palette.Text;
            grid.BackgroundColor = palette.Canvas; grid.GridColor = palette.Border;
            grid.DefaultCellStyle.BackColor = palette.Surface; grid.DefaultCellStyle.ForeColor = palette.Text;
            grid.DefaultCellStyle.SelectionBackColor = palette.RowSelection; grid.DefaultCellStyle.SelectionForeColor = palette.Text;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = palette.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = palette.Text;
            foreach (DataGridViewRow row in grid.Rows) StyleAvailability(row);
            scroll.Palette = palette;extractionProgress.Palette=palette;extractionProgress.Invalidate();
            liveJournal.ApplyTheme();
            Invalidate(true);
        }

        private float releaseColumnDpi = 96f;
        private const int CellWrapInset = 8;
        private const float ReleaseWeight = 36, PackageWeight = 46;

        private void FitReleaseColumn()
        {
            if (!grid.IsHandleCreated || grid.ClientSize.Width <= 0) return;
            using (var graphics = grid.CreateGraphics())
            {
                releaseColumnDpi = graphics.DpiX;
                var style = grid.DefaultCellStyle;
                var padding = TableIcons.TextPadding(style.Padding, releaseColumnDpi);
                var font = style.Font ?? grid.Font;
                int lineWidth = TextRenderer.MeasureText("Management Studio", font, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                int required = lineWidth + padding.Horizontal + CellWrapInset + 2;
                // Borrow only the width needed for the name and keep the status column's share.
                float release = Math.Max(ReleaseWeight, Math.Min(43, 100f * required / grid.ClientSize.Width));
                float package = ReleaseWeight + PackageWeight - release;
                if (Math.Abs(grid.Columns[0].FillWeight - release) > .01f) grid.Columns[0].FillWeight = release;
                if (Math.Abs(grid.Columns[1].FillWeight - package) > .01f) grid.Columns[1].FillWeight = package;
            }
        }

        private void FormatPackageCell(object sender, DataGridViewCellFormattingEventArgs args)
        {
            var value = args.Value as string;
            if (args.RowIndex < 0 || args.ColumnIndex < 0 || args.ColumnIndex > 1 || String.IsNullOrEmpty(value)) return;
            if (args.ColumnIndex == 0 && TableIcons.SqlPackage(value) != TableIcon.None)
                args.CellStyle.Padding = TableIcons.TextPadding(args.CellStyle.Padding, releaseColumnDpi);
            int width = Math.Max(1, grid.Columns[args.ColumnIndex].Width - args.CellStyle.Padding.Horizontal - CellWrapInset);
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            var font = args.CellStyle.Font ?? grid.Font;
            if (TextRenderer.MeasureText(value, font, Size.Empty, flags).Width <= width) return;
            var lines = new List<string>();
            while (TextRenderer.MeasureText(value, font, Size.Empty, flags).Width > width && value.Length > 1)
            {
                int count = 1, preferred = 0;
                while (count < value.Length && TextRenderer.MeasureText(value.Substring(0, count + 1), font,
                    Size.Empty, flags).Width <= width)
                {
                    if (" -_.".IndexOf(value[count - 1]) >= 0) preferred = count;
                    count++;
                }
                if (preferred >= count / 2 && preferred > 0) count = preferred;
                lines.Add(value.Substring(0, count).TrimEnd());
                value = value.Substring(count).TrimStart();
            }
            lines.Add(value);
            args.Value = String.Join(Environment.NewLine, lines);
            args.FormattingApplied = true;
        }

        private void StyleAvailability(DataGridViewRow row)
        {
            var item = row.Tag as Item;
            if (item == null) return;
            TableRowStatus.Apply(row, 2, colors, item.Available ? RowStatusTone.Ready : RowStatusTone.Unavailable);
            if (!item.Update) return;
            row.DefaultCellStyle.BackColor = BrandMotion.Mix(colors.Surface, colors.Warning, colors.Dark ? .13F : .10F);
            row.DefaultCellStyle.SelectionBackColor = BrandMotion.Mix(colors.RowSelection, colors.Warning, colors.Dark ? .20F : .14F);
            row.Cells[1].Style.ForeColor = row.Cells[1].Style.SelectionForeColor = colors.Warning;
        }

        string SqlRoot(string software)
        {
            return Path.Combine(selectedSoftwareFolder ?? software ?? Path.Combine(BundleFolders.DefaultRoot, "_soft"), "_SQL");
        }

        internal async Task RefreshLocal(string software)
        {
            if (Busy) return;
            Busy = true;
            var waiting = new DelayedOperationFeedback(UpdateActions);
            string root = SqlRoot(software);
            operation=new System.Threading.CancellationTokenSource();
            var token=operation.Token;
            try
            {
                var rows = await Task.Run(() =>
                {
                    var found = new List<Tuple<Item, string>>();
                    var catalog=SqlInstallPackages.ExpectedFiles();
                    if (Directory.Exists(WindowsFilePath.ForIo(root))) foreach (string folder in WindowsFilePath.Directories(root).OrderBy(path => path))
                    {
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            var steps = SqlInstallPackages.Read(folder,catalog);
                            if (steps.Length == 0) found.Add(Tuple.Create(new Item { Folder = folder }, "Нет установщика или комплекта"));
                            foreach (var step in steps)
                                {
                                bool available=File.Exists(WindowsFilePath.ForIo(SqlInstallPackages.Resolve(folder,step.file)));
                                found.Add(Tuple.Create(new Item { Folder = folder, Step = step, Available = available,
                                    Update = SqlInstallPackages.IsUpdate(step.file) }, available ? "Файл на месте" : "Нет файла"));
                            }
                        }
                        catch(OperationCanceledException){throw;}
                        catch (Exception ex) { found.Add(Tuple.Create(new Item { Folder = folder }, ex.Message)); }
                    }
                    return found;
                });
                if (IsDisposed||token.IsCancellationRequested) return;
                using (grid.BatchUpdate())
                {
                    grid.Rows.Clear();
                    foreach (var row in rows)
                    {
                        var item = row.Item1;
                        string fileName = item.Step == null ? "" : Path.GetFileName(item.Step.file);
                        string package = item.Step == null ? "" : fileName + (item.Update ? " / Пакет обновления" : " / Основной пакет");
                        int index = grid.Rows.Add(Path.GetFileName(item.Folder), package, row.Item2);
                        grid.Rows[index].Tag = item;
                        grid.Rows[index].Cells[0].ToolTipText = Path.GetFileName(item.Folder);
                        grid.Rows[index].Cells[1].ToolTipText = package;
                        StyleAvailability(grid.Rows[index]);
                    }
                    grid.AutoResizeRows();
                }
                var installedVersions = await Task.Run(() => SqlInstallPackages.Installed());
                if (IsDisposed || token.IsCancellationRequested) return;
                ShowInstalled(installedVersions);
                if (!IsDisposed) Log("Папка SQL: " + root + ". Найдено строк: " + rows.Count + ".");
            }
            catch(OperationCanceledException){}
            catch (Exception ex) { if (!IsDisposed) Log("Не удалось проверить наборы. " + ex.Message); }
            finally { waiting.Dispose();operation.Dispose();operation=null;Busy=false;if(!IsDisposed)UpdateActions(); }
        }

        private void ShowInstalled(string[] versions)
        {
            installedFound = versions.Length != 0;
            installed.Text = installedFound ? "В системе: " + String.Join("; ", versions) : "SQL Server и SSMS в системе не обнаружены.";
            installed.ForeColor = installedFound ? colors.Good : colors.Text;
            Log(installed.Text);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && installedFont != null) installedFont.Dispose();
        }

        void FinishExtraction(string text,bool success=false,bool failed=false,bool cancelled=false)
        {
            var last=extractionProgress.Snapshot;
            extractionProgress.Report(new TransferProgress{Key=last.Key,Stage=text,Bytes=last.Bytes,Total=last.Total,
                Complete=success,Failed=failed,Cancelled=cancelled,Active=false});
        }

        private void SetExtractionProgressVisible(bool visible)
        {
            showExtractionProgress = visible;
            FitExtractionProgress();
            extractionProgress.Visible = visible;
        }

        private void FitExtractionProgress()
        {
            float scale = DeviceDpi / 96F;
            bool compact = ClientSize.Height < 430 * scale;
            extractionProgress.InlineDetails = compact;
            int height = showExtractionProgress ? (int)Math.Round((compact ? 58 : 112) * scale) : 0;
            if (RowStyles[4].Height != height) RowStyles[4].Height = height;
        }

        private void ShowKeys(string folder, string keys)
        {
            if (keysWindow != null && !keysWindow.IsDisposed) keysWindow.Close();
            var dialog = new SqlKeysForm(colors, Path.GetFileName(folder), keys);
            keysWindow = dialog;
            dialog.FormClosed += delegate { if (keysWindow == dialog) keysWindow = null; };
            ModuleNavigation.CenterOwned(owner, dialog);
            dialog.Show();
        }

        async Task RunSelected()
        {
            var item = SelectedItem;
            if (Busy || item == null || item.Step == null) return;

            bool archive=SqlInstallPackages.IsArchive(item.Step.file);
            bool iso=String.Equals(Path.GetExtension(item.Step.file),".iso",StringComparison.OrdinalIgnoreCase);
            preparingIso=iso;
            SetExtractionProgressVisible(archive);
            string progressKey=Guid.NewGuid().ToString("N");
            if(archive)extractionProgress.Report(new TransferProgress{Key=progressKey,Stage="Подготавливаем распаковку…"});
            Busy = true;
            operation=new System.Threading.CancellationTokenSource();
            var token=operation.Token;
            UpdateActions();
            try
            {
                token.ThrowIfCancellationRequested();
                string path = await Task.Run(() => SqlInstallPackages.Resolve(item.Folder,item.Step.file));
                token.ThrowIfCancellationRequested();
                if(archive)
                {
                    extracting=true;UpdateActions();
                    Log("Распаковываем комплект: "+item.Step.label+"…");
                    string target=await Task.Run(()=>PackageZipExtraction.Extract(path,token,progress=>{progress.Key=progressKey;extractionProgress.Report(progress);if(progress.CleanupWarning)BeginInvoke((MethodInvoker)delegate{Log(progress.Stage);});},replace:true));
                    FinishExtraction("Комплект распакован.",success:true);
                    Log("Распаковано в "+target+".");
                }
                else
                {
                    Log("Запуск мастера: " + item.Step.label + ".");
                    string keys = null;
                    try
                    {
                        string file = await Task.Run(() => SqlInstallPackages.KeyFile(item.Folder, path));
                        if (file != null)
                        {
                            bool encrypted = Path.GetFileName(file).Equals(SqlKeyEnvelope.FileName, StringComparison.OrdinalIgnoreCase);
                            string master = encrypted ? WorkstationMasterPassword.Read() : null;
                            if (encrypted && master == null && !owner.IsDisposed && !token.IsCancellationRequested)
                            {
                                using (var settings = new WorkstationPasswordDialog(colors))
                                    ScopedDialogs.Show(owner, settings);
                                master = WorkstationMasterPassword.Read();
                            }
                            token.ThrowIfCancellationRequested();
                            if (!encrypted || master != null)
                                keys = await Task.Run(() => SqlInstallPackages.ReadKeys(file, master));
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error) { Log("Не удалось прочитать файл ключей. " + error.Message); }
                    await SqlInstallPackages.RunInInstallerQueue(async () =>
                    {
                        wizardRunning = !iso;
                        UpdateActions();
                        try
                        {
                            SqlInstallPackages.LaunchResult started = await Task.Run(() => SqlInstallPackages.Run(path, token, delegate {
                                if (!IsDisposed && IsHandleCreated) BeginInvoke((MethodInvoker)delegate {
                                    if (!Busy || IsDisposed) return;
                                    if (preparingIso) { preparingIso=false; wizardRunning=true; UpdateActions(); }
                                });
                            }));
                            preparingIso=false;
                            wizardRunning=true;
                            if(!IsDisposed) UpdateActions();
                            try
                            {
                                if (!IsDisposed && !owner.IsDisposed)
                                {
                                    Log("Мастер запущен. Продолжи установку в его окне.");
                                    if (started.MountedImage != null)
                                        Log("Образ подключён для мастера. После завершения его можно извлечь в Проводнике.");
                                    if (started.StagingDirectory != null)
                                        Log("Мастер использует короткий путь " + started.StagingDirectory + ". Файлы нужны до конца установки.");
                                    if (!String.IsNullOrWhiteSpace(keys)) ShowKeys(item.Folder, keys);
                                    else if (SqlInstallPackages.ShowsKeys(item.Folder, path))
                                        Log("В наборе не найден читаемый файл ключей установки.");
                                }
                            }
                            catch (Exception error) { Log("Не удалось показать сведения мастера. " + error.Message); }
                            int exitCode = await started.Completion;
                            Log("Мастер завершился. Код выхода: " + exitCode + ".");
                        }
                        finally { wizardRunning = false; }
                    }, token, Log);
                }
            }
            catch(OperationCanceledException){if(!IsDisposed){if(archive)FinishExtraction("Распаковка отменена.",cancelled:true);Log("Действие отменено.");}}
            catch (Exception ex) { if(!IsDisposed){if(archive)FinishExtraction("Не удалось распаковать комплект.",failed:true);Log("Не удалось завершить шаг. " + ex.Message);} }
            finally { operation.Dispose();operation=null;extracting=false;preparingIso=false;Busy=false;if(!IsDisposed)UpdateActions(); }
            if(closeWhenFinished&&!owner.IsDisposed){owner.Close();return;}
            if(archive&&!IsDisposed)await RefreshLocal(Path.GetDirectoryName(Path.GetDirectoryName(item.Folder)));
        }
    }
}
