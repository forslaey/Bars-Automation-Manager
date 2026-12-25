using System;using System.Linq;using System.Drawing;using System.IO;using System.Reflection;using System.Windows.Forms;
namespace ServiceTool {
 internal static class CleanKitUiTests {
  static readonly BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic;
  static void Pump(){for(int i=0;i<12;i++){Application.DoEvents();System.Threading.Thread.Sleep(15);}}
  static void Check(bool yes,string message){if(!yes)throw new Exception(message);}
  [STAThread] static int Main(){Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
   foreach(bool dark in new[]{true,false})foreach(float scale in new[]{1f,1.25f,1.5f,2f}){
    using(var form=new LibraryManagerForm(true)){form.SetTheme(dark,false);form.ShowInTaskbar=false;form.Location=new Point(-20000,-20000);form.StartPosition=FormStartPosition.Manual;form.Show();if(scale!=1f)form.Scale(new SizeF(scale,scale));Pump();
     var grid=(DataGridView)typeof(LibraryManagerForm).GetField("grid",F).GetValue(form);grid.Rows[0].Height=(int)(155*scale);grid.FirstDisplayedScrollingRowIndex=0;typeof(LibraryManagerForm).GetMethod("UpdateBannerHeight",F).Invoke(form,null);Pump();
     var progress=(DownloadProgressView)typeof(LibraryManagerForm).GetField("transfer",F).GetValue(form);progress.BeginOperation("Распаковываем Visual C++ и проверяем установщик…");Pump();
     Rectangle visible=progress.RectangleToScreen(progress.ClientRectangle);for(Control parent=progress.Parent;parent!=null;parent=parent.Parent)visible=Rectangle.Intersect(visible,parent.RectangleToScreen(parent.ClientRectangle));
     Check(visible==progress.RectangleToScreen(progress.ClientRectangle),"Full progress visibility with long VC row, scale="+scale);Check(progress.Height>=progress.Font.Height+30*scale,"Progress track and heading fit");
     var journal=(Button)typeof(LibraryManagerForm).GetField("report",F).GetValue(form);using(var graphics=form.CreateGraphics())Check(journal.Height>=Math.Round(ModuleNavigation.FooterButtonHeight*graphics.DpiY/96f)-3,"Pinned progress preserves normal footer button height: height="+journal.Height+" dpi="+graphics.DpiY+" scale="+scale+" parent="+journal.Parent.Bounds+" padding="+journal.Parent.Padding+" grand="+journal.Parent.Parent.Bounds);
     if(scale==1f)using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"pinned-library-progress-"+(dark?"dark":"light")+".png"));}form.Close();
    }
   }
   using(var form=new DotNetUpdatesForm(()=>null)){var updates=(System.Collections.IEnumerable)typeof(DotNetUpdatesForm).GetField("updates",F).GetValue(form);int count=0;foreach(DotNetUpdate u in updates){Check(LibraryCatalog.Supports(u.Local),"Only current .NET families and architectures");Check(!u.Local.Version.StartsWith("7."),"No synthetic .NET 7");count++;}Check(count==8,"Exactly eight retained .NET installers");}
   Console.WriteLine("PASS pinned progress in both themes/100–200% and exact .NET update catalogue");return 0;
  }
 }
}
