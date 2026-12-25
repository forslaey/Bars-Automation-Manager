using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class FooterUniformityTests
    {
        private static IEnumerable<Control> Walk(Control root)
        { foreach (Control child in root.Controls) { yield return child; foreach (var nested in Walk(child)) yield return nested; } }
        private static void Pump() { for (int i = 0; i < 12; i++) Application.DoEvents(); }
        private static int MainFailureCount;
        [STAThread] private static int Main()
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                var csv = new StringBuilder("module,dark,dpi_scale,width,height,button,actual_height,expected_height,clipped\r\n");
                int checks = 0;
                foreach (float dpi in new[] {1F,1.25F,1.5F,1.75F,2F,2.25F,2.5F})
                foreach (int logicalWidth in new[] {320,480,640,800,1024,1366,1920})
                for(int count=1;count<=8;count++)
                {
                    int width=(int)Math.Round(logicalWidth*dpi), gap=ModuleNavigation.ScaleGap(dpi);
                    var rows=ModuleNavigation.FooterRows(width,count,Math.Min(2,count),dpi);
                    if(rows.Sum()!=count || rows.Any(value=>value<1 || value*(int)Math.Round(ModuleNavigation.FooterButtonWidth*dpi)+(value-1)*gap>width))
                        throw new Exception("DPI reflow loses an action or reduces its minimum width.");
                    checks++;
                }
                foreach (bool dark in new[] { true, false })
                foreach (int kind in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 })
                {
                    Form form = kind == 10 ? (Form)new MainForm(null,true) : kind == 0 ? (Form)new LibraryManagerForm(true) :
                        kind == 1 ? new ApplicationLogsForm() : kind == 2 ? new SoftwareManagerForm(true) :
                        kind == 3 ? new ToolsDeploymentForm(true) : kind == 4 ? new WindowsFeaturesForm(true, true) :
                        kind == 5 ? new InitialSystemSettingsForm(true) : kind == 6 ? new BundleDownloadForm() :
                        kind == 7 ? new UserGuideForm() : kind == 8 ? (ManagerModuleForm)new SystemInformationForm(9) :
                        kind == 11 ? (Form)new SoftwareManagerForm(true, _ => null, true) : new ManagerHub();
                    using (form)
                    {
                        if (kind == 1) typeof(ApplicationLogsForm).GetField("searchRoot", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, AppDomain.CurrentDomain.BaseDirectory);
                        var module=form as ManagerModuleForm;
                        if(module!=null)module.SetTheme(dark,false);else ((MainForm)form).SetTheme(dark,false);
                        form.Show(); Pump();
                        float native; using (var graphics = form.CreateGraphics()) native = graphics.DpiX / 96F;
                        Control surface = form.Controls.Cast<Control>().First(control => control.Dock == DockStyle.Fill);
                        surface.Dock = DockStyle.None; surface.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                        surface.Location = Point.Empty;
                        form.MinimumSize = Size.Empty;
                        foreach (Size size in new[] { new Size(1280, 960), new Size(1024, 620), new Size(800, 600), new Size(600, 900) })
                        {
                            form.ClientSize = size; surface.Size = size; form.PerformLayout(); surface.PerformLayout(); Pump();
                            var buttons = Walk(form).Where(control => control.GetType().Name == "FooterPanel").SelectMany(footer => footer.Controls.OfType<Button>()).ToArray();
                            if (kind == 11)
                            {
                                if (buttons.Length != 7) throw new Exception("Service installer buttons must use the standard layout.");
                                int minWidth = (int)Math.Round(ModuleNavigation.FooterButtonWidth * native);
                                if (buttons.Any(button => button.Width < minWidth))
                                    throw new Exception("Service installer buttons became narrower at " + size);
                            }
                            if (kind == 8)
                            {
                                var speed = Walk(form).OfType<BrandButton>().Single(button => button.Text == "Проверить внешку");
                                if (speed.Height != (int)Math.Round(38 * native))
                                    throw new Exception("Speed button must scale with the native DPI at " + size);
                                var cards = Walk(form).OfType<Card>().ToArray();
                                var cardEdges = cards.Select(card => card.RectangleToScreen(card.ClientRectangle)).ToArray();
                                var buttonEdges = buttons.Select(button => button.RectangleToScreen(button.ClientRectangle)).ToArray();
                                if (cardEdges.Length != 6 || cardEdges.Max(card => card.Width) - cardEdges.Min(card => card.Width) > 2 ||
                                    cardEdges.GroupBy(card => card.Top).Any(row => row.Zip(row.Skip(1),
                                        (left, right) => right.Left - left.Right).Any(gap => gap != ModuleNavigation.ScaleGap(native))) ||
                                    cardEdges.Min(card => card.Left) != buttonEdges.Min(button => button.Left) ||
                                    Math.Abs(cardEdges.Max(card => card.Right) - buttonEdges.Max(button => button.Right)) > 2 ||
                                    (cardEdges.Take(3).All(card => card.Top == cardEdges[0].Top) &&
                                     buttonEdges.All(button => button.Top == buttonEdges[0].Top) &&
                                     Enumerable.Range(0, 3).Any(i => Math.Abs(cardEdges[i].Left - buttonEdges[i].Left) > 2 ||
                                         Math.Abs(cardEdges[i].Right - buttonEdges[i].Right) > 2)))
                                    throw new Exception("System information cards do not match the footer at " + size +
                                        ": cards=" + String.Join("/", cardEdges) + "; buttons=" + String.Join("/", buttonEdges));
                            }
                            if(kind==9) buttons=Walk(form).OfType<BrandButton>().Where(button=>button.Text=="Инструкция" || button.Text=="Сведения о системе" || button.Text=="Скачать комплект" || button.Text=="Закрыть программу").Cast<Button>().ToArray();
                            foreach (var button in buttons)
                            {
                                bool libraryToolbar = kind == 0 && button.Parent.Controls.OfType<Button>()
                                    .Any(action => action.Text == "Сканировать систему");
                                int expected = (int)Math.Round((libraryToolbar ? 52 : ModuleNavigation.FooterButtonHeight) * native);
                                Rectangle visible = button.RectangleToScreen(button.ClientRectangle);
                                for (Control parent = button.Parent; parent != null && !(parent is FillContentPanel); parent = parent.Parent)
                                    visible.Intersect(parent.RectangleToScreen(parent.ClientRectangle));
                                bool clipped = visible.Width != button.ClientSize.Width || visible.Height != button.ClientSize.Height;
                                csv.AppendLine(String.Join(",", form.GetType().Name, dark, native.ToString(System.Globalization.CultureInfo.InvariantCulture), size.Width, size.Height, button.Text.Replace(',', ' '), button.Height, expected, clipped));
                                if (button.Height != expected || clipped)
                                {
                                    MainFailureCount++;
                                        Console.WriteLine(form.GetType().Name + " " + size + " " + button.Text + " height=" + button.Height + "/" + expected);
                                        for(Control parent=button;parent!=null;parent=parent.Parent) {
                                            var table=parent as TableLayoutPanel;
                                            Console.WriteLine("  " + parent.GetType().Name + " " + parent.Bounds + " minimum=" + parent.MinimumSize + (table==null?"":" rows="+String.Join("/",table.RowStyles.Cast<RowStyle>().Select(row=>row.SizeType+":"+row.Height))));
                                        }
                                }
                                checks++;
                            }
                            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "footer-metrics.csv"), csv.ToString(), new UTF8Encoding(true));
                            if ((kind == 0 || kind == 1 || kind == 8 || kind == 11) && (size.Width == 1280 || size.Width == 1024))
                                using (var bitmap = new Bitmap(surface.Width, surface.Height))
                                { surface.DrawToBitmap(bitmap, new Rectangle(Point.Empty,bitmap.Size)); bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, form.GetType().Name + "-" + (dark?"dark":"light") + "-" + size.Width + ".png")); }
                        }
                    }
                }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "footer-metrics.csv"), csv.ToString(), new UTF8Encoding(true));
                Console.WriteLine("FOOTERS checks=" + checks + "; violations=" + MainFailureCount);
                if (MainFailureCount != 0) throw new Exception("Footer dimensions/clipping: " + MainFailureCount + "; see footer-metrics.csv");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
