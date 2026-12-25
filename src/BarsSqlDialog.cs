using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class BarsSqlDialog : BrandWindow
    {
        private readonly BrandTextBox user, password;
        private readonly SqlChoiceField server, database;
        private readonly BrandButton discover, databases, check, save;
        private readonly JournalTextBox status;
        private readonly BrandCheckBox standard;
        private readonly ThemePalette colors;
        private readonly ServiceGrid programs = new ServiceGrid();
        private readonly Dictionary<BarsSqlConfiguration.Target, string> saveErrors = new Dictionary<BarsSqlConfiguration.Target, string>();
        private readonly HashSet<string> serverOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string notice;
        private readonly string standardPassword;
        private readonly List<BarsSqlConfiguration.Target> pending;
        private readonly SqlConnectionStringBuilder initialSettings;
        private readonly int total;
        private CancellationTokenSource lifetime = new CancellationTokenSource();
        private bool busy, writing, searching;

        internal BarsSqlDialog(ThemePalette colors, Icon icon, BarsSqlConfiguration configuration,
            Func<SqlConnectionStringBuilder, bool, CancellationToken, Task<string[]>> connect = null, string program = "Программа Барс")
            : this(colors, icon, new[] { new BarsSqlConfiguration.Target(program, configuration.Path, () => configuration) }, configuration, connect)
        {
        }

        internal BarsSqlDialog(ThemePalette colors, Icon icon, IEnumerable<BarsSqlConfiguration.Target> targets,
            BarsSqlConfiguration initial = null, Func<SqlConnectionStringBuilder, bool, CancellationToken, Task<string[]>> connect = null,
            bool services = false, Func<string[], Action<string>, CancellationToken, Task> search = null,
            Func<string> initialPassword = null)
        {
            var entries = targets.ToArray();
            if (entries.Length == 0) throw new ArgumentException("Нет пакетов для настройки SQL.", "targets");
            this.colors = colors;
            pending = entries.Where(target => target.CanSave).ToList();
            total = pending.Count;
            initialSettings = initial == null ? new SqlConnectionStringBuilder() : initial.Entries[0].Read();
            standardPassword = initialPassword == null ? BarsWorkstationSettings.Read(BarsWorkstationSettings.RemotePassword) : initialPassword();
            connect = connect ?? BarsSqlConfiguration.ConnectAndRemember;
            search = search ?? BarsSqlDiscovery.Search;
            Text = "Подключение к базе данных";
            Icon = icon;
            NativeWindowTheme.Bind(this, () => colors.Dark);
            BackColor = colors.Canvas; ForeColor = colors.Text;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(760, 568);
            MinimumSize = new Size(390, 320);
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterParent; MinimizeBox = MaximizeBox = false;
            Font = new Font("Segoe UI", 10);

            var frame = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(22, 16, 22, 18) };
            frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            var layout = new BufferedLayoutPanel { ColumnCount = 3, RowCount = 7, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 176));
            foreach (int height in new[] { 48, 44, 44, 36, 48 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            var viewport = new FillContentPanel(layout) { BackColor = colors.Canvas, Margin = Padding.Empty };
            frame.Controls.Add(viewport, 0, 0);
            user = Input(colors); password = Input(colors); password.UseSystemPasswordChar = true;
            server = new SqlChoiceField(colors, liveItems: true); database = new SqlChoiceField(colors);
            discover = Button(colors, "Найти серверы");
            databases = Button(colors, "Показать базы"); check = Button(colors, "Проверить вход");
            server.EmptyListRequested += delegate { discover.PerformClick(); };
            database.EmptyListRequested += delegate { databases.PerformClick(); };
            save = Button(colors, "Сохранить"); save.Primary = true;
            var close = Button(colors, "Закрыть"); close.DialogResult = DialogResult.Cancel; CancelButton = close;
            AddRow(layout, 0, "SQL Server", server, discover);
            var userFrame = new PathFieldFrame(user);
            var passwordFrame = new PathFieldFrame(password);
            var userLabel = AddRow(layout, 1, "Логин", userFrame, null);
            var passwordLabel = AddRow(layout, 2, "Пароль", passwordFrame, null);
            standard = new BrandCheckBox { Text = "Использовать фирменную пару логин-пароль", Palette = colors,
                BackColor = colors.Canvas, Dock = DockStyle.Fill, Margin = Padding.Empty, TabIndex = 3 };
            layout.Controls.Add(standard, 0, 3);
            layout.SetColumnSpan(standard, 3);
            AddRow(layout, 4, "База данных", database, databases);

            var programList = BuildProgramList(colors, entries, services);
            layout.Controls.Add(programList, 0, 5); layout.SetColumnSpan(programList, 3);
            status = new JournalTextBox { AccessibleName = "Результат настройки SQL", BackColor = colors.Canvas,
                ForeColor = colors.Text, Dock = DockStyle.Fill, TabStop = false };
            var statusHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(2, 8, 0, 8), BackColor = colors.Canvas };
            var statusScroll = new JournalScrollBar { Dock = DockStyle.Right, Width = 12, Palette = colors, BackColor = colors.Canvas, AlwaysVisible = false };
            statusScroll.Bind(status);
            statusHost.Controls.Add(status);
            statusHost.Controls.Add(statusScroll);
            layout.Controls.Add(statusHost, 0, 6); layout.SetColumnSpan(statusHost, 3);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            ModuleNavigation.StandardFooter(footer, check, save, close);
            frame.Controls.Add(footer, 0, 1);
            Controls.Add(frame);
            programs.CurrentCellChanged += delegate { ShowDetails(); };

            Action arrangeCredentials = delegate
            {
                bool manual = !standard.Checked;
                float fieldHeight = layout.RowStyles[0].Height;
                layout.SuspendLayout();
                try
                {
                    userFrame.Visible = userLabel.Visible = passwordFrame.Visible = passwordLabel.Visible = manual;
                    layout.RowStyles[1].Height = layout.RowStyles[2].Height = manual ? fieldHeight : 0;
                    int fixedHeight = (int)Math.Ceiling(layout.RowStyles.Cast<RowStyle>()
                        .Where(row => row.SizeType == SizeType.Absolute).Sum(row => row.Height));
                    layout.MinimumSize = new Size(0, fixedHeight + (int)Math.Ceiling(2.5F * fieldHeight));
                }
                finally { layout.ResumeLayout(true); }
                viewport.PerformLayout();
            };
            Shown += delegate { WindowPlacement.Constrain(this); arrangeCredentials(); };
            DpiChanged += delegate
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)(() => { if (!IsDisposed) arrangeCredentials(); }));
            };
            arrangeCredentials();
            SetStatus(initial != null && initial.IsNew ? "Файл будет создан после проверки подключения." : "");
            server.Text = initialSettings.DataSource;
            var recent = BarsSqlDiscovery.RecentServers();
            AddServer(initialSettings.DataSource);
            foreach (string address in BarsSqlDiscovery.LocalInstances().Concat(recent)) AddServer(address);
            database.Text = initialSettings.InitialCatalog;
            user.Text = initialSettings.IntegratedSecurity ? "" : initialSettings.UserID;
            password.Text = initialSettings.IntegratedSecurity ? "" : initialSettings.Password;
            string manualUser = "", manualPassword = "";
            standard.CheckedChanged += delegate
            {
                if (standard.Checked)
                {
                    manualUser = user.Text;
                    manualPassword = password.Text;
                    user.Text = "sa";
                    password.Text = standardPassword;
                }
                else
                {
                    user.Text = manualUser;
                    password.Text = manualPassword;
                }
                arrangeCredentials();
                UpdateButtons();
            };
            if (initial != null && initial.IsNew && entries.Length == 1 && !String.IsNullOrEmpty(standardPassword))
                standard.Checked = true;
            discover.Click += async delegate
            {
                await FindServers(search, new[] { server.Text, initialSettings.DataSource }.Concat(recent).ToArray());
            };
            databases.Click += async delegate { await Work("Читаем список баз…", async token =>
            {
                var names = await connect(Settings(false), true, token);
                token.ThrowIfCancellationRequested();
                database.Fill(names);
                ApplicationJournal.Event(JournalUiEvents.Module(this), "sql.databases.complete", "Получен список баз SQL Server.", "count=" + names.Length);
                SetStatus(names.Length == 0 ? "У этой учётной записи нет доступных баз." : "Выбери базу данных из списка.");
            }); };
            check.Click += async delegate { await Work("Проверяем подключение…", async token =>
            {
                await connect(Settings(true), false, token);
                token.ThrowIfCancellationRequested();
                ApplicationJournal.Event(JournalUiEvents.Module(this), "sql.connection.confirmed", "Подключение к выбранной базе подтверждено.");
                SetStatus("Подключение к выбранной базе подтверждено.", colors.Good);
            }); };
            save.Click += async delegate
            {
                await Work(pending.Count == total ? "Проверяем подключение перед сохранением…" : "Сохраняем оставшиеся файлы…", async token =>
                {
                    if (pending.Count == 0) return;
                    string journalModule = JournalUiEvents.Module(this);
                    var settings = Settings(true);
                    if (pending.Count == total) await connect(settings, false, token);
                    token.ThrowIfCancellationRequested();
                    SetStatus("Сохраняем настройки…");
                    var targetsToSave = pending.ToArray();
                    writing = true;
                    List<KeyValuePair<BarsSqlConfiguration.Target, string>> failures;
                    try
                    {
                        failures = await Task.Run(() =>
                        {
                            var result = new List<KeyValuePair<BarsSqlConfiguration.Target, string>>();
                            foreach (var target in targetsToSave)
                            {
                                token.ThrowIfCancellationRequested();
                                try { target.Save(settings); }
                                catch (Exception error)
                                {
                                    ApplicationJournal.Failure(journalModule, "sql.config.save.failure", error);
                                    string message = SaveFailureMessage(error, target.Path);
                                    result.Add(new KeyValuePair<BarsSqlConfiguration.Target, string>(target, message));
                                }
                            }
                            return result;
                        }, token);
                    }
                    finally { writing = false; }
                    if (token.IsCancellationRequested || IsDisposed) return;
                    pending.Clear();
                    pending.AddRange(failures.Select(failure => failure.Key));
                    ApplicationJournal.Event(journalModule, "sql.config.save.result",
                        "Файлов конфигурации SQL сохранено: " + (total - pending.Count) + " из " + total + ".");
                    saveErrors.Clear();
                    foreach (var failure in failures) saveErrors.Add(failure.Key, failure.Value);
                    foreach (DataGridViewRow row in programs.Rows)
                    {
                        var target = (BarsSqlConfiguration.Target)row.Tag;
                        if (!target.CanSave) continue;
                        row.Cells[1].Value = saveErrors.ContainsKey(target) ? "Не сохранено" : "Сохранено";
                        TableRowStatus.Apply(row, 1, colors, saveErrors.ContainsKey(target) ? RowStatusTone.Unavailable : RowStatusTone.Ready);
                    }
                    if (failures.Count != 0)
                    {
                        var firstError = programs.Rows.Cast<DataGridViewRow>().First(row => saveErrors.ContainsKey((BarsSqlConfiguration.Target)row.Tag));
                        programs.CurrentCell = firstError.Cells[0];
                        SetStatus("Сохранено: " + (total - pending.Count) + " из " + total + ".", colors.Danger);
                        return;
                    }
                    DialogResult = DialogResult.OK;
                    Close();
                });
            };
            FormClosing += (sender, args) =>
            {
                if (!writing || args.CloseReason != CloseReason.UserClosing) return;
                DialogResult = DialogResult.None;
                args.Cancel = true;
            };
            FormClosed += delegate { ReleaseLifetime(); };
            UpdateButtons();
        }

        private Control BuildProgramList(ThemePalette colors, BarsSqlConfiguration.Target[] entries, bool services)
        {
            var card = new Card { BackColor = colors.Surface, BorderColor = colors.Border, Padding = new Padding(8),
                Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
            var scroll = new LibraryGridScrollBar { Dock = DockStyle.Right, Width = 14, Palette = colors, UseCardBackground = true,
                AccessibleName = "Прокрутка списка пакетов", DeferScrollCorrection = true };
            programs.AccessibleName = services ? "Службы и агенты для подключения к SQL" : "Программы для подключения к SQL";
            programs.Dock = DockStyle.Fill;
            programs.ReadOnly = true;
            programs.MultiSelect = false;
            programs.RowHeadersVisible = false;
            programs.AllowUserToAddRows = programs.AllowUserToDeleteRows = false;
            programs.AllowUserToResizeRows = programs.AllowUserToResizeColumns = false;
            programs.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            programs.ScrollBars = ScrollBars.None;
            programs.TouchScrollingEnabled = true;
            programs.BorderStyle = BorderStyle.None;
            programs.CellBorderStyle = DataGridViewCellBorderStyle.Single;
            programs.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            programs.GridColor = colors.Border;
            programs.BackgroundColor = colors.Surface;
            programs.EnableHeadersVisualStyles = false;
            programs.ColumnHeadersHeight = 34;
            programs.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            programs.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            programs.SelectionMark = colors.SeaWave;
            programs.ColumnHeadersDefaultCellStyle.BackColor = programs.ColumnHeadersDefaultCellStyle.SelectionBackColor = colors.SurfaceAlt;
            programs.ColumnHeadersDefaultCellStyle.ForeColor = programs.ColumnHeadersDefaultCellStyle.SelectionForeColor = colors.Text;
            programs.DefaultCellStyle = new DataGridViewCellStyle
            {
                Padding = new Padding(8, 3, 8, 3), BackColor = colors.Surface, ForeColor = colors.Text,
                SelectionBackColor = colors.RowSelection, SelectionForeColor = colors.Text, WrapMode = DataGridViewTriState.True
            };
            programs.RowTemplate.MinimumHeight = 34;
            programs.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
            programs.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            programs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = services ? "Служба или агент" : "Программа", FillWeight = 70, SortMode = DataGridViewColumnSortMode.NotSortable });
            programs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Состояние", FillWeight = 30, SortMode = DataGridViewColumnSortMode.NotSortable });
            foreach (var target in entries)
            {
                string name = services ? target.Program : DisplayProgramName(target.Program);
                var row = programs.Rows[programs.Rows.Add(name, target.CanSave ? "Ожидает" : "Нет профиля SQL")];
                row.Tag = target;
                row.Cells[0].ToolTipText = target.Program;
                TableRowStatus.Apply(row, 1, colors, target.CanSave ? RowStatusTone.Neutral : RowStatusTone.Unavailable);
            }
            scroll.Bind(programs);
            card.Controls.Add(programs);
            card.Controls.Add(scroll);
            return card;
        }

        private static string DisplayProgramName(string name)
        {
            int version = name.IndexOf("_v", StringComparison.OrdinalIgnoreCase);
            if (version >= 0) name = name.Substring(0, version);
            switch (name.ToUpperInvariant())
            {
                case "BARS.ADMINISTRATOR": return "Барс Администратор";
                case "BARS.CASHDESK": return "Барс Кассир";
                case "BARS.CASHDESK.CUSTOMERDISPLAY": return "Дисплей покупателя Барс";
                case "BARS.DASHBOARD": return "Барс Дашборд";
                case "BARS.LEASE": return "Барс Прокат";
                case "BARS.MOBILE.REPORTS": return "Мобильный мониторинг Барс";
                default: return name;
            }
        }

        private void SetStatus(string message, Color? ink = null)
        {
            notice = message;
            status.ForeColor = ink ?? colors.Text;
            ShowDetails();
        }

        private void ShowDetails()
        {
            if (status == null) return;
            var target = programs.CurrentRow == null ? null : programs.CurrentRow.Tag as BarsSqlConfiguration.Target;
            string text = notice ?? "";
            if (target != null)
            {
                if (text.Length > 0) text += Environment.NewLine;
                string error;
                if (!target.CanSave) text += "Для этого пакета пока не настроена запись параметров SQL в конфиг.";
                else if (saveErrors.TryGetValue(target, out error))
                    text += target.Program + " — " + target.Path + Environment.NewLine + error;
                else text += target.Path;
            }
            status.Text = text;
            status.ScrollToLine(0);
        }

        private void UpdateButtons()
        {
            bool canEdit = !busy && pending.Count == total;
            discover.Enabled = canEdit && !searching;
            databases.Enabled = check.Enabled = server.Enabled = database.Enabled = canEdit;
            standard.Enabled = canEdit && !String.IsNullOrEmpty(standardPassword);
            user.Enabled = password.Enabled = canEdit && !standard.Checked;
            save.Enabled = !busy && pending.Count != 0;
        }

        private void AddServer(string address)
        {
            if (String.IsNullOrWhiteSpace(address) || serverOptions.Count >= 512) return;
            address = address.Trim();
            if (serverOptions.Add(address)) server.Append(address);
        }

        private async Task FindServers(Func<string[], Action<string>, CancellationToken, Task> search, string[] known)
        {
            if (busy || searching || lifetime == null) return;
            const string message = "Ищем SQL Server в сети…";
            var dialogToken = lifetime.Token;
            var searchLifetime = CancellationTokenSource.CreateLinkedTokenSource(dialogToken);
            searching = true;
            string module = JournalUiEvents.Module(this);
            ApplicationJournal.Event(module, "sql.discovery.start", "Начат поиск SQL Server в сети.");
            UpdateButtons();
            SetStatus(message);
            bool failed = false;
            try
            {
                await search(known, address => PostToDialog(() =>
                {
                    if (!dialogToken.IsCancellationRequested) AddServer(address);
                }), searchLifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { ApplicationJournal.Event(module, "sql.discovery.cancel", "Поиск SQL Server отменён."); }
            catch (Exception error)
            {
                if (!dialogToken.IsCancellationRequested)
                {
                    failed = true;
                    ApplicationJournal.Failure(module, "sql.discovery.failure", error);
                    System.Diagnostics.Trace.TraceWarning("Не удалось завершить поиск SQL Server: " + error.Message);
                }
            }
            finally { searchLifetime.Dispose(); }
            PostToDialog(() =>
            {
                if (dialogToken.IsCancellationRequested) return;
                searching = false;
                UpdateButtons();
                if (!failed) ApplicationJournal.Event(module, "sql.discovery.complete", "Поиск SQL Server завершён. Найдено: " + serverOptions.Count + ".");
                if (notice != message) return;
                if (failed) SetStatus("Не удалось завершить поиск SQL Server. Введи адрес вручную.");
                else SetStatus(serverOptions.Count == 0 ? "Серверы в сети не ответили. Введи адрес вручную."
                    : "Поиск завершён. Выбери сервер или введи адрес вручную.");
            });
        }

        private void PostToDialog(Action update)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(update); }
            catch (InvalidOperationException) { if (!IsDisposed && IsHandleCreated) throw; }
        }

        private async Task Work(string message, Func<CancellationToken, Task> action)
        {
            if (busy || lifetime == null) return;
            busy = true; UpdateButtons(); SetStatus(message);
            string module = JournalUiEvents.Module(this);
            ApplicationJournal.Event(module, "sql.action.start", message);
            var source = lifetime;
            var token = source.Token;
            try { await action(token); }
            catch (OperationCanceledException) { ApplicationJournal.Event(module, "sql.action.cancel", "Операция SQL отменена."); }
            catch (SqlException ex)
            {
                ApplicationJournal.Failure(module, "sql.action.failure", ex);
                if (!token.IsCancellationRequested) SetStatus(ex.Number == 18456
                    ? "SQL Server отклонил вход. Проверь имя пользователя и пароль."
                    : ex.Number == 4060 ? "У этой учётной записи нет доступа к выбранной базе."
                    : "Подключение к SQL Server не удалось. Код " + ex.Number + ".", colors.Danger);
            }
            catch (InvalidOperationException ex) { ApplicationJournal.Failure(module, "sql.action.failure", ex); if (!token.IsCancellationRequested) SetStatus(ex.Message, colors.Danger); }
            catch (ArgumentException error)
            {
                ApplicationJournal.Failure(module, "sql.action.invalid", error);
                if (!token.IsCancellationRequested) SetStatus("Проверь введённые параметры SQL Server.", colors.Danger);
            }
            catch (Exception error)
            {
                ApplicationJournal.Failure(module, "sql.action.failure", error);
                if (!token.IsCancellationRequested) SetStatus("Не удалось выполнить запрос к SQL Server. Код 0x" + error.HResult.ToString("X8") + ".", colors.Danger);
            }
            finally
            {
                busy = false;
                if (lifetime == null) source.Dispose();
                else if (!IsDisposed && !token.IsCancellationRequested) UpdateButtons();
            }
        }

        internal static string SaveFailureMessage(Exception error, string path)
        {
            string file = Path.GetFileName(path);
            if (error is BarsSqlConfiguration.ConfigChangedException)
                return "Файл " + file + " продолжает меняться. Нажми «Сохранить» ещё раз.";
            if (error is FileNotFoundException || error is DirectoryNotFoundException)
                return "Путь к файлу " + file + " недоступен.";
            if (error is UnauthorizedAccessException)
                return "Windows отказала в записи файла " + file + ".";
            if (error is InvalidOperationException || error is InvalidDataException)
                return error.Message;
            int windowsCode = error.HResult & 0xffff;
            if (error is IOException && (windowsCode == 32 || windowsCode == 33))
                return "Файл " + file + " занят другой программой. Закрой её и повтори сохранение.";
            return "Не удалось сохранить файл " + file + ". Код 0x" + error.HResult.ToString("X8") + ".";
        }

        private SqlConnectionStringBuilder Settings(bool requireDatabase)
        {
            if (String.IsNullOrWhiteSpace(server.Text)) throw new InvalidOperationException("Укажи адрес SQL Server.");
            if (requireDatabase && String.IsNullOrWhiteSpace(database.Text)) throw new InvalidOperationException("Укажи базу данных.");
            var settings = new SqlConnectionStringBuilder(initialSettings.ConnectionString);
            settings.DataSource = server.Text.Trim(); settings.InitialCatalog = database.Text.Trim();
            settings.UserID = user.Text.Trim(); settings.Password = password.Text;
            settings.IntegratedSecurity = false;
            if (settings.UserID.Length == 0)
                throw new InvalidOperationException("Укажи имя пользователя SQL Server.");
            return settings;
        }

        private static BrandButton Button(ThemePalette colors, string title)
        { return new BrandButton { Text = title, Palette = colors, Dock = DockStyle.Fill, Margin = Padding.Empty }; }

        private static BrandTextBox Input(ThemePalette colors)
        { return new BrandTextBox { Palette = colors, BackColor = colors.SurfaceAlt, ForeColor = colors.Text, KeepCaretOnFocus = true }; }

        private static Label AddRow(TableLayoutPanel layout, int row, string caption, Control field, Control button)
        {
            field.AccessibleName = caption; field.Dock = DockStyle.Fill; field.Margin = Padding.Empty;
            var label = new InputCaptionLabel { Text = caption + ":", Dock = DockStyle.Fill,
                Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(label, 0, row);
            if (button == null)
            {
                field.Margin = new Padding(0, 5, 0, 5);
                field.TabIndex = row;
                layout.Controls.Add(field, 1, row);
                layout.SetColumnSpan(field, 2);
                return label;
            }
            var pair = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
                Padding = new Padding(0, 5, 0, 5), Margin = Padding.Empty, TabIndex = row };
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 176));
            pair.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            button.Margin = new Padding(10, 0, 0, 0);
            field.TabIndex = 0;
            button.TabIndex = 1;
            pair.Controls.Add(field, 0, 0); pair.Controls.Add(button, 1, 0);
            layout.Controls.Add(pair, 1, row); layout.SetColumnSpan(pair, 2);
            return label;
        }

        private void ReleaseLifetime()
        {
            var source = Interlocked.Exchange(ref lifetime, null);
            if (source == null) return;
            source.Cancel();
            if (!busy) source.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseLifetime();
            base.Dispose(disposing);
        }
    }

    internal sealed class SqlChoiceField : Panel
    {
        private readonly BrandComboBox choices;
        private readonly BrandTextBox editor;
        internal event EventHandler EmptyListRequested
        {
            add { choices.EmptyManagedPopupRequested += value; }
            remove { choices.EmptyManagedPopupRequested -= value; }
        }

        internal SqlChoiceField(ThemePalette colors, bool liveItems = false)
        {
            BackColor = colors.SurfaceAlt;
            choices = new BrandComboBox { Palette = colors, BackColor = colors.SurfaceAlt,
                ForeColor = colors.Text, DropDownStyle = ComboBoxStyle.DropDownList, UseManagedPopup = true,
                DrawMode = DrawMode.OwnerDrawFixed, TabStop = false, HideSelectedText = true, LiveManagedItems = liveItems };
            editor = new BrandTextBox { Palette = colors, BackColor = colors.SurfaceAlt, ForeColor = colors.Text,
                AutoSize = false, AccessibleName = "Адрес или имя", KeepCaretOnFocus = true };
            Controls.Add(choices); Controls.Add(editor); editor.BringToFront();
            choices.SelectionChangeCommitted += delegate
            {
                if (choices.SelectedItem != null) Text = choices.GetItemText(choices.SelectedItem);
            };
            editor.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode != Keys.F4 && !(args.Alt && args.KeyCode == Keys.Down)) return;
                choices.DroppedDown = true;
                args.Handled = args.SuppressKeyPress = true;
            };
        }

        public override string Text
        {
            get { return editor == null ? base.Text : editor.Text; }
            set
            {
                if (editor == null) { base.Text = value; return; }
                editor.Text = value;
                editor.Select(0, 0);
                if (editor.IsHandleCreated) editor.ScrollToCaret();
            }
        }

        internal void Fill(string[] values)
        {
            choices.ReplaceChoices(choices.LiveManagedItems
                ? values.Where(value => !String.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : values, choices.SelectedItem as string);
        }

        internal void Append(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return;
            value = value.Trim();
            if (!choices.Items.Cast<string>().Contains(value, StringComparer.OrdinalIgnoreCase))
                choices.AddManagedItem(value);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (editor == null || choices == null) return;
            int pad = Math.Max(1, (int)Math.Round(DeviceScale() * 7));
            int arrow = Math.Max(25, SystemInformation.VerticalScrollBarWidth + pad);
            int itemHeight = Math.Max(1, ClientSize.Height - 6);
            if (choices.ItemHeight != itemHeight) choices.ItemHeight = itemHeight;
            choices.SetBounds(0, 0, ClientSize.Width, ClientSize.Height);
            int textHeight = Math.Min(editor.PreferredHeight, Math.Max(1, ClientSize.Height - 2));
            editor.SetBounds(pad, (ClientSize.Height - textHeight) / 2, Math.Max(1, ClientSize.Width - pad - arrow), textHeight);
        }

        private float DeviceScale() { return Font.Height / 17f; }
    }
}
