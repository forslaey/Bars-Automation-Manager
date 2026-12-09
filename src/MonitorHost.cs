using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class MonitorHost
    {
        internal const string Caption = "Мониторинг служб Барса";
        internal const string ServiceName = "Bars.ServiceMonitor";
        internal const string Agent = "Bars.ServiceMonitor.exe";
        private const string TrayMutex = @"Local\Bars.Monitor.Tray";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal static readonly string Local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BARS", "ServiceMonitor");
        internal static readonly string Machine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BARS Service Monitor");
        internal static string DirectoryFor(bool machine) { return machine ? Machine : Local; }
        internal static string AgentPath(bool machine) { return Path.Combine(DirectoryFor(machine), Agent); }

        private static bool IsAgentPath(string path, bool machine)
        {
            if (String.IsNullOrEmpty(path) || !String.Equals(Path.GetDirectoryName(path), DirectoryFor(machine),
                StringComparison.OrdinalIgnoreCase)) return false;
            string name = Path.GetFileName(path);
            Version version;
            return String.Equals(name, Agent, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Bars.ServiceMonitor.", StringComparison.OrdinalIgnoreCase) &&
                Path.GetExtension(name).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                Version.TryParse(name.Substring("Bars.ServiceMonitor.".Length, name.Length - "Bars.ServiceMonitor.".Length - 4), out version);
        }

        private static string InstalledAgent()
        {
            var service = ServiceCatalog.ReadSnapshot().Entries.FirstOrDefault(row => row.Name == ServiceName);
            string path;
            return service != null && ExecutablePaths.TryGetExecutable(service.BinaryPath, out path) && IsAgentPath(path, true) ? path : null;
        }

        internal static bool IsInstalled() { return InstalledAgent() != null; }

        internal static bool CanRunProcess()
        {
            try
            {
                using (var service = new ServiceController(ServiceName))
                {
                    var status = service.Status;
                    return false;
                }
            }
            catch (InvalidOperationException error)
            {
                var windowsError = error.InnerException as System.ComponentModel.Win32Exception;
                return windowsError != null && windowsError.NativeErrorCode == 1060;
            }
        }

        private static Version VersionOf(string path)
        {
            return path != null && File.Exists(path) ? new Version(FileVersionInfo.GetVersionInfo(path).FileVersion) : new Version(0, 0);
        }

        private static string NextAgent(bool machine)
        {
            var version = typeof(MonitorHost).Assembly.GetName().Version;
            return Path.Combine(DirectoryFor(machine), "Bars.ServiceMonitor." + version.ToString(3) + ".exe");
        }

        internal static async Task UpdateInstalled(Form owner)
        {
            string registered = InstalledAgent();
            var current = typeof(MonitorHost).Assembly.GetName().Version;
            try
            {
                // Only an authenticated manager release can supply an upgrade payload.
                ManagerUpdates.VerifyMonitorPayload();
                if (registered != null && VersionOf(registered) < current)
                {
                    bool active = IsRunning();
                    if (await Elevated("upgrade") != 0) throw new IOException("Служба мониторинга осталась на предыдущей версии.");
                    SetTrayRegistration(true, InstalledAgent());
                    await Task.Run(() =>
                    {
                        StopTrayAndWait(false);
                        StopTrayAndWait(true);
                        if (active) StartTray(true);
                    });
                }
                using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    var configured = run == null ? null : run.GetValue(ServiceName) as string;
                    string old;
                    if (registered == null && ExecutablePaths.TryGetExecutable(configured, out old) && IsAgentPath(old, false) && VersionOf(old) < current)
                    {
                        string next = StageAgent(false);
                        SetTrayRegistration(false, next);
                        await Task.Run(() =>
                        {
                            StopTrayAndWait(false);
                            StartTray(false, next);
                        });
                    }
                }
            }
            catch (Exception error)
            {
                if (!owner.IsDisposed && (registered != null || File.Exists(AgentPath(false))))
                    BrandMessageBox.Show(owner, "Мониторинг служб: " + error.Message, "Обновление программы");
            }
        }

        private static void SetTrayRegistration(bool machine, string agent)
        {
            if (agent == null) throw new System.ComponentModel.Win32Exception(1060);
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                run.DeleteValue(machine ? ServiceName : ServiceName + ".Tray", false);
                run.SetValue(machine ? ServiceName + ".Tray" : ServiceName, Quote(agent) + " --monitor-tray" + (machine ? " service" : ""));
            }
        }
        internal static bool IsRunning()
        {
            try { using (var service = new ServiceController(ServiceName)) return service.Status == ServiceControllerStatus.Running; }
            catch (InvalidOperationException) { return false; }
        }

        internal static T Read<T>(bool machine, string name)
        {
            string file = Path.Combine(DirectoryFor(machine), name);
            if (!File.Exists(file)) return default(T);
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(input))
                return new JavaScriptSerializer().Deserialize<T>(reader.ReadToEnd());
        }

        internal static Dictionary<string, MonitorRule> ReadRules(bool machine)
        {
            var items = Read<Dictionary<string, MonitorRule>>(machine, "rules.json");
            return items == null ? new Dictionary<string, MonitorRule>(StringComparer.OrdinalIgnoreCase) :
                new Dictionary<string, MonitorRule>(items, StringComparer.OrdinalIgnoreCase);
        }

        internal static void Write<T>(bool machine, string name, T data)
        {
            string directory = DirectoryFor(machine);
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, name);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(data));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static void TrackAll(bool machine, bool enabled)
        {
            ChangeRules(machine, rules => MonitorCatalog.SetTrackingForAll(rules, enabled));
        }

        private static string StageAgent(bool machine)
        {
            string target = NextAgent(machine);
            if (File.Exists(target))
            {
                if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Файл мониторинга перенаправлен.");
                if (String.Equals(SoftwareCatalog.Hash(target), SoftwareCatalog.Hash(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase))
                    return target;
                for (int revision = 1; File.Exists(target); revision++)
                    target = Path.Combine(DirectoryFor(machine), "Bars.ServiceMonitor." +
                        typeof(MonitorHost).Assembly.GetName().Version.ToString(3) + "." + revision + ".exe");
            }
            File.Copy(Application.ExecutablePath, target);
            return target;
        }

        internal static string CommandError(int code)
        {
            if (code == 1060) return "Служба мониторинга не установлена.";
            if (code == 1072) return "Windows завершает удаление службы. Повтори команду через несколько секунд.";
            if (code == 32 || code == 33) return "Файл мониторинга занят работающим процессом.";
            if (code == 5) return "Windows отказала в доступе.";
            if (code == 1460) return "Настройки уже изменяются. Повтори команду через несколько секунд.";
            if (code == 1223) return "Подтверждение Windows отменено.";
            return "Операция не выполнена. Код Windows: " + code + ".";
        }

        internal static bool ProcessTrayRunning() { return !WaitForTrayExit(false, 0); }
        internal static bool ServiceTrayRunning() { return !WaitForTrayExit(true, 0); }

        private static string ModeMutex(bool machine)
        {
            return machine ? @"Local\Bars.Monitor.ServiceTray" : @"Local\Bars.Monitor.ProcessTray";
        }

        private static bool Acquire(Mutex mutex, int timeout)
        {
            try { return mutex.WaitOne(timeout); }
            catch (AbandonedMutexException) { return true; }
        }

        private static bool WaitForTrayExit(bool machine, int timeout)
        {
            using (var mutex = new Mutex(false, ModeMutex(machine)))
            {
                if (!Acquire(mutex, timeout)) return false;
                mutex.ReleaseMutex();
                return true;
            }
        }

        internal static void StopTrayAndWait(bool machine)
        {
            Write(false, machine ? "stop-service-tray.json" : "stop.json", DateTime.UtcNow);
            if (!WaitForTrayExit(machine, 12000))
                throw new IOException("Предыдущий экземпляр мониторинга ещё завершает работу.");
        }

        internal static void CloseProcess()
        {
            Write(false, "stop.json", DateTime.UtcNow);
        }

        internal static void SaveRule(bool machine, string key, MonitorRule rule)
        {
            ChangeRules(machine, rules => rules[key] = rule);
        }

        private static void ChangeRules(bool machine, Action<Dictionary<string, MonitorRule>> change)
        {
            using (var gate = new Mutex(false, machine ? @"Global\Bars.ServiceMonitor.Settings" : @"Local\Bars.ServiceMonitor.Settings"))
            {
                bool acquired;
                try { acquired = gate.WaitOne(5000); } catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new System.ComponentModel.Win32Exception(1460);
                try
                {
                    var rules = ReadRules(machine);
                    change(rules);
                    Write(machine, "rules.json", rules);
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        internal static void InstallProcess()
        {
            if (!CanRunProcess()) throw new InvalidOperationException("Сначала удали службу мониторинга, чтобы сменить режим.");
            Directory.CreateDirectory(Local);
            string agent = StageAgent(false);

            if (!CanRunProcess()) throw new InvalidOperationException("Сначала удали службу мониторинга, чтобы сменить режим.");
            SetTrayRegistration(false, agent);
            StartTray(false, agent);
        }

        internal static void EnableServiceTray()
        {
            SetTrayRegistration(true, InstalledAgent());
            StopTrayAndWait(false);
            StartTray(true);
        }

        internal static void DisableServiceTray()
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (run != null) run.DeleteValue(ServiceName + ".Tray", false);
            Write(false, "stop-service-tray.json", DateTime.UtcNow);
        }

        private static string ProcessAgent()
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string path;
                return run != null && ExecutablePaths.TryGetExecutable(run.GetValue(ServiceName) as string, out path) &&
                    IsAgentPath(path, false) ? path : null;
            }
        }

        internal static void StartTray(bool machine, string installed = null)
        {
            if (!WaitForTrayExit(machine, 0) || (!machine && !CanRunProcess())) return;
            string agent = installed ?? (machine ? InstalledAgent() : ProcessAgent());
            if (machine && agent == null) return;
            if (agent == null || !File.Exists(agent)) agent = Application.ExecutablePath;
            using (Process.Start(new ProcessStartInfo
            {
                FileName = agent,
                Arguments = machine ? "--monitor-tray service" : "--monitor-tray",
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(agent)
            })) { }
        }

        internal static int Run(string[] args)
        {
            if (args[0] == "--monitor-service")
            {
                using (var service = new BackgroundService()) ServiceBase.Run(service);
                return 0;
            }
            if (args[0] == "--monitor-admin")
            {
                try { Admin(args); return 0; }
                catch (System.ComponentModel.Win32Exception error) { return error.NativeErrorCode; }
                catch (UnauthorizedAccessException) { return 5; }
                catch (IOException error) { return error.HResult & 0xffff; }
                catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
            }
            if (args[0] != "--monitor-tray") return 87;
            bool machine = args.Length == 2 && args[1] == "service";
            using (var session = new Mutex(false, TrayMutex))
            using (var mode = new Mutex(false, ModeMutex(machine)))
            {
                if (!Acquire(session, 0)) return 0;
                try
                {
                    if (!(machine ? IsInstalled() : CanRunProcess()) || !WaitForTrayExit(!machine, 0) || !Acquire(mode, 0)) return 0;
                    try
                    {
                        using (var tray = new MonitorTray(machine)) Application.Run(tray);
                        return 0;
                    }
                    finally { mode.ReleaseMutex(); }
                }
                finally { session.ReleaseMutex(); }
            }
        }

        private static string Quote(string value) { return "\"" + value.Replace("\"", "\\\"") + "\""; }

        internal static Task<int> Elevated(params string[] args)
        {
            return Task.Run(() =>
            {
                using (var process = Process.Start(new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath, Arguments = "--monitor-admin " + String.Join(" ", args),
                    UseShellExecute = true, Verb = "runas"
                }))
                { process.WaitForExit(); return process.ExitCode; }
            });
        }

        private static void Admin(string[] args)
        {
            if (args.Length < 2) throw new ArgumentException("Не указана команда мониторинга.");
            string command = args[1];
            var snapshot = ServiceCatalog.ReadSnapshot();
            if (!snapshot.Complete) throw new IOException(snapshot.Warning);
            var existing = snapshot.Entries.SingleOrDefault(row => row.Name.Equals(ServiceName, StringComparison.OrdinalIgnoreCase));
            string oldAgent = null;
            if (existing != null && (!ExecutablePaths.TryGetExecutable(existing.BinaryPath, out oldAgent) || !IsAgentPath(oldAgent, true)))
                throw new InvalidOperationException("Имя службы занято другой программой.");
            if (command == "install")
            {
                if (existing == null)
                {
                    Directory.CreateDirectory(Machine);
                    if ((File.GetAttributes(Machine) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Папка мониторинга перенаправлена.");
                    var agent = StageAgent(true);
                    Sc("create " + ServiceName + " binPath= " + Quote(Quote(agent) + " --monitor-service") +
                        " start= auto DisplayName= " + Quote(Caption));
                    Sc("failure " + ServiceName + " reset= 86400 actions= restart/5000/restart/15000/none/0");
                }
                if (ProcessTrayRunning()) StopTrayAndWait(false);
                if (!IsRunning()) ServiceManagement.Execute(ServiceName, "start", "none");
                return;
            }
            if (existing == null) throw new System.ComponentModel.Win32Exception(1060);
            switch (command)
            {
                case "start":
                    if (ProcessTrayRunning()) StopTrayAndWait(false);
                    ServiceManagement.Execute(ServiceName, "start", "none");
                    break;
                case "stop": ServiceManagement.Execute(ServiceName, "stop", "none"); break;
                case "remove": ServiceManagement.Execute(ServiceName, "delete-matching", ServiceManagement.EncodeExpectedExecutable(oldAgent)); break;
                case "upgrade": UpgradeService(oldAgent); break;
                case "all": TrackAll(true, true); break;
                case "none": TrackAll(true, false); break;
                case "rule":
                    if (args.Length != 6) throw new ArgumentException("Некорректное правило.");
                    string key = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(args[2]));
                    if (!MonitorCatalog.Read().Any(row => String.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("Объект мониторинга больше не найден.");
                    SaveRule(true, key, new MonitorRule { Enabled = args[3] == "1", Maintenance = args[4] == "1",
                        ForceStartup = key.StartsWith("service:", StringComparison.Ordinal) && args[5] == "1" });
                    break;
                default: throw new ArgumentException("Неизвестная команда.");
            }
        }

        private static void UpgradeService(string oldAgent)
        {
            ManagerUpdates.VerifyMonitorPayload();
            string next = NextAgent(true);
            if (String.Equals(oldAgent, next, StringComparison.OrdinalIgnoreCase)) return;
            if ((File.GetAttributes(Machine) & FileAttributes.ReparsePoint) != 0 ||
                File.Exists(next) && (File.GetAttributes(next) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Путь агента мониторинга перенаправлен.");
            File.Copy(Application.ExecutablePath, next, true);
            bool active = IsRunning();
            if (active) ServiceManagement.Execute(ServiceName, "stop", "none");
            try
            {
                Sc("config " + ServiceName + " binPath= " + Quote(Quote(next) + " --monitor-service"));
                if (active) ServiceManagement.Execute(ServiceName, "start", "none");
            }
            catch
            {
                Sc("config " + ServiceName + " binPath= " + Quote(Quote(oldAgent) + " --monitor-service"));
                if (active && !IsRunning()) ServiceManagement.Execute(ServiceName, "start", "none");
                throw;
            }
        }

        private static void Sc(string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments)
            {
                UseShellExecute = false, CreateNoWindow = true
            }))
            {
                if (!process.WaitForExit(15000) || process.ExitCode != 0)
                    throw new InvalidOperationException("Windows не зарегистрировала службу мониторинга.");
            }
        }

        internal static void Log(bool machine, string message)
        {
            string dir = DirectoryFor(machine);
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "events.log");
            if (File.Exists(file) && new FileInfo(file).Length > 512 * 1024)
            {
                string archived = file + ".previous";
                if (File.Exists(archived)) File.Delete(archived);
                File.Move(file, archived);
            }
            File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " +
                message.Replace('\r', ' ').Replace('\n', ' ') + Environment.NewLine);
        }

        internal static string ReadJournal(bool machine)
        {
            var folder = DirectoryFor(machine);
            var archived = ReadJournalFile(Path.Combine(folder, "events.log.previous"));
            var current = ReadJournalFile(Path.Combine(folder, "events.log"));
            var text = archived + current;
            return text.Length == 0 ? "Событий пока нет." : FormatJournal(text);
        }

        private static string ReadJournalFile(string path)
        {
            try
            {
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(input))
                    return reader.ReadToEnd();
            }
            catch (FileNotFoundException) { return String.Empty; }
            catch (DirectoryNotFoundException) { return String.Empty; }
        }

        internal static string FormatJournal(string text)
        {
            var result = new StringBuilder(text.Length);
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    int separator = line.Length > 21 && line[19] == ' ' && line[20] == ' '
                        ? line.IndexOf(": ", 21, StringComparison.Ordinal) : -1;
                    string caption = separator < 0 ? null : JournalHealthCaption(line.Substring(separator + 2), null);
                    if (caption == null) result.AppendLine(line);
                    else result.Append(line, 0, separator + 2).Append(caption).AppendLine(".");
                }
            }
            return result.ToString();
        }

        private static string JournalHealthCaption(string health, bool? registered)
        {
            switch (health)
            {
                case "Отвечает": return "Получен штатный отклик";
                case "Остановлена": return "Windows сообщает, что служба остановлена";
                case "Нет отклика": return !registered.HasValue ? "Штатного отклика нет" :
                    registered.Value ? "Служба запущена, но штатного отклика нет" : "Процесс запущен, но штатного отклика нет";
                case "Обслуживание": return "Режим обслуживания. Автоматические проверки приостановлены";
                case "Ожидаем готовности": return !registered.HasValue ? "Ожидаем готовности" :
                    registered.Value ? "Ожидаем готовности службы" : "Ожидаем готовности процесса";
                default: return null;
            }
        }

        internal static string DescribeChange(MonitorItem item, MonitorItem previous)
        {
            string status = JournalHealthCaption(item.Health, item.Registered) ?? item.Health;
            if (previous != null && previous.Health != item.Health)
                status += " (прежнее состояние: «" + previous.Health + "»)";
            if (!String.IsNullOrWhiteSpace(item.Detail)) status += ". " + item.Detail.Trim().TrimEnd('.');
            return item.Name + ": " + status + ".";
        }

        internal static void RecordChanges(bool machine, List<MonitorItem> before, List<MonitorItem> after)
        {
            foreach (var item in after.Where(row => row.Health != "Не отслеживается"))
            {
                var previous = before.FirstOrDefault(row => row.Key == item.Key &&
                    (item.Registered || row.Pid == item.Pid && row.Started == item.Started));
                if (previous == null || previous.Health != item.Health || previous.State != item.State)
                    Log(machine, DescribeChange(item, previous));
            }
            var rules = ReadRules(machine);
            foreach (var item in before.Where(row => !row.Registered &&
                !after.Any(value => value.Key == row.Key && value.Pid == row.Pid && value.Started == row.Started)))
            {
                MonitorRule rule;
                rule = MonitorCatalog.RuleFor(rules, item.Key);
                if (rule.Enabled && !rule.Maintenance)
                    Log(machine, item.Name + ": консольный процесс завершился.");
            }
        }

        internal sealed class Report
        {
            public DateTime Time { get; set; }
            public List<MonitorItem> Items { get; set; }
            public string Error { get; set; }
        }

        internal static Report Scan(bool machine, CancellationToken token)
        {
            try
            {
                var items = MonitorCatalog.Read();
                MonitorCatalog.CheckAll(items, ReadRules(machine), token);
                return new Report { Time = DateTime.UtcNow, Items = items };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { return new Report { Time = DateTime.UtcNow, Error = error.Message }; }
        }

        private sealed class BackgroundService : ServiceBase
        {
            private readonly CancellationTokenSource stop = new CancellationTokenSource();
            private Task worker;
            private List<MonitorItem> previous = new List<MonitorItem>();
            internal BackgroundService() { ServiceName = MonitorHost.ServiceName; CanStop = true; AutoLog = false; }
            protected override void OnStart(string[] args) { worker = Task.WhenAll(Task.Run((Action)Poll), Task.Run((Action)TryBootStart)); }
            protected override void OnStop() { stop.Cancel(); if (worker != null) worker.Wait(3000); }

            private void Poll()
            {

                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        var report = Scan(true, stop.Token);
                        Write(true, "status.json", report);
                        if (report.Items != null)
                        {
                            RecordChanges(true, previous, report.Items);
                            previous = report.Items;

                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    if (stop.Token.WaitHandle.WaitOne(10000)) return;
                }
            }

            [System.Runtime.InteropServices.DllImport("kernel32.dll")]
            private static extern ulong GetTickCount64();

            private void TryBootStart()
            {
                try
                {
                    ulong uptime = GetTickCount64();
                    if (uptime > 5 * 60 * 1000) return;
                    var boot = DateTime.UtcNow.AddMilliseconds(-(double)uptime);
                    if (Math.Abs((Read<DateTime>(true, "boot.json") - boot).TotalSeconds) < 30) return;
                    Write(true, "boot.json", boot);
                    var rules = ReadRules(true);
                    foreach (var row in MonitorCatalog.Read().Where(item => item.Registered && item.State == "Stopped"))
                    {
                        if (stop.IsCancellationRequested) return;
                        var rule = MonitorCatalog.RuleFor(rules, row.Key);
                        if (!rule.Enabled || rule.Maintenance || !rule.ForceStartup) continue;
                        try
                        {
                            ServiceManagement.Execute(row.Name, "start-matching", ServiceManagement.EncodeExpectedExecutable(row.Path));
                            Log(true, row.Name + ": служба запущена при старте Windows.");
                        }
                        catch (System.ComponentModel.Win32Exception error) { Log(true, row.Name + ": " + CommandError(error.NativeErrorCode)); }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
            }
        }
    }
}