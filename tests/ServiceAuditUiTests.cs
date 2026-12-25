using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class ServiceAuditUiTests
    {
        private static IEnumerable<Control> Walk(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control descendant in Walk(child)) yield return descendant;
            }
        }

        private static void Check(bool passed, string message)
        {
            if (!passed) throw new Exception(message);
        }

        private static void TestRestartStages()
        {
            var stages = new List<bool>();
            ServiceManagement.RestartRunningService(stages.Add);
            Check(stages.SequenceEqual(new[] { false, true }), "Restart stops before starting");
            stages.Clear();
            try
            {
                ServiceManagement.RestartRunningService(start =>
                {
                    stages.Add(start);
                    throw new Win32Exception(1460);
                });
                throw new Exception("Stop failure must be surfaced");
            }
            catch (Win32Exception error)
            {
                Check(error.NativeErrorCode == (ServiceManagement.RestartStopFailure | 1460) &&
                    stages.SequenceEqual(new[] { false }), "No start after stop timeout");
            }
            try
            {
                ServiceManagement.RestartRunningService(start =>
                {
                    if (start) throw new Win32Exception(1067);
                });
                throw new Exception("Start failure must be surfaced");
            }
            catch (Win32Exception error)
            {
                Check(error.NativeErrorCode == (ServiceManagement.RestartStartFailure | 1067), "Start failure is recorded separately");
            }
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                TestRestartStages();
                using (var probe = new ServiceProbeForm("Bars.Mobile.CashDesk.Service", true))
                {
                    typeof(ServiceProbeForm).GetMethod("ShowCheckFailure", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(probe, new object[] { new NssmAccessDeniedException("Тестовый отказ Windows") });
                    string expected = ServiceProbeForm.IsAdministrator() ? "Проверить отклик" : "С правами администратора";
                    Check(Walk(probe).OfType<BrandButton>().Any(button => button.Text == expected),
                        "NSSM access denial offers explicit elevation only outside an administrator session");
                }
                foreach (bool dark in new[] { true, false })
                using (var form = new ServiceProbeForm("Bars.PaymentProcessing.Service", true))
                {
                    form.SetTheme(dark, false);
                    form.Show();
                    Application.DoEvents();
                    var controls = Walk(form).ToArray();
                    Check(!controls.OfType<ComboBox>().Any(), "Unexpected dropdown");

                    var buttons = controls.OfType<BrandButton>()
                        .Where(b => new[] { "Проверить отклик", "Открыть Swagger", "Журнал", "Назад" }.Contains(b.Text)).ToArray();
                    Check(buttons.Length == 4 && buttons.All(b => b.Parent == buttons[0].Parent) && buttons.Max(b => b.Width) - buttons.Min(b => b.Width) <= 1
                        && buttons.Select(b => b.Height).Distinct().Count() == 1, "Unequal actions");

                    Check(controls.OfType<TextBoxBase>().All(box => box is JournalTextBox && box.ReadOnly),
                        "The endpoint cannot be edited");
                    var address = controls.OfType<Label>().Single(label => label.AccessibleName == "Адрес службы");
                    Control card = controls.OfType<JournalTextBox>().Single().Parent;
                    while (card != null && !(card is Card)) card = card.Parent;
                    Check(card != null && address.Text == "Адрес службы не определён", "Missing endpoint is described");
                    Control summary = address;
                    while (summary != null && !(summary is Card)) summary = summary.Parent;
                    Check(summary != null, "Address is in the summary card");
                    Rectangle frameBounds = summary.RectangleToScreen(summary.ClientRectangle);
                    Rectangle cardBounds = card.RectangleToScreen(card.ClientRectangle);
                    Check(frameBounds.Left == cardBounds.Left && frameBounds.Right == cardBounds.Right,
                        "Summary aligns with the journal");
                    var heading = card.Controls.OfType<Label>().Single();
                    var journal = controls.OfType<JournalTextBox>().Single();
                    var headingBounds = heading.RectangleToScreen(heading.ClientRectangle);
                    var journalBounds = journal.RectangleToScreen(journal.ClientRectangle);
                    float dpi;
                    using (var graphics = form.CreateGraphics()) dpi = graphics.DpiY / 96F;
                    Check(headingBounds.Top - cardBounds.Top >= (int)(12 * dpi) &&
                        journalBounds.Top - headingBounds.Bottom >= (int)(7 * dpi),
                        "Journal heading and first entry have independent insets");

                    var toggle = controls.OfType<RefreshToggle>().Single();
                    Check(Math.Abs(toggle.PointToScreen(new Point(toggle.Width, 0)).X - cardBounds.Right) <= 1,
                        "Toggle aligns with the journal");
                    var checkButton = buttons.Single(b => b.Text == "Проверить отклик");
                    Check(checkButton.Enabled && !toggle.Enabled, "The address can be searched again without editing the field");
                    var ordered = buttons.OrderBy(b => b.Left).ToArray();
                    Check(ordered.Skip(1).Zip(ordered, (current, previous) => current.Left - previous.Right).Distinct().Count() == 1 &&
                        ordered[0].PointToScreen(Point.Empty).X == cardBounds.Left &&
                        ordered[3].PointToScreen(new Point(ordered[3].Width, 0)).X == cardBounds.Right,
                        "Footer fills the available width with uniform gaps");

                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var show = typeof(ServiceProbeForm).GetMethod("ShowResult", flags);
                    show.Invoke(form, new object[] { new ServiceProbeResult { Responded = true, Code = 503,
                        Message = "Сервер отвечает с ошибкой HTTP 503." }, 100L });
                    var palette = ThemePalette.Create(dark);
                    Check(controls.OfType<Label>().Any(label => label.Text == "HTTP 503") &&
                        controls.OfType<Label>().Any(label => label.Text == "Служба вернула ошибку" && label.ForeColor == palette.Warning),
                        "HTTP server errors still prove a response");
                    show.Invoke(form, new object[] { new ServiceProbeResult { Responded = true, Code = 405,
                        Message = "Метод GET не разрешён." }, 1L });
                    Check(controls.OfType<Label>().Any(label => label.Text == "HTTP 405") &&
                        controls.OfType<Label>().Any(label => label.Text == "Служба ответила, метод не разрешён" && label.ForeColor == palette.Warning),
                        "HTTP 405 is yellow");
                    show.Invoke(form, new object[] { new ServiceProbeResult { Message = "Нет ответа." }, 3000L });
                    Check(controls.OfType<Label>().Any(label => label.Text == "Служба не ответила" &&
                        label.ForeColor == TableRowStatus.Foreground(palette, RowStatusTone.Unavailable)), "Actual lack of response is red");
                    var noResponse = typeof(ServiceProbeForm).GetMethod("ShowNoResponse", flags);
                    var resetRestart = typeof(ServiceProbeForm).GetMethod("SetRestart", flags);
                    var restart = buttons.Single(b => b.Text == "Открыть Swagger");
                    int restartWidth = restart.Width;
                    noResponse.Invoke(form, new object[] { @"C:\Service\Bars.Mobile.CashDesk.Service.exe",
                        "http://localhost:8881/Info/Ping", false });
                    typeof(ServiceProbeForm).GetMethod("UpdateActions", flags).Invoke(form, null);
                    Application.DoEvents();
                    Check(restart.Enabled && restart.Text == "Перезапустить службу" && restart.Width == restartWidth,
                        "Restart occupies the Swagger slot without resizing");
                    Color fill, ink, border;
                    Color? gradient;
                    restart.ResolveColors(out fill, out ink, out border, out gradient);
                    Check(fill == Color.FromArgb(209, 30, 49) && ink == Color.White, "Restart uses the approved red");
                    Check(controls.OfType<Label>().Any(label => label.Text == "Служба запущена, но отклика нет!") &&
                        journal.Text.Contains("Порт 8881 из конфигурации") && journal.Text.Contains("Возможная причина:"),
                        "Closed port and SQL hint appear in the journal");
                    using (var critical = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(critical, new Rectangle(Point.Empty, critical.Size));
                        critical.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "service-restart-" + dark + ".png"));
                    }
                    journal.Clear();
                    noResponse.Invoke(form, new object[] { @"C:\Service\DK.License.Service.Host.exe", null, false });
                    Check(!journal.Text.Contains("SQL Server"), "The SQL hint is not shown for the license service");
                    resetRestart.Invoke(form, new object[] { null });
                    typeof(ServiceProbeForm).GetMethod("UpdateActions", flags).Invoke(form, null);
                    Check(restart.Text == "Открыть Swagger" && !restart.Enabled && !restart.FillOverride.HasValue,
                        "Swagger appearance is restored");
                    address.Text = "http://localhost:18443/";
                    toggle.Enabled = true;
                    show.Invoke(form, new object[] { new ServiceProbeResult { Responded = true, Code = 200,
                        Message = "Получен ответ HTTP 200." }, 28L });
                    Check(controls.OfType<Label>().Any(label => label.Text == "Служба отвечает" && label.ForeColor == ThemePalette.Create(dark).Good)
                        && controls.OfType<Label>().Any(label => label.Text == "28 мс"), "Successful response, color and time");
                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "service-probe-" + dark + ".png"));
                    }
                    foreach (float factor in new[] { 1F, 1.20F, 1.25F, 4F / 3F })
                    {
                        if (factor != 1F) form.Scale(new SizeF(factor, factor));
                        Application.DoEvents();
                        Rectangle currentFrame = summary.RectangleToScreen(summary.ClientRectangle);
                        Check(buttons.Max(b => b.Width) - buttons.Min(b => b.Width) <= 1 &&
                            ordered[1].Left - ordered[0].Right == ordered[2].Left - ordered[1].Right,
                            "Footer remains uniform after scaling");
                        foreach (var value in controls.OfType<Label>().Where(label =>
                            new[] { "Адрес службы", "Код ответа", "Время ответа" }.Contains(label.AccessibleName)))
                        {
                            Rectangle metric = value.RectangleToScreen(value.ClientRectangle);
                            var caption = value.Parent.Controls.OfType<Label>().Single(label => label != value);
                            Check(caption.Text == value.AccessibleName + ":" && value.Padding.Top >= (int)(12 * dpi),
                                "Diagnostic label must end with a colon and leave a gap before its value");
                            Check(currentFrame.Contains(metric) && value.Height - value.Padding.Vertical >= value.Font.Height &&
                                TextRenderer.MeasureText(value.Text, value.Font).Width <= value.Width,
                                "Metric value clips after scaling: " + value.Text + " " + metric + ", card " + currentFrame);
                        }
                    }
                }
                Console.WriteLine("PASS: restart stages, closed port and SQL hint, response states and equal buttons in both themes.");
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
