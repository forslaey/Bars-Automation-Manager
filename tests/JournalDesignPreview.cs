using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class JournalDesignPreview : BrandWindow
    {
        private readonly Font headingFont = new Font("Segoe UI", 17, FontStyle.Bold);
        private readonly Font strongFont = new Font("Segoe UI", 10, FontStyle.Bold);
        private readonly Font codeFont = new Font("Consolas", 9.5f);
        private readonly Font smallFont = new Font("Segoe UI", 9);
        private readonly ThemeToggleButton theme;
        private readonly BrandButton details;
        private readonly TableLayoutPanel entries;
        private readonly Label summary, hint;
        private readonly Card card;
        private readonly BrandButton open, close;
        private readonly Label[] times = new Label[4], names = new Label[4], notes = new Label[4];
        private ThemePalette colors = ThemePalette.Create(true);
        private bool technical;

        private static readonly string[] HumanTime = { "12:34:08", "12:34:09", "12:34:09", "12:34:10" };
        private static readonly string[] HumanName = {
            "Запросили завершение мониторинга", "Процесс завершился", "Файл ещё занят", "Очистка завершена"
        };
        private static readonly string[] HumanNote = {
            "Начали завершение фонового процесса.", "Windows подтвердила, что процесс остановлен.",
            "Подождали, пока Windows освободит файл.", "Файл мониторинга и его автозапуск удалены."
        };
        private static readonly string[] TechTime = { "12:34:08.022", "12:34:09.104", "12:34:09.118", "12:34:10.021" };
        private static readonly string[] TechName = {
            "StopMonitor · PROCESS_STOP", "WaitForExit · ExitCode 0", "DeleteFile · Win32 32 (0x20)", "CleanupComplete · ExitCode 0"
        };
        private static readonly string[] TechNote = {
            "Bars.ServiceMonitor.exe · PID 8240 · сеанс 1", "Процесс завершён штатно. Ожидание заняло 1082 мс.",
            "Файл используется другим процессом. Назначен повтор.", "Файл удалён. Запись HKCU Run отсутствует. Всего 1999 мс."
        };

        private JournalDesignPreview()
        {
            SuspendLayout();
            Text = "Журнал мониторинга · Превью";
            ClientSize = new Size(800, 474);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10);
            Icon = BrandAssets.LoadIcon();
            MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            NativeWindowTheme.Bind(this, () => colors.Dark);

            var root = Rows(54, 0, ModuleNavigation.FooterButtonHeight + 2 * ModuleNavigation.ActionGap);
            root.Padding = new Padding(24, 14, 24, 0);
            Controls.Add(root);
            var heading = Columns(0, 88);
            var title = ModuleHeadingStyle.Create("Журнал мониторинга", true);
            title.Font.Dispose();
            title.Font = headingFont;
            title.Margin = new Padding(0, 0, 0, ModuleNavigation.ActionGap);
            heading.Controls.Add(title, 0, 0);
            theme = new ThemeToggleButton { Anchor = AnchorStyles.Right, Size = ThemeToggleButton.StandardSize(1), AccessibleName = "Сменить тему" };
            theme.Click += delegate { SetTheme(!colors.Dark); };
            heading.Controls.Add(theme, 1, 0);
            root.Controls.Add(heading, 0, 0);

            card = new Card { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(14, 9, 14, 9) };
            entries = Rows(40, 0, 0, 0, 0, 44);
            for (int i = 1; i <= 4; i++) entries.RowStyles[i].Height = 25;
            card.Controls.Add(entries);
            root.Controls.Add(card, 0, 1);
            summary = Caption("", strongFont);
            entries.Controls.Add(summary, 0, 0);
            for (int i = 0; i < 4; i++)
            {
                var row = Columns(116, 0);
                times[i] = Caption("", codeFont);
                row.Controls.Add(times[i], 0, 0);
                var text = Rows(0, 0);
                text.RowStyles[0].Height = text.RowStyles[1].Height = 50;
                names[i] = Caption("", strongFont);
                notes[i] = Caption("", smallFont);
                names[i].TextAlign = ContentAlignment.BottomLeft;
                notes[i].TextAlign = ContentAlignment.TopLeft;
                text.Controls.Add(names[i], 0, 0);
                text.Controls.Add(notes[i], 0, 1);
                row.Controls.Add(text, 1, 0);
                entries.Controls.Add(row, 0, i + 1);
                row.Paint += (sender, args) =>
                {
                    using (var pen = new Pen(colors.Border))
                        args.Graphics.DrawLine(pen, 0, 0, row.ClientSize.Width, 0);
                };
            }
            var context = Columns(0, 216);
            context.Margin = new Padding(0, 4, 0, 0);
            hint = Caption("", smallFont);
            context.Controls.Add(hint, 0, 0);
            details = Button("Подробности операции");
            details.Click += delegate { ShowTab(!technical); };
            context.Controls.Add(details, 1, 0);
            entries.Controls.Add(context, 0, 5);

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                Padding = new Padding(0, ModuleNavigation.ActionGap, 0, ModuleNavigation.ActionGap) };
            open = Button("Открыть журнал");
            close = Button("Закрыть");
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
            open.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo(SavePreviewLog()) { UseShellExecute = true }); }
                catch (Exception error) { BrandMessageBox.Show(this, error.Message, Text); }
            };
            close.Click += delegate { Close(); };
            ModuleNavigation.RightAlignedFooter(footer, open, close);
            root.Controls.Add(footer, 0, 2);

            SetTheme(true);
            ShowTab(false);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ResumeLayout(true);
            Load += delegate { WindowPlacement.Constrain(this); };
        }

        private void SetTheme(bool dark)
        {
            colors = ThemePalette.Create(dark);
            BackColor = colors.Canvas;
            theme.Palette = colors;
            theme.Dark = dark;
            card.BackColor = colors.Surface;
            card.BorderColor = colors.Border;
            foreach (Control control in Walk(this))
            {
                var button = control as BrandButton;
                if (button != null) button.Palette = colors;
                var label = control as Label;
                if (label != null) label.ForeColor = colors.Text;
            }
            ColorRows();
            NativeWindowTheme.Apply(this, dark);
            Invalidate(true);
        }

        private void ColorRows()
        {
            summary.ForeColor = colors.SeaWave;
            hint.ForeColor = colors.Muted;
            for (int i = 0; i < times.Length; i++)
            {
                times[i].ForeColor = notes[i].ForeColor = colors.Muted;
                names[i].ForeColor = i == 3 ? colors.Good : i == 2 ? colors.Warning : colors.Text;
            }
        }

        private void ShowTab(bool showTechnical)
        {
            technical = showTechnical;
            summary.Text = technical ? "M-042 · Завершение процесса мониторинга" : "Завершение процесса мониторинга";
            hint.Text = technical ? "Локальное время · Пример диагностики" : "11 декабря 2026 г. · Пример действий";
            details.Text = technical ? "К журналу действий" : "Подробности операции";
            for (int i = 0; i < times.Length; i++)
            {
                times[i].Text = (technical ? TechTime : HumanTime)[i];
                names[i].Text = (technical ? TechName : HumanName)[i];
                notes[i].Text = (technical ? TechNote : HumanNote)[i];
            }
            ColorRows();
        }

        private string SavePreviewLog()
        {
            string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Примеры журналов");
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, technical ? "Технические детали M-042.log" : "Действия M-042.txt");
            File.WriteAllLines(file, new[] { summary.Text, "Демонстрационные данные", "" }
                .Concat(Enumerable.Range(0, 4).Select(i => times[i].Text + "  " + names[i].Text + Environment.NewLine + notes[i].Text)), new UTF8Encoding(true));
            return file;
        }

        private static TableLayoutPanel Rows(params int[] heights)
        {
            var table = new BufferedLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = heights.Length, ColumnCount = 1 };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in heights) table.RowStyles.Add(new RowStyle(height == 0 ? SizeType.Percent : SizeType.Absolute, height == 0 ? 100 : height));
            return table;
        }

        private static TableLayoutPanel Columns(params int[] widths)
        {
            var table = new BufferedLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = 1, ColumnCount = widths.Length };
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (int width in widths) table.ColumnStyles.Add(new ColumnStyle(width == 0 ? SizeType.Percent : SizeType.Absolute, width == 0 ? 100 : width));
            return table;
        }

        private static Label Caption(string text, Font font)
        { return new HoverFreeLabel { Text = text, Font = font, Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft }; }

        private static BrandButton Button(string text)
        { return new BrandButton { Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty }; }

        private static System.Collections.Generic.IEnumerable<Control> Walk(Control root)
        { foreach (Control child in root.Controls) { yield return child; foreach (var nested in Walk(child)) yield return nested; } }

        private void SaveScreenshot(string name)
        {
            for (int tick = 0; tick < 12; tick++) Application.DoEvents();
            foreach (var control in times.Concat(names).Concat(notes).Concat(new[] { summary, hint }))
            {
                Size text = TextRenderer.MeasureText(control.Text, control.Font);
                if (text.Width > control.Width || text.Height > control.Height)
                    throw new InvalidOperationException("Preview text does not fit: " + control.Text + " " + text + " / " + control.Size);
            }
            using (var bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".png"));
            }
        }

        [STAThread] private static int Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new JournalDesignPreview())
            {
                if (Environment.GetEnvironmentVariable("BARS_CAPTURE_JOURNAL_DESIGN") != "1") { Application.Run(form); return 0; }
                try
                {
                    form.Show();
                    foreach (bool dark in new[] { true, false })
                    {
                        string theme = dark ? "dark" : "light";
                        form.SetTheme(dark);
                        form.ShowTab(false);
                        form.SaveScreenshot("journal-actions-" + theme);
                        if (!File.ReadAllText(form.SavePreviewLog()).Contains(HumanNote[3])) return 1;
                        form.details.PerformClick();
                        if (!form.technical || !form.summary.Text.Contains("M-042")) return 1;
                        form.SaveScreenshot("journal-technical-" + theme);
                        if (!File.ReadAllText(form.SavePreviewLog()).Contains("Win32 32")) return 1;
                        form.details.PerformClick();
                        if (form.technical) return 1;
                    }
                    Console.WriteLine("PASS: both themes, tab navigation, operation details and correct journal export.");
                    return 0;
                }
                catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            }
        }
    }
}
