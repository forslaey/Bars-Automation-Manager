using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class PowerSchemeSettings
    {
        internal static readonly Guid Ultimate = new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61");
        private static readonly Guid High = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        internal const string ManagedName = "Максимальная производительность (Барс)";
        private const string BackupPath = @"SOFTWARE\BARS\Manager\PowerScheme";
        private const string BackupName = "PreviousAndTarget";

        internal interface SystemPower
        {
            Guid Active();
            string Name(Guid scheme);
            bool Duplicate(Guid source, Guid target, out string failure);
            void Configure(Guid target);
            void Activate(Guid target);
            void Delete(Guid target);
        }

        internal static LibraryInstallResult Run(string operation, Action<string> progress = null)
        {
            using (var store = new KioskTouchSettings.MachineStore())
            using (var gate = operation == "query" ? null : new Mutex(false, @"Global\BARS.Manager.PowerScheme"))
            {
                if (gate != null)
                {
                    try
                    {
                        if (!gate.WaitOne(TimeSpan.FromSeconds(10)))
                            throw new TimeoutException("Другая операция со схемой питания ещё выполняется.");
                    }
                    catch (AbandonedMutexException) { /* The stored backup allows a retry after interruption. */ }
                }
                try { return new LibraryInstallResult { ExitCode = 0, Message = Execute(operation, new WindowsPower(), store, restore => EthernetPowerSettings.Run(restore, progress)) }; }
                finally { if (gate != null) gate.ReleaseMutex(); }
            }
        }

        private sealed class Backup
        {
            internal Guid Previous, Target;
            internal bool Owned;

            internal static Backup Read(KioskTouchSettings.Store store)
            {
                var entry = store.Read(BackupPath, BackupName);
                if (!entry.Exists) return null;
                var parts = (entry.Value as string ?? "").Split('|');
                Guid previous, target;
                if (entry.Kind != RegistryValueKind.String || parts.Length != 3 ||
                    !Guid.TryParseExact(parts[0], "D", out previous) || !Guid.TryParseExact(parts[1], "D", out target) ||
                    previous == Guid.Empty || target == Guid.Empty || previous == target ||
                    (parts[2] != "1" && parts[2] != "0"))
                    throw new InvalidDataException("Не удалось прочитать сохранённую схему питания для отката.");
                return new Backup { Previous = previous, Target = target, Owned = parts[2] == "1" };
            }

            internal void Save(KioskTouchSettings.Store store)
            {
                store.Write(BackupPath, BackupName, new KioskTouchSettings.Entry
                {
                    Exists = true, Kind = RegistryValueKind.String,
                    Value = Previous + "|" + Target + "|" + (Owned ? "1" : "0")
                });
            }
        }

        private static bool IsUltimate(string name)
        {
            return String.Equals(name, "Ultimate Performance", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(name, "Максимальная производительность", StringComparison.OrdinalIgnoreCase);
        }

        internal static string Execute(string operation, SystemPower power, KioskTouchSettings.Store store, Func<bool, string> ethernet = null)
        {
            var backup = Backup.Read(store);
            Guid active = power.Active();
            if (operation == "query")
            {
                var windows = power as WindowsPower;
                return Status(power, active, backup, windows == null ? null : windows.ActiveName(active));
            }
            if (operation == "defaults")
            {
                if (backup == null) throw new InvalidOperationException("Прежняя схема питания не сохранена.");
                string ethernetNote = Restore(power, store, backup, ethernet);
                return WithEthernet(Status(power, backup.Previous, null), ethernetNote);
            }
            if (operation != "apply") throw new InvalidDataException("Неизвестная операция для схемы питания.");

            bool newBackup = backup == null;
            if (newBackup)
            {
                backup = new Backup { Previous = active, Target = Guid.NewGuid(), Owned = true };
                backup.Save(store);
            }

            try
            {
                if (backup.Owned)
                {
                    string ultimateFailure, highFailure, activeFailure;
                    if (power.Name(backup.Target) == null &&
                        !power.Duplicate(Ultimate, backup.Target, out ultimateFailure) &&
                        !power.Duplicate(High, backup.Target, out highFailure) &&
                        !power.Duplicate(active, backup.Target, out activeFailure))
                        throw new InvalidOperationException("Не удалось создать схему питания. Максимальная производительность: " +
                            ultimateFailure + " Высокая производительность: " + highFailure + " Активная схема: " + activeFailure);
                    power.Configure(backup.Target);
                    if (active == backup.Target) power.Activate(backup.Target);
                }
                else if (power.Name(backup.Target) == null)
                    throw new InvalidOperationException("Схема «Максимальная производительность» удалена. Сначала верни прежнюю схему.");
                ActivateCompatiblePlan(power, backup, active);
            }
            catch (Exception error)
            {
                if (!newBackup) throw;
                try { Restore(power, store, backup, ethernet); }
                catch (Exception rollback)
                {
                    throw new InvalidOperationException(error.Message + " Автоматический откат не завершён. " + rollback.Message, error);
                }
                throw;
            }
            string ethernetResult;
            try { ethernetResult = ethernet == null ? null : ethernet(false); }
            catch (Exception error)
            {
                throw new InvalidOperationException("Схема питания Барс активна. Изменения Ethernet подтверждены не полностью. " +
                    error.Message + " Можно повторить применение или вернуть прежнюю схему.", error);
            }
            return WithEthernet(Status(power, backup.Target, backup), ethernetResult);
        }

        private static void ActivateCompatiblePlan(SystemPower power, Backup backup, Guid previousActive)
        {
            try { SwitchTo(power, backup.Target); }
            catch (Win32Exception error)
            {
                if (!backup.Owned || previousActive == backup.Target ||
                    power.Active() != previousActive || (error.NativeErrorCode != 50 && error.NativeErrorCode != 87)) throw;

                // Some devices reject the power-plan personality inherited from a different template.
                // Keep the target GUID so the stored rollback continues to address the same plan.
                power.Delete(backup.Target);
                if (power.Name(backup.Target) != null)
                    throw new InvalidOperationException(error.Message + " Не удалось удалить первый вариант профиля Барс.", error);
                string failure;
                if (!power.Duplicate(previousActive, backup.Target, out failure))
                    throw new InvalidOperationException(error.Message + " Не удалось создать профиль на основе активной схемы. " + failure, error);
                power.Configure(backup.Target);
                SwitchTo(power, backup.Target);
            }
        }

        private static void SwitchTo(SystemPower power, Guid target)
        {
            if (power.Active() != target) power.Activate(target);
            if (power.Active() != target)
                throw new InvalidOperationException("Windows не подтвердила переключение схемы питания. Проверь ограничения устройства и политики организации.");
        }

        private static string Restore(SystemPower power, KioskTouchSettings.Store store, Backup backup, Func<bool, string> ethernet)
        {
            string report = null;
            Exception ethernetError = null;
            try { if (ethernet != null) report = ethernet(true); }
            catch (Exception error) { ethernetError = error; }

            try { RestorePlan(power, backup); }
            catch (Exception error)
            {
                if (ethernetError != null) throw new InvalidOperationException(error.Message + " " + ethernetError.Message, error);
                throw;
            }
            if (ethernetError != null) throw new InvalidOperationException("Прежняя схема питания включена. " + ethernetError.Message, ethernetError);
            store.Write(BackupPath, BackupName, KioskTouchSettings.Entry.Missing());
            return report;
        }

        private static void RestorePlan(SystemPower power, Backup backup)
        {
            if (power.Name(backup.Previous) == null)
                throw new InvalidOperationException("Прежняя схема питания удалена из Windows. Её идентификатор: " + backup.Previous + ".");
            SwitchTo(power, backup.Previous);
            if (backup.Owned && power.Name(backup.Target) != null)
            {
                power.Delete(backup.Target);
                if (power.Name(backup.Target) != null)
                    throw new InvalidOperationException("Прежняя схема активна, но Windows не удалила схему Барс.");
            }
        }

        private static string WithEthernet(string status, string note)
        {
            return String.IsNullOrWhiteSpace(note) ? status : status + "\nEthernet=" + note.Replace('\r', ' ').Replace('\n', ' ');
        }

        private static string Status(SystemPower power, Guid active, Backup backup, string queriedName = null)
        {
            string name = queriedName ?? power.Name(active);
            if (String.IsNullOrWhiteSpace(name)) name = active.ToString();
            name = name.Replace('\r', ' ').Replace('\n', ' ');
            bool maximum = active == Ultimate || IsUltimate(name) || (backup != null && backup.Target == active);
            return "Active=" + active + "\nScheme=" + name + "\nMaximum=" + (maximum ? "1" : "0") +
                "\nBackup=" + (backup == null ? "0" : "1");
        }

        private sealed class WindowsPower : SystemPower
        {
            private static readonly IntPtr Root = IntPtr.Zero;
            private static readonly Guid Processor = new Guid("54533251-82be-4824-96c1-47b60b740d00");
            private static readonly Guid PciExpress = new Guid("501a4d13-42af-4429-9fd1-a8218c268e20");
            private static readonly Guid Usb = new Guid("2a737441-1930-4402-8d77-b2bebba308a3");
            private static readonly Guid Wireless = new Guid("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
            private static readonly Guid Sleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20");
            private static readonly Guid Display = new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
            private static readonly Guid Disk = new Guid("0012ee47-9041-4b5d-9b77-535fba8b1442");

            public Guid Active()
            {
                IntPtr value;
                Check(PowerGetActiveScheme(Root, out value), "Не удалось прочитать активную схему питания");
                try { return (Guid)Marshal.PtrToStructure(value, typeof(Guid)); }
                finally { LocalFree(value); }
            }

            // Only used to display the active plan. Keep the original existence checks for writes.
            [DllImport("powrprof.dll")]
            private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subgroup,
                IntPtr setting, [Out] byte[] buffer, ref uint size);

            internal string ActiveName(Guid scheme)
            {
                try
                {
                    var bytes = new byte[2048];
                    uint length = (uint)bytes.Length;
                    if (PowerReadFriendlyName(Root, ref scheme, Root, Root, bytes, ref length) != 0 ||
                        length < 2 || length > bytes.Length || (length & 1) != 0) return null;
                    string value = Encoding.Unicode.GetString(bytes, 0, (int)length).TrimEnd('\0');
                    return String.IsNullOrWhiteSpace(value) || value.StartsWith("@", StringComparison.Ordinal) ? null : value;
                }
                catch (EntryPointNotFoundException) { return null; }
            }

            public string Name(Guid scheme)
            {
                // Modern Standby can hide a valid plan from /list. Address the plan by GUID.
                string output;
                int code = PowerCfg("/query " + scheme, out output);
                if (code == 1) return null;
                Check((uint)code, "Не удалось прочитать схему питания");
                var match = Regex.Match(output, @"(?im)^[^\r\n]*?" + scheme + @"[ \t]+\(([^\r\n]*)\)[ \t]*\r?$");
                return match.Success ? match.Groups[1].Value : scheme.ToString();
            }

            public bool Duplicate(Guid source, Guid target, out string failure)
            {
                // The explicit destination GUID lets a retry or rollback find a partially created plan.
                string output;
                int code = PowerCfg("/duplicatescheme " + source + " " + target, out output);
                bool exists = Name(target) != null;
                failure = exists ? null : code == 0 ? "Windows не подтвердила создание схемы." :
                    "powercfg, код " + code + ". " + output.Trim().Replace('\r', ' ').Replace('\n', ' ');
                return exists;
            }

            private static int PowerCfg(string arguments, out string output)
            {
                string system = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
                string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), system, "powercfg.exe");
                using (var process = Process.Start(new ProcessStartInfo(executable, arguments)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
                    StandardErrorEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
                }))
                {
                    var read = process.StandardOutput.ReadToEndAsync();
                    var errors = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(15000))
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        process.WaitForExit();
                        throw new TimeoutException("Windows не завершила операцию со схемой питания.");
                    }
                    output = read.GetAwaiter().GetResult();
                    string error = errors.GetAwaiter().GetResult().Trim();
                    if (process.ExitCode != 0 && error.Length != 0) output += Environment.NewLine + error;
                    return process.ExitCode;
                }
            }

            public void Configure(Guid target)
            {
                byte[] name = Encoding.Unicode.GetBytes(ManagedName + "\0");
                Check(PowerWriteFriendlyName(Root, ref target, Root, Root, name, (uint)name.Length),
                    "Не удалось задать имя схемы питания");
                Set(target, Processor, "bc5038f7-23e0-4960-96da-33abaf5935ec", 100, "Максимальное состояние процессора");
                Set(target, Processor, "893dee8e-2bef-41e0-89c6-b55d0929964c", 100, "Минимальное состояние процессора");
                Set(target, Processor, "be337238-0d82-4146-a960-4f3749d470c7", 2, "Ускорение процессора");
                Set(target, Processor, "36687f9e-e3a5-4dbf-b1dc-15eb381c6863", 0, "Приоритет производительности процессора");
                Set(target, Processor, "0cc5b647-c1df-4637-891a-dec35c318583", 100, "Минимум активных ядер");
                Set(target, PciExpress, "ee12f906-d277-404b-b6da-e5fa1a576df5", 0, "Энергосбережение PCI Express");
                Set(target, Usb, "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", 0, "Выборочная приостановка USB");
                Set(target, Wireless, "12bbebe6-58d6-4636-95bb-3217ef867c1a", 0, "Энергосбережение адаптера Wi-Fi");
                Set(target, Disk, "6738e2c4-e8a5-4a42-b16a-e040e769756e", 0, "Отключение диска при простое");
                Set(target, Display, "3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e", 7200, "Отключение экрана через два часа");
                Set(target, Sleep, "29f6c1db-86da-48c5-9fdb-f2b67b1f44da", 0, "Автоматический сон при простое");
            }

            private static void Set(Guid scheme, Guid subgroup, string setting, uint desired, string description)
            {
                var id = new Guid(setting);
                uint value;
                uint result = PowerReadACValueIndex(Root, ref scheme, ref subgroup, ref id, out value);
                if (Missing(result) || result == 50 || result == 87) return;
                Check(result, description);
                if (value != desired)
                    Check(PowerWriteACValueIndex(Root, ref scheme, ref subgroup, ref id, desired), description);
                Check(PowerReadACValueIndex(Root, ref scheme, ref subgroup, ref id, out value), description);
                if (value != desired) throw new InvalidOperationException("Windows не подтвердила параметр «" + description + "».");
            }

            public void Activate(Guid target)
            {
                Check(PowerSetActiveScheme(Root, ref target), "Windows не разрешила переключить схему питания");
            }

            public void Delete(Guid target)
            {
                string output;
                int code = PowerCfg("/delete " + target, out output);
                if (code != 0 && Name(target) != null)
                    Check((uint)code, "Не удалось удалить созданную схему питания");
            }

            private static bool Missing(uint code) { return code == 2 || code == 3 || code == 1168; }
            private static void Check(uint code, string operation)
            {
                if (code != 0) throw new Win32Exception((int)code, operation + ". Код Windows " + code + ".");
            }

            [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
            [DllImport("powrprof.dll")] private static extern uint PowerWriteFriendlyName(IntPtr root, ref Guid scheme, IntPtr subgroup, IntPtr setting, byte[] buffer, uint size);
            [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
            [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
            [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
            [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
        }
    }
}
