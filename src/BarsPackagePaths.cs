using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace ServiceTool
{
    internal static class BarsPackagePaths
    {
        internal const string AndroidBranch = "/_soft/_Bars/Android";
        internal static string Branch(bool services)
        {
            return services ? "/_soft/_Bars/Services" : "/_soft/_Bars/Soft";
        }

        internal static string LocalBranch(string parent, string name)
        {
            string current = Path.Combine(parent, name);
            string legacy = Path.Combine(parent, "_" + name);
            if (!Directory.Exists(legacy)) return current;
            if (!Directory.Exists(current)) return legacy;
            return !HasPackages(current, name) && HasPackages(legacy, name) ? legacy : current;
        }

        internal static bool HasPackages(string directory, string name)
        {
            try
            {
                if (!Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
                return name == "Android"
                    ? LocalFiles(directory, BarsAndroidPackages.IsApk, CancellationToken.None).Any()
                    : LocalFiles(directory, name == "Services", CancellationToken.None).Any();
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal const string DriverPattern = @"^KKT10-(\d+\.\d+\.\d+\.\d+)-windows(32|64)-setup\.exe$";
        internal static Match DriverName(string name)
        {
            return Regex.Match(name, DriverPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static IEnumerable<string> DriverFiles(string root)
        {
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) yield break;
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string branch in new[] { "Standard", "TS_PIOT", "" })
            {
                string folder = Path.Combine(root, branch);
                if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                foreach (string file in Directory.GetFiles(folder, "KKT10-*.exe"))
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                    if (!known.Add(Path.GetFileName(file)) && branch.Length == 0) continue;
                    yield return file;
                }
            }
        }

        internal static bool Include(string path)
        {
            return !path.Split('/').Any(part => part.Equals("_custom", StringComparison.OrdinalIgnoreCase));
        }

        internal static string Relative(string path, bool services)
        {
            string prefix = Branch(services) + "/";
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !Include(path))
                throw new InvalidDataException("Файл вне каталога Барс.");
            return path.Substring(prefix.Length);
        }

        internal static IEnumerable<string> LocalFiles(string root, bool services, CancellationToken token)
        {
            return LocalFiles(root, name => BarsReleaseCatalog.ValidName(name, services), token);
        }

        internal static IEnumerable<string> LocalFiles(string root, Func<string, bool> includeFile, CancellationToken token)
        {
            if (!Directory.Exists(root)) yield break;
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            ToolsDeployment.SafePath(root);
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string directory = pending.Pop();
                foreach (string child in Directory.EnumerateDirectories(directory))
                {
                    token.ThrowIfCancellationRequested();
                    if (Path.GetFileName(child).Equals("_custom", StringComparison.OrdinalIgnoreCase) ||
                        (File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                    pending.Push(child);
                }
                foreach (string path in Directory.EnumerateFiles(directory))
                {
                    token.ThrowIfCancellationRequested();
                    if (includeFile(Path.GetFileName(path)) &&
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                        yield return path.Substring(root.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                }
            }
        }

        internal static Version VersionOf(string text)
        {
            var matches = Regex.Matches(text ?? "", @"(?<![\d.])\d+(?:\.\d+){1,3}(?![\d.])");
            Version version;
            return matches.Count > 0 && Version.TryParse(matches[matches.Count - 1].Value, out version) ? version : null;
        }

        internal static Version PackageVersion(string name, string catalogVersion)
        {
            var fromName = VersionOf(Path.GetFileNameWithoutExtension(name));
            return fromName != null && fromName.Revision >= 0 ? fromName : VersionOf(catalogVersion) ?? fromName;
        }

        // A vendor build is not a BARS release. Keep filename display independent of routing.
        private static readonly Regex DisplayNumber = new Regex(
            @"(?:^|[. _-])v?(?<number>\d+(?<sep>[._])\d+(?:\k<sep>\d+){0,2})(?![._]\d)(?=$|[. _-])(?:[. _-]+build[. _-]*(?<build>\d+)(?=$|[. _-]))?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string DisplayVersion(string name, Version fallback)
        {
            string stem = Path.GetFileNameWithoutExtension(name ?? "");
            var matches = DisplayNumber.Matches(stem);
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                var match = matches[i];
                string text = match.Groups["number"].Value;
                if (text.Contains("_") && text.Count(c => c == '_') < 2) continue;
                Version parsed;
                if (!Version.TryParse(text.Replace('_', '.'), out parsed)) continue;
                string build = match.Groups["build"].Value;
                return parsed + (build.Length == 0 ? "" : "\r\nСборка " + build);
            }
            return fallback == null ? "Не указана" : fallback.ToString();
        }

        // Read only a matching application module. Never run or unpack the archive as a program.
        internal static string LocalModuleVersion(string path)
        {
            if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return null;
            const int limit = 8 * 1024 * 1024;
            try
            {
                string stem = Path.GetFileNameWithoutExtension(path);
                using (var file = File.OpenRead(path))
                using (var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Read))
                foreach (string ext in new[] { ".dll", ".exe" })
                {
                    var entries = zip.Entries.Where(e => e.Name.Equals(stem + ext, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(e => e.FullName.Length).ToArray();
                    if (entries.Length == 0) continue;
                    Version found = null;
                    if (entries.Length > 4) return null;
                    foreach (var entry in entries)
                    {
                        if (entry.Length <= 0 || entry.Length > limit) return null;
                        string tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".bin");
                        bool created = false;
                        try
                        {
                            using (var input = entry.Open())
                            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                created = true;
                                byte[] buffer = new byte[8192];
                                int n;
                                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    if (output.Length + n > entry.Length) return null;
                                    output.Write(buffer, 0, n);
                                }
                            }
                            Version version;
                            if (!Version.TryParse(System.Diagnostics.FileVersionInfo.GetVersionInfo(tmp).FileVersion, out version)
                                || (found != null && found != version)) return null;
                            found = version;
                        }
                        finally { if (created) File.Delete(tmp); }
                    }
                    return found + "\r\nИз " + ext.TrimStart('.').ToUpperInvariant();
                }
            }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.ComponentModel.Win32Exception) { }
            return null;
        }

        internal static string Official(string name, string catalogVersion, bool services)
        {
            Version version = PackageVersion(name, catalogVersion);
            if (version == null || version.Revision < 0 || (services &&
                (name.IndexOf("build", StringComparison.OrdinalIgnoreCase) >= 0 || name.StartsWith("HttpService", StringComparison.OrdinalIgnoreCase))))
                return name;
            string release = version.Revision + "." + version.Build;
            return services ? "_bin/" + release + "/" + name :
                version.Major + "." + version.Minor + ".xx." + version.Revision + "/" + release + "/" + name;
        }
    }
}
