using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Web.Script.Serialization;
using System.Xml;

namespace ServiceTool
{
    internal static class ServiceStartupPorts
    {
        private const int ConfigLimit = 1024 * 1024;
        private static readonly HashSet<string> TcpKeys = new HashSet<string>(new[]
        {
            "ServicePort", "ServicePortNoSsl", "HttpPort", "HttpsPort", "HttpHostPort", "WebApiPort", "HTTP_PORTS", "HTTPS_PORTS",
            "Port", "ListenPort", "TcpPort", "TcpListenPort", "Urls", "ListenUrl", "WebApiBaseAddress",
            "ServiceBaseAddress", "HostUrl"
        }, StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> UdpKeys = new HashSet<string>(
            new[] { "UdpPort", "UdpListenPort" }, StringComparer.OrdinalIgnoreCase);

        private sealed class Binding
        {
            internal IPAddress Address;
            internal bool Udp;
            internal int Port;
        }

        internal static List<string> Check(string executable, uint servicePid)
        {
            var messages = new List<string>();
            var bindings = ReadBindings(executable, messages);
            if (bindings.Count == 0)
            {
                if (messages.Count == 0) messages.Add("Проверка портов: в известных конфигурациях службы не найдены порты прослушивания.");
                return messages;
            }

            var owners = new Dictionary<uint, string>();
            var seen = new HashSet<string>();
            foreach (var protocol in bindings.GroupBy(item => item.Udp))
            {
                List<ServiceListener> listeners;
                string label = protocol.Key ? "UDP" : "TCP";
                try { listeners = ServiceEndpoints.Listeners(null, protocol.Key); }
                catch (Exception error)
                {
                    if (!(error is Win32Exception || error is IOException)) throw;
                    messages.Add("Не удалось проверить порты " + label + ". " + error.Message);
                    continue;
                }

                foreach (var listener in listeners)
                {
                    if (servicePid != 0 && listener.Pid == servicePid) continue;
                    IPAddress local;
                    if (!IPAddress.TryParse(listener.Address.Trim('[', ']'), out local) ||
                        !protocol.Any(binding => binding.Port == listener.Port && Overlaps(binding.Address, local))) continue;
                    string key = label + listener.Display + "/" + listener.Pid;
                    if (!seen.Add(key)) continue;
                    string process;
                    if (!owners.TryGetValue(listener.Pid, out process))
                    {
                        process = ProcessName(listener.Pid);
                        owners[listener.Pid] = process;
                    }
                    messages.Add("Порт " + label + " " + listener.Port + " из конфигурации занят. " +
                        listener.Display + ", " + process + ".");
                }
            }
            return messages;
        }

        private static bool Overlaps(IPAddress desired, IPAddress actual)
        {
            if (desired == null) return true;
            if (desired.IsIPv4MappedToIPv6) desired = desired.MapToIPv4();
            if (actual.IsIPv4MappedToIPv6) actual = actual.MapToIPv4();
            return desired.AddressFamily == actual.AddressFamily &&
                (desired.Equals(actual) || IsWildcard(desired) || IsWildcard(actual));
        }

        private static bool IsWildcard(IPAddress address)
        {
            return IPAddress.Any.Equals(address) || IPAddress.IPv6Any.Equals(address);
        }

        private static string ProcessName(uint pid)
        {
            if (pid == 0) return "Windows не указала владельца";
            try
            {
                using (var process = Process.GetProcessById(checked((int)pid)))
                    return "процесс «" + process.ProcessName + "» (PID " + pid + ")";
            }
            catch (Exception error)
            {
                if (!(error is ArgumentException || error is InvalidOperationException ||
                    error is Win32Exception || error is OverflowException)) throw;
                return "PID " + pid + ", имя процесса недоступно";
            }
        }

        private static List<Binding> ReadBindings(string executable, List<string> messages)
        {
            var result = new List<Binding>();
            var files = ServiceHostingConfig.Candidates(executable).Concat(new[] {
                Path.ChangeExtension(executable, ".cfg"), executable + ".cfg", Path.ChangeExtension(executable, ".xml")
            });
            foreach (string file in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (stream.Length > ConfigLimit)
                        {
                            messages.Add("Порты не проверены по файлу «" + Path.GetFileName(file) + "». Файл превышает 1 МБ.");
                            continue;
                        }
                        if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        {
                            using (var reader = new StreamReader(stream))
                            {
                                var buffer = new char[ConfigLimit + 1];
                                int count = reader.ReadBlock(buffer, 0, buffer.Length);
                                if (count > ConfigLimit) throw new InvalidDataException();
                                var json = new JavaScriptSerializer { MaxJsonLength = ConfigLimit, RecursionLimit = 32 };
                                var values = json.DeserializeObject(new string(buffer, 0, count)) as IDictionary<string, object>;
                                ReadJson(values, result);
                            }
                        }
                        else ReadXml(stream, result);
                    }
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception error)
                {
                    if (!(error is XmlException || error is IOException || error is InvalidDataException ||
                        error is UnauthorizedAccessException || error is System.Security.SecurityException ||
                        error is ArgumentException || error is InvalidOperationException)) throw;
                    // Parser errors can contain arbitrary values from the config.
                    messages.Add("Порты не проверены по файлу «" + Path.GetFileName(file) + "». Не удалось прочитать конфигурацию.");
                }
            }
            return result;
        }

