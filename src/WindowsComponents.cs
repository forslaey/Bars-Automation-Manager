using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ServiceTool
{
    internal sealed class WindowsComponent
    {
        public string Id, Name, Group;
        public string[] Features;
    }
    internal static class WindowsComponents
    {
        internal const string NetFx3 = "netfx3";
        // Exact IIS profile captured from the user's configured Windows on 20 October 2026.
        // Parent features are included; unrelated ASP.NET, FTP and authentication features are not.
        public static readonly WindowsComponent[] Profiles = {
            new WindowsComponent { Id = "iis", Name = "IIS", Group = "Компоненты для модуля «Отчёты для арендаторов»", Features = new[] {
                "IIS-WebServerRole", "IIS-WebServer", "IIS-CommonHttpFeatures", "IIS-HttpErrors", "IIS-HttpRedirect",
                "IIS-ApplicationDevelopment", "IIS-Security", "IIS-RequestFiltering", "IIS-HealthAndDiagnostics",
                "IIS-HttpLogging", "IIS-LoggingLibraries", "IIS-RequestMonitor", "IIS-HttpTracing", "IIS-Performance",
                "IIS-WebServerManagementTools", "IIS-ManagementScriptingTools", "IIS-IIS6ManagementCompatibility",
                "IIS-Metabase", "IIS-StaticContent", "IIS-DefaultDocument", "IIS-DirectoryBrowsing", "IIS-CustomLogging",
                "IIS-HttpCompressionStatic", "IIS-ManagementConsole", "IIS-ManagementService", "IIS-WMICompatibility", "IIS-LegacyScripts" } },
            new WindowsComponent { Id = "telnet", Name = "Telnet Client", Group = "Компоненты для fiLinn, piglet", Features = new[] { "TelnetClient" } },
            new WindowsComponent { Id = "tftp", Name = "TFTP Client", Group = "Компоненты для fiLinn, piglet", Features = new[] { "TFTP" } },
            new WindowsComponent { Id = NetFx3, Name = ".NET Framework 3.5", Group = "Компоненты для DevExpress 8.2", Features = new[] { "NetFx3" } }
        };
        internal static string[] Resolve(string ids)
        {
            var selected = (ids ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (selected.Length == 0 || selected.Distinct().Count() != selected.Length || selected.Any(id => !Profiles.Any(p => p.Id == id)))
                throw new InvalidDataException("Неизвестный набор компонентов Windows");
            return Profiles.Where(p => selected.Contains(p.Id)).SelectMany(p => p.Features).Distinct().ToArray();
        }
        internal static string PowerShellPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? @"Sysnative\WindowsPowerShell\v1.0\powershell.exe" : @"System32\WindowsPowerShell\v1.0\powershell.exe"); }
        }
        internal static string QueryScript()
        {
            return "$ErrorActionPreference='Stop'; Get-WindowsOptionalFeature -Online | Where-Object { $_.FeatureName -like 'IIS-*' -or $_.FeatureName -in 'TelnetClient','TFTP','NetFx3' } | ForEach-Object { $_.FeatureName + '=' + $_.State.ToString() }";
        }
        internal const string RestartMarker = "BARS_RESTART_REQUIRED";
        private static string FeatureList(string ids)
        {
            return "@(" + String.Join(",", Resolve(ids).Select(n => "'" + n + "'")) + ")";
        }
        internal static string EnableScript(string ids, string source = "")
        { return EnableScriptCore(ids, source, false); }

        internal static string EnableLocalScript(string ids, string source = "")
        { return EnableScriptCore(ids, source, true); }

        private static string EnableScriptCore(string ids, string source, bool localOnly)
        {
            string offline = localOnly ? " -LimitAccess" : "";
            if (!String.IsNullOrEmpty(source))
            {
                if (ids != NetFx3) throw new InvalidDataException("Локальный источник выбирается только для .NET Framework 3.5.");
                source = Path.GetFullPath(source);
                if (!Directory.Exists(source) || Directory.GetFiles(source, "*netfx3*ondemand*.cab").Length == 0)
                    throw new DirectoryNotFoundException("В выбранной папке нет CAB для .NET Framework 3.5. Выбери sources\\sxs с установочного носителя этой версии Windows.");
                offline = " -Source '" + source.Replace("'", "''") + "' -LimitAccess";
            }
            return "$ErrorActionPreference='Stop'; $r=Enable-WindowsOptionalFeature -Online -FeatureName " + FeatureList(ids) +
                " -All -NoRestart" + offline + "; if(@($r | Where-Object { $_.RestartNeeded -eq $true }).Count -gt 0){'" + RestartMarker + "'}";
        }
        // Disable-WindowsOptionalFeature has no -All parameter; use the exact profile.
        // -NoRestart keeps Windows servicing under the operator's control.
        internal static string DisableScript(string ids)
        {
            return "$ErrorActionPreference='Stop'; $r=Disable-WindowsOptionalFeature -Online -FeatureName " + FeatureList(ids) +
                " -NoRestart; if(@($r | Where-Object { $_.RestartNeeded -eq $true }).Count -gt 0){'" + RestartMarker + "'}";
        }
        // Groups are described for the UI; the underlying profile array keeps stable indices.
        internal static readonly string[] GroupOrder = { "Компоненты для fiLinn, piglet", "Компоненты для модуля «Отчёты для арендаторов»", "Компоненты для DevExpress 8.2" };
        internal static WindowsComponent[] InGroup(string group)
        {
            return Profiles.Where(p => p.Group == group).ToArray();
        }
        // Read both pipes concurrently: DISM/PowerShell cannot deadlock on a full error pipe.
        // Windows servicing is allowed to finish; killing TrustedInstaller is never attempted.
        internal static LibraryInstallResult Run(string script, Action<string> progress, bool cancellableRead=false, string workingMessage="Windows обрабатывает запрос. Дождись завершения…",
            bool cooperativeCancellation = false)
        {
            // Only a small bootstrap goes on the command line. The real script
            // travels as ASCII base64 on stdin, without a temporary script file.
            const string bootstrap = "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding($false);$ErrorActionPreference='Stop';try{$inputReader=New-Object IO.StreamReader([Console]::OpenStandardInput(),[Text.Encoding]::UTF8,$true);$raw=$inputReader.ReadToEnd();$raw=$raw.Trim([char[]]@([char]0xFEFF,[char]0xFFFE,[char]0,[char]13,[char]10,[char]32));$bytes=[Convert]::FromBase64String($raw);$s=[Text.Encoding]::Unicode.GetString($bytes); & ([scriptblock]::Create($s))}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}";
            var start = new ProcessStartInfo(PowerShellPath, "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap))) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            // A Windows PowerShell child may inherit a PowerShell 7 module path.
            string windowsModules = Path.Combine(Path.GetDirectoryName(PowerShellPath), "Modules");
            start.EnvironmentVariables["PSModulePath"] = windowsModules + Path.PathSeparator + start.EnvironmentVariables["PSModulePath"];
            // Explicit UTF-8 on the child streams, independent of the machine's ANSI/OEM code page.
            string eventName = "Local\\BARS.Settings.Cancel." + Guid.NewGuid().ToString("N");
            start.EnvironmentVariables["BARS_SETTINGS_CANCEL"] = cooperativeCancellation ? eventName : "";
            using (var stop = cooperativeCancellation ? new System.Threading.EventWaitHandle(false,
                System.Threading.EventResetMode.ManualReset, eventName) : null)
            using (var process = Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
                process.StandardInput.Flush();
                byte[] payload=Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.Unicode.GetBytes("[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding($false); $ProgressPreference='SilentlyContinue'; " + script)));
                process.StandardInput.BaseStream.Write(payload,0,payload.Length);
                process.StandardInput.BaseStream.Flush();
                process.StandardInput.Close();
                var reportDelay = Stopwatch.StartNew();
                while (!process.WaitForExit(cancellableRead || cooperativeCancellation ? 100 : 1000))
                {
                    if (stop != null && LibraryCancellation.Requested) stop.Set();
                    if(cancellableRead&&LibraryCancellation.Requested)
                    {
                        try{process.Kill();}catch(InvalidOperationException){}
                        process.WaitForExit();throw new OperationCanceledException("Проверка настроек отменена");
                    }
                    if(!cancellableRead && progress != null && reportDelay.ElapsedMilliseconds >= 1000)
                    {
                        progress(workingMessage);
                        reportDelay.Restart();
                    }
                }
                if(cancellableRead || cooperativeCancellation)LibraryCancellation.Check();
                string text = output.GetAwaiter().GetResult(), error = errors.GetAwaiter().GetResult();
                if (process.ExitCode != 0) throw new InvalidOperationException(String.IsNullOrWhiteSpace(error) ? "Ошибка Windows: " + process.ExitCode : error.Trim());
                return new LibraryInstallResult { ExitCode = text.Contains("BARS_RESTART_REQUIRED") ? 3010 : 0, Message = text.Trim(), State = LibraryState.Unknown };
            }
        }
        internal static Dictionary<string, string> Parse(string text)
        {
            var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            { int i = line.IndexOf('='); if (i > 0) states[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim(); }
            return states;
        }
        internal enum ComponentState { Unknown, Missing, Partial, Installed, Pending, Unavailable }
        internal static ComponentState Classify(WindowsComponent profile, IDictionary<string, string> states)
        {
            if (states == null || states.Count == 0) return ComponentState.Unknown;
            if (profile.Features.Any(f => !states.ContainsKey(f))) return ComponentState.Unavailable;
            if (profile.Features.Any(f => states[f].IndexOf("Pending", StringComparison.OrdinalIgnoreCase) >= 0)) return ComponentState.Pending;
            int enabled = profile.Features.Count(f => states[f] == "Enabled");
            if (enabled == profile.Features.Length) return ComponentState.Installed;
            if (profile.Features.Any(f => states[f] != "Enabled" && states[f] != "Disabled" && states[f] != "DisabledWithPayloadRemoved" && states[f] != "Removed")) return ComponentState.Unknown;
            return enabled == 0 ? ComponentState.Missing : ComponentState.Partial;
        }
        internal static string Status(WindowsComponent profile, IDictionary<string, string> states)
        {
            if (profile.Features.Any(f => !states.ContainsKey(f))) return "Недоступно в этой Windows";
            if (profile.Features.Any(f => states[f].IndexOf("Pending", StringComparison.OrdinalIgnoreCase) >= 0)) return "Ожидает перезагрузки";
            int enabled = profile.Features.Count(f => states[f] == "Enabled");
            if (enabled == profile.Features.Length) return "Установлено";
            if (profile.Features.Any(f => states[f] != "Enabled" && states[f] != "Disabled" && states[f] != "DisabledWithPayloadRemoved" && states[f] != "Removed")) return "Нужна проверка";
            return enabled == 0 ? "Не установлено" : "Частично: " + enabled + " из " + profile.Features.Length;
        }
    }
    internal static class ManagerSystemActions
    {
        internal static bool IsReadOnly(string action, string data)
        {
            return action == "features-query" || action == "software-query" ||
                action == "initial-settings" && data != null && data.StartsWith("query:", StringComparison.Ordinal);
        }
        internal static bool Known(string action) { return action == SberbankRegistration.Action || action == TenantHostsSettings.Action || action == SqlBackupSchedule.Action || action == "initial-settings" || action == "wallpaper-apply" || action == "features-query" || action == "features-enable" || action == "features-disable" || action == "tools-deploy" || action == "tools-deploy-selected" || action == "tools-remove" || action == "system-restart" || action == "software-install" || action == "software-query" || action == "software-remove" || action == "software-access" || action == "anydesk-reset-profile"; }
        internal static LibraryInstallResult Execute(string action, string data, string path, Action<string> progress)
        {
            if (!Known(action)) throw new InvalidDataException("Неизвестное действие менеджера");
            LibraryCancellation.Check();
            if (action == TenantHostsSettings.Action) return TenantHostsSettings.Run(data, path, progress);
            if (action == SqlBackupSchedule.Action) return SqlBackupSchedule.RegisterElevated(data, path);
            if (IsReadOnly(action, data))
            {
                if (action == "initial-settings") return InitialSystemSettings.Run(data, progress);
                if (action == "features-query") return WindowsComponents.Run(WindowsComponents.QueryScript(), progress, cancellableRead: true);
                return new LibraryInstallResult { ExitCode = 0, State = LibraryState.Unknown, Message = SoftwareDetection.Query(data) };
            }
            using (var gate = new Mutex(false, @"Global\BARS.Library.Installation"))
            {
                bool acquired; try { acquired = gate.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new InvalidOperationException("Другая операция менеджера ещё выполняется");
                try
                {
                    if (action == SberbankRegistration.Action) return SberbankRegistration.Run(path, progress);
                    if (action == "initial-settings") return InitialSystemSettings.Run(data,progress);
                    if (action == "wallpaper-apply") return WallpaperProfiles.ApplyPreparedImage(path, data);
                    if (action == "software-remove") return SoftwareMaintenance.Remove(data,progress,path);
                    if (action == "software-access") return SoftwareMaintenance.ConfigureAccess(data,progress);
                    if (action == "anydesk-reset-profile" && path == "") return AnyDeskProfileReset.Run(data, progress);
                    if (action == "software-install") return SoftwareInstaller.Install(data,path,progress);
                    if (action == "features-enable") return WindowsComponents.Run(WindowsComponents.EnableScript(data, path), progress);
                    if (action == "features-disable") return WindowsComponents.Run(WindowsComponents.DisableScript(data), progress);
                    if (action == "tools-remove") {ToolsDeployment.Remove(path,data,progress);return new LibraryInstallResult {ExitCode=0,State=LibraryState.Missing,Message="Утилиты удалены"};}
                    if(action=="tools-deploy-selected")
                    {
                        var request=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<ToolCopyRequest>(data);
                        if(request==null||request.Packages==null||request.Packages.Length==0)throw new IOException("Не выбраны наборы утилит.");
                        ToolsDeployment.CopyToTarget(request.Source,path,progress,()=>LibraryCancellation.Requested,new HashSet<string>(request.Packages,StringComparer.OrdinalIgnoreCase),request.ExcludedDirectories);
                        return new LibraryInstallResult{ExitCode=0,Message="Утилиты скопированы",State=LibraryState.Installed};
                    }
                    if (action == "tools-deploy") { ToolsDeployment.CopyToTarget(data, path, progress, () => LibraryCancellation.Requested); return new LibraryInstallResult { ExitCode = 0, Message = "Утилиты скопированы", State = LibraryState.Installed }; }
                    if (data != "restart-confirmed" || path != "") throw new InvalidDataException("Перезагрузка не подтверждена");
                    var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0") { UseShellExecute = false, CreateNoWindow = true };
                    using (var process = Process.Start(start)) { process.WaitForExit(); if (process.ExitCode != 0) throw new InvalidOperationException("Windows не приняла запрос перезагрузки: " + process.ExitCode); }
                    return new LibraryInstallResult { ExitCode = 0, Message = "Запрошена перезагрузка Windows", State = LibraryState.Unknown };
                }
                finally { gate.ReleaseMutex(); }
            }
        }
    }
}
