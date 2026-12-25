using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
namespace ServiceTool
{
    internal static class JournalRetentionTests
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateHardLink(string link,string source,IntPtr security);
        static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
        static string Make(string root,string relative,DateTime time){
            string path=Path.Combine(root,relative);Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,"fixture");File.SetLastWriteTimeUtc(path,time);return path;
        }
        static int Main(){
            string root=Path.Combine(Path.GetTempPath(),"bars-retention-test-"+Guid.NewGuid().ToString("N"));
            DateTime now=new DateTime(2026,12,11,12,0,0,DateTimeKind.Utc), limit=now.AddDays(-90);
            const string id="12-30-10-001-123-aabbccdd";
            const string day=@"2026-09-10\";
            var old=new[]{@"Общий\"+day+"Барс-"+id+".txt",@"Debug\"+day+"Debug-"+id+".log",
                @"Журналы\Модуль\"+day+id+".txt",@"Журналы\Модуль\"+day+id+"-debug.log",
                @"Журналы\Журнал установки библиотек\"+day+"Журнал от TEST 2026-09-10 12-00-00-012.txt",
                @"Debug\Rust\native-startup-1234-12-34.log",@"Installers\LibraryReports\"+day+"preflight.log",
                @"Installers\LibraryLogs\"+day+@"BARS.Library.0a123456789012345678901234567890\"+"pkg-result.txt",
                @"Installers\SoftwareLogs\"+day+"20260910-120000-program-1234abcd.log"};
            try{
                foreach(var path in old)Make(root,path,limit.AddSeconds(-1));
                var fresh=Make(root,@"Журналы\Свежий\"+day+id+".txt",now);
                var edge=Make(root,@"Журналы\Ровно90\"+day+id+".txt",limit);
                var pending=Make(root,@".pending\old.queue",limit.AddDays(-2));
                var other=Make(root,@"Общий\"+day+"пояснение.txt",limit.AddDays(-2));
                var oldActive=Make(root,@"Журналы\Занят\"+day+id+".txt",limit.AddDays(-2));
                var linked=Make(root,@"Журналы\Ссылка\"+day+id+".txt",limit.AddDays(-2));
                Check(CreateHardLink(Path.Combine(root,"external.txt"),linked,IntPtr.Zero),"hardlink setup");
                using(File.Open(oldActive,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    int n=JournalRetention.Clean(root,now);Check(n==old.Length,"removed="+n+" expected="+old.Length);
                    foreach(var item in old)Check(!File.Exists(Path.Combine(root,item)),item);
                    foreach(var path in new[]{fresh,edge,pending,other,oldActive,linked})Check(File.Exists(path),path);
                }
                Check(JournalRetention.Clean(root,now)==1&&!File.Exists(oldActive),"retry after unlock");
                Check(JournalRetention.Clean(root,now)==0,"idempotence");
                Console.WriteLine("PASS 90-day cutoff: 9 expired log formats, exact boundary, new, locked/retry, pending queues, unrelated files, hard links and repeat");return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
            finally {Directory.Delete(root,true);}
        }
    }
}