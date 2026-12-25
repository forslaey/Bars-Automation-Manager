using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ServiceTool
{
    internal static partial class LibraryDevExpress
    {
        private sealed class Profile
        {
            internal readonly string Version, Folder, UninstallKey, InventoryVersion;
            internal readonly int Order;
            internal bool LegacyRuntime { get { return InventoryVersion == "8.2"; } }
            internal string Display { get { return "DevExpress " + Version; } }
            internal string Archive { get { return Display + ".7z"; } }
            internal bool HasFolderName(string name)
            {
                return IdentityComparer.Equals(name, Folder) || IdentityComparer.Equals(name, Display);
            }

            internal Profile(string version, string folder, string uninstallName, int order, string inventoryVersion = null)
            {
                Version = version; Folder = folder; UninstallKey = uninstallName + "_is1"; Order = order;
                InventoryVersion = inventoryVersion ?? version;
            }

            internal LibraryPackage Package(string path)
            {
                var package = new LibraryPackage
                {
                    Name = Display, Group = "DevExpress", Kind = LibraryKind.Inno,
                    RelativePath = path, Version = Version, Architecture = "both", Order = Order,
                    UninstallKey = UninstallKey, ProductCode = "", UpgradeCode = "", RuntimeFamily = "",
                    Sha256 = new string('0', 64)
                };
                package.Id = LibraryDiscovery.Id(package);
                return package;
            }
        }

        private static readonly Profile[] Profiles = {
            new Profile("8.2", "DevExpress 8.2", "Библиотеки DevExpress", 9),
            new Profile("13.2.7", "DevExpress 2013.2.7", "Библиотеки DevExpress 2013.2.7", 10),
            new Profile("15.1.4", "DevExpress 15.1.4", "Библиотеки DevExpress 15.1.4", 5),
            new Profile("22.1.4", "DevExpress 22.1.4", "Библиотеки DevExpress 22.1.4", 6)
        };

        private static readonly Regex ArchiveName = new Regex(
            @"^(?:\d+\.?\s*)?DevExpress[ _.-]+v?(?<version>\d{1,4}\.\d+(?:\.\d+){0,2})\.7z$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly HashSet<string> LegacyWpfDesignNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DevExpress.Wpf.Charts.v8.2.dll.Design",
            "DevExpress.Wpf.Charts.v8.2.dll.VisualStudio.Design",
            "DevExpress.Wpf.Grid.v8.2.dll.Design",
            "DevExpress.Wpf.Grid.v8.2.dll.VisualStudio.Design"
        };

        private static Profile ForVersion(string version)
        {
            var known = Profiles.FirstOrDefault(p => p.Version == version);
            if (known != null) return known;
            Version number;
            if (!Version.TryParse(version, out number) || number.Build < 0 || version != number.ToString()) return null;
            string family = number.Major + "." + number.Minor;
            var template = Profiles.FirstOrDefault(p => p.Version == family ||
                p.Version.StartsWith(family + ".", StringComparison.Ordinal));
            if (template == null) return null;
            string folder = "DevExpress " + (number.Major == 13 ? "20" : "") + version;
            return new Profile(version, folder, "Библиотеки " + folder, template.Order, template.Version);
        }

        internal static bool IsAdditionalVersion(string version)
        {
            var profile = ForVersion(version);
            return profile != null && profile.Version != profile.InventoryVersion;
        }

        private static Profile ProfileForArchive(string path)
        {
            string version = ArchiveName.Match(Path.GetFileName(path) ?? "").Groups["version"].Value;
            if (version.StartsWith("2013.2.", StringComparison.Ordinal)) version = version.Substring(2);
            return ForVersion(version);
        }
        private static bool Combined(string path) { return IdentityComparer.Equals(Path.GetFileName(path), FileName); }

        internal static bool MatchesArchive(string path)
        { return Combined(path) || ProfileForArchive(path) != null; }

        internal static IEnumerable<LibraryPackage> DescribeArchives(string path)
        {
            if (Combined(path)) return Profiles.Where(p => p.Version == "15.1.4" || p.Version == "22.1.4").Select(p => p.Package(path));
            var profile = ProfileForArchive(path);
            return profile == null ? Enumerable.Empty<LibraryPackage>() : new[] { profile.Package(path) };
        }

        internal static IEnumerable<LibraryPackage> DefaultPackages()
        { return Profiles.Where(p => p.Version == "15.1.4" || p.Version == "22.1.4")
            .Select(p => p.Package((p.Order + 1) + "." + p.Archive)); }

        internal static bool IsPackage(LibraryPackage package)
        {
            if (package == null || package.Kind != LibraryKind.Inno || package.Group != "DevExpress") return false;
            var profile = ForVersion(package.Version);
            return profile != null && package.Id == LibraryDiscovery.Id(package) && package.UninstallKey == profile.UninstallKey;
        }

        internal static bool IsOptionalLegacy(LibraryPackage package)
        { return IsPackage(package) && (ForVersion(package.Version).LegacyRuntime || ForVersion(package.Version).InventoryVersion == "13.2.7"); }

        internal static bool IsArchive(LibraryPackage package)
        {
            return IsPackage(package) && DescribeArchives(package.RelativePath)
                .Any(candidate => candidate.Version == package.Version);
        }

        internal static LibraryPackage NormalizePackage(LibraryPackage package)
        {
            if (package.Kind != LibraryKind.Inno || package.Group != "DevExpress" || package.Version == null) return package;
            var profile = ForVersion(package.Version);
            if (profile == null || package.Id != LibraryDiscovery.Id(package)) return package;
            if (!DescribeArchives(package.RelativePath).Any(candidate => candidate.Version == package.Version))
            {
                // Old EXE entries retain their established component IDs.
                return profile.Package(profile.Archive);
            }
            var normalized = profile.Package(package.RelativePath);
            normalized.Sha256 = package.Sha256;
            return normalized;
        }

        internal static int ArchivePriority(LibraryPackage package)
        { return IsArchive(package) ? (Combined(package.RelativePath) ? 1 : 2) : 0; }

        private static string[] Inventory(Profile profile)
        {
            switch (profile.InventoryVersion)
            {
                case "8.2": return Files8;
                case "13.2.7": return Files13;
                case "15.1.4": return Files15;
                case "22.1.4": return Files22;
                default: throw new InvalidOperationException("Неизвестная версия DevExpress.");
            }
        }
    }
}
