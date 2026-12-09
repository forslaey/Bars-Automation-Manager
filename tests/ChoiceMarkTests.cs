using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class ChoiceMarkTests
    {
        private static int assertions;
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            assertions++;
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                foreach (bool dark in new[] { false, true })
                {
                    var palette = ThemePalette.Create(dark);
                    foreach (int dpi in new[] { 96, 120, 144, 192 })
                        CheckMarks(palette, dpi);
                    if (Environment.GetEnvironmentVariable("BARS_CAPTURE_CHOICE_PREVIEW") != "1") continue;
                    using (var form = new BundleDownloadForm())
                    {
                        form.SetTheme(dark, false);
                        Capture(form, "sections", dark);
                    }
                    using (var form = new BundleCloudDialog(true))
                    {
                        form.SetTheme(dark, false);
                        Capture(form, "cloud-check", dark);
                    }
                    using (var form = new BundleCloudDialog(false))
                    {
                        form.SetTheme(dark, false);
                        Capture(form, "cloud-download", dark);
                    }
                    using (var form = new LibraryManagerForm(true))
                    {
                        form.SetTheme(dark, false);
                        Capture(form, "library", dark);
                    }
                }
                Console.WriteLine("PASS: " + assertions + " choice glyph checks at 100/125/150/200% in both themes.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static void CheckMarks(ThemePalette palette, int dpi)
        {
            using (var bitmap = new Bitmap(252, 56, PixelFormat.Format32bppArgb))
            {
                bitmap.SetResolution(dpi, dpi);
                var uncheckedCell = new Rectangle(2, 4, 48, 48);
                var checkedCell = new Rectangle(52, 4, 48, 48);
                var radioCell = new Rectangle(102, 4, 48, 48);
                var disabledCell = new Rectangle(152, 4, 48, 48);
                var narrowCell = new Rectangle(206, 16, 11, 12);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(palette.RowSelection);
                    ChoiceMark.DrawCell(graphics, uncheckedCell, palette, false);
                    ChoiceMark.DrawCell(graphics, checkedCell, palette, true);
                    ChoiceMark.DrawCell(graphics, radioCell, palette, true, radio: true);
                    ChoiceMark.DrawCell(graphics, disabledCell, palette, true, enabled: false);
                    ChoiceMark.DrawCell(graphics, narrowCell, palette, true);
                }
                int size = (int)Math.Round(18 * dpi / 96F);
                int inset = (48 - size) / 2;
                int corner = (int)Math.Round(size * .12);
                int y = checkedCell.Top + inset + corner;
                Check(bitmap.GetPixel(checkedCell.Left + inset + corner, y).ToArgb() == palette.Accent.ToArgb(),
                    "Checkbox keeps a rounded square corner at " + dpi);
                Check(bitmap.GetPixel(radioCell.Left + inset + corner, y).ToArgb() != palette.Accent.ToArgb(),
                    "Radio button has a circular corner at " + dpi);
                Check(bitmap.GetPixel(uncheckedCell.Left + 24, 28).ToArgb() == palette.Surface.ToArgb(),
                    "Empty checkbox has no mark at " + dpi);
                Check(bitmap.GetPixel(radioCell.Left + 24, 28).ToArgb() == palette.AccentText.ToArgb(),
                    "Radio has a centered dot at " + dpi);
                Check(ContainsInk(bitmap, checkedCell, palette.AccentText), "Checkbox tick is visible at " + dpi);
                Check(ContainsInk(bitmap, disabledCell, palette.DisabledText), "Disabled checked state is visible at " + dpi);
                Check(bitmap.GetPixel(narrowCell.Left - 1, narrowCell.Top + 6).ToArgb() == palette.RowSelection.ToArgb()
                    && bitmap.GetPixel(narrowCell.Right, narrowCell.Top + 6).ToArgb() == palette.RowSelection.ToArgb(),
                    "A compact cell keeps the row highlight outside the glyph at " + dpi);
            }
        }

        private static bool ContainsInk(Bitmap bitmap, Rectangle cell, Color ink)
        {
            return Enumerable.Range(cell.Top, cell.Height).Any(y =>
                Enumerable.Range(cell.Left, cell.Width).Any(x => bitmap.GetPixel(x, y).ToArgb() == ink.ToArgb()));
        }

        private static void Capture(Form form, string name, bool dark)
        {
            form.Show();
            Application.DoEvents();
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "choices-" + name + (dark ? "-dark.png" : "-light.png")), ImageFormat.Png);
            }
        }
    }
}