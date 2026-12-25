using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class LauncherFooterVisualTests
    {
        private static IEnumerable<Control> Walk(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var descendant in Walk(child)) yield return descendant;
            }
        }

        private static Rectangle ScreenBounds(Control control)
        {
            return control.RectangleToScreen(control.ClientRectangle);
        }

        private static Bitmap RenderTitle(LauncherTitleButton title)
        {
            var image = new Bitmap(title.Width, title.Height);
            using (var graphics = Graphics.FromImage(image)) graphics.Clear(Color.Black);
            title.DrawToBitmap(image, title.ClientRectangle);
            return image;
        }

        private static void VerifyTitleComparison(Bitmap idle, Bitmap hover, int background, string scenario)
        {
            foreach (var image in new[] { idle, hover })
            {
                foreach (int y in new[] { 0, 1, image.Height - 2, image.Height - 1 })
                for (int x = 0; x < image.Width; x++)
                    if (image.GetPixel(x, y).ToArgb() != background)
                        throw new Exception("Title has a painted background or outline " + scenario);

                foreach (int x in new[] { 0, 1, image.Width - 2, image.Width - 1 })
                for (int y = 0; y < image.Height; y++)
                    if (image.GetPixel(x, y).ToArgb() != background)
                        throw new Exception("Title corners do not match the launcher background " + scenario);
            }

            int glyphPixels = 0;
            int highlightedPixels = 0;
            for (int y = idle.Height / 4; y < idle.Height * 3 / 4; y += 2)
            for (int x = idle.Width / 8; x < idle.Width * 7 / 8; x += 2)
            {
                Color before = idle.GetPixel(x, y);
                if (before.ToArgb() == background) continue;

                glyphPixels++;
                Color after = hover.GetPixel(x, y);
                int change = Math.Abs(before.R - after.R) + Math.Abs(before.G - after.G) + Math.Abs(before.B - after.B);
                if (after.ToArgb() != background && change >= 48) highlightedPixels++;
            }

            if (glyphPixels == 0 || highlightedPixels * 2 < glyphPixels)
                throw new Exception("Hover must noticeably change the title ink " + scenario +
                    " (" + highlightedPixels + " of " + glyphPixels + " sampled glyph pixels)");
        }

        private static void SavePreview(Form form, string name)
        {
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name));
            }
        }

        private static void VerifyTitlePaint(Form form, LauncherTitleButton title, Control otherControl,
            string scenario, string hoverPreview)
        {
            const BindingFlags handler = BindingFlags.Instance | BindingFlags.NonPublic;
            var enter = typeof(LauncherTitleButton).GetMethod("OnMouseEnter", handler);
            var leave = typeof(LauncherTitleButton).GetMethod("OnMouseLeave", handler);
            var mouseEvent = new object[] { EventArgs.Empty };
            int background = title.Parent.BackColor.ToArgb();
            Control previous = form.ActiveControl;

            try
            {
                foreach (bool focused in new[] { false, true })
                {
                    if (!(focused ? title : otherControl).Focus() || title.Focused != focused)
                        throw new Exception("Could not set title focus state " + scenario + " focus " + focused);
                    leave.Invoke(title, mouseEvent);

                    using (var idle = RenderTitle(title))
                    {
                        enter.Invoke(title, mouseEvent);
                        using (var hover = RenderTitle(title))
                            VerifyTitleComparison(idle, hover, background, scenario + " focus " + focused);

                        if (!focused && hoverPreview != null) SavePreview(form, hoverPreview);
                    }
                }
            }
            finally
            {
                leave.Invoke(title, mouseEvent);
                form.ActiveControl = previous;
            }
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                int cases = 0;
                foreach (bool dark in new[] { true, false })
                foreach (float scale in new[] { 1F, 1.25F, 1.5F, 2F })
                using (var form = new ManagerHub())
                {
                    form.SetTheme(dark, false);
                    form.Show();
                    if (scale != 1F) form.Scale(new SizeF(scale, scale));
                    form.MinimumSize = Size.Empty;
                    var controls = Walk(form).ToArray();
                    var about = controls.OfType<LauncherTitleButton>().Single();
                    var logo = controls.OfType<SnowBanner>().Single();
                    var footer = new[] { "Инструкция", "Сведения о системе", "Скачать комплект", "Закрыть программу" }
                        .Select(text => controls.OfType<BrandButton>().Single(button => button.Text == text)).ToArray();
                    var cards = controls.OfType<Card>().ToArray();
                    foreach (var size in new[] { new Size(870, 740), new Size(1024, 620),
                        new Size(1120, 770), new Size(1260, 860) })
                    {
                        form.ClientSize = new Size((int)(size.Width * scale), (int)(size.Height * scale));
                        for (int i = 0; i < 15; i++) Application.DoEvents();
                        string test = size + " scale " + scale + " dark " + dark;
                        var columns = cards.Select(ScreenBounds).GroupBy(card => card.Left)
                            .OrderBy(column => column.Key).Select(column => column.First()).ToArray();
                        if (columns.Length != 3) throw new Exception("Card columns " + test);

                        var title = ScreenBounds(about);
                        var logoBounds = ScreenBounds(logo);
                        var header = ScreenBounds(logo.Parent);
                        if (!logo.Visible || logo.Image == null || logoBounds.Height < 24 ||
                            Math.Abs(logoBounds.Left + logoBounds.Right - header.Left - header.Right) > 3)
                            throw new Exception("Centered logo remains visible " + test + " banner " + logoBounds +
                                " header " + header + " visible " + logo.Visible);
                        if (about.Text != "ИНСТРУМЕНТЫ АВТОМАТИЗАЦИИ" || about.AccessibleName != "О программе" ||
                            !about.TabStop || about.Font.Underline ||
                            controls.OfType<Button>().Any(button => button.Text == "ⓘ") ||
                            Math.Abs(title.Left + title.Right - logoBounds.Left - logoBounds.Right) > 3 ||
                            title.Top < logoBounds.Bottom || title.Bottom >= cards.Min(card => ScreenBounds(card).Top))
                            throw new Exception("Clickable title below central logo " + test + " " + title);
                        bool takePreview = scale == 1F && size.Width == 1120;
                        VerifyTitlePaint(form, about, footer[0], test,
                            takePreview ? "launcher-hover-" + dark + ".png" : null);
                        if (footer.Concat(cards.SelectMany(card => Walk(card).OfType<BrandButton>()))
                            .Any(button => !button.Primary || !button.LauncherAccent))
                            throw new Exception("Launcher footer uses the card button style " + test);
                        var footerBounds = footer.Select(ScreenBounds).ToArray();
                        var rows = footerBounds.GroupBy(b=>b.Top).OrderBy(g=>g.Key).ToArray();
                        if(footerBounds.Any(b=>b.Height!=footerBounds[0].Height || b.Width<=0))
                            throw new Exception("Footer action size " + test);
                        foreach(var group in rows)
                        {
                            var row=group.OrderBy(b=>b.Left).ToArray();
                            if (row.Min(b=>b.Left)<columns.First().Left-1 || row.Max(b=>b.Right)>columns.Last().Right+1 ||
                                row.Max(b=>b.Width)-row.Min(b=>b.Width)>1)
                                throw new Exception("Footer row width " + test);
                            var gaps=row.Zip(row.Skip(1),(a,b)=>b.Left-a.Right).ToArray();
                            if(gaps.Length>0 && (gaps.Min()<=0 || gaps.Max()-gaps.Min()>1))
                                throw new Exception("Unequal footer gaps " + test);
                        }
                        if (rows.Zip(rows.Skip(1),(a,b)=>b.Key-a.Max(x=>x.Bottom)).Any(gap=>gap<=0))
                            throw new Exception("Overlapping footer rows " + test);
                        foreach (var button in footer.Concat<Button>(new[] { about }))
                        for (Control parent = button.Parent; parent != null; parent = parent.Parent)
                            if (!ScreenBounds(parent).Contains(ScreenBounds(button)))
                                throw new Exception("Button clipped by " + parent.GetType().Name + " " + test + " " + button.Text);

                        cases++;
                        if (takePreview) SavePreview(form, "launcher-aligned-" + dark + ".png");
                    }
                }
                Console.WriteLine("PASS: " + cases + " launcher layouts with title hover before and after focus, centered logo, and aligned footers in both themes.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
