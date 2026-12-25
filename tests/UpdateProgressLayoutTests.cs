using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
namespace ServiceTool
{
    internal static class UpdateProgressLayoutTests
    {
        [STAThread]private static int Main()
        {
            Application.EnableVisualStyles(); int checks=0;
            foreach(bool dark in new[]{false,true}) foreach(float scale in new[]{1F,1.25F,1.5F,2F})
            using(var font=new Font("Segoe UI",10F))
            {
                DownloadProgressView bar; BrandButton stop;
                using(var window=ManagerUpdates.CreateUpdateProgress(font,ThemePalette.Create(dark),out bar,out stop))
                {
                    window.Show(); Application.DoEvents(); if(scale!=1F)window.Scale(new SizeF(scale,scale));
                    bar.Report(new TransferProgress { Stage="Скачивание",File="Bars.Automation.Manager.1.11.89.exe",Bytes=9800000,Total=10000000 });
                    for(int i=0;i<8;i++)Application.DoEvents();
                    if(!bar.Parent.ClientRectangle.Contains(bar.Bounds)||!stop.Parent.ClientRectangle.Contains(stop.Bounds))throw new Exception("Update controls clipped"); checks++;
                    if(bar.Height<bar.Font.Height*5)throw new Exception("Update text/progress area too short");checks++;
                    var pause=bar.PauseButton;
                    if(pause.Parent!=stop.Parent || pause.Top!=stop.Top || pause.Height!=stop.Height || pause.Right>=stop.Left)throw new Exception("Pause/cancel footer geometry");checks++;
                    if(stop.Height<stop.MeasureCaptionHeight(window.CreateGraphics()))throw new Exception("Cancel text clipped");checks++;
                    if(scale==1F)using(var image=new Bitmap(window.Width,window.Height)){
                        window.DrawToBitmap(image,new Rectangle(Point.Empty,window.Size));image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"update-progress-"+dark+".png"));
                    }
                    window.Close();Application.DoEvents();
                }
            }
            Console.WriteLine("PASS "+checks+" update progress/footer checks, both themes, 100-200%; synthetic progress only, no download");return 0;
        }
    }
}
