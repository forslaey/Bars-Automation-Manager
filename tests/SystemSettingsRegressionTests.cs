using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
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
        static object Call(object value,string name,params object[] args){return value.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(value,args);}
        private static double RelativeLuminance(Color color)
        {
            Func<int, double> linear = channel =>
            {
                double v = channel / 255.0;
                return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            };
            return 0.2126 * linear(color.R) + 0.7152 * linear(color.G) + 0.0722 * linear(color.B);
        }
        private static void CheckStatusReadability(ServiceGrid grid, DataGridViewRow row, ThemePalette colors, Color statusColor)
        {
            Color selection = grid.DefaultCellStyle.SelectionBackColor;
            Color mark = grid.SelectionMark;
            Check(selection == colors.RowSelection && mark.IsEmpty,
                "Current settings row uses the same selection and marker as Libraries in both themes.");
            Color rowColor = row.DefaultCellStyle.BackColor;
            int drift = Math.Max(Math.Abs(rowColor.R - colors.Surface.R),
                Math.Max(Math.Abs(rowColor.G - colors.Surface.G), Math.Abs(rowColor.B - colors.Surface.B)));
            Check(drift > 0 && drift <= 22, "Row tint stays close to the ordinary table background.");
            var status = row.Cells[2].InheritedStyle;
            Check(status.ForeColor.ToArgb() == statusColor.ToArgb() &&
                status.SelectionForeColor.ToArgb() == statusColor.ToArgb() &&
                (status.SelectionBackColor.ToArgb() == grid.DefaultCellStyle.SelectionBackColor.ToArgb()) ==
                    (statusColor.ToArgb() == colors.Good.ToArgb()),
                "The selected unavailable state retains its tint and status text.");
            foreach (Color background in new[] { rowColor, status.SelectionBackColor })
            foreach (Color text in new[] { colors.Text, statusColor })
            {
                double first = RelativeLuminance(text), second = RelativeLuminance(background);
                Check((Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05) >= 4.5,
                    "Settings text and status retain at least 4.5:1 contrast.");
            }
        }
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
            Check(InitialSystemSettingsForm.ChangeOpeningWarning(false, store) == null, "Combined action retries current-user writes");
            var combined = AttachmentWarningSettings.Query(store);
            combined["smartscreen.Mode"] = "Отключён политикой";
            combined["smartscreen.Local"] = "Off";
            combined["smartscreen.Policy"] = "0";
            combined["smartscreen.Backup"] = "1";
            Check(SystemSettingsPresentation.Match("smartscreen", combined) == SystemSettingMatch.Applied &&
                !SystemSettingsPresentation.Unconfirmed("smartscreen", false, combined, combined).Any(), "Combined apply verifies both components");
            combined["attachments.LowRisk"] = "0";
            Check(SystemSettingsPresentation.Match("smartscreen", combined) == SystemSettingMatch.NotApplied &&
                SystemSettingsPresentation.Status("smartscreen", combined).EndsWith("Предупреждение: действует") &&
                SystemSettingsPresentation.Unconfirmed("smartscreen", false, combined, combined).Count() == 1, "Partial application remains visible");
            Check(InitialSystemSettingsForm.ChangeOpeningWarning(true, store) == null &&
                InitialSystemSettingsForm.ChangeOpeningWarning(true, store) == null && store.ReadPolicy(low) == ".pdf;.txt",
                "Combined rollback restores the original user policy and retries without a snapshot safely");
            combined = AttachmentWarningSettings.Query(store);
            combined["smartscreen.Backup"] = "0";
            Check(!SystemSettingsPresentation.Unconfirmed("smartscreen", true, combined, combined).Any(), "Rollback verifies both backups were consumed");
            combined["smartscreen.Backup"] = "1";
            Check(SystemSettingsPresentation.Unconfirmed("smartscreen", true, combined, combined).Count() == 1, "Rollback with a remaining machine backup is not successful");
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
            var folderQuery = new TaskCompletionSource<LibraryInstallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requested = new List<string>();
            using (var form = new InitialSystemSettingsForm(querySettings: group =>
            {
                requested.Add(group);
                if (group == "quick" || group == "quick-profile") return query.Task;
                if (group == "folders") return folderQuery.Task;
                return Task.FromResult(new LibraryInstallResult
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
                Check(wallpaper.Enabled && refresh.Enabled, "The opening check leaves the panel steady during the initial response window.");
                var progress = (DownloadProgressView)typeof(UtilityModuleForm)
                    .GetField("OperationView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
                Check(!query.Task.IsCompleted && progress.Snapshot.Active &&
                    progress.Snapshot.Stage.StartsWith("Проверяем настройки Windows", StringComparison.Ordinal) &&
                    Field<BrandButton>(form, "cancelOperation").Enabled,
                    "Progress and cancellation are available before the background settings query returns.");
                var waiting = System.Diagnostics.Stopwatch.StartNew();
                while (refresh.Enabled && waiting.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Check(wallpaper.Enabled && !refresh.Enabled, "Wallpaper stays available during a prolonged opening check.");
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
                query.SetResult(new LibraryInstallResult { ExitCode = 0, Message =
                    "firewall.Domain=True\nfirewall.Private=False\nfirewall.Public=True" });
                var check = Field<Task>(form, "settingsCheck");
                var grid = Field<ServiceGrid>(form, "grid");
                var firewall = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "firewall"));
                timeout.Restart();
                while (!requested.Contains("folders") && timeout.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Check(!check.IsCompleted && requested.Contains("folders") &&
                    Convert.ToString(firewall.Cells[2].Value) == "Отключено 1 из 3 профилей",
                    "Fast settings are rendered while the separate folder audit is still pending");
                folderQuery.SetResult(new LibraryInstallResult { ExitCode = 0, Message = "Count=0\nChecked=0\nRestricted=0\nErrors=0\nSkipped=0" });
                timeout.Restart();
                while (!check.IsCompleted && timeout.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Check(check.IsCompleted && wallpaper.Enabled && refresh.Enabled, "Both actions are available after the check.");
                grid.Rows[0].Cells[2].Value = "Previous status";
                grid.CurrentCell = firewall.Cells[0];
                refresh.PerformClick();
                Application.DoEvents();
                string quickGroup = requested[0];
                Check(requested.SequenceEqual(new[] { quickGroup, "folders", quickGroup, "folders" }),
                    "The manual button refreshes the entire list even when the firewall row is selected.");
                Check(Convert.ToString(grid.Rows[0].Cells[2].Value) != "Previous status" &&
                    Convert.ToString(firewall.Cells[2].Value) == "Отключено 1 из 3 профилей",
                    "The scan updates selected and unselected rows.");
                var folders = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "folders"));
                grid.CurrentCell = folders.Cells[0];
                folders.Cells[2].Value = "Before folder verification";
                var rollback = Field<BrandButton>(form, "standardButton");
                int requests = requested.Count;
                rollback.PerformClick();
                Application.DoEvents();
                Check(!rollback.Enabled && requested.Count == requests,
                    "The disabled rollback cannot start a folder check.");
                refresh.PerformClick();
                Application.DoEvents();
                Check(requested.Skip(requests).SequenceEqual(new[] { quickGroup, "folders" }) &&
                    Convert.ToString(folders.Cells[2].Value) == "Папки DataKrat и Bars не найдены",
                    "The full check also runs when the folder-permissions row is selected.");
                Call(form, "Lock", true);
                Check(!wallpaper.Enabled, "Wallpaper is unavailable during a system change.");
                form.Close();
                Check(form.IsDisposed, "Close cancels the queued work and returns without waiting for a running write.");
            }
        }

        private static void CheckFolderAudit()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "folder-audit-" + Guid.NewGuid().ToString("N"));
            string nested = Path.Combine(root, "nested");
            Directory.CreateDirectory(nested);
            try
            {
                var acl = Directory.GetAccessControl(root);
                foreach (string sid in new[] { "S-1-5-32-545", "S-1-5-32-544", "S-1-5-18" })
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                Directory.SetAccessControl(root, acl);
                for (int i = 0; i < 180; i++) File.WriteAllText(Path.Combine(i % 2 == 0 ? root : nested, "file-" + i + ".txt"), "Test data");
                string restricted = Path.Combine(root, "file-0.txt");
                var limited = File.GetAccessControl(restricted);
                limited.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-32-546"),
                    FileSystemRights.ReadData, AccessControlType.Deny));
                File.SetAccessControl(restricted, limited);

                var clock = System.Diagnostics.Stopwatch.StartNew();
                var fast = WindowsComponents.Parse(BarsFolderPermissions.Query(new[] { root }).Message);
                long nativeMilliseconds = clock.ElapsedMilliseconds;
                string legacy = BarsFolderPermissions.Script(false);
                int start = legacy.IndexOf("foreach($drive", StringComparison.Ordinal);
                int end = legacy.IndexOf("function GrantBarsFolder", StringComparison.Ordinal);
                legacy = legacy.Substring(0, start) + "$roots.Add('" + root.Replace("'", "''") + "');\n" + legacy.Substring(end);
                clock.Restart();
                var baseline = WindowsComponents.Run(legacy, null);
                long legacyMilliseconds = clock.ElapsedMilliseconds;
                Check(LibraryPlan.Success(baseline.ExitCode), "Legacy audit completes on the same fixtures");
                var previous = WindowsComponents.Parse(baseline.Message);
                Check(new[] { "Count", "Checked", "Restricted", "Skipped", "Errors" }.All(key => previous[key] == fast[key]),
                    "Native and legacy folder audits agree on all counts");
                Check(fast["Count"] == "1" && fast["Checked"] == "182" && fast["Restricted"] != "0",
                    "The audit sees the nested folder and the denial rule");
                LibraryCancellation.Current = () => true;
                bool cancelled = false;
                try { BarsFolderPermissions.Query(new[] { root }); }
                catch (OperationCanceledException) { cancelled = true; }
                finally { LibraryCancellation.Current = null; }
                Check(cancelled, "Folder audit respects cancellation");
                Console.WriteLine("Folder audit, 182 entries: native {0} ms, previous PowerShell {1} ms including process startup.",
                    nativeMilliseconds, legacyMilliseconds);
            }
            finally
            {
                foreach (var file in Directory.GetFiles(nested)) File.Delete(file);
                Directory.Delete(nested);
                foreach (var file in Directory.GetFiles(root)) File.Delete(file);
                Directory.Delete(root);
            }
        }

        private static IEnumerable<Control> ControlsIn(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control nested in ControlsIn(child)) yield return nested;
            }
        }

        private static void CheckStartupSnapshot()
        {
            var retry = new LibraryInstallResult { ExitCode = 0, Message = "passwords.Error=740\npasswords.NeedsElevation=1\nfirewall.Domain=True" };
            StartupSettingsSnapshot.CompletePasswordPolicy(retry, () =>
                new LibraryInstallResult { ExitCode = 0, Message = String.Join("\n", InitialSystemSettings.PasswordPolicies.Select(policy => policy.Name + "=8")) });
            var merged = WindowsComponents.Parse(retry.Message);
            Check(merged["passwords.MinimumPasswordLength"] == "8" && merged["firewall.Domain"] == "True" &&
                !merged.ContainsKey("passwords.Error"), "Elevated password policy replaces only its failed startup result");
            retry.Message = "passwords.Error=740\npasswords.NeedsElevation=1\nfirewall.Domain=True";
            StartupSettingsSnapshot.CompletePasswordPolicy(retry, () => { throw new System.ComponentModel.Win32Exception(1223); });
            Check(WindowsComponents.Parse(retry.Message).ContainsKey("passwords.Error"),
                "Declining elevation leaves the startup password policy unverified");
            var snapshot = StartupSettingsSnapshot.Capture(group => new LibraryInstallResult { ExitCode = 0,
                Message = group == "folders" ? "Count=0\nChecked=0\nRestricted=0\nErrors=0\nSkipped=0" :
                    "firewall.Domain=True\nfirewall.Private=False\nfirewall.Public=True\ndesktop.Visible=1" });
            using (var form = new InitialSystemSettingsForm(startupSettings: Task.FromResult(snapshot), querySettings: group =>
            {
                throw new InvalidOperationException("The startup results should not be queried again.");
            }))
            {
                form.Show();
                Application.DoEvents();
                var rows = Field<ServiceGrid>(form, "grid").Rows.Cast<DataGridViewRow>().ToDictionary(row => (string)row.Tag);
                Check(Convert.ToString(rows["firewall"].Cells[2].Value) == "Отключено 1 из 3 профилей" &&
                    Convert.ToString(rows["desktop"].Cells[2].Value) == "Значок отображается" &&
                    Convert.ToString(rows["folders"].Cells[2].Value).Contains("не найдены"),
                    "The first opening paints the saved startup result for all three types of settings");
                Check(Field<Task>(form, "settingsCheck").IsCompleted &&
                    Field<BrandButton>(form, "refresh").Enabled, "Cached results do not start a duplicate check");
                form.Close();
            }
            var result = new TaskCompletionSource<StartupSettingsSnapshot>();
            int takes = 0;
            var requested = new List<string>();
            var hub = new ManagerHub(() => { takes++; return result.Task; }, querySettings: group =>
            {
                requested.Add(group);
                return Task.FromResult(new LibraryInstallResult { ExitCode = 0,
                    Message = group == "folders" ? "Count=0\nChecked=0\nRestricted=0\nErrors=0\nSkipped=0" :
                        "firewall.Domain=False\nfirewall.Private=False\nfirewall.Public=False" });
            });
            using (var context = new ManagerApplicationContext(() => hub, () => hub))
            {
                Check(hub.Visible && !result.Task.IsCompleted && takes == 0,
                    "The launcher displays while Windows settings are still being read.");
                var open = ControlsIn(hub).OfType<BrandButton>().Single(button => button.Text == "Открыть настройки");
                open.PerformClick();
                var first = (InitialSystemSettingsForm)context.CurrentWindow;
                Application.DoEvents();
                Check(first.Visible && !Field<BrandButton>(first, "refresh").Enabled && takes == 1,
                    "Opening during startup waits for the existing scan.");
                first.Close();
                context.ShowHub();
                open.PerformClick();
                var reopened = (InitialSystemSettingsForm)context.CurrentWindow;
                Check(first.IsDisposed && reopened != first && takes == 1 && requested.Count == 0,
                    "Reopening during startup uses the same pending result.");
                result.SetResult(snapshot);
                Application.DoEvents();
                Func<InitialSystemSettingsForm, DataGridViewRow> firewall = form =>
                    Field<ServiceGrid>(form, "grid").Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Tag, "firewall"));
                Check(Field<BrandButton>(reopened, "refresh").Enabled &&
                    Convert.ToString(firewall(reopened).Cells[2].Value) == "Отключено 1 из 3 профилей",
                    "Completion paints the original startup result.");
                ControlsIn(reopened).OfType<BrandButton>().Single(button => button.Text == "В меню").PerformClick();
                Check(context.CurrentWindow == hub, "Returning via the menu activates the launcher.");
                open.PerformClick();
                Check(context.CurrentWindow == reopened && requested.Count == 0 && takes == 1,
                    "Menu reentry keeps the live settings without reading Windows again.");
                reopened.Close();
                context.ShowHub();
                open.PerformClick();
                var refreshed = (InitialSystemSettingsForm)context.CurrentWindow;
                Application.DoEvents();
                Check(refreshed != reopened && takes == 1 && requested.Count == 0 &&
                    Convert.ToString(firewall(refreshed).Cells[2].Value) == "Отключено 1 из 3 профилей",
                    "A freshly reopened window restores the completed startup state.");
                var refresh = Field<BrandButton>(refreshed, "refresh");
                Check(refresh.Text == "Проверить всё", "The manual command is explicitly labelled as a full scan.");
                refresh.PerformClick();
                Application.DoEvents();
                Check(requested.Count == 2 && requested[0].StartsWith("quick") && requested[1] == "folders" &&
                    Convert.ToString(firewall(refreshed).Cells[2].Value) == "Все профили отключены",
                    "The real button runs a full check and displays the new result.");
                refreshed.Close();
                context.ShowHub();
                open.PerformClick();
                var last = (InitialSystemSettingsForm)context.CurrentWindow;
                Application.DoEvents();
                Check(last != refreshed && takes == 1 && requested.Count == 2 &&
                    Convert.ToString(firewall(last).Cells[2].Value) == "Все профили отключены",
                    "Reopening restores the latest manual result without starting another check.");
            }
            var pendingCheck = new TaskCompletionSource<StartupSettingsSnapshot>();
            using (var form = new InitialSystemSettingsForm(startupSettings: pendingCheck.Task))
            {
                form.Show();
                Application.DoEvents();
                var cancel = Field<BrandButton>(form, "cancelOperation");
                Check(cancel.Enabled, "Pending startup settings expose cancellation");
                cancel.PerformClick();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (cancel.Enabled && clock.ElapsedMilliseconds < 2000) Application.DoEvents();
                Application.DoEvents();
                Check(!pendingCheck.Task.IsCompleted && !cancel.Enabled &&
                    Field<BrandButton>(form, "refresh").Enabled && !Field<BrandButton>(form,"applyAll").Enabled,
                    "Cancelling startup permits retry without applying unknown settings");
                form.Close();
            }
            pendingCheck.SetResult(snapshot);
            var partial = StartupSettingsSnapshot.Capture(group =>
            {
                if (group == "folders") while (!LibraryCancellation.Requested) Thread.Sleep(5);
                return new LibraryInstallResult { ExitCode = 0 };
            }, 500);
            Check(partial.Quick.ExitCode == 0 && partial.Folders.ExitCode != 0,
                "A timed-out group leaves other startup results available");
        }

        [STAThread] static int Main()
        {
            try
            {
                Check(!InitialSystemSettings.Script("query", "passwords", nativeDomainRole: true)
                    .Contains("Get-CimInstance Win32_ComputerSystem"), "Runtime password checks read the domain role without WMI");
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
                Check(SystemSettingsPresentation.Status("firewall", firewall) == "Все профили отключены", "All firewall profiles off");
                firewall["firewall.Public"]="True";
                Check(!SystemSettingsPresentation.FirewallMatches(firewall,false),"Later policy override cannot be reported as successful");
                Check(SystemSettingsPresentation.Status("firewall", firewall) == "Отключено 2 из 3 профилей" &&
                    SystemSettingsPresentation.Match("firewall", firewall) == SystemSettingMatch.NotApplied, "Mixed firewall profiles");
                firewall.Remove("firewall.Public");
                Check(!SystemSettingsPresentation.FirewallMatches(firewall,false),"Missing profile cannot be reported as successful");
                Check(SystemSettingsPresentation.Status("firewall", firewall).StartsWith("Проверено 2 из 3") &&
                    SystemSettingsPresentation.Match("firewall", firewall) == SystemSettingMatch.Unknown, "Partial firewall readback");
                firewall["firewall.Public"]="NotConfigured";
                Check(!SystemSettingsPresentation.FirewallMatches(firewall,false),"Unknown profile is not treated as disabled");
                var empty = WindowsComponents.Parse("");
                var details = SystemSettingsPresentation.Unconfirmed("firewall",false,empty,firewall).Single();
                Check(details.Contains("Общедоступный: не удалось проверить"),"Unknown firewall profile named in result");
                var uac = InitialSystemSettings.AdminPolicies.ToDictionary(p => "admin."+p.Name,p => InitialSystemSettings.Value(p.Bars));
                Check(!SystemSettingsPresentation.Unconfirmed("admin",false,empty,uac).Any(),"All UAC parameters confirmed");
                Check(SystemSettingsPresentation.Status("admin", uac) == "Ты СУПЕРАДМИН" &&
                    SystemSettingsPresentation.Match("admin", uac) == SystemSettingMatch.Applied, "Administrator profile confirms both the result and UAC state");
                Check(SystemSettingsPresentation.Status("admin", uac, true) == "Записано. Нужна перезагрузка.",
                    "Administrator policy distinguishes a pending restart");
                uac["admin.ConsentPromptBehaviorAdmin"]="5";
                Check(SystemSettingsPresentation.Unconfirmed("admin",false,empty,uac).Count()==1,"UAC secondary parameter mismatch detected");
                Check(SystemSettingsPresentation.Status("admin", uac) == "Ты просто ЧЕРНЬ" &&
                    SystemSettingsPresentation.Match("admin", uac) == SystemSettingMatch.NotApplied, "A differing administrator policy is visible");
                uac["admin.EnableLUA"]="1";
                Check(SystemSettingsPresentation.Status("admin", uac) == "Ты просто ЧЕРНЬ", "Standard UAC state");
                uac.Remove("admin.EnableLUA");
                Check(SystemSettingsPresentation.Match("admin", uac) == SystemSettingMatch.Unknown, "Missing UAC state stays neutral");
                var certs = WindowsComponents.Parse("certificates.Present=2");
                Check(SystemSettingsPresentation.Status("certificates", certs) == "Установлено 2 из 4" &&
                    SystemSettingsPresentation.Match("certificates", certs) == SystemSettingMatch.NotApplied, "Partial certificate set");
                certs["certificates.Error"] = "Read error";
                Check(SystemSettingsPresentation.Status("certificates", certs) == "Подтверждено 2 из 4" &&
                    SystemSettingsPresentation.Match("certificates", certs) == SystemSettingMatch.Unknown, "Incomplete certificate inspection");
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
                if (SystemInformation.UserInteractive) WallpaperDuringSettingsCheck();
                else Console.WriteLine("SKIP wallpaper modal interaction: no interactive Windows session.");
                CheckFolderAudit();
                CheckStartupSnapshot();
                foreach(bool dark in new[]{false,true})using(var form=new InitialSystemSettingsForm(true))
                {
                    form.SetTheme(dark,false);form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-20000,-20000);form.Show();Application.DoEvents();
                    var grid = Field<ServiceGrid>(form, "grid");
                    string[] groups = { "admin", "smartscreen", "firewall", "power", "passwords", "desktop", "certificates", "folders", "kiosk" };
                    Check(grid.Rows.Cast<DataGridViewRow>().Select(row => Convert.ToString(row.Tag)).SequenceEqual(groups) &&
                        grid.TouchScrollingEnabled, "Settings follow the requested order and keep native touch scrolling");
                    var byGroup = grid.Rows.Cast<DataGridViewRow>().ToDictionary(row => Convert.ToString(row.Tag));
                    Check(grid.Rows.Cast<DataGridViewRow>().All(row =>
                        !Convert.ToString(row.Cells[1].Value).StartsWith(Convert.ToString(row.Cells[0].Value), StringComparison.Ordinal)),
                        "Descriptions omit the setting titles shown in the first column.");
                    Check(Convert.ToString(byGroup["passwords"].Cells[1].Value).Contains("Особенно актуально для Windows Server"),
                        "Password policy description highlights Windows Server");
                    Check(Convert.ToString(grid.Rows[0].Cells[0].Value) == "Администратор — уровня Бог",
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
                    var apply = Field<BrandButton>(form,"applyButton");
                    var standard = Field<BrandButton>(form,"standardButton");
                    foreach(var size in new[]{new Size(950,720),new Size(1050,780),new Size(1260,940)})
                    {
                        form.ClientSize = size;
                        grid.CurrentCell=grid.Rows[0].Cells[0];
                        Application.DoEvents();
                        Check(grid.Columns[1].Width > grid.Columns[0].Width && grid.Columns[2].Width < grid.Columns[0].Width,
                            "Description is the widest column and status the narrowest.");
                        foreach (var row in byGroup.Values)
                        {
                            int textHeight = TextRenderer.MeasureText(Convert.ToString(row.Cells[1].Value), grid.Font,
                                new Size(grid.Columns[1].Width - grid.DefaultCellStyle.Padding.Horizontal - 4, Int32.MaxValue),
                                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                            Check(row.Height >= textHeight + grid.DefaultCellStyle.Padding.Vertical,
                                "The full description fits at the tested width.");
                        }
                        var lower = Field<BrandButton>(form, "wifi");
                        var band = apply.Parent.Controls.Cast<Control>().Select(button => button.Bounds).ToArray();
                        int gap = lower.PointToScreen(Point.Empty).Y - apply.PointToScreen(new Point(0, apply.Height)).Y;
                        Check(gap > 0, "Settings action rows have a visible vertical gap");
                        var actionRows = new[] { apply.Parent, lower.Parent };
                        for (int actionRow = 0; actionRow < actionRows.Length; actionRow++)
                        {
                            var actions = actionRows[actionRow];
                            var buttons = actions.Controls.OfType<BrandButton>().OrderBy(button => button.Left).ToArray();
                            Check(buttons.Length == (actionRow == 0 ? 6 : 5) && buttons.All(b=>actions.ClientRectangle.Contains(b.Bounds)), "All settings actions fit the band");
                            foreach(var line in buttons.GroupBy(b=>b.Top))
                            {
                                var ordered=line.OrderBy(b=>b.Left).ToArray();
                                Check(ordered.All(b=>b.Height==buttons[0].Height) && ordered.Zip(ordered.Skip(1),
                                    (left,right)=>right.Left-left.Right).All(g=>Math.Abs(g-ModuleNavigation.ScaleGap(actions))<=1),
                                    "Each visible settings action row uses standard gaps");
                            }
                        }
                        for(int row=0;row<groups.Length;row++)
                        {
                            grid.CurrentCell=grid.Rows[row].Cells[0];
                            Application.DoEvents();
                            Check(apply.Enabled==Equals(grid.Rows[row].Cells[2].Tag,SystemSettingMatch.NotApplied),"Apply follows the checked state");
                            Check(apply.Text == "Применить" && standard.Text == "Откатить",
                                "Every settings row uses the same primary and rollback captions.");
                            Check(standard.Enabled == (Equals(grid.Rows[row].Cells[2].Tag,SystemSettingMatch.Applied) &&
                                (groups[row] == "admin" || groups[row] == "passwords" || groups[row] == "desktop")),
                                "Rollback is disabled without a supported action or the required saved data.");
                            Check(apply.Parent.Controls.Cast<Control>().Select(button => button.Bounds).SequenceEqual(band),
                                "All top buttons keep their size and position when the setting changes");
                        }
                    }
                    string adminSnapshot = String.Join("\n", InitialSystemSettings.AdminPolicies.Select(policy =>
                        "admin." + policy.Name + "=" + InitialSystemSettings.Value(policy.Bars)));
                    Call(form,"ShowState",adminSnapshot + "\nfirewall.Domain=True\nfirewall.Private=False\nfirewall.Public=True\nsmartscreen.Error=Тестовая ошибка");
                    Check(Convert.ToString(byGroup["admin"].Cells[2].Value) == "Ты СУПЕРАДМИН", "Grid confirms the administrator policy.");
                    Check(Convert.ToString(byGroup["smartscreen"].Cells[2].Value).StartsWith("SmartScreen: не проверен"),"Query error not reported as disabled");
                    grid.CurrentCell = byGroup["firewall"].Cells[0];
                    Check(!standard.Enabled, "Firewall rollback is disabled without a snapshot");
                    Call(form, "ShowState", "firewall.Backup=1\nfirewall.Domain=False\nfirewall.Private=False\nfirewall.Public=False");
                    Check(standard.Enabled, "Firewall snapshot enables rollback");
                    grid.CurrentCell = byGroup["power"].Cells[0];
                    Check(!standard.Enabled, "Power rollback remains unavailable without a snapshot");
                    Call(form,"ShowState","power.Scheme=Максимальная производительность (Барс)\r\npower.Backup=1\npower.Maximum=1");
                    Check(standard.Enabled && Convert.ToString(byGroup["power"].Cells[2].Value) == "Максимальная производительность (Барс)",
                        "Power row shows active plan and enables rollback after a backup is saved");
                    grid.CurrentCell = byGroup["smartscreen"].Cells[0];
                    Check(!standard.Enabled && apply.Text == "Применить" &&
                        Convert.ToString(byGroup["smartscreen"].Cells[0].Value) == "SmartScreen при открытии программ",
                        "Combined row has the requested name and starts without rollback");
                    Call(form, "ShowState", "smartscreen.Mode=Отключён политикой\r\nattachments.LowRisk=1\r\nattachments.Backup=1");
                    Check(standard.Enabled && Convert.ToString(byGroup["smartscreen"].Cells[2].Value) ==
                        "SmartScreen: выключен\nПредупреждение: снято", "Combined row shows both states and supports older user-policy backups");
                    Call(form, "ShowState", "smartscreen.Mode=Отключён политикой\nattachments.LowRisk=1\nsmartscreen.Backup=1\r\nattachments.Backup=0");
                    Check(standard.Enabled, "Machine-only backup enables combined rollback.");
                    grid.CurrentCell = byGroup["certificates"].Cells[0];
                    Call(form, "ShowState", "certificates.Present=4\r\ncertificates.Removable=4");
                    Check(standard.Text == "Откатить" && standard.Enabled && !apply.Enabled,
                        "A fully installed local certificate set offers removal");
                    Call(form, "ShowState", "certificates.Present=4\r\ncertificates.Removable=0");
                    Check(!standard.Enabled && !apply.Enabled, "Certificates from other stores are not removable");
                    Call(form, "ShowState", "certificates.Present=0\r\ncertificates.Removable=0");
                    Check(!standard.Enabled && apply.Enabled, "A removed set offers reinstallation");
                    Call(form,"ShowState","folders.Backup=1\nfolders.Count=1\nfolders.Checked=2\nfolders.Restricted=0\nfolders.Skipped=0\nfolders.Errors=0\ndesktop.Visible=0");
                    grid.CurrentCell=byGroup["folders"].Cells[0];
                    Check(!apply.Enabled && standard.Enabled,"Saved folder permissions enable rollback only");
                    Check(((string[])Call(form,"BatchPlan",true)).SequenceEqual(new[]{"folders"}) &&
                        ((string[])Call(form,"BatchPlan",false)).SequenceEqual(new[]{"desktop"}),"Distinct batch plans follow row states");
                    string allReady=adminSnapshot+"\n"+String.Join("\n",InitialSystemSettings.PasswordPolicies.Select(p=>"passwords."+p.Name+"="+InitialSystemSettings.Value(p.Bars)))+
                        "\nfirewall.Domain=False\nfirewall.Private=False\nfirewall.Public=False\nfirewall.Backup=1"+
                        "\nsmartscreen.Mode=Отключён политикой\nsmartscreen.Backup=1\nattachments.LowRisk=1"+
                        "\nfolders.Count=2\nfolders.Checked=6\nfolders.Restricted=0\nfolders.Errors=0\nfolders.Skipped=0\nfolders.Backup=1"+
                        "\nkiosk.Configured=1\nkiosk.Support=Supported\nkiosk.Backup=1\npower.Maximum=1\npower.Backup=1"+
                        "\ndesktop.Visible=1\ncertificates.Present=4\ncertificates.Removable=4";
                    Call(form,"ShowState",allReady.Replace("folders.Backup=1","folders.Backup=0")
                        .Replace("power.Backup=1","power.Backup=0").Replace("desktop.Visible=1","desktop.Visible=0")
                        .Replace("certificates.Removable=4","certificates.Removable=0").Replace("kiosk.Support=Supported","kiosk.Support=Unavailable")
                        + "\npower.Scheme=Максимальная производительность");
                    grid.CurrentCell=byGroup["folders"].Cells[0];
                    Application.DoEvents();
                    var mixed=(string[])Call(form,"BatchPlan",true);
                    var prompt=(string)Call(form,"RollbackPrompt",(object)mixed);
                    Check(mixed.SequenceEqual(new[]{"passwords","firewall","smartscreen"}) && !standard.Enabled &&
                        Field<BrandButton>(form,"rollbackAll").Enabled,"Single and group actions keep distinct eligibility");
                    var parts=prompt.Split(new[]{"Будут пропущены"},StringSplitOptions.None);
                    Check(parts.Length==2 && prompt.Contains("стандартные требования") && prompt.Contains("нет копии исходных прав") &&
                        prompt.Contains("нет копии исходных настроек") && prompt.Contains("значок уже скрыт") &&
                        prompt.Contains("откатывается отдельно") && prompt.Contains("нет сертификатов") &&
                        prompt.Contains("не поддерживает"),"Explicit reasons for all skipped settings");
                    foreach(var name in groups)
                    {
                        var title=Convert.ToString(byGroup[name].Cells[0].Value);
                        Check(parts[mixed.Contains(name)?0:1].Contains(title) && !parts[mixed.Contains(name)?1:0].Contains(title),
                            "Each setting appears on the right list only: "+name);
                    }
                    Check(Convert.ToString(byGroup["power"].Cells[2].FormattedValue).Contains("нет копии") &&
                        !Convert.ToString(byGroup["power"].Cells[2].Value).Contains("нет копии"),"Explanations do not alter stored status");
                    grid.FirstDisplayedScrollingRowIndex=byGroup["passwords"].Index;
                    Application.DoEvents();
                    string themeName=dark?"dark":"light";
                    using(var image=new Bitmap(form.Width,form.Height)){
                        form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                        image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"rollback-settings-"+themeName+".png"));
                    }
                    using(var dialog=new BrandMessageDialog(prompt,form.Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2,ThemePalette.Create(dark))){
                        dialog.Show(form);Application.DoEvents();
                        Check(dialog.AcceptButton==dialog.CancelButton,"Confirmation defaults to No");
                        using(var image=new Bitmap(dialog.Width,dialog.Height)){
                            dialog.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                            image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"rollback-dialog-"+themeName+".png"));
                        }
                        dialog.Close();
                    }
                    Call(form,"ShowState","desktop.Visible=1");
                    Check(((string)Call(form,"RollbackPrompt",(object)(string[])Call(form,"BatchPlan",true))).Contains("состояние не подтверждено"),
                        "Unknown state is not reported as an unapplied option");
                    Call(form,"ShowState",allReady);
                    var readyPrompt=(string)Call(form,"RollbackPrompt",(object)(string[])Call(form,"BatchPlan",true));
                    Check(readyPrompt.Contains("Ethernet") && readyPrompt.Contains("исходные разрешения") &&
                        readyPrompt.Split(new[]{"откатывается отдельно"},StringSplitOptions.None).Length==4,
                        "All warnings and the three individual operations remain in the confirmation");
                    foreach(var name in groups)
                    {
                        grid.CurrentCell=byGroup[name].Cells[0];
                        Check(!apply.Enabled&&standard.Enabled,"Only rollback for "+name);
                    }
                    Check(!Field<BrandButton>(form,"applyAll").Enabled && Field<BrandButton>(form,"rollbackAll").Enabled &&
                        ((string[])Call(form,"BatchPlan",true)).Length==6,"Ready batch excludes separate operations");
                    Call(form,"ShowState","admin.EnableLUA=1\npasswords.MinimumPasswordLength=12\nfirewall.Domain=True\nfirewall.Private=True\nfirewall.Public=True"+
                        "\nsmartscreen.Mode=Включён\nattachments.LowRisk=0\nfolders.Restricted=1\nfolders.Count=1\nfolders.Errors=0"+
                        "\nkiosk.Configured=0\nkiosk.Support=Supported\npower.Maximum=0\ndesktop.Visible=0\ncertificates.Present=0");
                    foreach(var name in groups)
                    {
                        grid.CurrentCell=byGroup[name].Cells[0];
                        Check(apply.Enabled&&!standard.Enabled,"Only apply for "+name);
                        Check(Convert.ToString(byGroup[name].Cells[2].FormattedValue).Contains("Откат недоступен"),
                            "Reason for unavailable rollback: "+name);
                    }
                    Check(Field<BrandButton>(form,"applyAll").Enabled&&!Field<BrandButton>(form,"rollbackAll").Enabled &&
                        ((string[])Call(form,"BatchPlan",false)).Length==6,"Inactive batch excludes separate operations");
                    Call(form,"ShowState",allReady.Replace("folders.Backup=1","folders.Backup=0"));
                    grid.CurrentCell=byGroup["folders"].Cells[0];
                    Check(!apply.Enabled&&!standard.Enabled,"Legacy grant has no blind rollback");
                    Call(form,"ShowState","");
                    foreach(var name in groups)
                    {
                        grid.CurrentCell=byGroup[name].Cells[0];
                        Check(!apply.Enabled&&!standard.Enabled,"Unknown blocks writes for "+name);
                    }
                    Check(InitialSystemSettingsForm.BatchSystemGroups.SequenceEqual(new[]{"passwords","firewall","smartscreen","folders","power"}),
                        "Bulk elevated settings exclude UAC and kiosk");
                    Check(SystemSettingsPresentation.Status("desktop", WindowsComponents.Parse("desktop.Visible=1")) == "Значок отображается",
                        "Desktop row confirms the system icon setting");
                    grid.CurrentCell = byGroup["desktop"].Cells[0];
                    foreach (bool visible in new[] {true,false})
                    {
                        Call(form,"FinishDesktopChange",visible,WindowsComponents.Parse("desktop.Visible="+(visible?"1":"0")),null);
                        var statusText = Field<Label>(form,"Activity").Text;
                        var summary = Field<DownloadProgressView>(form,"OperationView").Snapshot;
                        Check(statusText == (visible?"Значок «Этот компьютер» отображается.":"Значок «Этот компьютер» скрыт.") &&
                            summary.Stage==statusText && summary.Complete && standard.Enabled==visible && apply.Enabled!=visible,
                            "Desktop status, progress and buttons agree");
                    }
                    Call(form,"FinishDesktopChange",true,WindowsComponents.Parse("desktop.Visible=0"),null);
                    Check(Field<DownloadProgressView>(form,"OperationView").Snapshot.Failed && apply.Enabled && !standard.Enabled,
                        "Desktop change not confirmed by readback");
                    Call(form,"FinishDesktopChange",true,WindowsComponents.Parse("desktop.Error=Test"),new InvalidOperationException("test"));
                    Check(Field<Label>(form,"Activity").Text.Contains("не подтверждено") && !apply.Enabled && !standard.Enabled,
                        "Desktop read failure blocks both buttons");
                    Call(form,"Lock",true);
                    Check(!Field<BrandButton>(form,"applyButton").Enabled&&!Field<BrandButton>(form,"refresh").Enabled,"Busy blocks actions");
                    var cancel = Field<BrandButton>(form, "cancelOperation");
                    Check(cancel.Enabled, "Cancellation is available during a write");
                    cancel.PerformClick();
                    Check(!cancel.Enabled, "Cancellation request is immediate and repeat clicks are disabled");
                    Call(form,"Lock",false);
                    Call(form, "ShowState",
                        adminSnapshot + "\nfirewall.Domain=True\nfirewall.Private=False\nfirewall.Public=True\n" +
                        "smartscreen.Mode=Отключён политикой\nfolders.Count=1\nfolders.Checked=6\nfolders.Restricted=0\nfolders.Errors=0\nfolders.Skipped=0\n" +
                        "kiosk.Configured=1\nkiosk.Support=Unconfirmed\npower.Scheme=Сбалансированная\npower.Maximum=0\n" +
                        "attachments.LowRisk=1\nattachments.Backup=1\ndesktop.Visible=0\ncertificates.Present=4");
                    var appliedRow = byGroup["admin"];
                    var pendingRow = byGroup["firewall"];
                    var unknownRow = byGroup["kiosk"];
                    Check(!grid.ShowCellToolTips && grid.ContextMenuStrip == null &&
                        grid.Columns.Cast<DataGridViewColumn>().All(column => String.IsNullOrEmpty(column.HeaderCell.ToolTipText)) &&
                        grid.Rows.Cast<DataGridViewRow>().SelectMany(row => row.Cells.Cast<DataGridViewCell>())
                            .All(cell => String.IsNullOrEmpty(cell.ToolTipText) && cell.ContextMenuStrip == null),
                        "Settings headers and cells have no hover tips or context menus after verification.");
                    var colors = ThemePalette.Create(dark);
                    CheckStatusReadability(grid, appliedRow, colors, colors.Good);
                    CheckStatusReadability(grid, pendingRow, colors,
                        dark ? Color.FromArgb(255, 157, 154) : Color.FromArgb(153, 35, 35));
                    Check(Equals(appliedRow.Cells[2].Tag, SystemSettingMatch.Applied) &&
                        appliedRow.DefaultCellStyle.BackColor.G > appliedRow.DefaultCellStyle.BackColor.R,
                        "Confirmed settings use a green row");
                    var pendingColor = pendingRow.DefaultCellStyle.BackColor;
                    Check(Equals(pendingRow.Cells[2].Tag, SystemSettingMatch.NotApplied) &&
                        pendingColor.R - colors.Surface.R > pendingColor.G - colors.Surface.G &&
                        pendingRow.Cells[2].InheritedStyle.SelectionBackColor != pendingColor,
                        "A detected mismatch uses a red tint with a separate selection color");
                    Check(Equals(unknownRow.Cells[2].Tag, SystemSettingMatch.Unknown) &&
                        unknownRow.DefaultCellStyle.BackColor.IsEmpty, "Unconfirmed support keeps a neutral row");
                    Check(Equals(byGroup["certificates"].Cells[2].Tag, SystemSettingMatch.Applied) &&
                        Equals(byGroup["power"].Cells[2].Tag, SystemSettingMatch.NotApplied), "Certificates and power use the verified data");
                    form.SetTheme(!dark,false);
                    Check(Equals(pendingRow.Cells[2].Tag, SystemSettingMatch.NotApplied) &&
                        Equals(appliedRow.Cells[2].Tag, SystemSettingMatch.Applied), "Switching themes preserves verified classifications");
                    form.SetTheme(dark,false);
                    grid.FirstDisplayedScrollingRowIndex=0;
                    grid.CurrentCell=pendingRow.Cells[0];
                    Application.DoEvents();
                    using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"settings-grid-"+dark+".png"));}
                    form.Close();
                }
                Console.WriteLine("SystemSettingsRegressionTests: "+count+" passed; actual PowerShell transport, preview resize/touch. No system settings changed.");return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
