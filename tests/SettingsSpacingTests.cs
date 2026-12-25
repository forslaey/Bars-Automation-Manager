using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class SettingsSpacingTests
    {
        private static IEnumerable<Control> Walk(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var nested in Walk(child)) yield return nested;
            }
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                foreach (bool dark in new[] { true, false })
                using (var form = new InitialSystemSettingsForm(true))
                {
                    form.SetTheme(dark, false);
                    form.Show();
                    for (int i = 0; i < 15; i++) Application.DoEvents();

                    var grid = Walk(form).OfType<ServiceGrid>().Single();
                    var refresh = Walk(form).OfType<BrandButton>().Single(button => button.Text == "Проверить всё");
                    Control actions = refresh.Parent;
                    var progress = Walk(form).OfType<DownloadProgressView>().Single();
                    var firstRow = actions.Controls.OfType<BrandButton>().OrderBy(button => button.Left);
                    if (!firstRow.Select(button => button.Text).SequenceEqual(new[] { "Применить", "Откатить", "Применить всё", "Откатить всё", "Проверить всё", "Отменить действие" }))
                        throw new Exception("Unexpected action buttons");
                    if (grid.Columns[2].DefaultCellStyle.WrapMode != DataGridViewTriState.True)
                        throw new Exception("Status wrap disabled");

                    // The grid itself is shortened to show whole rows. Compare the gaps around the action panel.
                    Control panel = actions.Parent.Parent;
                    int before = panel.PointToScreen(Point.Empty).Y -
                        grid.Parent.PointToScreen(new Point(0, grid.Parent.Height)).Y;
                    int after = progress.PointToScreen(Point.Empty).Y -
                        panel.PointToScreen(new Point(0, panel.Height)).Y;
                    if (before <= 0 || Math.Abs(before - after) > 1)
                        throw new Exception("Unequal action panel gaps: " + before + ", " + after);

                    using (var image = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                        image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings-" + dark + ".png"));
                    }
                }
                Console.WriteLine("PASS: fixed action captions, status wrapping and panel gaps in both themes.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}