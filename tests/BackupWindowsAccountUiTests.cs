using System;using System.Drawing;using System.IO;using System.Linq;using System.Reflection;using System.Windows.Forms;
namespace ServiceTool{internal static class BackupWindowsAccountUiTests{
static System.Collections.Generic.IEnumerable<Control> Walk(Control root){foreach(Control child in root.Controls){yield return child;foreach(var nested in Walk(child))yield return nested;}}
[STAThread]static int Main(){Application.EnableVisualStyles();int count=0;
foreach(bool dark in new[]{false,true})foreach(float scale in new[]{1F,1.25F,1.5F,2F}){
var type=typeof(SqlBackupEditor).GetNestedType("BackupWindowsAccount",BindingFlags.NonPublic);
using(var form=(Form)Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{ThemePalette.Create(dark),@"LAB\FixtureUser"},null)){
form.Show();Application.DoEvents();if(scale!=1F)form.Scale(new SizeF(scale,scale));for(int i=0;i<5;i++)Application.DoEvents();
foreach(var button in Walk(form).OfType<BrandButton>()){
if(!button.Parent.ClientRectangle.Contains(button.Bounds))throw new Exception("Account dialog button outside parent");
using(var graphics=button.CreateGraphics())if(button.Height<button.MeasureCaptionHeight(graphics))throw new Exception("Account dialog caption clipped");count+=2;
}
if(form.BackColor!=ThemePalette.Create(dark).Canvas)throw new Exception("Account dialog palette");count++;
if(scale==1F)using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"backup-account-"+dark+".png"));}
form.Close();}}
Console.WriteLine("PASS "+count+" backup account dialog bounds/theme checks, 100-200%; synthetic account name only, no task or credentials submitted");return 0;}}}
