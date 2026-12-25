using System;
using System.IO;
using System.Text;

namespace ServiceTool
{
    // Keep the full operation in memory too, so a failed write can be retried at completion.
    internal sealed class LibraryJournal
    {
        internal const string FolderName = "Журнал установки библиотек";
        private readonly StringBuilder content = new StringBuilder();
        private readonly object sync = new object();
        private long persisted;
        private int persistedCharacters;
        internal string FilePath { get; private set; }
        internal static string Folder(string logRoot = null)
        { return Path.Combine(logRoot ?? ApplicationJournal.Root, "Журналы", FolderName, DateTime.Today.ToString("yyyy-MM-dd")); }
        internal static string ActionName(LibraryOperation operation)
        {
            return operation == LibraryOperation.Remove ? "Удаление" : operation == LibraryOperation.Reinstall ? "Переустановка" : operation == LibraryOperation.Update ? "Обновление" : "Установка";
        }
        internal LibraryJournal(string libraryRoot, LibraryOperation operation, string[] components, string logRoot = null)
        {
            string folder = Folder(logRoot); Directory.CreateDirectory(folder);
            string name = Environment.MachineName;
            foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
            string stem = "Журнал от " + name + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff");
            for (int index = 0; ; index++)
            {
                FilePath = Path.Combine(folder, stem + (index == 0 ? "" : " (" + index + ")") + ".txt");
                try { using (var file = new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { } break; }
                catch (IOException) { if (!File.Exists(FilePath)) throw; }
            }
            content.AppendLine("Менеджер автоматизации Барс — журнал работы с библиотеками")
                .AppendLine("Компьютер: " + Environment.MachineName)
                .AppendLine("Начало: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"))
                .AppendLine("Действие: " + ActionName(operation))
                .AppendLine("Папка библиотек: " + ApplicationJournal.SafeText(libraryRoot))
                .AppendLine("Выбранные компоненты:");
            foreach (string component in components) content.AppendLine("  " + ApplicationJournal.SafeText(component));
            content.AppendLine(); Save();
        }
        internal void Append(string message)
        {
            lock (sync)
            {
                string line = DateTime.Now.ToString("HH:mm:ss") + "  " + ApplicationJournal.SafeText(message) + Environment.NewLine;
                content.Append(line);
                // Append only if the previous write completed. A failed/partial write
                // is recovered atomically from the full in-memory journal.
                using (var file = new FileStream(FilePath, FileMode.Open, FileAccess.Write, FileShare.Read))
                {
                    if (file.Length == persisted && content.Length - line.Length == persistedCharacters)
                    {
                        file.Position = persisted;
                        byte[] bytes = new UTF8Encoding(false).GetBytes(line);
                        file.Write(bytes, 0, bytes.Length);
                        // Disposing publishes ordinary progress lines. Save() forces the operation checkpoint to disk.
                        persisted = file.Position;
                        persistedCharacters = content.Length;
                        return;
                    }
                }
                Save();
            }
        }
        internal void Save()
        {
            lock (sync)
            {
                string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new StreamWriter(file, new UTF8Encoding(true)))
                    { writer.Write(content.ToString()); writer.Flush(); file.Flush(true); }
                    File.Replace(temporary, FilePath, null);
                    persisted = new FileInfo(FilePath).Length;
                    persistedCharacters = content.Length;
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }
    }
}
