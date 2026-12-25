using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static partial class LibraryDevExpress
    {
        internal const string FileName = "12.devexpress.7z";
        internal const string Removing = "Удаляем регистрацию библиотек…";
        private const string Installing = "Устанавливаем библиотеки…";
        private const string RegistryPath = @"SOFTWARE\BARS\Manager\DevExpress";
        private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        private const string InstallRoot = @"C:\Program Files (x86)\DataKrat";
        private static readonly StringComparer IdentityComparer = StringComparer.OrdinalIgnoreCase;

        [ComImport, Guid("e707dcde-d1cd-11d2-bab9-00c04f8eceae"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAssemblyCache
        {
            [PreserveSig] int UninstallAssembly(int flags, [MarshalAs(UnmanagedType.LPWStr)] string identity, IntPtr reference, out int disposition);
            [PreserveSig] int QueryAssemblyInfo(int flags, [MarshalAs(UnmanagedType.LPWStr)] string identity, IntPtr info);
            [PreserveSig] int CreateAssemblyCacheItem(int flags, IntPtr reserved, out IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string identity);
            [PreserveSig] int CreateAssemblyScavenger(out IntPtr scavenger);
            [PreserveSig] int InstallAssembly(int flags, [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr reference);
        }

        [DllImport("fusion.dll")]
        private static extern int CreateAssemblyCache(out IAssemblyCache cache, int reserved);

        internal static void VerifyPrerequisite(LibraryPackage package)
        {
            if (!IsArchive(package) || (package.Version != "8.2" && package.Version != "13.2.7")) return;
            // Read-only preflight runs before elevation; the worker provisions missing NetFx3.
            if (package.Version == "8.2" && !LegacyRuntimePresent()) return;
            string identity = "System.Windows.Interactivity, Version=4.0.5.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
            using (var cache = new AssemblyCache(ForVersion(package.Version), new[] { identity })) { }
        }

        private static bool LegacyRuntimePresent()
        {
            if (!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "Microsoft.NET", "Framework", "v2.0.50727", "mscorwks.dll"))) return false;
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32))
            using (var setup = machine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v3.5"))
                return setup != null && Convert.ToString(setup.GetValue("Install")) == "1";
        }

        internal static void EnsureLegacyRuntime(Action<string> progress)
        {
            if (LegacyRuntimePresent()) return;
            LibraryCancellation.Check();
            progress("Включаем .NET Framework 3.5 для DevExpress 8.2. Перезагрузка не выполняется");
            LibraryInstallResult result;
            try
            {
                string source = LocalNet35Source();
                if (source.Length != 0) progress("Используем локальный источник .NET Framework 3.5: " + source);
                result = WindowsComponents.Run(WindowsComponents.EnableLocalScript(WindowsComponents.NetFx3, source), progress,
                    workingMessage: "Windows устанавливает .NET Framework 3.5. Перезагрузка не выполняется…");
            }
            catch (Exception error)
            {
                if (error is OperationCanceledException) throw;
                throw new IOException("Windows не смогла включить .NET Framework 3.5. Регистрация DevExpress 8.2 не изменялась. " +
                    error.Message + " Скачивание отключено. Если файлы компонента удалены из Windows, выбери локальную папку sources\\sxs от этой версии Windows в разделе «Компоненты».", error);
            }
            if (!LibraryPlan.Success(result.ExitCode))
                throw new IOException("Не удалось автоматически включить .NET Framework 3.5. DevExpress 8.2 не изменён. " +
                    result.Message + " При недоступной загрузке Windows выбери sources\\sxs от этой версии Windows в разделе «Компоненты».");
            if ((result.Message ?? "").Contains(WindowsComponents.RestartMarker))
                throw new InvalidOperationException("Windows включила .NET Framework 3.5, но требует перезагрузку. Автоматическая перезагрузка не выполнялась; операция DevExpress 8.2 остановлена.");
            if (!LegacyRuntimePresent()) throw new IOException("Windows не подтвердила доступность .NET Framework 3.5. Операция DevExpress 8.2 не выполнялась.");
            LibraryCancellation.Check();
            progress(".NET Framework 3.5 включён и проверен");
        }

        private static string LocalNet35Source()
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType != DriveType.CDRom || !drive.IsReady) continue;
                    string source = Path.Combine(drive.RootDirectory.FullName, "sources", "sxs");
                    if (Directory.Exists(source) && Directory.GetFiles(source, "*netfx3*ondemand*.cab").Length != 0) return source;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return "";
        }

        private sealed class AssemblyCache : IDisposable
        {
            private readonly Profile profile;
            private IAssemblyCache modern;

            internal AssemblyCache(Profile profile, IEnumerable<string> identities)
            {
                this.profile = profile;
                try
                {
                    if (profile.InventoryVersion == "13.2.7") { RunLegacy("/l BARS.Nonexistent.Prerequisite.Probe"); return; }
                    var scopes = identities.Select(id => UsesLegacyGac(profile, new AssemblyName(id))).Distinct().ToArray();
                    if (scopes.Contains(false)) Marshal.ThrowExceptionForHR(CreateAssemblyCache(out modern, 0));
                    if (scopes.Contains(true)) OpenLegacy();
                }
                catch { Dispose(); throw; }
            }

            private void OpenLegacy()
            {
                string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "Microsoft.NET", "Framework", "v2.0.50727", "mscorwks.dll");
                if (!File.Exists(runtime)) throw new InvalidOperationException(
                    "Для старых библиотек DevExpress требуется .NET Framework 3.5. Включи его в разделе «Компоненты Windows» и повтори установку.");
                RunLegacy("/l BARS.Nonexistent.Prerequisite.Probe");
            }

            private void RunLegacy(string arguments)
            {
                string file = EmbeddedHelpers.PrepareLegacyGac(profile.InventoryVersion == "13.2.7");
                using (var executable = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var config = File.Open(file + ".config", FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var resources = profile.InventoryVersion == "13.2.7" ?
                    File.Open(Path.Combine(Path.GetDirectoryName(file), "gacutlrc.dll"), FileMode.Open, FileAccess.Read, FileShare.Read) : null)
                {
                    EmbeddedHelpers.VerifyGacResource(executable, profile.InventoryVersion == "13.2.7" ? "BARS.DevExpressModernGac" : "BARS.DevExpressLegacyGac");
                    if (resources != null)
                    {
                        EmbeddedHelpers.VerifyGacResource(resources, "BARS.DevExpressGacResources");
                        EmbeddedHelpers.VerifyGacResource(config, "BARS.DevExpressModernGacConfig");
                    }
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    bool timedOut = false;
                    int code;
                    try { code = LibraryProcess.Run(new System.Diagnostics.ProcessStartInfo(file, arguments) {
                        UseShellExecute = false, CreateNoWindow = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                        WorkingDirectory = Path.GetDirectoryName(file)
                    }, _ => { }, () => LibraryCancellation.Requested || (timedOut = clock.ElapsedMilliseconds > 45000)); }
                    catch (OperationCanceledException error)
                    {
                        if (timedOut && !LibraryCancellation.Requested)
                            throw new TimeoutException("Превышено время регистрации старой библиотеки DevExpress", error);
                        throw;
                    }
                    if (timedOut) throw new TimeoutException("Превышено время регистрации старой библиотеки DevExpress");
                    LibraryCancellation.Check();
                    if (code != 0) throw new IOException("Модуль регистрации DevExpress завершился с кодом " + code +
                        ". Проверь компоненты .NET и права администратора. Установка не подтверждена.");
                }
            }

            internal void Install(string identity, string file)
            {
                if (profile.LegacyRuntime || profile.InventoryVersion == "13.2.7") RunLegacy("/i " + LibraryPlan.Quote(file));
                else Marshal.ThrowExceptionForHR(modern.InstallAssembly(0, file, IntPtr.Zero));
            }

            internal void InstallMany(IEnumerable<KeyValuePair<string, string>> files)
            {
                var pending = files.ToArray();
                if (pending.Length == 0) return;
                if (!profile.LegacyRuntime && profile.InventoryVersion != "13.2.7")
                { foreach (var file in pending) { LibraryCancellation.Check(); Install(file.Key, file.Value); } return; }
                RunList("/il", pending.Select(file => file.Value));
            }

            internal void UninstallMany(IEnumerable<string> identities)
            {
                var pending = identities.ToArray();
                if (pending.Length == 0) return;
                if (!profile.LegacyRuntime && profile.InventoryVersion != "13.2.7")
                { foreach (var id in pending) { LibraryCancellation.Check(); Uninstall(id); } return; }
                RunList("/ul", pending.Select(id => id.Replace(", ", ",")));
            }

            private void RunList(string command, IEnumerable<string> values)
            {
                string helper = EmbeddedHelpers.PrepareLegacyGac(profile.InventoryVersion == "13.2.7");
                string list = Path.Combine(Path.GetDirectoryName(helper), "gac-list-" + Guid.NewGuid().ToString("N") + ".txt");
                try
                {
                    var entries = values.ToArray();
                    var encoding = System.Text.Encoding.GetEncoding(0, System.Text.EncoderFallback.ExceptionFallback,
                        System.Text.DecoderFallback.ExceptionFallback);
                    try { foreach (string value in entries) encoding.GetBytes(value); }
                    catch (System.Text.EncoderFallbackException)
                    {
                        foreach (string value in entries) { LibraryCancellation.Check(); RunLegacy((command == "/il" ? "/i " : "/u ") + LibraryPlan.Quote(value)); }
                        return;
                    }
                    // Bound each registrar invocation; hundreds of cold GAC writes can exceed
                    // the per-process deadline even though the registrar is making progress.
                    for (int offset = 0; offset < entries.Length; offset += 32)
                    {
                        LibraryCancellation.Check();
                        File.WriteAllLines(list, entries.Skip(offset).Take(32), encoding);
                        RunLegacy(command + " " + LibraryPlan.Quote(list));
                    }
                }
                finally { if (File.Exists(list)) File.Delete(list); }
            }

            internal void Uninstall(string identity)
            {
                if (profile.LegacyRuntime || profile.InventoryVersion == "13.2.7") RunLegacy("/u " + LibraryPlan.Quote(identity));
                else { int disposition; Marshal.ThrowExceptionForHR(modern.UninstallAssembly(0, identity.Replace(", ", ","), IntPtr.Zero, out disposition)); }
            }
            public void Dispose()
            {
                if (modern != null) { Marshal.ReleaseComObject(modern); modern = null; }
            }
        }

        private static RegistryKey Machine()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
        }

        private sealed class Receipt
        {
            internal string[] Required;
            internal HashSet<string> Owned;
            internal bool Complete;
        }

        private static Receipt Read(RegistryKey key, string version)
        {
            var data = key == null ? null : key.GetValue(version) as string[];
            if (data == null) return null;
            if (data.Length < 2 || (data[0] != "pending" && data[0] != "installed") ||
                data.Skip(1).Any(line => line.Length < 2 || (line[0] != '+' && line[0] != '-')))
                throw new InvalidDataException("Не удалось прочитать запись установки DevExpress " + version);
            return new Receipt
            {
                Complete = data[0] == "installed",
                Required = data.Skip(1).Select(line => line.Substring(1)).ToArray(),
                Owned = new HashSet<string>(data.Skip(1).Where(line => line[0] == '+').Select(line => line.Substring(1)), IdentityComparer)
            };
        }

        private static void Save(RegistryKey key, string version, Receipt receipt)
        {
            var data = new[] { receipt.Complete ? "installed" : "pending" }
                .Concat(receipt.Required.Select(identity => (receipt.Owned.Contains(identity) ? "+" : "-") + identity)).ToArray();
            key.SetValue(version, data, RegistryValueKind.MultiString);
            key.Flush();
        }

        private static string Identity(AssemblyName name)
        {
            return name.FullName + ", ProcessorArchitecture=" + name.ProcessorArchitecture;
        }

        private static bool UsesLegacyGac(Profile profile, AssemblyName name)
        {
            // The 13.2.7 Silverlight Interactivity assembly is installed in the CLR 2.0 cache.
            return profile.LegacyRuntime || (profile.InventoryVersion == "13.2.7" && name.Name == "System.Windows.Interactivity" &&
                name.Version.Equals(new Version(4, 0, 5, 0)));
        }

        private static string RegisteredPath(Profile profile, string identity)
        {
            var name = new AssemblyName(identity);
            string area = name.ProcessorArchitecture == ProcessorArchitecture.MSIL ? "GAC_MSIL" :
                name.ProcessorArchitecture == ProcessorArchitecture.Amd64 ? "GAC_64" : "GAC_32";
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string token = BitConverter.ToString(name.GetPublicKeyToken()).Replace("-", "").ToLowerInvariant();
            string culture = name.CultureInfo == null ? "" : name.CultureInfo.Name;
            string entry = name.Version + "_" + culture + "_" + token;
            string path = UsesLegacyGac(profile, name)
                ? Path.Combine(windows, "assembly", area, name.Name, entry, name.Name + ".dll")
                : Path.Combine(windows, "Microsoft.NET", "assembly", area, name.Name, "v4.0_" + entry, name.Name + ".dll");
            return File.Exists(path) ? path : null;
        }

        private static bool Registered(Profile profile, string identity) { return RegisteredPath(profile, identity) != null; }

        internal static LibraryCheck Check(LibraryPackage package)
        {
            if (!IsPackage(package)) return null;
            var profile = ForVersion(package.Version);
            using (var machine = Machine())
            using (var key = machine.OpenSubKey(RegistryPath))
            {
                var receipt = Read(key, package.Version);
                if (receipt == null) return null;
                if (receipt.Complete && receipt.Required.All(identity => Registered(profile, identity)) &&
                    Inventory(profile).All(path => File.Exists(Path.Combine(InstallRoot, profile.Folder, path))))
                    return LibraryVersions.Known(package, package.Version, "Регистрация библиотек подтверждена");
                return new LibraryCheck { Package = package, State = LibraryState.Missing, HasProduct = true,
                    Detail = "Установка прервана или часть библиотек отсутствует. Можно восстановить установку или удалить её." };
            }
        }

        private sealed class Legacy
        {
            internal RegistryView View;
            internal string Directory;
            internal bool MissingUninstaller;
        }

        private static Legacy LegacyRegistration(LibraryPackage package)
        {
            var profile = ForVersion(package.Version);
            Legacy found = null;
            foreach (var view in LibraryDetection.Views())
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (var key = machine.OpenSubKey(UninstallPath + "\\" + package.UninstallKey))
            {
                if (key == null || LibraryVersions.Compare(Convert.ToString(key.GetValue("DisplayVersion")), package.Version) != 0) continue;
                string directory = Convert.ToString(key.GetValue("InstallLocation")).TrimEnd('\\');
                if (!Path.IsPathRooted(directory) || !profile.HasFolderName(Path.GetFileName(directory))) continue;
                string expected = Path.Combine(directory, "unins000.exe");
                if (!IdentityComparer.Equals(Convert.ToString(key.GetValue("UninstallString")).Trim().Trim('"'), expected)) continue;
                bool missing = false;
                try { File.GetAttributes(expected); }
                catch (FileNotFoundException) { missing = true; }
                catch (DirectoryNotFoundException) { missing = true; }
                if (found != null) throw new InvalidOperationException("Найдено несколько записей установки " + package.Name + ".");
                found = new Legacy { View = view, Directory = directory, MissingUninstaller = missing };
            }
            return found;
        }

        internal static bool CanRemoveWithoutInstaller(LibraryPackage package)
        {
            if (!IsPackage(package)) return false;
            var legacy = LegacyRegistration(package);
            return legacy == null ? InstalledFolders(ForVersion(package.Version)).Any(Directory.Exists) : legacy.MissingUninstaller;
        }

        internal static LibraryCheck CheckRemainingFolder(LibraryPackage package)
        {
            if (!CanRemoveWithoutInstaller(package) || !InstalledFolders(ForVersion(package.Version)).Any(Directory.Exists)) return null;
            return new LibraryCheck { Package = package, State = LibraryState.Missing, HasProduct = true,
                Detail = "Папка библиотек найдена. Можно установить библиотеки или удалить папку выбранной версии." };
        }

        private static void RemoveLegacyRegistration(LibraryPackage package, Legacy legacy)
        {
            if (legacy == null) return;
            var current = LegacyRegistration(package);
            if (current == null) return;
            if (!current.MissingUninstaller || current.View != legacy.View || !IdentityComparer.Equals(current.Directory, legacy.Directory))
                throw new IOException("Запись старой установки изменилась. Повтори проверку.");
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, legacy.View))
            using (var uninstall = machine.OpenSubKey(UninstallPath, true))
                uninstall.DeleteSubKeyTree(package.UninstallKey, false);
        }

        private static string ArchiveFolder(Profile profile, string extracted, bool combined)
        {
            var matches = Directory.GetDirectories(extracted).Where(path => profile.HasFolderName(Path.GetFileName(path))).ToArray();
            if (matches.Length == 1)
            {
                if (combined || (Directory.GetDirectories(extracted).Length == 1 && Directory.GetFiles(extracted).Length == 0))
                    return matches[0];
            }
            if (!combined && matches.Length == 0 && File.Exists(SafePath(extracted, Inventory(profile)[0])))
                return extracted;
            throw new InvalidDataException("В архиве должна быть одна папка с библиотеками " + profile.Display + ".");
        }

        private static bool ExpectedIdentity(Profile profile, AssemblyName assembly, string file)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (profile.LegacyRuntime && LegacyWpfDesignNames.Contains(name))
                name = name.Remove(name.IndexOf(".dll.", StringComparison.OrdinalIgnoreCase), 4);
            if (!IdentityComparer.Equals(assembly.Name, name)) return false;
            var token = BitConverter.ToString(assembly.GetPublicKeyToken() ?? new byte[0]).Replace("-", "").ToLowerInvariant();
            return token == "b88d1754d700e49a" || token == "31bf3856ad364e35" || token == "4c3bc44151be4b47" ||
                   token == "95fc6c5621878f0a" || token == "9b171c9fd64da1d1";
        }

        private static Dictionary<string, string> ArchiveAssemblies(Profile profile, string folder)
        {
            var files = new Dictionary<string, string>(IdentityComparer);
            var version = new Version(profile.Version);
            string core = "DevExpress.Data.v" + version.Major + "." + version.Minor;
            foreach (string relative in Inventory(profile))
            {
                LibraryCancellation.Check();
                string file = SafePath(folder, relative);
                if (!File.Exists(file))
                    throw new InvalidDataException("В " + profile.Display + " отсутствует библиотека " + relative + ".");
                var assembly = AssemblyName.GetAssemblyName(file);
                if (!ExpectedIdentity(profile, assembly, file) || (IdentityComparer.Equals(assembly.Name, core) &&
                    (assembly.Version.Major != version.Major || assembly.Version.Minor != version.Minor ||
                     (version.Build >= 0 && assembly.Version.Build != version.Build) ||
                     (version.Revision >= 0 && assembly.Version.Revision != version.Revision))))
                    throw new InvalidDataException("В " + profile.Display + " найдена библиотека другой версии или с другим именем: " + relative + ".");
                string identity = Identity(assembly);
                string first;
                if (!files.TryGetValue(identity, out first)) files.Add(identity, file);
                else
                {
                    // The original 13.2.7 installer registers its Silverlight translations last.
                    if (profile.InventoryVersion == "13.2.7" && IdentityComparer.Equals(relative, @"Silverlight\ru\" + assembly.Name + ".dll") &&
                        IdentityComparer.Equals(first, Path.Combine(folder, @"Framework\ru", assembly.Name + ".dll")))
                    {
                        files[identity] = file;
                        continue;
                    }
                    if (!SameFile(file, first))
                        throw new InvalidDataException("В архиве найдены разные сборки с одинаковым именем: " + relative + ".");
                    if (IdentityComparer.Equals(assembly.Name, Path.GetFileNameWithoutExtension(file))) files[identity] = file;
                }
            }
            return files;
        }

        internal static int ValidateExtracted(LibraryPackage package, string extracted)
        {
            var profile = ForVersion(package.Version);
            if (!IsArchive(package)) throw new InvalidOperationException("Неизвестный архив DevExpress.");
            return ArchiveAssemblies(profile, ArchiveFolder(profile, extracted, Combined(package.RelativePath))).Count;
        }

        internal static LibraryInstallResult Install(LibraryPackage package, string verified, Action<string> progress,
            Func<LibraryInstallResult> removeLegacy)
        {
            if (!IsArchive(package)) throw new InvalidOperationException("Неизвестный архив DevExpress.");
            var profile = ForVersion(package.Version);
            string extracted;
            var requested = LibraryCancellation.Current;
            using (var cancel = new CancellationTokenSource())
            using (var done = new ManualResetEvent(false))
            {
                var watcher = new Timer(_ => { if (requested != null && requested()) cancel.Cancel(); }, null, 0, 100);
                try
                {
                    progress(Installing);
                    extracted = ToolArchives.Extract(verified, cancel.Token,
                        p => { if (p.CleanupWarning) progress(p.Stage); }, false, "payload",
                        Combined(package.RelativePath) ? profile.Folder : null, useBundled7Zip: true);
                }
                finally { watcher.Dispose(done); done.WaitOne(); }
            }
            try
            {
                string folder = ArchiveFolder(profile, extracted, Combined(package.RelativePath));
                var files = ArchiveAssemblies(profile, folder);
                if (profile.LegacyRuntime) EnsureLegacyRuntime(progress);
                using (var cache = new AssemblyCache(profile, files.Keys))
                using (var machine = Machine())
                using (var key = machine.CreateSubKey(RegistryPath))
                {
                    var legacy = LegacyRegistration(package);
                    if (legacy != null && !legacy.MissingUninstaller)
                    {
                        var result = removeLegacy();
                        if (result != null) return result;
                        legacy = LegacyRegistration(package);
                        if (legacy != null && !legacy.MissingUninstaller)
                            throw new IOException("Сначала выполни переустановку " + profile.Display + " из менеджера библиотек.");
                    }
                    var peerOwnership = new HashSet<string>(Peers(profile, key).Select(peer => Read(key, peer.Version))
                        .Where(other => other != null).SelectMany(other => other.Owned), IdentityComparer);
                    var previous = Read(key, package.Version);
                    var receipt = new Receipt { Required = files.Keys.ToArray(), Owned = new HashSet<string>(IdentityComparer) };
                    foreach (string id in files.Keys)
                        if ((previous != null && previous.Owned.Contains(id)) || peerOwnership.Contains(id) ||
                            !Registered(profile, id) || legacy != null && SameLegacyFile(legacy, folder, files[id]))
                            receipt.Owned.Add(id);
                    Save(key, package.Version, receipt);
                    PublishFiles(profile, folder);
                    LibraryCancellation.Check();
                    cache.InstallMany(files.Where(file => !Registered(profile, file.Key)));
                    if (!receipt.Required.All(id => Registered(profile, id))) throw new IOException("Часть сборок DevExpress не зарегистрировалась.");
                    receipt.Complete = true;
                    Save(key, package.Version, receipt);
                    RemoveLegacyRegistration(package, legacy);
                }
                return Result(LibraryState.Installed, "Установка подтверждена повторной проверкой");
            }
            finally { PackageZipExtraction.CleanupFolder(extracted, "Не удалось удалить временную папку: ", p => progress(p.Stage)); }
        }

        private static bool SameLegacyFile(Legacy legacy, string folder, string archiveFile)
        {
            string file = Path.Combine(legacy.Directory, archiveFile.Substring(folder.Length + 1));
            if (!File.Exists(file)) return false;
            return SameFile(file, archiveFile);
        }

        private static bool SameFile(string first, string second)
        {
            using (var a = File.OpenRead(first))
            using (var b = File.OpenRead(second))
                return a.Length == b.Length && LibraryCancellation.Hash(a) == LibraryCancellation.Hash(b);
        }

        private static string SafePath(string root, string relative)
        {
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Недопустимый путь к файлу DevExpress.");
            for (string component = full; component != null; component = Path.GetDirectoryName(component))
            {
                try
                {
                    if ((File.GetAttributes(component) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Путь DevExpress содержит ссылку: " + component);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return full;
        }

        private static void PublishFiles(Profile profile, string folder)
        {
            string target = Path.Combine(InstallRoot, profile.Folder);
            var copies = new Dictionary<string, string>(IdentityComparer);
            foreach (string source in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                LibraryCancellation.Check();
                string relative = source.Substring(folder.Length + 1);
                string name = Path.GetFileName(source);
                if (IdentityComparer.Equals(name, "gacutil.exe") || IdentityComparer.Equals(name, "gacutil.exe.config") ||
                    IdentityComparer.Equals(name, "gacutlrc.dll") ||
                    (name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
                    (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)))) continue;
                string path = SafePath(target, relative);
                if (File.Exists(path))
                {
                    if (!SameFile(path, source)) throw new IOException("Файл уже существует и отличается от комплекта: " + path);
                    continue;
                }
                copies.Add(path, source);
            }
            foreach (var copy in copies)
            {
                LibraryCancellation.Check();
                Directory.CreateDirectory(Path.GetDirectoryName(copy.Key));
                string temporary = copy.Key + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.Copy(copy.Value, temporary); File.Move(temporary, copy.Key); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }

        internal static void RemoveInstalledFolder(LibraryPackage package)
        {
            if (!IsPackage(package)) throw new InvalidOperationException("Неизвестная версия DevExpress.");
            DeleteVersionFolder(InstallRoot, package.Version);
        }

        internal static void DeleteVersionFolder(string parent, string version)
        {
            var profile = ForVersion(version);
            if (profile == null) throw new ArgumentException("Неизвестная версия DevExpress.");
            foreach (string name in new[] { profile.Folder, profile.Display }.Distinct(IdentityComparer))
            {
                string folder = SafePath(parent, name);
                if (Directory.Exists(folder)) DeleteTree(folder);
            }
        }

        private static IEnumerable<string> InstalledFolders(Profile profile)
        { return new[] { profile.Folder, profile.Display }.Distinct(IdentityComparer).Select(name => Path.Combine(InstallRoot, name)); }

        internal static IEnumerable<LibraryPackage> AdditionalManagedPackages()
        {
            try
            {
                using (var machine = Machine())
                using (var key = machine.OpenSubKey(RegistryPath))
                    return AdditionalProfiles(key).Select(profile => profile.Package(profile.Archive)).ToArray();
            }
            catch (UnauthorizedAccessException) { return Enumerable.Empty<LibraryPackage>(); }
            catch (System.Security.SecurityException) { return Enumerable.Empty<LibraryPackage>(); }
        }

        private static IEnumerable<Profile> AdditionalProfiles(RegistryKey key)
        {
            return key == null ? Enumerable.Empty<Profile>() :
                key.GetValueNames().Where(IsAdditionalVersion).Select(ForVersion);
        }

        private static IEnumerable<Profile> Peers(Profile profile, RegistryKey key)
        {
            return Profiles.Concat(AdditionalProfiles(key))
                .Where(peer => profile.Version != peer.Version && peer.LegacyRuntime == profile.LegacyRuntime);
        }

        private static void DeleteTree(string folder)
        {
            bool link = (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0;
            if (!link)
                foreach (string path in Directory.EnumerateFileSystemEntries(folder))
                {
                    LibraryCancellation.Check();
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.Directory) != 0) DeleteTree(path);
                    else
                    {
                        if ((attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
                            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                        File.Delete(path);
                    }
                }
            Directory.Delete(folder, false);
        }

        private static Receipt ReadLegacyFiles(Profile profile, string folder, ISet<string> onlyNames = null)
        {
            var identities = new HashSet<string>(IdentityComparer);
            foreach (string relative in Inventory(profile))
            {
                LibraryCancellation.Check();
                if (onlyNames != null && !onlyNames.Contains(Path.GetFileNameWithoutExtension(relative))) continue;
                string file = SafePath(folder, relative);
                if (!File.Exists(file)) continue;
                AssemblyName assembly;
                try { assembly = AssemblyName.GetAssemblyName(file); }
                catch (BadImageFormatException) { continue; }
                if (!ExpectedIdentity(profile, assembly, file)) continue;
                string identity = Identity(assembly), installed = RegisteredPath(profile, identity);
                if (installed != null && SameFile(file, installed)) identities.Add(identity);
            }
            return new Receipt { Required = identities.ToArray(), Owned = identities };
        }

        internal static LibraryInstallResult Remove(LibraryPackage package, Action<string> progress)
        {
            var profile = ForVersion(package.Version);
            var legacy = LegacyRegistration(package);
            using (var machine = Machine())
            using (var key = machine.CreateSubKey(RegistryPath))
            {
                var receipt = Read(key, package.Version);
                if (receipt == null)
                {
                    if (!CanRemoveWithoutInstaller(package)) return null;
                    var owned = new HashSet<string>((legacy == null ? InstalledFolders(profile) : new[] { legacy.Directory })
                        .Where(Directory.Exists).SelectMany(folder => ReadLegacyFiles(profile, folder).Owned), IdentityComparer);
                    receipt = new Receipt { Required = owned.ToArray(), Owned = owned };
                }
                if (legacy != null && !legacy.MissingUninstaller)
                    throw new IOException("Старый деинсталлятор снова доступен. Требуется повторная проверка.");
                var keep = new HashSet<string>(IdentityComparer);
                var peers = Peers(profile, key).ToDictionary(peer => peer, peer => Read(key, peer.Version));
                var names = new HashSet<string>(receipt.Owned.Select(id => new AssemblyName(id).Name), IdentityComparer);
                foreach (var peer in peers)
                {
                    if (peer.Value != null) { keep.UnionWith(peer.Value.Required); continue; }
                    var otherLegacy = LegacyRegistration(peer.Key.Package(peer.Key.Archive));
                    var folders = (otherLegacy == null ? InstalledFolders(peer.Key) : new[] { otherLegacy.Directory }).Where(Directory.Exists).ToArray();
                    foreach (string folder in folders) keep.UnionWith(ReadLegacyFiles(peer.Key, folder, names).Required);
                    if (folders.Length > 0 && profile.Order >= 11 && peer.Key.Order >= 11)
                        keep.UnionWith(receipt.Required.Where(id => new AssemblyName(id).Name == "System.Windows.Interactivity"));
                }
                progress(Removing);
                string[] remove = receipt.Owned.Where(id => !keep.Contains(id) && Registered(profile, id)).ToArray();
                if (remove.Length > 0 && profile.LegacyRuntime) EnsureLegacyRuntime(progress);
                if (remove.Length > 0)
                using (var cache = new AssemblyCache(profile, remove))
                {
                    cache.UninstallMany(remove);
                    foreach (string id in remove)
                    {
                        LibraryCancellation.Check();
                        if (Registered(profile, id))
                            throw new IOException("Не удалось снять регистрацию сборки " + new AssemblyName(id).Name);
                    }
                }
                foreach (var peer in peers.Where(item => item.Value != null))
                {
                    var required = new HashSet<string>(peer.Value.Required, IdentityComparer);
                    peer.Value.Owned.UnionWith(receipt.Owned.Where(required.Contains));
                    Save(key, peer.Key.Version, peer.Value);
                }
                RemoveInstalledFolder(package);
                RemoveLegacyRegistration(package, legacy);
                key.DeleteValue(package.Version + ".files", false);
                key.DeleteValue(package.Version, false);
                key.Flush();
                return Result(LibraryState.Missing, "Регистрация библиотек снята");
            }
        }

        private static LibraryInstallResult Result(LibraryState state, string message)
        { return new LibraryInstallResult { ExitCode = 0, State = state, Message = message, LogPath = "" }; }
    }
}
