using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using System.Web.Script.Serialization;

namespace ServiceTool
{
    internal static class SystemInformationReader
    {
        internal static string WindowsName(string product, int build)
        {
            // Windows 11 can retain the legacy ProductName after an upgrade.
            return build >= 22000 && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase)
                ? "Windows 11" + product.Substring(10) : product;
        }

        internal static string ReadWindows()
        {
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (key == null) return "Не удалось прочитать сведения о Windows";
                int build; Int32.TryParse(Convert.ToString(key.GetValue("CurrentBuildNumber")), out build);
                return "Компьютер: " + Environment.MachineName + Environment.NewLine +
                    "Windows: " + WindowsName(Convert.ToString(key.GetValue("ProductName")), build) + Environment.NewLine +
                    "Версия: " + Convert.ToString(key.GetValue("DisplayVersion") ?? key.GetValue("ReleaseId")) + Environment.NewLine +
                    "Сборка: " + build + "." + Convert.ToString(key.GetValue("UBR")) + Environment.NewLine +
                    "Архитектура: " + (Environment.Is64BitOperatingSystem ? "x64" : "x86");
            }
        }

        // A slow storage provider must not postpone showing the CPU and memory.
        private const string HardwareScript = @"
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$ErrorActionPreference='Stop'
function Write-Part([string]$name,[scriptblock]$body) {
    try { $lines=@(& $body) }
    catch { $lines=@('Не удалось получить сведения. '+$_.Exception.Message) }
    @{section=$name;lines=$lines}|ConvertTo-Json -Compress -Depth 4
}
Write-Part cpu {
    Get-CimInstance Win32_Processor -Property Name,NumberOfCores,NumberOfLogicalProcessors,MaxClockSpeed,CurrentClockSpeed -OperationTimeoutSec 5 |
        ForEach-Object {'Модель: '+$_.Name;'Физические ядра: '+$_.NumberOfCores;'Логические потоки: '+$_.NumberOfLogicalProcessors;'Максимальная частота: '+$_.MaxClockSpeed+' МГц';'Текущая частота: '+$_.CurrentClockSpeed+' МГц'}
}
Write-Part memory {
    $m=@(Get-CimInstance Win32_PhysicalMemory -Property Capacity,SMBIOSMemoryType,ConfiguredClockSpeed -OperationTimeoutSec 5)
    if($m.Count -eq 0){return}
    $sizes=@($m|ForEach-Object {[math]::Round($_.Capacity/1GB,2)})
    'Объём: '+[math]::Round(($m|Measure-Object Capacity -Sum).Sum/1GB,2)+' ГБ ['+($sizes -join '+')+']'
    $types=@($m|ForEach-Object {switch($_.SMBIOSMemoryType){24{'DDR3'}26{'DDR4'}34{'DDR5'}default{'Не определён'}}}|Select-Object -Unique)
    'Тип: '+($types -join ' / ')
    $speeds=@($m|ForEach-Object {if($_.ConfiguredClockSpeed -gt 0){[string]$_.ConfiguredClockSpeed+' МТ/с'}else{'Не определена'}}|Select-Object -Unique)
    'Скорость памяти: '+($speeds -join ' / ')
}
Write-Part disks {
    $namespace='root/Microsoft/Windows/Storage'
    $media=@{0='Unspecified';3='HDD';4='SSD';5='SCM'}
    $bus=@('Unknown','SCSI','ATAPI','ATA','1394','SSA','Fibre Channel','USB','RAID','iSCSI','SAS','SATA','SD','MMC',$null,'File Backed Virtual','Storage Spaces','NVMe')
    try {
        $disks=@(Get-CimInstance -Namespace $namespace -ClassName MSFT_PhysicalDisk -Property FriendlyName,Manufacturer,MediaType,BusType,Size -OperationTimeoutSec 4)
        $volumes=@(Get-CimInstance -Namespace $namespace -ClassName MSFT_Volume -Property DriveLetter,SizeRemaining,Size -OperationTimeoutSec 4)
        $formatted=@(foreach($disk in $disks) {
            $type=$media[[int]$disk.MediaType]
            $interface=$bus[[int]$disk.BusType]
            if(!$type -or !$interface){throw 'Storage provider returned an unsupported disk type.'}
            'Диск: '+$disk.FriendlyName;'Производитель: '+$disk.Manufacturer;'Тип: '+$type;'Интерфейс: '+$interface;'Объём: '+[math]::Round($disk.Size/1GB,1)+' ГБ'
        })
    } catch {
        $formatted=@(Get-PhysicalDisk|ForEach-Object {'Диск: '+$_.FriendlyName;'Производитель: '+$_.Manufacturer;'Тип: '+$_.MediaType;'Интерфейс: '+$_.BusType;'Объём: '+[math]::Round($_.Size/1GB,1)+' ГБ'})
        $volumes=@(Get-Volume)
    }
    $formatted
    $volumes|Where-Object {[string]$_.DriveLetter -match '^[A-Za-z]$'}|ForEach-Object {'Раздел '+$_.DriveLetter+': свободно '+[math]::Round($_.SizeRemaining/1GB,1)+' из '+[math]::Round($_.Size/1GB,1)+' ГБ'}
}";

        internal static string[] ReadHardware(CancellationToken token, Action<int, string> publish)
        {
            var values = new string[3];
            string issue = "Сведения не получены";
            var clock = Stopwatch.StartNew();
            try
            {
                if (token.IsCancellationRequested) return values;
                if (HardwareInventory.TryRead(token, (part, text) =>
                {
                    values[part] = text;
                    PerformanceTrace.Duration("system-information.hardware." + part, clock.ElapsedMilliseconds);
                    if (publish != null) publish(part, text);
                })) return values;
                token.ThrowIfCancellationRequested();
                PerformanceTrace.Mark("system-information.hardware.fallback");
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(HardwareScript)))
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                };
                using (var process = Process.Start(start))
                {
                    process.ErrorDataReceived += delegate { };
                    process.BeginErrorReadLine();
                    try
                    {
                        while (true)
                        {
                            CheckHardwareDeadline(token, clock);
                            var read = process.StandardOutput.ReadLineAsync();
                            while (!read.IsCompleted)
                            {
                                CheckHardwareDeadline(token, clock);
                                read.Wait(75);
                            }
                            string line = read.GetAwaiter().GetResult();
                            if (line == null) break;
                            int index; string value;
                            if (!TryParseHardwareLine(line, out index, out value)) continue;
                            if (values[index] != null) continue;
                            values[index] = value;
                            PerformanceTrace.Duration("system-information.hardware." + index, clock.ElapsedMilliseconds);
                            if (publish != null) publish(index, value);
                        }
                        while (!process.WaitForExit(75)) CheckHardwareDeadline(token, clock);
                        ApplicationJournal.Result("Сведения о системе", "system.hardware.exit", process.ExitCode, "Чтение данных об оборудовании");
                        if (process.ExitCode != 0) issue = "Не удалось прочитать оборудование. Код Windows: " + process.ExitCode + ".";
                    }
                    finally
                    {
                        if (!process.HasExited)
                            try { process.Kill(); } catch (InvalidOperationException) { if (!process.HasExited) throw; }
                    }
                }
            }
            catch (OperationCanceledException) { return values; }
            catch (TimeoutException error)
            {
                issue = error.Message;
                ApplicationJournal.Event("Сведения о системе", "system.hardware.interrupted", issue + ".", "ms=" + clock.ElapsedMilliseconds);
            }
            catch (Exception error)
            {
                issue = "Не удалось прочитать оборудование. " + error.GetBaseException().Message;
                ApplicationJournal.Failure("Сведения о системе", "system.hardware.error", error);
            }
            for (int i = 0; i < values.Length; i++)
                if (values[i] == null) values[i] = issue;
            return values;
        }

        private static void CheckHardwareDeadline(CancellationToken token, Stopwatch clock)
        {
            token.ThrowIfCancellationRequested();
            if (clock.ElapsedMilliseconds >= 12000) throw new TimeoutException("Не удалось получить сведения об оборудовании за 12 секунд");
        }

        internal static string Manufacturer(string value, string model)
        {
            value = (value ?? "").Trim(); model = (model ?? "").Trim();
            model = System.Text.RegularExpressions.Regex.Replace(model, @"^(NVMe|ATA|SATA|SCSI)[\s_]+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (value.Length > 0 && !new[] { "NVMe", "ATA", "SATA", "SCSI", "(Standard disk drives)" }.ContainsIgnoreCase(value)) return value;
            foreach (string brand in new[] { "Micron", "Samsung", "Crucial", "Kingston", "SanDisk", "Seagate", "Toshiba", "Western Digital", "Intel", "KIOXIA" })
                if (model.StartsWith(brand, StringComparison.OrdinalIgnoreCase)) return brand;
            return "Не определён";
        }

        private static bool ContainsIgnoreCase(this string[] values, string value)
        { return Array.Exists(values, item => String.Equals(item, value, StringComparison.OrdinalIgnoreCase)); }

        internal static bool TryParseHardwareLine(string text, out int index, out string value)
        {
            index = -1;
            value = null;
            try
            {
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                if (data == null) return false;
                object section, raw;
                if (!data.TryGetValue("section", out section) || !data.TryGetValue("lines", out raw) ||
                    !(raw is IEnumerable) || raw is string || raw is IDictionary) return false;
                index = Array.IndexOf(new[] { "cpu", "memory", "disks" }, section as string);
                if (index < 0) return false;
                var lines = new List<string>();
                string model = "";
                foreach (object item in (IEnumerable)raw)
                {
                    string line = Convert.ToString(item, CultureInfo.CurrentCulture);
                    if (index == 2 && line.StartsWith("Диск: ", StringComparison.Ordinal)) model = line.Substring(6);
                    if (index == 2 && line.StartsWith("Производитель: ", StringComparison.Ordinal))
                        line = "Производитель: " + Manufacturer(line.Substring(15), model);
                    lines.Add(line);
                }
                value = lines.Count == 0 ? "Сведения не получены" : String.Join(Environment.NewLine, lines);
                return true;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
    }
}
