using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class SqlModuleForm : ManagerModuleForm, IModuleOperation
    {
        private readonly SqlManagerPage page;
        private static readonly Size DefaultClientSize = new Size(1100, 470);
        internal SqlModuleForm() : base("SQL Server и SSMS", DefaultClientSize)
        {
            MinimumSize = new Size(620, 460);
            ClientSize = DefaultClientSize;
            page = new SqlManagerPage(this, FindSqlSoftware,
                () =>
                {
                    if (page.WizardRunning) ModuleNavigation.ReturnToHub();
                    else if (page.CanClose(false) && !ModuleNavigation.ReturnToHub()) Close();
                }, Colors);
            Root.Controls.Add(page, 0, 1);
            EnableCompactBanner(82, page.Heading);
            Shown += async delegate { await page.RefreshLocal(FindSqlSoftware()); };
            FormClosing += (sender, args) => { if (!page.CanClose(ModuleNavigation.ExitConfirmed)) args.Cancel = true; };
            SetTheme(Colors.Dark, false);
        }
        private static string FindSqlSoftware()
        {
            string discovered = BundlePreferences.DiscoveredRoot(BundleSection.Sql);
            return discovered == null ? SoftwareCatalog.FindFolder() : Path.Combine(discovered, "_soft");
        }
        string IModuleOperation.ActiveOperation { get { return page.Busy ? "SQL Server и SSMS" : null; } }
        protected override void OnThemeChanged() { if (page != null) page.ApplyTheme(Colors); }
    }

    internal sealed class BarsProgramsForm : BarsPackagesForm
    {
        internal BarsProgramsForm() : base(false) { }
    }

    internal sealed class BarsServicesForm : BarsPackagesForm
    {
        internal BarsServicesForm() : base(true) { }
    }

    internal abstract class BarsPackagesForm : ManagerModuleForm, IModuleOperation
    {
        private sealed class Package
        {
            internal string Name, Path, RelativePath;
            internal string AndroidRelative;
            internal bool IsAndroid { get { return AndroidRelative != null; } }
            internal BarsReleaseCatalog.Artifact Remote;
            internal BundleRemoteFile YandexFile;
            internal bool CanDownload { get { return Remote != null || YandexFile != null; } }
            internal string Digest { get { return YandexFile != null ? YandexFile.Sha256 : Remote == null ? null : Remote.sha256; } }
            internal bool Shortcut;
            internal bool Local, Exists;
            internal string LocalError;
            internal Version Version;
            internal VersionGroup Group;
        }

        private sealed class VersionGroup
        {
            internal string Key, Label;
            internal int SelectedCount;
            internal readonly List<VersionGroup> Children = new List<VersionGroup>();
            internal readonly List<Package> Packages = new List<Package>();
            internal VersionGroup Parent;
            internal DataGridViewRow Header;
            internal int Depth { get { return Parent == null ? 0 : Parent.Depth + 1; } }
        }

        private sealed class ArchiveStamp
        {
            internal long Length;
            internal DateTime LastWrite, Created;
            internal ZipInspectionBatch.FileIdentity Identity;
            internal string Error;
        }

        private readonly List<VersionGroup> rootGroups = new List<VersionGroup>();
        private Package[] loadedPackages = new Package[0];
        private Dictionary<string, ArchiveStamp> archiveCache = new Dictionary<string, ArchiveStamp>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> expandedGroups = new HashSet<string>(StringComparer.Ordinal);
        private readonly Font groupFont = new Font("Segoe UI", 9F, FontStyle.Bold);
        private readonly bool services;
        private string folder, bundleRoot;
        private const string Official = "Официальный репозиторий";
        private const string Yandex = "Яндекс Диск";
        private readonly BrandComboBox sourcePicker = new BrandComboBox { Dock = DockStyle.None,
            Anchor = AnchorStyles.Left, Width = 230, MinimumSize = new Size(210, 0), UseManagedPopup = true,
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Источник скачивания" };
        private readonly YandexBundleSource yandex = new YandexBundleSource();
        private List<BundleRemoteFile> yandexFiles = new List<BundleRemoteFile>();
        private List<BundleRemoteFile> androidFiles = new List<BundleRemoteFile>();
        private readonly Label localSource;
        private readonly ServiceGrid grid = new ServiceGrid();
        private readonly LibraryGridScrollBar scroll = new LibraryGridScrollBar { Dock = DockStyle.Right, Width = 14, AlignToRows = true, AutoHideWhenUnused = true, UseCardBackground = true, DeferScrollCorrection = true };
        private readonly DownloadProgressView progress = new DownloadProgressView { Dock = DockStyle.Fill };
        private readonly JournalTextBox journal = new JournalTextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true };
        private readonly BrandButton scan, download, apply, cancel, menu, sql;
        private List<BarsReleaseCatalog.Artifact> remote = new List<BarsReleaseCatalog.Artifact>();
        private BarsReleaseCatalog catalog;
        private readonly Dictionary<string, string> downloadErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource operation;
        private readonly HashSet<Package> markedPackages = new HashSet<Package>();
        private readonly Dictionary<string, string> deployedFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool sqlOpen;
        private sealed class InstallerStillRunningException : IOException
        {
            internal readonly Task Completion;
            internal readonly string PackageName;
            internal InstallerStillRunningException(Process process, string package) :
                base("Ожидание прекращено. Установщик ещё работает (PID " + process.Id + ").")
            {
                PackageName = package;
                Completion = Task.Run(() => { using (process) process.WaitForExit(); });
            }
        }
        private bool installing;
        private bool closeAfterOperation;

        protected BarsPackagesForm(bool services, string localFolder = null) : base(services ? "Службы и агенты Барс" : "Программы Барс", new Size(1100, 780))
        {
            this.services = services;
            bundleRoot = BundlePreferences.Load(services ? BundleSection.BarsServices : BundleSection.BarsPrograms);
            folder = localFolder ?? PackageFolder(bundleRoot, services);
            MinimumSize = new Size(720, 490);
            Root.AutoScroll = false;
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7,
                Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 40, 30, 42, 0, 56, 68, 54 })
                body.RowStyles.Add(new RowStyle(height == 0 ? SizeType.Percent : SizeType.Absolute, height == 0 ? 100 : height));
            var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            heading.Controls.Add(ModuleHeading(Text), 0, 0);
            body.Controls.Add(heading, 0, 0);
            EnableCompactBanner(82, heading);
            localSource = new FlushLabel { Text = PackageSourceLabels.LocalBundle + ": " + folder,
                Tag = "muted", SingleLine = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty, AutoEllipsis = true };
            body.Controls.Add(localSource, 0, 1);
            sourcePicker.Items.AddRange(new object[] { Official, Yandex });
            sourcePicker.SelectedIndex = 0;
            sql = Button(services ? "Подключение к базе данных" : "Настройка подключения к базе данных", false);
            sql.Margin = Padding.Empty;
            body.RowStyles[2].Height = ModuleNavigation.FooterButtonHeight + 8;
            var sourceRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
                Padding = new Padding(0, 4, 0, 4) };
            sourceRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            sourceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sourceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, services ? 226 : 312));
            sourcePicker.Anchor = AnchorStyles.Left;
            sourcePicker.Margin = Padding.Empty;
            sql.Dock = DockStyle.Fill;
            sourceRow.Controls.Add(sourcePicker, 0, 0);
            sourceRow.Controls.Add(sql, 1, 0);
            body.Controls.Add(sourceRow, 0, 2);
            sourcePicker.SelectedIndexChanged += ChangeSource;
            var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(10), Margin = Padding.Empty };
            grid.Dock = DockStyle.Fill;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.Single;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.ColumnHeadersHeight = 38;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.DefaultCellStyle.Padding = new Padding(6, 3, 6, 3);
            grid.RowTemplate.Height = 32;
            grid.ReadOnly = true;
            grid.RowHeadersVisible = false;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.ScrollBars = ScrollBars.None;
            grid.TouchScrollingEnabled = true;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 36 });
            foreach (string label in new[] { "Файл", "Версия", "Источник", "Состояние" })
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = label, FillWeight = label == "Файл" ? 185 : label == "Источник" ? 110 : 80,
                    MinimumWidth = label == "Источник" ? 129 : 28, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Ярлык", FillWeight = 40, MinimumWidth = 68 });
            grid.ClientSizeChanged += delegate { FitColumns(); };
            grid.CellMouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || args.RowIndex < 0) return;
                if (args.Clicks > 1 && grid.Rows[args.RowIndex].Tag is VersionGroup) return;
                Toggle(args.RowIndex, args.ColumnIndex);
            };
            grid.CellPainting += PaintCheck;
            TableIcons.Attach(grid, 1, row =>
            {
                var package = row.Tag as Package;
                if (package == null) return TableIcon.None;
                return services ? TableIcon.CommandPrompt : TableIcons.BarsPackage(package.Name, package.IsAndroid);
            });
            grid.KeyDown += (sender, args) =>
            {
                if (grid.CurrentCell == null) return;
                if (args.KeyCode == Keys.Space || (args.KeyCode == Keys.Enter && grid.CurrentRow.Tag is VersionGroup))
                {
                    Toggle(grid.CurrentCell.RowIndex, grid.CurrentCell.ColumnIndex);
                    args.SuppressKeyPress = true;
                }
            };
            scroll.Bind(grid);
            card.Controls.Add(grid);
            card.Controls.Add(scroll);
            body.Controls.Add(card, 0, 3);
            scan = Button("Проверить в сети", false);
            download = Button("Скачать выбранные", false);
            apply = Button(services ? "Распаковать" : "Установить", true);
            cancel = Button("Отменить", false);
            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1, Padding = new Padding(0, 8, 0, 6), Margin = Padding.Empty };
            var buttons = new[] { scan, download, apply, cancel };
            for (int i = 0; i < buttons.Length; i++)
            {
                if (i > 0) actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ModuleNavigation.ActionGap));
                actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
                buttons[i].Margin = Padding.Empty;
                actions.Controls.Add(buttons[i], 2 * i, 0);
            }
            body.Controls.Add(actions, 0, 4);
            body.Controls.Add(progress, 0, 5);
            progress.InlineDetails = true;
            progress.PauseUpperButton = cancel;
            var liveJournal = new ModuleJournalPopup(this, journal, () => Colors);
            var showJournal = Button("Журнал", false);
            showJournal.Click += delegate { liveJournal.Show(); };
            menu = Button("В меню", false);
            var close = Button("Закрыть", false);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 10, 0, 0) };
            footer.Controls.Add(menu);
            footer.Controls.Add(close);
            ModuleNavigation.RightAlignedFooter(footer, showJournal, menu, close);
            body.Controls.Add(footer, 0, 6);
            Root.Controls.Add(TableWorkspace.WithFooter(body, grid, footer), 0, 1);
            scan.Click += Scan;
            download.Click += Download;
            apply.Click += Apply;
            grid.CurrentCellChanged += delegate { UpdateSqlAction(); };
            grid.SelectionChanged += delegate { UpdateSqlAction(); };
            sql.Click += async delegate
            {
                var item = SqlSelection();
                if (item == null || operation != null || sqlOpen) return;
                if (services)
                {
                    if (ServiceSqlConfiguration.ExecutableForPackage(item.Name) != null)
                        await ShowServiceSqlSettings(item);
                    else await ShowBatchSqlSettings(new[] { BarsSqlConfiguration.Target.ConnectionTest(item.Name) });
                    return;
                }
                string deployed;
                deployedFolders.TryGetValue(item.Name, out deployed);
                await ShowSqlSettings(item.Name, deployed);
            };
            cancel.Click += delegate { if (operation != null) operation.Cancel(); };
            menu.Click += delegate { if (!ModuleNavigation.ReturnToHub()) Close(); };
            close.Click += delegate { Close(); };
            Shown += async delegate { await Run("Проверяем локальный комплект…", false, _ => { }); };
            if (localFolder == null)
                Activated += async delegate
                {
                    if (operation != null || sqlOpen) return;
                    string selectedRoot = BundlePreferences.Load(services ? BundleSection.BarsServices : BundleSection.BarsPrograms);
                    string selected = PackageFolder(selectedRoot, services);
                    if (String.Equals(folder, selected, StringComparison.OrdinalIgnoreCase)) return;
                    bundleRoot = selectedRoot;
                    folder = selected;
                    localSource.Text = PackageSourceLabels.LocalBundle + ": " + folder;
                    markedPackages.Clear();
                    loadedPackages = new Package[0];
                    archiveCache.Clear();
                    downloadErrors.Clear();
                    grid.Rows.Clear();
                    await Run("Проверяем локальный комплект…", false, _ => { });
                };
            FormClosing += (sender, args) =>
            {
                if (operation == null) return;
                args.Cancel = true;
                closeAfterOperation = true;
                operation.Cancel();
            };
            SetTheme(Colors.Dark, false);
            UpdateActions();
        }

        private async Task ShowSqlSettings(string packageName, string deployed)
        {
            if (IsDisposed || Disposing || ModuleNavigation.ExitConfirmed || sqlOpen || operation != null) return;
            sqlOpen = true;
            UpdateActions();
            try
            {
                var configurations = await Task.Run(() => BarsSqlConfiguration.FindForPackage(packageName, deployed));
                if (IsDisposed || Disposing) return;
                var configuration = configurations[0];
                if (configurations.Length > 1)
                {
                    using (var picker = new BundleChoiceDialog(Colors, Icon, configurations.Select(candidate => candidate.Path)))
                    {
                        if (await ModuleNavigation.ShowOwnedAsync(this, picker, false) != DialogResult.OK || IsDisposed) return;
                        configuration = configurations.Single(candidate => candidate.Path == picker.SelectedRoot);
                    }
                }
                using (var dialog = new BarsSqlDialog(Colors, Icon, configuration, program: Path.GetFileNameWithoutExtension(packageName)))
                {
                    dialog.Text += " — " + Path.GetFileNameWithoutExtension(packageName);
                    if (await ModuleNavigation.ShowOwnedAsync(this, dialog, false) == DialogResult.OK && !IsDisposed)
                        Log("Настройки подключения SQL сохранены для " + packageName + ".");
                }
            }
            catch (Exception error) { if (!IsDisposed && !Disposing) BrandMessageBox.Show(this, error.Message, Text); }
            finally { sqlOpen = false; if (!IsDisposed && !Disposing) UpdateActions(); }
        }

        private async Task ShowServiceSqlSettings(Package package)
        {
            if (IsDisposed || Disposing || ModuleNavigation.ExitConfirmed || sqlOpen || operation != null) return;
            sqlOpen = true;
            UpdateActions();
            try
            {
                string name = ServiceSqlConfiguration.ExecutableForPackage(package.Name), deployed;
                deployedFolders.TryGetValue(package.Name, out deployed);
                var candidates = await Task.Run(() => ServiceSqlConfiguration.FindPackageExecutables(name, deployed, package.Path,
                    new[] { @"C:\DataKrat", @"C:\Bars", @"C:\Program Files (x86)\DataKrat", @"C:\Program Files\DataKrat" }));
                if (IsDisposed || Disposing) return;
                string executable;
                if (candidates.Length == 0)
                {
                    if (String.IsNullOrEmpty(package.Path) || !File.Exists(package.Path))
                        throw new InvalidOperationException("Скачай выбранный архив для сверки версии либо настрой установленную службу через «Менеджер служб».");

                    using (var picker = new OpenFileDialog
                    {
                        Title = "Выбери службу из распакованного архива",
                        FileName = name,
                        Filter = "Файл службы (" + name + ")|" + name
                    })
                    {
                        if (ScopedDialogs.Show(this, picker) != DialogResult.OK) return;
                        executable = picker.FileName;
                    }
                    if (!await Task.Run(() => ServiceSqlConfiguration.IsExecutableFromPackage(executable, name, package.Path)))
                        throw new InvalidOperationException("Выбранный EXE не совпадает с версией из архива. Проверь путь к распакованной службе.");
                    if (IsDisposed || Disposing) return;
                }
                else if (candidates.Length == 1 && !String.IsNullOrEmpty(deployed) &&
                    candidates[0].StartsWith(Path.GetFullPath(deployed).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                    executable = candidates[0];
                else
                {
                    using (var picker = new BundleChoiceDialog(Colors, Icon, candidates))
                    {
                        picker.Text = "Выбери копию службы для настройки SQL";
                        if (await ModuleNavigation.ShowOwnedAsync(this, picker) != DialogResult.OK || IsDisposed) return;
                        executable = picker.SelectedRoot;
                    }
                }
                var configuration = await Task.Run(() =>
                {
                    var matches = ServiceCatalog.FindMatches(ServiceCatalog.ReadSnapshot().Entries, executable);
                    return ServiceSqlConfiguration.OpenForService(executable, matches.Count == 1 ? matches[0].Name : null);
                });
                if (IsDisposed || Disposing) return;
                using (var dialog = new ServiceSqlDialog(Colors, Icon, executable, configuration))
                    await ModuleNavigation.ShowOwnedAsync(this, dialog, centerOnDisplay: true);
            }
            catch (Exception error) { if (!IsDisposed && !Disposing) BrandMessageBox.Show(this, error.Message, Text); }
            finally { sqlOpen = false; if (!IsDisposed && !Disposing) UpdateActions(); }
        }

        internal async Task ShowBatchSqlSettings(IEnumerable<BarsSqlConfiguration.Target> installations,
            Func<BarsSqlDialog, Task<DialogResult>> show = null)
        {
            if (IsDisposed || Disposing || ModuleNavigation.ExitConfirmed || sqlOpen || operation != null) return;
            var targets = installations.ToArray();
            if (targets.Length == 0) return;
            sqlOpen = true;
            UpdateActions();
            try
            {
                using (var dialog = new BarsSqlDialog(Colors, Icon, targets, services: services))
                {
                    if (targets.Length == 1) dialog.Text += " — " + targets[0].Program;
                    var result = show == null ? await ModuleNavigation.ShowOwnedAsync(this, dialog, false) : await show(dialog);
                    if (result == DialogResult.OK && !IsDisposed)
                        foreach (var target in targets) Log("Настройки подключения SQL сохранены для " + target.Program + ".");
                }
            }
            catch (Exception error) { if (!IsDisposed && !Disposing) BrandMessageBox.Show(this, error.Message, Text); }
            finally { sqlOpen = false; if (!IsDisposed && !Disposing) UpdateActions(); }
        }

        private void FitColumns()
        {
            var columns = grid.Columns.Cast<DataGridViewColumn>().Skip(1).ToArray();
            int remaining = grid.ClientSize.Width - grid.Columns[0].Width - 1 - columns.Sum(column => column.MinimumWidth);
            if (remaining < 0) return;
            float weights = columns.Sum(column => column.FillWeight);
            foreach (var column in columns)
            {
                int extra = (int)Math.Round(remaining * column.FillWeight / weights);
                column.Width = column.MinimumWidth + extra;
                remaining -= extra;
                weights -= column.FillWeight;
            }
        }

        internal static string PackageFolder(string root, bool services)
        {
            return Path.Combine(root, "_soft", "_Bars", services ? "_Services" : "_Soft");
        }

        string IModuleOperation.ActiveOperation { get { return operation == null ? null : Text; } }

        protected override void OnThemeChanged()
        {
            if (grid == null) return;
            grid.EnableHeadersVisualStyles = false;
            grid.BackgroundColor = Colors.Surface;
            grid.GridColor = Colors.Border;
            grid.DefaultCellStyle.BackColor = Colors.Surface;
            grid.DefaultCellStyle.ForeColor = Colors.Text;
            grid.DefaultCellStyle.SelectionBackColor = Colors.RowSelection;
            grid.DefaultCellStyle.SelectionForeColor = Colors.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Colors.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Colors.Text;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Colors.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Colors.Text;
            sourcePicker.Palette = Colors;
            if (localSource != null) localSource.ForeColor = Colors.Muted;
            scroll.Palette = Colors;
            progress.Palette = Colors;
            foreach (DataGridViewRow row in grid.Rows)
                if (row.Tag is VersionGroup) ApplyGroupStyle(row, (VersionGroup)row.Tag);
                else if (row.Tag is Package) StylePackageStatus(row, (Package)row.Tag);
        }

        private void Toggle(int index, int column)
        {
            if (operation != null || sqlOpen || column < 0) return;
            var group = grid.Rows[index].Tag as VersionGroup;
            if (group != null)
            {
                ToggleGroup(group);
                return;
            }
            var item = grid.Rows[index].Tag as Package;
            if (item == null || (!item.Local && !item.CanDownload)) return;
            var row = grid.Rows[index];
            bool wasSelected = markedPackages.Contains(item);
            if (column == 5 && !CanCreateShortcut(item)) return;
            if (column == 5 && wasSelected)
            {
                item.Shortcut = !item.Shortcut;
                row.Cells[5].Value = item.Shortcut;
                return;
            }
            bool selected = !wasSelected;
            if (selected) markedPackages.Add(item);
            else markedPackages.Remove(item);
            item.Shortcut = selected && CanCreateShortcut(item);
            row.Cells[0].Value = selected;
            row.Cells[5].Value = item.Shortcut;
            CountSelection(item.Group, selected ? 1 : -1);
            UpdateActions();
        }

        private bool CanCreateShortcut(Package item)
        {
            return !item.IsAndroid && (services || BarsReleaseCatalog.HasSilentProfile(item.Name));
        }

        private void PaintCheck(object sender, DataGridViewCellPaintingEventArgs args)
        {
            if (args.RowIndex < 0) return;
            var group = grid.Rows[args.RowIndex].Tag as VersionGroup;
            if (args.ColumnIndex == 1 && group != null && group.SelectedCount > 0 && !expandedGroups.Contains(group.Key))
            {
                PaintGroupSelection(args, group);
                return;
            }
            if (args.ColumnIndex != 0 && args.ColumnIndex != 5) return;
            args.Paint(args.CellBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground);
            var item = grid.Rows[args.RowIndex].Tag as Package;
            if (item == null || (args.ColumnIndex == 5 && !CanCreateShortcut(item)))
            {
                if (group != null && args.ColumnIndex == 0)
                {
                    bool collapsed = !expandedGroups.Contains(group.Key);
                    TextRenderer.DrawText(args.Graphics, collapsed ? "▸" : "▾", groupFont,
                        args.CellBounds, Colors.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                args.Paint(args.CellBounds, DataGridViewPaintParts.Border);
                args.Handled = true;
                return;
            }
            if (item.Local || item.CanDownload)
                ChoiceMark.DrawCell(args.Graphics, args.CellBounds, Colors, Equals(args.Value, true));
            else if (args.ColumnIndex == 0)
                ChoiceMark.DrawUnavailable(args.Graphics, args.CellBounds, Colors);
            else
                ChoiceMark.DrawDash(args.Graphics, args.CellBounds, grid.Font, Colors.Muted);
            args.Paint(args.CellBounds, DataGridViewPaintParts.Border);
            args.Handled = true;
        }

        private void PaintGroupSelection(DataGridViewCellPaintingEventArgs args, VersionGroup group)
        {
            args.Paint(args.ClipBounds, args.PaintParts & ~DataGridViewPaintParts.ContentForeground);
            var style = args.CellStyle;
            var content = Rectangle.FromLTRB(args.CellBounds.Left + style.Padding.Left + 2, args.CellBounds.Top,
                Math.Max(args.CellBounds.Left + style.Padding.Left + 2, args.CellBounds.Right - style.Padding.Right - 2),
                args.CellBounds.Bottom);
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            string badge = SelectedGroupCaption(group.SelectedCount);
            int gap = Math.Max(5, (int)Math.Round(8 * args.Graphics.DpiX / 96F));
            int badgeWidth = Math.Min(content.Width, TextRenderer.MeasureText(args.Graphics, badge, groupFont, Size.Empty, flags).Width);
            int labelWidth = Math.Min(Math.Max(0, content.Width - badgeWidth - gap),
                TextRenderer.MeasureText(args.Graphics, group.Label, groupFont, Size.Empty, flags).Width);
            bool selected = (args.State & DataGridViewElementStates.Selected) != 0;
            if (labelWidth > 0)
                TextRenderer.DrawText(args.Graphics, group.Label, groupFont,
                    new Rectangle(content.X, content.Y, labelWidth, content.Height),
                    selected ? style.SelectionForeColor : style.ForeColor, flags);
            if (badgeWidth > 0)
                TextRenderer.DrawText(args.Graphics, badge, groupFont,
                    new Rectangle(content.X + (labelWidth == 0 ? 0 : labelWidth + gap), content.Y, badgeWidth, content.Height),
                    Colors.Danger, flags);
            args.Handled = true;
        }

        private Package[] Selected()
        {
            return markedPackages.ToArray();
        }

        private Package SqlSelection()
        {
            var row = grid.CurrentRow;
            var package = row != null && row.Selected ? row.Tag as Package : null;
            return package != null && !package.IsAndroid &&
                (services || BarsSqlConfiguration.SupportsPackage(package.Name)) ? package : null;
        }

        private void UpdateSqlAction()
        {
            sql.Enabled = operation == null && !sqlOpen && SqlSelection() != null;
        }

        private void UpdateActions()
        {
            bool idle = operation == null && !sqlOpen;
            var selected = Selected();
            bool android = selected.Length > 0 && selected.All(item => item.IsAndroid);
            scan.Enabled = menu.Enabled = sourcePicker.Enabled = idle;
            UpdateSqlAction();
            download.Enabled = idle && selected.Any(item => !item.IsAndroid && item.CanDownload);
            if (!services) apply.Text = android ? "Копировать APK" : "Установить";
            apply.Enabled = idle && (android ? selected.All(item => item.Local || item.YandexFile != null) :
                selected.Length > 0 && selected.All(item => !item.IsAndroid && item.Local &&
                (services || BarsReleaseCatalog.HasSilentProfile(item.Name))));
            cancel.Text = installing ? "Прекратить ожидание" : "Отменить";
            cancel.Enabled = !idle;
        }

        private static string CheckServiceArchive(string path, CancellationToken token,
            Dictionary<string, ArchiveStamp> previous, ConcurrentDictionary<string, ArchiveStamp> next)
        {
            if (!ToolArchives.IsZip(path))
            {
                string[] entries;
                return ToolArchives.ReadStatus(ToolArchives.Inspect(path, token, out entries));
            }
            using (var input = File.OpenRead(WindowsFilePath.ForIo(path)))
            {
                ZipInspectionBatch.FileIdentity identity;
                bool identified = ZipInspectionBatch.ReadIdentity(input, out identity);
                var file = new FileInfo(path);
                var stamp = new ArchiveStamp { Length = input.Length, LastWrite = file.LastWriteTimeUtc,
                    Created = file.CreationTimeUtc, Identity = identity };
                ArchiveStamp cached;
                if (identified && previous.TryGetValue(path, out cached) && cached.Identity.Equals(identity) &&
                    cached.Length == stamp.Length && cached.LastWrite == stamp.LastWrite && cached.Created == stamp.Created)
                    stamp = cached;
                else
                {
                    try
                    {
                        stamp.Error = ToolArchives.ReadStatus(ToolArchives.ValidateOpenZip(input, path, token).Length == 0 ?
                            ToolArchives.ReadState.Damaged : ToolArchives.ReadState.Ready);
                    }
                    catch (InvalidDataException) { stamp.Error = ToolArchives.ReadStatus(ToolArchives.ReadState.Damaged); }
                }
                if (identified) next[path] = stamp;
                return stamp.Error;
            }
        }

        private async Task RefreshRows(CancellationToken token)
        {
            var files = new Dictionary<string, Package>(StringComparer.OrdinalIgnoreCase);
            var marked = new HashSet<string>(Selected().Select(item => item.RelativePath), StringComparer.OrdinalIgnoreCase);
            var shortcuts = new HashSet<string>(loadedPackages.Where(item => item.Shortcut)
                .Select(item => item.RelativePath), StringComparer.OrdinalIgnoreCase);
            var previousCache = new Dictionary<string, ArchiveStamp>(archiveCache, StringComparer.OrdinalIgnoreCase);
            var nextCache = new ConcurrentDictionary<string, ArchiveStamp>(StringComparer.OrdinalIgnoreCase);
            await Task.Run(() =>
            {
                foreach (string relative in BarsPackagePaths.LocalFiles(folder, services, token))
                    files.Add(relative, NewPackage(relative));
                var legacyByName = files.Values.ToLookup(item => item.Name, StringComparer.OrdinalIgnoreCase);
                foreach (var file in remote.OrderBy(item => item.Channel != "stable"))
                {
                    string relative = BarsPackagePaths.Official(file.fileName, file.Version, services);
                    Package package;
                    if (!files.TryGetValue(relative, out package))
                    {
                        var legacy = legacyByName[file.fileName].ToArray();
                        if (legacy.Length == 1) package = legacy[0];
                        else files.Add(relative, package = NewPackage(relative));
                    }
                    if (package.Remote == null) package.Remote = file;
                }
                foreach (var file in yandexFiles)
                {
                    string relative = BarsPackagePaths.Relative(file.Path, services);
                    Package package;
                    if (!files.TryGetValue(relative, out package))
                        files.Add(relative, package = NewPackage(relative));
                    package.YandexFile = file;
                }
                if (!services)
                {
                    string androidFolder = Path.Combine(Path.GetDirectoryName(folder), "_Android");
                    foreach (string relative in BarsPackagePaths.LocalFiles(androidFolder, BarsAndroidPackages.IsApk, token))
                        files.Add("_Android/" + relative, NewAndroidPackage(androidFolder, relative));
                    foreach (var file in androidFiles)
                    {
                        string relative = BarsAndroidPackages.Relative(file.Path);
                        string key = "_Android/" + relative;
                        Package package;
                        if (!files.TryGetValue(key, out package))
                            files.Add(key, package = NewAndroidPackage(androidFolder, relative));
                        package.YandexFile = file;
                    }
                }
                ZipCheckBatch.Run(files.Values.ToArray(), item => services && ToolArchives.IsZip(item.Path), (item, checkToken) =>
                {
                    checkToken.ThrowIfCancellationRequested();
                    item.Exists = File.Exists(item.Path);
                    if (!item.Exists) return item;
                    try
                    {
                        ToolsDeployment.SafePath(item.Path);
                        if (item.IsAndroid)
                            BarsAndroidPackages.Validate(item.Path);
                        else if (services)
                        {
                            item.LocalError = CheckServiceArchive(item.Path, checkToken, previousCache, nextCache);
                        }
                        else
                        {
                            if (new FileInfo(item.Path).Length < BarsReleaseCatalog.MinimumProgramBytes)
                            {
                                if (!item.CanDownload) files.Remove(item.RelativePath);
                                else item.LocalError = "Локальный установщик меньше 2 МБ. Скачай пакет заново";
                                return item;
                            }
                            BarsReleaseCatalog.ValidateExecutable(item.Path);
                        }
                        item.Local = String.IsNullOrEmpty(item.LocalError);
                    }
                    catch (InvalidDataException error) { item.LocalError = error.Message; }
                    catch (IOException) { item.LocalError = "Локальный файл недоступен"; }
                    catch (UnauthorizedAccessException) { item.LocalError = "Локальный файл недоступен"; }
                    return item;
                }, token);
            }, token);
            token.ThrowIfCancellationRequested();
            if (IsDisposed) return;
            archiveCache = new Dictionary<string, ArchiveStamp>(nextCache, StringComparer.OrdinalIgnoreCase);
            foreach (var package in files.Values)
                package.Version = BarsPackagePaths.PackageVersion(package.Name, package.Remote == null ? null : package.Remote.Version);

            if (loadedPackages.Length != 0 && TryUpdateRows(files))
            {
                UpdateActions();
                return;
            }
            loadedPackages = files.Values.ToArray();
            markedPackages.Clear();
            grid.Rows.Clear();
            rootGroups.Clear();
            IEnumerable<Package> grouped = files.Values;
            VersionGroup container = null;
            if (!services)
            {
                AddPackageRows(files.Values.Where(item => item.IsAndroid), marked, shortcuts,
                    AddGroup("android", "Android приложения", null));
                grouped = files.Values.Where(item => !item.IsAndroid);
            }
            if (services)
            {
                var standalone = files.Values.Where(item => !item.RelativePath.Contains("/")).ToArray();
                if (standalone.Length > 0)
                    AddPackageRows(standalone, marked, shortcuts, AddGroup("services:root", "_Services", null));
                grouped = files.Values.Where(item => item.RelativePath.Contains("/")).ToArray();
                if (grouped.Any()) container = AddGroup("services:bin", "_bin", null);
            }

            foreach (var release in grouped.Where(item => item.Version != null)
                .GroupBy(item => ReleaseNumber(item.Version)).OrderByDescending(group => group.Key))
            {
                var parent = AddGroup("release:" + release.Key, "Выпуск " + release.Key, container);
                foreach (var version in release.GroupBy(item => item.Version)
                    .OrderByDescending(group => RevisionNumber(group.Key)).ThenByDescending(group => group.Key))
                {
                    var child = AddGroup("version:" + version.Key, "Версия " + version.Key, parent);
                    AddPackageRows(version, marked, shortcuts, child);
                }
            }
            var unversioned = grouped.Where(item => item.Version == null).ToArray();
            if (unversioned.Length > 0)
                AddPackageRows(unversioned, marked, shortcuts, AddGroup("unversioned", "Без версии", container));
            InsertRows(0, rootGroups.SelectMany(VisibleRows));
            expandedGroups.IntersectWith(AllGroups(rootGroups).Select(group => group.Key));
            if (files.Count == 0) Log("Локальный комплект пуст. Проверь доступные пакеты в сети.");
            UpdateActions();
        }

        private void AddPackageRows(IEnumerable<Package> items, HashSet<string> marked, HashSet<string> shortcuts, VersionGroup group)
        {
            foreach (var item in items.OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase))
            {
                item.Shortcut = marked.Contains(item.RelativePath) && shortcuts.Contains(item.RelativePath);
                item.Group = group;
                group.Packages.Add(item);
                if (marked.Contains(item.RelativePath))
                {
                    markedPackages.Add(item);
                    CountSelection(group, 1);
                }
            }
        }

        private bool TryUpdateRows(Dictionary<string, Package> files)
        {
            if (files.Count != loadedPackages.Length) return false;
            foreach (var existing in loadedPackages)
            {
                Package incoming;
                if (!files.TryGetValue(existing.RelativePath, out incoming) ||
                    incoming.Version != existing.Version || incoming.Path != existing.Path) return false;
            }
            foreach (var existing in loadedPackages)
            {
                var incoming = files[existing.RelativePath];
                existing.Remote = incoming.Remote;
                existing.YandexFile = incoming.YandexFile;
                existing.Local = incoming.Local;
                existing.Exists = incoming.Exists;
                existing.LocalError = incoming.LocalError;
            }
            foreach (DataGridViewRow row in grid.Rows)
                if (row.Tag is Package) UpdatePackageRow(row, (Package)row.Tag);
            return true;
        }

        private DataGridViewRow PackageRow(Package item)
        {
            var row = (DataGridViewRow)grid.RowTemplate.Clone();
            row.CreateCells(grid);
            row.Tag = item;
            UpdatePackageRow(row, item);
            return row;
        }

        private void UpdatePackageRow(DataGridViewRow row, Package item)
        {
            string onlineSource = item.YandexFile != null ? Yandex : item.Remote != null ? Official : null;
            bool hasBothSources = item.Exists && onlineSource != null;
            string source = PackageSourceLabels.Combine(item.Exists ? PackageSourceLabels.LocalBundle : null, onlineSource);
            if (source.Length == 0) source = "—";

            string state = item.IsAndroid && (item.Local || item.YandexFile != null) ? "Можно копировать" :
                item.Local ? (services || BarsReleaseCatalog.HasSilentProfile(item.Name) ? "Готов к работе" : "Нет профиля тихой установки") : item.CanDownload ? "Можно скачать" : "Файл недоступен для скачивания";
            string failure;
            if (downloadErrors.TryGetValue(item.RelativePath, out failure)) state = failure;
            if (!String.IsNullOrEmpty(item.LocalError)) state = item.LocalError;
            string version = item.Version == null ? "—" : item.Version.ToString();
            if (item.Remote != null && !String.IsNullOrWhiteSpace(item.Remote.Channel))
                version += " / " + item.Remote.Channel;
            object[] values = { markedPackages.Contains(item), item.Name, version, source, state, item.Shortcut };
            for (int i = 0; i < values.Length; i++)
                if (!Object.Equals(row.Cells[i].Value, values[i])) row.Cells[i].Value = values[i];
            row.Cells[3].ToolTipText = hasBothSources
                ? source + "\r\nСовпадение содержимого с сетевой копией не подтверждено."
                : source;
            row.Cells[4].Tag = (!item.Local && !item.CanDownload) || !String.IsNullOrEmpty(item.LocalError) || !String.IsNullOrEmpty(failure);
            StylePackageStatus(row, item);
            row.Cells[4].ToolTipText = state;
            if (services) row.Cells[5].ToolTipText = "Ярлык на папку распаковки";
        }

        private void StylePackageStatus(DataGridViewRow row, Package item)
        {
            bool failed = Equals(row.Cells[4].Tag, true);
            TableRowStatus.Apply(row, 4, Colors, failed ? RowStatusTone.Unavailable :
                item.Local && !item.CanDownload ? RowStatusTone.Ready : RowStatusTone.Neutral);
        }

        private VersionGroup AddGroup(string key, string label, VersionGroup parent)
        {
            var group = new VersionGroup { Key = key, Label = label, Parent = parent };
            (parent == null ? rootGroups : parent.Children).Add(group);
            return group;
        }

        private string GroupLabel(VersionGroup group)
        {
            return group.SelectedCount == 0 || expandedGroups.Contains(group.Key) ? group.Label :
                group.Label + "  " + SelectedGroupCaption(group.SelectedCount);
        }

        private static string SelectedGroupCaption(int count) { return "Выбрано: " + count; }

        private void CountSelection(VersionGroup group, int change)
        {
            for (; group != null; group = group.Parent)
            {
                group.SelectedCount += change;
                if (group.Header != null) group.Header.Cells[1].Value = GroupLabel(group);
            }
        }

        private static IEnumerable<VersionGroup> AllGroups(IEnumerable<VersionGroup> groups)
        {
            foreach (var group in groups)
            {
                yield return group;
                foreach (var child in AllGroups(group.Children)) yield return child;
            }
        }

        private IEnumerable<DataGridViewRow> VisibleRows(VersionGroup group)
        {
            var row = (DataGridViewRow)grid.RowTemplate.Clone();
            row.CreateCells(grid, false, GroupLabel(group));
            group.Header = row;
            row.Tag = group;
            ApplyGroupStyle(row, group);
            row.Cells[1].Style.Padding = new Padding(6 + 10 * group.Depth, 3, 6, 3);
            yield return row;
            if (expandedGroups.Contains(group.Key))
            {
                foreach (var child in group.Children)
                    foreach (var childRow in VisibleRows(child)) yield return childRow;
                foreach (var package in group.Packages) yield return PackageRow(package);
            }
        }

        private void InsertRows(int index, IEnumerable<DataGridViewRow> rows)
        {
            var batch = rows.ToArray();
            if (batch.Length != 0) grid.Rows.InsertRange(index, batch);
        }

        private void ApplyGroupStyle(DataGridViewRow row, VersionGroup group)
        {
            Color background = group.Parent == null ? Colors.SurfaceAlt : BrandMotion.Mix(Colors.Surface, Colors.SurfaceAlt, 0.55F);
            row.DefaultCellStyle.Font = groupFont;
            row.DefaultCellStyle.BackColor = background;
            row.DefaultCellStyle.ForeColor = Colors.Text;
        }

        private static bool DescendsFrom(VersionGroup group, VersionGroup ancestor)
        {
            for (; group != null; group = group.Parent)
                if (group == ancestor) return true;
            return false;
        }

        private void ToggleGroup(VersionGroup group)
        {
            bool opened = expandedGroups.Add(group.Key);
            if (!opened) expandedGroups.Remove(group.Key);
            int start = group.Header.Index + 1;
            grid.SuspendLayout();
            try
            {
                if (opened)
                    InsertRows(start, group.Children.SelectMany(VisibleRows).Concat(group.Packages.Select(PackageRow)));
                else
                {
                    int end = start;
                    while (end < grid.Rows.Count)
                    {
                        var tag = grid.Rows[end].Tag;
                        var header = tag as VersionGroup;
                        var owner = header == null ? ((Package)tag).Group : header.Parent;
                        if (!DescendsFrom(owner, group)) break;
                        if (header != null) header.Header = null;
                        end++;
                    }
                    if (grid.CurrentRow != null && grid.CurrentRow.Index >= start && grid.CurrentRow.Index < end)
                        grid.CurrentCell = group.Header.Cells[1];
                    for (int index = end - 1; index >= start; index--) grid.Rows.RemoveAt(index);
                }
                group.Header.Cells[1].Value = GroupLabel(group);
            }
            finally { grid.ResumeLayout(); }
            grid.InvalidateRow(group.Header.Index);
        }

        private static int ReleaseNumber(Version version)
        {
            return version.Revision >= 0 ? version.Revision : version.Build >= 0 ? version.Build : version.Minor;
        }

        private static int RevisionNumber(Version version)
        {
            return version.Revision >= 0 ? version.Build : version.Build >= 0 ? version.Minor : version.Major;
        }
        private Package NewPackage(string relative)
        {
            return new Package { Name = relative.Split('/').Last(), RelativePath = relative,
                Path = YandexBundleSource.LocalPath(folder, "/" + relative) };
        }

        private static Package NewAndroidPackage(string root, string relative)
        {
            return new Package { RelativePath = "_Android/" + relative, AndroidRelative = relative,
                Name = Path.GetFileName(relative), Path = YandexBundleSource.LocalPath(root, "/" + relative) };
        }

        private async void ChangeSource(object sender, EventArgs args)
        {
            if (operation != null) return;
            remote.Clear();
            yandexFiles.Clear();
            catalog = null;
            downloadErrors.Clear();
            await Run("Проверяем локальный комплект…", false, token => { });
        }

        private async void Scan(object sender, EventArgs args)
        {
            if (operation != null) return;
            archiveCache.Clear();
            bool useYandex = sourcePicker.SelectedIndex == 1;
            await Run(useYandex ? "Проверяем Яндекс Диск…" : "Проверяем официальный репозиторий Барс…", false, token =>
            {
                if (useYandex)
                {
                    if (!services) ScanAndroid(token);
                    string branch = BarsPackagePaths.Branch(services);
                    try
                    {
                        yandexFiles = yandex.Scan(token, branch, BarsPackagePaths.Include)
                            .Where(file => BarsReleaseCatalog.ValidName(file.Path.Split('/').Last(), services) &&
                                (services || file.Size >= BarsReleaseCatalog.MinimumProgramBytes)).ToList();
                    }
                    catch (System.Net.WebException error)
                    {
                        token.ThrowIfCancellationRequested();
                        var response = error.Response as System.Net.HttpWebResponse;
                        bool missing = response != null && response.StatusCode == System.Net.HttpStatusCode.NotFound;
                        if (response != null) response.Dispose();
                        throw new IOException(missing ? "На Яндекс Диске не найдена папка " + branch + "." :
                            "Не удалось проверить каталог на Яндекс Диске.", error);
                    }
                }
                else
                {
                    var next = new BarsReleaseCatalog();
                    next.Login(token);
                    var found = next.Scan(services, token);
                    catalog = next;
                    remote = found;
                }
            });
        }

        private void ScanAndroid(CancellationToken token)
        {
            try
            {
                androidFiles = yandex.Scan(token, BarsPackagePaths.AndroidBranch, BarsPackagePaths.Include)
                    .Where(file => BarsAndroidPackages.IsApk(file.Path)).ToList();
            }
            catch (System.Net.WebException error)
            {
                token.ThrowIfCancellationRequested();
                var response = error.Response as System.Net.HttpWebResponse;
                bool missing = response != null && response.StatusCode == System.Net.HttpStatusCode.NotFound;
                if (response != null) response.Dispose();
                if (missing) androidFiles.Clear();
                Log(missing ? "На Яндекс Диске не найдена папка Android." : "Не удалось обновить каталог Android с Яндекс Диска.");
            }
            catch (InvalidDataException error) { Log("Каталог Android: " + error.Message); }
        }

        private void DownloadYandex(Package item, string original, CancellationToken token)
        {
            var file = item.YandexFile;
            string stage = "Скачиваем пакет";
            Action<long> report = bytes => progress.Report(new TransferProgress { Stage = stage, File = item.Name,
                Key = item.RelativePath, Bytes = bytes, Total = file.Size, Overall = file.Size > 0 ? Math.Min(.99, (double)bytes/file.Size) : -1 });
            new BundleTransfer(yandex).Download(file, bundleRoot, original, report, token, null,
                value => { stage = value; progress.Report(new TransferProgress { Stage = stage, File = item.Name, Key = item.RelativePath }); },
                part =>
                {
                    if (services) ToolArchives.ValidateDownload(part, item.Name, token);
                    else BarsReleaseCatalog.ValidateExecutable(part);
                });
        }

        private async void Download(object sender, EventArgs args)
        {
            var items = Selected().Where(item => !item.IsAndroid && item.CanDownload).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (items.Length == 0) return;
            await Run("Скачиваем выбранные пакеты", false, token =>
            {
                var destinations = items.ToDictionary(item => item, item => item.YandexFile == null
                    ? item.Path : BundleFolders.PackageDestination(bundleRoot, item.YandexFile.Path));
                var duplicate = destinations.GroupBy(entry => entry.Value, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
                if (duplicate != null)
                    throw new IOException("Выбранные пакеты сохраняются в один файл: " + duplicate.Key);
                var originals = destinations.ToDictionary(entry => entry.Key, entry =>
                {
                    token.ThrowIfCancellationRequested();
                    ToolsDeployment.SafePath(entry.Value);
                    return File.Exists(entry.Value) ? YandexBundleSource.Hash(entry.Value, token) : null;
                });
                var replacements = items.Where(item => originals[item] != null).Select(item => item.Name).ToArray();
                token.ThrowIfCancellationRequested();
                if (replacements.Length != 0)
                {
                    var answer = (DialogResult)Invoke((Func<DialogResult>)(() => BrandMessageBox.Show(this,
                        "Заменить локальные файлы после проверки?\r\n\r\n" + SelectionPreview(replacements), Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)));
                    if (answer != DialogResult.Yes) throw new OperationCanceledException();
                }
                using (items.Any(item => item.YandexFile != null) ?
                    BundleSession.Begin(bundleRoot, message => Invoke((MethodInvoker)(() => Log(message)))) : null)
                {
                var failed = new List<string>();
                foreach (var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (item.YandexFile != null) DownloadYandex(item, originals[item], token);
                        else catalog.Download(item.Remote, destinations[item], originals[item], services, token, progress.Report);
                        archiveCache.Remove(destinations[item]);
                        downloadErrors.Remove(item.RelativePath);
                    }
                    catch (Exception error)
                    {
                        if (!(error is IOException) && !(error is InvalidDataException) && !(error is UnauthorizedAccessException) && !(error is System.Net.WebException)) throw;
                        token.ThrowIfCancellationRequested();
                        string message = error is System.Net.WebException && item.YandexFile != null
                            ? "Не удалось скачать файл с Яндекс Диска." : error.Message;
                        downloadErrors[item.RelativePath] = message;
                        string detail = item.Name + ": " + message;
                        failed.Add(detail);
                    }
                }
                if (failed.Count == 1) throw new IOException(failed[0]);
                if (failed.Count > 1)
                {
                    Invoke((MethodInvoker)delegate { foreach (string detail in failed) Log(detail); });
                    throw new IOException("Не скачано файлов: " + failed.Count + ". Подробности в журнале.");
                }
                }
            }, downloadOperation:true);
        }

        private static string SelectionPreview(string[] names)
        {
            return String.Join("\r\n", names.Take(6)) + (names.Length > 6 ? "\r\nИ ещё " + (names.Length - 6) : "");
        }

        internal static string[] ApplyFolders(IEnumerable<string> names, bool services)
        {
            var packages = names.ToArray();
            var folders = packages.Select(name => services ? Path.GetFileNameWithoutExtension(name) :
                BarsReleaseCatalog.InstallFolderName(name)).ToArray();
            var conflicts = packages.Zip(folders, (name, folder) => new { name, folder })
                .GroupBy(item => item.folder, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(item => item.name)).ToArray();
            if (conflicts.Length != 0)
                throw new IOException("Эти пакеты используют одну папку. Оставь по одному пакету для каждой папки:\r\n\r\n" +
                    SelectionPreview(conflicts));
            return folders;
        }

        internal static string InstallStart(string[] folders)
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string root = Path.Combine(Path.GetPathRoot(windows), "Bars");
            return folders.Length == 1 ? Path.Combine(root, folders[0]) : root;
        }

        internal static string[] ApplyTargets(string destination, string[] folders, bool services)
        {
            if (!services && folders.Length == 1 && String.Equals(
                Path.GetFileName(destination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                folders[0], StringComparison.OrdinalIgnoreCase))
                return new[] { Path.GetFullPath(destination) };
            return folders.Select(name => YandexBundleSource.LocalPath(destination, "/" + name)).ToArray();
        }

        private async Task CopyAndroid(Package[] items)
        {
            if (items.Any(item => !item.Local && item.YandexFile == null)) return;
            string destination;
            using (var picker = new BrandPathDialog("Выбери папку для APK",
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                null, null, null, true, false, true, suggestNewFolder: true))
            {
                picker.SetTheme(Colors.Dark, false);
                if (ScopedDialogs.Show(this, picker) != DialogResult.OK) return;
                destination = picker.SelectedPath;
            }
            await Run("Копируем APK…", false, token =>
            {
                string scratch = items.Any(item => !item.Local)
                    ? Path.Combine(Path.GetTempPath(), "bars-android-" + Guid.NewGuid().ToString("N")) : null;
                try
                {
                    foreach (var item in items)
                    {
                        token.ThrowIfCancellationRequested();
                        string source = item.Path;
                        if (!item.Local)
                        {
                            new BundleTransfer(yandex).Download(item.YandexFile, scratch, null, bytes =>
                                progress.Report(new TransferProgress { Stage = "Получаем APK с Яндекс Диска", File = item.Name,
                                    Bytes = bytes, Total = item.YandexFile.Size }), token, null, null, BarsAndroidPackages.Validate,cacheRoot:destination);
                            source = BundleFolders.PackageDestination(scratch, item.YandexFile.Path);
                        }
                        long length = new FileInfo(source).Length;
                        BarsAndroidPackages.Copy(source, destination, item.AndroidRelative, token, bytes =>
                            progress.Report(new TransferProgress { Stage = "Копируем APK", File = item.Name,
                                Bytes = bytes, Total = length }));
                        progress.CompleteStep();
                        Log(item.Name + ": " + YandexBundleSource.LocalPath(destination, "/" + item.AndroidRelative));
                    }
                }
                finally
                {
                    if (scratch != null && Directory.Exists(scratch))
                    {
                        try { ToolsDeployment.SafePath(scratch); Directory.Delete(scratch, true); }
                        catch (IOException error) { Log("Временная копия APK: " + error.Message); }
                        catch (UnauthorizedAccessException error) { Log("Временная копия APK: " + error.Message); }
                    }
                }
            }, items.Length, downloadOperation:items.Any(item=>!item.Local));
        }

        private async void Apply(object sender, EventArgs args)
        {
            var items = Selected().OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (items.Length == 0) return;
            if (items.All(item => item.IsAndroid)) { await CopyAndroid(items); return; }
            if (items.Any(item => item.IsAndroid)) return;
            string[] folders;
            try { folders = ApplyFolders(items.Select(item => item.Name), services); }
            catch (IOException error) { BrandMessageBox.Show(this, error.Message, Text); return; }
            string destination;
            if (services)
            {
                using (var picker = new FolderBrowserDialog { Description = "Выбери папку для распаковки", ShowNewFolderButton = true })
                {
                    if (ScopedDialogs.Show(this, picker) != DialogResult.OK) return;
                    destination = picker.SelectedPath;
                }
            }
            else
            {
                using (var picker = new BrandPathDialog("Выбери папку для установки", InstallStart(folders),
                    null, null, null, true, false, true, suggestNewFolder: true))
                {
                    picker.SetTheme(Colors.Dark, false);
                    if (ScopedDialogs.Show(this, picker) != DialogResult.OK) return;
                    destination = picker.SelectedPath;
                }
            }
            string[] targets;
            try { targets = ApplyTargets(destination, folders, services); }
            catch (IOException error) { BrandMessageBox.Show(this, error.Message, Text); return; }
            string confirmation = services
                ? "Распаковать выбранные архивы в " + destination + "?\r\n\r\n" + SelectionPreview(items.Select(item => item.Name).ToArray())
                : "Установить " + (items.Length == 1 ? "выбранную программу" : "выбранные программы") +
                    " в эту папку?\r\n\r\n" + (targets.Length == 1 ? targets[0] : destination);
            if (!services)
            {
                var unverified = items.Where(item => !BarsReleaseCatalog.HasReferenceDigest(item.Name,
                    item.Digest)).Select(item => item.Name).ToArray();
                if (unverified.Length > 0)
                    confirmation += "\r\n\r\nДля следующих установщиков нет контрольной суммы. Продолжай только для файлов из доверенного источника:\r\n" +
                        String.Join("\r\n", unverified.Take(5)) + (unverified.Length > 5 ? "\r\nИ ещё " + (unverified.Length - 5) : "");
            }
            if (BrandMessageBox.Show(this, confirmation, Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            string stage = services ? "Выполняется распаковка…" : "Выполняется тихая установка…";
            var sqlAfterInstall = new List<BarsSqlConfiguration.Target>();
            CancellationToken applyToken = CancellationToken.None;
            await Run(stage, !services, token =>
            {
                applyToken = token;
                for (int i = 0; i < items.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    ToolsDeployment.SafePath(items[i].Path);
                    if (File.Exists(targets[i]) || (services && Directory.Exists(targets[i])))
                        throw new IOException("Папка или файл уже существует: " + targets[i] + ".");
                }
                for (int i = 0; i < items.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    ToolsDeployment.SafePath(items[i].Path);
                    ToolsDeployment.SafePath(targets[i]);
                    string packageName = items[i].Name;
                    string step = "[" + (i + 1) + "/" + items.Length + "] " + stage;
                    progress.Report(new TransferProgress { Stage = step, File = packageName });
                    if (services)
                    {
                        Extract(items[i].Path, targets[i], token, update =>
                        {
                            if (update.CleanupWarning) { Log(update.Stage); return; }
                            update.Stage = step;
                            update.File = packageName;
                            progress.Report(update);
                        });
                        if (items[i].Shortcut) CreateServiceShortcut(targets[i]);
                        deployedFolders[packageName] = targets[i];
                    }
                    else
                    {
                        bool reboot = Install(items[i], targets[i], token);
                        deployedFolders[packageName] = targets[i];
                        if (BarsSqlConfiguration.OfferAfterInstall(packageName))
                            sqlAfterInstall.Add(BarsSqlConfiguration.ForInstalledPackage(packageName, targets[i]));
                        if (reboot)
                        {
                            progress.CompleteStep();
                            Log(packageName + ": установлен.");
                            throw new IOException("Пакет установлен. Для продолжения требуется перезагрузка.");
                        }
                    }
                    progress.CompleteStep();
                    Log(packageName + (services ? ": распакован." : ": установлен."));
                }
            }, items.Length);
            if (sqlAfterInstall.Count > 0 && !applyToken.IsCancellationRequested) await ShowBatchSqlSettings(sqlAfterInstall);
        }

        private void CreateServiceShortcut(string folder)
        {
            try
            {
                Invoke((MethodInvoker)(() => ToolsDeployment.FolderShortcutAt(folder,
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))));
            }
            catch (Exception error)
            {
                Log("Папка распакована. Не удалось создать ярлык для «" + Path.GetFileName(folder) + "». " + error.GetBaseException().Message);
            }
        }

        private void Extract(string path, string target, CancellationToken token, Action<TransferProgress> report)
        {
            if (Directory.Exists(target) || File.Exists(target))
                throw new IOException("Папка или файл уже существует: " + target + ".");
            string staging = Path.Combine(Path.GetDirectoryName(target), ".bars-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                string copy = Path.Combine(staging, Path.GetFileName(path));
                using (var input = File.OpenRead(path))
                using (var output = File.Create(copy))
                {
                    var buffer = new byte[65536];
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count);
                    }
                }
                var prepared = ToolArchives.Extract(copy, token, report, false);
                token.ThrowIfCancellationRequested();
                Directory.Move(prepared, target);
            }
            finally { PackageZipExtraction.CleanupFolder(staging, "Не удалось удалить временную папку:", report); }
        }

        private bool Install(Package item, string destination, CancellationToken token)
        {
            string path = item.Path;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                BarsReleaseCatalog.VerifySilentProfile(path, item.Digest);
                token.ThrowIfCancellationRequested();
                string installPath = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar);
                if (installPath.Length == 2 && installPath[1] == ':') installPath += "\\.";
                var info = new ProcessStartInfo(path, "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTEXITCODE=3010 /DIR=\"" +
                    installPath + "\" /MERGETASKS=\"" + (item.Shortcut ? "desktopicon" : "!desktopicon") + "\"")
                { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) };
                var process = Process.Start(info);
                if (process == null) throw new IOException("Не удалось запустить установщик.");
                try
                {
                    var wait = Stopwatch.StartNew();
                    while (!process.WaitForExit(200))
                    {
                        if (!token.IsCancellationRequested && wait.Elapsed < TimeSpan.FromMinutes(20)) continue;
                        var pending = new InstallerStillRunningException(process, Path.GetFileName(path));
                        process = null; // The completion task now owns the process.
                        throw pending;
                    }
                    if (process.ExitCode != 0 && process.ExitCode != 3010)
                        throw new IOException("Установщик завершился с кодом " + process.ExitCode + ".");
                    BarsReleaseCatalog.VerifyInstalledProgram(path, destination);
                    return process.ExitCode == 3010;
                }
                finally { if (process != null) process.Dispose(); }
            }
        }

        private async Task Run(string stage, bool install, Action<CancellationToken> work, int steps = 0, bool downloadOperation=false)
        {
            if (operation != null) return;
            using (var cancellation = new CancellationTokenSource())
            using (var pause = downloadOperation?new DownloadPause(progress,cancellation.Token):null)
            {
                operation = cancellation;
                installing = install;
                UpdateActions();
                Log(stage);
                if (steps > 0) progress.BeginOperation(stage, tasks: steps, showElapsed: true);
                else progress.Stage(stage);
                bool refreshed = false;
                IDisposable lease = null;
                InstallerStillRunningException detached = null;
                try
                {
                    if (install) lease = await WindowsOperationQueue.EnterAsync(() =>
                    {
                        string waiting = WindowsOperationQueue.WaitingFor(WindowsOperationQueue.Resource.BarsPrograms);
                        Log(waiting);
                        progress.Stage(waiting);
                    }, () => IsDisposed || cancellation.IsCancellationRequested,
                        WindowsOperationQueue.Resource.BarsPrograms, "установка программ Барс");
                    try { await Task.Run(() => work(cancellation.Token)); }
                    catch (InstallerStillRunningException error) { detached = error; throw; }
                    finally
                    {
                        if (lease != null)
                            WindowsOperationQueue.ReleaseAfter(lease, detached == null ? null : detached.Completion,
                                detached == null ? null : detached.PackageName);
                    }
                    if (steps > 0) progress.Stage("Обновляем список…");
                    await RefreshRows(cancellation.Token);
                    refreshed = true;
                    progress.Stage("Готово", complete:true);
                    Log("Готово.");
                }
                catch (OperationCanceledException) { progress.Stage("Действие отменено.", cancelled:true); Log("Действие отменено."); }
                catch (Exception error) { progress.Stage(error.Message, failed:true); Log(error.Message); }
                {
                    BundleSession.CleanIdle(bundleRoot, Log);
                    try { if (!refreshed && !cancellation.IsCancellationRequested && !closeAfterOperation) await RefreshRows(cancellation.Token); }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { Log(error.Message); }
                    operation = null;
                    installing = false;
                    UpdateActions();
                }
            }
            if (closeAfterOperation && !IsDisposed) Close();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) groupFont.Dispose();
        }
        private void Log(string text)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                try { BeginInvoke((MethodInvoker)(() => Log(text))); }
                catch (InvalidOperationException) { }
                return;
            }
            journal.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + Environment.NewLine);
        }
    }
}
