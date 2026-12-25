using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;

namespace ServiceTool
{
    internal static class AnyDeskProfileReset
    {
        internal const string Caption = "Сбросить профиль";
        internal const string Warning = "После сброса ID клиента AnyDesk изменится. Прежний ID и связанный с ним псевдоним " +
            "потребуется перепроверить. Текущий удалённый сеанс прервётся. Может потребоваться вновь настроить постоянный доступ.\r\n\r\n" +
            "Барс сохранит резервные копии файлов профиля. Продолжить с локальной консоли?";

        internal static string CurrentUserSid()
        {
            using (var identity = WindowsIdentity.GetCurrent()) return identity.User.Value;
        }

        internal static LibraryInstallResult Run(string sid, Action<string> progress)
        {
            if (!String.Equals(CurrentUserSid(), sid, StringComparison.Ordinal))
                throw new InvalidOperationException("Для сброса запусти Барс с правами администратора под той же учётной записью Windows.");

            var installation = SoftwareDetection.Check("anydesk", true, true);
            if (installation.State != LibraryState.Installed)
                throw new IOException("Стандартная установка AnyDesk не подтверждена.");

            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string[] paths = Profiles(common, roaming);
            if (paths.Length == 0)
                return new LibraryInstallResult { ExitCode = 0, State = LibraryState.Installed,
                    Message = "Файлы профиля AnyDesk не найдены. Проверь ID при следующем запуске." };

            var backups = SoftwareInstaller.WithAnyDeskStopped(installation.Executable, progress, "сброса профиля",
                () => BackUpProfiles(paths, progress), resettingProfile: true);
            return new LibraryInstallResult { ExitCode = 0, State = LibraryState.Installed,
                Message = backups.Length == 0 ? "Файлы профиля AnyDesk уже отсутствуют." :
                    "Профиль AnyDesk сброшен. Новый ID появится после запуска клиента." };
        }

        internal static string[] Profiles(string common, string roaming)
        {
            if (String.IsNullOrEmpty(common) || String.IsNullOrEmpty(roaming))
                throw new IOException("Не удалось определить папки профиля AnyDesk.");
            return new[] { common, roaming }.Select(root =>
            {
                string path = Path.Combine(root, "AnyDesk", "service.conf");
                ToolsDeployment.SafePath(path);
                return path;
            }).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray();
        }

        internal static string[] BackUpProfiles(string[] paths, Action<string> progress)
        {
            var renamed = new List<KeyValuePair<string, string>>();
            string suffix = ".bars-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" +
                Guid.NewGuid().ToString("N").Substring(0, 8) + ".bak";
            try
            {
                foreach (string path in paths)
                {
                    ToolsDeployment.SafePath(path);
                    if (!File.Exists(path)) continue;
                    string backup = path + suffix;
                    File.Move(path, backup);
                    renamed.Add(new KeyValuePair<string, string>(path, backup));
                }
            }
            catch
            {
                for (int i = renamed.Count - 1; i >= 0; i--)
                {
                    var item = renamed[i];
                    try { File.Move(item.Value, item.Key); }
                    catch (IOException) { progress("Профиль нужно восстановить из " + item.Value); }
                    catch (UnauthorizedAccessException) { progress("Профиль нужно восстановить из " + item.Value); }
                }
                throw;
            }

            foreach (var item in renamed)
                progress("Копия прежнего профиля AnyDesk: " + item.Value);
            return renamed.Select(item => item.Value).ToArray();
        }
    }
}

