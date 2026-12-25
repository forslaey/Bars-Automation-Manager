using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class ToolsLongLifetimeTests
    {
        [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int type);
        static readonly BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
        static int closedDuringRead;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Cycle(int cycle,string root)
        {
            using(var form=new ToolsDeploymentForm(true))
            {
                ((Control)typeof(BundleDownloadForm).GetField("folder",Fields).GetValue(form)).Text=root;
                form.SetTheme(cycle%2==0,false);
                if(cycle%4==0) form.Shown+=delegate {
                    if(typeof(BundleDownloadForm).GetField("toolRead",Fields).GetValue(form)!=null) closedDuringRead++;
                    form.Close();
                };
                form.Show(); Application.DoEvents();
                if(cycle%4!=0)
                {
                    var clock=Stopwatch.StartNew();
                    while(typeof(BundleDownloadForm).GetField("toolRead",Fields).GetValue(form)!=null)
                    {
                        Application.DoEvents(); Thread.Sleep(2);
                        if(clock.ElapsedMilliseconds>10000) throw new Exception("Tools scan failed to finish.");
                    }
                    var panel=typeof(BundleDownloadForm).GetField("toolGrid",Fields).GetValue(form);
                    var grid=(DataGridView)typeof(ToolsWorkspaceGrid).GetField("grid",Fields).GetValue(panel);
                    if(grid.Rows.Count!=2) throw new Exception("Expected two local utility packages, got "+grid.Rows.Count);
                }
                if(cycle==31||cycle==34)
                    using(var image=new Bitmap(form.Width,form.Height)){
                        form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                        image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,cycle==31?"tools-long-light.png":"tools-long-dark.png"));
                    }
                form.Close(); return new WeakReference(form);
            }
        }
        [STAThread] static int Main()
        {
            string root=Path.Combine(Path.GetTempPath(),"bars-tools-lifetime-"+Guid.NewGuid().ToString("N"));
            string tools=Directory.CreateDirectory(Path.Combine(root,"_tools")).FullName;
            Directory.CreateDirectory(Path.Combine(tools,"Diagnostic utility"));
            File.WriteAllText(Path.Combine(tools,"Diagnostic utility","sample.exe"),"inert");
            using(var zip=new System.IO.Compression.ZipArchive(File.Create(Path.Combine(tools,"AuditTool.zip")),System.IO.Compression.ZipArchiveMode.Create))
            using(var writer=new StreamWriter(zip.CreateEntry("AuditTool/readme.txt").Open()))writer.Write("Test data only");
            try {
                Application.EnableVisualStyles();
                var windows=new List<WeakReference>();
                int user0=0,gdi0=0,handle0=0;
                using(var proc=Process.GetCurrentProcess()) for(int i=1;i<=192;i++){
                    windows.Add(Cycle(i,root)); Application.DoEvents();
                    if(i%16!=0) continue;
                    for(int j=0;j<3;j++){Application.DoEvents();GC.Collect();GC.WaitForPendingFinalizers();Thread.Sleep(10);}
                    proc.Refresh();int user=GetGuiResources(proc.Handle,1),gdi=GetGuiResources(proc.Handle,0),alive=windows.Count(w=>w.IsAlive);
                    Console.WriteLine("cycles={0} USER={1} GDI={2} handles={3} privateMiB={4} alive={5}",i,user,gdi,proc.HandleCount,proc.PrivateMemorySize64>>20,alive);
                    if(i==32){user0=user;gdi0=gdi;handle0=proc.HandleCount;}
                    if(i==192 && (alive>1||user>user0+5||gdi>gdi0+7||proc.HandleCount>handle0+24)) throw new Exception("Tools window resource growth after warmup.");
                }
                if(closedDuringRead==0)throw new Exception("No pending read was cancelled.");
                Console.WriteLine("PASS 192 actual utility windows, two local packages, pending scans on close="+closedDuringRead);return 0;
            } catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally { Directory.Delete(root,true); }
        }
    }
}