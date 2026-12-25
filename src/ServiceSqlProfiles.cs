using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace ServiceTool
{
    internal sealed partial class ServiceSqlConfiguration
    {
        private const string MainDatabase = "Основная база Барса";
        private static readonly Dictionary<string, Func<string, string, string, ServiceSqlConfiguration>> SupplementalProfiles =
            new Dictionary<string, Func<string, string, string, ServiceSqlConfiguration>>(StringComparer.OrdinalIgnoreCase)
            {
                { "Bars.PlaceSelection.Service.exe", NamedProfile(null) },
                { "Bars.Terminal.Service.exe", NamedProfile(null) },
                { "Bars.Lease.Reservation.Service.exe", NamedProfile(null) },
                { "Bars.Jackpot.exe", NamedProfile(null) },
                { "Bars.LegalEntityCabinet.Service.exe", NamedProfile(null) },
                { "Bars.InfoTerminal.Service.exe", NamedProfile(null) },
                { "Bars.MobilePass.Service.exe", NamedProfile(null) },
                { "Bars.AdvancePayment.Service.exe", NamedProfile("DefaultConnection") },
                { "Bars.Wristbands.Service.exe", NamedProfile("DefaultConnection") },
                { "Bars.StatsProvider.Service.exe", NamedProfile("Default") },
                { "Bars.ZoneMonitorWeb.Service.exe", (root, exe, name) =>
                    OpenXml(PathOf(root, "Config.xml"), "Conn", MainDatabase, document => SingleXml(document, "/Config/Conn")) },
                { "HttpService.exe", OpenHttpPlugin },
                { "BServer.exe", OpenBlSki },
                { "Bars.Integrations.PMS.Service.exe", (root, exe, name) => OpenHostedJson(root, name,
                    new JsonTarget("Bars:ConnectionString", MainDatabase),
                    new JsonTarget("ConnectionStrings:DefaultConnection", "База PMS", "PMS")) },
                { "Bars.Loyalty.Service.exe", (root, exe, name) => OpenHostedJson(root, name,
                    new JsonTarget("ConnectionStrings:MSSQL", "База Loyalty", "LoyaltyGateway")) },
                { "Bars.NodeSynchronization.Service.exe", (root, exe, name) => OpenJson(PathOf(root, "appsettings.json"), null,
                    new JsonTarget("LocalConnectionString", "Локальная база Барса")) },
                { "Bars.Trainers.Service.exe", (root, exe, name) => OpenLegacyJson(root, name) },
                { "Bars.PaymentProcessing.Service.exe", OpenPayment }
            };

        private sealed class JsonTarget
        {
            internal readonly string Key, Label, Suggested;
            internal readonly MissingDatabase Missing;

            internal JsonTarget(string key, string label, string suggested = "", MissingDatabase missing = MissingDatabase.Block)
            {
                Key = key; Label = label; Suggested = suggested; Missing = missing;
            }
        }

        private byte[] seed;

        internal static string ExecutableForPackage(string packageName)
        {
            string stem = NormalizePackage(System.IO.Path.GetFileNameWithoutExtension(packageName));
            if (stem.StartsWith("barsserver_", StringComparison.Ordinal)) return "BServer.exe";
            return Mobile.Concat(Agents).Concat(new[] { WebStore }).Concat(SupplementalProfiles.Keys).FirstOrDefault(exe =>
            {
                string product = NormalizePackage(System.IO.Path.GetFileNameWithoutExtension(exe));
                return stem == product || Regex.IsMatch(stem, "^" + Regex.Escape(product) + @"_v?\d");
            });
        }

        private static string NormalizePackage(string name)
        {
            return Regex.Replace((name ?? "").ToLowerInvariant(), @"[. _-]+", "_");
        }

        internal static string[] FindPackageExecutables(string executable, string deployed, string archive, IEnumerable<string> knownRoots)
        {
            byte[] fingerprint = PackageExecutableFingerprint(executable, archive);
            if (fingerprint == null) return new string[0];

            if (!String.IsNullOrEmpty(deployed))
            {
                var exact = FindInFolders(executable, new[] { deployed }, 3)
                    .Where(path => MatchesPackageExecutable(path, fingerprint)).ToArray();
                if (exact.Length != 0) return exact;
            }
            var sibling = PathOf(System.IO.Path.GetDirectoryName(archive), System.IO.Path.GetFileNameWithoutExtension(archive));
            var registered = ServiceCatalog.ReadSnapshot().Entries.Select(service =>
            {
                string full;
                return ExecutablePaths.TryGetExecutable(service.BinaryPath, out full) ? full : null;
            }).Where(path => path != null &&
                String.Equals(System.IO.Path.GetFileName(path), executable, StringComparison.OrdinalIgnoreCase));
            return FindInFolders(executable, new[] { sibling }, 2).Concat(registered)
                .Concat(FindInFolders(executable, knownRoots, 3)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(path => MatchesPackageExecutable(path, fingerprint)).ToArray();
        }

        internal static bool IsExecutableFromPackage(string path, string executable, string archive)
        {
            if (!String.Equals(System.IO.Path.GetFileName(path), executable, StringComparison.OrdinalIgnoreCase)) return false;
            var fingerprint = PackageExecutableFingerprint(executable, archive);
            return fingerprint != null && MatchesPackageExecutable(path, fingerprint);
        }

        private static byte[] PackageExecutableFingerprint(string executable, string archive)
        {
            if (String.IsNullOrEmpty(archive) || !File.Exists(archive)) return null;
            ToolsDeployment.SafePath(archive);
            using (var source = File.OpenRead(WindowsFilePath.ForIo(archive)))
            using (var zip = new ZipArchive(source, ZipArchiveMode.Read))
            using (var hash = SHA256.Create())
            {
                byte[] fingerprint = null;
                foreach (var entry in zip.Entries.Where(item => String.Equals(item.Name, executable, StringComparison.OrdinalIgnoreCase)))
                using (var contents = entry.Open())
                {
                    byte[] current = hash.ComputeHash(contents);
                    if (fingerprint != null && !fingerprint.SequenceEqual(current))
                        throw new InvalidDataException("В архиве несколько разных копий " + executable + ". Однозначно сверить версию не удалось.");
                    fingerprint = current;
                }
                return fingerprint;
            }
        }

        private static bool MatchesPackageExecutable(string path, byte[] fingerprint)
        {
            try
            {
                ToolsDeployment.SafePath(path);
                using (var file = File.OpenRead(WindowsFilePath.ForIo(path)))
                using (var hash = SHA256.Create())
                {
                    return fingerprint.SequenceEqual(hash.ComputeHash(file));
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static IEnumerable<string> FindInFolders(string executable, IEnumerable<string> roots, int maxDepth)
        {
            foreach (string root in roots.Where(Directory.Exists))
            {
                var pending = new Queue<KeyValuePair<string, int>>();
                pending.Enqueue(new KeyValuePair<string, int>(root, 0));
                while (pending.Count != 0)
                {
                    var item = pending.Dequeue();
                    string candidate = PathOf(item.Key, executable);
                    if (File.Exists(candidate)) yield return candidate;
                    if (item.Value == maxDepth) continue;
                    string[] children;
                    try { children = Directory.GetDirectories(item.Key); }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    foreach (string child in children)
                    {
                        try
                        {
                            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                                pending.Enqueue(new KeyValuePair<string, int>(child, item.Value + 1));
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }

        private static string PathOf(string root, string file) { return System.IO.Path.Combine(root, file); }

        private static Func<string, string, string, ServiceSqlConfiguration> NamedProfile(string fixedName)
        {
            return (root, exe, name) =>
            {
                string path = exe + ".config";
                var configuration = new ServiceSqlConfiguration(path);
                XmlDocument document = configuration.RequireXml();
                string key = fixedName;
                if (key == null)
                {
                    key = SingleXml(document, "/configuration/bltoolkit/@defaultConfiguration").Value;
                    if (String.IsNullOrWhiteSpace(key))
                        throw new InvalidOperationException("В bltoolkit не задана активная строка defaultConfiguration.");
                }
                configuration.xmlValue = doc => NamedValue(doc, key);
                configuration.Targets = new[] { Make(key, MainDatabase, configuration.xmlValue(document).Value) };
                return configuration;
            };
        }

        private static XmlNode NamedValue(XmlDocument document, string key)
        {
            XmlNode section = SingleXml(document, "/configuration/connectionStrings");
            XmlAttribute value = null;
            foreach (XmlElement node in section.ChildNodes.OfType<XmlElement>())
            {
                if (node.Name == "clear") { value = null; continue; }
                if (!String.Equals(node.GetAttribute("name"), key, StringComparison.OrdinalIgnoreCase)) continue;
                if (node.Name == "remove") { value = null; continue; }
                if (node.Name != "add") continue;
                if (value != null || !node.HasAttribute("connectionString"))
                    throw new InvalidOperationException("Активная строка SQL «" + key + "» задана неоднозначно.");
                string provider = node.GetAttribute("providerName");
                if (provider.Length != 0 && !provider.Equals("System.Data.SqlClient", StringComparison.OrdinalIgnoreCase) &&
                    !provider.Equals("Microsoft.Data.SqlClient", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Активная строка использует другой поставщик данных.");
                value = node.GetAttributeNode("connectionString");
            }
            if (value == null) throw new InvalidOperationException("В конфиге отсутствует активная строка SQL «" + key + "».");
            return value;
        }

        private static XmlNode SingleXml(XmlNode node, string selector)
        {
            var nodes = node.SelectNodes(selector);
            if (nodes.Count != 1)
                throw new InvalidOperationException("В конфиге ожидалась одна запись " + selector + ".");
            return nodes[0];
        }

        private XmlDocument RequireXml()
        {
            if (original == null) throw new InvalidOperationException("Рабочий конфиг не найден: " + Path);
            return ReadXml(Decode(original));
        }

        private static ServiceSqlConfiguration OpenXml(string file, string key, string label, Func<XmlDocument, XmlNode> value)
        {
            var config = new ServiceSqlConfiguration(file) { xmlValue = value };
            config.Targets = new[] { Make(key, label, value(config.RequireXml()).InnerText) };
            return config;
        }

        private static ServiceSqlConfiguration OpenHttpPlugin(string root, string exe, string serviceName)
        {
            var host = new ServiceSqlConfiguration(exe + ".config");
            const string extensionKey = "/configuration/applicationSettings/HttpService.Properties.Settings/setting[@name='ExtensionLibrary']/value";
            string plugin = SingleXml(host.RequireXml(), extensionKey).InnerText.Trim();
            if (plugin.Length == 0 || System.IO.Path.IsPathRooted(plugin) && !HttpServiceConfiguration.IsAbsolute(plugin) ||
                !String.Equals(System.IO.Path.GetFileName(plugin), "Bars.CashDesk.External.dll", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(System.IO.Path.GetFullPath(PathOf(root, plugin))))
                throw new InvalidOperationException("Проверь, что HttpService подключает существующую библиотеку Bars.CashDesk.External.dll.");
            return OpenXml(PathOf(root, "SkiBars2CardProcessor.config"), "ConnectionString", MainDatabase,
                document => SingleXml(document, "/SkiBars2CardProcessorConfig/ConnectionString"));
        }

        private static ServiceSqlConfiguration OpenBlSki(string root, string exe, string serviceName)
        {
            if (!File.Exists(PathOf(root, @"plugins\Controllers\BlSki.dll")))
                throw new InvalidOperationException("В папке BServer не найден модуль BlSki.");
            return OpenXml(PathOf(root, "BlSkiConfig.xml"), "ConnectionString", MainDatabase,
                document => SingleXml(document, "/BlSkiConfig/ConnectionString"));
        }

        private static ServiceSqlConfiguration OpenLegacyJson(string root, string serviceName)
        {
            string key = Basic;
            string baseFile = PathOf(root, "appsettings.json");
            string environment = SqlEnvironment(serviceName, false);
            if (environment.Length != 0)
            {
                string overlay = PathOf(root, "appsettings." + environment + ".json");
                if (HasJsonField(overlay, key))
                    return OpenJson(overlay, null, new JsonTarget(key, MainDatabase));
            }
            return OpenJson(baseFile, null, new JsonTarget(key, MainDatabase));
        }

        private static ServiceSqlConfiguration OpenPayment(string root, string exe, string serviceName)
        {
            string active = PathOf(root, @"configs\appsettings.json");
            string template = PathOf(root, @"defaults\configs\appsettings.json");
            if (!HasJsonField(active, Agent) && !HasJsonField(template, Agent))
                return OpenLegacyJson(root, serviceName);
            return OpenHostedJson(root, serviceName, new JsonTarget(Agent, "База Барса со схемой PaymentProcessing"));
        }

        private static ServiceSqlConfiguration OpenHostedJson(string root, string serviceName, params JsonTarget[] targets)
        {
            string working = PathOf(root, @"configs\appsettings.json");
            string template = PathOf(root, @"defaults\configs\appsettings.json");
            string environment = SqlEnvironment(serviceName, true);
            string environmentTemplate = PathOf(root, @"defaults\configs\appsettings." + environment + ".json");
            // The vendor host always reads configs/appsettings.json. An environment-specific
            // default only supplies the initial contents before that working file exists.
            if (File.Exists(working)) return OpenJson(working, null, targets);
            return OpenJson(working, new[] { File.Exists(environmentTemplate) ? environmentTemplate : template }, targets);
        }

        private static ServiceSqlConfiguration OpenJson(string file, string[] defaults, params JsonTarget[] roles)
        {
            var configuration = new ServiceSqlConfiguration(file);
            var layers = (defaults ?? new string[0]).Select(ReadIfPresent).Where(bytes => bytes != null).ToList();
            if (configuration.original != null) layers.Add(configuration.original);
            if (layers.Count == 0) throw new InvalidOperationException("Рабочий конфиг и его шаблон не найдены: " + file);
            var data = layers.Select(bytes => ReadJson(Decode(bytes))).ToArray();
            if (roles.Any(role => role.Key == Agent))
            {
                string provider = EffectiveJson(data, "DbProvider");
                string connection = EffectiveJson(data, Agent);
                if (provider == "1" || provider.IndexOf("postgre", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    Regex.IsMatch(connection, @"(?:^|;)\s*(Host|Username)\s*=", RegexOptions.IgnoreCase))
                    throw new InvalidOperationException("PaymentProcessing настроен на PostgreSQL.");
            }
            if (configuration.original == null && defaults != null)
                configuration.seed = ReadIfPresent(defaults[defaults.Length - 1]);
            configuration.Targets = roles.Select(role => Make(role.Key, role.Label, EffectiveJson(data, role.Key),
                role.Suggested, role.Missing)).ToArray();
            return configuration;
        }

        private static string EffectiveJson(IEnumerable<Dictionary<string, object>> layers, string key)
        {
            string value = "";
            foreach (var layer in layers)
            {
                object field;
                if (TryJsonField(layer, key, out field)) value = Convert.ToString(field);
            }
            return value;
        }

        private static bool HasJsonField(string file, string key)
        {
            byte[] data = ReadIfPresent(file);
            object field;
            return data != null && TryJsonField(ReadJson(Decode(data)), key, out field);
        }

        private static string SqlEnvironment(string serviceName, bool modern)
        {
            string asp = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", EnvironmentVariableTarget.Machine);
            string dotnet = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT", EnvironmentVariableTarget.Machine);
            if (serviceName == null)
            {
                asp = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? asp;
                dotnet = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? dotnet;
            }
            else
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName))
                {
                    var entries = key == null ? null : key.GetValue("Environment") as string[];
                    foreach (string entry in entries ?? new string[0])
                    {
                        if (entry.StartsWith("ASPNETCORE_ENVIRONMENT=", StringComparison.OrdinalIgnoreCase))
                            asp = entry.Substring("ASPNETCORE_ENVIRONMENT=".Length);
                        if (entry.StartsWith("DOTNET_ENVIRONMENT=", StringComparison.OrdinalIgnoreCase))
                            dotnet = entry.Substring("DOTNET_ENVIRONMENT=".Length);
                    }
                }
            }
            string environment = modern ? asp ?? dotnet ?? "Production" : asp ?? "";
            if (environment.Length != 0 && !Regex.IsMatch(environment, @"\A[A-Za-z0-9._-]{1,64}\z"))
                throw new InvalidOperationException("Не удалось определить имя окружения службы для выбора конфига.");
            return environment;
        }
    }
}

