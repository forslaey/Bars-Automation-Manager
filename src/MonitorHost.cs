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
        internal const int RemovalIncomplete = 20001;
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
            if (code == RemovalIncomplete) return "Службы мониторинга уже нет, но очистка общих файлов или автозапуска не завершена. Повтори удаление службы.\r\n" + Machine;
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

        internal static void RequireSeparateManagerForCleanup()
        {
            if (Environment.GetCommandLineArgs().Skip(1).Any(arg => arg == "--monitor-tray"))
                throw new InvalidOperationException("Открой управление запуском из основного Менеджера Барс. Это окно работает внутри процесса, который нужно завершить.");
        }

        internal static string CloseProcess()
        {
            RequireSeparateManagerForCleanup();
            if (!CanRunProcess())
                throw new InvalidOperationException("Не подтверждено отсутствие службы мониторинга. Для удаления службы и её автозапуска используй «Удалить службу».");
            bool wasRunning = ProcessTrayRunning();
            RemoveStartupRegistrations(Registry.CurrentUser);
            if (wasRunning) StopTrayAndWait(false);
            try { CleanupFiles(false); }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                throw new IOException("Процесс мониторинга не запущен. Пользовательский автозапуск очищен, но остались файлы мониторинга.\r\n" + error.Message, error);
            }
            return wasRunning ? "Процесс мониторинга завершён. Пользовательский автозапуск и файлы очищены." :
                "Процесс мониторинга уже не запущен. Пользовательский автозапуск и файлы очищены.";
        }

        internal static bool IsMonitorStartup(string name, string command)
        {
            string path;
            Version legacyVersion;
            string legacyName = name ?? String.Empty;
            if (legacyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) legacyName = legacyName.Substring(0, legacyName.Length - 4);
            return String.Equals(name, ServiceName, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(name, ServiceName + ".Tray", StringComparison.OrdinalIgnoreCase) ||
                (legacyName.StartsWith(ServiceName + ".", StringComparison.OrdinalIgnoreCase) &&
                    Version.TryParse(legacyName.Substring(ServiceName.Length + 1), out legacyVersion)) ||
                (ExecutablePaths.TryGetExecutable(command, out path) && (IsAgentPath(path, false) || IsAgentPath(path, true)));
        }

        internal static void RemoveStartupRegistrations(RegistryKey root)
        {
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in new[] { RunKey, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
            using (var run = root.OpenSubKey(key, true))
            {
                if (run == null) continue;
                foreach (string name in run.GetValueNames())
                    if (IsMonitorStartup(name, run.GetValue(name) as string))
                    {
                        run.DeleteValue(name, false);
                        removed.Add(name);
                    }
            }
            foreach (string branch in new[] { "Run", "Run32" })
            using (var approved = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + branch, true))
                if (approved != null)
                    foreach (string name in approved.GetValueNames())
                        if (removed.Contains(name) || IsMonitorStartup(name, null)) approved.DeleteValue(name, false);
        }

        private static void CleanupFiles(bool machine)
        {
            string directory = DirectoryFor(machine);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(directory); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Папка мониторинга перенаправлена. Очистка остановлена.");
            foreach (string file in Directory.GetFiles(directory))
                if (IsAgentPath(file, machine) || new[] { "rules.json", "status.json", "stop.json", "stop-service-tray.json", "boot.json", "events.log", "events.log.previous" }
                    .Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)) DeleteMonitorFile(file);
            if (Directory.GetFileSystemEntries(directory).Length == 0) Directory.Delete(directory, false);
        }

        internal static void DeleteMonitorFile(string file)
        {
            // The tray mutex is released before Windows unmaps the executable image.
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                try { File.Delete(file); return; }
                catch (Exception error)
                {
                    int code = error.HResult & 0xffff;
                    bool retry = error is UnauthorizedAccessException || (error is IOException && (code == 32 || code == 33));
                    if (!retry || elapsed.ElapsedMilliseconds >= 2500) throw;
                    Thread.Sleep(100);
                }
            }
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
            RemoveStartupRegistrations(Registry.CurrentUser);
            if (ServiceTrayRunning()) StopTrayAndWait(true);
            if (ProcessTrayRunning()) StopTrayAndWait(false);
            CleanupFiles(false);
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
            if (command == "remove")
            {
                if (existing != null)
                {
                    try { ServiceManagement.Execute(ServiceName, "delete-matching", ServiceManagement.EncodeExpectedExecutable(oldAgent)); }
                    catch (System.ComponentModel.Win32Exception error)
                    {
                        if (error.NativeErrorCode != 1060 && error.NativeErrorCode != 1072) throw;
                    }
                }
                var elapsed = Stopwatch.StartNew();
                while (!CanRunProcess())
                {
                    if (elapsed.ElapsedMilliseconds >= 5000) throw new System.ComponentModel.Win32Exception(1072);
                    Thread.Sleep(100);
                }
                try
                {
                    if (ServiceTrayRunning()) StopTrayAndWait(true);
                    RemoveStartupRegistrations(Registry.LocalMachine);
                    CleanupFiles(true);
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                    Console.Error.WriteLine(error.Message);
                    throw new System.ComponentModel.Win32Exception(RemovalIncomplete);
                }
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
            ApplicationJournal.Event("Фоновый мониторинг", "monitor.background", message, machine ? "mode=service" : "mode=tray");
        }

        internal static string ReadJournal(bool machine)
        {
            var folder = DirectoryFor(machine);
            var text = new StringBuilder(ReadJournalFile(Path.Combine(folder, "events.log.previous")))
                .Append(ReadJournalFile(Path.Combine(folder, "events.log")));
            if (ApplicationJournal.Current != null) ApplicationJournal.Current.Flush();
            string history = Path.Combine(ApplicationJournal.Root, "Журналы", "Фоновый мониторинг");
            AppendJournalHistory(text, history);
            if (machine)
            {
                string systemHistory = Path.Combine(Environment.SystemDirectory, "config", "systemprofile", "AppData",
                    "Local", "BARS", "Менеджер автоматизации Барс", "logs", "Журналы", "Фоновый мониторинг");
                if (!String.Equals(history, systemHistory, StringComparison.OrdinalIgnoreCase)) AppendJournalHistory(text, systemHistory);
            }
            return text.Length == 0 ? "Событий пока нет." : FormatJournal(text.ToString());
        }

        private static void AppendJournalHistory(StringBuilder text, string history)
        {
            try
            {
                foreach (string day in Directory.EnumerateDirectories(history).OrderByDescending(path => path, StringComparer.Ordinal).Take(2).Reverse())
                    foreach (string file in Directory.EnumerateFiles(day, "*.txt").OrderByDescending(path => path, StringComparer.Ordinal).Take(4).Reverse())
                        text.Append(ReadJournalFile(file, 256 * 1024));
            }
            catch (DirectoryNotFoundException) { }
            catch (UnauthorizedAccessException) { text.AppendLine("Windows отказала в доступе к истории фонового мониторинга."); }
        }

        private static string ReadJournalFile(string path, int maxBytes = int.MaxValue)
        {
            try
            {
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (input.Length > maxBytes)
                    {
                        input.Seek(-maxBytes, SeekOrigin.End);
                        int value;
                        while ((value = input.ReadByte()) != -1 && value != '\n') { }
                    }
                    using (var reader = new StreamReader(input))
                        return reader.ReadToEnd();
                }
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
                    line = LegacyEventPrefix.Replace(line, "${time}  ");
                    int separator = line.Length > 21 && line[19] == ' ' && line[20] == ' '
                        ? line.IndexOf(": ", 21, StringComparison.Ordinal) : -1;
                    string caption = separator < 0 ? null : JournalHealthCaption(line.Substring(separator + 2), null);
                    if (caption == null) result.AppendLine(line);
                    else result.Append(line, 0, separator + 2).Append(caption).AppendLine(".");
                }
            }
            return result.ToString();
        }

        // 1.11.96 also wrote the internal event and operation IDs to the user history.
        private static readonly System.Text.RegularExpressions.Regex LegacyEventPrefix =
            new System.Text.RegularExpressions.Regex(@"^(?<time>\d{2}:\d{2}:\d{2})\.\d{3}  #\d+(?: \[[0-9a-f]{12}\])?  ");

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

        internal static string DescribeChange(MonitorItem item, MonitorItem previous, bool includeDetail = true)
        {
            string status = JournalHealthCaption(item.Health, item.Registered) ?? item.Health;
            if (previous != null && previous.Health != item.Health)
                status += " (прежнее состояние: «" + previous.Health + "»)";
            if (includeDetail && !String.IsNullOrWhiteSpace(item.Detail)) status += ". " + item.Detail.Trim().TrimEnd('.');
            return item.Name + ": " + status + ".";
        }

        internal static void RecordChanges(bool machine, List<MonitorItem> before, List<MonitorItem> after)
        {
            var previousByKey = before.ToLookup(row=>row.Key);
            var previousByProcess = before.ToLookup(row=>new { row.Key, row.Pid, row.Started });
            var current = after.ToLookup(row=>new { row.Key, row.Pid, row.Started });
            foreach (var item in after.Where(row => row.Health != "Не отслеживается"))
            {
                var previous = item.Registered ? previousByKey[item.Key].FirstOrDefault() :
                    previousByProcess[new { item.Key, item.Pid, item.Started }].FirstOrDefault();
                if (previous == null || previous.Health != item.Health || previous.State != item.State)
                    ApplicationJournal.Event("Фоновый мониторинг", "monitor.background", DescribeChange(item, previous, false),
                        (machine ? "mode=service" : "mode=tray") + " | PID=" + item.Pid + " | " + item.Detail);
            }
            var rules = ReadRules(machine);
            foreach (var item in before.Where(row => !row.Registered &&
                !current.Contains(new { row.Key, row.Pid, row.Started })))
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
            public string Warning { get; set; }
            public bool AccessDenied { get; set; }
        }

        internal static bool IsAccessDenied(Exception error)
        {
            var native = error as System.ComponentModel.Win32Exception;
            return error is UnauthorizedAccessException || error is System.Security.SecurityException ||
                native != null && native.NativeErrorCode == 5;
        }

        internal static Report Scan(bool machine, CancellationToken token)
        {
            try
            {
                string warning;
                bool accessDenied;
                var items = MonitorCatalog.Read(out warning, out accessDenied);
                MonitorCatalog.CheckAll(items, ReadRules(machine), token, warning);
                return new Report { Time = DateTime.UtcNow, Items = items, Warning = warning,
                    AccessDenied = accessDenied || items.Any(row => row.Health == "Нет доступа к проверке") };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { return new Report { Time = DateTime.UtcNow, Error = error.Message, AccessDenied = IsAccessDenied(error) }; }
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
                        if (report.Items != null && report.Warning == null)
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
