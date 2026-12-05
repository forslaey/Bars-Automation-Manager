using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;

namespace ServiceTool
{
    internal static class UserProfileReset
    {
        internal const string FileName = "Сбросить настройки менеджера.cmd";
        private static readonly UTF8Encoding ScriptEncoding = new UTF8Encoding(false);

        internal static void EnsureAvailable()
        {
            try { WriteTo(ApplicationStorage.DirectoryPath); }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException)) throw;
                Trace.TraceWarning("Не удалось подготовить файл сброса настроек менеджера. " + error.Message);
            }
        }

        internal static string WriteTo(string directory)
        {
            string parent = Path.GetDirectoryName(directory);
            CheckPath(parent);
            CheckPath(directory);
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName);
            CheckPath(path);
            string contents;
            using (var resource = typeof(UserProfileReset).Assembly.GetManifestResourceStream("BARS.ResetUserProfile"))
            {
                if (resource == null) throw new IOException("Шаблон сброса отсутствует в сборке.");
                using (var reader = new StreamReader(resource, ScriptEncoding)) contents = reader.ReadToEnd();
            }
            contents = contents.Replace("\r\n", "\n").Replace("\n", "\r\n");
            if (File.Exists(path) && File.ReadAllText(path, ScriptEncoding) == contents) return path;

            string temporary = Path.Combine(directory, ".profile-reset-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, contents, ScriptEncoding);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                return path;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static void CheckPath(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Путь к файлу сброса проходит через ссылку.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
