using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace ServiceTool
{
    // Session-local attribution only. Never infer ownership from the file name.
    internal sealed class RemovalProcesses
    {
        internal sealed class Identity
        {
            internal uint Pid;
            internal long Started;
            internal string Path, Role, Service;
            internal bool Matches(uint pid, long ticks, string path)
            {
                return pid == Pid && ticks > 0 && ticks == Started &&
                    String.Equals(path, Path, StringComparison.OrdinalIgnoreCase);
            }
            public override string ToString()
            {
                return Role + " " + Service + ", PID " + Pid + ", " + Path +
                    ", запуск UTC " + new DateTime(Started, DateTimeKind.Utc).ToString("O");
            }
            // Keep a handle open through the last comparison and stop.
            internal bool Alive(bool terminate)
            {
                Process p;
                try { p = Process.GetProcessById((int)Pid); }
                catch (ArgumentException) { return false; }
                using (p)
                {
                    if (p.HasExited || p.StartTime.ToUniversalTime().Ticks != Started) return false;
                    if (!terminate) return true;
                    IntPtr pinned=p.Handle;
                    if (p.HasExited) return false;
                    if (!Matches((uint)p.Id,p.StartTime.ToUniversalTime().Ticks,p.MainModule.FileName))
                        throw new IOException("Изменился путь процесса.");
                    var current = ServiceCatalog.Read();
                    if (current.Any(x => x.ProcessId == Pid || String.Equals(x.Name,Service,StringComparison.OrdinalIgnoreCase)
                        || ExecutablePaths.Matches(x.BinaryPath,Path)))
                        throw new IOException("Служба зарегистрирована повторно или PID уже занят службой.");
                    if (p.Handle != pinned) throw new IOException("Изменился дескриптор процесса.");
                    if (!p.HasExited) p.Kill();
                    return !p.WaitForExit(5000);
                }
            }
        }

        private static readonly Dictionary<uint,Identity> pending = new Dictionary<uint,Identity>();
        internal readonly List<Identity> Items = new List<Identity>();
        internal readonly List<string> Notes = new List<string>();
        internal bool Uncertain;
        internal readonly HashSet<string> Paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal readonly List<string> Other=new List<string>();

        internal static string Kind(uint pid, long started, string path)
        {
            lock (pending)
            {
                Identity id;
                if (pending.TryGetValue(pid,out id) && id.Matches(pid,started,path)) return id.Role;
            }
            return "Отдельный процесс";
        }

        private static Identity Identify(Process process, string expected, string service, string role)
        {
            var id = new Identity { Pid=(uint)process.Id, Started=process.StartTime.ToUniversalTime().Ticks,
                Path=process.MainModule.FileName, Service=service, Role=role };
            if (!String.Equals(expected,id.Path,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Путь процесса отличается от регистрации.");
            return id;
        }

        internal static void Procedure(Process p, string exe, bool install, Action<string> log)
        {
            try
            {
                var id=Identify(p,exe,null,install ? "Установщик" : "Удаление");
                lock(pending) pending[id.Pid]=id;
                log("Ожидаем выхода. " + id);
            }
            catch(Exception e) { log("Не удалось подтвердить процесс процедуры: " + e.Message); }
        }

        internal void Capture(ServiceSnapshot snapshot, IEnumerable<ServiceEntry> targets)
        {
            if (!snapshot.Complete) throw new IOException("Получен неполный список служб.");
            foreach(var row in targets)
            {
                Notes.Add("До удаления: " + row.Name + ", " + row.State + ", PID " + row.ProcessId);
                string registered;
                if (ExecutablePaths.TryGetExecutable(row.BinaryPath,out registered))
                {
                    if(NssmServiceProcess.IsWrapper(registered))
                    {
                        try { var appPath=NssmServiceProcess.ReadApplication(row.Name); if(appPath!=null) Paths.Add(appPath); }
                        catch(Exception ex) { Uncertain=true; Notes.Add("NSSM: " + ex.Message); }
                    }
                    else Paths.Add(registered);
                }
                if (row.ProcessId == 0)
                {
                    if (row.State != "Stopped") Uncertain=true;
                    continue;
                }
                try
                {
                    string exe;
                    if (!ExecutablePaths.TryGetExecutable(row.BinaryPath,out exe) ||
                        snapshot.Entries.Count(x=>x.ProcessId==row.ProcessId)!=1)
                        throw new IOException("Общий PID или неизвестный путь. Завершение исключено.");
                    using(var p=Process.GetProcessById((int)row.ProcessId))
                    {
                        bool wrapper=NssmServiceProcess.IsWrapper(exe);
                        Items.Add(Identify(p,exe,row.Name,wrapper?"Обёртка NSSM":"Процесс службы"));
                        if (!wrapper) continue;
                        string app=NssmServiceProcess.ReadApplication(row.Name);
                        if(app==null) throw new IOException("Не найден путь приложения NSSM.");
                        var children=NssmServiceProcess.FindChildren(row.ProcessId,app);
                        Notes.Add("NSSM: " + app + ", рабочих процессов: " + children.Count);
                        foreach(uint child in children)
                        {
                            if(snapshot.Entries.Any(x=>x.ProcessId==child)) throw new IOException("PID принадлежит другой службе.");
                            using(var worker=Process.GetProcessById((int)child))
                                Items.Add(Identify(worker,app,row.Name,"Процесс NSSM"));
                        }
                    }
                }
                catch(Exception e) { Uncertain=true; Notes.Add("Принадлежность не подтверждена: " + e.Message + " (0x" + e.HResult.ToString("X8") + ")"); }
            }
            foreach(var id in Items) Notes.Add("Отслеживаем: " + id);
        }

        internal List<Identity> Remaining(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock(pending)
                foreach(var id in pending.Values)
                    if ((id.Role=="Установщик" || id.Role=="Удаление") && Paths.Contains(id.Path)
                        && !Items.Any(x=>x.Pid==id.Pid) && id.Alive(false)) Items.Add(id);
            var live=Items.ToList();
            var timer=Stopwatch.StartNew();
            while(live.Count>0)
            {
                token.ThrowIfCancellationRequested();
                live.RemoveAll(id=>!id.Alive(false));
                if(live.Count==0 || timer.ElapsedMilliseconds>=5000) break;
                token.WaitHandle.WaitOne(150);
            }
            lock(pending)
                foreach(var id in live)
                    pending[id.Pid]=new Identity { Pid=id.Pid,Started=id.Started,Path=id.Path,Service=id.Service,Role="Остаточный процесс" };
            Other.Clear();
            foreach(string path in Paths)
                foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
                using(p)
                {
                    try
                    {
                        if (!p.HasExited && !live.Any(x=>x.Pid==p.Id) &&
                            String.Equals(p.MainModule.FileName,path,StringComparison.OrdinalIgnoreCase))
                            Other.Add("Отдельный процесс PID " + p.Id + ", " + path + ". Связь со службой не подтверждена. Оставлен без изменений.");
                    }
                    catch(InvalidOperationException) { if(!p.HasExited) throw; }
                }
            return live;
        }
    }
}
