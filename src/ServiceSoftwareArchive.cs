using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ServiceTool
{
    internal static class ServiceSoftwareArchive
    {
        internal const string DesktopFile = "Это можешь удалить.7z";
        private const long MaximumArchive = 512L * 1024 * 1024;

        internal static SoftwarePackage Describe(SoftwareDefinition app, string archive, string source)
        {
            ToolsDeployment.SafePath(archive);
            using (var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length > MaximumArchive)
                    throw new InvalidDataException("Слишком большой архив установщика " + app.Name + ".");
                VcArchivePackage.ValidateSevenZip(archive, app.Name);
                string sha256 = LibraryCancellation.Hash(input);
                string[] entries = ListEntries(archive);
                var installer = SelectInstaller(app, entries);
                if (app.Id == "telegram" && !entries.Contains(DesktopFile, StringComparer.Ordinal))
                    throw new InvalidDataException("В архиве Telegram отсутствует файл «" + DesktopFile + "».");

                var known = app.FindInstaller(installer.Value);
                return new SoftwarePackage { Id=app.Id, File=Path.GetFullPath(archive), Source=source,
                    Architecture="x64", Sha256=sha256, PayloadName=installer.Value,
                    InstallerVersion=installer.Groups["version"].Value,
                    Version=known != null ? known.Version : app.Id == "startallback" ? "0.0" : installer.Groups["version"].Value };
            }
        }

        internal static Match SelectInstaller(SoftwareDefinition app, IEnumerable<string> entries)
        {
            var entry = new Regex(app.PayloadPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var matches = entries.Select(name => entry.Match(name)).Where(match => match.Success).ToArray();
            Version version;
            if (matches.Length != 1 || !Version.TryParse(matches[0].Groups["version"].Value, out version))
                throw new InvalidDataException("В архиве " + app.Name + " должен быть один установщик с версией в имени.");
            return matches[0];
        }

        private static string[] ListEntries(string archive)
        {
            string stage = CreateStage();
            try
            {
                var entries = new List<string>();
                bool overflow = false;
                var start = new ProcessStartInfo(VcArchivePackage.EnsureExtractor(stage),
                    "l -ba -slt -sccUTF-8 -bsp0 -- " + LibraryPlan.Quote(archive))
                {
                    UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=stage,
                    RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
                    StandardOutputEncoding=Encoding.UTF8
                };
                using (var process = Process.Start(start))
                {
                    if (process == null) throw new IOException("Не удалось запустить распаковщик 7-Zip.");
                    process.OutputDataReceived += (_, args) =>
                    {
                        const string prefix = "Path = ";
                        if (args.Data == null || !args.Data.StartsWith(prefix, StringComparison.Ordinal)) return;
                        if (entries.Count == 32) overflow = true;
                        else entries.Add(args.Data.Substring(prefix.Length));
                    };
                    process.ErrorDataReceived += delegate { };
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    try
                    {
                        try { process.StandardInput.WriteLine(VcArchivePackage.Password); process.StandardInput.Close(); }
                        catch (IOException) { if (!process.HasExited) throw; }
                        var timer = Stopwatch.StartNew();
                        while (!process.WaitForExit(100))
                        {
                            LibraryCancellation.Check();
                            if (timer.Elapsed.TotalSeconds > 30) throw new IOException("Истекло время чтения архива 7z.");
                        }
                        process.WaitForExit();
                        LibraryCancellation.Check();
                        if (process.ExitCode != 0 || overflow)
                            throw new InvalidDataException("Не удалось прочитать список файлов архива " + Path.GetFileName(archive) + ".");
                        return entries.ToArray();
                    }
                    finally
                    {
                        if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
                    }
                }
            }
            finally { PackageZipExtraction.CleanupFolder(stage, "Не удалось удалить временную папку: ", null); }
        }

        internal static void VerifyPayload(SoftwareDefinition app, SoftwarePackage package, string executable)
        {
            if (app.Id == "telegram") SoftwareTrust.Signature(executable, app.Publisher);
            if (package.PayloadName == null)
            {
                SoftwareTrust.Verify(SoftwareCatalog.Describe(app.Id, executable, package.Source), false);
                return;
            }

            var metadata = FileVersionInfo.GetVersionInfo(executable);
            Version version;
            string architecture = SoftwareCatalog.Architecture(executable);
            if ((architecture != "x64" && architecture != "x86") ||
                !String.Equals((metadata.ProductName ?? "").Trim(), app.PayloadProduct, StringComparison.OrdinalIgnoreCase) ||
                !Version.TryParse((metadata.ProductVersion ?? "").Trim(), out version) ||
                SoftwareCatalog.Compare(version.ToString(), package.InstallerVersion) != 0)
                throw new InvalidDataException("Метаданные распакованного EXE не соответствуют установщику " + app.Name + ".");
        }

        internal static string CopyDesktopFile(SoftwarePackage package, string desktop)
        {
            if (package.Id != "telegram") throw new ArgumentException("Ожидался архив Telegram.", "package");
            ToolsDeployment.SafePath(desktop);
            string stage = CreateStage();
            try
            {
                string staged = Path.Combine(stage, DesktopFile);
                using (var archive = new FileStream(package.File, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!String.Equals(LibraryCancellation.Hash(archive), package.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Архив Telegram изменился после установки.");
                    VcArchivePackage.ExtractInstaller(package.File, staged, "Telegram", VcArchivePackage.Password, null);
                }
                VcArchivePackage.ValidateSevenZip(staged, DesktopFile);
                Directory.CreateDirectory(desktop);
                string sha256 = SoftwareCatalog.Hash(staged);
                for (int index = 1; index <= 100; index++)
                {
                    string name = index == 1 ? DesktopFile : Path.GetFileNameWithoutExtension(DesktopFile) +
                        " (" + index + ")" + Path.GetExtension(DesktopFile);
                    string target = Path.Combine(desktop, name);
                    if (File.Exists(target))
                    {
                        ToolsDeployment.SafePath(target);
                        if (String.Equals(SoftwareCatalog.Hash(target), sha256, StringComparison.OrdinalIgnoreCase)) return name;
                        continue;
                    }
                    File.Copy(staged, target, false);
                    return name;
                }
                throw new IOException("Не удалось подобрать свободное имя для файла на рабочем столе.");
            }
            finally { PackageZipExtraction.CleanupFolder(stage, "Не удалось удалить временную папку: ", null); }
        }

        private static string CreateStage()
        {
            return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                "bars-program-" + Guid.NewGuid().ToString("N"))).FullName;
        }
    }
}
