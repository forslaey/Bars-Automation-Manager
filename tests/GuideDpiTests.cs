using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
namespace ServiceTool {
 internal static class GuideDpiTests {
  static int count;
  [System.Runtime.InteropServices.DllImport("user32.dll")]
  static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp);
  [System.Runtime.InteropServices.DllImport("user32.dll")]
  static extern int GetWindowLong(IntPtr hwnd,int index);
  static void Check(bool value,string text){if(!value)throw new Exception(text);count++;}
  [STAThread] public static int Main(){try{
   Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
   Console.WriteLine("Guide test starting");Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
   foreach(bool dark in new[]{false,true})using(var form=new UserGuideForm()){
    Console.WriteLine("Theme="+dark);form.SetTheme(dark,false);form.ShowInTaskbar=false;form.Location=new Point(-20000,-20000);form.Show();Application.DoEvents();
    var list=(GuideSectionListBox)typeof(UserGuideForm).GetField("sections",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
    using(var bmp=new Bitmap(form.Width,form.Height)){
     form.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
     bmp.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"guide-native-"+(dark?"dark":"light")+".png"));
    }
    using(var g=list.CreateGraphics())Console.WriteLine("Native DPI: "+g.DpiX+" / "+g.DpiY);
    using(var g=list.CreateGraphics())for(int i=0;i<list.Items.Count;i++){
     var box=list.TitleBounds(g,list.GetItemRectangle(i));
     var needed=TextRenderer.MeasureText(g,list.Items[i].ToString(),list.Font,new Size(box.Width,Int32.MaxValue),GuideSectionListBox.TitleFlags);
     Check(needed.Width<=box.Width && needed.Height<=box.Height,"Title clipped at native DPI: "+list.Items[i]);
    }
    foreach(float points in new[]{10F,12.5F,15F,20F})foreach(int width in new[]{240,310,400}){
     list.Dock=DockStyle.None;list.Width=width;list.Font=new Font("Segoe UI",points);Application.DoEvents();
     using(var g=list.CreateGraphics())for(int i=0;i<list.Items.Count;i++){
      var bounds=list.TitleBounds(g,list.GetItemRectangle(i));
      var measured=TextRenderer.MeasureText(g,list.Items[i].ToString(),list.Font,new Size(bounds.Width,Int32.MaxValue),GuideSectionListBox.TitleFlags);
      Check(measured.Height<=bounds.Height,"Clipped section: "+list.Items[i]+" at font "+points+" width "+width);
      Check(list.GetItemHeight(i)==list.RequiredHeight(g,list.Items[i].ToString()),"Native row height was not refreshed");
     }
    }
    list.Font=new Font("Segoe UI",10F);list.Dock=DockStyle.Fill;form.ClientSize=new Size(940,660);Application.DoEvents();
    list.SelectedIndex=list.Items.Count-1;Application.DoEvents();Check(list.GetItemRectangle(list.SelectedIndex).IntersectsWith(list.ClientRectangle),"Last section inaccessible");
    list.SelectedIndex=0;list.TopIndex=0;
    int originalWidth=list.ClientSize.Width;
    using(var frame=new Bitmap(list.Width,list.Height)){
     for(int step=0;step<40;step++){
      list.ScrollWheel(step%8<4?-120:120);Application.DoEvents();
      Check(list.SelectedIndex==0 && originalWidth==list.ClientSize.Width,"Viewport or selection shifted");
      Check((GetWindowLong(list.Handle,-16)&0x00200000)==0,"Native scrollbar returned");
      using(var dc=Graphics.FromImage(frame)){
       dc.Clear(Color.Magenta);var handle=dc.GetHdc();
       try{SendMessage(list.Handle,0x14,handle,IntPtr.Zero);}finally{dc.ReleaseHdc(handle);}
      }
      Check(frame.GetPixel(2,2).ToArgb()==list.BackColor.ToArgb(),"Background erase used wrong theme");
     }
    }
    list.TopIndex=0;Application.DoEvents();
    using(var bmp=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dpi-"+(dark?"dark":"light")+".png"));}
    form.Close();
   }
   Console.WriteLine("GuideDpiTests: "+count+" passed");return 0;
  }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
 }
}
