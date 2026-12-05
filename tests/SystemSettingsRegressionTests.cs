using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace ServiceTool
{
    internal static class SystemSettingsRegressionTests
    {
        static int count;
        static void Check(bool value,string message){if(!value)throw new Exception(message);count++;}
        static T Field<T>(object value,string name){return (T)value.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(value);}
        static void Call(object value,string name,params object[] args){value.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(value,args);}
        private sealed class FakeAttachmentPolicy : AttachmentWarningSettings.Store
        {
            internal readonly Dictionary<string, string> Values = new Dictionary<string, string>();
            internal string[] Backup;
            internal bool IgnoreWrite;

            public string ReadPolicy(string name)
            {
                string value;
                return Values.TryGetValue(name, out value) ? value : null;
            }

            public void WriteLowRisk(string value)
            {
                if (IgnoreWrite) return;
                if (value == null) Values.Remove(AttachmentWarningSettings.Low);
                else Values[AttachmentWarningSettings.Low] = value;
            }

            public string[] ReadBackup() { return Backup; }
            public void WriteBackup(string[] backup) { Backup = backup; }
        }

        private static void AttachmentWarning()
        {
            const string low = AttachmentWarningSettings.Low;
            const string medium = AttachmentWarningSettings.Medium;
            const string high = AttachmentWarningSettings.High;
            var store = new FakeAttachmentPolicy();
            Check(AttachmentWarningSettings.Query(store)["attachments.LowRisk"] == "0", "Missing policy starts with normal behavior");
            foreach (string original in new[] { null, "", ".txt;.pdf;" })
            {
                store.WriteLowRisk(original);
                AttachmentWarningSettings.Change(false, store);
                string[] backup = store.Backup;
                AttachmentWarningSettings.Change(false, store);
                Check(ReferenceEquals(backup, store.Backup) && AttachmentWarningSettings.Query(store)["attachments.LowRisk"] == "1",
                    "Apply adds one EXE token and retains the original snapshot");
                AttachmentWarningSettings.Change(true, store);
                Check(store.ReadPolicy(low) == original && store.Backup == null, "Rollback restores absent, empty and custom values exactly");
            }

            store.WriteLowRisk(".EXE;.pdf");
            AttachmentWarningSettings.Change(false, store);
            Check(store.Backup == null, "Existing third-party EXE entry is not taken over");
            foreach (string name in new[] { high, medium })
            {
                store.Values[name] = ".msi; .EXE ";
                Check(AttachmentWarningSettings.Query(store).ContainsKey("attachments.Conflict"),
                    "Configured risk list takes precedence over low risk");
                bool rejected = false;
                try { AttachmentWarningSettings.Change(false, store); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected && store.ReadPolicy(low) == ".EXE;.pdf" && store.Backup == null,
                    "Overriding policy does not cause a write");
                store.Values.Remove(name);
            }

            store.WriteLowRisk(".pdf");
            AttachmentWarningSettings.Change(false, store);
            store.Values[low] += ";.txt";
            AttachmentWarningSettings.Change(true, store);
            Check(store.ReadPolicy(low) == ".pdf;.txt", "Rollback preserves unrelated changes");

            store.IgnoreWrite = true;
            bool failed = false;
            try { AttachmentWarningSettings.Change(false, store); }
            catch (IOException) { failed = true; }
            Check(failed && store.Backup != null && AttachmentWarningSettings.Query(store)["attachments.LowRisk"] == "0",
                "Rejected write is reported and the original policy is kept");
            store.IgnoreWrite = false;
            AttachmentWarningSettings.Change(false, store);
            store.Values.Remove(low);
            AttachmentWarningSettings.Change(true, store);
            Check(store.ReadPolicy(low) == null && store.Backup == null,
                "Rollback preserves an external removal of the policy");
        }

        private sealed class FakePower : PowerSchemeSettings.SystemPower
        {
            internal Guid Current = Guid.NewGuid();
            internal readonly Dictionary<Guid, string> Plans = new Dictionary<Guid, string>();
            internal bool IgnoreActivation, FailConfiguration, RejectFirstTemplate;
            private Guid copiedFrom;
            internal int Created, Configured;
            internal FakePower() { Plans.Add(Current, "Предыдущая схема"); }
            public Guid Active() { return Current; }
            public string Name(Guid scheme) { string name; return Plans.TryGetValue(scheme, out name) ? name : null; }
            public bool Duplicate(Guid source, Guid target, out string failure)
            {
                failure = Plans.ContainsKey(source) ? null : "Шаблон недоступен.";
                if (failure != null) return false;
                Plans.Add(target, Plans[source]); Created++; copiedFrom = source;
                return true;
            }
            public void Configure(Guid target)
            {
                if (FailConfiguration) throw new IOException("Тестовая ошибка параметра");
                Plans[target] = PowerSchemeSettings.ManagedName; Configured++;
            }
            public void Activate(Guid target)
            {
                if (RejectFirstTemplate && copiedFrom == PowerSchemeSettings.Ultimate && Plans[target] == PowerSchemeSettings.ManagedName)
                    throw new System.ComponentModel.Win32Exception(87);
                if (!IgnoreActivation) Current = target;
            }
            public void Delete(Guid target) { Plans.Remove(target); }
        }

        private sealed class FakePowerBackup : KioskTouchSettings.Store
        {
            private KioskTouchSettings.Entry value = KioskTouchSettings.Entry.Missing();
            public KioskTouchSettings.Entry Read(string path, string name) { return value; }
            public void Write(string path, string name, KioskTouchSettings.Entry entry) { value = entry; }
        }

        private static void PowerPlan()
        {
            var power = new FakePower();
            var backup = new FakePowerBackup();
            Guid previous = power.Current;
            Func<string, string> run = op => PowerSchemeSettings.Execute(op, power, backup);
            Check(run("query").Contains("Backup=0"), "Read-only check does not create a backup");
            Check(run("apply").Contains("Backup=1") && power.Current != previous && power.Created == 1 && power.Configured == 1,
                "Missing Ultimate plan is created from an available template and activated");
            Guid managed = power.Current;
            power.Current = Guid.NewGuid();
            power.Plans.Add(power.Current, "Другой план");
            Check(run("apply").Contains("Maximum=1") && power.Current == managed && power.Created == 1,
                "Apply again reuses the managed plan and the original backup");
            Check(run("defaults").Contains("Backup=0") && power.Current == previous && !power.Plans.ContainsKey(managed),
                "Restore the exact previous plan and remove only the managed copy");
            var existing = Guid.NewGuid();
            power.Plans.Add(existing, "Максимальная производительность");
            power.Plans.Add(PowerSchemeSettings.Ultimate, "Ultimate Performance");
            Check(run("apply").Contains("Backup=1") && power.Current != existing && power.Created == 2 &&
                power.Plans[power.Current] == PowerSchemeSettings.ManagedName && power.Plans[existing] == "Максимальная производительность",
                "The dedicated Bars plan is created even when Ultimate Performance already exists");
            Check(run("defaults").Contains("Backup=0") && power.Current == previous && power.Plans.ContainsKey(existing),
                "Rollback leaves the owner's existing Ultimate plan intact");
            power.Plans.Remove(existing);
            power.Plans.Remove(PowerSchemeSettings.Ultimate);
            power.IgnoreActivation = true;
            bool failed = false;
            try { run("apply"); } catch (InvalidOperationException) { failed = true; }
            Check(failed && power.Current == previous && power.Plans.Count == 2 && run("query").Contains("Backup=0"),
                "Activation readback failure cleans up the plan and the backup");
            power.IgnoreActivation = false; power.FailConfiguration = true;
            failed = false;
            try { run("apply"); } catch (IOException) { failed = true; }
            Check(failed && power.Current == previous && power.Plans.Count == 2, "Configuration failure leaves no partial plan");
            power.FailConfiguration = false;
            run("apply");
            power.Plans.Remove(previous);
            failed = false;
            try { run("defaults"); } catch (InvalidOperationException) { failed = true; }
            Check(failed && run("query").Contains("Backup=1"), "Missing previous plan is reported and the backup is retained");
            var compatibility = new FakePower { RejectFirstTemplate = true };
            Guid initial = compatibility.Current;
            compatibility.Plans.Add(PowerSchemeSettings.Ultimate, "Ultimate Performance");
            var recovery = new FakePowerBackup();
            Check(PowerSchemeSettings.Execute("apply", compatibility, recovery).Contains("Maximum=1") &&
                compatibility.Current != initial && compatibility.Created == 2,
                "When Windows rejects the template personality, retry from the original active scheme");
            PowerSchemeSettings.Execute("defaults", compatibility, recovery);
            Check(compatibility.Current == initial && compatibility.Plans.Count == 2, "Fallback retains exact rollback and cleans the managed plan");

            var native = WindowsComponents.Parse(PowerSchemeSettings.Run("query").Message);
            Guid id;
            Check(Guid.TryParse(native["Active"], out id) && id != Guid.Empty && native["Scheme"].Length > 0,
                "Real Windows power API reads the active scheme and its name");
            var result = WindowsComponents.Parse("Active=" + managed);
            var readback = WindowsComponents.Parse("power.Active=" + managed + "\npower.Maximum=1\npower.Backup=1");
            Check(!SystemSettingsPresentation.Unconfirmed("power", false, result, readback).Any() &&
                SystemSettingsPresentation.Unconfirmed("power", true, result, readback).Any(),
                "Independent verification distinguishes a successful activation from incomplete rollback");
        }

        private static void EthernetPlan()
        {
            var power = new FakePower();
            var backup = new FakePowerBackup();
            Guid previous = power.Current;
            bool failRestore = true;
            int applyCalls = 0;
            Func<bool, string> ethernet = restore =>
            {
                if (restore && failRestore) throw new IOException("Подключи Ethernet.");
                if (!restore) applyCalls++;
                return restore ? "Настройки восстановлены." : "Применено.";
            };
            Func<string, string> run = op => PowerSchemeSettings.Execute(op, power, backup, ethernet);
            Check(run("apply").Contains("Ethernet=Применено.") && power.Current != previous, "Ethernet is applied with the scheme");
            Check(run("apply").Contains("Ethernet=Применено.") && applyCalls == 2, "Applying an active plan checks Ethernet again");
            bool failed = false;
            try { run("defaults"); } catch (InvalidOperationException) { failed = true; }
            Check(failed && power.Current == previous && run("query").Contains("Backup=1"),
                "Rollback restores power even if an unplugged Ethernet adapter needs another attempt");
            failRestore = false;
            Check(run("defaults").Contains("Backup=0"), "Successful Ethernet retry completes rollback");
            failed = false;
            try
            {
                PowerSchemeSettings.Execute("apply", power, backup,
                    restore => { throw new IOException("Драйвер не ответил."); });
            }
            catch (InvalidOperationException error) { failed = error.Message.Contains("Схема питания Барс активна"); }
            Check(failed && power.Current != previous && run("query").Contains("Backup=1"),
                "Ethernet apply failure preserves the confirmed plan and keeps rollback available");
            run("defaults");

            const string fixture = @"
$script:snapshot = $null
$script:selective = 'Enabled'
$script:sleep = 'Disabled'
$script:eee = '1'
$script:restarts = 0
$script:writes = 0
$script:plugged = $true
$script:driverUnavailable = $false
$script:adapter = [pscustomobject]@{ Name='LAN[0]'; HardwareInterface=$true; NdisPhysicalMedium=14; InterfaceGuid=[guid]::NewGuid(); Status='Up' }
function Test-Path { param($LiteralPath) $true }
function Get-Item {
    param($LiteralPath)
    $key = [pscustomobject]@{}
    $key | Add-Member ScriptMethod GetValueNames { if ($null -ne $script:snapshot) { 'EthernetBackup' } }
    $key | Add-Member ScriptMethod GetValue { param($name) $script:snapshot }
    $key
}
function New-ItemProperty {
    param($LiteralPath,$Name,$Value,$PropertyType,[switch]$Force)
    $script:snapshot = $Value
}
function Remove-ItemProperty { param($LiteralPath,$Name) $script:snapshot = $null }
function Get-NetAdapter {
    param([switch]$Physical)
    [pscustomobject]@{ Name='Wi-Fi'; HardwareInterface=$true; NdisPhysicalMedium=9; InterfaceGuid=[guid]::NewGuid() }
    [pscustomobject]@{ Name='Virtual'; HardwareInterface=$false; NdisPhysicalMedium=14; InterfaceGuid=[guid]::NewGuid() }
    if ($script:plugged) { $script:adapter }
}
function Get-NetAdapterPowerManagement {
    param($Name)
    if ($Name -ne 'LAN`[0`]') { throw ('Incorrect adapter: ' + $Name) }
    if ($script:driverUnavailable) { throw 'Driver unavailable' }
    [pscustomobject]@{ SelectiveSuspend=$script:selective; DeviceSleepOnDisconnect=$script:sleep }
}
function Get-NetAdapterAdvancedProperty {
    param($Name,[switch]$AllProperties)
    [pscustomobject]@{ RegistryKeyword='*EEE'; RegistryValue=@($script:eee) }
    [pscustomobject]@{ RegistryKeyword='Unknown'; RegistryValue=@('1') }
}
function Set-NetAdapterPowerManagement {
    param($InputObject,$SelectiveSuspend,$DeviceSleepOnDisconnect,[switch]$NoRestart,$Confirm)
    if (!$script:snapshot -or !$NoRestart -or $DeviceSleepOnDisconnect) { throw 'Unexpected power write' }
    $script:selective = $SelectiveSuspend
    $script:writes++
}
function Set-NetAdapterAdvancedProperty {
    param($InputObject,$RegistryValue,[switch]$NoRestart,$Confirm)
    if (!$script:snapshot -or !$NoRestart -or $InputObject.RegistryKeyword -ne '*EEE') { throw 'Unexpected advanced write' }
    $script:eee = $RegistryValue
    $script:writes++
}
function Disable-NetAdapterPowerManagement { throw 'Unexpected selective suspend retry' }
function Enable-NetAdapterPowerManagement { throw 'Unexpected selective suspend rollback' }
function Restart-NetAdapter {
    param($InputObject,$Confirm)
    if ($InputObject.InterfaceGuid -ne $script:adapter.InterfaceGuid) { throw 'Unexpected restart' }
    $script:restarts++
}
";
            string apply = "& {" + EthernetPowerSettings.Script(false) + "};";
            string restoreScript = "& {" + EthernetPowerSettings.Script(true) + "};";
            var tested = WindowsComponents.Run(fixture + apply + apply + @"
if ($script:selective -ne 'Disabled' -or $script:eee -ne '0' -or $script:writes -ne 2 -or $script:restarts -ne 1) { throw 'Unexpected apply result' }
$script:plugged = $false
$missing = $false
try {" + restoreScript + @"} catch { $missing = $_.Exception.Message.Contains('LAN[0]') }
if (!$missing -or !$script:snapshot) { throw 'Disconnected adapter backup was lost' }
$script:plugged = $true
$script:adapter.Status = 'Disconnected'
" + restoreScript + @"
if ($script:selective -ne 'Enabled' -or $script:eee -ne '1' -or $script:writes -ne 4 -or $script:restarts -ne 2 -or $script:snapshot) { throw 'Unexpected rollback result' }
$script:driverUnavailable = $true
$report = @(" + apply + @")
if ($report -notmatch 'Подключи кабель' -or $script:writes -ne 4 -or $script:snapshot) { throw 'An unavailable driver should allow a later retry without changes' }
$script:driverUnavailable = $false
$script:adapter.Status = 'Up'
$script:raw = '1'
$script:stale = 0
$script:delay = 0
$script:ignoreWrite = $false
function Start-Sleep { param($Milliseconds) $script:delay++ }
function Get-NetAdapterPowerManagement {
    param($Name)
    if ($script:stale -gt 0) {
        $script:stale--
        throw 'Adapter restarting'
    }
    [pscustomobject]@{ SelectiveSuspend='Unsupported'; DeviceSleepOnDisconnect='Disabled' }
}
function Get-NetAdapterAdvancedProperty {
    param($Name,[switch]$AllProperties)
    [pscustomobject]@{ RegistryKeyword='*SelectiveSuspend'; RegistryValue=@($script:raw) }
}
function Set-NetAdapterAdvancedProperty {
    param($InputObject,$RegistryValue,[switch]$NoRestart,$Confirm)
    if (!$NoRestart -or !$script:snapshot -or $InputObject.RegistryKeyword -ne '*SelectiveSuspend') {throw 'Incorrect driver write'}
    if (!$script:ignoreWrite) { $script:raw = $RegistryValue }
    $script:stale = 2
}
" + apply + @"
if ($script:delay -ne 2 -or $script:raw -ne '0' -or !$script:snapshot) {throw 'Delayed verification failed'}
" + restoreScript + @"
if ($script:raw -ne '1' -or $script:snapshot) {throw 'Driver keyword was not restored'}
$script:ignoreWrite = $true
try {" + apply + @" throw 'Unverified adapter accepted' }
catch { if ($_.Exception.Message -notlike '*SelectiveSuspend*Disabled*Enabled*') {throw} }
if (!$script:snapshot -or !(ConvertFrom-Json $script:snapshot).Pending) {throw 'Lost pending backup'}
function Get-NetAdapterAdvancedProperty { param($Name,[switch]$AllProperties) }
try {" + apply + @" throw 'Unobservable setting accepted on retry' }
catch { if ($_.Exception.Message -notlike '*SelectiveSuspend*драйвер не вернул значение*') {throw} }
# Both driver interfaces are available. The keyword sticks, but the effective state
# stays enabled after restart. Only the scoped power-management method changes it.
$script:snapshot = $null
$script:raw = '1'
$script:selective = 'Enabled'
$script:disableCalls = 0
$script:enableCalls = 0
$script:ignoreNative = $false
$script:adapter | Add-Member NoteProperty InterfaceDescription 'Test model'
$script:adapter | Add-Member NoteProperty DriverVersionString '1.2.3'
function Get-NetAdapterAdvancedProperty {
    param($Name,[switch]$AllProperties)
    [pscustomobject]@{ RegistryKeyword='*SelectiveSuspend'; RegistryValue=@($script:raw) }
}
function Get-NetAdapterPowerManagement {
    param($Name)
    if ($Name -ne 'LAN`[0`]') { throw 'Wrong interface name' }
    [pscustomobject]@{ InterfaceGuid=$script:adapter.InterfaceGuid; SelectiveSuspend=$script:selective; DeviceSleepOnDisconnect='Disabled' }
}
function Set-NetAdapterAdvancedProperty {
    param($InputObject,$RegistryValue,[switch]$NoRestart,$Confirm)
    if (!$script:snapshot -or !$NoRestart -or $InputObject.RegistryKeyword -ne '*SelectiveSuspend') { throw 'Wrong keyword write' }
    $script:raw = $RegistryValue
}
function Set-NetAdapterPowerManagement { param($InputObject,$SelectiveSuspend,[switch]$NoRestart,$Confirm) }
function Disable-NetAdapterPowerManagement {
    param($InputObject,[switch]$SelectiveSuspend,$Confirm,$ErrorAction)
    if (!$script:snapshot -or !$SelectiveSuspend -or $InputObject.InterfaceGuid -ne $script:adapter.InterfaceGuid) { throw 'Wrong selective disable target' }
    $script:disableCalls++
    if (!$script:ignoreNative) { $script:selective = 'Disabled' }
}
function Enable-NetAdapterPowerManagement {
    param($InputObject,[switch]$SelectiveSuspend,$Confirm,$ErrorAction)
    if (!$script:snapshot -or !$SelectiveSuspend -or $InputObject.InterfaceGuid -ne $script:adapter.InterfaceGuid) { throw 'Wrong selective restore target' }
    $script:enableCalls++
    $script:selective = 'Enabled'
}
" + apply + apply + @"
if ($script:disableCalls -ne 1 -or $script:selective -ne 'Disabled' -or $script:raw -ne '0' -or (ConvertFrom-Json $script:snapshot).Pending) { throw 'Selective suspend fallback or idempotence failed' }
" + restoreScript + @"
if ($script:enableCalls -ne 1 -or $script:selective -ne 'Enabled' -or $script:raw -ne '1' -or $script:snapshot) { throw 'Selective suspend fallback rollback failed' }
$script:ignoreNative = $true
try {" + apply + @" throw 'Persistent mismatch was accepted' }
catch { if ($_.Exception.Message -notlike '*повторной*SelectiveSuspend*Disabled*Enabled*Test model*1.2.3*') { throw } }
if ($script:disableCalls -ne 2 -or !(ConvertFrom-Json $script:snapshot).Pending -or $script:raw -ne '0') { throw 'Unbounded retry or lost backup' }
" + restoreScript + @"
if ($script:enableCalls -ne 1 -or $script:raw -ne '1' -or $script:snapshot) { throw 'Keyword was not restored after a partial apply' }
$script:raw = '0'
$script:ignoreNative = $false
" + apply + restoreScript + @"
if ($script:raw -ne '0' -or $script:selective -ne 'Enabled' -or $script:snapshot) { throw 'Independent initial values were lost' }
# A basic driver has no advanced keyword but can still expose the NDIS state.
function Get-NetAdapterAdvancedProperty { param($Name,[switch]$AllProperties) }
$script:ignoreNative = $true
$legacy = [pscustomobject]@{Id=$script:adapter.InterfaceGuid.ToString(); Name='LAN[0]'; Pending=$true; Values=@{SelectiveSuspend='Enabled'}}
$script:snapshot = ConvertTo-Json -InputObject @($legacy) -Depth 4 -Compress
$report = @(" + apply + @") -join ' '
if ($report -notlike '*LAN?0?*осталась включена*' -or $report -like '*Энергосбережение Ethernet отключено*' -or (ConvertFrom-Json $script:snapshot).Pending) { throw 'The basic driver limit must be reported accurately' }
" + restoreScript + @"
if ($script:snapshot) { throw 'Rollback with unmodified effective value retained a stale backup' }
function Set-NetAdapterPowerManagement { throw [System.NotSupportedException]::new('Driver does not implement the setting') }
function Disable-NetAdapterPowerManagement { throw [System.NotSupportedException]::new('Driver does not implement the method') }
$before = $script:restarts
$report = @(" + apply + @") -join ' '
if ($report -notlike '*осталась включена*' -or $script:restarts -ne $before) { throw 'Unsupported write restarted the adapter or failed the plan' }
" + restoreScript + @"
function Disable-NetAdapterPowerManagement { throw [UnauthorizedAccessException]::new('Access denied test') }
try {" + apply + @" throw 'Access error misclassified as unavailable' }
catch { if ($_.Exception.Message -notlike '*Access denied test*') { throw } }
if (!(ConvertFrom-Json $script:snapshot).Pending) { throw 'Lost failed-operation backup' }
" + restoreScript + @"
$before = $script:restarts
function Get-NetAdapterPowerManagement { throw [System.NotSupportedException]::new('Not supported') }
$report = @(" + apply + @") -join ' '
if ($report -notlike '*LAN?0?*не предоставил управляемых параметров*' -or $script:restarts -ne $before -or $script:snapshot) { throw 'A driver without settings must be skipped without changes' }
'ETHERNET_OK'
", delegate { });
            Check(tested.Message.EndsWith("ETHERNET_OK"), "Ethernet PowerShell preserves original values and retries a disconnected adapter");
        }

        private static void WallpaperDuringSettingsCheck()
        {
            var query = new TaskCompletionSource<LibraryInstallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requested = new List<string>();
            using (var form = new InitialSystemSettingsForm(querySettings: group =>
            {
                requested.Add(group);
                return group == null ? query.Task : Task.FromResult(new LibraryInstallResult
                    { ExitCode = 0, Message = "Domain=True\nPrivate=False\nPublic=True" });
            }))
            using (var timer = new System.Windows.Forms.Timer { Interval = 40 })
            {
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-20000, -20000);
                form.Show();
                Application.DoEvents();
                var wallpaper = Field<BrandButton>(form, "wallpaper");
                var refresh = Field<BrandButton>(form, "refresh");
                Check(wallpaper.Enabled && !refresh.Enabled, "Wallpaper is available while the opening check is running.");
                bool openedDuringCheck = false;
                var timeout = System.Diagnostics.Stopwatch.StartNew();
                timer.Tick += delegate
                {
                    var picker = Application.OpenForms.OfType<WallpaperForm>().FirstOrDefault();
                    if (picker == null && timeout.ElapsedMilliseconds < 3000) return;
                    openedDuringCheck = picker != null && !query.Task.IsCompleted;
                    timer.Stop();
                    if (picker != null) picker.Close();
                };
                timer.Start();
                wallpaper.PerformClick();
                timer.Stop();
                Check(openedDuringCheck && wallpaper.Enabled && !refresh.Enabled,
                    "The real click opens and closes the device picker while the background check is pending.");
                query.SetResult(new LibraryInstallResult { ExitCode = 1, Message = "Test response" });
                var check = Field<Task>(form, "settingsCheck");
                timeout.Restart();
                while (!check.IsCompleted && timeout.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Check(check.IsCompleted && wallpaper.Enabled && refresh.Enabled, "Both actions are available after the check.");
                var grid = Field<ServiceGrid>(form, "grid");
                grid.Rows[0].Cells[2].Value = "Previous status";
                grid.CurrentCell = grid.Rows[2].Cells[0];
                refresh.PerformClick();
                Application.DoEvents();
                Check(requested.SequenceEqual(new string[] { null, "firewall" }),
                    "The opening scan requests all settings and manual refresh queries only the selected group.");
                Check(Convert.ToString(grid.Rows[0].Cells[2].Value) == "Previous status" &&
                    Convert.ToString(grid.Rows[2].Cells[2].Value).Contains("отключено"),
                    "Single-group verification updates only the selected row.");
                Call(form, "Lock", true);
                Check(!wallpaper.Enabled, "Wallpaper is unavailable during a system change.");
                form.Close();
                Check(form.IsDisposed, "Close cancels the queued work and returns without waiting for a running write.");
            }
        }

        [STAThread] static int Main()
        {
            try
            {
                // Real Windows PowerShell 5.1 process, but no system-setting commands.
                string large="#"+new string('x',100000)+"\r\n'Проверка длинного сценария выполнена'";
                Check(WindowsComponents.Run(large,delegate{}).Message.Contains("Проверка длинного сценария выполнена"),"Large stdin script and Cyrillic output");
                bool rejected=false;try{WindowsComponents.Run("throw 'Тестовая ошибка'",delegate{});}catch(InvalidOperationException ex){rejected=ex.Message.Contains("Тестовая ошибка");}Check(rejected,"Readable Cyrillic error propagated");
                Check(WindowsComponents.Run("'BARS_RESTART_REQUIRED'",delegate{}).ExitCode==3010,"Restart marker preserved");
                var cooperativeClock = System.Diagnostics.Stopwatch.StartNew();
                LibraryCancellation.Current = () => cooperativeClock.ElapsedMilliseconds >= 350;
                bool cancelledBetweenItems = false;
                try
                {
                    WindowsComponents.Run("$stop=[Threading.EventWaitHandle]::OpenExisting($env:BARS_SETTINGS_CANCEL);if(!$stop.WaitOne(8000)){throw 'Cancellation signal was not received'}",
                        delegate { }, cooperativeCancellation:true);
                }
                catch (OperationCanceledException) { cancelledBetweenItems = cooperativeClock.ElapsedMilliseconds < 6000; }
                finally { LibraryCancellation.Current = null; }
                Check(cancelledBetweenItems, "PowerShell can stop at an item boundary without killing the writer");
                string streams="[Console]::Out.Write(('o'*100000));[Console]::Error.Write(('e'*100000));' Готово'";
                Check(WindowsComponents.Run(streams,delegate{}).Message.EndsWith("Готово"),"Both pipes drained without deadlock");
                string phase = null;
                using(var pulse = new ManualResetEvent(false))
                using(var heartbeat = new LibraryHeartbeat(text => { phase=text; pulse.Set(); },20,InitialSystemSettings.OperationPhase("apply:firewall")))
                    Check(pulse.WaitOne(3000)&&phase.StartsWith("Применяем настройки Windows, прошло "), "Initial heartbeat describes application of settings");
                Check(InitialSystemSettings.OperationPhase("query:all")=="Проверяем настройки Windows","Verification stage has its own text");
                var firewall = WindowsComponents.Parse("firewall.Domain=False\nfirewall.Private=0\nfirewall.Public=False");
                Check(SystemSettingsPresentation.FirewallMatches(firewall,false)&&!SystemSettingsPresentation.FirewallMatches(firewall,true),"All effective profiles must match the requested state");
                firewall["firewall.Public"]="True";
                Check(!SystemSettingsPresentation.FirewallMatches(firewall,false),"Later policy override cannot be reported as successful");
                firewall.Remove("firewall.Public");
                Check(!SystemSettingsPresentation.FirewallMatches(firewall,false),"Missing profile cannot be reported as successful");
                firewall["firewall.Public"]="NotConfigured";
                Check(!SystemSettingsPresentation.FirewallMatches(firewall,false),"Unknown profile is not treated as disabled");
                var empty = WindowsComponents.Parse("");
                var details = SystemSettingsPresentation.Unconfirmed("firewall",false,empty,firewall).Single();
                Check(details.Contains("Общедоступный: не удалось проверить"),"Unknown firewall profile named in result");
                var uac = InitialSystemSettings.AdminPolicies.ToDictionary(p => "admin."+p.Name,p => InitialSystemSettings.Value(p.Bars));
                Check(!SystemSettingsPresentation.Unconfirmed("admin",false,empty,uac).Any(),"All UAC parameters confirmed");
                uac["admin.ConsentPromptBehaviorAdmin"]="5";
                Check(SystemSettingsPresentation.Unconfirmed("admin",false,empty,uac).Count()==1,"UAC secondary parameter mismatch detected");
                Check(SystemSettingsPresentation.JournalError("passwords", "secedit, код 5. Отказано в доступе.").Contains("код 5"),
                    "Password diagnostics retain the actual stage and native error code");
                var passwords = InitialSystemSettings.PasswordPolicies.ToDictionary(p => p.Name,p => InitialSystemSettings.Value(p.Default));
                var readback = passwords.ToDictionary(p => "passwords."+p.Key,p => p.Value);
                Check(!SystemSettingsPresentation.Unconfirmed("passwords",true,passwords,readback).Any(),"Password defaults verified against applied values");
                readback.Remove("passwords.PasswordComplexity");
                Check(SystemSettingsPresentation.Unconfirmed("passwords",true,passwords,readback).Count()==1,"Missing password policy is not confirmed");
                var screen = WindowsComponents.Parse("smartscreen.Local=Off\nsmartscreen.Policy=1");
                Check(SystemSettingsPresentation.Unconfirmed("smartscreen",false,empty,screen).Any(),"SmartScreen policy overrides local preference");
                var folders = WindowsComponents.Parse("folders.Count=1\nfolders.Checked=7\nfolders.Restricted=0\nfolders.Errors=0\nfolders.Skipped=1");
                Check(SystemSettingsPresentation.Unconfirmed("folders",false,empty,folders).Any(),"Skipped folder entries block full confirmation");
                folders["folders.Skipped"]="0";
                Check(!SystemSettingsPresentation.Unconfirmed("folders",false,empty,folders).Any(),"Fully audited folder access is confirmed");
                var kiosk = WindowsComponents.Parse("kiosk.Configured=1\nkiosk.Backup=1\nkiosk.Support=Unconfirmed");
                Check(!SystemSettingsPresentation.Unconfirmed("kiosk",false,empty,kiosk).Any(),"Stored KSO settings confirm separately from gestures");
                Check(SystemSettingsPresentation.Unconfirmed("kiosk",true,kiosk,kiosk).Any(),"Remaining backup blocks restoration confirmation");
                PowerPlan();
                EthernetPlan();
                AttachmentWarning();
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                WallpaperDuringSettingsCheck();
                foreach(bool dark in new[]{false,true})using(var form=new InitialSystemSettingsForm(true))
                {
                    form.SetTheme(dark,false);form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-20000,-20000);form.Show();Application.DoEvents();
                    var grid=Field<ServiceGrid>(form,"grid");Check(grid.Rows.Cast<DataGridViewRow>().Select(item=>Convert.ToString(item.Tag)).SequenceEqual(new[]{"admin","passwords","firewall","smartscreen","folders","kiosk","power","attachments","desktop"})&&grid.TouchScrollingEnabled,"Supported settings and native touch scrolling");
                    Check(Convert.ToString(grid.Rows[0].Cells[0].Value) == "Сделать себя настоящим Администратором",
                        "The first settings row uses the new administrator caption");
                    for(int pass=0;pass<8;pass++)
                    {
                        form.WindowState=FormWindowState.Maximized;Application.DoEvents();form.WindowState=FormWindowState.Normal;form.ClientSize=pass%2==0?new Size(1000,740):new Size(1200,900);Application.DoEvents();
                        Check(grid.Parent.ClientRectangle.Contains(grid.Bounds),"Grid stays inside viewport on resize");
                        var log=Field<JournalTextBox>(form,"journal");
                        Check(!log.Visible,"Session journal does not consume table space");
                        var cell=grid.GetCellDisplayRectangle(0,grid.FirstDisplayedScrollingRowIndex,false);var point=new Point(cell.Left+20,cell.Top+20);
                        grid.TouchPan(point,true,false);grid.TouchPan(new Point(point.X,point.Y-500),false,true);Check(grid.FirstDisplayedScrollingRowIndex>=0,"Swipe remains valid after resize");
                    }
                    var secondaryCaptions=new[]{"Вернуть стандартные политики","Вернуть стандартные политики","Включить все профили","Вернуть стандартные политики","Проверить папки","Вернуть прежние настройки","Вернуть прежнюю схему","Вернуть прежнюю политику","Скрыть значок"};
                    var apply = Field<BrandButton>(form,"applyButton");
                    var standard = Field<BrandButton>(form,"standardButton");
                    foreach(var size in new[]{new Size(950,720),new Size(1050,780),new Size(1260,940)})
                    {
                        form.ClientSize = size;
                        grid.CurrentCell=grid.Rows[0].Cells[0];
                        Application.DoEvents();
                        var actions = (TableLayoutPanel)apply.Parent;
                        var band = actions.Controls.Cast<Control>().Select(button => button.Bounds).ToArray();
                        var referenceLower = actions.GetControlFromPosition(0, 1);
                        int gap = referenceLower.Top - apply.Bottom;
                        Check(gap > 0, "Settings action rows have a visible vertical gap");
                        for (int actionRow = 0; actionRow < 2; actionRow++)
                        {
                            var buttons = actions.Controls.Cast<Control>().Where(button => actions.GetRow(button) == actionRow)
                                .OrderBy(button => button.Left).ToArray();
                            Check(buttons.Length == (actionRow == 0 ? 3 : 4) &&
                                buttons[0].Left == 0 && buttons.Last().Right == actions.ClientSize.Width &&
                                buttons.All(button => button.Top == buttons[0].Top && button.Height == buttons[0].Height) &&
                                buttons.Zip(buttons.Skip(1), (left, right) => right.Left - left.Right).Distinct().Count() == 1,
                                "Each settings action row fills the width with uniform heights and gaps");
                        }
                        for(int row=0;row<secondaryCaptions.Length;row++)
                        {
                            grid.CurrentCell=grid.Rows[row].Cells[0];
                            Application.DoEvents();
                            Check(apply.Enabled==(row!=5||Field<bool>(form,"kioskAvailable")),"Selected setting respects availability");
                            Check(standard.Text==secondaryCaptions[row],"Secondary action matches selected row");
                            Check(apply.Parent.Controls.Cast<Control>().Select(button => button.Bounds).SequenceEqual(band),
                                "All top buttons keep their size and position when the setting changes");
                        }
                    }
                    Call(form,"ShowState","admin.EnableLUA=0\r\nfirewall.Domain=True\r\nfirewall.Private=False\r\nfirewall.Public=True\r\nsmartscreen.Error=Тестовая ошибка");
                    Check(Convert.ToString(grid.Rows[0].Cells[2].Value).Contains("Отключено"),"UAC state updated in grid");Check(Convert.ToString(grid.Rows[3].Cells[2].Value).Contains("не выполнена"),"Query error not reported as disabled");
                    grid.CurrentCell = grid.Rows[6].Cells[0];
                    Check(!standard.Enabled, "Power rollback remains unavailable without a snapshot");
                    Call(form,"ShowState","power.Scheme=Максимальная производительность (Барс)\r\npower.Backup=1");
                    Check(standard.Enabled && Convert.ToString(grid.Rows[6].Cells[2].Value).Contains("Доступен откат"),
                        "Power row shows active plan and enables rollback after a backup is saved");
                    grid.CurrentCell = grid.Rows[7].Cells[0];
                    Check(!standard.Enabled && apply.Text == "Отключить предупреждение" &&
                        Convert.ToString(grid.Rows[7].Cells[0].Value) == "Предупреждение при открытии программ" &&
                        Convert.ToString(grid.Rows[7].Cells[1].Value).Contains("исполняемых файлов программ"),
                        "Program-opening warning uses the updated title and description and starts without rollback");
                    Call(form, "ShowState", "attachments.LowRisk=1\r\nattachments.Backup=1");
                    Check(standard.Enabled && Convert.ToString(grid.Rows[7].Cells[2].Value).Contains("Исключение для программ задано"),
                        "EXE policy row shows confirmation and enables rollback");
                    Check(InitialSystemSettingsForm.BatchSystemGroups.SequenceEqual(new[]{"passwords","firewall","smartscreen","folders","power"}),
                        "Bulk elevated settings exclude UAC and kiosk");
                    Check(SystemSettingsPresentation.Status("desktop", WindowsComponents.Parse("desktop.Visible=1")) == "Значок отображается",
                        "Desktop row confirms the system icon setting");
                    Call(form,"Lock",true);
                    Check(!Field<BrandButton>(form,"applyButton").Enabled&&!Field<BrandButton>(form,"refresh").Enabled,"Busy blocks actions");
                    var cancel = Field<BrandButton>(form, "cancelOperation");
                    Check(cancel.Enabled, "Cancellation is available during a write");
                    cancel.PerformClick();
                    Check(!cancel.Enabled, "Cancellation request is immediate and repeat clicks are disabled");
                    Call(form,"Lock",false);
                    using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"settings-grid-"+dark+".png"));}
                    form.Close();
                }
                Console.WriteLine("SystemSettingsRegressionTests: "+count+" passed; actual PowerShell transport, preview resize/touch. No system settings changed.");return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
