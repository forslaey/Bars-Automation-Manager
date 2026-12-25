using System;
using System.IO;
using System.Text;

namespace ServiceTool
{
    internal static class ServiceDiagnosticJournal
    {
        private static readonly object Gate = new object();
        internal static string Folder { get { return Path.Combine(ApplicationJournal.Root, "Debug", "Диагностика служб"); } }

        internal static string Append(string source, string message, string detail = null)
        {
            string module = source == "Мониторинг" ? "Мониторинг служб" : "Проверка отклика службы";
            ApplicationJournal.Event(module, "service.diagnostic", message,
                detail == null ? source : source + " | " + detail);
            DateTime now = DateTime.Now;
            string entry = String.IsNullOrEmpty(message) ? detail : detail == null ? message : message + " | " + detail;
            string line = now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + ApplicationJournal.SafeText(source) + "] " + ApplicationJournal.SafeText(entry);
            var active = ApplicationJournal.Current;
            if (active != null) { active.DiagnosticLine(now,line); return active.StorageMessage; }
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Folder);
                    string path = Path.Combine(Folder, now.ToString("yyyy-MM-dd") + ".log");
                    File.AppendAllText(path,line+Environment.NewLine,new UTF8Encoding(true));
                }
                return null;
            }
            catch (IOException error) { return "Не удалось сохранить журнал: " + error.Message; }
            catch (UnauthorizedAccessException error) { return "Не удалось сохранить журнал: " + error.Message; }
        }
    }
}
