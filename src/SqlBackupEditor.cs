using System;
using System.Data.SqlClient;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal enum SqlBackupLayout { PairedCards, StackedCards, SingleCard, SplitSchedule, ScheduleSidebar }

    internal sealed class SqlBackupEditor : BrandWindow
    {
        private const int ClockFieldWidth = 76, ClockSeparatorWidth = 16;
        private readonly bool sampleDatabases, allowScheduling;
        private bool saving;
        private readonly BrandButton create = ActionButton("Создать сценарий");
        private ThemePalette colors;
        private readonly ThemeToggleButton theme = new ThemeToggleButton { AccessibleName = "Переключить тему" };
        private readonly BrandTextBox source = PathField("Папка с базами"), destination = PathField("Папка для копий");
        private readonly BrandComboBox server = Choice("Экземпляр SQL Server"), database = Choice("База данных"),
            scenario = Choice("Сценарий копирования"), account = Choice("Права задачи Windows"),
            hour = Choice("Часы"), minute = Choice("Минуты");
        private readonly Label scenarioHint = Description(), accountHint = Description();
        private readonly FlushLabel feedback = new FlushLabel { Dock = DockStyle.Fill, Margin = Padding.Empty,
            WrapLines = true, WrapLongWords = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly BrandButton review = ActionButton("Проверить настройки");
        private CancellationTokenSource pendingRead;
        private bool databaseReadVisible;
        private readonly Font headingFont = new Font("Segoe UI", 16F, FontStyle.Bold);
        private readonly Font sectionFont = new Font("Segoe UI", 10F, FontStyle.Bold);
        private readonly Font statusFont = new Font("Segoe UI", 9F, FontStyle.Bold);

        internal SqlBackupEditor(bool dark, bool sampleDatabases, SqlBackupLayout layout = SqlBackupLayout.StackedCards, bool allowScheduling = false)
        {
            SuspendLayout();
            this.sampleDatabases = sampleDatabases;
            this.allowScheduling = allowScheduling && !sampleDatabases;
            Text = "Резервное копирование базы данных Барса";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            Icon = BrandAssets.LoadIcon();
            Font = new Font("Segoe UI", 10F);
            const int headerHeight = 33;
            const int statusHeight = 27;
            const int headerGap = 12;
            const int footerHeight = ModuleNavigation.FooterButtonHeight;
            var shell = Rows(headerHeight, headerGap, 0, statusHeight, ModuleNavigation.ActionGap, footerHeight);
            shell.Padding = new Padding(22, 16, 22, 18);
            Controls.Add(shell);

            var header = Pair(0, 90);
            var title = Label("Резервное копирование БД");
            title.Font = headingFont;
            header.Controls.Add(title, 0, 0);
            theme.Size = ThemeToggleButton.StandardSize(1F);
            theme.Anchor = AnchorStyles.Right;
            theme.Margin = Padding.Empty;
            header.Controls.Add(theme, 1, 0);
            shell.Controls.Add(header, 0, 0);

            var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            float displayScale;
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero)) displayScale = graphics.DpiX / 96f;
            bool useColumns = layout == SqlBackupLayout.StackedCards &&
                workArea.Height < 710 * displayScale && workArea.Width >= 660 * displayScale;
            var workspace = BuildWorkspace(layout, useColumns);
            feedback.Font = statusFont;
            var viewport = new FillContentPanel(workspace) { Margin = Padding.Empty };
            shell.Controls.Add(viewport, 0, 2);
            shell.Controls.Add(feedback, 0, 3);
            WrappedStatusLayout.Bind(shell, 3, feedback, statusHeight);
            int width = useColumns ? 920 :
                layout == SqlBackupLayout.StackedCards || layout == SqlBackupLayout.SingleCard ? 776 : 900;
            ClientSize = new Size(width, workspace.MinimumSize.Height + shell.Padding.Vertical + headerHeight + headerGap
                + statusHeight + ModuleNavigation.ActionGap + footerHeight);

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var close = ActionButton("Закрыть");
            close.DialogResult = DialogResult.Cancel;
            close.Click += delegate { Close(); };
            CancelButton = close;
            ModuleNavigation.FooterWithHeight(footer, false, footerHeight, this.allowScheduling
                ? new[] { create, review, close } : new[] { review, close });
            shell.Controls.Add(footer, 0, 5);
            footer.Layout += delegate
            {
                if (!IsHandleCreated) return;
                int height = ModuleNavigation.PreferredFooterHeight(footer);
                if (shell.RowStyles[5].Height != height) shell.RowStyles[5].Height = height;
            };
            viewport.Layout += delegate {
                int inset = Math.Max(0, viewport.Width - viewport.ClientSize.Width);
                if (footer.Padding.Right != inset) footer.Padding = new Padding(0, 0, inset, 0);
            };

            scenario.Items.AddRange(new object[] { "Ежедневно", "По календарным датам" });
            account.Items.AddRange(useColumns ? new object[] { "Без повышения", "С повышением" } :
                new object[] { "Без повышения прав", "С повышенными правами" });
            AddTimeValues(hour, 24, 23);
            AddTimeValues(minute, 60, 0);
            scenario.SelectedIndexChanged += delegate { UpdateDescriptions(); };
            account.SelectedIndexChanged += delegate { UpdateDescriptions(); };
            scenario.SelectedIndex = account.SelectedIndex = 0;
            if (sampleDatabases)
            {
                source.Text = @"C:\DataKrat\db";
                destination.Text = @"D:\Резервные копии Барса";
                server.Items.Add(Environment.MachineName + @"\SQLEXPRESS");
                server.SelectedIndex = 0;
            }
            server.SelectedIndexChanged += async delegate { await ReadDatabases(); };
            source.TextChanged += async delegate { await ReadDatabases(); };
            database.SelectedIndexChanged += delegate { UpdateReview(); };
            destination.TextChanged += delegate { UpdateReview(); };
            review.Click += async delegate { await Review(); };
            create.Click += async delegate { await SaveSchedule(); };
            FormClosing += (sender, args) => { if (saving) args.Cancel = true; };
            theme.Click += delegate { SetTheme(!colors.Dark); };
            FormClosed += delegate { if (pendingRead != null) pendingRead.Cancel(); };
            SetTheme(dark);
            NativeWindowTheme.Bind(this, () => colors.Dark);
            Shown += async delegate
            {
                WindowPlacement.Constrain(this);
                using (var graphics = CreateGraphics()) theme.Size = ThemeToggleButton.StandardSize(graphics.DpiX / 96F);
                if (sampleDatabases) { await ReadDatabases(); return; }
                try
                {
                    string[] instances = await Task.Run(() => BarsSqlDiscovery.LocalInstances());
                    if (IsDisposed) return;
                    server.Items.AddRange(instances.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                    if (server.Items.Count != 0) server.SelectedIndex = 0;
                    else SetFeedback("Локальные экземпляры SQL Server не найдены", false);
                }
                catch (Exception error)
                {
                    if (!IsDisposed) SetFeedback("Не удалось прочитать список экземпляров SQL: " + error.GetBaseException().Message, false);
                }
            };
            UpdateReview();
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            PerformAutoScale();
            ResumeLayout(true);
        }

        private static BufferedLayoutPanel Rows(params int[] heights)
        {
            var table = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = heights.Length, Margin = Padding.Empty };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in heights) table.RowStyles.Add(height == 0 ?
                new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
            return table;
        }

        private static BufferedLayoutPanel Pair(int left, int right)
        {
            var table = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            table.ColumnStyles.Add(new ColumnStyle(left == 0 ? SizeType.Percent : SizeType.Absolute, left == 0 ? 100 : left));
            table.ColumnStyles.Add(new ColumnStyle(right == 0 ? SizeType.Percent : SizeType.Absolute, right == 0 ? 100 : right));
            return table;
        }

        private static Control Two(Control first, Control second, int rightWidth = 0)
        {
            var table = Pair(0, rightWidth);
            first.Margin = new Padding(0, 0, ModuleNavigation.ActionGap, 0);
            table.Controls.Add(first, 0, 0);
            table.Controls.Add(second, 1, 0);
            return table;
        }

        private Control BuildWorkspace(SqlBackupLayout variant, bool useColumns)
        {
            bool selected = variant == SqlBackupLayout.StackedCards;
            int captionHeight = selected ? 29 : 24;
            Func<string, Label> caption = text =>
            {
                var label = Label(text);
                if (selected) label.Padding = new Padding(0, 0, 0, 4);
                return label;
            };
            bool stacked = selected || variant == SqlBackupLayout.SingleCard;
            bool inlineFolders = stacked || variant == SqlBackupLayout.SplitSchedule;
            bool pairedDatabase = stacked || variant == SqlBackupLayout.SplitSchedule;
            bool separateDestination = variant == SqlBackupLayout.ScheduleSidebar;

            var input = pairedDatabase ? Rows(selected ? 22 : 30, captionHeight, 46, selected ? 4 : 10, captionHeight, 46) : Rows(30, 24, 92, 10, 24, 46, 10, 24, 46);
            input.Controls.Add(SectionTitle("База данных на объекте"), 0, 0);
            input.Controls.Add(caption("Папка с файлами базы данных:"), 0, 1);
            input.Controls.Add(PathRow(source, "Выбери папку с файлами базы данных", inlineFolders), 0, 2);
            if (pairedDatabase)
            {
                input.Controls.Add(Two(caption("SQL сервер:"), caption("База данных:")), 0, 4);
                input.Controls.Add(Two(server, database), 0, 5);
            }
            else
            {
                input.Controls.Add(Label("SQL сервер:"), 0, 4);
                input.Controls.Add(server, 0, 5);
                input.Controls.Add(Label("База данных:"), 0, 7);
                input.Controls.Add(database, 0, 8);
            }

            var title = Rows(selected ? 22 : 30);
            title.Controls.Add(SectionTitle("Расписание резервного копирования"), 0, 0);
            bool inlineDestination = stacked || separateDestination;
            var target = Rows(captionHeight, inlineDestination ? 46 : 92);
            target.Controls.Add(caption("Папка для резервных копий:"), 0, 0);
            target.Controls.Add(PathRow(destination, "Выбери папку для резервных копий", inlineDestination), 0, 1);
            var schedule = useColumns ? Rows(46, 38, 46) :
                stacked ? Rows(captionHeight, 46, selected ? 27 : 42) : Rows(24, 46, 72, 24, 46);
            var time = TimeFields(selected ? ClockFieldWidth : 70);
            if (useColumns)
            {
                schedule.Controls.Add(Two(caption("Сценарий:"), scenario), 0, 0);
                schedule.Controls.Add(scenarioHint, 0, 1);
                schedule.Controls.Add(Two(caption("Время ежедневно:"), time, 2 * ClockFieldWidth + ClockSeparatorWidth), 0, 2);
            }
            else if (stacked)
            {
                int clockWidth = selected ? 2 * ClockFieldWidth + ClockSeparatorWidth : 0;
                schedule.Controls.Add(Two(caption("Сценарий копирования:"), caption("Время ежедневно:"), clockWidth), 0, 0);
                schedule.Controls.Add(Two(scenario, time, clockWidth), 0, 1);
                schedule.Controls.Add(scenarioHint, 0, 2);
            }
            else
            {
                schedule.Controls.Add(Label("Сценарий копирования:"), 0, 0);
                schedule.Controls.Add(scenario, 0, 1);
                schedule.Controls.Add(scenarioHint, 0, 2);
                schedule.Controls.Add(Label("Время ежедневно:"), 0, 3);
                schedule.Controls.Add(time, 0, 4);
            }

            var runMode = useColumns ? Rows(46, 38) :
                Rows(variant == SqlBackupLayout.SplitSchedule ? new[] { 30, 24, 46, 48 } : new[] { captionHeight, 46, selected ? 27 : 48 });
            if (useColumns)
            {
                runMode.Controls.Add(Two(caption("Права задачи:"), account), 0, 0);
                runMode.Controls.Add(accountHint, 0, 1);
            }
            else
            {
                int offset = runMode.RowCount - 3;
                if (offset > 0) runMode.Controls.Add(SectionTitle("Права запуска"), 0, 0);
                runMode.Controls.Add(caption("Запуск задачи Windows:"), 0, offset);
                runMode.Controls.Add(account, 0, offset + 1);
                runMode.Controls.Add(accountHint, 0, offset + 2);
            }

            if (useColumns)
                return Beside(CardAround(Stack(input, target)), CardAround(Stack(title, schedule, runMode)));

            Control content;
            switch (variant)
            {
                case SqlBackupLayout.PairedCards:
                    content = Beside(CardAround(input), CardAround(Stack(title, target, schedule, runMode)));
                    break;
                case SqlBackupLayout.StackedCards:
                    content = Stack(CardAround(input), CardAround(StackWithGap(2, title, target, schedule, runMode)));
                    break;
                case SqlBackupLayout.SingleCard:
                    content = CardAround(Stack(input, title, target, schedule, runMode));
                    break;
                case SqlBackupLayout.SplitSchedule:
                    content = Stack(CardAround(input), Beside(CardAround(Stack(title, target, schedule)), CardAround(runMode, stretch: false), 56));
                    break;
                default:
                    content = Beside(CardAround(Stack(input, target)), CardAround(Stack(title, schedule, runMode)), 57);
                    break;
            }
            return content;
        }

        private Control TimeFields(int fieldWidth)
        {
            var time = Pair(fieldWidth, 0);
            time.ColumnStyles.Insert(1, new ColumnStyle(SizeType.Absolute, ClockSeparatorWidth));
            time.ColumnCount = 3;
            time.Controls.Add(hour, 0, 0);
            var separator = new HoverFreeLabel { Text = ":", TextAlign = ContentAlignment.MiddleCenter,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty, Height = hour.Height };
            hour.SizeChanged += delegate { separator.Height = hour.Height; };
            time.Controls.Add(separator, 1, 0);
            time.Controls.Add(minute, 2, 0);
            return time;
        }

        private static int ContentHeight(Control control)
        {
            var table = control as TableLayoutPanel;
            return table == null ? control.MinimumSize.Height : (int)table.RowStyles.Cast<RowStyle>().Sum(row => row.Height);
        }

        private static Control Stack(params Control[] groups)
        {
            return StackWithGap(ModuleNavigation.ActionGap, groups);
        }

        private static Control StackWithGap(int gap, params Control[] groups)
        {
            var heights = groups.SelectMany(control => new[] { ContentHeight(control), gap }).ToArray();
            var stack = Rows(heights.Take(heights.Length - 1).ToArray());
            stack.MinimumSize = new Size(0, heights.Sum() - gap);
            for (int i = 0; i < groups.Length; i++) stack.Controls.Add(groups[i], 0, 2 * i);
            return stack;
        }

        private static Control Beside(Control first, Control second, int leftShare = 50)
        {
            var panel = Pair(0, 0);
            panel.ColumnStyles[0].Width = leftShare;
            panel.ColumnStyles[1].Width = 100 - leftShare;
            panel.MinimumSize = new Size(0, Math.Max(ContentHeight(first), ContentHeight(second)));
            panel.RowStyles[0] = new RowStyle(SizeType.Absolute, panel.MinimumSize.Height);
            first.Margin = new Padding(0, 0, ModuleNavigation.ActionGap, 0);
            panel.Controls.Add(first, 0, 0);
            panel.Controls.Add(second, 1, 0);
            return panel;
        }

        private static Control CardAround(Control fields, bool stretch = true)
        {
            int fieldsHeight = ContentHeight(fields);
            fields.Dock = DockStyle.Top;
            fields.Height = fieldsHeight;
            var card = new Card { Dock = stretch ? DockStyle.Fill : DockStyle.Top, Margin = Padding.Empty,
                Padding = new Padding(12, 10, 12, 10), MinimumSize = new Size(0, fieldsHeight + 20),
                Height = fieldsHeight + 20 };
            card.Controls.Add(fields);
            return card;
        }

        private Control PathRow(BrandTextBox field, string title, bool inline)
        {
            var table = inline ? Pair(0, 195) : Rows(46, 46);
            var frame = new PathFieldFrame(field) { Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, inline ? ModuleNavigation.ActionGap : 0, 4) };
            var pick = ActionButton("Выбрать папку");
            pick.Margin = new Padding(0, 2, 0, 4);
            pick.AccessibleName = title;
            pick.Click += delegate
            {
                using (var dialog = new BrandPathDialog(title, field.Text, null, null, null, true, false, false))
                    if (ScopedDialogs.Show(this, dialog) == DialogResult.OK) field.Text = dialog.SelectedPath;
            };
            table.Controls.Add(frame, 0, 0);
            table.Controls.Add(pick, inline ? 1 : 0, inline ? 0 : 1);
            return table;
        }

        private static Label Description()
        {
            return new FlushLabel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleLeft, WrapLines = true };
        }

        private static Label Label(string text)
        {
            return new InputCaptionLabel { Text = text, TextAlign = ContentAlignment.MiddleLeft,
                Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true };
        }

        private Label SectionTitle(string text)
        {
            var label = Label(text);
            label.Font = sectionFont;
            return label;
        }

        private static BrandTextBox PathField(string name)
        {
            return new BrandTextBox { AccessibleName = name, ReadOnly = true };
        }

        private static BrandComboBox Choice(string name)
        {
            var choice = new BrandComboBox { AccessibleName = name, DropDownStyle = ComboBoxStyle.DropDownList,
                DrawMode = DrawMode.OwnerDrawFixed, UseManagedPopup = true, Dock = DockStyle.Fill,
                Margin = Padding.Empty, IntegralHeight = false };
            Action fit = () => choice.ItemHeight = (int)Math.Round(choice.Font.Height * 1.65);
            choice.FontChanged += delegate { fit(); };
            fit();
            return choice;
        }

        private static BrandButton ActionButton(string text)
        {
            return new BrandButton { Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        private static void AddTimeValues(ComboBox field, int count, int selected)
        {
            field.Items.AddRange(Enumerable.Range(0, count).Select(i => i.ToString("00", CultureInfo.InvariantCulture)).ToArray());
            field.SelectedIndex = selected;
        }

        private void UpdateDescriptions()
        {
            scenarioHint.Text = scenario.SelectedIndex == 0 ? "Семь копий с перезаписью одноимённого файла на следующей неделе."
                : "Имя копии содержит дату. Старые копии сохраняются без ограничений их количества.";
            accountHint.Text = account.SelectedIndex == 0 ? "От текущего пользователя, пока открыт его сеанс Windows."
                : "Запуск вне сеанса. При регистрации потребуется пароль Windows.";
        }

        private void UpdateReview()
        {
            review.Enabled = !saving && !databaseReadVisible && database.SelectedIndex >= 0 && destination.Text.Length != 0;
            create.Enabled = review.Enabled && allowScheduling;
        }

        private void SetFeedback(string text, bool? success = null)
        {
            if (feedback.Text != text) ApplicationJournal.Event("Бэкап базы данных", "backup.status", text, success.HasValue ? "success=" + success : null);
            feedback.Text = text;
            feedback.ForeColor = success.HasValue ? (success.Value ? colors.Good : colors.Danger) : colors.Muted;
        }

        private async Task ReadDatabases()
        {
            if (pendingRead != null) pendingRead.Cancel();
            if (server.SelectedIndex < 0 || source.Text.Length == 0)
            {
                pendingRead = null;
                databaseReadVisible = false;
                database.ReplaceChoices(Array.Empty<string>(), null);
                database.Enabled = false;
                SetFeedback("Выбери папку с файлами базы данных и экземпляр SQL Server.");
                UpdateReview();
                return;
            }
            var request = new CancellationTokenSource();
            pendingRead = request;
            string instance = server.Text, directory = source.Text;
            using (new DelayedOperationFeedback(() =>
            {
                if (IsDisposed || pendingRead != request || request.IsCancellationRequested) return;
                databaseReadVisible = true;
                database.Enabled = false;
                UpdateReview();
                SetFeedback("Читаем список баз…");
            }))
            {
                try
                {
                    var names = sampleDatabases
                        ? new[] { "Bars_Демонстрация", "Bars_Учебная" }
                        : await DatabaseNames(instance, directory, request.Token);
                    if (IsDisposed || request.IsCancellationRequested) return;
                    string selected = names.Contains(database.Text) ? database.Text : names.FirstOrDefault();
                    database.ReplaceChoices(names, selected);
                    SetFeedback(sampleDatabases ? "Тестовый режим. Базы из примера. Задача и файлы не создаются."
                        : names.Length == 0 ? "В выбранной папке нет доступных баз этого экземпляра."
                        : allowScheduling ? "Выбери базу данных и параметры расписания."
                        : "Тестовый режим. Список прочитан из SQL Server.");
                }
                catch (OperationCanceledException) { }
                catch (Exception error)
                {
                    if (!IsDisposed && !request.IsCancellationRequested)
                    {
                        database.ReplaceChoices(Array.Empty<string>(), null);
                        SetFeedback("Не удалось получить список баз: " + error.GetBaseException().Message, false);
                    }
                }
                finally
                {
                    if (pendingRead == request)
                    {
                        pendingRead = null;
                        databaseReadVisible = false;
                        if (!IsDisposed)
                        {
                            database.Enabled = database.Items.Count != 0;
                            UpdateReview();
                        }
                    }
                    request.Dispose();
                }
            }
        }

        private static async Task<string[]> DatabaseNames(string server, string folder, CancellationToken token)
        {
            var settings = new SqlConnectionStringBuilder { DataSource = server, InitialCatalog = "master",
                IntegratedSecurity = true, ConnectTimeout = 4, ApplicationName = "Менеджер автоматизации Барс" };
            string directory = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            using (var connection = new SqlConnection(settings.ConnectionString))
            using (var command = connection.CreateCommand())
            {
                command.CommandTimeout = 5;
                command.CommandText = "SELECT d.name, f.physical_name FROM sys.databases d JOIN sys.master_files f " +
                    "ON f.database_id = d.database_id WHERE d.database_id > 4 AND d.state = 0 " +
                    "AND f.file_id = 1 AND f.type = 0 AND HAS_DBACCESS(d.name) = 1 ORDER BY d.name";
                await connection.OpenAsync(token);
                using (var reader = await command.ExecuteReaderAsync(token))
                {
                    var names = new System.Collections.Generic.List<string>();
                    while (await reader.ReadAsync(token))
                    {
                        var parent = Path.GetDirectoryName(reader.GetString(1));
                        if (parent != null && String.Equals(parent.TrimEnd('\\', '/'), directory, StringComparison.OrdinalIgnoreCase))
                            names.Add(reader.GetString(0));
                    }
                    return names.ToArray();
                }
            }
        }

        private string Summary()
        {
            return "SQL сервер: " + server.Text + "\r\nБаза данных: " + database.Text +
                "\r\nСценарий: " + scenario.Text + "\r\nПапка с MDF: " + source.Text +
                "\r\nПапка для копий: " + destination.Text + "\r\nРасписание: ежедневно в " + hour.Text + ":" + minute.Text +
                "\r\nЗапуск: " + account.Text;
        }

        private async Task Review()
        {
            if (pendingRead != null || !review.Enabled) return;
            string summary = Summary();
            if (sampleDatabases)
            {
                BrandMessageBox.Show(this, summary + "\r\n\r\nТестовый режим. Задача и файлы не создаются.", "Параметры резервного копирования");
                return;
            }
            string instance = server.Text, selected = database.Text, directory = source.Text;
            review.Enabled = false;
            try
            {
                string details = await DescribeSource(instance, selected);
                if (IsDisposed || saving || pendingRead != null || instance != server.Text ||
                    selected != database.Text || directory != source.Text) return;
                summary += "\r\n\r\n" + details;
                if (!allowScheduling) summary += "\r\n\r\nТестовый режим. Задача и файлы не создаются.";
                BrandMessageBox.Show(this, summary, "Параметры резервного копирования");
            }
            catch (Exception error)
            {
                if (!IsDisposed) SetFeedback("Не удалось прочитать сведения о базе. " + error.GetBaseException().Message, false);
            }
            finally { if (!IsDisposed) UpdateReview(); }
        }

        private static async Task<string> DescribeSource(string server, string database)
        {
            var settings = new SqlConnectionStringBuilder { DataSource = server, InitialCatalog = database,
                IntegratedSecurity = true, Encrypt = true, TrustServerCertificate = true, ConnectTimeout = 4 };
            using (var connection = new SqlConnection(settings.ConnectionString))
            using (var command = connection.CreateCommand())
            {
                command.CommandTimeout = 5;
                command.CommandText =
                    "SELECT MAX(CASE WHEN file_id = 1 THEN physical_name END), SUM(CONVERT(bigint, size)) * 8192, " +
                    "SUM(CONVERT(bigint, FILEPROPERTY(name, 'SpaceUsed'))) * 8192 " +
                    "FROM sys.database_files WHERE type = 0";
                await connection.OpenAsync();
                using (var reader = await command.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync() || reader.IsDBNull(0))
                        throw new InvalidOperationException("Не удалось определить файл данных выбранной базы.");
                    string used = reader.IsDBNull(2) ? "не удалось определить"
                        : (reader.GetInt64(2) / 1048576D).ToString("N2", CultureInfo.CurrentCulture) + " МиБ";
                    return "Основной файл данных: " + reader.GetString(0) +
                        "\r\nВыделено в файлах данных: " + (reader.GetInt64(1) / 1048576D).ToString("N2", CultureInfo.CurrentCulture) + " МиБ" +
                        "\r\nЗанято в файлах данных: " + used;
                }
            }
        }

        private async Task SaveSchedule()
        {
            if (pendingRead != null || !create.Enabled) return;
            var plan = new SqlBackupSchedule
            {
                Server = server.Text, Database = database.Text, Source = source.Text, Destination = destination.Text,
                Hour = hour.SelectedIndex, Minute = minute.SelectedIndex, Calendar = scenario.SelectedIndex == 1,
                Elevated = account.SelectedIndex == 1, Account = SqlBackupSchedule.CurrentAccount()
            };
            if (BrandMessageBox.Show(this, Summary() + "\r\n\r\nСоздать или обновить ежедневную задачу для этой базы?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            string password = null;
            if (plan.Elevated)
            {
                using (var credentials = new BackupWindowsAccount(colors, plan.Account))
                {
                    if (ScopedDialogs.Show(this, credentials) != DialogResult.OK) return;
                    plan.Account = credentials.UserName;
                    password = credentials.Password;
                }
            }
            saving = true;
            foreach (Control control in Controls) control.Enabled = false;
            SetFeedback("Создаём сценарий и ежедневную задачу…");
            UpdateReview();
            try
            {
                await Task.Run(() => plan.Save(password));
                SetFeedback("Задача настроена. Сценарий: " + plan.CmdPath, true);
                BrandMessageBox.Show(this, "Задача: " + plan.TaskName + "\r\nСценарий: " + plan.CmdPath,
                    "Расписание настроено", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception error)
            {
                var system = error.GetBaseException() as System.ComponentModel.Win32Exception;
                string message = system != null && system.NativeErrorCode == 1223
                    ? "Запрос прав администратора отменён." : error.GetBaseException().Message;
                SetFeedback("Не удалось настроить расписание. " + message, false);
                BrandMessageBox.Show(this, message, "Расписание не настроено", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                password = null;
                saving = false;
                foreach (Control control in Controls) control.Enabled = true;
                UpdateReview();
            }
        }

        private sealed class BackupWindowsAccount : BrandWindow
        {
            private readonly BrandTextBox user, password;
            internal string UserName { get { return user.Text.Trim(); } }
            internal string Password { get { return password.Text; } }

            internal BackupWindowsAccount(ThemePalette palette, string defaultAccount)
            {
                Text = "Учётная запись Windows для задачи";
                Icon = BrandAssets.LoadIcon();
                AutoScaleDimensions = new SizeF(96, 96);
                AutoScaleMode = AutoScaleMode.Dpi;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                Font = new Font("Segoe UI", 10F);
                BackColor = palette.Canvas;
                ForeColor = palette.Text;
                NativeWindowTheme.Bind(this, () => palette.Dark);
                ClientSize = new Size(540, 248);
                var body = Rows(24, 38, 10, 24, 38, 10, ModuleNavigation.FooterButtonHeight);
                body.Padding = new Padding(22, 16, 22, 18);
                Controls.Add(body);
                user = new BrandTextBox { Text = defaultAccount, AccessibleName = "Пользователь Windows", Palette = palette,
                    ForeColor = palette.Text, BackColor = palette.SurfaceAlt, MaxLength = 256 };
                password = new BrandTextBox { UseSystemPasswordChar = true, AccessibleName = "Пароль Windows", Palette = palette,
                    ForeColor = palette.Text, BackColor = palette.SurfaceAlt, MaxLength = 256 };
                body.Controls.Add(Label("Пользователь Windows:"), 0, 0);
                body.Controls.Add(new PathFieldFrame(user) { Dock = DockStyle.Fill, Margin = Padding.Empty }, 0, 1);
                body.Controls.Add(Label("Пароль Windows:"), 0, 3);
                body.Controls.Add(new PathFieldFrame(password) { Dock = DockStyle.Fill, Margin = Padding.Empty }, 0, 4);
                var apply = ActionButton("Продолжить");
                apply.Palette = palette;
                apply.DialogResult = DialogResult.OK;
                apply.Enabled = false;
                var cancel = ActionButton("Отмена");
                cancel.Palette = palette;
                cancel.DialogResult = DialogResult.Cancel;
                user.TextChanged += delegate { apply.Enabled = UserName.Length != 0 && Password.Length != 0; };
                password.TextChanged += delegate { apply.Enabled = UserName.Length != 0 && Password.Length != 0; };
                var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
                ModuleNavigation.StandardFooter(footer, apply, cancel);
                body.Controls.Add(footer, 0, 6);
                AcceptButton = apply;
                CancelButton = cancel;
                Shown += delegate { password.Focus(); };
            }
        }

        private void SetTheme(bool dark)
        {
            colors = ThemePalette.Create(dark);
            BackColor = colors.Canvas;
            ForeColor = colors.Text;
            theme.Palette = colors;
            theme.Dark = dark;
            ColorControls(this, colors.Canvas);
            SetFeedback(feedback.Text);
            NativeWindowTheme.Apply(this, dark);
            Invalidate(true);
        }

        private void ColorControls(Control parent, Color background)
        {
            foreach (Control control in parent.Controls)
            {
                var card = control as Card;
                var combo = control as BrandComboBox;
                var input = control as BrandTextBox;
                var button = control as BrandButton;
                control.ForeColor = colors.Text;
                control.BackColor = card != null ? colors.Surface : combo != null || input != null ? colors.SurfaceAlt : background;
                if (card != null) card.BorderColor = colors.Border;
                if (combo != null) combo.Palette = colors;
                if (input != null) input.Palette = colors;
                if (button != null) button.Palette = colors;
                if (control == scenarioHint || control == accountHint) control.ForeColor = colors.Muted;
                ColorControls(control, control.BackColor);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (pendingRead != null) pendingRead.Cancel();
                headingFont.Dispose();
                sectionFont.Dispose();
                statusFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
