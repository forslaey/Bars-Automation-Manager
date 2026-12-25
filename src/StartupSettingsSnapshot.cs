using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal sealed class StartupSettingsSnapshot
    {
        internal readonly LibraryInstallResult Quick, Folders;

        private StartupSettingsSnapshot(LibraryInstallResult quick, LibraryInstallResult folders)
        {
            Quick = quick;
            Folders = folders;
        }

        private sealed class Progress
        {
            internal Task<LibraryInstallResult> Quick, Folders;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Task<StartupSettingsSnapshot>, Progress>
            Scans = new System.Runtime.CompilerServices.ConditionalWeakTable<Task<StartupSettingsSnapshot>, Progress>();

        internal static Task<StartupSettingsSnapshot> Start(Func<string, LibraryInstallResult> read = null)
        {
            var progress = new Progress();
            var task = CaptureCore(read, 120000, progress);
            Scans.Add(task, progress);
            return task;
        }

        internal static StartupSettingsSnapshot Partial(Task<StartupSettingsSnapshot> scan, out string detail)
        {
            Progress progress;
            if (!Scans.TryGetValue(scan, out progress)) { detail = null; return null; }
            var quick = Volatile.Read(ref progress.Quick);
            var folders = Volatile.Read(ref progress.Folders);
            bool quickDone = quick != null && quick.IsCompleted;
            bool foldersDone = folders != null && folders.IsCompleted;
            detail = "Настройки Windows: " + (quickDone ? "результат получен" : "проверка продолжается") +
                ". Права папок Bars и DataKrat: " + (foldersDone ? "результат получен" : "проверка продолжается") + ".";
            if (!quickDone && !foldersDone) return null;
            return new StartupSettingsSnapshot(quickDone ? Completed(quick) : Failed("Проверка настроек Windows ещё выполняется."),
                foldersDone ? Completed(folders) : Failed("Проверка прав папок ещё выполняется."));
        }

        internal static StartupSettingsSnapshot Capture(Func<string, LibraryInstallResult> read = null,
            int waitMilliseconds = 120000)
        {
            return CaptureCore(read, waitMilliseconds, null).GetAwaiter().GetResult();
        }

        private static async Task<StartupSettingsSnapshot> CaptureCore(Func<string, LibraryInstallResult> read, int waitMilliseconds, Progress progress)
        {
            read = read ?? ReadSettings;
            using (var stop = new CancellationTokenSource())
            {
                var token = stop.Token;
                string group = PerformanceTrace.Enabled ? "quick-profile" : "quick";
                var quick = Task.Run(() => CaptureGroup(read, group, token));
                var folders = Task.Run(() => CaptureGroup(read, "folders", token));
                if (progress != null)
                {
                    Volatile.Write(ref progress.Quick, quick);
                    Volatile.Write(ref progress.Folders, folders);
                }
                await Task.WhenAny(Task.WhenAll(quick, folders), Task.Delay(waitMilliseconds, token)).ConfigureAwait(false);
                var results = new StartupSettingsSnapshot(Completed(quick), Completed(folders));
                stop.Cancel();
                return results;
            }
        }

        internal static LibraryInstallResult ReadSettings(string group)
        {
            var result = InitialSystemSettings.Run("query:" + group, null);
            if (group == "folders") return result;
            if (!Program.StartupElevationDeclined) CompletePasswordPolicy(result, () =>
            {
                using (var session = LibrarySession.Start(() => LibraryCancellation.Requested))
                    return session.ExecuteSystem("initial-settings", "query:passwords", "", ignored => { });
            });
            foreach (string current in new[] { "attachments", "desktop" })
                foreach (var value in InitialSystemSettings.QueryCurrentUserSetting(current))
                    result.Message += Environment.NewLine + value.Key + "=" + value.Value;
            return result;
        }

        internal static void CompletePasswordPolicy(LibraryInstallResult quick, Func<LibraryInstallResult> readElevated)
        {
            var values = WindowsComponents.Parse(quick.Message);
            string marker;
            if (!values.TryGetValue("passwords.NeedsElevation", out marker) || marker != "1") return;
            values.Remove("passwords.NeedsElevation");
            try
            {
                var result = readElevated();
                if (!LibraryPlan.Success(result.ExitCode)) throw new InvalidOperationException(result.Message);
                var policies = WindowsComponents.Parse(result.Message);
                foreach (var policy in InitialSystemSettings.PasswordPolicies)
                    if (!policies.ContainsKey(policy.Name) || String.IsNullOrWhiteSpace(policies[policy.Name]))
                        throw new InvalidOperationException("Windows не вернула параметр политики паролей: " + policy.Name + ".");
                foreach (var policy in policies) values["passwords." + policy.Key] = policy.Value;
                values.Remove("passwords.Error");
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                values["passwords.Error"] = error.NativeErrorCode == 1223 ?
                    "Повышение прав отменено. Политика паролей не проверена." : error.Message;
            }
            catch (Exception error) { values["passwords.Error"] = error.Message; }
            quick.Message = String.Join(Environment.NewLine, System.Linq.Enumerable.Select(values,
                pair => pair.Key + "=" + pair.Value.Replace('\r', ' ').Replace('\n', ' ')));
        }

        private static LibraryInstallResult CaptureGroup(Func<string, LibraryInstallResult> read, string group, CancellationToken token)
        {
            var previous = LibraryCancellation.Current;
            LibraryCancellation.Current = () => token.IsCancellationRequested;
            try
            {
                using (PerformanceTrace.Begin("settings.startup." + group))
                {
                    token.ThrowIfCancellationRequested();
                    return read(group);
                }
            }
            catch (Exception error) { return Failed(error.Message); }
            finally { LibraryCancellation.Current = previous; }
        }

        private static LibraryInstallResult Completed(Task<LibraryInstallResult> task)
        {
            return task.IsCompleted ? task.GetAwaiter().GetResult() : Failed("Истекло время ожидания проверки этой группы.");
        }

        private static LibraryInstallResult Failed(string text)
        { return new LibraryInstallResult { ExitCode = 1, Message = text, State = LibraryState.Unknown }; }
    }
}
