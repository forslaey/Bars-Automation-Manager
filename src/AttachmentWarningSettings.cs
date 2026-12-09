using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class AttachmentWarningSettings
    {
        internal const string Low = "LowRiskFileTypes";
        internal const string Medium = "ModRiskFileTypes";
        internal const string High = "HighRiskFileTypes";
        private const string PolicyPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\Associations";
        private const string BackupPath = @"Software\BARS\Manager\AttachmentWarning";
        private const string BackupName = "OriginalLowRiskFileTypesV1";
        private const string Extension = ".exe";

        internal interface Store
        {
            string ReadPolicy(string name);
            void WriteLowRisk(string value);
            string[] ReadBackup();
            void WriteBackup(string[] backup);
        }

        private sealed class UserStore : Store
        {
            public string ReadPolicy(string name)
            {
                using (var key = Registry.CurrentUser.OpenSubKey(PolicyPath))
                {
                    object value = key == null ? null : key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (value == null) return null;
                    if (key.GetValueKind(name) != RegistryValueKind.String)
                        throw new InvalidDataException("Windows: значение " + name + " должно быть строкой REG_SZ.");
                    return (string)value;
                }
            }

            public void WriteLowRisk(string value)
            {
                if (value == null)
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(PolicyPath, true))
                        if (key != null) key.DeleteValue(Low, false);
                    return;
                }
                using (var key = Registry.CurrentUser.CreateSubKey(PolicyPath))
                    key.SetValue(Low, value, RegistryValueKind.String);
            }

            public string[] ReadBackup()
            {
                using (var key = Registry.CurrentUser.OpenSubKey(BackupPath))
                {
                    object backup = key == null ? null : key.GetValue(BackupName);
                    if (backup == null) return null;
                    var values = backup as string[];
                    if (values == null || values.Length != 3 || (values[0] != "0" && values[0] != "1") ||
                        !values[1].StartsWith("=", StringComparison.Ordinal) || !ContainsExe(values[2]))
                        throw new InvalidDataException("Не удалось прочитать сохранённую политику предупреждений при открытии программ.");
                    return values;
                }
            }

            public void WriteBackup(string[] backup)
            {
                if (backup == null)
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(BackupPath, true))
                        if (key != null) key.DeleteValue(BackupName, false);
                    return;
                }
                using (var key = Registry.CurrentUser.CreateSubKey(BackupPath))
                    key.SetValue(BackupName, backup, RegistryValueKind.MultiString);
            }
        }

        private static bool IsExe(string token)
        {
            return string.Equals(token.Trim(), Extension, StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsExe(string list)
        {
            return list != null && list.Split(';').Any(IsExe);
        }

        private static string Conflict(Store store)
        {
            if (ContainsExe(store.ReadPolicy(High))) return "высокого";
            if (ContainsExe(store.ReadPolicy(Medium))) return "среднего";
            return null;
        }

        internal static IDictionary<string, string> Query(Store store = null)
        {
            store = store ?? new UserStore();
            var values = new Dictionary<string, string>();
            try
            {
                values["attachments.Backup"] = store.ReadBackup() == null ? "0" : "1";
                string low = store.ReadPolicy(Low);
                string conflict = Conflict(store);
                values["attachments.LowRisk"] = ContainsExe(low) && conflict == null ? "1" : "0";
                if (conflict != null) values["attachments.Conflict"] = conflict;
            }
            catch (Exception error) { values["attachments.Error"] = error.Message; }
            return values;
        }

        internal static void Change(bool restore, Store store = null)
        {
            store = store ?? new UserStore();
            string current = store.ReadPolicy(Low);
            var backup = store.ReadBackup();
            if (restore)
            {
                if (backup == null)
                    throw new InvalidOperationException("Менеджер не сохранял прежнее значение списка для этой учётной записи.");
                if (ContainsExe(current))
                {
                    string previous = backup[0] == "1" ? backup[1].Substring(1) : null;
                    string result = previous;
                    if (!string.Equals(current, backup[2], StringComparison.Ordinal))
                    {
                        result = string.Join(";", current.Split(';').Where(token => !IsExe(token)));
                        if (result.Length == 0 && previous == null) result = null;
                    }
                    WriteAndVerify(store, result);
                }
                store.WriteBackup(null);
                return;
            }

            string conflict = Conflict(store);
            if (conflict != null)
                throw new InvalidOperationException("Исполняемые файлы программ уже добавлены в список " + conflict + " риска. Этот список имеет приоритет.");
            if (ContainsExe(current)) return;
            string applied = string.IsNullOrEmpty(current) || current.EndsWith(";", StringComparison.Ordinal)
                ? current + Extension : current + ";" + Extension;
            if (backup == null) store.WriteBackup(new[] { current == null ? "0" : "1", "=" + current, applied });
            WriteAndVerify(store, applied);
        }

        private static void WriteAndVerify(Store store, string expected)
        {
            store.WriteLowRisk(expected);
            if (!string.Equals(store.ReadPolicy(Low), expected, StringComparison.Ordinal))
                throw new IOException("Windows не подтвердила запись политики предупреждений при открытии программ.");
        }
    }
}
