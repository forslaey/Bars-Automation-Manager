using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal sealed class StartupSettingsSnapshot
    {
        internal const int MaximumWaitMilliseconds = 15000;
        internal readonly LibraryInstallResult Quick, Folders;

        private StartupSettingsSnapshot(LibraryInstallResult quick, LibraryInstallResult folders)
        {
            Quick = quick;
            Folders = folders;
        }

        internal static StartupSettingsSnapshot Capture(Func<string, LibraryInstallResult> read = null,
            int waitMilliseconds = MaximumWaitMilliseconds)
        {
            read = read ?? ReadSettings;
            using (var stop = new CancellationTokenSource())
            {
                var token = stop.Token;
                string group = PerformanceTrace.Enabled ? "quick-profile" : "quick";
                var quick = Task.Run(() => CaptureGroup(read, group, token));
                var folders = Task.Run(() => CaptureGroup(read, "folders", token));
                Task.WaitAll(new Task[] { quick, folders }, waitMilliseconds);
                var results = new StartupSettingsSnapshot(Completed(quick), Completed(folders));
                stop.Cancel();
                return results;
            }
        }

        private static LibraryInstallResult ReadSettings(string group)
        {
            var result = InitialSystemSettings.Run("query:" + group, null);
            if (group == "folders") return result;
            foreach (string current in new[] { "attachments", "desktop" })
                foreach (var value in InitialSystemSettings.QueryCurrentUserSetting(current))
                    result.Message += Environment.NewLine + value.Key + "=" + value.Value;
            return result;
        }

        private static LibraryInstallResult CaptureGroup(Func<string, LibraryInstallResult> read, string group, CancellationToken token)
        {
            var previous = LibraryCancellation.Current;
            LibraryCancellation.Current = () => token.IsCancellationRequested;
            try
            {
                using (PerformanceTrace.Begin("settings.startup." + group))
                    return read(group);
            }
            catch (Exception error) { return Failed(error.Message); }
            finally { LibraryCancellation.Current = previous; }
        }

        private static LibraryInstallResult Completed(Task<LibraryInstallResult> task)
        {
            return task.IsCompleted ? task.GetAwaiter().GetResult() : Failed("Проверка этой группы не завершилась до открытия программы.");
        }

        private static LibraryInstallResult Failed(string text)
        { return new LibraryInstallResult { ExitCode = 1, Message = text, State = LibraryState.Unknown }; }
    }
}
