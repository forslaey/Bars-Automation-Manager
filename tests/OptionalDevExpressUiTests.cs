using System;using System.Linq;using System.Reflection;using System.Windows.Forms;using System.Collections.Generic;
namespace ServiceTool {
 internal static class OptionalDevExpressUiTests {
  [STAThread]static int Main(){Application.EnableVisualStyles();int n=0;
   foreach(bool dark in new[]{false,true})using(var form=new LibraryManagerForm(true)){
    form.SetTheme(dark,false);form.ShowInTaskbar=false;form.Show();Application.DoEvents();
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
    var grid=(DataGridView)typeof(LibraryManagerForm).GetField("grid",flags).GetValue(form);
    if(grid.Rows.Count!=17||grid.Rows.Cast<DataGridViewRow>().Any(r=>!LibraryCatalog.Supports((LibraryPackage)r.Tag)))throw new Exception("Unexpected catalogue row");n++;
    var checks=(Dictionary<string,LibraryCheck>)typeof(LibraryManagerForm).GetField("checks",flags).GetValue(form);
    foreach(var p in LibraryCatalog.All())checks[p.Id]=new LibraryCheck{Package=p,State=LibraryState.Missing,Relation=LibraryRelation.Missing};
    typeof(LibraryManagerForm).GetMethod("SelectMissing",flags).Invoke(form,null);
    typeof(LibraryManagerForm).GetMethod("RenderRows",flags).Invoke(form,null);
    if(grid.Rows.Cast<DataGridViewRow>().Any(r=>!(bool)r.Cells[0].Value))throw new Exception("All current packages must be selected when missing");n++;
    if(LibraryCatalog.All().Where(p=>p.Group=="DevExpress").Any(p=>p.Version!="15.1.4"&&p.Version!="22.1.4"))throw new Exception("Removed DevExpress returned");n++;
    using(var bitmap=new System.Drawing.Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new System.Drawing.Rectangle(System.Drawing.Point.Empty,form.Size));bitmap.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"clean-catalog-"+(dark?"dark":"light")+".png"));}
    form.Close();Application.DoEvents();
   }
   Console.WriteLine("PASS "+n+" optional legacy selection checks, both themes, no installers");return 0;
  }
 }
}
