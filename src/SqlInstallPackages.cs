using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ServiceTool
{
    internal sealed class SqlInstallStep
    {
        public string label { get; set; }
        public string file { get; set; }
    }

    internal static class SqlInstallPackages
    {
        internal const string ManifestName = "package.json";
        private static readonly Regex UpdateName = new Regex(@"(?:^|[^a-z])(?:kb(?:\d+)?(?![a-z0-9])|updates?(?![a-z]))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsUpdate(string path)
        {
            return !String.IsNullOrEmpty(path) && UpdateName.IsMatch(Path.GetFileNameWithoutExtension(path));
        }

        internal static string Resolve(string folder, string relative)
        {
            if (String.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
                throw new InvalidDataException("Укажи относительный путь к установщику.");
            string path;
            try { path = YandexBundleSource.LocalPath(folder, "/" + relative.Replace('\\', '/')); }
            catch (PathTooLongException error) { throw new IOException("Слишком длинный путь к файлу набора SQL «" + relative +
                "» в папке «" + folder + "».", error); }
            string extension = Path.GetExtension(path);
            if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".iso", StringComparison.OrdinalIgnoreCase) && !IsArchive(path))
                throw new InvalidDataException("Выбери установщик EXE, образ ISO или комплект ZIP.");
            return path;
        }

        internal static ILookup<string,string> ExpectedFiles()
        {
            var local = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "Microsoft® SQL Server® 2019", new[] { "SQLEXPRESS_x64_RUS.exe", "SQLServer2019-x64-RUS.iso", "SQLServer2019_Update-KB5063757-x64.exe" } },
                { "Microsoft® SQL Server® 2022", new[] { "SQLServer2022-x64-RUS.iso", "SQLServer2022-KB5125472-x64.exe" } },
                { "Microsoft® SQL Server® 2025", new[] { "SQLServer2025-x64-RUS.iso", "sqlserver2025-kb5129223-x64.exe" } },
                { "SQL Server Management Studio", new[] { "SSMS 22.zip" } }
            };
            return BundleCloudSource.Baseline()
                .Select(item => new { Folder = BundleSqlFolders.Name(item), File = Path.GetFileName(item.Path) })
                .Where(item => item.Folder != null && !local.ContainsKey(item.Folder) && IsInstallerFile(item.File))
                .Concat(local.SelectMany(group => group.Value.Select(file => new { Folder = group.Key, File = file })))
                .ToLookup(item => item.Folder, item => item.File, StringComparer.OrdinalIgnoreCase);
        }

        internal static SqlInstallStep[] Read(string folder, ILookup<string,string> catalog=null)
        {
            folder = Path.GetFullPath(folder);
            string prefix = folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string manifest = WindowsFilePath.ForIo(YandexBundleSource.LocalPath(folder, "/" + ManifestName));
            if (File.Exists(manifest))
            {
                if (new FileInfo(manifest).Length > 65536) throw new InvalidDataException("Манифест набора слишком большой.");
                var fields = new JavaScriptSerializer().Deserialize<Dictionary<string, SqlInstallStep[]>>(File.ReadAllText(manifest));
                SqlInstallStep[] steps;
                if (fields == null || !fields.TryGetValue("steps", out steps) || steps == null || steps.Length == 0 || steps.Length > 100)
                    throw new InvalidDataException("В манифесте нет корректного списка шагов.");
                foreach (var step in steps)
                {
                    if (step == null || String.IsNullOrWhiteSpace(step.label)) throw new InvalidDataException("У шага отсутствует название.");
                    Resolve(folder, step.file);
                }
                return steps;
            }
            var expected = (catalog??ExpectedFiles())[Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar))];
            var available = Discover(folder).Select(path => path.Substring(prefix.Length).Replace(Path.DirectorySeparatorChar, '/')).ToArray();
            var present = new HashSet<string>(available.Select(InstallerName), StringComparer.OrdinalIgnoreCase);
            return available.Concat(expected.Where(path => !present.Contains(InstallerName(path))))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(relative => new SqlInstallStep { file = relative, label = Path.GetFileName(relative) })
                .OrderBy(step => IsUpdate(step.file))
                .ThenBy(step => step.file, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        private static bool IsStudioArchive(string file)
        {
            if (!IsArchive(file)) return false;
            string stem = Path.GetFileNameWithoutExtension(file);
            return stem.Equals("SSMS", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(stem, @"^SSMS[ _.-]+\S", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static string InstallerName(string path)
        {
            string file = Path.GetFileName(path);
            if (IsStudioArchive(file) || (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                (file.StartsWith("vs_SSMS", StringComparison.OrdinalIgnoreCase) ||
                    file.StartsWith("SSMS-Setup", StringComparison.OrdinalIgnoreCase)))) return "SSMS";
            // A present update replaces the missing-file hint for the same SQL Server year.
            var update = Regex.Match(file, @"^SQLServer(?<year>[0-9]{4}).*-KB[0-9]+-x64\.exe$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return update.Success ? "SQLServer" + update.Groups["year"].Value + "-KB-x64.exe" : file;
        }

        static bool IsInstallerFile(string path)
        {
            string name = Path.GetFileName(path);
            return (name.StartsWith("SQLServer", StringComparison.OrdinalIgnoreCase) &&
                (name.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || name.IndexOf("-KB", StringComparison.OrdinalIgnoreCase) >= 0 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) ||
                name.Equals("SQLEXPRESS_x64_RUS.exe", StringComparison.OrdinalIgnoreCase) ||
                IsStudioArchive(name) ||
                (name.StartsWith("SSMS-Setup", StringComparison.OrdinalIgnoreCase) || name.StartsWith("vs_SSMS", StringComparison.OrdinalIgnoreCase)) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        static IEnumerable<string> Discover(string folder)
        {
            foreach (var file in WindowsFilePath.Files(folder))
                if (IsInstallerFile(file) && !WindowsFilePath.IsReparsePoint(file))
                    yield return file;
            // An offline Visual Studio layout contains payload files, while its launcher is at the root.
            if (File.Exists(WindowsFilePath.ForIo(Path.Combine(folder, "Layout.json"))) &&
                File.Exists(WindowsFilePath.ForIo(Path.Combine(folder, "Catalog.json"))))
                yield break;
            foreach (var child in WindowsFilePath.Directories(folder))
                if (!WindowsFilePath.IsReparsePoint(child))
                    foreach (var file in Discover(child)) yield return file;
        }

        internal static string[] Installed()
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            {
                const string sql = @"SOFTWARE\Microsoft\Microsoft SQL Server\";
                using (var instances = root.OpenSubKey(sql + @"Instance Names\SQL"))
                    if (instances != null) foreach (string name in instances.GetValueNames())
                    using (var setup = root.OpenSubKey(sql + Convert.ToString(instances.GetValue(name)) + @"\Setup"))
                        result.Add("SQL Server " + name + (setup == null ? "" : ", версия " + Convert.ToString(setup.GetValue("Version"))));
                using (var uninstall = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                    if (uninstall != null) foreach (string key in uninstall.GetSubKeyNames())
                    using (var product = uninstall.OpenSubKey(key))
                    {
                        string name = product == null ? "" : Convert.ToString(product.GetValue("DisplayName"));
                        if (name.IndexOf("SQL Server Management Studio", StringComparison.OrdinalIgnoreCase) >= 0)
                            result.Add(name + ", версия " + Convert.ToString(product.GetValue("DisplayVersion")));
                    }
            }
            return result.OrderBy(name => name).ToArray();
        }

        static string DiskImage(string path, string script, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
            var info = new ProcessStartInfo(powershell, "-NoProfile -NonInteractive -EncodedCommand " +
                Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop';" + script)))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.EnvironmentVariables["BARS_SQL_IMAGE"] = path;
            using (var process = Process.Start(info))
            {
                var error = process.StandardError.ReadToEndAsync();
                var output = process.StandardOutput.ReadToEndAsync();
                var clock = Stopwatch.StartNew();
                while (!process.WaitForExit(200))
                {
                    if (!token.IsCancellationRequested && clock.Elapsed < TimeSpan.FromSeconds(60)) continue;
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    token.ThrowIfCancellationRequested();
                    throw new IOException("Windows за минуту не подтвердила состояние образа SQL.");
                }
                if (process.ExitCode != 0) throw new IOException("Windows не смогла обработать образ SQL. " + error.GetAwaiter().GetResult().Trim());
                return output.GetAwaiter().GetResult().Trim();
            }
        }

        internal static bool IsArchive(string path)
        {
            return String.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);
        }

        internal sealed class LaunchResult
        {
            internal string MountedImage, StagingDirectory;
            internal System.Threading.Tasks.Task<int> Completion;
        }

        internal static LaunchResult Run(string path, CancellationToken token, Action launching = null)
        {
            if (!String.Equals(Path.GetExtension(path), ".iso", StringComparison.OrdinalIgnoreCase))
                return RunMedia(path, token, token.ThrowIfCancellationRequested);
            return PrepareCancellable(path, token, (phaseToken, commit, beginWindowsIo) => RunMedia(path, phaseToken, delegate {
                commit();
                if (launching != null) launching();
            }, beginWindowsIo));
        }

        // Cancellation releases the caller immediately. The worker keeps the image lock
        // until rollback finishes, so an immediate retry cannot detach someone else's ISO.
        internal static T PrepareCancellable<T>(string path, CancellationToken token, Func<CancellationToken,Action,Action,T> prepare)
        {
            token.ThrowIfCancellationRequested();
            var result = new System.Threading.Tasks.TaskCompletionSource<T>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            var phase = CancellationTokenSource.CreateLinkedTokenSource(token);
            phase.CancelAfter(TimeSpan.FromMinutes(2));
            int state = 0; // 0 preparing, 1 cancelled or expired, 2 committed to launch
            var stop = phase.Token.Register(delegate {
                if (Interlocked.CompareExchange(ref state, 1, 0) != 0) return;
                if (token.IsCancellationRequested) result.TrySetCanceled();
                else result.TrySetException(new TimeoutException("Время подготовки образа SQL истекло."));
            });
            System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    var phaseToken = phase.Token;
                    phaseToken.ThrowIfCancellationRequested();
                    string name;
                    using (var hash = System.Security.Cryptography.SHA256.Create())
                        name = @"Global\BARS.SqlIso." + BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))).Replace("-", "");
                    using (var gate = new Mutex(false, name))
                    {
                        try { while (!gate.WaitOne(100)) phaseToken.ThrowIfCancellationRequested(); }
                        catch (AbandonedMutexException) { }
                        try
                        {
                            phaseToken.ThrowIfCancellationRequested();
                            phase.CancelAfter(Timeout.Infinite); // Copying large SQL media has no fixed deadline.
                            var value = prepare(phaseToken, delegate {
                                phaseToken.ThrowIfCancellationRequested();
                                if (Interlocked.CompareExchange(ref state, 2, 0) != 0) throw new OperationCanceledException(phaseToken);
                            }, () => phase.CancelAfter(TimeSpan.FromMinutes(2)));
                            result.TrySetResult(value);
                        }
                        finally { gate.ReleaseMutex(); }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (token.IsCancellationRequested) result.TrySetCanceled();
                    else result.TrySetException(new TimeoutException("Время подготовки образа SQL истекло."));
                }
                catch (Exception ex)
                {
                    if (!result.TrySetException(ex)) ApplicationJournal.Failure("SQL Server и SSMS", "sql.iso.cleanup", ex);
                }
                finally { stop.Dispose(); phase.Dispose(); }
            });
            return result.Task.GetAwaiter().GetResult();
        }

        private static LaunchResult RunMedia(string path, CancellationToken token, Action commitLaunch, Action beginWindowsIo = null)
        {
            string original = path;
            SqlIsoAttachment attachment = null;
            bool launched = false;
            string stage = null;
            string image = null;
            try
            {
                if (RequiresShortPath(path))
                {
                    stage = Path.Combine(Path.GetTempPath(), "BarsSql-" + Guid.NewGuid().ToString("N").Substring(0, 10));
                    ToolsDeployment.SafePath(stage);
                    Directory.CreateDirectory(stage);
                    path = StageMedia(original, stage, token);
                }
                token.ThrowIfCancellationRequested();
                if (Path.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase)) image = path;
                if (image != null)
                {
                    if (beginWindowsIo != null) beginWindowsIo();
                    string alreadyAttached=DiskImage(image,"(Get-DiskImage -ImagePath $env:BARS_SQL_IMAGE).Attached",token);
                    if (String.Equals(alreadyAttached,"False",StringComparison.OrdinalIgnoreCase))
                        attachment=SqlIsoAttachment.Mount(image,token);
                    else if (!String.Equals(alreadyAttached,"True",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Windows не подтвердила состояние образа SQL.");
                    token.ThrowIfCancellationRequested();
                    string drive = DiskImage(image, "(Get-DiskImage -ImagePath $env:BARS_SQL_IMAGE | Get-Volume | Where-Object DriveLetter | Select-Object -First 1).DriveLetter",token);
                    if (drive.Length != 1 || drive[0] < 'A' || drive[0] > 'Z') throw new IOException("У образа нет буквы диска.");
                    path = drive + @":\setup.exe";
                }
                using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    SoftwareTrust.Signature(path, "Microsoft Corporation");
                    string arguments=Path.GetFileName(path).StartsWith("vs_SSMS",StringComparison.OrdinalIgnoreCase)
                        ? (File.Exists(Path.Combine(Path.GetDirectoryName(path),"Layout.json"))?"--wait --noWeb":"--wait") : "";
                    token.ThrowIfCancellationRequested();
                    commitLaunch();
                    Process wizard = LaunchInstaller(path, arguments, Process.Start);
                    launched = true;
                    if (attachment != null) attachment.KeepForWizard();
                    return new LaunchResult { MountedImage = image, StagingDirectory = stage, Completion = WaitForInstaller(wizard) };
                }
            }
            catch (Exception error)
            {
                if (error is OperationCanceledException) throw;
                throw new IOException("Не удалось запустить мастер SQL из «" + original + "». " + error.Message, error);
            }
            finally
            {
                if (attachment != null) attachment.Dispose();
                if (!launched)
                {
                    if (stage != null) PackageZipExtraction.CleanupFolder(stage, "Не удалось удалить временный набор SQL: ", null);
                }
            }
        }

        internal static async System.Threading.Tasks.Task RunInInstallerQueue(
            Func<System.Threading.Tasks.Task> run, CancellationToken token, Action<string> waiting)
        {
            const string label = "мастер SQL Server и SSMS";
            using (await WindowsOperationQueue.EnterAsync(() => waiting(WindowsOperationQueue.WaitingMessage),
                () => token.IsCancellationRequested, owner: label))
            using (await WindowsOperationQueue.EnterAsync(() => waiting(WindowsOperationQueue.WaitingFor(WindowsOperationQueue.Resource.BarsPrograms)),
                () => token.IsCancellationRequested, WindowsOperationQueue.Resource.BarsPrograms, label))
            {
                token.ThrowIfCancellationRequested();
                await run();
            }
        }

        internal static Process LaunchInstaller(string path, string arguments, Func<ProcessStartInfo, Process> start)
        {
            var info = new ProcessStartInfo(path, arguments)
            { WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = true, Verb = "runas" };
            var process = start(info);
            if (process == null) throw new IOException("Мастер установки не запущен.");
            return process;
        }

        internal static System.Threading.Tasks.Task<int> WaitForInstaller(Process process)
        {
            return System.Threading.Tasks.Task.Run(() =>
            {
                using (process)
                {
                    process.WaitForExit();
                    return process.ExitCode;
                }
            });
        }

        internal static bool RequiresShortPath(string path)
        {
            // Reserve room for paths constructed by SQL Setup and Visual Studio bootstrapper.
            return path.Length > 180;
        }

        internal static string StageMedia(string source, string destination, CancellationToken token)
        {
            string target = Path.Combine(destination, Path.GetFileName(source));
            if (Path.GetExtension(source).Equals(".iso", StringComparison.OrdinalIgnoreCase))
                CopyMedia(source, target, token);
            else
                CopyLayout(Path.GetDirectoryName(source), destination, token);
            return target;
        }

        private static void CopyLayout(string source, string destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ToolsDeployment.SafePath(source);
            Directory.CreateDirectory(WindowsFilePath.ForIo(destination));
            foreach (string file in WindowsFilePath.Files(source))
                CopyMedia(file, Path.Combine(destination, Path.GetFileName(file)), token);
            foreach (string child in WindowsFilePath.Directories(source))
                CopyLayout(child, Path.Combine(destination, Path.GetFileName(child)), token);
        }

        private static void CopyMedia(string source, string target, CancellationToken token)
        {
            ToolsDeployment.SafePath(source);
            using (var input = File.OpenRead(WindowsFilePath.ForIo(source)))
            using (var output = new FileStream(WindowsFilePath.ForIo(target), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[128 * 1024];
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, count);
                }
            }
        }

        internal static bool ShowsKeys(string folder, string installer)
        {
            string package = Path.GetFileName(folder);
            string file = Path.GetFileName(installer);
            return !((package.IndexOf("2019", StringComparison.OrdinalIgnoreCase) >= 0 &&
                package.IndexOf("Express", StringComparison.OrdinalIgnoreCase) >= 0 ||
                file.StartsWith("SQLEXPRESS", StringComparison.OrdinalIgnoreCase) &&
                package.IndexOf("2019", StringComparison.OrdinalIgnoreCase) >= 0 ||
                file.StartsWith("vs_SSMS", StringComparison.OrdinalIgnoreCase) ||
                file.StartsWith("SSMS", StringComparison.OrdinalIgnoreCase) ||
                file.IndexOf("-KB", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        internal static string KeyFile(string folder, string installer)
        {
            if (!ShowsKeys(folder, installer)) return null;
            var roots = new[] { Path.GetDirectoryName(installer), folder }.Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                string path = YandexBundleSource.LocalPath(root, "/" + SqlKeyEnvelope.FileName);
                if (File.Exists(WindowsFilePath.ForIo(path))) return path;
            }
            foreach (string root in roots)
                foreach (string name in new[] { "ket.txt", "key.txt", "Ключи установки.txt" })
                {
                    string path = YandexBundleSource.LocalPath(root, "/" + name);
                    if (File.Exists(WindowsFilePath.ForIo(path))) return path;
                }
            return null;
        }

        internal static string ReadKeys(string path, string masterPassword = null)
        {
            bool encrypted = Path.GetFileName(path).Equals(SqlKeyEnvelope.FileName, StringComparison.OrdinalIgnoreCase);
            using (var stream = File.OpenRead(WindowsFilePath.ForIo(path)))
            {
                int limit = encrypted ? SqlKeyEnvelope.MaximumEnvelopeBytes : SqlKeyEnvelope.MaximumPlainBytes;
                if (stream.Length > limit) throw new InvalidDataException("Файл ключей превышает допустимый размер.");
                byte[] bytes;
                using (var reader = new BinaryReader(stream)) bytes = reader.ReadBytes(checked((int)stream.Length));
                try
                {
                    if (encrypted) return SqlKeyEnvelope.Open(bytes, masterPassword ?? WorkstationMasterPassword.Read());
                    try
                    {
                        using (var data = new MemoryStream(bytes))
                        using (var reader = new StreamReader(data, new UTF8Encoding(false, true), true))
                            return reader.ReadToEnd();
                    }
                    catch (DecoderFallbackException) { return Encoding.GetEncoding(1251).GetString(bytes); }
                }
                finally { Array.Clear(bytes, 0, bytes.Length); }
            }
        }
    }
}
