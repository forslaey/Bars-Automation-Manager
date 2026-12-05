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
            internal bool Available;
        }

        readonly Form owner;
        readonly ServiceGrid grid = new ServiceGrid();
        readonly LibraryGridScrollBar scroll = new LibraryGridScrollBar();
        readonly JournalTextBox journal = new JournalTextBox { Multiline = true, ReadOnly = true };
        readonly BrandButton run, scan, download, prepare, back, close, showJournal;
        readonly Label installed;
        readonly ModuleJournalPopup liveJournal;
        ThemePalette colors;
        bool showExtractionProgress;
        internal TableLayoutPanel Heading { get; private set; }
        readonly DownloadProgressView extractionProgress=new DownloadProgressView{AccessibleName="Ход распаковки",Visible=false};
        internal bool Busy { get; private set; }
        private SqlKeysForm keysWindow;
        bool closeWhenFinished, extracting;
        System.Threading.CancellationTokenSource operation;
        internal bool CanClose(bool exitConfirmed)
        {
            if (!Busy) return true;
            if (operation != null) operation.Cancel();
            if (!extracting) return true;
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
            foreach (int height in new[] { 52, 32, 0, 54 }) RowStyles.Add(new RowStyle(SizeType.Absolute, height));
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
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Набор", FillWeight = 39, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Шаг установки", FillWeight = 41, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Состояние", FillWeight = 20, SortMode = DataGridViewColumnSortMode.NotSortable });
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
            prepare = NewButton("Подготовить свой набор");
            run = NewButton("Запустить мастер установки", true);
            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
            ModuleNavigation.StandardFooter(actions, scan, download, run);
            Controls.Add(actions, 0, 2);
            installed = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            Controls.Add(installed, 0, 3);
            extractionProgress.Dock = DockStyle.Fill;
            extractionProgress.Margin = Padding.Empty;
            Controls.Add(extractionProgress, 0, 4);
            SizeChanged += delegate { FitExtractionProgress(); };
            DpiChangedAfterParent += delegate { FitExtractionProgress(); };
            liveJournal = new ModuleJournalPopup(owner, journal, () => colors);
            showJournal = NewButton("Показать журнал");
            showJournal.Click += delegate { liveJournal.Show(); };
            back = NewButton("В меню");
            close = NewButton("Закрыть");
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 10, 0, 0) };
            ModuleNavigation.RightAlignedFooterWithWideFirst(footer, 70, prepare, showJournal, back, close);
            Controls.Add(footer, 0, 5);

            grid.SelectionChanged += delegate { UpdateActions(); };
            scan.Click += async delegate { await RefreshLocal(softwareFolder()); };
            download.Click += async delegate
            {
                string folder = softwareFolder();
                string root = String.IsNullOrEmpty(folder) ? BundleFolders.DefaultRoot : Path.GetDirectoryName(folder);
                using (var dialog = new BundleDownloadForm(root, sqlOnly: true))
                {
                    await ModuleNavigation.ShowOwnedAsync(owner, dialog);
                    if (!IsDisposed && dialog.RootAccepted) selectedSoftwareFolder = Path.Combine(dialog.LibraryRoot, "_soft");
                }
                if (!IsDisposed) await RefreshLocal(softwareFolder());
            };
            prepare.Click += async delegate { Prepare(softwareFolder()); await RefreshLocal(softwareFolder()); };
            run.Click += async delegate { if(extracting){operation.Cancel();return;}await RunSelected(); };
            back.Click += delegate { returnToPrograms(); };
            close.Click += delegate { owner.Close(); };
            ApplyTheme(palette);
            UpdateActions();
        }

        string selectedSoftwareFolder;
        static BrandButton NewButton(string text, bool primary = false) { return new BrandButton { Text = text, Primary = primary }; }
        void Log(string text) { if(IsDisposed)return;journal.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + Environment.NewLine); }
        Item SelectedItem { get { return grid.CurrentRow == null ? null : grid.CurrentRow.Tag as Item; } }
        void UpdateActions()
        {
            if (scan == null) return;
            scan.Enabled = download.Enabled = prepare.Enabled = back.Enabled = !Busy;
            var item = SelectedItem;
            run.Text=item!=null&&item.Step!=null&&SqlInstallPackages.IsArchive(item.Step.file)?"Распаковать комплект":"Запустить мастер установки";
            if(extracting){run.Text="Отменить распаковку";run.Enabled=true;return;}
            run.Enabled = !Busy && item != null && item.Step != null && item.Available;
        }

        internal void ApplyTheme(ThemePalette palette)
        {
            colors = palette;
            BackColor = palette.Canvas; ForeColor = palette.Text;
            foreach (var button in new[] { run, scan, download, prepare, back, close, showJournal }) button.Palette = palette;
            installed.ForeColor = palette.Text;
            grid.BackgroundColor = palette.Canvas; grid.GridColor = palette.Border;
            grid.DefaultCellStyle.BackColor = palette.Surface; grid.DefaultCellStyle.ForeColor = palette.Text;
            grid.DefaultCellStyle.SelectionBackColor = palette.Selection; grid.DefaultCellStyle.SelectionForeColor = palette.SelectionText;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = palette.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = palette.Text;
            scroll.Palette = palette;extractionProgress.Palette=palette;extractionProgress.Invalidate();
            liveJournal.ApplyTheme();
            Invalidate(true);
        }

        string SqlRoot(string software)
        {
            return Path.Combine(selectedSoftwareFolder ?? software ?? Path.Combine(BundleFolders.DefaultRoot, "_soft"), "_SQL");
        }

        internal async Task RefreshLocal(string software)
        {
            if (Busy) return;
            Busy = true;
            UpdateActions();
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
                                found.Add(Tuple.Create(new Item {Folder=folder,Step=step,Available=available},available?"Файл на месте":"Нет файла"));
                            }
                        }
                        catch(OperationCanceledException){throw;}
                        catch (Exception ex) { found.Add(Tuple.Create(new Item { Folder = folder }, ex.Message)); }
                    }
                    return found;
                });
                if (IsDisposed||token.IsCancellationRequested) return;
                grid.Rows.Clear();
                foreach (var row in rows)
                {
                    var item = row.Item1;
                    int index = grid.Rows.Add(Path.GetFileName(item.Folder), item.Step == null ? "" : item.Step.label, row.Item2);
                    grid.Rows[index].Tag = item;
                }
                installed.Text = await ReadInstalled();
                if (!IsDisposed) Log("Папка SQL: " + root + ". Найдено строк: " + rows.Count + ".");
            }
            catch(OperationCanceledException){}
            catch (Exception ex) { if (!IsDisposed) Log("Не удалось проверить наборы. " + ex.Message); }
            finally { operation.Dispose();operation=null;Busy=false;if(!IsDisposed)UpdateActions(); }
        }

        async Task<string> ReadInstalled()
        {
            var current = await Task.Run(() => SqlInstallPackages.Installed());
            string text = current.Length == 0 ? "SQL Server и SSMS в системе не обнаружены." : "В системе: " + String.Join("; ", current);
            if (!IsDisposed) Log(text);
            return text;
        }

        void Prepare(string software)
        {
            try
            {
                string folder = SelectedItem == null ? SqlRoot(software) : SelectedItem.Folder;
                if (SelectedItem == null)
                {
                    using (var picker = new FolderBrowserDialog { Description = "Выбери папку с установщиками SQL", SelectedPath = BundleFolders.PickerStart(folder), ShowNewFolderButton = false })
                    {
                        if (ScopedDialogs.Show(owner, picker) != DialogResult.OK) return;
                        folder = picker.SelectedPath;
                    }
                }
                var steps = new List<SqlInstallStep>();
                while (true)
                {
                    using (var picker = new OpenFileDialog { Title = "Выбери установщик для шага " + (steps.Count + 1), InitialDirectory = folder, Filter = "Установщики и комплекты (*.exe;*.iso;*.zip)|*.exe;*.iso;*.zip" })
                    {
                        if (ScopedDialogs.Show(owner, picker) != DialogResult.OK) return;
                        string prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                        if (!picker.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Установщик должен находиться внутри папки набора.");
                        string relative = picker.FileName.Substring(prefix.Length);
                        SqlInstallPackages.Resolve(folder, relative);
                        steps.Add(new SqlInstallStep { file = relative, label = Path.GetFileNameWithoutExtension(relative) });
                    }
                    if (BrandMessageBox.Show(owner, "Добавить ещё один шаг? Выбери «Нет», чтобы сохранить манифест.", "Подготовить набор", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) break;
                }
                SqlInstallPackages.Save(folder, steps.ToArray());
                Log("Манифест сохранён: " + Path.Combine(folder, SqlInstallPackages.ManifestName) + ".");
            }
            catch (Exception ex) { Log("Не удалось подготовить набор. " + ex.Message); }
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
                        keys = await Task.Run(() =>
                        {
                            string file = SqlInstallPackages.KeyFile(item.Folder, path);
                            return file == null ? null : SqlInstallPackages.ReadKeys(file);
                        });
                    }
                    catch (Exception error) { Log("Не удалось прочитать файл ключей. " + error.Message); }
                    SqlInstallPackages.LaunchResult started = await Task.Run(() => SqlInstallPackages.Run(path, token));
                    if (IsDisposed || owner.IsDisposed) return;
                    Log("Мастер запущен. Продолжи установку в его окне.");
                    if (started.MountedImage != null) Log("Образ подключён для мастера. После завершения его можно извлечь в Проводнике.");
                    if (started.StagingDirectory != null)
                        Log("Мастер использует короткий путь " + started.StagingDirectory + ". Файлы нужны до конца установки.");
                    if (!String.IsNullOrWhiteSpace(keys)) ShowKeys(item.Folder, keys);
                    else if (SqlInstallPackages.ShowsKeys(item.Folder, path))
                        Log("В наборе не найден читаемый файл ключей установки.");
                }
            }
            catch(OperationCanceledException){if(!IsDisposed){if(archive)FinishExtraction("Распаковка отменена.",cancelled:true);Log("Действие отменено.");}}
            catch (Exception ex) { if(!IsDisposed){if(archive)FinishExtraction("Не удалось распаковать комплект.",failed:true);Log("Не удалось завершить шаг. " + ex.Message);} }
            finally { operation.Dispose();operation=null;extracting=false;Busy=false;if(!IsDisposed)UpdateActions(); }
            if(closeWhenFinished&&!owner.IsDisposed){owner.Close();return;}
            if(archive&&!IsDisposed)await RefreshLocal(Path.GetDirectoryName(Path.GetDirectoryName(item.Folder)));
        }
    }
}
