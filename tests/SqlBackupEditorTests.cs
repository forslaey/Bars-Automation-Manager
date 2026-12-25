using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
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

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);

        private static void NativeBackup(uint dpi)
        {
            foreach (bool dark in new[] { false, true })
            using (var editor = new SqlBackupEditor(dark, sampleDatabases: false, allowScheduling: true))
            {
                editor.Show();
                for (int i = 0; i < 10; i++) Application.DoEvents();
                Check(GetDpiForWindow(editor.Handle) == dpi, "Unexpected native DPI.");
                var viewport = Walk(editor).OfType<FillContentPanel>().Single();
                if (Screen.PrimaryScreen.WorkingArea.Height >= 720 * dpi / 96.0)
                    Check(!viewport.VerticalScroll.Visible, "Both backup cards must fit without scrolling at native DPI " + dpi +
                        ", work area " + Screen.PrimaryScreen.WorkingArea.Size + ", form " + editor.Size +
                        ", viewport " + viewport.ClientSize + ", content " + viewport.AutoScrollMinSize);
                Console.WriteLine("Normal backup scroll: " + viewport.VerticalScroll.Visible + ", dark=" + dark);
                var feedback = (Label)typeof(SqlBackupEditor).GetField("feedback", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(editor);
                feedback.Text = String.Join(" ", Enumerable.Repeat("Не удалось прочитать список баз. Проверь подключение к SQL Server.", 3));
                for (int i = 0; i < 10; i++) Application.DoEvents();
                var footer = Walk(editor).OfType<BrandButton>().Where(button => button.Text == "Создать сценарий" ||
                    button.Text == "Проверить настройки" || button.Text == "Закрыть").ToArray();
                var bounds = footer.Select(button => button.RectangleToScreen(button.ClientRectangle)).ToArray();
                var client = editor.RectangleToScreen(editor.ClientRectangle);
                using (var graphics = feedback.CreateGraphics())
                {
                    var desired = TextRenderer.MeasureText(graphics, feedback.Text, feedback.Font, new Size(feedback.Width, Int32.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    Check(desired.Height <= feedback.Height && client.Contains(feedback.RectangleToScreen(feedback.ClientRectangle)),
                        "The complete backup status must be visible at native DPI " + dpi);
                }
                Check(footer.Length == 3 && bounds.All(client.Contains) && footer.All(button => button.Height >= 39 * dpi / 96.0),
                    "The standard footer must be fully visible at native DPI " + dpi);
                viewport.AutoScrollPosition = new Point(0, viewport.VerticalScroll.Maximum);
                Application.DoEvents();
                Check(footer.Select(button => button.RectangleToScreen(button.ClientRectangle)).SequenceEqual(bounds),
                    "Scrolling the backup form must leave all footer buttons fixed.");
                using (var bitmap = new Bitmap(editor.Width, editor.Height))
                {
                    editor.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        (Environment.GetEnvironmentVariable("BARS_DPI_LABEL") ?? ("backup-native-" + dpi)) +
                            (dark ? "-backup-dark.png" : "-backup-light.png")));
                }
                editor.Close();
            }
            Console.WriteLine("PASS backup pinned feedback and footer at native DPI " + dpi + ", " + Screen.PrimaryScreen.Bounds.Size);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                if (args.Length == 2 && args[0] == "--native-backup") { NativeBackup(UInt32.Parse(args[1])); return 0; }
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
                    var database = choices["База данных"];
                    database.SelectedIndex = 1;
                    int databaseSelectionChanges = 0, busyFrames = 0;
                    database.SelectedIndexChanged += delegate { databaseSelectionChanges++; };
                    database.EnabledChanged += delegate { busyFrames++; };
                    review.EnabledChanged += delegate { busyFrames++; };
                    var refresh = typeof(SqlBackupEditor).GetMethod("ReadDatabases", BindingFlags.Instance | BindingFlags.NonPublic);
                    ((Task)refresh.Invoke(editor, null)).GetAwaiter().GetResult();
                    Check(database.Items.Count == 2 && database.SelectedIndex == 1 && databaseSelectionChanges == 0 && busyFrames == 0,
                        "Refreshing the same database list preserves the chosen database without a transient selection");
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
                        buttons.All(button => button.Height >= (int)Math.Round(ModuleNavigation.FooterButtonHeight * button.DeviceDpi / 96.0) - 2),
                        "Live footer has equal full-height buttons in the expected order");
                    var firstCard = Walk(editor).OfType<Card>().First();
                    int left = firstCard.PointToScreen(Point.Empty).X;
                    int right = firstCard.PointToScreen(new Point(firstCard.Width, 0)).X;
                    Check(buttons[0].PointToScreen(Point.Empty).X == left &&
                        buttons[2].PointToScreen(new Point(buttons[2].Width, 0)).X == right &&
                        buttons[1].Left - buttons[0].Right == buttons[2].Left - buttons[1].Right,
                        "Footer spans the card width with equal gaps: card=" + left + "/" + right +
                        "; buttons=" + String.Join(";",buttons.Select(button=>button.RectangleToScreen(button.ClientRectangle).ToString())) +
                        "; gaps=" + (buttons[1].Left-buttons[0].Right) + "/" + (buttons[2].Left-buttons[1].Right));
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
                    Check(Math.Abs(above - below) <= 3, "Session explanation is centered below the account field: " + above + "/" + below);
                    var client = editor.Controls[0];
                    using (var bitmap = new Bitmap(client.Width, client.Height))
                    {
                        client.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                            dark ? "full-footer-dark.png" : "full-footer-light.png"));
                    }
                    editor.ClientSize = new Size(800, 560);
                    var feedback = (Label)typeof(SqlBackupEditor).GetField("feedback", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(editor);
                    feedback.Text = String.Join(" ", Enumerable.Repeat("Не удалось прочитать список баз. Проверь подключение к SQL Server.", 3));
                    for (int pass = 0; pass < 6; pass++) Application.DoEvents();
                    using (var graphics = feedback.CreateGraphics())
                    {
                        var ink = TextRenderer.MeasureText(graphics, feedback.Text, feedback.Font, new Size(feedback.Width, Int32.MaxValue),
                            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        Check(ink.Height <= feedback.Height && editor.ClientRectangle.Contains(editor.RectangleToClient(
                            feedback.RectangleToScreen(feedback.ClientRectangle))) &&
                            feedback.PointToScreen(new Point(0, feedback.Height)).Y <= buttons[0].PointToScreen(Point.Empty).Y,
                            "The wrapped backup status fits outside the scroll area and above the footer");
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
                        Check(desired.Width <= label.Width && desired.Height <= label.Height, layout + ": " + label.Text + " is clipped: needs=" + desired + "; bounds=" + label.Bounds);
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
