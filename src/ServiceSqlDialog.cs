using System;
using System.Data.SqlClient;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class ServiceSqlDialog : BrandWindow
    {
        private readonly ThemePalette colors;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly TableLayoutPanel fields;
        private readonly Label result;
        private readonly BrandButton checkAll, save, rollback;
        private readonly Editor[] editors;
        private readonly Func<SqlConnectionStringBuilder, ServiceSqlConfiguration.MissingDatabase, CancellationToken, Task<bool>> verify;
        private readonly bool rememberConnections;
        private ServiceSqlConfiguration configuration;
        private bool busy;
        private CancellationTokenSource discovery;

        internal ServiceSqlDialog(ThemePalette colors, Icon icon, string executable, ServiceSqlConfiguration configuration,
            Func<SqlConnectionStringBuilder, ServiceSqlConfiguration.MissingDatabase, CancellationToken, Task<bool>> verify = null)
        {
            this.colors = colors;
            this.configuration = configuration;
            this.verify = verify ?? ServiceSqlConfiguration.CheckDatabase;
            rememberConnections = verify == null;
            SuspendLayout();
            Text = "Настройка подключения к базе данных";
            Icon = icon;
            BackColor = colors.Canvas;
            ForeColor = colors.Text;
            Font = new Font("Segoe UI", 10);
            NativeWindowTheme.Bind(this, () => colors.Dark);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.None;
            bool pendingDatabase = configuration.Targets.Any(role => role.Missing != ServiceSqlConfiguration.MissingDatabase.Block);
            int resultHeight = configuration.Targets.Length == 1 ? 42 : 68;
            bool singleCard = configuration.Targets.Length == 1;
            ClientSize = new Size(singleCard ? 528 : 760, singleCard ? (pendingDatabase ? 652 : 614) : (pendingDatabase ? 664 : 626));
            MinimumSize = new Size(430, 410);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;

            var body = new BufferedLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 16, 22, 18), ColumnCount = 1, RowCount = 4 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, resultHeight));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            Controls.Add(body);

            var title = Label(Path.GetFileNameWithoutExtension(executable));
            title.Font = new Font(Font.FontFamily, 17, FontStyle.Bold);
            title.AutoEllipsis = true;
            body.Controls.Add(title, 0, 0);
            fields = new BufferedLayoutPanel { Margin = Padding.Empty };
            editors = configuration.Targets.Select((target, index) => new Editor(this, target, index)).ToArray();
            var viewport = new FillContentPanel(fields) { Dock = DockStyle.Fill, BackColor = colors.Canvas, Margin = Padding.Empty };
            body.Controls.Add(viewport, 0, 1);
            Action reflow = () => LayoutCards(viewport);
            viewport.SizeChanged += delegate { reflow(); };
            Action revealFirstServer = delegate
            {
                if (!Visible || !IsHandleCreated) return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    var server = editors[0].Server;
                    if (server.RectangleToScreen(server.ClientRectangle).Bottom >
                        viewport.RectangleToScreen(viewport.ClientRectangle).Bottom)
                        viewport.RevealContent(server);
                });
            };
            ClientSizeChanged += delegate { revealFirstServer(); };
            Shown += delegate { reflow(); revealFirstServer(); };
            LayoutCards(viewport);

            result = Label("");
            result.Name = "ServiceSqlResult";
            result.AutoEllipsis = true;
            result.TextAlign = ContentAlignment.TopLeft;
            result.Padding = new Padding(0, 9, 0, 0);
            body.Controls.Add(result, 0, 2);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0) };
            footer.Paint += (sender, args) =>
            {
                using (var edge = new Pen(colors.Border))
                    args.Graphics.DrawLine(edge, 0, 0, footer.ClientSize.Width, 0);
            };
            checkAll = Button("Проверить");
            checkAll.Name = "ServiceSqlCheckAll";
            save = Button("Сохранить");
            save.Name = "ServiceSqlSave";
            ApplyButtonStyle(save, true);
            rollback = Button("Откатить");
            rollback.Name = "ServiceSqlRollback";
            var close = Button("Закрыть");
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
            ModuleNavigation.StandardFooter(footer, checkAll, save, rollback, close);
            body.Controls.Add(footer, 0, 3);
            checkAll.Click += async delegate { await Run(() => VerifyAndSave(false)); };
            save.Click += async delegate { await Run(() => VerifyAndSave(true)); };
            rollback.Click += async delegate
            {
                if (BrandMessageBox.Show(this, "Восстановить конфигурацию до последнего сохранения?",
                    "Откат настроек SQL", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                await Run(RollbackAsync);
            };
            FormClosing += delegate { lifetime.Cancel(); StopDiscovery(); };
            ShowResult(editors.Length == 1 ? editors[0].Result : "Проверь подключение каждой базы.");
            RefreshButtons();
        }

        protected override void OnLoad(EventArgs args)
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            PerformAutoScale();
            ResumeLayout(true);
            base.OnLoad(args);
        }

        private Label Label(string value)
        {
            return new HoverFreeLabel { Text = value, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty, ForeColor = colors.Text, BackColor = colors.Canvas };
        }

        private BrandButton Button(string value)
        {
            var button = new BrandButton { Text = value, Palette = colors, Dock = DockStyle.Fill,
                Margin = new Padding(4, 3, 0, 3), Cursor = Cursors.Hand };
            ApplyButtonStyle(button, false);
            return button;
        }

        private void ApplyButtonStyle(BrandButton button, bool primary)
        {
            button.Primary = primary;
            button.Invalidate();
        }

        private void LayoutCards(Control viewport)
        {
            bool pair = editors.Length == 2;
            int cardHeight = editors.Max(editor => editor.Page.MinimumSize.Height);
            bool sideBySide = pair && (viewport.Width <= 0 ||
                viewport.Width >= editors.Sum(editor => editor.MinimumWidth) + Math.Round(12 * viewport.DeviceDpi / 96F));
            bool stacked = pair && !sideBySide;
            int gap = Math.Max(1, (int)Math.Round(12 * viewport.DeviceDpi / 96F));
            int columns = sideBySide ? 3 : 1;
            int rows = stacked ? 4 : 2;
            int height = stacked ? 2 * cardHeight + gap : cardHeight;
            if (fields.ColumnCount == columns && fields.RowCount == rows && fields.MinimumSize.Height == height) return;
            fields.SuspendLayout();
            try
            {
                fields.Controls.Clear();
                fields.ColumnStyles.Clear();
                fields.RowStyles.Clear();
                fields.ColumnCount = columns;
                fields.RowCount = rows;
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, sideBySide ? 50 : 100));
                if (sideBySide)
                {
                    fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, gap));
                    fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                }
                fields.RowStyles.Add(new RowStyle(SizeType.Absolute, cardHeight));
                if (stacked)
                {
                    fields.RowStyles.Add(new RowStyle(SizeType.Absolute, gap));
                    fields.RowStyles.Add(new RowStyle(SizeType.Absolute, cardHeight));
                }
                fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                for (int i = 0; i < editors.Length; i++)
                    fields.Controls.Add(editors[i].Page, sideBySide ? i * 2 : 0, stacked ? i * 2 : 0);
                fields.MinimumSize = new Size(0, height);
            }
            finally { fields.ResumeLayout(true); }
        }

        private void ShowResult(string message, int tone = 0)
        {
            result.Text = message;
            result.ForeColor = tone < 0 ? colors.Danger : tone > 0 ? colors.Good : colors.Muted;
        }

        private void RefreshButtons()
        {
            save.Enabled = !busy;
            checkAll.Enabled = !busy;
            rollback.Enabled = !busy && configuration.CanRollback;
            fields.Enabled = !busy;
        }

        private async Task Run(Func<Task> action)
        {
            if (busy || lifetime.IsCancellationRequested) return;
            busy = true;
            RefreshButtons();
            try { await action(); }
            catch (Exception error)
            {
                ApplicationJournal.Failure(JournalUiEvents.Module(this), "service.sql.failure", error);
                if (!IsDisposed && !lifetime.IsCancellationRequested) ShowResult(ErrorText(error), -1);
            }
            finally
            {
                busy = false;
                if (!IsDisposed && !lifetime.IsCancellationRequested) RefreshButtons();
            }
        }

        private static string ErrorText(Exception error)
        {
            var sql = error as SqlException;
            if (sql != null) return "Не удалось подключиться к SQL Server (код " + sql.Number + ").";
            if (error is InvalidOperationException || error is IOException || error is UnauthorizedAccessException)
                return error.Message;
            return "Не удалось обработать конфигурацию SQL.";
        }

        private async Task<bool> Check(Editor editor, SqlConnectionStringBuilder settings)
        {
            try
            {
                var mode = editor.Create.Checked ? editor.Target.Missing : ServiceSqlConfiguration.MissingDatabase.Block;
                bool reachable = await verify(settings, mode, lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                if (reachable && rememberConnections) BarsSqlDiscovery.RememberServer(settings.DataSource);
                editor.Result = reachable ? "Подключение подтверждено." : mode == ServiceSqlConfiguration.MissingDatabase.PrepareWebStore
                    ? "Вход подтверждён. Базу WebStore ещё нужно подготовить."
                    : "База ещё не создана. Проверь первый запуск агента в консоли.";
                editor.Tone = reachable ? 1 : 0;
                return true;
            }
            catch (Exception error)
            {
                if (lifetime.IsCancellationRequested) throw;
                editor.Result = ErrorText(error);
                editor.Tone = -1;
                return false;
            }
        }

        private async Task VerifyAndSave(bool write)
        {
            ShowResult("Проверяем подключения…");
            var values = new SqlConnectionStringBuilder[editors.Length];
            bool valid = true;
            for (int i = 0; i < editors.Length; i++)
            {
                try { values[i] = editors[i].Settings(true); }
                catch (InvalidOperationException error)
                {
                    editors[i].Result = error.Message;
                    editors[i].Tone = -1;
                    valid = false;
                }
            }
            var checks = await Task.WhenAll(editors.Select((editor, index) => values[index] == null
                ? Task.FromResult(false) : Check(editor, values[index])));
            lifetime.Token.ThrowIfCancellationRequested();
            string statuses = String.Join(Environment.NewLine, editors.Select(editor => ConnectionStatus(editor)));
            if (!valid || checks.Any(ok => !ok))
            {
                ShowResult(statuses, -1);
                return;
            }
            if (!write)
            {
                ShowResult(statuses, editors.All(editor => editor.Tone > 0) ? 1 : 0);
                return;
            }
            await Task.Run(() => configuration.Save(values), lifetime.Token);
            if (!IsDisposed) ShowResult("Настройки сохранены." + Environment.NewLine + statuses,
                editors.All(editor => editor.Tone > 0) ? 1 : 0);
        }

        private static string ConnectionStatus(Editor editor)
        {
            string message = OperationMessage.FinishSentence(editor.Result);
            if (message.Length == 0) return editor.Target.Label;
            return editor.Tone < 0 ? editor.Target.Label + ". " + message :
                editor.Target.Label + ": " + Char.ToLowerInvariant(message[0]) + message.Substring(1);
        }

        private async Task RollbackAsync()
        {
            await Task.Run(() => configuration.Rollback(), lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            configuration = configuration.Reopen();
            for (int i = 0; i < editors.Length; i++) editors[i].Load(configuration.Targets[i]);
            ShowResult("Предыдущая конфигурация восстановлена.", 1);
        }

        private async Task Search(Editor editor)
        {
            if (busy || lifetime.IsCancellationRequested) return;
            StopDiscovery();
            var tokenSource = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            discovery = tokenSource;
            ShowResult("Ищем SQL Server…");
            try
            {
                var known = KnownServers(editor.Server.Text);
                editor.Server.Fill(known);
                await BarsSqlDiscovery.Search(known, address =>
                {
                    if (!tokenSource.IsCancellationRequested && IsHandleCreated)
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (!IsDisposed && !tokenSource.IsCancellationRequested) editor.Server.Append(address);
                        });
                }, tokenSource.Token);
                if (!IsDisposed && !busy && discovery == tokenSource)
                    ShowResult("Поиск SQL Server завершён.");
            }
            catch (OperationCanceledException) { if (!tokenSource.IsCancellationRequested) throw; }
            finally
            {
                if (discovery == tokenSource) discovery = null;
                tokenSource.Dispose();
            }
        }

        private void StopDiscovery()
        {
            if (discovery != null) discovery.Cancel();
        }

        private static string[] KnownServers(string current)
        {
            return new[] { current }.Concat(BarsSqlDiscovery.LocalInstances()).Concat(BarsSqlDiscovery.RecentServers())
                .Where(address => !String.IsNullOrWhiteSpace(address)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                lifetime.Cancel();
                StopDiscovery();
                // Async SQL operations may still be unwinding and reading this token.
            }
            base.Dispose(disposing);
        }

        private sealed class Editor
        {
            internal ServiceSqlConfiguration.Target Target;
            internal readonly Control Page;
            internal readonly SqlChoiceField Server, Database;
            internal readonly BrandCheckBox Create;
            private readonly BrandCheckBox integrated;
            private readonly BrandTextBox login, password;
            internal string Result;
            internal int Tone;
            private readonly ServiceSqlDialog owner;
            internal int MinimumWidth { get { return Page.Padding.Left * 27; } }

            internal Editor(ServiceSqlDialog owner, ServiceSqlConfiguration.Target target, int index)
            {
                this.owner = owner;
                var c = owner.colors;
                bool pendingAllowed = target.Missing != ServiceSqlConfiguration.MissingDatabase.Block;
                bool pendingRow = owner.configuration.Targets.Any(role => role.Missing != ServiceSqlConfiguration.MissingDatabase.Block);
                int[] heights = { 30, 24, 42, 29, 42, 43, 24, 37, 29, 37, pendingRow ? 38 : 0, 58 };
                var grid = new BufferedLayoutPanel
                {
                    Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2,
                    RowCount = heights.Length + 1, BackColor = c.Surface
                };
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                bool paired = owner.configuration.Targets.Length == 2;
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, paired ? 110 : 166));
                foreach (int height in heights) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                Page = new Card { Name = "ServiceSqlRole" + index, BackColor = c.Surface, BorderColor = c.Border,
                    Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(12),
                    MinimumSize = new Size(0, heights.Sum() + 24) };
                Page.Controls.Add(grid);
                var heading = new InputCaptionLabel { Text = target.Label, Dock = DockStyle.Fill,
                    Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft,
                    ForeColor = c.Text, BackColor = c.Surface };
                heading.Font = new Font(owner.Font.FontFamily, 11, FontStyle.Bold);
                heading.AutoEllipsis = true;
                grid.Controls.Add(heading, 0, 0);
                grid.SetColumnSpan(heading, 2);

                Server = new SqlChoiceField(c, true) { Name = "ServiceSqlServer" + index, AccessibleName = "SQL Server" };
                Database = new SqlChoiceField(c) { Name = "ServiceSqlDatabase" + index, AccessibleName = "База данных" };
                var find = owner.Button(paired ? "Найти" : "Найти серверы");
                find.Name = "ServiceSqlFind" + index;
                find.AccessibleName = "Найти серверы";
                var list = owner.Button(paired ? "Базы" : "Показать базы");
                list.Name = "ServiceSqlList" + index;
                list.AccessibleName = "Показать базы";
                var check = owner.Button("Проверить подключение");
                check.Name = "ServiceSqlCheck" + index;
                AddRow(grid, 1, "SQL Server", Server, find);
                AddRow(grid, 3, "База данных", Database, list, captionTop: 10);
                integrated = new BrandCheckBox { Text = "Вход через Windows", Palette = c, BackColor = c.Surface,
                    Dock = DockStyle.Fill, Margin = Padding.Empty };
                grid.Controls.Add(integrated, 0, 5);
                grid.SetColumnSpan(integrated, 2);
                login = Input("Логин", false);
                password = Input("Пароль", true);
                password.Name = "ServiceSqlPassword" + index;
                login.Name = "ServiceSqlLogin" + index;
                AddRow(grid, 6, "Логин", new PathFieldFrame(login), null);
                AddRow(grid, 8, "Пароль", new PathFieldFrame(password), null, captionTop: 10);
                Create = new BrandCheckBox { Text = target.Missing == ServiceSqlConfiguration.MissingDatabase.PrepareWebStore
                    ? "Подготовить базу позже" : "Агент создаст базу при первом запуске", Palette = c, WrapCaption = true,
                    BackColor = c.Surface, Dock = DockStyle.Fill, Margin = Padding.Empty, Visible = pendingAllowed };
                if (pendingAllowed)
                {
                    grid.Controls.Add(Create, 0, 10);
                    grid.SetColumnSpan(Create, 2);
                }
                check.Margin = new Padding(0, 18, 0, 0);
                grid.Controls.Add(check, 0, 11);
                grid.SetColumnSpan(check, 2);
                integrated.CheckedChanged += delegate { login.Enabled = password.Enabled = !integrated.Checked; };
                Server.EmptyListRequested += delegate { find.PerformClick(); };
                Database.EmptyListRequested += delegate { list.PerformClick(); };
                find.Click += async delegate
                {
                    try { await owner.Search(this); }
                    catch (Exception error) { if (!owner.IsDisposed) owner.ShowResult(ErrorText(error), -1); }
                };
                list.Click += async delegate
                {
                    await owner.Run(async delegate
                    {
                        owner.ShowResult("Получаем список доступных баз…");
                        var settings = Settings(false);
                        var names = await BarsSqlConfiguration.Connect(settings, true, owner.lifetime.Token);
                        owner.lifetime.Token.ThrowIfCancellationRequested();
                        if (owner.rememberConnections) BarsSqlDiscovery.RememberServer(settings.DataSource);
                        Database.Fill(names);
                        if (String.IsNullOrWhiteSpace(Database.Text) && names.Contains("BarsWebStore", StringComparer.OrdinalIgnoreCase)
                            && Target.Key == "WebStoreDbConnectionString") Database.Text = "BarsWebStore";
                        owner.ShowResult("Доступных баз: " + names.Length + ".");
                    });
                };
                check.Click += async delegate
                {
                    await owner.Run(async delegate
                    {
                        owner.ShowResult("Проверяем подключение…");
                        await owner.Check(this, Settings(true));
                        owner.lifetime.Token.ThrowIfCancellationRequested();
                        owner.ShowResult(ConnectionStatus(this), Tone);
                    });
                };
                Load(target);
            }

            internal void Load(ServiceSqlConfiguration.Target target)
            {
                Target = target;
                Server.Text = target.Settings.DataSource;
                Server.Fill(KnownServers(Server.Text));
                Database.Text = target.Settings.InitialCatalog;
                Database.Fill(new string[0]);
                login.Text = target.Settings.UserID;
                password.Text = target.Settings.Password;
                integrated.Checked = target.Settings.IntegratedSecurity;
                login.Enabled = password.Enabled = !integrated.Checked;
                Create.Checked = false;
                Result = target.Missing == ServiceSqlConfiguration.MissingDatabase.CreateOnAgentStart
                    ? "Для новой базы первый запуск агента выполни в консоли." : "";
                Tone = 0;
            }

            private BrandTextBox Input(string caption, bool masked)
            {
                return new BrandTextBox { AccessibleName = caption, Palette = owner.colors, BackColor = owner.colors.SurfaceAlt,
                    ForeColor = owner.colors.Text, BorderStyle = BorderStyle.None, UseSystemPasswordChar = masked,
                    KeepCaretOnFocus = true };
            }

            private void AddRow(TableLayoutPanel grid, int row, string label, Control field, Button action, int captionTop = 0)
            {
                var caption = new InputCaptionLabel { Text = label + ":", Dock = DockStyle.Fill,
                    Margin = Padding.Empty, Padding = new Padding(0, captionTop, 0, 0), TextAlign = ContentAlignment.MiddleLeft,
                    ForeColor = owner.colors.Text, BackColor = owner.colors.Surface };
                grid.Controls.Add(caption, 0, row);
                grid.SetColumnSpan(caption, 2);
                field.Dock = DockStyle.Fill;
                field.Margin = action == null ? new Padding(0, 2, 0, 4) : new Padding(0, 2, 0, 0);
                grid.Controls.Add(field, 0, row + 1);
                if (action == null) grid.SetColumnSpan(field, 2);
                else
                {
                    action.Margin = new Padding(8, 2, 0, 0);
                    grid.Controls.Add(action, 1, row + 1);
                }
            }

            internal SqlConnectionStringBuilder Settings(bool requireDatabase)
            {
                if (String.IsNullOrWhiteSpace(Server.Text) || requireDatabase && String.IsNullOrWhiteSpace(Database.Text))
                    throw new InvalidOperationException("Укажи SQL Server и имя базы.");
                if (!integrated.Checked && String.IsNullOrWhiteSpace(login.Text))
                    throw new InvalidOperationException("Укажи логин SQL или выбери вход через Windows.");
                if (requireDatabase && Database.Text.Trim().Length > 128)
                    throw new InvalidOperationException("Имя базы должно содержать не более 128 символов.");
                var value = new SqlConnectionStringBuilder(Target.Settings.ConnectionString)
                {
                    DataSource = Server.Text.Trim(), InitialCatalog = Database.Text.Trim(), IntegratedSecurity = integrated.Checked
                };
                if (integrated.Checked)
                {
                    value.Remove("User ID");
                    value.Remove("Password");
                }
                else
                {
                    value.UserID = login.Text.Trim();
                    value.Password = password.Text;
                }
                return value;
            }
        }
    }
}

