using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class LibraryLogPresentationTests
    {
        [STAThread] static int Main()
        {
            string root=Path.Combine(Path.GetTempPath(),"bars-library-logs-"+Guid.NewGuid().ToString("N"));
            try {
                using(var session=ApplicationJournal.Start("Regression",root))
                foreach(bool dark in new[]{false,true}) using(var form=new LibraryManagerForm(true)){
                    form.SetTheme(dark,false);
                    const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                    var archive=new LibraryJournal(root,LibraryOperation.Install,new[]{"Пакет"},root);
                    form.GetType().GetField("operationJournal",flags).SetValue(form,archive);
                    var method=form.GetType().GetMethod("LogInstallerResult",flags);
                    const string marker=@"C:\BarsFixture\installer-details.log";
                    foreach(int code in new[]{0,1602,1612,1618,1638,1603,5,1223,1641,3010})
                        method.Invoke(form,new object[]{"Пакет",LibraryOperation.Install,new LibraryInstallResult{ExitCode=code,Message="QA-raw-installer",LogPath=marker}});
                    session.Flush();
                    string visible=((Control)form.GetType().GetField("journal",flags).GetValue(form)).Text;
                    foreach(string module in new[]{(string)null,"Менеджер библиотек"}){
                        string user=File.ReadAllText(session.FileFor(module,false,DateTime.Now));
                        string debug=File.ReadAllText(session.FileFor(module,true,DateTime.Now));
                        foreach(var text in new[]{user,visible,File.ReadAllText(archive.FilePath)})
                            if(text.Contains(marker)||text.Contains("3010")||text.Contains("QA-raw-installer")||!text.Contains("перезагрузка")||!text.Contains("отменил"))throw new Exception("User journal content");
                        if(!debug.Contains(marker)||!debug.Contains("exit=3010")||!debug.Contains("0x00000643")||!debug.Contains("QA-raw-installer"))throw new Exception("Debug lost installer evidence");
                    }
                }
                Console.WriteLine("PASS 10 installer results, light and dark, inline and on-disk general/module/debug logs");return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        }
    }
}