using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;

namespace ServiceTool
{
    internal static class ServiceHostingConfig
    {
        private const int ConfigLimit = 1024 * 1024;
        private static readonly HashSet<string> HttpKeys = new HashSet<string>(new[]
        {
            "Port", "HttpPort", "HttpsPort", "HttpHostPort", "WebApiPort", "WebApiBaseAddress",
            "ServiceBaseAddress", "ApiURL", "HostUrl", "Urls"
        }, StringComparer.OrdinalIgnoreCase);

        internal static List<string> Read(string executable)
        {
            var result = new List<string>();
            bool linkMark = Path.GetFileName(executable).Equals("DKLinkMark.exe", StringComparison.OrdinalIgnoreCase);
            var files = Candidates(executable).AsEnumerable();
            if (linkMark) files = files.Concat(new[] { Path.ChangeExtension(executable, ".cfg") });
            foreach (string file in files)
            {
                try
                {
                    if (!File.Exists(file) || new FileInfo(file).Length > ConfigLimit) continue;
                    if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        ReadJson(File.ReadAllText(file), result);
                    else
                        ReadXml(file, result, linkMark);
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (XmlException) { }
            }
            var distinct = result.Distinct(StringComparer.OrdinalIgnoreCase);
            return (linkMark ? distinct.OrderBy(url => url.StartsWith("https:", StringComparison.OrdinalIgnoreCase)) : distinct).ToList();
        }

        internal static string[] Candidates(string executable)
        {
            string root = Path.GetDirectoryName(executable);
            return new[] { executable + ".config", Path.Combine(root, "Config.xml"),
                Path.Combine(root, "appsettings.json"), Path.Combine(root, "appsettings.Production.json"),
                Path.Combine(root, "configs", "appsettings.json"), Path.Combine(root, "configs", "appsettings.Production.json") };
        }

        private static void ReadJson(string text, List<string> result)
        {
            // ASP.NET configuration allows comments. Leave comment-like text inside quoted values intact.
            string json = Regex.Replace(text, @"""(?:\\.|[^""\\])*""|//[^\r\n]*|/\*[\s\S]*?\*/",
                match => match.Value[0] == '"' ? match.Value : "");
            var root = new JavaScriptSerializer { MaxJsonLength = ConfigLimit, RecursionLimit = 32 }
                .DeserializeObject(json) as IDictionary<string, object>;
            Add(result, "Urls", Setting(root, "Urls") as string);
            Add(result, "HttpPort", Setting(root, "HTTP_PORTS") as string);
            Add(result, "HttpsPort", Setting(root, "HTTPS_PORTS") as string);
            var kestrel = Setting(root, "Kestrel") as IDictionary<string, object>;
            var endpoints = Setting(kestrel, "Endpoints") as IDictionary<string, object>;
            if (endpoints == null) return;
            foreach (var endpoint in endpoints.Values.OfType<IDictionary<string, object>>())
                Add(result, "Urls", Setting(endpoint, "Url") as string);
        }

        private static object Setting(IDictionary<string, object> values, string name)
        {
            return values == null ? null : values.FirstOrDefault(entry =>
                entry.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
        }

        private static void ReadXml(string file, List<string> result, bool linkMark)
        {
            var doc = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(file, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = ConfigLimit
            }))
                doc.Load(reader);
            foreach (XmlElement node in doc.DocumentElement.ChildNodes.OfType<XmlElement>())
            {
                if (HttpKeys.Contains(node.LocalName))
                    Add(result, node.LocalName, node.InnerText);
                if (linkMark && node.LocalName.Equals("ServicePortNoSsl", StringComparison.OrdinalIgnoreCase))
                    Add(result, "HttpPort", node.InnerText);
                if (linkMark && node.LocalName.Equals("ServicePort", StringComparison.OrdinalIgnoreCase))
                    Add(result, "HttpsPort", node.InnerText);
            }
            foreach (XmlElement node in doc.SelectNodes("/configuration/appSettings/add"))
                if (HttpKeys.Contains(node.GetAttribute("key")))
                    Add(result, node.GetAttribute("key"), node.GetAttribute("value"));
            foreach (XmlElement node in doc.SelectNodes("//baseAddresses/add[@baseAddress]"))
                Add(result, "Urls", node.GetAttribute("baseAddress"));
        }

        private static void Add(List<string> result, string key, string values)
        {
            if (String.IsNullOrWhiteSpace(values)) return;
            foreach (string item in values.Split(';'))
            {
                string value = item.Trim();
                int port;
                if (Int32.TryParse(value, out port) && port > 0 && port <= 65535)
                    value = (key.Equals("HttpsPort", StringComparison.OrdinalIgnoreCase) ? "https" : "http") +
                        "://localhost:" + port + "/";
                var match = Regex.Match(value, @"^(https?://)(?:0\.0\.0\.0|\[::\]|[+*])(?=[:/]|$)", RegexOptions.IgnoreCase);
                if (match.Success) value = match.Groups[1].Value + "localhost" + value.Substring(match.Length);
                Uri uri;
                if (Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Port > 0 && LocalServiceAddress.IsLocal(uri) &&
                    (uri.Scheme == "http" || uri.Scheme == "https") && String.IsNullOrEmpty(uri.UserInfo))
                    result.Add(LocalServiceAddress.Base(uri));
            }
        }
    }
}
