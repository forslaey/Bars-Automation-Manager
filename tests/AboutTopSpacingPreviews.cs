using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class AboutTopSpacingPreviews
    {
        private static IEnumerable<Control> Walk(Control root)
        { foreach (Control child in root.Controls) { yield return child; foreach (var nested in Walk(child)) yield return nested; } }

        [STAThread] private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string output = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "previews");
                Directory.CreateDirectory(output);
                int checks = 0;
                for (int variant = 1; variant <= 3; variant++)
                {
                    int gap = 16 + variant * 8;
                    var shots = new List<Bitmap>();
                    try
                    {
                        foreach (bool dark in new[] { true, false })
                        using (var form = new AboutDialog(ThemePalette.Create(dark), null, technologyTopGap: gap))
                        using (var reference = new AboutDialog(ThemePalette.Create(dark), null))
                        {
                            form.ShowInTaskbar = reference.ShowInTaskbar = false;
                            form.Show(); reference.Show();
                            for (int tick = 0; tick < 15; tick++) Application.DoEvents();
                            var band = Walk(form).Single(control => control.Name == "AboutTechnologies");
                            var icons = band.Controls.OfType<PictureBox>().ToArray();
                            int max = icons.Max(icon => icon.Height);
                            int top = (int)Math.Round(gap * max / 52.0);
                            if (icons.Length != 5 || icons.Min(icon => icon.Top) != top ||
                                icons.Any(icon => !band.ClientRectangle.Contains(icon.Bounds)))
                                throw new Exception("Clipped or misplaced icon in variant " + variant);
                            checks += 6;
                            if (variant == 2)
                            {
                                var defaultBand = Walk(reference).Single(control => control.Name == "AboutTechnologies");
                                if (AboutDialog.TechnologyTopGap != 32 || band.Bounds != defaultBand.Bounds ||
                                    !icons.Select(icon => icon.Bounds).SequenceEqual(defaultBand.Controls.OfType<PictureBox>().Select(icon => icon.Bounds)))
                                    throw new Exception("The production About window differs from approved variant 2");
                                checks += 6;
                            }
                            var content = form.Controls.OfType<TableLayoutPanel>().Single();
                            var oldContent = reference.Controls.OfType<TableLayoutPanel>().Single();
                            for (int row = 1; row < content.RowCount; row++)
                                foreach (Control control in content.Controls.Cast<Control>().Where(control => content.GetRow(control) == row))
                                {
                                    int column = content.GetColumn(control);
                                    Control prior = oldContent.GetControlFromPosition(column, row);
                                    if (prior != null && control.Bounds != prior.Bounds) throw new Exception("Non-icon layout moved");
                                    checks++;
                                }
                            var shot = new Bitmap(form.Width, form.Height);
                            form.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
                            shot.Save(Path.Combine(output, "variant-" + variant + (dark ? "-dark.png" : "-light.png")));
                            shots.Add(shot);
                        }
                        using (var combined = new Bitmap(shots[0].Width + shots[1].Width + 24, shots.Max(shot => shot.Height) + 52))
                        using (var graphics = Graphics.FromImage(combined))
                        using (var font = new Font("Segoe UI", 13, FontStyle.Bold))
                        {
                            graphics.Clear(Color.FromArgb(37, 49, 45));
                            graphics.DrawString("Вариант " + variant + " · отступ " + gap + " · тёмная тема", font, Brushes.White, 12, 12);
                            graphics.DrawString("Светлая тема", font, Brushes.White, shots[0].Width + 24, 12);
                            graphics.DrawImageUnscaled(shots[0], 0, 52);
                            graphics.DrawImageUnscaled(shots[1], shots[0].Width + 24, 52);
                            combined.Save(Path.Combine(output, "variant-" + variant + "-both.png"));
                        }
                    }
                    finally { foreach (var shot in shots) shot.Dispose(); }
                }
                Console.WriteLine("PASS " + checks + " spacing/visibility/body-layout checks; three variants, both themes; " + output);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
