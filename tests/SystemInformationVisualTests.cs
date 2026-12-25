using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
namespace ServiceTool {
internal static class SystemInformationVisualTests {
[STAThread] private static int Main() {
var clock=System.Diagnostics.Stopwatch.StartNew();
string devices=SystemDeviceSummary.Read();
Console.WriteLine("Native device enumeration: "+clock.ElapsedMilliseconds+" ms; result lines: "+devices.Split('\n').Length);
Application.EnableVisualStyles();
foreach(bool dark in new[]{true,false}) using(var form=new SystemInformationForm()) {
form.SetTheme(dark,false); form.Show();
var end=DateTime.UtcNow.AddSeconds(15);
while(DateTime.UtcNow<end){Application.DoEvents();Thread.Sleep(10);}
using(var bitmap=new Bitmap(form.Width,form.Height)){
form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,form.Size));
bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"system-info-"+dark+".png"));
}
if(form.BackColor!=ThemePalette.Create(dark).Canvas)throw new Exception("Window palette mismatch");
form.Close();Application.DoEvents();
}
Console.WriteLine("PASS real hardware data loading and both window palettes; screenshots saved");return 0;
}
}
}
