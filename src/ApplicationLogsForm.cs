using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class ApplicationLogsForm : ManagerModuleForm, IModuleOperation
    {
        private readonly ServiceGrid running = new ServiceGrid();
        private readonly LibraryGridScrollBar runningScroll = new LibraryGridScrollBar();
        private readonly BrandTextBox path = new BrandTextBox { Dock = DockStyle.Fill, ReadOnly = true, KeepCaretOnFocus = true, Margin = new Padding(0, 3, 0, 10) };
        private readonly Label status;
        private readonly BrandButton collect, cancel, refresh;
        private CancellationTokenSource archive, discovery;
        private LogSource source;
        private string searchRoot;

        internal sealed class LogSource
        {
            internal readonly string Path, Name, Logs;
            internal readonly bool Available;

            internal LogSource(string path, string name, string logs, bool available)
            {
                Path = path;
                Name = name;
                Logs = logs;
                Available = available;
            }
        }

        internal ApplicationLogsForm() : base("Логи программ Барс", new Size(840, 460))
        {
            MinimumSize = SizeFromClientSize(new Size(720, 460));
            ClientSize = new Size(840, 460);
            Root.RowStyles[0].Height = 78;
            Root.AutoScroll = false;
            var body = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 44, 50, 45, 48 })
                body.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            body.MinimumSize = new Size(0, 345 + body.Margin.Vertical);
            body.Controls.Add(ModuleHeading("Логи программ Барс"), 0, 0);
            running.Dock = DockStyle.Fill;
            running.BorderStyle = BorderStyle.None;
            running.ReadOnly = true;
            running.AllowUserToAddRows = running.AllowUserToDeleteRows = running.AllowUserToResizeRows = false;
            running.RowHeadersVisible = false;
            running.MultiSelect = false;
            running.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            running.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            running.EnableHeadersVisualStyles = false;
            running.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            running.CellBorderStyle = DataGridViewCellBorderStyle.Single;
            running.ColumnHeadersHeight = 42;
            running.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            running.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            running.ColumnHeadersDefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
            running.DefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
            running.RowTemplate.Height = 30;
            running.ScrollBars = ScrollBars.None;
            running.TouchScrollingEnabled = true;
            running.Columns.Add("app", "Программа");
            running.Columns.Add("path", "Путь к программе");
            TableIcons.Attach(running, 0, row => TableIcons.BarsProcess(row.Cells[0].Value as string));
            running.Columns[0].FillWeight = 30;
            running.Columns[1].FillWeight = 70;
            foreach (DataGridViewColumn column in running.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            running.Paint += delegate(object sender, PaintEventArgs e)
            {
                if (running.Rows.Count != 0) return;
                var area = Rectangle.FromLTRB(0, running.ColumnHeadersHeight, running.ClientSize.Width, running.ClientSize.Height);
                string message = discovery != null ? "Ищем программы Барс…"
                    : searchRoot == null ? "Запущенные программы Барс не найдены." : "В выбранной папке программы Барс не найдены.";
                TextRenderer.DrawText(e.Graphics, message,
                    running.Font, area, Colors.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            };
            running.CurrentCellChanged += delegate
            {
                if (discovery == null && archive == null && running.CurrentRow != null)
                    Choose(running.CurrentRow.Tag as LogSource);
            };
            running.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter && running.CurrentRow != null)
                {
                    e.Handled = e.SuppressKeyPress = true;
                    Choose(running.CurrentRow.Tag as LogSource);
                }
            };
            var processSlot = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
            var processCard = new Card { Dock = DockStyle.Top, Padding = new Padding(1), Margin = Padding.Empty };
            runningScroll.Dock = DockStyle.Right;
            runningScroll.Width = 14;
            runningScroll.UseCardBackground = true;
            runningScroll.MaximumThumbLength = 80;
            runningScroll.Bind(running);
            processCard.Controls.Add(running);
            processCard.Controls.Add(runningScroll);
            processSlot.Controls.Add(processCard);
            body.Controls.Add(processSlot, 0, 1);
            Action fitProcessTable = () =>
            {
                int available = processSlot.ClientSize.Height - processCard.Padding.Vertical;
                if (available <= 0) return;
                int gridHeight = running.RowCount == 0 ? available : GridViewportLayout.WholeRowsHeight(running, available);
                processCard.Height = gridHeight + processCard.Padding.Vertical;
            };
            processSlot.SizeChanged += delegate { fitProcessTable(); };
            running.RowsAdded += delegate { fitProcessTable(); };
            running.RowsRemoved += delegate { fitProcessTable(); };
            Shown += delegate { fitProcessTable(); };
            body.Controls.Add(new PathFieldFrame(path), 0, 2);
            var pickers = Buttons(2);
            refresh = Button("Обновить список", false);
            refresh.Click += async delegate { await Scan(); };
            var folder = Button("Выбрать папку", false);
            folder.Click += async delegate
            {
                using (var dialog = new FolderBrowserDialog { ShowNewFolderButton = false, SelectedPath = ReadFolderPreference(ApplicationStorage.FilePath("logs-source-folder.txt")) })
                    if (ScopedDialogs.Show(this, dialog) == DialogResult.OK)
                    {
                        RememberFolder(ApplicationStorage.FilePath("logs-source-folder.txt"), dialog.SelectedPath);
                        await ScanFolder(dialog.SelectedPath);
                    }
            };
            pickers.Controls.Add(refresh, 0, 0); pickers.Controls.Add(folder, 1, 0);
            body.Controls.Add(pickers, 0, 3);
            status = Label("Выбери программу из списка или укажи папку Барса.", true);
            status.AutoEllipsis = true;
            body.Controls.Add(status, 0, 4);
            var actions = Buttons(4);
            collect = Button("Собрать логи", true);
            collect.Enabled = false;
            collect.Click += async delegate { await Collect(); };
            cancel = Button("Отменить сбор", false);
            cancel.Enabled = false;
            cancel.Click += delegate { if (archive != null) archive.Cancel(); };
            var back = Button("В меню", false);
            back.Click += delegate { if (!ModuleNavigation.ReturnToHub()) Close(); };
            actions.Controls.Add(collect, 0, 0); actions.Controls.Add(cancel, 1, 0); actions.Controls.Add(back, 2, 0);
            body.Controls.Add(actions, 0, 5);
            var close = Button("Закрыть", false);
            close.Click += delegate { Close(); };
            actions.Controls.Add(close, 3, 0);
            folder.Margin = Padding.Empty;
            actions.Padding = new Padding(0, ModuleNavigation.ActionGap, 0, 0);
            ModuleNavigation.StandardFooter(actions, collect, cancel, back, close);
            body.MinimumSize = new Size(0, body.MinimumSize.Height - 48);
            var workspace = (TableLayoutPanel)TableWorkspace.WithFooter(body, running, actions);
            var footerRow = workspace.RowStyles[1];
            actions.Layout += delegate {
                if (!actions.IsHandleCreated || actions.Width <= 0) return;
                int height = ModuleNavigation.PreferredFooterHeight(actions);
                if (footerRow.Height != height) footerRow.Height = height;
            };
            Root.Controls.Add(workspace, 0, 1);
            AllowDrop = true;
            DragEnter += delegate(object sender, DragEventArgs e)
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (archive == null && paths != null && paths.Length == 1 && Directory.Exists(paths[0]))
                    e.Effect = DragDropEffects.Copy;
            };
            DragDrop += async delegate(object sender, DragEventArgs e)
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length == 1 && Directory.Exists(paths[0])) await ScanFolder(paths[0]);
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (archive == null) return;
                e.Cancel = true;
                if (closeAfterArchive) return;
                if (!ModuleNavigation.ExitConfirmed && BrandMessageBox.ConfirmStop(this, "Отменить сбор логов и закрыть окно?") != DialogResult.Yes) return;
                closeAfterArchive = true;
                archive.Cancel();
                status.Text = "Отменяем сбор логов…";
            };
            SetTheme(Colors.Dark, false);
            Shown += async delegate
            {
                if (searchRoot != null || discovery != null) return;
                string previous = ReadFolderPreference(ApplicationStorage.FilePath("logs-source-folder.txt"));
                if (previous.Length != 0) await ScanFolder(previous);
                else await Scan();
            };
            FormClosed += delegate { if (discovery != null) discovery.Cancel(); };
        }

        private bool closeAfterArchive;
        string IModuleOperation.ActiveOperation { get { return archive != null ? "Логи программ Барс: сбор архива" : null; } }

        private static TableLayoutPanel Buttons(int count)
        {
            var row = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = count, RowCount = 1, Margin = Padding.Empty };
            for (int index = 0; index < count; index++) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / count));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return row;
        }

        protected override void OnThemeChanged()
        {
            running.BackgroundColor = Colors.Surface; running.AlternatingRowsDefaultCellStyle.BackColor = Colors.SurfaceAlt; running.GridColor = Colors.Border; runningScroll.Palette = Colors;
            running.DefaultCellStyle.BackColor = Colors.Surface; running.DefaultCellStyle.ForeColor = Colors.Text; running.DefaultCellStyle.SelectionBackColor = Colors.RowSelection; running.DefaultCellStyle.SelectionForeColor = Colors.Text;
            running.ColumnHeadersDefaultCellStyle.BackColor = Colors.SurfaceAlt; running.ColumnHeadersDefaultCellStyle.ForeColor = Colors.Text; running.ColumnHeadersDefaultCellStyle.SelectionBackColor = Colors.SurfaceAlt; running.ColumnHeadersDefaultCellStyle.SelectionForeColor = Colors.Text;
            path.Palette = Colors;
        }

        private Task ScanFolder(string folder)
        {
            if (archive != null) return Task.FromResult(false);
            searchRoot = Path.GetFullPath(folder);
            source = null;
            return Scan();
        }

        private async Task Scan()
        {
            if (archive != null) return;
            if (discovery != null) discovery.Cancel();
            using (var current = new CancellationTokenSource())
            {
                discovery = current;
                string root = searchRoot, previous = source == null ? null : source.Path;
                var token = current.Token;
                var waiting = new DelayedOperationFeedback(() =>
                {
                    if (IsDisposed || discovery != current || token.IsCancellationRequested) return;
                    refresh.Enabled = collect.Enabled = false;
                    status.Text = root == null ? "Ищем запущенные программы Барс…" : "Ищем программы во вложенных папках…";
                });
                path.Text = root ?? "";
                try
                {
                    var result = await Task.Run(() =>
                    {
                        int skipped;
                        LogSource[] paths = root == null ? RunningApplications(token, out skipped) : FolderApplications(root, token, out skipped);
                        return Tuple.Create(paths, skipped);
                    }, token);
                    if (IsDisposed || token.IsCancellationRequested) return;

                    var rows = new DataGridViewRow[result.Item1.Length];
                    DataGridViewRow selected = null;
                    for (int index = 0; index < rows.Length; index++)
                    {
                        var candidate = result.Item1[index];
                        var row = (DataGridViewRow)running.RowTemplate.Clone();
                        row.CreateCells(running, candidate.Name, candidate.Path);
                        row.Tag = candidate;
                        rows[index] = row;
                        if (String.Equals(previous, candidate.Path, StringComparison.OrdinalIgnoreCase))
                            selected = row;
                    }
                    using (running.BatchUpdate())
                    {
                        running.Rows.Clear();
                        if (rows.Length != 0) running.Rows.AddRange(rows);

                        running.CurrentCell = null;
                        running.ClearSelection();
                        if (selected == null && root != null && running.Rows.Count == 1) selected = running.Rows[0];
                        if (selected != null)
                        {
                            running.CurrentCell = selected.Cells[0];
                            selected.Selected = true;
                            Choose(selected.Tag as LogSource);
                        }
                        else
                        {
                            source = null;
                            status.Text = running.Rows.Count > 0 ? "Выбери программу, для которой нужно собрать логи."
                                : root == null ? "Выбери папку Барса или папку отдельной программы."
                                : "В выбранной папке нет программ Барс или папки Logs.";
                        }
                    }
                    if (result.Item2 > 0)
                        status.Text += root == null ? " Часть процессов недоступна для проверки." : " Часть папок или файлов недоступна.";
                }
                catch (OperationCanceledException) { }
                catch (Exception error)
                {
                    if (!IsDisposed && !token.IsCancellationRequested)
                    {
                        source = null;
                        using (running.BatchUpdate()) running.Rows.Clear();
                        status.Text = "Не удалось найти программы Барс. " + OperationMessage.FinishSentence(error.Message);
                    }
                }
                finally
                {
                    waiting.Dispose();
                    if (ReferenceEquals(discovery, current))
                    {
                        discovery = null;
                        if (!IsDisposed)
                        {
                            refresh.Enabled = true;
                            collect.Enabled = source != null && source.Available;
                            if (source == null)
                            {
                                running.CurrentCell = null;
                                running.ClearSelection();
                            }
                            running.Invalidate();
                        }
                    }
                }
            }
        }

        internal static LogSource[] FolderApplications(string root, CancellationToken token, out int skipped)
        {
            skipped = 0;
            var paths = new SortedDictionary<string, LogSource>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<string>();
            var executables = new List<string>();
            token.ThrowIfCancellationRequested();
            try
            {
                if (!WindowsFilePath.IsReparsePoint(root)) pending.Push(root);
            }
            catch (IOException) { skipped++; }
            catch (UnauthorizedAccessException) { skipped++; }

            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string directory = pending.Pop();
                bool hasLogs = false, hasService = false;
                executables.Clear();
                try
                {
                    var folder = new DirectoryInfo(WindowsFilePath.ForIo(directory));
                    foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        FileAttributes attributes = entry.Attributes;
                        if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                        string name = entry.Name;
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (String.Equals(name, "Logs", StringComparison.OrdinalIgnoreCase)) hasLogs = true;
                            else pending.Push(Path.Combine(directory, name));
                            continue;
                        }
                        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        name = Path.GetFileNameWithoutExtension(name);
                        if (name.IndexOf(".Service", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf(".Agent", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            hasService = true;
                            continue;
                        }
                        if (!HasProductPrefix(name) || IsManagerName(name) ||
                            name.IndexOf("_setup", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        executables.Add(entry.Name);
                    }
                }
                catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }

                string logs = Path.Combine(directory, "Logs");
                int before = paths.Count;
                foreach (string executable in executables)
                {
                    token.ThrowIfCancellationRequested();
                    string name = Path.GetFileNameWithoutExtension(executable);
                    if (!hasLogs && BarsPackagePaths.VersionOf(name) != null) continue;
                    string file = Path.Combine(directory, executable);
                    paths[file] = new LogSource(file, name, logs, hasLogs);
                }
                if (hasLogs && before == paths.Count && (!hasService || String.Equals(directory, root, StringComparison.OrdinalIgnoreCase)))
                {
                    string folderPath = directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    paths[folderPath] = new LogSource(folderPath, new DirectoryInfo(directory).Name, logs, true);
                }
            }
            return paths.Values.ToArray();
        }

        private static bool HasProductPrefix(string name)
        {
            return name.StartsWith("Bars.", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("DK.", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDataKrat(FileVersionInfo version)
        {
            string company = version.CompanyName ?? "";
            return company.IndexOf("DataKrat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                company.IndexOf("Датакрат", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static LogSource[] RunningApplications(CancellationToken token, out int skipped)
        {
            skipped = 0;
            var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            int currentProcessId;
            using (Process current = Process.GetCurrentProcess()) currentProcessId = current.Id;
            foreach (Process process in Process.GetProcesses())
                using (process)
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (process.MainWindowHandle == IntPtr.Zero) continue;
                        string executable = process.MainModule.FileName;
                        string name = Path.GetFileNameWithoutExtension(executable);
                        if (process.Id == currentProcessId) continue;
                        var version = FileVersionInfo.GetVersionInfo(executable);
                        if (IsManagerExecutable(name, version)) continue;
                        if (HasProductPrefix(name) || IsDataKrat(version))
                            paths.Add(executable);
                    }
                    catch (System.ComponentModel.Win32Exception) { skipped++; }
                    catch (InvalidOperationException) { }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { skipped++; }
                }
            var availability = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var result = new List<LogSource>(paths.Count);
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                string logs = Path.Combine(Path.GetDirectoryName(path), "Logs");
                bool available;
                if (!availability.TryGetValue(logs, out available)) availability[logs] = available = LogsAvailable(logs);
                result.Add(new LogSource(path, Path.GetFileNameWithoutExtension(path), logs, available));
            }
            return result.ToArray();
        }

        private static bool IsManagerExecutable(string name, FileVersionInfo version)
        {
            return IsManagerName(name) || IsManagerName(version.ProductName) ||
                IsManagerName(Path.GetFileNameWithoutExtension(version.OriginalFilename));
        }

        private static bool IsManagerName(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) return false;
            return name.StartsWith("Bars.Automation.Manager", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Менеджер автоматизации Барс", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Bars Service Manager 3000", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Bars Manager 3000", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ReadFolderPreference(string preference)
        {
            try
            {
                string folder = File.ReadAllText(preference);
                return Directory.Exists(folder) ? folder : "";
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        internal static void RememberFolder(string preference, string folder)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(preference));
                File.WriteAllText(preference, folder);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void Choose(LogSource candidate)
        {
            if (candidate == null || ReferenceEquals(candidate, source)) return;
            source = candidate;
            path.Text = source.Path;
            status.Text = (source.Available ? "Источник логов: " : "Папка Logs недоступна: ") + source.Logs;
            collect.Enabled = source.Available;
        }

        private static bool LogsAvailable(string logs)
        {
            try { return Directory.Exists(WindowsFilePath.ForIo(logs)) && !WindowsFilePath.IsReparsePoint(logs); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private async Task Collect()
        {
            if (archive != null || discovery != null || source == null) return;
            string input = source.Path;
            string name = source.Name;
            ApplicationJournal.Event(Text, "archive.start", "Начат сбор логов программы «" + name + "».");
            archive = new CancellationTokenSource();
            CancellationToken token = archive.Token;
            collect.Enabled = false;
            cancel.Enabled = true;
            running.Enabled = false;
            try
            {
                status.Text = "Читаем папку Logs…";
                var folders = await Task.Run(() =>
                {
                    ServiceLogArchive.ValidateSource(input, new LogArchiveSelection(), token);
                    return ServiceLogArchive.ListDateFolders(input, token);
                });
                token.ThrowIfCancellationRequested();
                LogArchiveSelection selection;
                using (var scope = new LogArchiveDialog(Colors, name, folders, DateTime.Today, true))
                {
                    if (await ModuleNavigation.ShowOwnedAsync(this, scope) != DialogResult.OK) { status.Text = "Сбор логов отменён."; ApplicationJournal.Event(Text, "archive.cancel", status.Text); return; }
                    selection = scope.Selection;
                }
                using (var save = new SaveFileDialog
                {
                    Title = "Сохрани логи программы " + name, Filter = "ZIP-архив (*.zip)|*.zip",
                    DefaultExt = "zip", AddExtension = true, OverwritePrompt = true,
                    CheckPathExists = true, FileName = ServiceLogArchive.BuildSuggestedFileName(name, selection, DateTime.Now)
                })
                {
                    if (ScopedDialogs.Show(this, save) != DialogResult.OK) { status.Text = "Сбор логов отменён."; ApplicationJournal.Event(Text, "archive.cancel", status.Text); return; }
                    string destination = save.FileName;
                    status.Text = "Создаём ZIP…";
                    var result = await Task.Run(() => ServiceLogArchive.Create(input, name, destination, selection, token));
                    status.Text = "Архив сохранён. Файлов: " + result.FileCount + ".";
                    ApplicationJournal.Event(Text, "archive.complete", status.Text, "destination=" + destination);
                }
            }
            catch (OperationCanceledException) { status.Text = "Сбор логов отменён."; ApplicationJournal.Event(Text, "archive.cancel", status.Text); }
            catch (Exception ex) { status.Text = "Не удалось собрать логи. " + OperationMessage.FinishSentence(ex.Message); ApplicationJournal.Failure(Text, "archive.failure", ex); }
            finally
            {
                archive.Dispose();
                archive = null;
                cancel.Enabled = false;
                collect.Enabled = source != null && source.Available;
                running.Enabled = true;
                if (closeAfterArchive) BeginInvoke((MethodInvoker)Close);
            }
        }
    }
}