        private static void ReadJson(IDictionary<string, object> values, List<Binding> bindings)
        {
            if (values == null) return;
            foreach (var entry in values) AddSetting(bindings, entry.Key, Scalar(entry.Value));
            var endpoints = ObjectAt(ObjectAt(values, "Kestrel"), "Endpoints");
            if (endpoints == null) return;
            foreach (var endpoint in endpoints.Values.OfType<IDictionary<string, object>>())
                foreach (var entry in endpoint.Where(item => item.Key.Equals("Url", StringComparison.OrdinalIgnoreCase)))
                    AddSetting(bindings, "Urls", Scalar(entry.Value));
        }

        private static IDictionary<string, object> ObjectAt(IDictionary<string, object> parent, string key)
        {
            return parent == null ? null : parent.FirstOrDefault(entry =>
                entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value as IDictionary<string, object>;
        }

        private static string Scalar(object value)
        {
            if (value is string) return (string)value;
            return value is int ? ((int)value).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        }

        private static void ReadXml(Stream stream, List<Binding> bindings)
        {
            var document = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = ConfigLimit
            })) document.Load(reader);
            var root = document.DocumentElement;
            foreach (XmlElement element in root.ChildNodes.OfType<XmlElement>())
            {
                if (element.ChildNodes.OfType<XmlElement>().Any()) continue;
                AddSetting(bindings, element.LocalName, element.InnerText);
            }
            foreach (XmlElement setting in root.SelectNodes("./appSettings/add"))
                AddSetting(bindings, setting.GetAttribute("key"), setting.GetAttribute("value"));
            foreach (XmlElement value in root.SelectNodes("./applicationSettings/*/setting[@name]/value"))
                AddSetting(bindings, ((XmlElement)value.ParentNode).GetAttribute("name"), value.InnerText);
            foreach (XmlElement item in root.SelectNodes(".//baseAddresses/add[@baseAddress]"))
                AddSetting(bindings, "Urls", item.GetAttribute("baseAddress"));
        }

        private static void AddSetting(List<Binding> bindings, string key, string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return;
            bool udp = UdpKeys.Contains(key);
            if (!udp && !TcpKeys.Contains(key)) return;
            foreach (string entry in value.Split(';'))
            {
                string address = entry.Trim();
                int port;
                if (Int32.TryParse(address, out port))
                {
                    if (port > 0 && port <= 65535) bindings.Add(new Binding { Port = port, Udp = udp });
                    continue;
                }

                bool wildcard = address.IndexOf("://*:", StringComparison.Ordinal) >= 0 ||
                    address.IndexOf("://+:", StringComparison.Ordinal) >= 0;
                if (wildcard) address = address.Replace("://*:", "://localhost:").Replace("://+:", "://localhost:");
                Uri uri;
                if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || uri.Port <= 0 ||
                    !String.IsNullOrEmpty(uri.UserInfo) ||
                    (uri.Scheme != "http" && uri.Scheme != "https" && uri.Scheme != "net.tcp" &&
                    uri.Scheme != "tcp" && uri.Scheme != "udp")) continue;

                IPAddress ip = null;
                if (!wildcard) IPAddress.TryParse(uri.Host.Trim('[', ']'), out ip);
                if (!wildcard && ip == null && uri.IsLoopback)
                {
                    bindings.Add(new Binding { Port = uri.Port, Udp = udp || uri.Scheme == "udp", Address = IPAddress.Loopback });
                    ip = IPAddress.IPv6Loopback;
                }
                bindings.Add(new Binding { Port = uri.Port, Udp = udp || uri.Scheme == "udp", Address = ip });
            }
        }
    }
}
