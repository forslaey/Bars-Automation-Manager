using System;
using System.IO;
using System.Threading;

namespace ServiceTool
{
    internal static class Win10Tweaker
    {
        internal const string Id = "win10tweaker";
        internal const string Name = "Win 10 Tweaker";
        internal const string Archive = Name + ".7z";
        internal const string Executable = Name + ".exe";
        internal const string Version = "20.7";
        internal const string ArchiveHash = "0185554F1576199358A8C89F02476165E317DA886546ECF9D6E6D48F0D25CBE3";
        private const string PayloadHash = "31CE3883241DCA180DBF4D22761E64FADD193F04C0970F8F854894AC58E82BB1";
        internal const string PreviousPayloadHash = "60B6AA8DD4EAEE84C68C172679849719A47B93443001DACBE70F078B1776228C";

        private static string Destination
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", Name, Executable);
            }
        }

        internal static void VerifyArchiveHash(string hash)
        {
            if (!String.Equals(hash, ArchiveHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 архива Win 10 Tweaker отличается от принятой версии.");
        }

        internal static SoftwarePackage Describe(string path, string source)
        {
            ToolsDeployment.SafePath(path);
            if (!String.Equals(Path.GetFileName(path), Archive, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Ожидался файл " + Archive + ".");
            string hash = SoftwareCatalog.Hash(path);
            VerifyArchiveHash(hash);
            return new SoftwarePackage { Id = Id, Version = Version, Architecture = "x86", File = Path.GetFullPath(path),
                Sha256 = hash, Source = source, PayloadName = Executable, InstallerVersion = Version };
        }

        internal static SoftwareCheck Detect()
        {
            string target = Destination;
            try
            {
                ToolsDeployment.SafePath(target);
                if (!File.Exists(target))
                    return new SoftwareCheck { Id = Id, State = LibraryState.Missing, Version = "", Executable = "", Detail = "" };
                return IdentifyInstalled(target, SoftwareCatalog.Hash(target));
            }
            catch (IOException error) { return Unknown(error.Message); }
            catch (UnauthorizedAccessException error) { return Unknown(error.Message); }
        }

        internal static SoftwareCheck IdentifyInstalled(string target, string hash)
        {
            bool previous = String.Equals(hash, PreviousPayloadHash, StringComparison.OrdinalIgnoreCase);
            if (!previous && !String.Equals(hash, PayloadHash, StringComparison.OrdinalIgnoreCase))
                return Unknown("Файл отличается от принятой версии.");
            return new SoftwareCheck { Id = Id, State = LibraryState.Installed, Version = Version,
                VersionLabel = previous ? Version + " (прежняя сборка)" : Version, UpdateAvailable = previous,
                Executable = target, Detail = "Переносимая программа, x86" };
        }

        private static SoftwareCheck Unknown(string reason)
        {
            return new SoftwareCheck { Id = Id, State = LibraryState.Unknown, Version = "", Executable = "", Detail = reason };
        }

        internal static LibraryInstallResult Remove(string expectedExecutable)
        {
            lock (BundlePublication.Gate)
            {
                var check = Detect();
                if (check.State != LibraryState.Installed ||
                    !String.Equals(check.Executable, expectedExecutable, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Установленный файл Win 10 Tweaker не подтверждён.");
                SoftwareMaintenance.EnsureProgramClosed(check.Executable, Name);
                LibraryCancellation.Check();
                File.Delete(check.Executable);
                if (File.Exists(check.Executable)) throw new IOException("Файл Win 10 Tweaker ещё на месте.");
                return new LibraryInstallResult { ExitCode = 0, State = LibraryState.Missing, Message = "Программа удалена." };
            }
        }

        internal static LibraryInstallResult Deploy(SoftwarePackage package, Func<bool> cancelled)
        {
            return Deploy(package, Destination, cancelled, VcArchivePackage.Password);
        }

        internal static LibraryInstallResult Deploy(SoftwarePackage package, string target, Func<bool> cancelled, string archivePassword)
        {
            VerifyArchiveHash(package.Sha256);
            ToolsDeployment.SafePath(package.File);
            ToolsDeployment.SafePath(target);
            string directory = Path.GetDirectoryName(target);
            Directory.CreateDirectory(directory);
            string stage = Path.Combine(directory, ".bars-tweaker-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                string staged = Path.Combine(stage, Executable);
                using (var input = new FileStream(package.File, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    VerifyArchiveHash(LibraryCancellation.Hash(input));
                    VcArchivePackage.ExtractInstaller(package.File, staged, Name, archivePassword, cancelled);
                }
                if (!String.Equals(SoftwareCatalog.Hash(staged), PayloadHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 распакованного EXE Win 10 Tweaker не совпадает.");
                lock (BundlePublication.Gate)
                {
                    ToolsDeployment.SafePath(target);
                    string current = File.Exists(target) ? SoftwareCatalog.Hash(target) : null;
                    if (current == null || String.Equals(current, PreviousPayloadHash, StringComparison.OrdinalIgnoreCase))
                        BundlePublication.Publish(staged, target, current, CancellationToken.None,
                            _ => LibraryCancellation.Check(cancelled));
                    else if (!String.Equals(current, PayloadHash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("По пути назначения уже есть другой файл Win 10 Tweaker.");
                }
                return new LibraryInstallResult { ExitCode = 0, State = LibraryState.Installed,
                    Message = "Переносимая программа распакована: " + target };
            }
            finally { PackageZipExtraction.CleanupFolder(stage, "Не удалось удалить временную папку: ", null); }
        }
    }
}

