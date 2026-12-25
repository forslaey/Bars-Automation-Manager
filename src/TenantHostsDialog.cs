using System;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class Ipv4Input : UserControl
    {
        private readonly PathFieldFrame frame;
        private readonly TableLayoutPanel layout;
        private readonly OctetBox[] octets = new OctetBox[4];
        private bool updating;

        private sealed class OctetBox : TextBox
        {
            internal Action<string> PasteText;

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x0302)
                {
                    try { PasteText(Clipboard.GetText()); }
                    catch (ExternalException) { }
                    return;
                }
                base.WndProc(ref message);
            }
        }

        internal Ipv4Input()
        {
            Margin = Padding.Empty;
            TabStop = false;
            frame = new PathFieldFrame { Dock = DockStyle.Fill, Padding = new Padding(6, 3, 6, 3) };
            layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1, Margin = Padding.Empty };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            for (int i = 0; i < octets.Length; i++)
            {
                int index = i;
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
                var input = new OctetBox
                {
                    Anchor = AnchorStyles.Left | AnchorStyles.Right, BorderStyle = BorderStyle.None, Margin = Padding.Empty,
                    MaxLength = 3, TextAlign = HorizontalAlignment.Center, TabIndex = i, ImeMode = ImeMode.Disable,
                    AccessibleName = "IP-адрес, группа " + (i + 1)
                };
                octets[i] = input;
                layout.Controls.Add(input, i * 2, 0);
                input.PasteText = value => Paste(index, value);
                input.GotFocus += delegate { frame.Invalidate(); };
                input.LostFocus += delegate { frame.Invalidate(); };
                input.KeyPress += (sender, e) => TypeDigit(index, e);
                input.KeyDown += (sender, e) => Navigate(index, e);
                input.TextChanged += delegate { if (!updating) OnTextChanged(EventArgs.Empty); };
                if (i == octets.Length - 1) continue;
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 12));
                layout.Controls.Add(new HoverFreeLabel { Text = ".", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                    Margin = Padding.Empty, TabStop = false }, i * 2 + 1, 0);
            }
            frame.Controls.Add(layout);
            Controls.Add(frame);
        }

        public override string Text
        {
            get { return String.Join(".", octets.Select(box => box.Text)); }
            set { PutAddress(value); }
        }

        private static bool ValidOctet(string text, out byte value)
        {
            return Byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && text.Length <= 3;
        }

        private bool PutAddress(string value)
        {
            var parts = (value ?? "").Trim().Split('.');
            byte parsed;
            if (parts.Length != 4 || parts.Any(part => !ValidOctet(part, out parsed))) return false;
            updating = true;
            try
            {
                for (int i = 0; i < parts.Length; i++) octets[i].Text = parts[i];
            }
            finally { updating = false; }
            OnTextChanged(EventArgs.Empty);
            return true;
        }

        internal bool TryGetAddress(out IPAddress address)
        {
            address = null;
            var bytes = new byte[4];
            for (int i = 0; i < octets.Length; i++)
                if (!ValidOctet(octets[i].Text, out bytes[i])) return false;
            address = new IPAddress(bytes);
            return true;
        }

        internal void FocusFirst() { FocusGroup(0, true); }

        private void FocusGroup(int index, bool selectAll)
        {
            if (index < 0 || index >= octets.Length) return;
            var input = octets[index];
            input.Focus();
            if (selectAll) input.SelectAll();
            else input.Select(input.TextLength, 0);
        }

        private void TypeDigit(int index, KeyPressEventArgs e)
        {
            if (e.KeyChar == '.')
            {
                if (octets[index].TextLength > 0) FocusGroup(index + 1, true);
                e.Handled = true;
                return;
            }
            if (Char.IsControl(e.KeyChar)) return;
            e.Handled = true;
            if (e.KeyChar >= '0' && e.KeyChar <= '9') InsertDigitText(index, e.KeyChar.ToString());
        }

        private void Navigate(int index, KeyEventArgs e)
        {
            var input = octets[index];
            if (e.Modifiers != Keys.None || input.SelectionLength != 0) return;
            if ((e.KeyCode == Keys.Left || e.KeyCode == Keys.Back) && index > 0 && input.SelectionStart == 0)
            {
                e.SuppressKeyPress = true;
                FocusGroup(index - 1, false);
            }
            else if (e.KeyCode == Keys.Right && index < octets.Length - 1 && input.SelectionStart == input.TextLength)
            {
                e.SuppressKeyPress = true;
                FocusGroup(index + 1, true);
            }
        }

        private void InsertDigitText(int index, string digits)
        {
            var input = octets[index];
            byte value;
            string proposed = input.Text.Remove(input.SelectionStart, input.SelectionLength).Insert(input.SelectionStart, digits);
            if (digits.Length == 0 || digits.Any(ch => ch < '0' || ch > '9') || !ValidOctet(proposed, out value)) return;
            input.SelectedText = digits;
            if (input.TextLength == 3 && input.SelectionStart == input.TextLength) FocusGroup(index + 1, true);
        }

        private void Paste(int index, string value)
        {
            value = (value ?? "").Trim();
            if (value.IndexOf('.') >= 0)
            {
                if (PutAddress(value)) FocusGroup(octets.Length - 1, false);
            }
            else InsertDigitText(index, value);
        }

        internal void Apply(ThemePalette palette)
        {
            frame.BackColor = layout.BackColor = palette.SurfaceAlt;
            frame.EdgeColor = palette.InputBorder;
            frame.FocusColor = palette.SeaWave;
            foreach (Control child in layout.Controls)
            {
                child.BackColor = palette.SurfaceAlt;
                child.ForeColor = palette.Text;
            }
            frame.Invalidate(true);
        }

    }

    internal sealed class TenantHostsDialog : BrandWindow, IModuleOperation
    {
        internal const string CaptionText = "Настройка подключения устройств по Wi-Fi";
        private const string DialogTitle = "Доступ к серверу SQL по Wi-Fi";
        private const int FooterBottomInset = 24;
        private readonly ThemeToggleButton theme = new ThemeToggleButton { AccessibleName = "Переключить тему" };
        private readonly Ipv4Input address = new Ipv4Input { AccessibleName = "IP-адрес", TabIndex = 0 };
        private readonly BrandTextBox server = new BrandTextBox { AccessibleName = "Имя сервера", TabIndex = 1 };
        private readonly Label heading = FieldAlignedText(DialogTitle);
        private readonly Label caption = FieldAlignedText("Привяжи имя сервера к IP-адресу в файле hosts:");
        private readonly Label status = new FlushLabel { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            AccessibleName = "Результат проверки", Margin = new Padding(0, 8, 0, 8), WrapLines = true, InkLeft = graphics => 0 };
        private readonly BrandButton check = new BrandButton { Text = "Проверить" };
        private readonly BrandButton save = new BrandButton { Text = "Сохранить", Primary = true };
        private readonly BrandButton close = new BrandButton { Text = "Закрыть" };
        private ThemePalette colors;
        private readonly Func<IPAddress, CancellationToken, Task<string[]>> discover;
        private readonly Func<IPAddress, string, Task<LibraryInstallResult>> persist;
        private readonly Action<string> log;
        private CancellationTokenSource pendingCheck;
        private int tone, revision;
        private bool checking, saving;

        string IModuleOperation.ActiveOperation { get { return saving ? CaptionText : null; } }

        internal TenantHostsDialog(ThemePalette palette, Action<string> log,
            Func<IPAddress, CancellationToken, Task<string[]>> discover = null,
            Func<IPAddress, string, Task<LibraryInstallResult>> persist = null)
        {
            this.discover = discover ?? ((ip, token) => TenantHostsSettings.QueryServer(ip, token));
            this.persist = persist ?? Persist;
            this.log = log;
            SuspendLayout();
            Text = DialogTitle;
            Font = new Font("Segoe UI", 10F);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            ClientSize = new Size(560, 300);
            Icon = BrandAssets.LoadIcon();
            heading.Font = new Font("Segoe UI Semibold", 15F);
            status.Font = new Font("Segoe UI Semibold", 10F);

            var body = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(22, 16, 22, FooterBottomInset) };
            foreach (int height in new[] { 39, 38, 29, 42 })
                body.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            var banner = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
            banner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            banner.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            theme.Anchor = AnchorStyles.Right;
            theme.Margin = Padding.Empty;
            banner.Controls.Add(heading, 0, 0);
            banner.Controls.Add(theme, 1, 0);
            body.Controls.Add(banner, 0, 0);
            body.Controls.Add(caption, 0, 1);
            body.Controls.Add(Pair(Caption("IP-адрес:", "addressCaption"), Caption("Имя сервера:", "serverCaption")), 0, 2);
            body.Controls.Add(Pair(address,
                new PathFieldFrame(server) { Margin = Padding.Empty }), 0, 3);
            body.Controls.Add(status, 0, 4);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            ModuleNavigation.StandardFooter(footer, check, save, close);
            body.Controls.Add(footer, 0, 5);
            Controls.Add(body);

            SetTheme(palette.Dark);
            NativeWindowTheme.Bind(this, () => colors.Dark);
            SetStatus("Введи IP-адрес и имя сервера.", 0);
            theme.Click += delegate { SetTheme(!colors.Dark); };
            address.TextChanged += InputsChanged;
            server.TextChanged += InputsChanged;
            check.Click += async delegate { await CheckServer(); };
            FormClosed += delegate { if (pendingCheck != null) pendingCheck.Cancel(); };
            save.Click += async delegate { await SaveEntry(); };
            close.Click += delegate { Close(); };
            AcceptButton = check;
            CancelButton = close;
            UpdateActions();
            Shown += delegate
            {
                using (var graphics = CreateGraphics()) theme.Size = ThemeToggleButton.StandardSize(graphics.DpiY / 96F);
                address.FocusFirst();
            };
            ResumeLayout(true);
        }

        private static Label Caption(string text, string name)
        {
            return new InputCaptionLabel { Name = name, Text = text, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 3), TextAlign = ContentAlignment.BottomLeft };
        }

        private static Label FieldAlignedText(string text)
        {
            return new FlushLabel { Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, SingleLine = true, InkLeft = graphics => 0 };
        }

        private static Control Pair(Control first, Control second)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 14));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            first.Dock = second.Dock = DockStyle.Fill;
            row.Controls.Add(first, 0, 0);
            row.Controls.Add(second, 2, 0);
            return row;
        }

        private bool TryGetEntry(out IPAddress ip, out string host)
        {
            bool validName = TenantHostsSettings.TryNormalizeName(server.Text, out host);
            return address.TryGetAddress(out ip) && validName;
        }

        private void InputsChanged(object sender, EventArgs e)
        {
            revision++;
            if (pendingCheck != null) pendingCheck.Cancel();
            UpdateActions();
            IPAddress ip;
            string host;
            SetStatus(TryGetEntry(out ip, out host) ? "Нажми «Проверить», чтобы узнать, отвечает ли сервер." : "Введи IP-адрес и имя сервера.", 0);
        }

        private void UpdateActions()
        {
            IPAddress ip;
            string host;
            check.Enabled = save.Enabled = !checking && !saving && TryGetEntry(out ip, out host);
            address.Enabled = server.Enabled = close.Enabled = !saving;
        }

        private static Task<LibraryInstallResult> Persist(IPAddress ip, string host)
        {
            return Task.Run(() =>
            {
                using (var session = LibrarySession.Start())
                    return session.ExecuteSystem(TenantHostsSettings.Action, ip + "\t" + host, "", ignored => { });
            });
        }

        private async Task SaveEntry()
        {
            IPAddress ip;
            string host;
            if (checking || saving || !TryGetEntry(out ip, out host)) return;
            saving = true;
            UpdateActions();
            SetStatus("Сохраняем сетевую запись и сбрасываем кэш DNS.", 0);
            try
            {
                var result = await persist(ip, host);
                if (IsDisposed) return;
                string text = result.State == LibraryState.Installed ? result.Message : "Запись не подтверждена. " + result.Message;
                SetStatus(text, result.ExitCode == 0 ? 1 : -1);
                if (log != null)
                {
                    log(text.Replace("\r\n", " "));
                    if (!String.IsNullOrEmpty(result.LogPath)) log("Резервная копия hosts — " + result.LogPath);
                }
            }
            catch (Win32Exception error) { if (!IsDisposed) SetStatus(error.NativeErrorCode == 1223 ? "Сохранение отменено." : error.Message, -1); }
            catch (Exception error) { if (!IsDisposed) SetStatus("Запись не подтверждена. " + error.Message, -1); }
            finally
            {
                saving = false;
                if (!IsDisposed) UpdateActions();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (saving && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }

        private async Task CheckServer()
        {
            IPAddress ip;
            string expected;
            if (checking || saving || !TryGetEntry(out ip, out expected)) return;
            int current = revision;
            checking = true;
            UpdateActions();
            SetStatus("Проверяем сервер.", 0);
            try
            {
                string[] names;
                using (var cancellation = new CancellationTokenSource())
                {
                    pendingCheck = cancellation;
                    names = await discover(ip, cancellation.Token);
                }
                if (IsDisposed || current != revision) return;
                bool matches = names.Contains(expected, StringComparer.OrdinalIgnoreCase);
                if (matches) SetStatus("Сервер обнаружен.", 1);
                else SetStatus("Сервер не обнаружен.\r\n" + (names.Length == 0 ? "Нет ответа от SQL Server Browser." :
                    "По этому IP сервер сообщает другое имя."), -1);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!(error is SocketException || error is ArgumentException || error is InvalidOperationException)) throw;
                if (!IsDisposed && current == revision)
                    SetStatus("Сервер не обнаружен.\r\nНе удалось выполнить сетевую проверку.", -1);
            }
            finally
            {
                pendingCheck = null;
                checking = false;
                if (!IsDisposed) UpdateActions();
            }
        }

        private void SetStatus(string text, int state)
        {
            tone = state;
            status.Text = text.TrimEnd().TrimEnd('.', '!', '?', '…') + ".";
            status.ForeColor = tone > 0 ? colors.Good : tone < 0 ? colors.Danger : colors.Muted;
        }

        private void SetTheme(bool dark)
        {
            colors = ThemePalette.Create(dark);
            ApplyPalette(this, colors);
            address.Apply(colors);
            caption.ForeColor = colors.Muted;
            SetStatus(status.Text, tone);
            NativeWindowTheme.Apply(this, dark);
            Invalidate(true);
        }

        private static void ApplyPalette(Control control, ThemePalette palette)
        {
            control.BackColor = palette.Canvas;
            control.ForeColor = palette.Text;
            var button = control as BrandButton;
            if (button != null) button.Palette = palette;
            var toggle = control as ThemeToggleButton;
            if (toggle != null) { toggle.Palette = palette; toggle.Dark = palette.Dark; }
            var field = control as BrandTextBox;
            if (field != null) { field.Palette = palette; field.BackColor = palette.SurfaceAlt; }
            foreach (Control child in control.Controls) ApplyPalette(child, palette);
        }

    }
}
