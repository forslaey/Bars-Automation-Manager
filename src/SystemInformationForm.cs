using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class SystemInformationForm : ManagerModuleForm
    {
        private const int SpeedButtonHeight = 38;
        private const int SpeedButtonBottomSpace = 14;
        private const string SpeedStartText = "Проверить внешку";
        private const string SpeedCancelText = "Отменить проверку";
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly BrandButton refresh;
        private readonly BrandButton save;
        private bool reading;
        private readonly string[] reportSections = new string[5];
        private string speedReport;
        private readonly InformationFields[] sections = new InformationFields[5];
        private CancellationTokenSource speedStop;

        internal SystemInformationForm(int variant = 0) : base("Сведения о системе", new Size(960, 650))
        {
            if (variant >= 6 || variant == 0)
            {
                ClientSize = new Size(variant == 9 || variant == 0 ? 1000 : variant == 8 ? 780 : 900, variant == 8 ? 720 : 500);
                EnableCompactBanner(46, keepLogo: false);
            }
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var viewport = CreatePreview(variant == 0 ? 9 : variant, variant == 0);
            if (variant == 0 || variant == 9) viewport.Margin = Padding.Empty;
            body.Controls.Add(viewport, 0, 0);
            refresh = Button("Обновить", true);
            save = Button("Сохранить отчёт", true);
            var close = Button("Закрыть", false);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
            ModuleNavigation.StandardFooter(footer, refresh, save, close);
            body.Controls.Add(footer, 0, 1);
            if (variant == 0 || variant == 9)
            {
                viewport.ViewportChanged += delegate
                {
                    var margin = footer.Margin;
                    margin.Right = viewport.Maximum > 0 ? viewport.ScrollBarWidth : 0;
                    if (footer.Margin != margin) footer.Margin = margin;
                };
            }
            Root.Controls.Add(body, 0, 1);
            refresh.Click += async delegate { await Read(); };
            close.Click += delegate { Close(); };
            save.Click += delegate
            {
                string fileName;
                using (var prompt = new ReportNameDialog(Colors))
                {
                    if (ScopedDialogs.Show(this, prompt) != DialogResult.OK) { ApplicationJournal.Event(Text,"system.report.cancel","Сохранение отчёта отменено."); return; }
                    fileName = prompt.FileName;
                }
                using (var dialog = new SaveFileDialog { Filter = "Текстовый отчёт|*.txt", FileName = fileName, DefaultExt = "txt", AddExtension = true })
                    if (ScopedDialogs.Show(this, dialog) == DialogResult.OK)
                        try { File.WriteAllText(dialog.FileName, CreateReport(), new UTF8Encoding(true)); ApplicationJournal.Event(Text,"system.report.saved","Отчёт о системе сохранён."); }
                        catch (Exception error) { ApplicationJournal.Failure(Text,"system.report.error",error); BrandMessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                    else ApplicationJournal.Event(Text,"system.report.cancel","Сохранение отчёта отменено.");
            };
            if (variant == 0) Shown += async delegate { await Read(); };
            else refresh.Enabled = save.Enabled = false;
            FormClosed += delegate { stop.Cancel(); };
            SetTheme(ThemePreference.LoadDark(), false);
        }

        private ReleaseNotesWindow.ReleaseViewport CreatePreview(int variant, bool live = false)
        {
            string[][] groups = {
                new[] { "Процессор", "Intel Core i5-12450H", "Ядра / потоки", "8 / 12", "Частота", "2,0–4,4 ГГц" },
                new[] { "Оперативная память", "24 ГБ · DDR4", "Модули", "8 ГБ + 16 ГБ", "Скорость", "3200 МТ/с" },
                new[] { "Накопители", "Micron 2450 · NVMe SSD", "Ёмкость", "512 ГБ", "Свободно на C:", "186 из 475 ГБ" },
                new[] { "Windows", "Windows 11 Pro · x64", "Версия / сборка", "25H2 / 26200.7462", "Компьютер", "BARS-WORKSTATION" },
                new[] { "Устройства", "Windows не сообщает об ошибках", "Без драйвера", "0 устройств", "С ошибками", "0 устройств" },
                new[] { "Интернет", "Проверка по кнопке", "Сервис", "Cloudflare", "Трафик теста", "Около 14 МБ" }
            };
            bool compact = variant >= 6;
            int style = compact ? variant - 5 : variant;
            var host = new ReleaseNotesWindow.ReleaseViewport(Colors) { Dock = DockStyle.Fill };
            int columns = style == 3 ? 1 : style == 4 ? 3 : 2;
            bool alignToFooter = compact && style == 4;
            var page = new BufferedPanel();
            var grid = alignToFooter ? null : new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns,
                Padding = Padding.Empty, Margin = Padding.Empty };
            if (grid != null)
            {
                for (int c = 0; c < columns; c++)
                    grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / columns));
                page.Controls.Add(grid);
            }
            var cards = new Card[groups.Length];
            var captions = new Label[groups.Length];
            BrandButton speedButton = null;
            Label speedStatus = null;
            for (int i = 0; i < groups.Length; i++)
            {
                var data = groups[i];
                var card = new Card { Dock = DockStyle.Fill, Height = compact ? (style == 3 ? 96 : 136) : (style == 3 ? 128 : 190), Padding = new Padding(compact ? 10 : 16),
                    Margin = new Padding(0, 0, 12, 12), BorderColor = Colors.Border };
                cards[i] = card;
                if (alignToFooter) card.Dock = DockStyle.None;
                var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
                content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, compact ? 30 : (style == 3 ? 28 : 42)));
                content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var title = new InheritedThemeLabel { Text = data[0], Dock = DockStyle.Fill, ForeColor = Colors.SeaWave,
                    Font = new Font("Segoe UI", 11, FontStyle.Bold) };
                var value = new InheritedThemeLabel { Text = data[1], Dock = DockStyle.Fill, ForeColor = i == 4 ? Colors.Good : Colors.Text,
                    Font = new Font("Segoe UI", compact ? (style == 2 ? 13 : 11) : (style == 2 ? 15 : 12), FontStyle.Bold) };
                var details = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
                details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
                details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
                for (int r = 0; r < 2; r++)
                {
                    details.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                    details.Controls.Add(new InheritedThemeLabel { Text = data[2 + r * 2], Dock = DockStyle.Fill, ForeColor = Colors.Muted }, 0, r);
                    details.Controls.Add(new InheritedThemeLabel { Text = data[3 + r * 2], Dock = DockStyle.Fill,
                        ForeColor = i == 5 ? Colors.Warning : Colors.Text }, 1, r);
                }
                content.Controls.Add(title, 0, 0);
                content.Controls.Add(value, 0, 1);
                content.Controls.Add(details, 0, 2);
                if (i == 5)
                {
                    var caption = new InheritedThemeLabel { Dock = DockStyle.Top, Height = 32,
                        Text = "Скорость внешнего соединения", Tag = "system-heading",
                        Font = new Font("Segoe UI", 11, FontStyle.Bold) };
                    var speed = new InheritedThemeLabel { Dock = DockStyle.Fill,
                        Text = "Сервер: CloudFlare" + Environment.NewLine + "Объём: Затратим ~14–15 МБ на проверку",
                        Font = new Font("Segoe UI", 10, FontStyle.Bold), Tag = "system-good",
                        BackColor = Colors.Surface, ForeColor = Colors.Good };
                    captions[i] = caption;
                    speedStatus = speed;
                    var run = Button(SpeedStartText, true);
                    speedButton = run;
                    run.Dock = DockStyle.None;
                    var buttonRow = new Panel { Dock = DockStyle.Bottom, Height = SpeedButtonHeight + SpeedButtonBottomSpace };
                    buttonRow.Controls.Add(run);
                    EventHandler fitButton = delegate
                    {
                        if (!buttonRow.IsHandleCreated || buttonRow.Width == 0) return;
                        using (var graphics = buttonRow.CreateGraphics())
                        {
                            float scale = graphics.DpiX / 96F;
                            int height = ScalePixels(SpeedButtonHeight, scale);
                            int width = Math.Min(buttonRow.Width, PreferredSpeedButtonWidth(graphics, run, scale));
                            int reserved = height + ScalePixels(SpeedButtonBottomSpace, scale);
                            if (buttonRow.Height != reserved) buttonRow.Height = reserved;
                            run.SetBounds((buttonRow.Width - width) / 2, 0, width, height);
                        }
                    };
                    buttonRow.HandleCreated += fitButton;
                    buttonRow.SizeChanged += fitButton;
                    run.FontChanged += fitButton;
                    run.Click += async delegate
                    {
                        if (speedStop != null) { speedStop.Cancel(); return; }
                        using (var session = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                        {
                            ApplicationJournal.Event(Text, "speed.start", "Начато измерение скорости внешнего соединения.");
                            speedStop = session;
                            speedReport = null;
                            run.Text = SpeedCancelText;
                            speed.Tag = "system-good"; speed.ForeColor = Colors.Good;
                            try
                            {
                                var progress = new Progress<string>(text => { if (!IsDisposed) speed.Text = text; });
                                speed.Text = await Task.Run(() => InternetSpeedCheck.Run(session.Token,
                                    text => ((IProgress<string>)progress).Report(text)));
                                speedReport = "Измерено: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + Environment.NewLine + speed.Text;
                                ApplicationJournal.Event(Text, "speed.complete", "Скорость внешнего соединения измерена.", speed.Text);
                                speed.ForeColor = Colors.Good;
                            }
                            catch (OperationCanceledException) { ApplicationJournal.Event(Text, "speed.cancel", "Измерение отменено."); if (!IsDisposed) { speed.Text = "Проверка отменена"; speed.Tag = "system-problem"; speed.ForeColor = Colors.Danger; } }
                            catch (Exception error) { ApplicationJournal.Failure(Text, "speed.failure", error); if (!IsDisposed) { speed.Text = "Не удалось выполнить тест. " + error.Message; speed.Tag = "system-problem"; speed.ForeColor = Colors.Danger; } }
                            finally { speedStop = null; if (!IsDisposed) run.Text = SpeedStartText; }
                        }
                    };
                    card.Controls.Add(speed);
                    card.Controls.Add(buttonRow);
                    card.Controls.Add(caption);
                }
                else if (live)
                {
                    var caption = new InheritedThemeLabel { Text = data[0], Dock = DockStyle.Top, Height = 30,
                        Font = new Font("Segoe UI", 11, FontStyle.Bold), Tag = "system-heading" };
                    captions[i] = caption;
                    sections[i] = new InformationFields(Colors) { Dock = DockStyle.Fill };
                    card.Controls.Add(sections[i]);
                    card.Controls.Add(caption);
                }
                else card.Controls.Add(content);
                card.Paint += delegate(object sender, PaintEventArgs args)
                {
                    using (var pen = new Pen(Colors.SeaWave, 2))
                        args.Graphics.DrawLine(pen, 12, 9, 48, 9);
                };
                if (alignToFooter) page.Controls.Add(card);
                else if (style == 5 && i == 0) { grid.Controls.Add(card, 0, 0); grid.SetColumnSpan(card, 2); }
                else grid.Controls.Add(card);
            }
            host.AddPage(page);
            if (alignToFooter)
            {
                EventHandler fitCards = delegate { ArrangeCards(host, page, cards, captions, speedButton, speedStatus); };
                host.HandleCreated += fitCards;
                host.SizeChanged += fitCards;
                speedStatus.TextChanged += fitCards;
                Shown += fitCards;
                return host;
            }

            int rows = style == 5 ? 4 : (groups.Length + columns - 1) / columns;
            grid.RowCount = rows;
            int rowHeight = compact ? (style == 3 ? 100 : 136) : (style == 3 ? 140 : 202);
            for (int row = 0; row < rows; row++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
            page.Height = rows * rowHeight;
            EventHandler arrange = delegate
            {
                int fittedRow = Math.Max(rowHeight, host.ClientSize.Height / rows);
                foreach (RowStyle row in grid.RowStyles) row.Height = fittedRow;
                page.Height = fittedRow * rows;
                int gutter = page.Height > host.ClientSize.Height ? host.ScrollBarWidth : 0;
                page.Width = Math.Max(1, host.ClientSize.Width - gutter);
                host.ShowPage(page);
            };
            host.SizeChanged += arrange;
            host.HandleCreated += arrange;
            return host;
        }
        private static int ScalePixels(int pixels, float scale) { return (int)Math.Round(pixels * scale); }

        private static int PreferredSpeedButtonWidth(Graphics graphics, Button button, float scale)
        {
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            int start = TextRenderer.MeasureText(graphics, SpeedStartText, button.Font, Size.Empty, flags).Width;
            int cancel = TextRenderer.MeasureText(graphics, SpeedCancelText, button.Font, Size.Empty, flags).Width;
            return Math.Max(start, cancel) + ScalePixels(32, scale);
        }

        private static void ArrangeCards(ReleaseNotesWindow.ReleaseViewport host, Panel page, Card[] cards,
            Label[] captions, BrandButton speedButton, Label speedStatus)
        {
            Size viewport = host.ClientSize;
            if (!host.IsHandleCreated || viewport.Width < 1 || viewport.Height < 1) return;
            using (var graphics = host.CreateGraphics())
            {
                // Older WinForms can leave DeviceDpi at 96 for a system-aware child.
                float scale = graphics.DpiX / 96F;
                int gap = ModuleNavigation.ScaleGap(scale);
                int verticalGap = ScalePixels(12, scale);
                int minimumRow = ScalePixels(166, scale);
                var speedCard = cards[cards.Length - 1];
                var speedCaption = captions[cards.Length - 1];
                int minimumCard = PreferredSpeedButtonWidth(graphics, speedButton, scale) + speedCard.Padding.Horizontal;
                int columns = 3, rows, width, ordinaryWidth, remainder, lastRow, contentHeight;
                int gutter = 0;
                while (true)
                {
                    width = Math.Max(1, viewport.Width - gutter);
                    int columnSpace = width - gap * (columns - 1);
                    if (columns > 1 && columnSpace < minimumCard * columns) { columns--; continue; }
                    rows = (cards.Length + columns - 1) / columns;
                    ordinaryWidth = columnSpace / columns;
                    remainder = columnSpace % columns;
                    int speedColumn = (cards.Length - 1) % columns;
                    int speedWidth = ordinaryWidth + (speedColumn < remainder ? 1 : 0) - speedCard.Padding.Horizontal;
                    int speedHeight = HeadingHeight(graphics, speedCaption, speedWidth, 32, scale) +
                        WrappedHeight(graphics, speedStatus, speedWidth) +
                        ScalePixels(SpeedButtonHeight, scale) + ScalePixels(SpeedButtonBottomSpace, scale) +
                        verticalGap + speedCard.Padding.Vertical;
                    lastRow = Math.Max(minimumRow, speedHeight);
                    contentHeight = (rows - 1) * minimumRow + lastRow;
                    if (gutter != 0 || contentHeight <= viewport.Height) break;
                    gutter = host.ScrollBarWidth;
                }

                int extraHeight = Math.Max(0, viewport.Height - contentHeight) / rows;
                int rowHeight = minimumRow + extraHeight;
                page.SuspendLayout();
                try
                {
                    page.Size = new Size(width, contentHeight + extraHeight * rows);
                    for (int i = 0; i < cards.Length; i++)
                    {
                        int column = i % columns;
                        var card = cards[i];
                        int row = i / columns;
                        int height = row == rows - 1 ? lastRow + extraHeight : rowHeight;
                        card.SetBounds(column * (ordinaryWidth + gap) + Math.Min(column, remainder),
                            row * rowHeight, ordinaryWidth + (column < remainder ? 1 : 0), height - verticalGap);
                        var caption = captions[i];
                        if (caption == null) continue;
                        int heading = HeadingHeight(graphics, caption, card.DisplayRectangle.Width,
                            caption == speedCaption ? 32 : 30, scale);
                        if (caption.Height != heading) caption.Height = heading;
                    }
                }
                finally { page.ResumeLayout(true); }
            }
            host.ShowPage(page);
        }

        private static int WrappedHeight(Graphics graphics, Label label, int width)
        {
            return TextRenderer.MeasureText(graphics, label.Text, label.Font,
                new Size(Math.Max(1, width), Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        }

        private static int HeadingHeight(Graphics graphics, Label label, int width, int minimum, float scale)
        {
            return Math.Max(ScalePixels(minimum, scale), WrappedHeight(graphics, label, width) + ScalePixels(3, scale));
        }

        private async Task Read()
        {
            if (reading) return;
            ApplicationJournal.Event(Text, "system.snapshot.start", "Начато чтение сведений о системе.");
            reading = true;
            refresh.Enabled = save.Enabled = false;
            Array.Clear(reportSections, 0, reportSections.Length);
            foreach (var section in sections) section.ShowValues("Читаем сведения…", Colors);
            var clock = Stopwatch.StartNew();
            try
            {
                var windows = ReadSection(0, 3, () => SystemInformationReader.ReadWindows());
                var devices = ReadSection(4, 4, () => SystemDeviceSummary.Read());
                var hardware = ReadHardware();
                await Task.WhenAll(windows, devices, hardware);
                ApplicationJournal.Event(Text, "system.snapshot.complete", stop.IsCancellationRequested
                    ? "Чтение сведений о системе отменено." : reportSections.Any(value => String.IsNullOrEmpty(value) || value.StartsWith("Не удалось") || value.StartsWith("Сведения не получены")) ?
                    "Часть сведений о системе получить не удалось." : "Чтение сведений о системе завершено.", "ms=" + clock.ElapsedMilliseconds);
            }
            finally
            {
                reading = false;
                if (!IsDisposed) refresh.Enabled = save.Enabled = true;
                PerformanceTrace.Duration("system-information.snapshot", clock.ElapsedMilliseconds);
            }
        }

        private async Task ReadHardware()
        {
            IProgress<Tuple<int, string>> progress = new Progress<Tuple<int, string>>(item => ShowHardware(item.Item1, item.Item2));
            string[] values = await Task.Run(() => SystemInformationReader.ReadHardware(stop.Token,
                (index, value) => progress.Report(Tuple.Create(index, value))));
            for (int i = 0; i < values.Length; i++) ShowHardware(i, values[i]);
        }

        private void ShowHardware(int index, string value)
        {
            if (IsDisposed || stop.IsCancellationRequested || value == null || reportSections[index + 1] == value) return;
            reportSections[index + 1] = value;
            sections[index].ShowValues(value, Colors);
        }

        private async Task ReadSection(int index, int section, Func<string> read)
        {
            var clock = Stopwatch.StartNew();
            string result = await Task.Run(() =>
            {
                try { return read(); }
                catch (Exception error) { ApplicationJournal.Failure("Сведения о системе", "system.section.failure." + index, error); return "Не удалось получить сведения. " + error.Message; }
            });
            if (IsDisposed || stop.IsCancellationRequested) return;
            reportSections[index] = result;
            sections[section].ShowValues(result, Colors);
            PerformanceTrace.Duration("system-information." + index, clock.ElapsedMilliseconds);
        }
        private string CreateReport()
        {
            string[] headings = { "Windows", "Процессор", "Память", "Накопители", "Устройства" };
            var report = new StringBuilder();
            for (int i = 0; i < headings.Length; i++)
            {
                report.AppendLine(headings[i] + ":");
                report.AppendLine(reportSections[i] ?? "Сведения ещё не получены");
                report.AppendLine();
            }
            if (!String.IsNullOrEmpty(speedReport))
            {
                report.AppendLine("Средняя скорость внешнего соединения:");
                report.AppendLine(speedReport);
            }
            return report.ToString();
        }
        protected override void OnThemeChanged()
        {
            base.OnThemeChanged();
            Recolor(this);
        }

        private void Recolor(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (Equals(child.Tag, "system-heading")) child.ForeColor = Colors.SeaWave;
                if (Equals(child.Tag, "system-good")) child.ForeColor = Colors.Good;
                if (Equals(child.Tag, "system-problem")) child.ForeColor = Colors.Danger;
                Recolor(child);
            }
        }

        private sealed class InformationFields : Panel
        {
            private readonly ReleaseNotesWindow.ReleaseViewport viewport;
            private readonly Panel page = new Panel();
            private bool arranging;
            private readonly TableLayoutPanel fields = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty
            };

            internal InformationFields(ThemePalette palette)
            {
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                viewport = new ReleaseNotesWindow.ReleaseViewport(palette) { Dock = DockStyle.Fill };
                page.Controls.Add(fields);
                viewport.AddPage(page);
                Controls.Add(viewport);
                viewport.SizeChanged += delegate { Arrange(); };
                fields.SizeChanged += delegate { Arrange(); };
                HandleCreated += delegate { Arrange(); };
            }

            internal void ShowValues(string text, ThemePalette palette)
            {
                fields.SuspendLayout();
                while (fields.Controls.Count > 0) fields.Controls[0].Dispose();
                fields.Controls.Clear();
                fields.RowStyles.Clear();
                foreach (string line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int split = line.IndexOf(':');
                    var label = new InheritedThemeLabel
                    {
                        AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 7),
                        MaximumSize = new Size(Math.Max(100, viewport.Width - 22), 0),
                        Text = line, BackColor = palette.Surface, ForeColor = palette.Text,
                        Font = new Font("Segoe UI", 9.5F),
                        Tag = line.IndexOf("ошиб", StringComparison.OrdinalIgnoreCase) >= 0 ? "system-problem" : ""
                    };
                    if (split < 0 && fields.Controls.Count == 0) label.Font = new Font("Segoe UI", 10, FontStyle.Bold);
                    if (line.IndexOf("не сообщила об устройствах с ошибками", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        label.ForeColor = palette.Good;
                        label.Tag = "system-good";
                    }
                    else if (line.IndexOf("код проблемы", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        label.ForeColor = palette.Danger;
                        label.Tag = "system-problem";
                    }
                    else if (line.StartsWith("Не удалось", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("Истекло", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("Проверка отменена", StringComparison.OrdinalIgnoreCase))
                    { label.ForeColor = palette.Danger; label.Tag = "system-problem"; }
                    if (Equals(label.Tag, "system-problem") || Equals(label.Tag, "system-good"))
                        label.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
                    fields.Controls.Add(label);
                }
                fields.ResumeLayout();
                Arrange();
            }

            private void Arrange()
            {
                if (arranging || viewport.IsDisposed || viewport.Width < 1) return;
                arranging = true;
                try {
                page.Width = Math.Max(1, viewport.Width - viewport.ScrollBarWidth);
                fields.Width = page.Width;
                foreach (Control label in fields.Controls)
                    label.MaximumSize = new Size(page.Width, 0);
                page.Height = Math.Max(1, fields.PreferredSize.Height);
                viewport.ShowPage(page);
                } finally { arranging = false; }
            }
        }
    }
}
