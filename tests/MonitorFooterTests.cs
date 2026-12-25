using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
namespace ServiceTool
{
    internal static class MonitorFooterTests
    {
        private static System.Collections.Generic.IEnumerable<Control> Walk(Control parent)
        { foreach(Control child in parent.Controls) { yield return child; foreach(var nested in Walk(child))yield return nested; } }
        [STAThread] private static int Main()
        {
            try
            {
                Application.EnableVisualStyles(); int checks=0;
                foreach(bool dark in new[]{true,false}) using(var form=new MonitorWindow(dark,preview:true))
                {
                    form.Show(); Application.DoEvents(); form.MinimumSize=Size.Empty;
                    foreach(var size in new[]{new Size(1280,720),new Size(1024,620),new Size(800,600),new Size(600,900)})
                    {
                        form.ClientSize=size;
                        for(int i=0;i<20;i++)Application.DoEvents();
                        float scale;using(var graphics=form.CreateGraphics())scale=graphics.DpiX/96F;
                        var buttons=Walk(form).Where(control=>control.GetType().Name=="FooterPanel").SelectMany(control=>control.Controls.OfType<Button>()).ToArray();
                        if(buttons.Length!=9)throw new Exception("Monitoring action missing.");
                        var close = buttons.Single(button => button.Text == "Закрыть");
                        var journal = buttons.Single(button => button.Text == "Журнал");
                        int minimumWidth = (int)Math.Round(ModuleNavigation.FooterButtonWidth * scale);
                        int gap = ModuleNavigation.ScaleGap(scale);
                        if(close.Parent.ClientSize.Width >= 2 * minimumWidth + gap && close.Top != journal.Top)
                            throw new Exception("Close wraps without Journal at " + size);
                        if(close.Parent.ClientSize.Width >= 5 * minimumWidth + 4 * gap &&
                            close.Parent.Controls.OfType<Button>().Any(button => button.Top != close.Top))
                            throw new Exception("Five monitoring actions must share one row at " + size);
                        foreach(var button in buttons)
                        {
                            Rectangle visible=button.RectangleToScreen(button.ClientRectangle);
                            for(Control parent=button.Parent;parent!=null;parent=parent.Parent)visible.Intersect(parent.RectangleToScreen(parent.ClientRectangle));
                            if(button.Height!=(int)Math.Round(ModuleNavigation.FooterButtonHeight*scale)||visible.Size!=button.ClientSize)
                                throw new Exception("Monitoring footer clips or shrinks "+button.Text+" at "+size);
                            checks++;
                        }
                    }
                }
                Console.WriteLine("PASS monitoring footer: "+checks+" live bounds/height checks; both themes; inert preview.");return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
    }
}
