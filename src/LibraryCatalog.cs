using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Xml;
using System.Text;
namespace ServiceTool
{
    internal enum LibraryKind { Msi, Inno, DotNet, Framework, Access, VcBundle, Composite, VcLegacy }
    internal sealed class LibraryPackage
    {
        public string Id, Name, Group, RelativePath, Version, Architecture, Sha256, ProductCode, UpgradeCode, RuntimeFamily, UninstallKey;
        public LibraryKind Kind;
        public int Order;
        public string FrameworkVersion = "4.8.1";
        public bool Preview;
        internal LibraryPackage Copy() { return (LibraryPackage)MemberwiseClone(); }
        public bool Interactive { get { return false; } }
        public bool Recommended { get { return !Preview && Kind != LibraryKind.Composite && !LibraryDevExpress.IsOptionalLegacy(this); } }
    }
    internal static class LibraryCatalog
    {
        private static readonly LibraryPackage[] Entries = new LibraryPackage[]
        {
            new LibraryPackage { Id = @"pkg_57C9F68DCD9837822CC70633", Name = @".NET Framework 4.8.1 Developer Pack", Group = @".NET Framework", RelativePath = @"1.NDP481-DevPack-ENU.exe", Version = @"4.8.9256.5", Architecture = @"both", Sha256 = @"FD9AE4B63CBC8F7637249C4B29D25281B1F70FBE6D650109DCBF2BDF596CF994", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"", UninstallKey = @"", Kind = LibraryKind.Framework, Order = 0, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_FEB269BCC7B16EF0BF418049", Name = @"DevExpress 15.1.4", Group = @"DevExpress", RelativePath = @"6.DevExpress 15.1.4.7z", Version = @"15.1.4", Architecture = @"both", Sha256 = @"7791CF3406675EEE16AD278C18FB11D682426935CB4F06D1C0922ACE52346E2A", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"", UninstallKey = @"Библиотеки DevExpress 15.1.4_is1", Kind = LibraryKind.Inno, Order = 11, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_2A3B98DA13601AE4697AE643", Name = @"DevExpress 22.1.4", Group = @"DevExpress", RelativePath = @"7.DevExpress 22.1.4.7z", Version = @"22.1.4", Architecture = @"both", Sha256 = @"AC99BB85B6B5922BE97A908FCD9B9BC08231345241C01CE41C59E20F6B7A5BC2", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"", UninstallKey = @"Библиотеки DevExpress 22.1.4_is1", Kind = LibraryKind.Inno, Order = 12, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_0B8CB6ED76FC94C0CDB2ED30", Name = @"Microsoft System CLR Types for SQL Server 2014, разрядность x64", Group = @"SQL Server", RelativePath = @"2.SQLSysClrTypes_2014_x64.msi", Version = @"12.0.2402.11", Architecture = @"x64", Sha256 = @"14E13D88A76A2C05F90ED3F53A2C3C7CBC5593D3109E8BACDB45C12AB557A07F", ProductCode = @"{68BA34E8-9B9D-4A74-83F0-7D366B532D75}", UpgradeCode = @"{34CE963B-6DCD-437E-B75C-CF71A8E2FE77}", RuntimeFamily = @"", UninstallKey = @"", Kind = LibraryKind.Msi, Order = 20, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_426A6E1DE3B4DCD731D4A5A2", Name = @"Microsoft System CLR Types for SQL Server 2014, разрядность x86", Group = @"SQL Server", RelativePath = @"3.SQLSysClrTypes_2014.msi", Version = @"12.0.2402.11", Architecture = @"x86", Sha256 = @"D99D572BAAE44CC5B79A1759761E1D1F0491382F64CFB547D2EFBE56CD01CC84", ProductCode = @"{718FFB65-F6E4-4D62-861F-ED10ED32C936}", UpgradeCode = @"{E066D1A6-CDAF-4613-9B18-8C25C84DBDCB}", RuntimeFamily = @"", UninstallKey = @"", Kind = LibraryKind.Msi, Order = 20, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_66EAFF1A3893123E20744729", Name = @"Microsoft SQL Server 2014 Management Objects, разрядность x86", Group = @"SQL Server", RelativePath = @"4.SharedManagementObjects_2014.msi", Version = @"12.0.2000.8", Architecture = @"x86", Sha256 = @"654E7A016340A262F63F143984DCEF42C85C06AA92671BCAC22508F7C5B7BA41", ProductCode = @"{2774595F-BC2A-4B12-A25B-0C37A37049B0}", UpgradeCode = @"{87DFB838-5C35-4CE5-826E-3E21275D32F7}", RuntimeFamily = @"", UninstallKey = @"", Kind = LibraryKind.Msi, Order = 30, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_C146E8EB16588E05FB22F86F", Name = @"Microsoft SQL Server 2014 Management Objects  (x64), разрядность x64", Group = @"SQL Server", RelativePath = @"5.SharedManagementObjects_2014_x64.msi", Version = @"12.0.2000.8", Architecture = @"x64", Sha256 = @"A44DE01F0554962C2D9E80C947FF3918FADD2E5F4B9C5D1AFA523D6E84A37332", ProductCode = @"{1F9EB3B6-AED7-4AA7-B8F1-8E314B74B2A5}", UpgradeCode = @"{A85FACB4-80AB-414C-BC73-619E9F8783E5}", RuntimeFamily = @"", UninstallKey = @"", Kind = LibraryKind.Msi, Order = 30, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_274DF34EB5332ECDC5583864", Name = @".NET Runtime 6.0.36, разрядность x64", Group = @"Microsoft .NET", RelativePath = @"Microsoft .NET\.NET 6\dotnet-runtime-6.0.36-win-x64.exe", Version = @"6.0.36", Architecture = @"x64", Sha256 = @"6BDAD7BC4C41FE93D4AE7B0312B1D017CFE369D28E7E2E421F5B675F9FEEFE84", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"Microsoft.NETCore.App", UninstallKey = @"", Kind = LibraryKind.DotNet, Order = 125, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_0C50D8E6527B9D9840866220", Name = @"ASP.NET Core 6.0.36, разрядность x64", Group = @"Microsoft .NET", RelativePath = @"Microsoft .NET\.NET 6\aspnetcore-runtime-6.0.36-win-x64.exe", Version = @"6.0.36", Architecture = @"x64", Sha256 = @"06DBD26509079497C363B28060874D75D19C3797B83020F3C53F37FAA755A61D", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"Microsoft.AspNetCore.App", UninstallKey = @"", Kind = LibraryKind.DotNet, Order = 127, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_45C6EF3AF4B46C6753BC353B", Name = @".NET Runtime 8.0.34, разрядность x86", Group = @"Microsoft .NET", RelativePath = @"Microsoft .NET\.NET 8\dotnet-runtime-8.0.34-win-x86.exe", Version = @"8.0.34", Architecture = @"x86", Sha256 = @"7309F41A395EACCED0520801FBF0EC832BEE108BBA334F5A019CB3FC0EFC0E7C", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"Microsoft.NETCore.App", UninstallKey = @"", Kind = LibraryKind.DotNet, Order = 132, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_B920639F2ECB0B189FC377E6", Name = @".NET Runtime 8.0.34, разрядность x64", Group = @"Microsoft .NET", RelativePath = @"Microsoft .NET\.NET 8\dotnet-runtime-8.0.34-win-x64.exe", Version = @"8.0.34", Architecture = @"x64", Sha256 = @"CD57FD46BED9134F61B735EBC94592FA3872C6BA2C3562326A8EB47CF139CA75", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"Microsoft.NETCore.App", UninstallKey = @"", Kind = LibraryKind.DotNet, Order = 133, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_64FEFB421C9E0574B7910964", Name = @"ASP.NET Core 8.0.34, разрядность x86", Group = @"Microsoft .NET", RelativePath = @"Microsoft .NET\.NET 8\aspnetcore-runtime-8.0.34-win-x86.exe", Version = @"8.0.34", Architecture = @"x86", Sha256 = @"CFD87FFF8E744AD90138136E8123748D454C819AAC537C1E32F5438DD2AEAFD4", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"Microsoft.AspNetCore.App", UninstallKey = @"", Kind = LibraryKind.DotNet, Order = 134, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_FAC4BC8A57F00E8828346F3B", Name = @"ASP.NET Core 8.0.34, разрядность x64", Group = @"Microsoft .NET", RelativePath = @"Microsoft .NET\.NET 8\aspnetcore-runtime-8.0.34-win-x64.exe", Version = @"8.0.34", Architecture = @"x64", Sha256 = @"BCA9F91D9ACD40FE7D3F47F3371253D628FB2A9EBECFE33AAC444E3225456704", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"Microsoft.AspNetCore.App", UninstallKey = @"", Kind = LibraryKind.DotNet, Order = 135, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_D3C509C2A074E5E516CACE68", Name = @".NET Runtime 10.0.15, разрядность x64", Group = @"Microsoft .NET", RelativePath = @"Microsoft .NET\.NET 10\dotnet-runtime-10.0.15-win-x64.exe", Version = @"10.0.15", Architecture = @"x64", Sha256 = @"59B0DA003D18B76E8DCC0DC05BF7E54A0E6E83E7C569D57E1EE5C270664BB128", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"Microsoft.NETCore.App", UninstallKey = @"", Kind = LibraryKind.DotNet, Order = 141, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_3479B65D930B40435793C73B", Name = @"ASP.NET Core 10.0.15, разрядность x64", Group = @"Microsoft .NET", RelativePath = @"Microsoft .NET\.NET 10\aspnetcore-runtime-10.0.15-win-x64.exe", Version = @"10.0.15", Architecture = @"x64", Sha256 = @"D15A124F8A221F9DA1337333B713A5BD209FC1D712864D920946401A8FDA3F07", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"Microsoft.AspNetCore.App", UninstallKey = @"", Kind = LibraryKind.DotNet, Order = 143, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_B6EBB2805EE3965F9EAD7A55", Name = @"Visual C++ 2005–2013 + Lite", Group = @"Visual C++", RelativePath = @"0.Microsoft Visual C++ 2005-2022 Redistributable 14.52.37029.0.7z", Version = @"14.52.37029.0", Architecture = @"both", Sha256 = @"CD5735559CF808D4D0656855FDEB02349EEABD5D50A6C8F9257E868DD18C1F79", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"", UninstallKey = @"", Kind = LibraryKind.VcLegacy, Order = 399, FrameworkVersion = @"4.8.1", Preview = false },
            new LibraryPackage { Id = @"pkg_3F16601D5779195025248CFF", Name = @"Visual C++ v14 (2015–2026) + Lite", Group = @"Visual C++", RelativePath = @"0.Microsoft Visual C++ 2005-2022 Redistributable 14.52.37029.0.7z", Version = @"14.52.37029.0", Architecture = @"both", Sha256 = @"CD5735559CF808D4D0656855FDEB02349EEABD5D50A6C8F9257E868DD18C1F79", ProductCode = @"", UpgradeCode = @"", RuntimeFamily = @"", UninstallKey = @"", Kind = LibraryKind.VcBundle, Order = 400, FrameworkVersion = @"4.8.1", Preview = false },
        };
        private static readonly HashSet<string> SupportedIds = new HashSet<string>(Entries.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        internal static bool Supports(LibraryPackage package)
        {
            if (package == null) return false;
            if (SupportedIds.Contains(LibraryDiscovery.Id(package))) return true;
            Version number;
            return LibraryDevExpress.IsPackage(package) && Version.TryParse(package.Version, out number) &&
                (number.Major == 15 && number.Minor == 1 || number.Major == 22 && number.Minor == 1);
        }
        private static readonly System.Text.RegularExpressions.Regex RuntimeInstaller =
            new System.Text.RegularExpressions.Regex(
                @"\A/_libraries/Microsoft \.NET/\.NET (?<branch>\d{1,2})/(?<family>dotnet|aspnetcore)-runtime-(?<version>\d{1,2}\.\d{1,2}\.\d{1,8})-win-(?<arch>x64|x86)\.exe\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        internal static LibraryPackage RuntimeForBundle(string path)
        {
            var match = RuntimeInstaller.Match(path);
            if (!match.Success) return null;
            var version = new Version(match.Groups["version"].Value);
            if (version.Major.ToString() != match.Groups["branch"].Value || version.ToString() != match.Groups["version"].Value) return null;
            var package = new LibraryPackage {
                Kind = LibraryKind.DotNet, Version = version.ToString(),
                RuntimeFamily = match.Groups["family"].Value.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                    ? "Microsoft.NETCore.App" : "Microsoft.AspNetCore.App",
                Architecture = match.Groups["arch"].Value.ToLowerInvariant()
            };
            package.Id = LibraryDiscovery.Id(package);
            return SupportedIds.Contains(package.Id) ? package : null;
        }

        internal static bool CurrentBundlePath(string path)
        {
            const string prefix = "/_libraries/";
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            string relative = path.Substring(prefix.Length).Replace('/', '\\');
            if (relative.Equals("!ПОЯСНЕНИЕ.txt", StringComparison.OrdinalIgnoreCase)) return true;
            if (relative.StartsWith(@"Microsoft .NET\", StringComparison.OrdinalIgnoreCase)) return RuntimeForBundle(path) != null;
            if (relative.IndexOf('\\') < 0 && VcArchivePackage.Matches(relative)) return true;
            if (relative.IndexOf('\\') < 0 && LibraryDevExpress.MatchesArchive(relative))
            {
                var profiles = LibraryDevExpress.DescribeArchives(relative).ToArray();
                return profiles.Length==1 && Supports(profiles[0]);
            }
            lock (Gate) return Entries.Concat(current).Any(p => p.RelativePath.Equals(relative, StringComparison.OrdinalIgnoreCase));
        }
        private static IEnumerable<LibraryPackage> UpgradeCache(IEnumerable<LibraryPackage> packages)
        {
            foreach (var package in packages.Where(Supports))
            {
                var baseline = Entries.FirstOrDefault(p => p.Id == package.Id);
                yield return baseline != null && LibraryVersions.Compare(package.Version, baseline.Version) <= 0 ? baseline.Copy() : package;
            }
        }
        private static readonly Dictionary<string, int> StandardPositions = Entries
            .Select(p => new { Id = LibraryDiscovery.Id(p), Number = LeadingPosition(p.RelativePath) })
            .Where(p => p.Number >= 2 && p.Number <= 18)

            .ToDictionary(p => p.Id, p => p.Number, StringComparer.OrdinalIgnoreCase);

        internal static int StandardPosition(LibraryPackage package)
        {
            int number;
            if (StandardPositions.TryGetValue(package.Id, out number)) return number;
            if (LibraryDevExpress.IsPackage(package)) return package.Order + 1;
            number = LeadingPosition(package.RelativePath);
            return number >= 2 && number <= 18 ? number : 19;
        }

        private static int LeadingPosition(string path)
        {
            var first = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(path) ?? "", @"^\s*(\d+)(?:[. _-]|(?=[A-Za-zА-Яа-я]))");
            int number;
            return first.Success && Int32.TryParse(first.Groups[1].Value, out number) ? number : -1;
        }

        private static List<LibraryPackage> current = Normalize(Entries.Select(p => { p.Id = LibraryDiscovery.Id(p); return p; })
            );
        private static readonly object Gate = new object();
        private static List<LibraryPackage> Normalize(IEnumerable<LibraryPackage> packages)
        {
            var values = packages.Where(p => Supports(p) && IsLibraryLocation(p.RelativePath) && p.Kind != LibraryKind.Composite && (p.Name ?? "").IndexOf("RuntimePack Full", StringComparison.OrdinalIgnoreCase) < 0 && (p.RelativePath ?? "").IndexOf("RuntimePack_Full", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            foreach (var package in values.Where(p => p.Kind == LibraryKind.VcBundle || p.Kind == LibraryKind.VcLegacy))
            {
                package.Group = "Visual C++"; package.Name = package.Kind == LibraryKind.VcLegacy ? "Visual C++ 2005–2013 + Lite" : "Visual C++ v14 (2015–2026) + Lite";
            }
            foreach (var modern in values.Where(p => p.Kind == LibraryKind.VcBundle).ToList())
                if (!values.Any(p => p.Kind == LibraryKind.VcLegacy)) values.Add(LibraryDiscovery.Legacy(modern));
            return values;
        }
        private static bool IsLibraryLocation(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return false;
            if (Path.GetFileName(path).Equals(LibraryDevExpress.FileName, StringComparison.OrdinalIgnoreCase)) return false;
            string[] parts = path.Split('\\', '/');
            return (parts.Length == 1 || String.Equals(parts[0], "Microsoft .NET", StringComparison.OrdinalIgnoreCase))
                && SoftwareCatalog.PackageId(parts[parts.Length - 1]) == null;
        }

        internal static string CachePath { get { return ApplicationStorage.FilePath("library-catalog.xml"); } }
        public static List<LibraryPackage> All() { lock (Gate) return current.OrderBy(p => p.Order).ToList(); }
        public static LibraryPackage Find(string id) { lock (Gate) return current.FirstOrDefault(p => p.Id == id); }
        public static void Replace(IEnumerable<LibraryPackage> packages)
        {
            var values = Normalize(packages);
            if (values.Count == 0 || values.Count > 256 || values.Select(p => p.Id).Distinct().Count() != values.Count) throw new InvalidDataException("Некорректный каталог пакетов.");
            foreach (LibraryPackage value in values) Validate(value);
            for (int i = 0; i < values.Count; i++) values[i] = LibraryDevExpress.NormalizePackage(values[i]);
            lock (Gate) current = values;
        }
        public static void Merge(IEnumerable<LibraryPackage> packages)
        {
            var all = All().ToDictionary(p => p.Id);
            foreach (LibraryPackage package in UpgradeCache(packages)) all[package.Id] = package;
            Replace(all.Values);
        }
        internal static void MergeDiscovered(IEnumerable<LibraryPackage> packages)
        {
            var all = All().Where(p => !LibraryDevExpress.IsPackage(p))
                .Concat(Entries.Where(p => LibraryDevExpress.IsPackage(p)).Select(p => p.Copy()))
                .Concat(LibraryDevExpress.AdditionalManagedPackages().Where(Supports)).ToDictionary(p => p.Id);
            foreach (LibraryPackage package in packages.Where(p => Supports(p) && IsLibraryLocation(p.RelativePath))) all[package.Id] = package;
            Replace(all.Values);
        }
        public static void Validate(LibraryPackage p)
        {
            if (p == null || !System.Text.RegularExpressions.Regex.IsMatch(p.Id ?? "", "^[a-zA-Z0-9_-]{1,100}$") || !Enum.IsDefined(typeof(LibraryKind), p.Kind) ||
                String.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 512 || String.IsNullOrWhiteSpace(p.RelativePath) || p.RelativePath.Length > 1024 ||
                Path.IsPathRooted(p.RelativePath) || p.RelativePath.IndexOf(':') >= 0 || p.RelativePath.IndexOf('\0') >= 0 ||
                !System.Text.RegularExpressions.Regex.IsMatch(p.Sha256 ?? "", "^[0-9A-Fa-f]{64}$")) throw new InvalidDataException("Некорректная запись каталога.");
            if (p.Kind == LibraryKind.Msi) { Guid code; if (!Guid.TryParse(p.ProductCode, out code)) throw new InvalidDataException("Некорректный MSI ProductCode."); }
        }
        private static XmlElement Element(XmlDocument doc, LibraryPackage p)
        {
            Validate(p); XmlElement e = doc.CreateElement("package");
            foreach (System.Reflection.FieldInfo field in typeof(LibraryPackage).GetFields())
                e.SetAttribute(field.Name, Convert.ToString(field.GetValue(p), System.Globalization.CultureInfo.InvariantCulture));
            return e;
        }
        public static string Serialize(LibraryPackage p) { var doc = new XmlDocument(); doc.AppendChild(Element(doc, p)); return doc.OuterXml; }
        public static LibraryPackage Deserialize(string xml)
        {
            if (xml == null || xml.Length > 12000) throw new InvalidDataException("Слишком большая запись каталога.");
            var doc = LoadXml(new StringReader(xml)); return Read(doc.DocumentElement);
        }
        private static LibraryPackage Read(XmlElement e)
        {
            if (e == null || e.Name != "package") throw new InvalidDataException("Неверный формат пакета.");
            var p = new LibraryPackage();
            foreach (System.Reflection.FieldInfo field in typeof(LibraryPackage).GetFields())
            {
                if (!e.HasAttribute(field.Name)) continue;
                string value = e.GetAttribute(field.Name);
                if (field.FieldType == typeof(string)) field.SetValue(p, value);
                else if (field.FieldType == typeof(bool)) field.SetValue(p, Boolean.Parse(value));
                else if (field.FieldType == typeof(int)) field.SetValue(p, Int32.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
                else if (field.FieldType.IsEnum) field.SetValue(p, Enum.Parse(field.FieldType, value, false));
            }
            Validate(p); return p;
        }
        private static XmlDocument LoadXml(TextReader text)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2097152 };
            using (XmlReader reader = XmlReader.Create(text, settings)) { var doc = new XmlDocument { XmlResolver = null }; doc.Load(reader); return doc; }
        }
        public static void Save(string path)
        {
            var doc = new XmlDocument(); XmlElement root = doc.CreateElement("libraries"); root.SetAttribute("schema", "1"); doc.AppendChild(root);
            foreach (LibraryPackage p in All()) root.AppendChild(Element(doc, p));
            string directory = Path.GetDirectoryName(Path.GetFullPath(path)); Directory.CreateDirectory(directory);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { doc.Save(temporary); if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        public static List<LibraryPackage> ReadFile(string path)
        {
            using (var text = new StreamReader(path, Encoding.UTF8, true))
            {
                XmlDocument doc = LoadXml(text);
                if (doc.DocumentElement == null || doc.DocumentElement.Name != "libraries") throw new InvalidDataException("Неверный формат каталога.");
                return doc.DocumentElement.ChildNodes.OfType<XmlElement>().Select(Read).ToList();
            }
        }
        public static void Load(string path)
        { Replace(Entries.Concat(UpgradeCache(ReadFile(path))).GroupBy(p => p.Id).Select(g => g.Last())); }
    }
}
