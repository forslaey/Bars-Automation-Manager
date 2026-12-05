using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Windows.Forms;
namespace ServiceTool
{
 internal static class InkAlignmentTests
 {
  static int count;
  static void Check(bool ok,string message){if(!ok)throw new Exception(message);count++;}
  static IEnumerable<Control> Children(Control p){foreach(Control c in p.Controls){yield return c;foreach(Control d in Children(c))yield return d;}}
  static void Pump(){for(int i=0;i<4;i++)Application.DoEvents();}
  static Bitmap Capture(Form form)
  {
   var bitmap = new Bitmap(form.Width, form.Height);
   try { form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size)); return bitmap; }
   catch { bitmap.Dispose(); throw; }
  }
  static int InkX(Control control)
  {
   Color background = control.BackColor;
   Rectangle bounds = control.RectangleToScreen(control.ClientRectangle);
   Point origin = bounds.Location;
   for (Control parent = control.Parent; parent != null; parent = parent.Parent)
    bounds.Intersect(parent.RectangleToScreen(parent.ClientRectangle));
   bounds.Offset(-origin.X, -origin.Y);
   using (var capture = new Bitmap(control.Width, control.Height))
   {
    control.DrawToBitmap(capture, control.ClientRectangle);
    for (int x = bounds.Left; x < bounds.Right; x++)
    for (int y = bounds.Top; y < bounds.Bottom; y++)
    {
     Color pixel = capture.GetPixel(x, y);
     if (Math.Abs(pixel.R - background.R) > 32 || Math.Abs(pixel.G - background.G) > 32 || Math.Abs(pixel.B - background.B) > 32)
      return origin.X + x;
    }
   }
   throw new Exception("No visible ink in " + control.Text);
  }
  static T Field<T>(Form f,string name){return (T)f.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(f);}
  [STAThread]static int Main()
  {
   Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
   try{
    foreach(float scale in new[]{1F,1.25F,1.5F,2F})
    foreach(Func<Form> factory in new Func<Form>[] {()=>new MainForm(null,true),()=>new LibraryManagerForm(true),()=>new SoftwareManagerForm(true),()=>new ToolsDeploymentForm(true),()=>new InitialSystemSettingsForm(true),()=>new WindowsFeaturesForm(true,true)})
    using(Form form=factory()){
     var module = form as ManagerModuleForm;
     var services = form as MainForm;
     form.ShowInTaskbar=false;form.Show();Pump();float native=form.CurrentAutoScaleDimensions.Width/96F;
     if(Math.Abs(native-1F)>.001F)form.Scale(new SizeF(1F/native,1F/native));if(scale!=1F)form.Scale(new SizeF(scale,scale));
     bool compact=form is ToolsDeploymentForm||form is WindowsFeaturesForm;
     if(!compact)form.ClientSize=new Size((int)(1120*scale),(int)(860*scale));Pump();
     foreach (bool dark in new[] { false, true })
     {
      if (module != null) module.SetTheme(dark, false);
      if (services != null) services.SetTheme(dark, false);
      Pump();
      string id=form.GetType().Name+" theme="+dark+" scale="+scale;
      var labels=Children(form).OfType<Label>().ToArray();
      if(services!=null){
       var title=labels.Single(l=>l.Text=="Менеджер служб");var drop=Field<FlushLabel>(form,"fileTitle");var status=Field<Label>(form,"statusTitle");
       int x = InkX(title);
       int statusX = InkX(status);
       int fileX = InkX(drop);
       if (Math.Abs(statusX - x) > 1)
        using (var frame = Capture(form))
         frame.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ink-status-mismatch.png"));
       Check(Math.Abs(fileX - x) <= 1, id + " drop ink " + fileX + " vs heading " + x);
       Check(Math.Abs(statusX - x) <= 1, id + " status ink " + statusX + " vs heading " + x);
       string original = drop.Text;
       foreach (string sample in new[] { "DK.License.Server.Host.exe", "HttpService.exe", "Bars.BackendWidget.exe" })
       {
        drop.Text = sample; Pump();
        Check(Math.Abs(InkX(drop) - x) <= 1, id + " dynamic selected file ink " + sample);
       }
       drop.Text = original;
       var install=Children(form).OfType<Button>().Single(b=>b.Text=="Установить службу");var grid=Field<DataGridView>(form,"servicesGrid");
       Check(install.PointToScreen(new Point(0,install.Height)).Y<=status.PointToScreen(Point.Empty).Y,id+" actions above status row");
       Check(status.PointToScreen(new Point(0,status.Height)).Y<=grid.PointToScreen(Point.Empty).Y,id+" status row immediately before list");
       var toggle=Children(form).OfType<RefreshToggle>().Single();Check(toggle.PointToScreen(Point.Empty).Y>=install.PointToScreen(new Point(0,install.Height)).Y,id+" toggle moved with status");
      }else if(form is LibraryManagerForm){
       var title=labels.Single(l=>l.Text=="Менеджер системных библиотек Windows");var summary=Field<Label>(form,"summary");
       int titleX = InkX(title);
       int summaryX = InkX(summary);
       Check(titleX == summaryX, id + " title ink " + titleX + " vs summary " + summaryX);
       var source = Field<Label>(form, "sourceLabel");
       if (!String.IsNullOrEmpty(source.Text)) Check(titleX == InkX(source), id + " title and library folder ink");
      }else{
       string name=form is SoftwareManagerForm?"Программы для рабочего места пользователя":form is ToolsDeploymentForm?"Утилиты и прошивки":form is WindowsFeaturesForm?"Компоненты Windows":"Первичные системные настройки";
       var title=labels.Single(l=>l.Text==name);int target;
       if(form is SoftwareManagerForm||form is InitialSystemSettingsForm)target=Children(form).OfType<ServiceGrid>().Single().PointToScreen(Point.Empty).X;
       else target=Children(form).OfType<Card>().Min(c=>c.PointToScreen(Point.Empty).X);
       int titleX = InkX(title);
       Check(titleX == target, id + " visible title ink " + titleX + " vs content edge " + target);
       if(form is SoftwareManagerForm){
        var caption=labels.Single(l=>l.Text=="Папка установщиков:");
        Check(title.PointToScreen(Point.Empty).Y==caption.PointToScreen(Point.Empty).Y&&title.Height==caption.Height,id+" shared heading/caption row");
        int needed=TextRenderer.MeasureText(title.Text,title.Font,new Size(title.Width,Int32.MaxValue),TextFormatFlags.NoPadding|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height;
        Check(needed<=title.Height,id+" full heading fits shared row, wrapped when necessary: needed="+needed+" height="+title.Height);
       }
      }
      if(scale==1.25F){string folder=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ink-previews");System.IO.Directory.CreateDirectory(folder);
       using(var frame=Capture(form))frame.Save(System.IO.Path.Combine(folder,form.GetType().Name+(dark?"-dark":"-light")+".png"));
      }
     }
    }
    Console.WriteLine("PASS: "+count+" raster glyph-edge/row-order/header-caption checks, both themes and simulated 100/125/150/200%. Preview only.");return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
 }
}
