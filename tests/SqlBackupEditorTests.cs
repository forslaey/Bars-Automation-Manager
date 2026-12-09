using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class SqlBackupEditorTests
    {
        private static IEnumerable<Control> Walk(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var descendant in Walk(child)) yield return descendant;
            }
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        private static void CheckSelectedLayout(SqlBackupEditor editor, Control[] controls, IDictionary<string, BrandComboBox> choices)
        {
            var header = controls.OfType<InputCaptionLabel>().Single(label => label.Text == "Резервное копирование БД");
            var toggle = controls.OfType<ThemeToggleButton>().Single();
            var card = controls.OfType<Card>().First();
            var review = controls.OfType<BrandButton>().Single(button => button.Text == "Проверить настройки");
            var close = controls.OfType<BrandButton>().Single(button => button.Text == "Закрыть");
            var viewport = controls.OfType<FillContentPanel>().Single();
            int headerBottom = Math.Max(header.PointToScreen(new Point(0, header.Height)).Y,
                toggle.PointToScreen(new Point(0, toggle.Height)).Y);
            int cardGap = card.PointToScreen(Point.Empty).Y - headerBottom;
            int footerGap = review.PointToScreen(Point.Empty).Y - viewport.PointToScreen(new Point(0, viewport.Height)).Y;
            int bottomInset = editor.PointToScreen(new Point(0, editor.ClientSize.Height)).Y -
                close.PointToScreen(new Point(0, close.Height)).Y;
            Check(cardGap >= 12 && footerGap >= ModuleNavigation.ActionGap && bottomInset >= 18,
                "Space below the header and standard footer clearance");
            Check(close.PointToScreen(Point.Empty).Y == review.PointToScreen(Point.Empty).Y && close.Height == review.Height,
                "Both footer actions share one baseline and height");
            var hour = choices["Часы"];
            var minute = choices["Минуты"];
            var account = choices["Права задачи Windows"];
            var timeLabel = controls.OfType<InputCaptionLabel>().Single(label => label.Text == "Время ежедневно:");
            Check(minute.PointToScreen(new Point(minute.ClientSize.Width, 0)).X ==
                account.PointToScreen(new Point(account.ClientSize.Width, 0)).X,
                "The minutes field reaches the schedule card's right field edge");
            Check(hour.PointToScreen(Point.Empty).X == timeLabel.PointToScreen(Point.Empty).X,
                "The time caption and hours start at the same horizontal position");
            var expectedCaptions = new[] { "Папка с файлами базы данных:", "SQL сервер:", "База данных:",
                "Папка для резервных копий:", "Сценарий копирования:", "Время ежедневно:", "Запуск задачи Windows:" };
            var captions = controls.OfType<InputCaptionLabel>().Where(label => expectedCaptions.Contains(label.Text)).ToArray();
            Check(captions.Length == expectedCaptions.Length && captions.All(label =>
                label.Padding.Bottom > 0 && label.ClientSize.Height >= label.Font.Height + label.Padding.Bottom + 4),
                "All seven field captions have an increased gap below the text");
        }

        [STAThread]
        private static int Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                foreach (bool dark in new[] { true, false })
                using (var editor = new SqlBackupEditor(dark, sampleDatabases: true))
                {
                    editor.Show();
                    Application.DoEvents();
                    var controls = Walk(editor).ToArray();
                    var choices = controls.OfType<BrandComboBox>().ToDictionary(control => control.AccessibleName);
                    var buttons = controls.OfType<BrandButton>().ToArray();
                    var review = buttons.Single(button => button.Text == "Проверить настройки");
                    Check(choices["База данных"].Items.Count == 2 && choices["Экземпляр SQL Server"].Text.StartsWith(Environment.MachineName),
                        "Demonstration data and local computer name are available");
                    Check(controls.OfType<BrandTextBox>().Count() == 2 && controls.OfType<BrandTextBox>().All(field => field.ReadOnly),
                        "Only the two paths use text fields");
                    Check(choices["Сценарий копирования"].Items.Count == 2 && choices["Права задачи Windows"].Items.Count == 2,
                        "Scenario and Windows rights are independent choices");
                    choices["База данных"].SelectedIndex = 1;
                    choices["Сценарий копирования"].SelectedIndex = 1;
                    choices["Права задачи Windows"].SelectedIndex = 1;
                    choices["Часы"].SelectedIndex = 5;
                    choices["Минуты"].SelectedIndex = 45;

                    foreach (var title in new[] { "Выбери папку с файлами базы данных", "Выбери папку для резервных копий" })
                    {
                        string picked = null;
                        using (var timer = new Timer { Interval = 40 })
                        {
                            timer.Tick += delegate
                            {
                                var picker = Application.OpenForms.OfType<BrandPathDialog>().SingleOrDefault();
                                if (picker == null) return;
                                picked = picker.Text;
                                picker.Close();
                            };
                            timer.Start();
                            buttons.Single(button => button.AccessibleName == title).PerformClick();
                        }
                        Check(picked == title, "Both paths use the branded folder picker");
                    }

                    string summary = null;
                    using (var timer = new Timer { Interval = 40 })
                    {
                        timer.Tick += delegate
                        {
                            var dialog = Application.OpenForms.OfType<BrandMessageDialog>().SingleOrDefault();
                            if (dialog == null) return;
                            summary = Walk(dialog).OfType<JournalTextBox>().First().Text;
                            dialog.Close();
                        };
                        timer.Start();
                        review.PerformClick();
                    }
                    Check(summary != null && summary.Contains("Bars_Учебная") && summary.Contains("05:45") &&
                        summary.Contains("По календарным датам") && summary.Contains("С повышенными правами") &&
                        summary.Contains("Задача и файлы не создаются"), "The review uses the selected values");
                    using (var bitmap = new Bitmap(editor.Width, editor.Height))
                    {
                        editor.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "backup-dark.png" : "backup-light.png"));
                    }
                    foreach (float scale in new[] { 1F, 1.25F, 1.5F, 2F })
                    {
                        if (scale != 1F) editor.Scale(new SizeF(scale, scale));
                        Application.DoEvents();
                        CheckSelectedLayout(editor, controls, choices);
                        using (var graphics = review.CreateGraphics())
                            foreach (var button in buttons)
                                Check(button.MeasureCaptionHeight(graphics) <= button.Height,
                                    button.Text + " fits at scale " + scale + " in " + button.ClientSize);
                        var bounds = editor.ClientRectangle;
                        Check(bounds.Contains(editor.RectangleToClient(review.RectangleToScreen(review.ClientRectangle))),
                            "Review stays visible");
                        if (scale != 1F) editor.Scale(new SizeF(1F / scale, 1F / scale));
                    }
                    controls.OfType<ThemeToggleButton>().Single().PerformClick();
                    Check(review.Palette.Dark != dark, "Theme toggle updates action palette");
                    editor.Close();
                }
                Rectangle[] darkFooterBounds = null;
                foreach (bool dark in new[] { true, false })
                using (var editor = new SqlBackupEditor(dark, sampleDatabases: false, allowScheduling: true))
                {
                    editor.Show();
                    Application.DoEvents();
                    var buttons = Walk(editor).OfType<BrandButton>().Where(button =>
                        button.Text == "Создать сценарий" || button.Text == "Проверить настройки" || button.Text == "Закрыть")
                        .OrderBy(button => button.Left).ToArray();
                    Check(buttons.Select(button => button.Text).SequenceEqual(new[] { "Создать сценарий", "Проверить настройки", "Закрыть" }) &&
                        buttons.Max(button => button.Width) - buttons.Min(button => button.Width) <= 1 &&
                        buttons.Select(button => button.Height).Distinct().Count() == 1 &&
                        buttons.All(button => button.Height >= 48),
                        "Live footer has equal full-height buttons in the expected order");
                    var firstCard = Walk(editor).OfType<Card>().First();
                    int left = firstCard.PointToScreen(Point.Empty).X;
                    int right = firstCard.PointToScreen(new Point(firstCard.Width, 0)).X;
                    Check(buttons[0].PointToScreen(Point.Empty).X == left &&
                        buttons[2].PointToScreen(new Point(buttons[2].Width, 0)).X == right &&
                        buttons[1].Left - buttons[0].Right == buttons[2].Left - buttons[1].Right,
                        "Footer spans the card width with equal gaps");
                    var footerBounds = buttons.Select(button =>
                        editor.RectangleToClient(button.RectangleToScreen(button.ClientRectangle))).ToArray();
                    if (dark) darkFooterBounds = footerBounds;
                    else Check(darkFooterBounds.SequenceEqual(footerBounds), "Footer geometry is identical in both themes");
                    var account = Walk(editor).OfType<BrandComboBox>().Single(field => field.AccessibleName == "Права задачи Windows");
                    var hint = Walk(editor).OfType<FlushLabel>().Single(label => label.Text.StartsWith("От текущего пользователя"));
                    var card = Walk(editor).OfType<Card>().Last();
                    int above = hint.PointToScreen(Point.Empty).Y + hint.Height / 2 -
                        account.PointToScreen(new Point(0, account.Height)).Y;
                    int below = card.PointToScreen(new Point(0, card.Height)).Y -
                        hint.PointToScreen(Point.Empty).Y - hint.Height / 2;
                    Check(Math.Abs(above - below) <= 3, "Session explanation is centered below the account field");
                    var client = editor.Controls[0];
                    using (var bitmap = new Bitmap(client.Width, client.Height))
                    {
                        client.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                            dark ? "full-footer-dark.png" : "full-footer-light.png"));
                    }
                    editor.Close();
                }
                foreach (SqlBackupLayout layout in Enum.GetValues(typeof(SqlBackupLayout)))
                foreach (bool dark in new[] { true, false })
                using (var editor = new SqlBackupEditor(dark, sampleDatabases: true, layout: layout))
                {
                    editor.Show();
                    Application.DoEvents();
                    var controls = Walk(editor).ToArray();
                    var choices = controls.OfType<BrandComboBox>().ToDictionary(control => control.AccessibleName);
                    Check(choices["Экземпляр SQL Server"].Items.Count == 1, "A preview has only one SQL instance");
                    Check(Equals(choices["Сценарий копирования"].Items[0], "Ежедневно"), "Daily scenario text");
                    choices["Сценарий копирования"].SelectedIndex = 1;
                    Check(controls.OfType<Label>().Any(label => label.Text == "Имя копии содержит дату. Старые копии сохраняются без ограничений их количества."),
                        "Exact calendar scenario description");
                    choices["Права задачи Windows"].SelectedIndex = 1;
                    Application.DoEvents();
                    var client = editor.Controls[0];
                    foreach (var button in controls.OfType<BrandButton>())
                    using (var graphics = button.CreateGraphics())
                        Check(button.MeasureCaptionHeight(graphics) <= button.Height, layout + ": " + button.Text + " is clipped");
                    foreach (var label in controls.OfType<Label>().Where(label => label.Visible && label.Text.Length > 0))
                    using (var graphics = label.CreateGraphics())
                    {
                        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                            (label is FlushLabel ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine);
                        var desired = TextRenderer.MeasureText(graphics, label.Text, label.Font,
                            new Size(label.Width, Int32.MaxValue), flags);
                        Check(desired.Width <= label.Width && desired.Height <= label.Height, layout + ": " + label.Text + " is clipped");
                    }
                    using (var bitmap = new Bitmap(client.Width, client.Height))
                    {
                        client.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                            "layout-" + (int)(layout + 1) + (dark ? "-dark.png" : "-light.png")));
                    }
                    editor.Close();
                }
                Console.WriteLine("PASS: five layouts, both themes, SQL selection, both scenarios and task modes, folder picker, time, review, 100-200% layout.");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
