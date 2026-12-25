using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    // Providers can stall inside Connect even with a query timeout. A stalled request
    // owns the only slot until it exits. No background worker ever calls the form.
    internal static class HardwareInventory
    {
        private static readonly SemaphoreSlim Slot = new SemaphoreSlim(1, 1);
        internal static bool TryRead(CancellationToken token, Action<int,string> publish)
        {
            if (!Slot.Wait(0, token)) return false;
            var cpu = new TaskCompletionSource<string>();
            var memory = new TaskCompletionSource<string>();
            var disks = new TaskCompletionSource<string>();
            var limit = System.Diagnostics.Stopwatch.StartNew();
            Task.Run(() =>
            {
                try
                {
                    cpu.SetResult(Processor(token));
                    token.ThrowIfCancellationRequested();
                    memory.SetResult(Memory(token));
                    token.ThrowIfCancellationRequested();
                    disks.SetResult(Storage(token));
                }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine("WMI: " + ex.GetType().Name); }
                finally
                {
                    cpu.TrySetResult(null); memory.TrySetResult(null); disks.TrySetResult(null);
                    Slot.Release();
                }
            });
            int index = 0;
            foreach (var part in new[] { cpu.Task, memory.Task, disks.Task })
            {
                int remaining = Math.Max(0, 1800 - (int)limit.ElapsedMilliseconds);
                if (!part.Wait(remaining, token) || String.IsNullOrEmpty(part.Result)) return false;
                token.ThrowIfCancellationRequested();
                publish(index++, part.Result);
            }
            return true;
        }

        private static void Query(string fields, Action<ManagementObject> read, CancellationToken token, bool storage = false)
        {
            token.ThrowIfCancellationRequested();
            using (var search = new ManagementObjectSearcher(storage ? @"root\Microsoft\Windows\Storage" : @"root\cimv2", "SELECT " + fields))
            {
                search.Options.ReturnImmediately = true;
                search.Options.Rewindable = false;
                search.Options.Timeout = TimeSpan.FromSeconds(2);
                using (var rows = search.Get())
                    foreach (ManagementObject row in rows)
                        using (row) { token.ThrowIfCancellationRequested(); read(row); }
            }
        }

        private static string Processor(CancellationToken token)
        {
            var lines = new List<string>();
            Query("Name,NumberOfCores,NumberOfLogicalProcessors,MaxClockSpeed,CurrentClockSpeed FROM Win32_Processor", row =>
            {
                lines.Add("Модель: " + row["Name"]);
                lines.Add("Физические ядра: " + row["NumberOfCores"]);
                lines.Add("Логические потоки: " + row["NumberOfLogicalProcessors"]);
                lines.Add("Максимальная частота: " + row["MaxClockSpeed"] + " МГц");
                lines.Add("Текущая частота: " + row["CurrentClockSpeed"] + " МГц");
            }, token);
            return String.Join(Environment.NewLine, lines);
        }

        private static string Gb(object bytes, int digits)
        {
            if (bytes == null) throw new FormatException();
            return Math.Round(Convert.ToDouble(bytes) / 1073741824d, digits).ToString(CultureInfo.InvariantCulture);
        }

        private static string Memory(CancellationToken token)
        {
            var sizes = new List<string>(); var types = new List<string>(); var speeds = new List<string>();
            ulong total = 0;
            Query("Capacity,SMBIOSMemoryType,ConfiguredClockSpeed FROM Win32_PhysicalMemory", row =>
            {
                sizes.Add(Gb(row["Capacity"], 2)); total += Convert.ToUInt64(row["Capacity"]);
                int kind = Convert.ToInt32(row["SMBIOSMemoryType"]);
                string name = kind == 24 ? "DDR3" : kind == 26 ? "DDR4" : kind == 34 ? "DDR5" : "Не определён";
                if (!types.Contains(name)) types.Add(name);
                int rate = Convert.ToInt32(row["ConfiguredClockSpeed"]);
                string speed = rate > 0 ? rate + " МТ/с" : "Не определена";
                if (!speeds.Contains(speed)) speeds.Add(speed);
            }, token);
            if (sizes.Count == 0) return null;
            return "Объём: " + Gb(total, 2) + " ГБ [" + String.Join("+", sizes) + "]" + Environment.NewLine +
                "Тип: " + String.Join(" / ", types) + Environment.NewLine + "Скорость памяти: " + String.Join(" / ", speeds);
        }

        private static string Storage(CancellationToken token)
        {
            var media = new[] { "Unspecified", null, null, "HDD", "SSD", "SCM" };
            var bus = new[] { "Unknown", "SCSI", "ATAPI", "ATA", "1394", "SSA", "Fibre Channel", "USB", "RAID",
                "iSCSI", "SAS", "SATA", "SD", "MMC", null, "File Backed Virtual", "Storage Spaces", "NVMe" };
            var lines = new List<string>();
            Query("FriendlyName,Manufacturer,MediaType,BusType,Size FROM MSFT_PhysicalDisk", row =>
            {
                string model = Convert.ToString(row["FriendlyName"]);
                int type = Convert.ToInt32(row["MediaType"]), link = Convert.ToInt32(row["BusType"]);
                if (type < 0 || type >= media.Length || link < 0 || link >= bus.Length || media[type] == null || bus[link] == null)
                    throw new NotSupportedException();
                lines.Add("Диск: " + model);
                lines.Add("Производитель: " + SystemInformationReader.Manufacturer(Convert.ToString(row["Manufacturer"]), model));
                lines.Add("Тип: " + media[type]); lines.Add("Интерфейс: " + bus[link]);
                lines.Add("Объём: " + Gb(row["Size"], 1) + " ГБ");
            }, token, true);
            if (lines.Count == 0) return null;
            Query("DriveLetter,SizeRemaining,Size FROM MSFT_Volume", row =>
            {
                string drive = Convert.ToString(row["DriveLetter"]).ToUpperInvariant();
                if (drive.Length == 1 && drive[0] >= 'A' && drive[0] <= 'Z')
                    lines.Add("Раздел " + drive + ": свободно " + Gb(row["SizeRemaining"], 1) + " из " + Gb(row["Size"], 1) + " ГБ");
            }, token, true);
            return String.Join(Environment.NewLine, lines);
        }
    }
}
