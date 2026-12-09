using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.Win32;

namespace ServiceTool
{
    internal sealed class BarsSqlConfiguration
    {
        private const string StandardInstallRoot = @"C:\Program Files (x86)\DataKrat";
        private const string SharedConfigRoot = @"C:\ProgramData\ДатаКрат\Барс";

        private sealed class ConfigProfile
        {
            internal readonly string FileName, XmlRoot;
            internal readonly bool AlwaysShared, AlwaysLocal;
            internal ConfigProfile(string fileName, string xmlRoot = "LocalConfig", bool alwaysShared = false, bool alwaysLocal = false)
            {
                FileName = fileName;
                XmlRoot = xmlRoot;
                AlwaysShared = alwaysShared;
                AlwaysLocal = alwaysLocal;
            }
        }

        private static readonly Dictionary<string, ConfigProfile> Profiles = new Dictionary<string, ConfigProfile>(StringComparer.OrdinalIgnoreCase)
        {
            { "Bars.Administrator", new ConfigProfile("SkiLocal.config") },
            { "Bars.CashDesk", new ConfigProfile("local.config") },
            { "Bars.AgreementManager", new ConfigProfile("SkiAgreementManager.config") },
            { "Bars.Cashdesk.CustomerDisplay", new ConfigProfile("CashDesk.CustomerDisplay.config", "CustomerLocalConfig") },
            { "Bars.DashBoard", new ConfigProfile("SkiDashBoardConfig.xml", "SkiDashBoardConfig", alwaysLocal: true) },
            { "Bars.Exporter", new ConfigProfile("iExporterLocal.config", "ExporterLocalConfig") },
            { "Bars.Insurance.Export", new ConfigProfile("Bars.Insurance.Export.config") },
            { "Bars.Lease", new ConfigProfile("SkiLeaseLocal.config") },
            { "Bars.Lease.Reservation.Manager", new ConfigProfile("LeaseManagerConfig.config") },
            { "Bars.Mobile.Reports", new ConfigProfile("SkiMobileUploadClientConfig.xml", "SkiMobileUploadClientConfig", alwaysShared: true) },
            { "Bars.PassMonitor", new ConfigProfile("MonitorLocal.config") },
            { "Bars.PlaceRetail.SchemeLoader", new ConfigProfile("SchemeLoader.config") },
            { "Bars.PoolExportMaster", new ConfigProfile("PoolExportLocal.config") },
            { "Bars.Reporter", new ConfigProfile("ReporterLocal.config", "ReporterLocalConfig") },
            { "Bars.Reporter.Counter", new ConfigProfile("Counter.config", "LocConfig") },
            { "Bars.Trainers", new ConfigProfile("SenseiLocal.config", "SenseiLocalConfig") },
            { "Bars.Trainers.Monitor", new ConfigProfile("TrainersConfig.xml", "LocalTrainersConfig") },
            { "Bars.Video", new ConfigProfile("VideoService.config", "VideoConfig") },
            { "Bars.ZoneMonitor", new ConfigProfile("ZoneMonitor.config") }
        };

        private static readonly HashSet<string> Unsupported = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Bars.Pos.Kiosk.StyleEditor", "Bars.DataExchange", "Bars.DataExchange.Pool", "Bars.Pos.Kiosk", "Bars.Application.Service"
        };

        private static Match MatchPackage(string name)
        {
            return Regex.Match(name ?? "", @"^(Bars\.[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)*?)(?:[_ -]v?(\d+(?:\.\d+){1,4}))?\.exe$", RegexOptions.IgnoreCase);
        }

        internal static bool SupportsPackage(string packageName)
        {
            var match = MatchPackage(packageName);
            return match.Success && !Unsupported.Contains(match.Groups[1].Value);
        }

        internal static bool OfferAfterInstall(string packageName)
        {
            return Profiles.ContainsKey(MatchPackage(packageName).Groups[1].Value);
        }

        internal static BarsSqlConfiguration[] FindForPackage(string packageName, string deployed)
        {
            return FindForPackage(packageName, deployed, StandardInstallRoot, SharedConfigRoot,
                RegisteredInstallFolders(), new[] { @"C:\Bars", @"C:\DataKrat" });
        }

