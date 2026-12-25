using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class StartupModeUiTests
    {
        private static System.Collections.Generic.IEnumerable<Control> Descendants(Control root){foreach(Control child in root.Controls){yield return child;foreach(var nested in Descendants(child))yield return nested;}}
        private static int count;
        private static void Check(bool ok,string text){if(!ok)throw new Exception(text);count++;}
        private static Bitmap Capture(Control control){var bitmap=new Bitmap(control.Width,control.Height);control.DrawToBitmap(bitmap,control.ClientRectangle);return bitmap;}
        private static bool Same(Bitmap a,Bitmap b){if(a.Size!=b.Size)return false;for(int y=0;y<a.Height;y++)for(int x=0;x<a.Width;x++)if(a.GetPixel(x,y)!=b.GetPixel(x,y))return false;return true;}
        [STAThread]public static int Main()
        {
            try
            {
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                foreach(bool dark in new[]{false,true})foreach(float scale in new[]{1F,1.25F,1.5F,2F,2.5F})using(var form=new MainForm(null,true))
                {
                    form.SetTheme(dark,false);form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-22000,-22000);form.ShowInTaskbar=false;form.Show();Application.DoEvents();
                    var combo=(BrandComboBox)typeof(MainForm).GetField("startupCombo",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
                    combo.SelectedIndex=2;combo.Enabled=true;if(scale!=1F)form.Scale(new SizeF(scale,scale));Application.DoEvents();
                    Check(!combo.HoverHighlight,"Startup-mode hover effects disabled only on its own control");
                    foreach (int width in new[] { 1024, 840, 1080, 1440 })
                    {
                        form.ClientSize = new Size((int)Math.Round(width * scale), (int)Math.Round(700 * scale));
                        for (int pass = 0; pass < 4; pass++) Application.DoEvents();
                        CheckUpperCaptions(form);
                        CheckManagementWidth(combo);
                    }
                    Check(combo.Parent.ClientRectangle.Contains(combo.Bounds),"Taller field stays inside its row");
                    Check(Math.Abs(combo.Top-(combo.Parent.ClientSize.Height-combo.Bottom))<=1,"Height grows evenly around vertical center");
                    Check(combo.ItemHeight>=combo.Font.Height+8,"More space above and below mode text");
                    Check(combo.DropDownWidth>=combo.Width,"Popup retains full choice width");
                    var bounds=combo.Bounds;
                    using(var before=Capture(combo))
                    {
                        typeof(BrandComboBox).GetMethod("OnMouseEnter",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(combo,new object[]{EventArgs.Empty});Application.DoEvents();
                        using(var hovered=Capture(combo))Check(Same(before,hovered),"Hover does not change final rendering");
                        typeof(BrandComboBox).GetMethod("OnMouseLeave",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(combo,new object[]{EventArgs.Empty});Application.DoEvents();
                        using(var after=Capture(combo))Check(Same(before,after),"Leaving field does not change final rendering");
                    }
                    Check(combo.Bounds==bounds,"Hover/leave cannot move or resize field");
                    if(scale==1F){string output=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"previews");Directory.CreateDirectory(output);using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));bitmap.Save(Path.Combine(output,"services-mode-"+(dark?"dark":"light")+".png"));}}
                    form.Close();
                }
                Console.WriteLine("PASS: "+count+" service header/startup geometry and hover assertions; both themes, simulated 100–250%. No service operation.");return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }

        private static void CheckUpperCaptions(MainForm form)
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var hint = (Label)typeof(MainForm).GetField("fileTitle", flags).GetValue(form);
            var heading = Descendants(form).OfType<Label>().Single(label => label.Text == "Менеджер служб");
            var input = (Button)typeof(MainForm).GetField("chooseButton", flags).GetValue(form);
            var install = (Button)typeof(MainForm).GetField("installButton", flags).GetValue(form);
            using (var graphics = form.CreateGraphics())
            {
                foreach (var label in new[] { heading, hint })
                {
                    int height = TextRenderer.MeasureText(graphics, label.Text, label.Font, Size.Empty,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height;
                    Check(label.Height >= height && label.Parent.ClientRectangle.Contains(label.Bounds),
                        label.Text + " fits completely in the file card");
                }
                Check(heading.PointToScreen(new Point(0, heading.Height)).Y <= hint.PointToScreen(Point.Empty).Y && hint.PointToScreen(new Point(0, hint.Height)).Y <= input.PointToScreen(Point.Empty).Y, "File-card labels and path controls do not overlap");
                foreach (var button in install.Parent.Controls.OfType<Button>().Concat(new[] { input }))
                {
                    int height = TextRenderer.MeasureText(graphics, button.Text, button.Font,
                        new Size(button.Width - 16, Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                    Check(button.Height >= height + 6 && button.Parent.ClientRectangle.Contains(button.Bounds),
                        button.Text + " fits its painted area at " + form.ClientSize);
                }
            }
        }

        private static void CheckManagementWidth(ComboBox combo)
        {
            var table = (TableLayoutPanel)combo.Parent.Parent;
            var controls = Enumerable.Range(0, 4).Select(i => table.GetControlFromPosition(i, 1))
                .Concat(new Control[] { combo }).ToArray();
            int width = table.ClientSize.Width;
            int[] columns = table.GetColumnWidths();
            Check(columns.Length == 5 && columns.Sum() == width, "Five columns fill the working width");
            Check(Math.Abs(columns[0] - width * .16) <= 1 && Math.Abs(columns[1] - width * .16) <= 1 &&
                Math.Abs(columns[2] - width * .16) <= 1, "Action widths remain proportional");
            Check(combo.Width == combo.Parent.ClientSize.Width && combo.Parent.Right == width, "Startup field fills the last column to the right edge");
            int[] gaps = Enumerable.Range(1, controls.Length - 1).Select(i =>
                controls[i].PointToScreen(Point.Empty).X - controls[i - 1].PointToScreen(Point.Empty).X - controls[i - 1].Width).ToArray();
            Check(gaps.Min() >= 0 && gaps.Max() - gaps.Min() <= 1, "Gaps stay even at every width");
            Check(controls.Take(4).All(c => TextRenderer.MeasureText(c.Text, c.Font, new Size(Math.Max(1,c.Width-16),Int32.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPadding).Height <= c.Height-6), "Action captions fit at every width");
        }
    }
}
