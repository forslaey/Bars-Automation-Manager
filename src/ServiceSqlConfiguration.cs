using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml;

namespace ServiceTool
{
    internal sealed partial class ServiceSqlConfiguration
    {
        internal enum MissingDatabase { Block, CreateOnAgentStart, PrepareWebStore }

        internal sealed class Target
        {
            internal string Key, Label;
            internal MissingDatabase Missing;
            internal SqlConnectionStringBuilder Settings;
        }

        private const string Basic = "BarsDbConnectionString", Agent = "ConnectionString";
        private static readonly string[] Mobile = { "Bars.MobileService.exe", "Bars.Mobile.CashDesk.Service.exe" };
        private static readonly string[] Agents = { "Bars.Access.Service.exe", "Bars.AccessControllers.Agent.Service.exe" };
        private const string WebStore = "Bars.WebStore.Service.exe";
        private static readonly object FileGate = new object();
        private static readonly Regex JsonTokens = new Regex(@"""(?:\\.|[^""\\])*""|//[^\r\n]*|/\*[\s\S]*?\*/|[{}\[\]:,]|[^\s{}\[\]:,]+");
        internal readonly string Path;
        internal Target[] Targets { get; private set; }
        // An empty backup represents an override file which did not exist before saving.
        private string Backup { get { return Path + ".bars-sql.previous"; } }
        private Func<XmlDocument, XmlNode> xmlValue;
        private string executable, serviceName;
        private byte[] original;

        internal bool CanRollback { get { return original != null && File.Exists(Backup); } }

        internal static bool Supports(string executable)
        {
            string name = System.IO.Path.GetFileName(executable);
            return Mobile.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                Agents.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                String.Equals(name, WebStore, StringComparison.OrdinalIgnoreCase) ||
                name != null && SupplementalProfiles.ContainsKey(name);
        }

        internal static ServiceSqlConfiguration Open(string executable)
        {
            return OpenForService(executable, null);
        }

        internal static ServiceSqlConfiguration OpenForService(string executable, string serviceName)
        {
            if (!Supports(executable)) throw new InvalidOperationException("Для этой службы настройка SQL недоступна.");
            executable = System.IO.Path.GetFullPath(executable);
            string name = System.IO.Path.GetFileName(executable);
            string root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(executable));
            ServiceSqlConfiguration configuration;
            if (Mobile.Contains(name, StringComparer.OrdinalIgnoreCase))
                configuration = OpenXml(System.IO.Path.Combine(root, "Config.xml"), "Connection", "Основная база Барса", MobileValue);
            else if (String.Equals(name, WebStore, StringComparison.OrdinalIgnoreCase))
                configuration = OpenJson(System.IO.Path.Combine(root, "Bars.WebStore.Service.config.json"), null,
                    new JsonTarget("SkiBars2DbConnectionString", "Основная база Барса"),
                    new JsonTarget("WebStoreDbConnectionString", "База WebStore", "BarsWebStore", MissingDatabase.PrepareWebStore));
            else if (Agents.Contains(name, StringComparer.OrdinalIgnoreCase))
                configuration = OpenAgent(root, name);
            else configuration = SupplementalProfiles[name](root, executable, serviceName);
            configuration.executable = executable;
            configuration.serviceName = serviceName;
            return configuration;
        }

        internal ServiceSqlConfiguration Reopen()
        {
            return OpenForService(executable, serviceName);
        }

        private ServiceSqlConfiguration(string file)
        {
            Path = file;
            original = ReadIfPresent(file);
        }

        private static ServiceSqlConfiguration OpenAgent(string agentRoot, string agentName)
        {
            var configuration = new ServiceSqlConfiguration(System.IO.Path.Combine(agentRoot, "configs", "appsettings.Production.json"));
            var effective = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (string relative in new[] { @"defaults\configs\appsettings.json", @"defaults\configs\appsettings.Production.json",
                @"appsettings.json", @"appsettings.Production.json", @"configs\appsettings.json" })
                Overlay(effective, ReadIfPresent(System.IO.Path.Combine(agentRoot, relative)));
            Overlay(effective, configuration.original);
            if (effective.Count == 0) throw new InvalidOperationException("Конфигурация агента и её шаблон не найдены.");
            string provider = Value(effective, "DbType");
            string agent = Value(effective, Agent);
            if (provider == "1" || provider.IndexOf("postgre", StringComparison.OrdinalIgnoreCase) >= 0 ||
                Regex.IsMatch(agent, @"(?:^|;)\s*(Host|Username)\s*=", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("У агента выбран PostgreSQL. Этот диалог настраивает SQL Server.");
            var primary = Make(Basic, "Основная база Барса", Value(effective, Basic));
            bool allow;
            string autoCreate = Value(effective, "EnableAutoCreateDb");
            bool access = String.Equals(agentName, "Bars.Access.Service.exe", StringComparison.OrdinalIgnoreCase);
            if (String.IsNullOrEmpty(autoCreate) && access)
                autoCreate = Value(effective, "AllowInitializeDatabase");
            bool canCreate = Boolean.TryParse(autoCreate, out allow) ? allow :
                String.IsNullOrEmpty(autoCreate) && !access;
            var secondary = Make(Agent, "База агента", agent, "BS2",
                canCreate ? MissingDatabase.CreateOnAgentStart : MissingDatabase.Block);
            bool bars3;
            configuration.Targets = Boolean.TryParse(Value(effective, "UseBars3"), out bars3) && bars3
                ? new[] { secondary } : new[] { primary, secondary };
            return configuration;
        }

        private static Target Make(string key, string label, string value, string suggested = "", MissingDatabase missing = MissingDatabase.Block)
        {
            var settings = new SqlConnectionStringBuilder();
            if (!String.IsNullOrWhiteSpace(value))
            {
                try { settings.ConnectionString = value; }
                catch (ArgumentException) { throw new InvalidOperationException("Неподдерживаемый формат строки подключения «" + label + "»."); }
            }
            if (String.IsNullOrWhiteSpace(settings.InitialCatalog)) settings.InitialCatalog = suggested;
            return new Target { Key = key, Label = label, Settings = settings, Missing = missing };
        }

        internal void Save(SqlConnectionStringBuilder[] values)
        {
            if (values.Length != Targets.Length || values.Any(value => value == null ||
                String.IsNullOrWhiteSpace(value.DataSource) || String.IsNullOrWhiteSpace(value.InitialCatalog)))
                throw new ArgumentException("Укажи сервер и имя для каждой базы.");
            lock (FileGate)
            {
                EnsureCurrent();
                byte[] source = original ?? seed;
                string text = source == null ? "{}" : Decode(source);
                if (xmlValue != null)
                {
                    var document = ReadXml(text);
                    xmlValue(document).InnerText = values[0].ConnectionString;
                    text = document.OuterXml;
                    if (xmlValue(ReadXml(text)).InnerText != values[0].ConnectionString)
                        throw new IOException("Не удалось проверить изменённый XML.");
                }
                else
                {
                    for (int i = 0; i < values.Length; i++)
                        text = WriteJsonValue(text, Targets[i].Key, values[i].ConnectionString);
                    var current = ReadJson(text);
                    for (int i = 0; i < values.Length; i++)
                        if (Value(current, Targets[i].Key) != values[i].ConnectionString)
                            throw new IOException("Не удалось проверить изменённый JSON.");
                }
                byte[] updated = Encode(text, source);
                if (original != null && original.SequenceEqual(updated)) return;
                string folder = System.IO.Path.GetDirectoryName(Path);
                Directory.CreateDirectory(folder);
                string temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temp, updated);
                    EnsureCurrent();
                    if (original == null)
                    {
                        using (File.Create(Backup)) { }
                        try { File.Move(temp, Path); }
                        catch { File.Delete(Backup); throw; }
                    }
                    else File.Replace(temp, Path, Backup);
                    original = updated;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        internal void Rollback()
        {
            lock (FileGate)
            {
                EnsureCurrent();
                if (!CanRollback) throw new InvalidOperationException("Предыдущая копия отсутствует.");
                byte[] previous = File.ReadAllBytes(Backup);
                if (previous.Length == 0)
                {
                    File.Delete(Path);
                    original = null;
                    File.Delete(Backup);
                    return;
                }
                File.Replace(Backup, Path, null);
                original = previous;
            }
        }

        private void EnsureCurrent()
        {
            byte[] current = ReadIfPresent(Path);
            if (original == null ? current != null : current == null || !original.SequenceEqual(current))
                throw new IOException("Файл изменился после открытия. Закрой окно и открой его снова.");
        }

        private static byte[] ReadIfPresent(string file)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length == 0 || stream.Length > 2 * 1024 * 1024)
                        throw new IOException("Некорректный размер файла конфигурации.");
                    var bytes = new byte[(int)stream.Length];
                    int count = 0;
                    while (count != bytes.Length)
                    {
                        int read = stream.Read(bytes, count, bytes.Length - count);
                        if (read == 0) throw new EndOfStreamException();
                        count += read;
                    }
                    return bytes;
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static Encoding TextEncoding(byte[] bytes)
        {
            if (bytes != null && bytes.Length >= 2)
            {
                if (bytes[0] == 255 && bytes[1] == 254) return Encoding.Unicode;
                if (bytes[0] == 254 && bytes[1] == 255) return Encoding.BigEndianUnicode;
                if (bytes.Length >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191)
                    return new UTF8Encoding(true, true);
                string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 200));
                var declaration = Regex.Match(head, @"^\s*<\?xml[^?]*\bencoding\s*=\s*['""]([^'""]+)['""]");
                if (declaration.Success && !declaration.Groups[1].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                    return Encoding.GetEncoding(declaration.Groups[1].Value, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            }
            return new UTF8Encoding(false, true);
        }

        private static string Decode(byte[] bytes)
        {
            Encoding format = TextEncoding(bytes);
            byte[] bom = format.GetPreamble();
            int skip = bytes.Take(bom.Length).SequenceEqual(bom) ? bom.Length : 0;
            return format.GetString(bytes, skip, bytes.Length - skip);
        }

        private static byte[] Encode(string text, byte[] original)
        {
            Encoding format = TextEncoding(original);
            byte[] bom = format.GetPreamble();
            return original != null && original.Take(bom.Length).SequenceEqual(bom)
                ? bom.Concat(format.GetBytes(text)).ToArray() : format.GetBytes(text);
        }

        private static XmlDocument ReadXml(string text)
        {
            var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2000000 }))
                document.Load(reader);
            return document;
        }

        private static XmlNode MobileValue(XmlDocument document)
        {
            var nodes = document.SelectNodes("/Config/Connection");
            if (nodes.Count != 1) throw new InvalidOperationException("В Config.xml должна быть ровно одна запись Config/Connection.");
            return nodes[0];
        }

        private static Match[] Tokens(string text)
        {
            return JsonTokens.Matches(text).Cast<Match>().Where(token => !token.Value.StartsWith("//", StringComparison.Ordinal)
                && !token.Value.StartsWith("/*", StringComparison.Ordinal)).ToArray();
        }

        private static Dictionary<string, object> ReadJson(string text)
        {
            Match[] tokens = Tokens(text);
            var normalized = new StringBuilder();
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i].Value;
                if (token == "," && i + 1 < tokens.Length &&
                    (tokens[i + 1].Value == "}" || tokens[i + 1].Value == "]")) continue;
                normalized.Append(token).Append(' ');
            }
            var json = new JavaScriptSerializer { MaxJsonLength = 4000000, RecursionLimit = 64 };
            var parsed = json.DeserializeObject(normalized.ToString()) as IDictionary<string, object>;
            if (parsed == null) throw new InvalidOperationException("Ожидался JSON-объект конфигурации.");
            return new Dictionary<string, object>(parsed, StringComparer.OrdinalIgnoreCase);
        }

        private static string WriteJsonValue(string text, string key, string value)
        {
            var serializer = new JavaScriptSerializer();
            string replacement = serializer.Serialize(value);
            Match[] tokens = Tokens(text);
            string[] segments = key.Split(':');
            int current = 0;
            for (int part = 0; part < segments.Length; part++)
            {
                int found = JsonMember(tokens, current, segments[part], serializer);
                bool leaf = part == segments.Length - 1;
                if (found == -1)
                {
                    for (int i = segments.Length - 1; i > part; i--)
                        replacement = "{ " + serializer.Serialize(segments[i]) + ": " + replacement + " }";
                    string line = Environment.NewLine + "  " + serializer.Serialize(segments[part]) + ": " + replacement;
                    if (tokens[current + 1].Value != "}") line += ",";
                    return text.Insert(tokens[current].Index + 1, line + Environment.NewLine);
                }
                Match entry = tokens[found];
                if (leaf && (entry.Value[0] == '"' || entry.Value == "null"))
                    return text.Remove(entry.Index, entry.Length).Insert(entry.Index, replacement);
                if (leaf || entry.Value != "{")
                    throw new InvalidOperationException("Поле SQL в JSON имеет неожиданный тип.");
                current = found;
            }
            throw new InvalidOperationException("Не удалось найти поле SQL в JSON.");
        }

        private static int JsonMember(Match[] tokens, int start, string name, JavaScriptSerializer serializer)
        {
            int depth = 1, result = -1;
            for (int i = start + 1; i < tokens.Length; i++)
            {
                string token = tokens[i].Value;
                if (token == "{" || token == "[") { depth++; continue; }
                if (token == "}" || token == "]") { if (--depth == 0) break; continue; }
                if (depth != 1 || token[0] != '"' || i + 2 >= tokens.Length || tokens[i + 1].Value != ":" ||
                    !String.Equals(serializer.Deserialize<string>(token), name, StringComparison.OrdinalIgnoreCase)) continue;
                if (result != -1) throw new InvalidOperationException("Поле SQL в JSON задано неоднозначно.");
                result = i + 2;
            }
            return result;
        }

        private static void Overlay(Dictionary<string, object> settings, byte[] file)
        {
            if (file == null) return;
            foreach (var item in ReadJson(Decode(file))) settings[item.Key] = item.Value;
        }

        private static string Value(Dictionary<string, object> settings, string key)
        {
            object value;
            return TryJsonField(settings, key, out value) ? Convert.ToString(value) : "";
        }

        private static bool TryJsonField(IDictionary<string, object> settings, string path, out object value)
        {
            value = null;
            foreach (string segment in path.Split(':'))
            {
                if (settings == null) return false;
                var matching = settings.Where(item => item.Key.Equals(segment, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matching.Length == 0) return false;
                if (matching.Length > 1) throw new InvalidOperationException("Поле SQL в JSON задано неоднозначно.");
                value = matching[0].Value;
                settings = value as IDictionary<string, object>;
            }
            return true;
        }

        internal static async Task<bool> CheckDatabase(SqlConnectionStringBuilder settings, MissingDatabase missingMode, CancellationToken token)
        {
            SqlException missing;
            try
            {
                await BarsSqlConfiguration.Connect(settings, false, token).ConfigureAwait(false);
                return true;
            }
            catch (SqlException error)
            {
                if (missingMode == MissingDatabase.Block || !error.Errors.Cast<SqlError>().Any(item => item.Number == 4060)) throw;
                missing = error;
            }
            var master = new SqlConnectionStringBuilder(settings.ConnectionString)
                { InitialCatalog = "master", ConnectTimeout = 6, Pooling = false };
            using (var connection = new SqlConnection(master.ConnectionString))
            using (var command = new SqlCommand(
                "SELECT DB_ID(@name), CASE WHEN HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW ANY DATABASE') = 1 "
                + "THEN 1 ELSE 0 END, CASE WHEN HAS_PERMS_BY_NAME(NULL, NULL, 'CREATE ANY DATABASE') = 1 "
                + "OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE DATABASE') = 1 THEN 1 ELSE 0 END", connection))
            {
                command.CommandTimeout = 6;
                command.Parameters.Add("@name", System.Data.SqlDbType.NVarChar, 128).Value = settings.InitialCatalog;
                await connection.OpenAsync(token).ConfigureAwait(false);
                using (var row = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                    if (await row.ReadAsync(token).ConfigureAwait(false) && row.IsDBNull(0) && row.GetInt32(1) == 1 &&
                        (missingMode == MissingDatabase.PrepareWebStore || row.GetInt32(2) == 1)) return false;
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(missing).Throw();
            return false;
        }
    }
}

