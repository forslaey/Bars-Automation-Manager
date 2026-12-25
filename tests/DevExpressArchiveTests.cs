using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace ServiceTool
{
    internal static class DevExpressArchiveTests
    {
        private static readonly string[] Versions = { "8.2", "13.2.7", "15.1.4", "22.1.4" };
        private static readonly int[] RegistrationCounts = { 76, 357, 297, 284 };
        private const string SilverlightInteractivity = "System.Windows.Interactivity, Version=4.0.5.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35, ProcessorArchitecture=MSIL";
        private const string DesktopInteractivity = "System.Windows.Interactivity, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35, ProcessorArchitecture=MSIL";

        private static void Check(bool condition, string label)
        { if (!condition) throw new InvalidOperationException(label); }

        private static void CheckProfiles(string root)
        {
            foreach (string resourceName in new[] { "BARS.DevExpressLegacyGac", "BARS.DevExpressModernGac", "BARS.DevExpressGacResources", "BARS.DevExpressModernGacConfig" })
            using (var resource = typeof(LibraryDevExpress).Assembly.GetManifestResourceStream(resourceName))
            using (var data = new MemoryStream())
            {
                Check(resource != null, "Registration module is embedded in the same EXE");
                resource.CopyTo(data); data.Position = 0;
                EmbeddedHelpers.VerifyGacResource(data, resourceName);
                byte[] damagedModule = data.ToArray(); damagedModule[0] ^= 1;
                bool rejected = false;
                using (var corrupt = new MemoryStream(damagedModule))
                    try { EmbeddedHelpers.VerifyGacResource(corrupt, resourceName); }
                    catch (System.Security.SecurityException) { rejected = true; }
                Check(rejected, "Modified registrar/configuration is rejected before execution");
            }
            var all = Versions.Select(v => LibraryDevExpress.DescribeArchives("DevExpress " + v + ".7z").Single()).ToArray();
            Check(all.Select(p => p.Version).SequenceEqual(Versions), "The four archive profiles are independent.");
            Check(all.Take(2).All(p => !p.Recommended) && all.Skip(2).All(p => p.Recommended),
                "DevExpress 8.2 is optional; the remaining supported generations remain recommended.");
            Check(!LibraryCatalog.Deserialize(LibraryCatalog.Serialize(all[0])).Recommended,
                "An older cached catalogue cannot re-enable automatic selection of 8.2.");
            Check(LibraryVersions.Advice(new LibraryCheck { Package = all[0], State = LibraryState.Missing }).StartsWith("По необходимости"),
                "A missing optional legacy package is not presented as mandatory.");
            Check(all.Select(p => p.Id).Distinct().Count() == 4 && all.All(LibraryDevExpress.IsArchive), "Every archive keeps a separate stable component ID.");
            var archive2013 = LibraryDevExpress.DescribeArchives("DevExpress 2013.2.7.7z").Single();
            Check(archive2013.Version == "13.2.7" && archive2013.Id == all[1].Id, "The original 2013 edition name maps to the same row.");
            Check(LibraryDevExpress.DescribeArchives("11.DevExpress_v13.2.7.7z").Single().Id == all[1].Id, "An archive can retain the old installer naming.");
            Check(LibraryDevExpress.DescribeArchives("11DevExpress 2013.2.7.7z").Single().Id == all[1].Id,
                "A numeric prefix can directly precede the product name.");
            Check(!LibraryDevExpress.MatchesArchive("DevExpress 99.9.9.7z") && !LibraryDevExpress.MatchesArchive("DevExpress 8.2.exe"),
                "Unknown assembly families and executable installers are excluded.");
            var patch = LibraryDevExpress.DescribeArchives("DevExpress_22.1.25.7z").Single();
            Check(patch.Version == "22.1.25" && patch.Id != all[3].Id && LibraryDevExpress.IsArchive(patch),
                "New patches inherit the family's inventory and have an independent component identity.");
            var patchAlias = LibraryDevExpress.DescribeArchives("DevExpress 2013.2.19.7z").Single();
            Check(patchAlias.Version == "13.2.19" && patchAlias.Id != all[1].Id,
                "New patches also follow the old 2013 naming convention.");
            var patchCloud = BundlePackageIdentity.Read(null, "/_libraries/DevExpress_22.1.25.7z");
            Check(patchCloud != null && patchCloud.Key == "library|" + patch.Id, "Cloud and local patch identities agree.");
            Directory.CreateDirectory(Path.Combine(root, "DevExpress 22.1.25"));
            Directory.CreateDirectory(Path.Combine(root, "DevExpress 22.1.4"));
            LibraryDevExpress.DeleteVersionFolder(root, "22.1.25");
            Check(!Directory.Exists(Path.Combine(root, "DevExpress 22.1.25")) &&
                Directory.Exists(Path.Combine(root, "DevExpress 22.1.4")), "Deleting a patch preserves the previous version.");
            var combined = LibraryDevExpress.DescribeArchives("12.devexpress.7z").ToArray();
            Check(combined.Select(p => p.Version).SequenceEqual(Versions.Skip(2)) &&
                LibraryDevExpress.ArchivePriority(all[2]) > LibraryDevExpress.ArchivePriority(combined[0]),
                "An independent package wins over the old combined source.");
            var cloud = BundlePackageIdentity.Read(null, "/_libraries/11DevExpress 2013.2.7.7z");
            Check(cloud != null && cloud.Version == "13.2.7" && cloud.Key == "library|" + all[1].Id,
                "The uploaded archive name maps to the same component as the local catalogue.");
            Check(!LibraryCatalog.CurrentBundlePath("/_libraries/12.devexpress.7z") && LibraryCatalog.CurrentBundlePath("/_libraries/7.DevExpress 22.1.4.7z"),
                "The old combined package and the separate 22.1.4 archive are different cloud entries.");
            LibraryCatalog.MergeDiscovered(combined);
            Check(LibraryCatalog.Find(all[2].Id).RelativePath == "6.DevExpress 15.1.4.7z",
                "The catalogue accepts the previous combined source.");
            LibraryCatalog.MergeDiscovered(new[] { all[3] });
            Check(LibraryCatalog.Find(all[2].Id).RelativePath == "6.DevExpress 15.1.4.7z" &&
                LibraryCatalog.Find(all[3].Id).RelativePath == all[3].RelativePath,
                "A kit switch does not reuse the previous kit's combined archive.");
            const BindingFlags privateStatic = BindingFlags.Static | BindingFlags.NonPublic;
            var forVersion = typeof(LibraryDevExpress).GetMethod("ForVersion", privateStatic);
            var legacyGac = typeof(LibraryDevExpress).GetMethod("UsesLegacyGac", privateStatic);
            var profile13 = forVersion.Invoke(null, new object[] { "13.2.7" });
            Check((bool)legacyGac.Invoke(null, new[] { profile13, new AssemblyName(SilverlightInteractivity) }) &&
                !(bool)legacyGac.Invoke(null, new[] { profile13, new AssemblyName(DesktopInteractivity) }),
                "The 13.2.7 Silverlight assembly uses the legacy cache and Desktop Interactivity uses the modern cache.");

            foreach (string version in new[] { "DevExpress 8.2", "DevExpress 2013.2.7", "DevExpress 13.2.7", "DevExpress 15.1.4", "DevExpress 22.1.4" })
            {
                string installed = Path.Combine(root, version);
                Directory.CreateDirectory(installed);
                File.WriteAllText(Path.Combine(installed, "extra-manual-file.txt"), "fixture");
            }
            LibraryDevExpress.DeleteVersionFolder(root, "13.2.7");
            Check(!Directory.Exists(Path.Combine(root, "DevExpress 2013.2.7")) && !Directory.Exists(Path.Combine(root, "DevExpress 13.2.7")),
                "The 13.2.7 removal accepts both fixed installation directory names.");
            Check(Versions.Where(v => v != "13.2.7").All(v => Directory.Exists(Path.Combine(root, "DevExpress " + v))),
                "Removing a version preserves the other version folders.");
            foreach (string version in Versions.Where(v => v != "13.2.7"))
            {
                LibraryDevExpress.DeleteVersionFolder(root, version);
                Check(!Directory.Exists(Path.Combine(root, "DevExpress " + version)),
                    "The complete folder is removed for each version without needing its archive.");
            }

            string damaged = Path.Combine(root, all[0].RelativePath);
            File.WriteAllText(damaged, "truncated archive");
            Check(!LibraryDiscovery.Scan(root, _ => { }).Any(LibraryDevExpress.IsPackage), "Damaged archives do not replace the local catalogue entry.");
            bool originalRemovalRequested = false;
            try
            {
                LibraryDevExpress.Install(all[0], damaged, _ => { }, () => { originalRemovalRequested = true; return null; });
                throw new InvalidOperationException("Damaged archive was accepted.");
            }
            catch (InvalidDataException) { Check(!originalRemovalRequested, "A broken archive cannot remove the previous installation."); }
        }

        private static void CheckTheCopiedArchives(string root, string archiveSource)
        {
            if (String.IsNullOrWhiteSpace(archiveSource)) return;
            var packages = LibraryDiscovery.Scan(archiveSource, _ => { }).Where(LibraryDevExpress.IsArchive).ToArray();
            Check(packages.Select(package => package.Version).SequenceEqual(Versions.Skip(2)), "Only retained copied archives are discoverable.");
            Check(packages.Select(package => package.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2, "Every retained version reads its own copied file.");
            foreach (var package in packages)
            {
                string target = Path.Combine(root, "check-" + package.Version);
                Directory.CreateDirectory(target);
                string archive = Path.Combine(target, Path.GetFileName(package.RelativePath));
                File.Copy(LibrarySource.PackagePath(archiveSource, package), archive);
                LibrarySource.VerifyFile(archive, package);
                BundlePackageIdentity.ValidateLibraryArchive(archive, package.RelativePath);
                string extracted = ToolArchives.Extract(archive, CancellationToken.None, null, false, "payload", useBundled7Zip:true);
                int registrations = LibraryDevExpress.ValidateExtracted(package, extracted);
                Console.WriteLine("{0}: verified catalogue, 7z extraction and {1} GAC identities.", package.Name, registrations);
                Check(registrations == RegistrationCounts[Array.IndexOf(Versions, package.Version)],
                    "The complete registration inventory has been validated.");
            }

            string framework = Environment.Is64BitProcess ? "Framework64" : "Framework";
            if (File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", framework, "v2.0.50727", "fusion.dll")))
            {
                const BindingFlags privateStatic = BindingFlags.Static | BindingFlags.NonPublic;
                var profile = typeof(LibraryDevExpress).GetMethod("ForVersion", privateStatic).Invoke(null, new object[] { "13.2.7" });
                var cacheType = typeof(LibraryDevExpress).GetNestedType("AssemblyCache", BindingFlags.NonPublic);
                using ((IDisposable)Activator.CreateInstance(cacheType, BindingFlags.NonPublic | BindingFlags.Instance, null,
                    new[] { profile, new[] { SilverlightInteractivity, DesktopInteractivity } }, null))
                    Console.WriteLine("Opened isolated GAC registration backends without modifying installed assemblies.");
            }
        }

        private static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "bars-devexpress-archives-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                CheckProfiles(root);
                CheckTheCopiedArchives(root, Environment.GetEnvironmentVariable("BARS_DEVEXPRESS_TEST_ARCHIVES"));
                Console.WriteLine("PASS: separate DevExpress profiles, archive precedence, verified payload and independent removal paths.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { PackageZipExtraction.CleanupFolder(root, "Fixture cleanup: ", p => Console.WriteLine(p.Stage)); }
        }
    }
}