        internal static BarsSqlConfiguration[] FindForPackage(string packageName, string deployed, string standardRoot,
            string sharedConfigRoot, IEnumerable<string> registeredFolders, IEnumerable<string> localRoots)
        {
            var match = MatchPackage(packageName);
            if (!match.Success) throw new InvalidOperationException("Выбери программу Барс в формате EXE.");

            string product = match.Groups[1].Value;
            if (Unsupported.Contains(product))
                throw new InvalidOperationException("Настройка подключения к базе данных для этой программы недоступна.");
            ConfigProfile profile;
            Profiles.TryGetValue(product, out profile);
            bool mobileReports = String.Equals(product, "Bars.Mobile.Reports", StringComparison.OrdinalIgnoreCase);
            string executableName = product + (mobileReports ? ".Client.exe" : ".exe");
            string installedExe = FindExecutable(deployed, executableName);
            string[] executables;
            if (installedExe == null)
            {
                var roots = new[] { standardRoot }.Concat(localRoots).Where(Directory.Exists);
                var candidates = registeredFolders.Concat(roots.SelectMany(root =>
                    new[] { root }.Concat(Directory.EnumerateDirectories(root))));
                executables = candidates.Select(directory => FindExecutable(directory, executableName))
                    .Where(path => path != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (executables.Length > 1)
                {
                    Version requested;
                    if (Version.TryParse(match.Groups[2].Value, out requested))
                    {
                        var matchingVersion = executables.Where(path => MatchesVersion(path, requested)).ToArray();
                        if (matchingVersion.Length > 0) executables = matchingVersion;
                    }
                }
            }
            else executables = new[] { installedExe };
            if (executables.Length == 0) throw new InvalidOperationException("Не удалось найти установленную программу " + product + ".");

            string shortName = product.Substring("Bars.".Length);
            string installFolderName = BarsReleaseCatalog.HasSilentProfile(packageName) ? BarsReleaseCatalog.InstallFolderName(packageName) : shortName;
            string[] names = new[] { installFolderName, product, shortName };
            string standardPrefix = DirectoryPrefix(standardRoot);
            var configDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var configurations = new List<BarsSqlConfiguration>();
            foreach (string exe in executables)
            {
                string installDirectory = System.IO.Path.GetDirectoryName(exe);
                bool shared = UsesSharedDirectory(installDirectory, profile, standardPrefix);
                string folder = shared ? sharedConfigRoot : installDirectory;
                if (!configDirectories.Add(folder)) continue;

                var configuration = profile == null ? FindProductConfig(folder, product, names, shared)
                    : OpenKnownConfiguration(System.IO.Path.Combine(folder, profile.FileName), profile);
                if (configuration == null) continue;
                if (configuration.Entries.Length != 1)
                    throw new InvalidOperationException("В настройках этой программы несколько подключений SQL. Автоматический выбор пока недоступен.");
                configuration.cashDeskPool = String.Equals(product, "Bars.CashDesk", StringComparison.OrdinalIgnoreCase);
                configurations.Add(configuration);
            }
            if (configurations.Count == 0)
                throw new InvalidOperationException("Не найден файл подключения SQL" + (profile == null ? "" : " «" + profile.FileName + "»") +
                    " в папке " + String.Join(", ", configDirectories) + ".");
            return configurations.ToArray();
        }

        private static string DirectoryPrefix(string directory)
        {
            return System.IO.Path.GetFullPath(directory).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        }

        private static bool UsesSharedDirectory(string installed, ConfigProfile profile, string standardPrefix)
        {
            bool standard = DirectoryPrefix(installed).StartsWith(standardPrefix, StringComparison.OrdinalIgnoreCase);
            return profile == null ? standard : profile.AlwaysShared || (standard && !profile.AlwaysLocal);
        }

        internal sealed class Target
        {
            internal readonly string Program, Path;
            private readonly Func<BarsSqlConfiguration> open;

            internal Target(string program, string path, Func<BarsSqlConfiguration> open)
            {
                Program = program;
                Path = path;
                this.open = open;
            }

            internal bool CanSave { get { return open != null; } }

            internal static Target ConnectionTest(string packageName)
            {
                return new Target(packageName, null, null);
            }

            internal void Save(SqlConnectionStringBuilder settings)
            {
                if (!CanSave) throw new InvalidOperationException("Для пакета пока не задан профиль конфигурации SQL.");
                var configuration = open();
                configuration.Save(configuration.Entries[0], settings);
            }
        }

        internal static Target ForInstalledPackage(string name, string folder)
        {
            return ForInstalledPackage(name, folder, StandardInstallRoot, SharedConfigRoot);
        }

        internal static Target ForInstalledPackage(string name, string folder, string standardRoot, string sharedRoot)
        {
            string product = MatchPackage(name).Groups[1].Value;
            ConfigProfile profile;
            if (!Profiles.TryGetValue(product, out profile))
                throw new InvalidOperationException("Настройка подключения для этой программы недоступна.");
            string path = System.IO.Path.Combine(UsesSharedDirectory(folder, profile, DirectoryPrefix(standardRoot)) ? sharedRoot : folder,
                profile.FileName);
            return new Target(product, path, () =>
            {
                var configuration = OpenKnownConfiguration(path, profile);
                configuration.cashDeskPool = product.Equals("Bars.CashDesk", StringComparison.OrdinalIgnoreCase);
                return configuration;
            });
        }

        private static string FindExecutable(string directory, string executableName)
        {
            if (String.IsNullOrWhiteSpace(directory) || !System.IO.Path.IsPathRooted(directory)) return null;
            try
            {
                string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, executableName));
                if (!File.Exists(path)) return null;
                ToolsDeployment.SafePath(path);
                return path;
            }
            catch (ArgumentException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static bool MatchesVersion(string path, Version version)
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            var requested = new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
            return requested == new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) ||
                requested == new Version(info.ProductMajorPart, info.ProductMinorPart, info.ProductBuildPart, info.ProductPrivatePart);
        }

        private static IEnumerable<string> RegisteredInstallFolders()
        {
            var folders = new List<string>();
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in LibraryDetection.Views())
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                    using (var root = baseKey.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (root == null) continue;
                        foreach (string name in root.GetSubKeyNames())
                        {
                            try
                            {
                                using (var entry = root.OpenSubKey(name))
                                {
                                    var location = entry == null ? null : entry.GetValue("InstallLocation") as string;
                                    if (!String.IsNullOrWhiteSpace(location)) folders.Add(location.Trim().Trim('"'));
                                }
                            }
                            catch (System.Security.SecurityException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                    }
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
            }
            return folders;
        }

        private static BarsSqlConfiguration FindProductConfig(string folder, string product, string[] names, bool shared)
        {
            if (!Directory.Exists(folder)) return null;
            var matches = new List<BarsSqlConfiguration>();
            foreach (string path in Directory.EnumerateFiles(folder, "*.config"))
            {
                string name = System.IO.Path.GetFileName(path);
                bool ownExe = String.Equals(name, product + ".exe.config", StringComparison.OrdinalIgnoreCase);
                if (!ownExe && (name.EndsWith(".exe.config", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".dll.config", StringComparison.OrdinalIgnoreCase))) continue;
                if (shared && !ownExe && !names.Contains(System.IO.Path.GetFileNameWithoutExtension(name), StringComparer.OrdinalIgnoreCase))
                    continue;
                var candidate = TryRead(path, !ownExe && !shared);
                if (candidate != null) matches.Add(candidate);
            }
            if (matches.Count > 1) throw new InvalidOperationException("Найдено несколько файлов подключения SQL. Сохранение требует однозначного файла настроек.");
            return matches.SingleOrDefault();
        }

        private static BarsSqlConfiguration OpenKnownConfiguration(string path, ConfigProfile profile)
        {
            ToolsDeployment.SafePath(path);
            return new BarsSqlConfiguration(path, profile, ReadIfPresent(path));
        }

        private static BarsSqlConfiguration TryRead(string path, bool localConfigOnly)
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            try
            {
                ToolsDeployment.SafePath(path);
                var result = new BarsSqlConfiguration(path, null, ReadFile(path));
                return !localConfigOnly || result.document.DocumentElement.Name == "LocalConfig" ? result : null;
            }
            catch (InvalidDataException) { return null; }
            catch (XmlException) { return null; }
        }

        internal sealed class Entry
        {
            internal string Name;
            internal XmlNode Value;
            public override string ToString() { return Name; }
            internal SqlConnectionStringBuilder Read() { return new SqlConnectionStringBuilder(Value.InnerText); }
        }

        private readonly ConfigProfile profile;
        private readonly XmlDocument document;
        private bool cashDeskPool;
        internal readonly Entry[] Entries;
        internal readonly string Path;
        internal bool IsNew { get; private set; }

        private BarsSqlConfiguration(string path, ConfigProfile profile, byte[] content)
        {
            Path = System.IO.Path.GetFullPath(path);
            this.profile = profile;
            IsNew = content == null;
            document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            if (content != null)
            {
                try
                {
                    using (var input = new MemoryStream(content))
                    using (var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2000000 }))
                        document.Load(reader);
                }
                catch (XmlException) { if (profile == null) throw; document.RemoveAll(); }
            }

            var entries = new List<Entry>();
            if (profile != null)
            {
                if (document.DocumentElement == null || document.DocumentElement.Name != profile.XmlRoot ||
                    document.DocumentElement.NamespaceURI.Length != 0)
                    LoadDefaults(document, profile);
                var root = document.DocumentElement;
                var nodes = root.SelectNodes("ConnectionString").Cast<XmlElement>().ToArray();
                var connection = nodes.FirstOrDefault() ?? document.CreateElement("ConnectionString");
                if (connection.ParentNode == null) root.AppendChild(connection);
                foreach (var duplicate in nodes.Skip(1)) root.RemoveChild(duplicate);
                if (connection.ChildNodes.Cast<XmlNode>().Any(child => child.NodeType == XmlNodeType.Element) ||
                    !Add(entries, connection.Name, connection, allowEmpty: true))
                {
                    connection.InnerText = "";
                    Add(entries, connection.Name, connection, allowEmpty: true);
                }
            }
            else
            {
                foreach (XmlElement node in document.SelectNodes("/configuration/connectionStrings/add[@connectionString]"))
                {
                    string provider = node.GetAttribute("providerName");
                    if (provider == "" || provider == "System.Data.SqlClient")
                        Add(entries, node.GetAttribute("name"), node.Attributes["connectionString"]);
                }
                foreach (XmlElement node in document.SelectNodes("/configuration/appSettings/add[@key='ConnectionString'][@value]"))
                    Add(entries, node.GetAttribute("key"), node.Attributes["value"]);
                foreach (XmlElement node in document.SelectNodes("/LocalConfig/ConnectionString"))
                    if (!node.ChildNodes.Cast<XmlNode>().Any(child => child.NodeType == XmlNodeType.Element))
                        Add(entries, node.Name, node);
            }
            Entries = entries.ToArray();
            if (Entries.Length == 0) throw new InvalidDataException("В этом файле нет поддерживаемой настройки подключения SQL Server.");
        }

        private static void LoadDefaults(XmlDocument document, ConfigProfile profile)
        {
            document.RemoveAll();
            document.AppendChild(document.CreateXmlDeclaration("1.0", "utf-8", null));
            document.AppendChild(document.CreateElement(profile.XmlRoot));
        }

        private static byte[] ReadIfPresent(string path)
        {
            try { return ReadFile(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static byte[] ReadFile(string path)
        {
            using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length > 2000000) throw new InvalidDataException("Файл конфигурации слишком большой.");
                using (var buffer = new MemoryStream()) { file.CopyTo(buffer); return buffer.ToArray(); }
            }
        }

        private static bool Add(List<Entry> entries, string name, XmlNode value, bool allowEmpty = false)
        {
            try
            {
                var settings = new SqlConnectionStringBuilder(value.InnerText);
                if (!allowEmpty && String.IsNullOrWhiteSpace(settings.DataSource)) return false;
                entries.Add(new Entry { Name = name, Value = value });
                return true;
            }
            catch (ArgumentException) { return false; }
        }

        internal sealed class ConfigChangedException : IOException { }

        internal void Save(Entry entry, SqlConnectionStringBuilder settings)
        {
            if (!Entries.Contains(entry)) throw new InvalidOperationException("Сначала выбери подключение.");
            string folder = System.IO.Path.GetDirectoryName(Path);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ToolsDeployment.SafePath(Path);
                byte[] contents = ReadIfPresent(Path);
                if (contents == null && profile == null) throw new FileNotFoundException(null, Path);
                var current = new BarsSqlConfiguration(Path, profile, contents);
                if (current.Entries.Length != 1 || current.Entries[0].Name != entry.Name)
                    throw new InvalidOperationException("В файле не удалось однозначно определить подключение SQL.");

                var connection = current.Entries[0].Read();
                connection.DataSource = settings.DataSource;
                connection.InitialCatalog = settings.InitialCatalog;
                connection.UserID = settings.UserID;
                connection.Password = settings.Password;
                connection.IntegratedSecurity = false;
                connection.ConnectTimeout = 3;
                if (cashDeskPool) connection.MaxPoolSize = 2000;
                var value = current.Entries[0].Value;
                var element = value as XmlElement;
                if (element != null) element.RemoveAttribute("nil", "http://www.w3.org/2001/XMLSchema-instance");
                value.InnerText = connection.ConnectionString;

                Directory.CreateDirectory(folder);
                string temporary = System.IO.Path.Combine(folder,
                    System.IO.Path.ChangeExtension(System.IO.Path.GetRandomFileName(), ".tmp"));
                bool tempCreated = false;
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        tempCreated = true;
                        current.document.Save(output);
                    }
                    ToolsDeployment.SafePath(Path);
                    if (!MatchesContents(contents)) continue;
                    try
                    {
                        if (contents == null) File.Move(temporary, Path);
                        else
                        {
                            string backup = Path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".bak";
                            File.Replace(temporary, Path, backup);
                        }
                        return;
                    }
                    catch (IOException)
                    {
                        if (MatchesContents(contents)) throw;
                    }
                }
                finally
                {
                    try { if (tempCreated) File.Delete(temporary); }
                    catch (IOException error) { System.Diagnostics.Trace.TraceWarning("Не удалось очистить временный файл SQL: " + error.Message); }
                    catch (UnauthorizedAccessException error) { System.Diagnostics.Trace.TraceWarning("Не удалось очистить временный файл SQL: " + error.Message); }
                }
            }
            throw new ConfigChangedException();
        }

        private bool MatchesContents(byte[] expected)
        {
            byte[] current = ReadIfPresent(Path);
            return expected == null ? current == null : current != null && expected.SequenceEqual(current);
        }

        internal static async Task<string[]> Connect(SqlConnectionStringBuilder settings, bool listDatabases, CancellationToken token)
        {
            var probe = new SqlConnectionStringBuilder(settings.ConnectionString) { ConnectTimeout = 6, Pooling = false };
            if (listDatabases) probe.InitialCatalog = "master";
            using (var connection = new SqlConnection(probe.ConnectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!listDatabases) return new string[0];
                using (var command = new SqlCommand("SELECT name FROM sys.databases WHERE state = 0 AND HAS_DBACCESS(name) = 1 ORDER BY name", connection) { CommandTimeout = 6 })
                using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    var names = new List<string>();
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) names.Add(reader.GetString(0));
                    return names.ToArray();
                }
            }
        }

        internal static async Task<string[]> ConnectAndRemember(SqlConnectionStringBuilder settings, bool listDatabases, CancellationToken token)
        {
            var result = await Connect(settings, listDatabases, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            BarsSqlDiscovery.RememberServer(settings.DataSource);
            return result;
        }
    }
}
