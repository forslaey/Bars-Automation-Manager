using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class ServiceProbeForm : ManagerModuleForm
    {
        private readonly string serviceName;
        private readonly JournalTextBox journal = new JournalTextBox { FollowUpdates = true };
        private readonly Label address, resultCode, elapsed, lastCheck, state;
        private readonly BrandButton check, swagger, back;
        private readonly Card summaryCard, journalCard;
        private readonly Panel statusMark;
        private readonly RefreshToggle monitor;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 10000 };
        private readonly Font strong, statusFont;
        private CancellationTokenSource activeCheck;
        private bool checkWaitingVisible;
        private const string NoResponse = "Служба запущена, но отклика нет!";
        private string selectedAddress, swaggerAddress, restartExecutable;
        private bool restarting, confirmingRestart, swaggerSearched;
        private RowStatusTone tone;
        private bool closing, needsElevation;

        internal event Action<string> DiagnosticMessage;
        internal string DiagnosticText { get { return journal.Text; } }
        internal ServiceProbeForm(string name, bool preview = false)
            : base("Проверка отклика службы", new Size(840, 479))
        {
            serviceName = name;
            HideThemeSelector();
            Root.GetControlFromPosition(0, 0).Visible = false;
            Root.RowStyles[0].Height = 0;
            Root.Padding = new Padding(26, 12, 26, 18);
            Root.AutoScroll = true;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimumSize = SizeFromClientSize(new Size(650, 413));
            ClientSize = new Size(840, 479);
            strong = new Font(Font, FontStyle.Bold);
            statusFont = new Font("Segoe UI", 15F, FontStyle.Bold);

            var body = Column();
            body.RowCount = 5;
            body.MinimumSize = new Size(0, 388);
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 176));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));

            var header = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 214));
            var title = ModuleHeading(Path.IsPathRooted(name) ? Path.GetFileNameWithoutExtension(name) : name);
            title.AutoEllipsis = true;
            title.Margin = new Padding(0, 0, 12, 0);
            header.Controls.Add(title, 0, 0);
            monitor = new RefreshToggle { Text = "Проверять каждые 10 с.", Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Height = 30, Margin = Padding.Empty, Enabled = false };
            header.Controls.Add(monitor, 1, 0);
            body.Controls.Add(header, 0, 0);

            summaryCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(17, 7, 17, 10), Margin = new Padding(0, 0, 0, 14) };
            statusMark = new Panel { Location = new Point(1, 16), Size = new Size(2, 32), TabStop = false };
            var summary = new BufferedPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };

            var status = new BufferedLayoutPanel { Dock = DockStyle.Top, Height = 49, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66));
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
            state = Label("Проверка не выполнена", false);
            state.Font = statusFont;
            state.Padding = new Padding(30, 0, 4, 0);
            state.Paint += (sender, args) =>
            {
                float scale = args.Graphics.DpiX / 96F, y = state.Height / 2F;
                Color ink = tone == RowStatusTone.Warning ? Colors.Warning : tone == RowStatusTone.Ready ? Colors.Good :
                    tone == RowStatusTone.Unavailable ? Colors.Danger : Colors.Muted;
                args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var fill = new SolidBrush(BrandMotion.Mix(Colors.Surface, ink, .15F)))
                    args.Graphics.FillEllipse(fill, 0, y - 10 * scale, 20 * scale, 20 * scale);
                using (var pen = new Pen(ink, 1.7F * scale))
                    if (tone == RowStatusTone.Ready)
                        args.Graphics.DrawLines(pen, new[] { new PointF(6 * scale, y),
                            new PointF(9 * scale, y + 3 * scale), new PointF(14 * scale, y - 3 * scale) });
                    else
                        args.Graphics.DrawLine(pen, 6 * scale, y, 14 * scale, y);
            };
            lastCheck = Label("", true);
            lastCheck.TextAlign = ContentAlignment.MiddleRight;
            status.Controls.Add(state, 0, 0);
            status.Controls.Add(lastCheck, 1, 0);
            var separator = new Panel { Dock = DockStyle.Top, Height = 1, Margin = Padding.Empty };
            separator.Paint += (sender, args) =>
            {
                using (var pen = new Pen(DividerColor))
                    args.Graphics.DrawLine(pen, 0, 0, separator.Width, 0);
            };
            var metrics = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                Padding = new Padding(0, 8, 0, 0), Margin = Padding.Empty };
            metrics.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21));
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21));
            address = AddMetric(metrics, 0, "Адрес службы", "Адрес службы не определён");
            resultCode = AddMetric(metrics, 1, "Код ответа", "—");
            elapsed = AddMetric(metrics, 2, "Время ответа", "—");
            summary.Controls.Add(metrics);
            summary.Controls.Add(separator);
            summary.Controls.Add(status);
            summaryCard.Controls.Add(summary);
            summaryCard.Controls.Add(statusMark);
            statusMark.BringToFront();
            body.Controls.Add(summaryCard, 0, 1);
            journalCard = JournalPanel.Create(journal, "Журнал проверки", Colors);
            var popup = new ModuleJournalPopup(this, journal, () => Colors, "Журнал проверки отклика");
            journalCard.Padding = new Padding(16, 13, 16, 12);
            foreach (Control child in journalCard.Controls)
            {
                var heading = child as Label;
                if (heading == null)
                {
                    child.Padding = new Padding(0, 8, 0, 0);
                    continue;
                }
                heading.Tag = null;
                heading.Font = strong;
                heading.Height = 29;
                heading.Paint += (sender, args) =>
                {
                    using (var pen = new Pen(DividerColor))
                        args.Graphics.DrawLine(pen, 0, heading.Height - 1, heading.Width, heading.Height - 1);
                };
            }
            body.Controls.Add(journalCard, 0, 2);
            var footerDivider = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            footerDivider.Paint += (sender, args) =>
            {
                using (var pen = new Pen(DividerColor))
                    args.Graphics.DrawLine(pen, 0, footerDivider.Height - 1, footerDivider.Width, footerDivider.Height - 1);
            };
            body.Controls.Add(footerDivider, 0, 3);

            var footer = Column();
            footer.Margin = new Padding(0, 9, 0, 0);
            check = Button("Проверить отклик", true);
            swagger = Button("Открыть Swagger", false);
            swagger.Enabled = false;
            back = Button("Назад", false);
            back.Click += delegate { Close(); };
            var showJournal = Button("Журнал", false);
            showJournal.Click += delegate { popup.Show(); };
            ModuleNavigation.StandardFooter(footer, check, swagger, showJournal, back);
            body.Controls.Add(footer, 0, 4);
            Root.Controls.Add(body, 0, 1);
            check.Click += async delegate
            {
                if (needsElevation) OpenElevated();
                else await RunCheck();
            };
            swagger.Click += async delegate
            {
                if (activeCheck != null || restarting || confirmingRestart) return;
                if (restartExecutable != null)
                {
                    await RestartService();
                    return;
                }
                if (String.IsNullOrEmpty(swaggerAddress)) return;
                try { Process.Start(new ProcessStartInfo(swaggerAddress) { UseShellExecute = true }); }
                catch (Exception error) { WriteJournal("Не удалось открыть браузер: " + error.Message); }
            };
            monitor.CheckedChanged += delegate { UpdateActions(); };
            timer.Tick += async delegate { await RunCheck(); };
            FormClosing += delegate(object sender, FormClosingEventArgs args)
            {
                if (restarting && args.CloseReason == CloseReason.UserClosing) { args.Cancel = true; return; }
                StopChecks();
            };
            if (!preview) Shown += async delegate { await RunCheck(); };
            SetTheme(Colors.Dark, false);
        }

        private Color DividerColor { get { return BrandMotion.Mix(Colors.Surface, Colors.Border, .48F); } }

        private static BufferedLayoutPanel Column()
        {
            var panel = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        private Label AddMetric(TableLayoutPanel metrics, int index, string caption, string value)
        {
            var column = new BufferedPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            column.Padding = new Padding(index == 0 ? 0 : 13, 0, 5, 0);
            if (index > 0) column.Paint += (sender, args) =>
            {
                using (var pen = new Pen(DividerColor))
                    args.Graphics.DrawLine(pen, 0, 5, 0, Math.Max(5, column.Height - 5));
            };
            var heading = Label(caption + ":", true);
            heading.Dock = DockStyle.Top;
            heading.Height = 27;
            var text = Label(value, false);
            text.TextAlign = ContentAlignment.TopLeft;
            text.Padding = new Padding(0, 13, 0, 0);
            text.Font = strong;
            text.AccessibleName = caption;
            column.Controls.Add(text);
            column.Controls.Add(heading);
            metrics.Controls.Add(column, index, 0);
            return text;
        }

        private async Task RunCheck()
        {
            if (closing || activeCheck != null || restarting || confirmingRestart) return;
            using (var current = new CancellationTokenSource())
            {
                activeCheck = current;
                var waiting = new DelayedOperationFeedback(() =>
                {
                    if (closing || IsDisposed) return;
                    checkWaitingVisible = true;
                    UpdateActions();
                });
                try { await CheckResponse(current.Token, false); }
                catch (OperationCanceledException) { }
                catch (Exception error) { ShowCheckFailure(error); }
                finally
                {
                    waiting.Dispose();
                    checkWaitingVisible = false;
                    activeCheck = null;
                    if (!closing) UpdateActions();
                }
            }
        }

        private async Task CheckResponse(CancellationToken token, bool afterRestart)
        {
            WriteJournal("Начало проверки: " + serviceName);
            SetState(afterRestart ? "Ждём отклика службы…" : "Определяем адрес…", RowStatusTone.Neutral);
            var readiness = Stopwatch.StartNew();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                ServiceEndpointInfo endpoint = await Task.Run(() => Path.IsPathRooted(serviceName)
                    ? ServiceEndpoints.InspectExecutable(serviceName) : ServiceEndpoints.Inspect(serviceName), token);
                token.ThrowIfCancellationRequested();
                string previous = selectedAddress;
                selectedAddress = endpoint.Checks.Count == 0 ? null : endpoint.Checks[0];
                string shown = selectedAddress ?? endpoint.ConfiguredCheck;
                address.Text = shown ?? "Адрес службы не определён";
                Describe(address, shown ?? "");
                if (selectedAddress != previous)
                {
                    swaggerAddress = null;
                    swaggerSearched = false;
                }
                monitor.Enabled = selectedAddress != null || endpoint.RegisteredRunning && !Path.IsPathRooted(serviceName);

                ServiceProbeResult result = null;
                long milliseconds = 0;
                if (selectedAddress != null)
                {
                    SetState("Проверяем отклик…", RowStatusTone.Neutral);
                    string target = selectedAddress;
                    var targetUri = new Uri(target);
                    RecordProbe(null, (targetUri.Scheme == "tcp" ? "TCP-проверка: " : "Запрос: GET ") +
                        target + "; порт=" + targetUri.Port + "; PID=" + endpoint.Pid);
                    var watch = Stopwatch.StartNew();
                    result = await Task.Run(() => ServiceProbe.Check(target, token), token);
                    milliseconds = watch.ElapsedMilliseconds;
                    token.ThrowIfCancellationRequested();
                }

                if (afterRestart && readiness.Elapsed < TimeSpan.FromSeconds(20) &&
                    (result == null || !result.Responded && !result.HttpsWarning || result.PingMismatch || result.Code >= 500))
                {
                    SetState("Ждём отклика службы…", RowStatusTone.Neutral);
                    await Task.Delay(750, token);
                    continue;
                }

                SetRestart(null);
                if (previous != selectedAddress || result == null || afterRestart) RecordProbe(null, endpoint.Summary);
                if (result == null)
                {
                    resultCode.Text = elapsed.Text = "—";
                    lastCheck.Text = "Последняя проверка: " + DateTime.Now.ToString("HH:mm:ss");
                    if (endpoint.NoOwnedPort && shown != null && !Path.IsPathRooted(serviceName) && endpoint.RegisteredRunning)
                        ShowNoResponse(endpoint.RestartExecutable, shown, false);
                    else
                    {
                        SetRestart(endpoint.RestartExecutable);
                        SetState(endpoint.QueueCheckFailed ? "Не удалось проверить очереди HTTP.sys" :
                            shown != null ? "Порт из настроек не открыт" : endpoint.Pid != 0
                            ? "Локальный порт не подтверждён" : "Адрес службы не определён", RowStatusTone.Warning);
                        WriteJournal(endpoint.QueueCheckFailed ? "Windows не смогла подтвердить адрес службы." : state.Text + ".");
                    }
                }
                else
                {
                    ShowResult(result, milliseconds);
                    if (!result.Responded && !result.HttpsWarning && !Path.IsPathRooted(serviceName) &&
                        endpoint.RegisteredRunning)
                        ShowNoResponse(endpoint.RestartExecutable, selectedAddress, true);
                    if (result.Responded && endpoint.HttpAddresses.Count != 0 && !swaggerSearched)
                    {
                        swaggerAddress = await Task.Run(() => ServiceSwagger.Find(endpoint.HttpAddresses, token), token);
                        token.ThrowIfCancellationRequested();
                        swaggerSearched = true;
                        RecordProbe(swaggerAddress != null ? "Можно открыть Swagger." : "Swagger не обнаружен.", swaggerAddress);
                    }
                }
                UpdateActions();
                return;
            }
        }

        private void ShowNoResponse(string executable, string endpoint, bool requestSent)
        {
            SetState(NoResponse, RowStatusTone.Unavailable);
            SetRestart(executable);
            var uri = endpoint == null ? null : new Uri(endpoint);
            string details = uri == null ? "локальный порт службы не найден"
                : uri.Scheme == "tcp" ? "TCP-соединение на порту " + uri.Port + " не установлено"
                : requestSent ? "ответа на GET " + uri.AbsolutePath + " нет"
                : "проверить отклик на GET " + uri.AbsolutePath + " пока не удалось";
            string message = !requestSent && uri != null
                ? "Порт " + uri.Port + " из конфигурации не открыт этой службой."
                : "Служба запущена. Получить ответ не удалось.";
            RecordProbe(message, details);
            switch ((Path.GetFileName(executable) ?? "").ToUpperInvariant())
            {
                case "BARS.MOBILESERVICE.EXE":
                case "BARS.MOBILE.CASHDESK.SERVICE.EXE":
                case "BARS.PAYMENTPROCESSING.SERVICE.EXE":
                case "BARS.ACCESS.SERVICE.EXE":
                case "BARS.ACCESSCONTROLLERS.AGENT.SERVICE.EXE":
                case "BARS.WEBSTORE.SERVICE.EXE":
                    WriteJournal("Возможная причина: служба не подключилась к SQL Server. Она могла запуститься раньше, чем SQL Server начал принимать подключения.");
                    break;
            }
        }

        private async Task RestartService()
        {
            if (closing || activeCheck != null || restarting || confirmingRestart || restartExecutable == null) return;
            string executable = restartExecutable;
            confirmingRestart = true;
            timer.Stop();
            try
            {
                if (BrandMessageBox.Show(this, "Перезапустить службу «" + serviceName +
                    "»? Пока она запускается, её функции будут недоступны.",
                    "Перезапуск службы", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                restarting = true;
            }
            finally
            {
                confirmingRestart = false;
                if (!closing) UpdateActions();
            }

            using (var current = new CancellationTokenSource())
            {
                activeCheck = current;
                var token = current.Token;
                try
                {
                    SetState("Перезапускаем службу…", RowStatusTone.Neutral);
                    using (await WindowsOperationQueue.EnterAsync(() =>
                    {
                        if (!closing) WriteJournal(WindowsOperationQueue.WaitingFor(WindowsOperationQueue.Resource.Services));
                    }, () => token.IsCancellationRequested, WindowsOperationQueue.Resource.Services, serviceName))
                    {
                        token.ThrowIfCancellationRequested();
                        WriteJournal("Запрошен перезапуск службы «" + serviceName + "».");
                        await Task.Run(() =>
                        {
                            var info = ServiceManagement.BuildHelperStartInfo(Application.ExecutablePath, serviceName,
                                "restart-matching", ServiceManagement.EncodeExpectedExecutable(executable));
                            using (var helper = Process.Start(info))
                            {
                                if (helper == null) throw new InvalidOperationException("Windows не запустила перезапуск.");
                                var elapsedWait = Stopwatch.StartNew();
                                while (!helper.WaitForExit(200))
                                {
                                    token.ThrowIfCancellationRequested();
                                    if (elapsedWait.Elapsed >= TimeSpan.FromMinutes(2))
                                        throw new TimeoutException("Windows ещё не подтвердила перезапуск. Обнови состояние службы перед повтором.");
                                }
                                if (helper.ExitCode == 0) return;
                                int code = helper.ExitCode & 0xffff;
                                int phase = helper.ExitCode & ~0xffff;
                                string action = phase == ServiceManagement.RestartStopFailure ? "остановить службу"
                                    : phase == ServiceManagement.RestartStartFailure ? "снова запустить службу" : "выполнить перезапуск";
                                throw new InvalidOperationException("Не удалось " + action + ". " + new Win32Exception(code).Message);
                            }
                        }, token);
                    }
                    token.ThrowIfCancellationRequested();
                    selectedAddress = swaggerAddress = null;
                    swaggerSearched = false;
                    resultCode.Text = elapsed.Text = "—";
                    WriteJournal("Служба перезапущена. Проверяем отклик.");
                    try { await CheckResponse(token, true); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error) { ShowCheckFailure(error); }
                }
                catch (OperationCanceledException) { }
                catch (Exception error)
                {
                    if (!closing)
                    {
                        SetState("Перезапуск не завершён", RowStatusTone.Warning);
                        WriteJournal(error.Message);
                    }
                }
                finally
                {
                    activeCheck = null;
                    restarting = false;
                    if (!closing) UpdateActions();
                }
            }
        }

        private void SetRestart(string executable)
        {
            restartExecutable = executable;
            bool available = executable != null;
            swagger.Text = available ? "Перезапустить службу" : "Открыть Swagger";
            swagger.FillOverride = available ? Color.FromArgb(209, 30, 49) : (Color?)null;
            swagger.GradientEndOverride = available ? Color.FromArgb(170, 9, 32) : (Color?)null;
            swagger.BorderOverride = available ? Color.FromArgb(244, 82, 96) : (Color?)null;
            swagger.TextOverride = available ? Color.White : (Color?)null;
            swagger.Invalidate();
        }

        private void UpdateActions()
        {
            bool busy = checkWaitingVisible || restarting || confirmingRestart;
            check.Enabled = !busy;
            swagger.Enabled = !busy && (restartExecutable != null || swaggerAddress != null);
            back.Enabled = !restarting;
            timer.Enabled = !restarting && !confirmingRestart && monitor.Enabled && monitor.Checked;
        }

        internal static bool IsAdministrator()
        {
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
                return new System.Security.Principal.WindowsPrincipal(identity)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        private void OpenElevated()
        {
            try
            {
                string name = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(serviceName));
                using (var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                    "--diagnose-service-elevated " + name + (Colors.Dark ? " dark" : " light"))
                    { UseShellExecute = true, Verb = "runas" }))
                {
                    if (process == null) throw new InvalidOperationException("Windows не запустила диагностику.");
                }
                Close();
            }
            catch (Win32Exception error)
            {
                WriteJournal(error.NativeErrorCode == 1223 ? "Повышение прав отменено." : error.Message);
            }
            catch (InvalidOperationException error) { WriteJournal(error.Message); }
        }

        private void ShowCheckFailure(Exception error)
        {
            if (closing) return;
            selectedAddress = swaggerAddress = null;
            swaggerSearched = false;
            address.Text = "Адрес службы не определён";
            Describe(address, "");
            resultCode.Text = elapsed.Text = "—";
            lastCheck.Text = "";
            monitor.Checked = monitor.Enabled = false;
            SetRestart(null);
            needsElevation = error is NssmAccessDeniedException && !IsAdministrator();
            check.Text = needsElevation ? "С правами администратора" : "Проверить отклик";
            SetState(needsElevation ? "Для проверки нужны права администратора" :
                "Проверка отклика не выполнена", RowStatusTone.Warning);
            RecordProbe(state.Text + ".", error.Message);
            if (needsElevation) WriteJournal("Нажми «С правами администратора» и подтверди запрос Windows.");
        }

        private void ShowResult(ServiceProbeResult result, long milliseconds)
        {
            if (result.HttpsWarning) SetState("Проверка HTTPS не завершена", RowStatusTone.Warning);
            else if (!result.Responded) SetState("Служба не ответила", RowStatusTone.Unavailable);
            else if (result.PingMismatch) SetState("Ожидаемый Pong не получен", RowStatusTone.Warning);
            else if (result.Code >= 500) SetState("Служба вернула ошибку", RowStatusTone.Warning);
            else if (result.Code == 405) SetState("Служба ответила, метод не разрешён", RowStatusTone.Warning);
            else if (result.Code >= 300) SetState("Получен ответ HTTP", RowStatusTone.Warning);
            else SetState(result.Code == 0 ? "TCP-соединение принято" : "Служба отвечает", RowStatusTone.Ready);
            resultCode.Text = result.Code != 0 ? "HTTP " + result.Code : result.Responded ? "TCP" : "—";
            elapsed.Text = milliseconds + " мс";
            lastCheck.Text = "Последняя проверка: " + DateTime.Now.ToString("HH:mm:ss");
            RecordProbe(state.Text.TrimEnd('.', '!') + ". Время проверки: " + milliseconds + " мс.",
                resultCode.Text + " | " + result.Message);
        }

        private void SetState(string text, RowStatusTone color)
        {
            state.Text = text;
            tone = color;
            OnThemeChanged();
        }

        private void WriteJournal(string message)
        {
            RecordProbe(message, null);
        }

        private void RecordProbe(string message, string detail)
        {
            string saveError = ServiceDiagnosticJournal.Append("Диагностика " + serviceName, message, detail);
            if (String.IsNullOrEmpty(message) && saveError == null) return;
            if (journal.TextLength > 60000)
            {
                string history = journal.Text;
                int start = history.IndexOf('\n', history.Length - 40000);
                if (start >= 0) journal.Text = history.Substring(start + 1);
            }
            if (!String.IsNullOrEmpty(message))
            {
                string text = ApplicationJournal.SafeText(message);
                journal.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + OperationMessage.FinishSentence(text) + Environment.NewLine);
                var sink = DiagnosticMessage;
                if (sink != null) sink(serviceName + ": " + text);
            }
            if (saveError != null) journal.AppendText(saveError + Environment.NewLine);
            journal.ScrollToLine(Int32.MaxValue);
        }

        protected override void OnThemeChanged()
        {
            Color color = TableRowStatus.Foreground(Colors, tone);
            state.ForeColor = color.IsEmpty ? Colors.Text : color;
            state.Invalidate();
            summaryCard.BorderColor = journalCard.BorderColor = DividerColor;
            statusMark.BackColor = Colors.SeaWave;
        }

        private void StopChecks()
        {
            if (closing) return;
            closing = true;
            timer.Stop();
            if (activeCheck != null) activeCheck.Cancel();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopChecks();
                timer.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) { strong.Dispose(); statusFont.Dispose(); }
        }
    }
}
