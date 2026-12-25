using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class JournalLifetimeTests
    {
        [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process,int flag);
        [STAThread] static int Main()
        {
            string root=Path.Combine(Path.GetTempPath(),"bars-journal-cycle-"+Guid.NewGuid().ToString("N"));
            try
            {
                Application.EnableVisualStyles();
                using(var process=Process.GetCurrentProcess())
                using(var journal=ApplicationJournal.Start("Regression",root))
                using(var events=new JournalUiEvents())
                {
                    int first=0,firstGdi=0;
                    for(int i=1;i<=96;i++)
                    {
                        using(var form=new Form())
                        {
                            var theme=ThemePalette.Create(i%2==0);
                            var popup=new ModuleJournalPopup(form,new JournalTextBox(),()=>theme);
                            form.Show(); popup.Show(); Application.DoEvents(); form.Close();
                        }
                        Application.DoEvents();
                        if(i%16==0)
                        {
                            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Application.DoEvents();
                            int count=GetGuiResources(process.Handle,1), gdi=GetGuiResources(process.Handle,0);
                            Console.WriteLine("Cycles={0} USER={1} GDI={2}",i,count,gdi);
                            if(i==32){first=count;firstGdi=gdi;}
                            if(i==96 && (count>first+3 || gdi>firstGdi+3)) throw new Exception("Repeated open/close leaked GUI resources.");
                        }
                    }
                }
                Console.WriteLine("PASS repeated journal windows in both themes");return 0;
            }
            finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
        }
    }
}
