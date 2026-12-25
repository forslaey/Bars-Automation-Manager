using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal sealed class MonitorItem
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public uint Pid { get; set; }
        public long Started { get; set; }
        public string State { get; set; }
        public string Health { get; set; }
        public string Detail { get; set; }
        public bool Registered { get; set; }
        internal string Kind
        {
            get { return Registered ? (NssmServiceProcess.IsWrapper(Path) ? "Служба NSSM" : "Служба Windows")
                : RemovalProcesses.Kind(Pid,Started,Path); }
        }
        public bool CanRestart { get; set; }
        internal ServiceEntry Registration;
        internal int SharedProcessCount;
    }

    internal sealed class MonitorRule
    {
        public bool Enabled { get; set; }
        public bool Maintenance { get; set; }
        public bool ForceStartup { get; set; }
    }

    internal static class MonitorCatalog
    {
        private static readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Bars.Access.Service", "Bars.AccessControllers.Agent.Service", "Bars.AdvancePayment.Service",
            "Bars.CheckPrinting.Service", "Bars.CustomReport", "Bars.DiscountCardsImport",
            "Bars.InfoTerminal.Service", "Bars.Integrations.PMS.Service", "Bars.Jackpot", "Bars.Kinematika",
            "Bars.Lease.Reservation.Service", "Bars.LegalEntityCabinet.Service", "Bars.Loyalty.Service",
            "Bars.Mobile.CashDesk.Service", "Bars.MobilePass.Service", "Bars.MobileService",
            "Bars.NodeSynchronization.Service", "Bars.PaymentProcessing.Service", "Bars.PlaceSelection.Service",
            "Bars.StatsProvider.Service", "Bars.Terminal.Service", "Bars.Trainers.Service",
            "Bars.TrainersMonitorWeb.Service", "Bars.Wristbands.Service", "Bars.ZoneMonitorWeb.Service",
            "BServer", "CamCapture", "DKLinkMark", "HttpService", "Bars.WebStore", "Bars.WebStore.Service",
            "DK.Banking.Agent", "DK.License.Service.Host", "DK.Fiscalisation.Agent", "DK.CardReading.Agent"
        };

        internal static bool Known(string name)
        {
            return !String.IsNullOrEmpty(name) && !ServiceDiagnosticRoutes.IsExcluded(name) &&
                (Names.Contains(name) || ServiceDiagnosticRoutes.Find(name) != null ||
                 (name.StartsWith("Bars.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("DK.", StringComparison.OrdinalIgnoreCase)) &&
                 name.Split('.').Any(part => part.Equals("Service", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("Agent", StringComparison.OrdinalIgnoreCase)) &&
                 name.IndexOf(".Configurator", StringComparison.OrdinalIgnoreCase) < 0);
        }

        internal static List<MonitorItem> Read()
        {
            string warning;
            var rows = Read(out warning);
            if (warning != null) throw new IOException(warning);
            return rows;
        }

        internal static List<MonitorItem> Read(out string warning)
        {
            bool accessDenied;
            return Read(out warning, out accessDenied);
        }

        internal static List<MonitorItem> Read(out string warning, out bool accessDenied)
        {
            var snapshot = ServiceCatalog.ReadSnapshot();
            warning = snapshot.Complete ? null : snapshot.Warning;
            accessDenied = snapshot.Entries.Any(entry => entry.ConfigurationAccessDenied && Known(entry.Name));
            var result = new List<MonitorItem>();
            var registeredPids = new HashSet<uint>(snapshot.Entries.Where(row => row.ProcessId != 0).Select(row => row.ProcessId));
            var owners = snapshot.Entries.ToLookup(row => row.ProcessId);
            foreach (var row in snapshot.Entries)
            {
                string exe;
                if (!ExecutablePaths.TryGetExecutable(row.BinaryPath, out exe) || ServiceDiagnosticRoutes.IsExcluded(exe) ||
                    ServiceDiagnosticRoutes.IsExcluded(row.Name) ||
                    !(Known(row.Name) || Known(System.IO.Path.GetFileNameWithoutExtension(exe)))) continue;
                if (row.ProcessId != 0 && owners[row.ProcessId].Count() == 1 && NssmServiceProcess.IsWrapper(exe))
                {
                    try
                    {
                        string application = NssmServiceProcess.ReadApplication(row.Name);
                        registeredPids.UnionWith(NssmServiceProcess.FindChildren(row.ProcessId, application));
                    }
                    catch (UnauthorizedAccessException) { accessDenied = true; }
                    catch (System.Security.SecurityException) { accessDenied = true; }
                    catch (Win32Exception error) { if (error.NativeErrorCode == 5) accessDenied = true; }
                    catch (IOException) { }
                    catch (ArgumentException) { }
                }
                result.Add(new MonitorItem { Key = "service:" + row.Name, Name = row.Name, Path = exe,
                    Pid = row.ProcessId, Started = ProcessStart(row.ProcessId), State = row.State, Registered = true, Registration = row, SharedProcessCount = owners[row.ProcessId].Count(), CanRestart = row.CanStop && row.StartMode != "Disabled" });
            }
            foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    uint pid = (uint)process.Id;
                    if (registeredPids.Contains(pid) || !Known(process.ProcessName)) continue;
                    string path = process.MainModule.FileName;
                    if (!Known(System.IO.Path.GetFileNameWithoutExtension(path))) continue;
                    result.Add(new MonitorItem { Key = "process:" + path, Name = process.ProcessName, Path = path,
                        Pid = pid, Started = process.StartTime.ToUniversalTime().Ticks, State = "Running" });
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                catch (NotSupportedException) { }
            }
            return result.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Pid).ToList();
        }

        internal const int StartupGraceSeconds = 60;
        private const string DefaultRuleKey = "$default";

        internal static void SetTrackingForAll(IDictionary<string, MonitorRule> rules, bool enabled)
        {
            foreach (var rule in rules.Values) rule.Enabled = enabled;
            rules[DefaultRuleKey] = new MonitorRule { Enabled = enabled };
        }

        internal static MonitorRule RuleFor(IDictionary<string, MonitorRule> rules, string key)
        {
            MonitorRule rule;
            if (rules.TryGetValue(key, out rule)) return rule;
            return new MonitorRule { Enabled = !rules.TryGetValue(DefaultRuleKey, out rule) || rule.Enabled };
        }

        private static long ProcessStart(uint pid)
        {
            if (pid == 0) return 0;
            try { using (var process = Process.GetProcessById((int)pid)) return process.StartTime.ToUniversalTime().Ticks; }
            catch (ArgumentException) { return 0; }
            catch (InvalidOperationException) { return 0; }
            catch (Win32Exception) { return 0; }
        }

        internal static async Task<MonitorItem> WaitAfterRestart(string key, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            MonitorItem latest = null;
            do
            {
                token.ThrowIfCancellationRequested();
                latest = Read().FirstOrDefault(item => item.Key == key);
                if (latest != null)
                {
                    Check(latest, new MonitorRule { Enabled = true }, token, applyGrace: false);
                    if (latest.Health == "Отвечает" || latest.Health == "Есть замечания") return latest;
                }
                var remaining = TimeSpan.FromSeconds(StartupGraceSeconds) - watch.Elapsed;
                if (remaining <= TimeSpan.Zero) break;
                await Task.Delay(remaining < TimeSpan.FromSeconds(3) ? remaining : TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
            } while (watch.Elapsed.TotalSeconds < StartupGraceSeconds);
            return latest;
        }

        internal static void Check(MonitorItem row, MonitorRule rule, CancellationToken token, bool applyGrace = true, ServiceEndpointBatch batch = null, string catalogWarning = null)
        {
            row.Health = "Не отслеживается";
            row.Detail = null;
            if (rule == null || !rule.Enabled) return;
            if (rule.Maintenance) { row.Health = "Обслуживание"; return; }
            if (row.Pid == 0 || row.State != "Running") { row.Health = row.State == "Stopped" ? "Остановлена" : "Переходное состояние"; return; }
            if (catalogWarning != null)
            {
                row.Health = "Проверка недоступна";
                row.Detail = catalogWarning;
                return;
            }
            if (applyGrace && row.Started > 0 && DateTime.UtcNow.Ticks - row.Started < TimeSpan.FromSeconds(StartupGraceSeconds).Ticks)
            { row.Health = "Ожидаем готовности"; return; }
            try
            {
                token.ThrowIfCancellationRequested();
                var endpoint = row.Registered ? (batch != null && row.Registration != null ?
                    ServiceEndpoints.InspectRegistered(row.Registration, row.SharedProcessCount, batch) : ServiceEndpoints.Inspect(row.Name)) :
                    ServiceEndpoints.InspectProcess(row.Path, row.Pid, row.Started, batch);
                if ((row.Registered ? endpoint.RegisteredPid : endpoint.Pid) != row.Pid) { row.Health = "Процесс изменился"; return; }
                string address = endpoint.Checks.FirstOrDefault();
                if (address == null)
                {
                    row.Health = endpoint.NoOwnedPort && endpoint.ConfiguredCheck != null ? "Порт не открыт" : "Адрес не подтверждён";
                    row.Detail = endpoint.Summary;
                    return;
                }
                var check = ServiceProbe.Check(address, token, 2000);
                row.Health = check.HttpsWarning ? "Есть замечания" : !check.Responded ? "Нет отклика" :
                    check.Code >= 400 || check.PingMismatch ? "Есть замечания" : "Отвечает";
                row.Detail = check.Message;
            }
            catch (OperationCanceledException) { throw; }
            catch (UnauthorizedAccessException error) { row.Health = "Нет доступа к проверке"; row.Detail = error.Message; }
            catch (System.Security.SecurityException error) { row.Health = "Нет доступа к проверке"; row.Detail = error.Message; }
            catch (IOException error) { row.Health = "Проверка недоступна"; row.Detail = error.Message; }
            catch (Win32Exception error) { row.Health = error.NativeErrorCode == 5 ? "Нет доступа к проверке" : "Проверка недоступна"; row.Detail = error.Message; }
        }

        internal static void CheckAll(List<MonitorItem> rows, IDictionary<string, MonitorRule> rules, CancellationToken token, string catalogWarning = null)
        {
            var batch = new ServiceEndpointBatch();
            Parallel.ForEach(rows, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token }, row =>
            {
                Check(row, RuleFor(rules, row.Key), token, batch: batch, catalogWarning: catalogWarning);
            });
        }
    }
}
