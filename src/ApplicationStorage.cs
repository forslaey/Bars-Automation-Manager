using System;
using System.IO;
using System.Security;

namespace ServiceTool
{
    internal static class ServiceFilePickerDirectory
    {
        private const string DefaultDirectory = @"C:\";
        private const string FileName = "service-executable-directory.txt";

        internal static string Read(string storage = null)
        {
            try
            {
                string path = File.ReadAllText(storage ?? ApplicationStorage.FilePath(FileName)).Trim();
                if (Path.IsPathRooted(path) && Directory.Exists(path)) return path;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException || error is ArgumentException))
                    throw;
            }
            return DefaultDirectory;
        }

        internal static void Save(string path, string storage = null)
        {
            if (!Directory.Exists(path)) return;
            storage = storage ?? ApplicationStorage.FilePath(FileName);
            string temporary = storage + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(storage));
                File.WriteAllText(temporary, path);
                if (File.Exists(storage)) File.Replace(temporary, storage, null);
                else File.Move(temporary, storage);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException)) throw;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static class ApplicationStorage
    {
#if BARS_TEST
        private static readonly string Parent = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-profile", Guid.NewGuid().ToString("N").Substring(0, 12));
#else
        private static readonly string Parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BARS");
#endif
        internal static readonly string DirectoryPath = Path.Combine(Parent, "Менеджер автоматизации Барс");
        private static readonly string Legacy = Path.Combine(Parent, "ServiceManager3000");
        internal static string MigrationWarning;

        internal static string FilePath(string name)
        {
            string current = Path.Combine(DirectoryPath, name);
            string previous = Path.Combine(Legacy, name);
            return !File.Exists(current) && File.Exists(previous) ? previous : current;
        }

        internal static void MigrateLegacy()
        {
            try { MigrateLegacy(Legacy, DirectoryPath); }
            catch (IOException ex) { MigrationWarning = "Не удалось перенести прежние настройки. Доступные прежние файлы будут использованы без потери данных. " + ex.Message; }
            catch (UnauthorizedAccessException ex) { MigrationWarning = "Не удалось перенести прежние настройки: " + ex.Message; }
            catch (SecurityException ex) { MigrationWarning = "Не удалось перенести прежние настройки: " + ex.Message; }
        }

        internal static void MigrateLegacy(string previous, string current)
        {
            foreach (string name in new string[] { "services.xml", "install-profiles.xml", "theme.txt" })
            {
                string source = Path.Combine(previous, name), destination = Path.Combine(current, name);
                if (!File.Exists(source) || File.Exists(destination)) continue;
                Directory.CreateDirectory(current);
                string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(source, temporary, false);
                    try { File.Move(temporary, destination); }
                    catch (IOException) { if (!File.Exists(destination)) throw; }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }
    }
}
