using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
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

        [STAThread]
        private static int Main()
        {
            try
            {
                foreach (bool dark in new[] { true, false })
                using (var form = new ServiceProbeForm("Audit preview", true))
                {
                    form.SetTheme(dark, false);
                    form.Show();
                    Application.DoEvents();
                    var controls = Walk(form).ToArray();
                    Check(!controls.OfType<ComboBox>().Any(), "Unexpected dropdown");

                    var buttons = controls.OfType<BrandButton>()
                        .Where(b => new[] { "Проверить отклик", "Открыть Swagger", "Назад" }.Contains(b.Text)).ToArray();
                    Check(buttons.Length == 3 && buttons.Max(b => b.Width) - buttons.Min(b => b.Width) <= 1
                        && buttons.Select(b => b.Height).Distinct().Count() == 1, "Unequal actions");

                    var address = controls.OfType<BrandTextBox>().Single();
                    var field = address.Parent as PathFieldFrame;
                    Control card = controls.OfType<JournalTextBox>().Single().Parent;
                    while (card != null && !(card is Card)) card = card.Parent;
                    Check(field != null && card != null, "Expected address frame and journal card");
                    Rectangle frameBounds = field.RectangleToScreen(field.ClientRectangle);
                    Rectangle cardBounds = card.RectangleToScreen(card.ClientRectangle);
                    Check(Math.Abs(frameBounds.Left - (cardBounds.Left + 1)) <= 1
                        && Math.Abs(frameBounds.Right - (cardBounds.Right - 1)) <= 1,
                        "Address border does not align with the journal: " + frameBounds + " / " + cardBounds);
                    Check(!address.ReadOnly && address.CanSelect && address.TabStop && field.ClientRectangle.Contains(address.Bounds)
                        && address.Left > 0 && Math.Abs(address.Left - (field.ClientSize.Width - address.Right)) <= 1,
                        "Editable address inside its border: editor=" + address.Bounds + ", frame=" + field.ClientSize
                            + ", selectable=" + address.CanSelect + ", read-only=" + address.ReadOnly);

                    var toggle = controls.OfType<RefreshToggle>().Single();
                    Check(Math.Abs(toggle.PointToScreen(new Point(toggle.Width, 0)).X - (cardBounds.Right - 1)) <= 1,
                        "Toggle right edge");
                    var checkButton = buttons.Single(b => b.Text == "Проверить отклик");
                    address.SelectAll();
                    address.SelectedText = "tcp://127.0.0.1:36513/";
                    Check(address.Text == "tcp://127.0.0.1:36513/" && checkButton.Enabled, "Manual address must enable check");
                    address.Clear();
                    Check(!checkButton.Enabled, "Empty address must disable check");

                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "service-probe-" + dark + ".png"));
                    }
                }
                Console.WriteLine("PASS: service actions, framed address, editing and alignment in both themes. Preview only.");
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
