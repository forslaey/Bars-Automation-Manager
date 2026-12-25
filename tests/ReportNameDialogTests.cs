using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
namespace ServiceTool
{
    internal static class ReportNameDialogTests
    {
        [STAThread] private static int Main()
        {
            Application.EnableVisualStyles();
            foreach (bool dark in new[] { true, false })
            using (var form = new ReportNameDialog(ThemePalette.Create(dark)))
            {
                form.Show(); Application.DoEvents();
                var input = Find<BrandTextBox>(form);
                var okay = (BrandButton)form.AcceptButton;
                Check(!okay.Enabled, "Empty name");
                input.Text = "   "; Check(!okay.Enabled, "Whitespace name");
                input.Text = "Объект/касса"; Check(!okay.Enabled, "Invalid filename character");
                input.Text = "  Когалым Арена  ";
                Check(okay.Enabled && form.FileName == "Когалым Арена.txt", "Trim and exact user filename");
                Check(!form.MaximizeBox && form.FormBorderStyle == FormBorderStyle.FixedDialog, "Fixed dialog");
                using (var image = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
                    image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "report-name-" + dark + ".png"));
                }
                okay.PerformClick(); Check(form.DialogResult == DialogResult.OK, "Confirm name");
            }
            Console.WriteLine("PASS report naming, validation, confirmation and both themes"); return 0;
        }
        private static BrandButton FindInstaller(Control root)
        {
            var button = root as BrandButton;
            if (button != null && button.Text == "Установка программ") return button;
            foreach (Control child in root.Controls) { var found = FindInstaller(child); if (found != null) return found; }
            return null;
        }
        private static T Find<T>(Control root) where T : Control
        {
            if (root is T) return (T)root;
            foreach (Control child in root.Controls) { var found = Find<T>(child); if (found != null) return found; }
            return null;
        }
        private static void Check(bool success, string scenario) { if (!success) throw new Exception(scenario); }
    }
}
