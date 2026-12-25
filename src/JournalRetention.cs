using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace ServiceTool
{
    internal static class JournalRetention
    {
        private const string Day = @"\d{4}-\d{2}-\d{2}";
        private const string Session = @"\d{2}-\d{2}-\d{2}-\d{3}-\d+-[a-f0-9]{8}";
        private static readonly Regex KnownFile = new Regex(@"^(?:Общий\\"+Day+@"\\Барс-"+Session+@"\.txt|Debug\\"+Day+@"\\Debug-"+Session+
            @"\.log|Debug\\Rust\\native-startup-\d+-\d+-\d+\.log|Журналы\\[^\\]+\\"+Day+@"\\"+Session+@"(?:\.txt|-debug\.log)|"+
            @"Журналы\\Журнал установки библиотек\\"+Day+@"\\Журнал от [^\\]+ "+Day+@" \d{2}-\d{2}-\d{2}-\d{3}(?: \(\d+\))?\.txt|"+
            @"Installers\\LibraryReports\\"+Day+@"\\preflight\.log|Installers\\LibraryLogs\\"+Day+@"\\BARS\.Library\.[a-f0-9]{32}\\[^\\]+(?:\.log|-result\.txt)|"+
            @"Installers\\SoftwareLogs\\"+Day+@"\\(?:\d{8}-\d{6}-[^\\]+-[a-f0-9]{8}|[^\\]+-remove-[a-f0-9]{32})\.log)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Delete through the same exclusive handle used to check age and final location.
        // An elevated manager must never follow a replaced parent directory out of logs.
        [StructLayout(LayoutKind.Sequential)] private struct FileInfoNative {
            public uint Attributes; public FileTime Creation, Access, Write;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder path,uint size,uint flags);
        [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInfoNative info);
        [DllImport("kernel32.dll")] private static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref byte value,uint size);

        internal static Timer Schedule(string root)
        {
            return new Timer(delegate {
                int removed=Clean(root,DateTime.UtcNow);
                if(removed>0) ApplicationJournal.Event("Программа","journal.retention","Удалены журналы старше 90 дней. Файлов: "+removed+".");
            },null,TimeSpan.FromSeconds(5),TimeSpan.FromDays(1));
        }

        internal static int Clean(string root, DateTime utcNow)
        {
            string prefix=Path.GetFullPath(root).TrimEnd('\\')+"\\";
            if(!Directory.Exists(prefix) || Link(prefix)) return 0;
            DateTime cutoff=utcNow.AddDays(-90);
            int removed=0;
            foreach(string group in new[]{"Общий","Debug","Журналы","Installers"})
                removed+=Visit(prefix,Path.Combine(prefix,group),cutoff,0);
            return removed;
        }
        private static bool Link(string path)
        {
            try { return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0; }
            catch(Exception e) { if(!JournalRecovery.StorageFailure(e))throw; return true; }
        }
        private static int Visit(string root,string directory,DateTime cutoff,int depth)
        {
            if(depth>3 || Link(directory))return 0;
            int removed=0;
            try
            {
                foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    if((entry.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                    if((entry.Attributes&FileAttributes.Directory)!=0) removed+=Visit(root,entry.FullName,cutoff,depth+1);
                    else if(entry.LastWriteTimeUtc<cutoff && KnownFile.IsMatch(entry.FullName.Substring(root.Length)) && RemoveExpired(entry.FullName,cutoff))
                        removed++;
                }
            }
            catch(Exception e) { if(!JournalRecovery.StorageFailure(e))throw; }
            return removed;
        }
        private static bool RemoveExpired(string path,DateTime cutoff)
        {
            using(var file=CreateFile(path,0x10080,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero))
            {
                if(file.IsInvalid)return false;
                FileInfoNative info;
                if(!GetFileInformationByHandle(file,out info) || info.Links!=1 || (info.Attributes&0x410)!=0)return false;
                long write=((long)info.Write.dwHighDateTime<<32)|(uint)info.Write.dwLowDateTime;
                if(write>=cutoff.ToFileTimeUtc())return false;
                var resolved=new StringBuilder(32768);
                uint length=GetFinalPathNameByHandle(file,resolved,(uint)resolved.Capacity,0);
                if(length==0 || length>=resolved.Capacity)return false;
                string canonical=path.StartsWith(@"\\",StringComparison.Ordinal) ? @"\\?\UNC\"+path.Substring(2) : @"\\?\"+path;
                if(!String.Equals(canonical,resolved.ToString(),StringComparison.OrdinalIgnoreCase))return false;
                byte delete=1;
                return SetFileInformationByHandle(file,4,ref delete,1);
            }
        }
    }
}