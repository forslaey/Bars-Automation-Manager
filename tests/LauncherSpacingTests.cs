using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class LauncherSpacingTests
    {
        private static TableLayoutPanel FindCardGrid(Control parent)
        {
            var table = parent as TableLayoutPanel;
            if (table != null && table.Controls.OfType<Card>().Any()) return table;
            foreach (Control child in parent.Controls)
            {
                var match = FindCardGrid(child);
                if (match != null) return match;
            }
            return null;
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                int checks = 0;
                foreach (bool dark in new[] { false, true })
                foreach (float scale in new[] { 1F, 1.25F, 1.5F, 2F })
                using (var form = new ManagerHub())
                {
                    form.SetTheme(dark, false);
                    form.Show();
                    if (scale != 1F) form.Scale(new SizeF(scale, scale));
                    for (int i = 0; i < 8; i++) Application.DoEvents();

                    var grid = FindCardGrid(form);
                    var cards = grid == null ? new Card[0] : grid.Controls.OfType<Card>().ToArray();
                    if (cards.Length != 9) throw new Exception("Expected nine module cards.");
                    for (int i = 0; i < cards.Length; i++)
                    {
                        if (!grid.ClientRectangle.Contains(cards[i].Bounds) || cards[i].Width <= 0 || cards[i].Height <= 0)
                            throw new Exception("Module card exceeds its grid at " + scale + ".");
                        if (cards.Skip(i + 1).Any(card => card.Bounds.IntersectsWith(cards[i].Bounds)))
                            throw new Exception("Module cards overlap at " + scale + ".");
                        checks++;
                    }

                    using (var image = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                        image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher-" + dark + "-" + scale + ".png"));
                    }
                    form.Close();
                }
                Console.WriteLine("PASS: " + checks + " launcher card bounds checks, both themes and scales 100–200%.");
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
