using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ServiceTool
{
    internal sealed class SoftwareDefinition
    {
        public string Id, Name, Exe, Folder, Publisher;
        public SoftwareInstallerProfile[] Installers;
        public string ArchiveName, PayloadPattern, PayloadProduct;
        public bool IsServicePackage { get { return ArchiveName != null; } }
        internal bool IsVersionedArchive(string file)
        {
            string name = Path.GetFileName(file);
            if (!IsServicePackage) return false;
            return String.Equals(name, ArchiveName, StringComparison.OrdinalIgnoreCase) ||
                FindInstaller(name) == null && ArchiveVersion(file) != null;
        }

        internal Version ArchiveVersion(string file)
        {
            if (PayloadPattern == null || String.IsNullOrEmpty(file) ||
                !String.Equals(Path.GetExtension(file), ".7z", StringComparison.OrdinalIgnoreCase)) return null;
            string stem = Path.GetFileNameWithoutExtension(ArchiveName);
            var match = Regex.Match(Path.GetFileNameWithoutExtension(file),
                "^" + Regex.Escape(stem) + @"[ ._-]+v?(\d+(?:\.\d+){1,3})$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            Version number;
            return match.Success && Version.TryParse(match.Groups[1].Value, out number) ? number : null;
        }
        public bool Remote;

        internal SoftwareInstallerProfile FindInstaller(string file)
        {
            return Installers == null ? null : Installers.SingleOrDefault(installer =>
                String.Equals(installer.Name, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase));
        }
    }
    internal sealed class SoftwareInstallerProfile
    {
        internal readonly string Name, Version, Sha256, PayloadName;
        internal SoftwareInstallerProfile(string name, string version, string sha256, string payloadName = null)
        { Name = name; Version = version; Sha256 = sha256; PayloadName = payloadName; }
    }
    internal sealed class SoftwarePackage
    {
        public string Id, Version, Architecture, File, Sha256, Source, Url;
        internal BundleRemoteFile YandexFile;
        internal string PayloadName, InstallerVersion;
    }
    internal sealed class SoftwareCheck
    {
        public string Id, Version, Executable, Detail;
        public string VersionLabel;
        public LibraryState State;
        internal bool UpdateAvailable;
    }
    internal static class SoftwareCatalog
    {
        internal static readonly SoftwareDefinition[] ServiceApps = {
            new SoftwareDefinition { Id=Win10Tweaker.Id, Name=Win10Tweaker.Name, Exe=Win10Tweaker.Executable,
                Folder=Win10Tweaker.Name, ArchiveName=Win10Tweaker.Archive,
                Installers=new[] { new SoftwareInstallerProfile(Win10Tweaker.Archive, Win10Tweaker.Version,
                    Win10Tweaker.ArchiveHash, Win10Tweaker.Executable) } },
            new SoftwareDefinition { Id="bandicam", Name="Bandicam", Exe="bdcam.exe", Folder="Bandicam", ArchiveName="Bandicam.7z",
                PayloadPattern=@"^Bandicam (?<version>\d+(?:\.\d+){1,3})\.exe$", PayloadProduct="Bandicam", Installers=new[] {
                new SoftwareInstallerProfile("Bandicam 8.3.1.2537.exe", "8.3.1.2537",
                    "7E6816217E66151BB01EC782F5AE361F736CA15F680E7426D7752F18A0795757"),
                new SoftwareInstallerProfile("Bandicam 27.0.7.2687.exe", "27.0.7.2687",
                    "4FFF365B956A0A500B8341A4D0209235DD4E96E8DA001079880AF1CB13E1FE5B"),
                new SoftwareInstallerProfile("Bandicam 27.0.7.2687.7z", "27.0.7.2687",
                    "05E9F7B40E1B890F9E520B508962FABE71788F04599E565B18DE483DF48B1B47", "Bandicam 27.0.7.2687.exe") } },
            new SoftwareDefinition { Id="startallback", Name="StartAllBack", Exe="StartAllBackCfg.exe", Folder="StartAllBack", ArchiveName="StartBack AiO.7z",
                PayloadPattern=@"^StartBack AiO (?<version>\d+(?:\.\d+){1,3})\.exe$", PayloadProduct="StartBack",
                Installers=new[] { new SoftwareInstallerProfile("StartBack AiO 1.0.145.1.exe","3.9.29",
                    "9709EECCAC07CE71A9282E42CEC3E6842A6933F71080404552279B6977A71501"),
                new SoftwareInstallerProfile("StartBack AiO 1.0.145.7z", "3.9.29",
                    "AF2036635AD25611ACD34657B8BC61333D6DC03FCB87332BC48745E6F6D38630", "StartBack AiO 1.0.145.1.exe") } },
            new SoftwareDefinition { Id="winrar", Name="WinRAR", Exe="WinRAR.exe", Folder="WinRAR", ArchiveName="WinRAR.7z",
                PayloadPattern=@"^WinRAR (?<version>\d+(?:\.\d+){1,3})\.exe$", PayloadProduct="WinRAR",
                Installers=new[] { new SoftwareInstallerProfile("WinRAR 7.23.exe","7.23",
                    "2D1A2AD5D0690B620EF0C335BC7166FB6AE66E99425F4B3DB2984B22B58D9784"),
                new SoftwareInstallerProfile("WinRAR 7.7z", "7.23",
                    "E823103C0EB5C7956AA5712E2A5CA733A88BB3A3FB8760B507483F879022999F", "WinRAR 7.23.exe") } },
            new SoftwareDefinition { Id="telegram", Name="Telegram", Exe="Telegram.exe", Folder="Telegram Desktop",
                ArchiveName="Telegram.7z", PayloadProduct="Telegram Desktop", Publisher="Telegram FZ-LLC",
                PayloadPattern=@"^td-setup-win-x64-(?<version>\d+(?:\.\d+){1,3})\.exe$" },
        };
        internal static SoftwareDefinition FindServicePackage(string file)
        {
            string name = Path.GetFileName(file);
            return ServiceApps.SingleOrDefault(app => app.FindInstaller(name) != null || app.IsVersionedArchive(name));
        }

        internal static readonly SoftwareDefinition[] Apps = {
            new SoftwareDefinition { Id="chrome", Name="Google Chrome", Exe="chrome.exe", Folder=@"Google\Chrome\Application", Publisher="Google LLC" },
            new SoftwareDefinition { Id="notepad", Name="Notepad++", Exe="notepad++.exe", Folder="Notepad++", Publisher="NOTEPAD++" },
            new SoftwareDefinition { Id="7zip", Name="7-Zip", Exe="7zFM.exe", Folder="7-Zip", Publisher="" },
            new SoftwareDefinition { Id="anydesk", Name="AnyDesk", Exe="AnyDesk.exe", Folder="AnyDesk", Publisher="AnyDesk Software GmbH", Remote=true },
            new SoftwareDefinition { Id="rudesktop", Name="RuDesktop", Exe="rudesktop.exe", Folder="RuDesktop", Publisher="Advanced Technologies LLC", Remote=true },
        };
        internal static SoftwareDefinition Find(string id)
        { var value = Apps.Concat(ServiceApps).SingleOrDefault(a => a.Id == id); if (value == null) throw new InvalidDataException("Неизвестная программа"); return value; }
        internal static string Hash(string file)
        { using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) return LibraryCancellation.Hash(input, null); }
        internal static string Architecture(string file)
        {
            using (var input = new BinaryReader(File.OpenRead(file)))
            {
                if (input.BaseStream.Length < 64 || input.ReadUInt16() != 0x5a4d) throw new InvalidDataException("Файл не является EXE Windows");
                input.BaseStream.Position = 60; uint offset = input.ReadUInt32();
                if (offset > input.BaseStream.Length - 6) throw new InvalidDataException("Повреждённый заголовок EXE");
                input.BaseStream.Position = offset; if (input.ReadUInt32() != 0x4550) throw new InvalidDataException("Повреждённый PE");
                ushort machine = input.ReadUInt16(); return machine == 0x8664 ? "x64" : machine == 0x14c ? "x86" : "другая";
            }
        }
        internal static int Compare(string left, string right)
        {
            Version a, b;
            if (!Version.TryParse(left, out a) || !Version.TryParse(right, out b)) throw new InvalidDataException("Не удалось сравнить версии");
            return new Version(a.Major,a.Minor,Math.Max(0,a.Build),Math.Max(0,a.Revision)).CompareTo(new Version(b.Major,b.Minor,Math.Max(0,b.Build),Math.Max(0,b.Revision)));
        }
        internal static SoftwarePackage Describe(string id, string file, string source)
        {
            if (id == Win10Tweaker.Id) return Win10Tweaker.Describe(file, source);
            var service = ServiceApps.SingleOrDefault(item => item.Id == id);
            if (service != null)
            {
                if (service.IsVersionedArchive(file))
                    return ServiceSoftwareArchive.Describe(service, file, source);
                var profile = service.FindInstaller(file);
                if (profile == null)
                    throw new InvalidDataException("Имя файла не соответствует проверенному установщику " + service.Name + ".");
                return new SoftwarePackage { Id=id, File=Path.GetFullPath(file), Version=profile.Version,
                    Architecture="x64", Sha256=Hash(file), Source=source };
            }
            var app = Find(id); ToolsDeployment.SafePath(file); var info = new FileInfo(file);
            if (!info.Exists || info.Length < 65536 || info.Length > 300L*1024*1024) throw new InvalidDataException("Некорректный размер установщика");
            string name = info.Name, version, arch;
            if (id == "rudesktop" || id == "chrome")
            {
                if (!name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Нужен MSI " + app.Name + " x64");
                var properties = LibraryDiscovery.MsiProperties(file, out arch);
                if (!properties.ContainsKey("ProductName") || !String.Equals(properties["ProductName"],app.Name,StringComparison.OrdinalIgnoreCase) || arch != "x64") throw new InvalidDataException("Не подтверждён MSI для " + app.Name);
                version = properties["ProductVersion"];
                if(id=="chrome" && version.Split('.').Length!=4)throw new InvalidDataException("Версия старого MSI Chrome закодирована; используй актуальный автономный установщик Google");
            }
            else
            {
                var metadata = FileVersionInfo.GetVersionInfo(file);
                if ((metadata.ProductName ?? "").IndexOf(app.Name, StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidDataException("Метаданные установщика не соответствуют программе");
                arch = Architecture(file);
                if (id == "notepad")
                {
                    // NSIS bootstrapper is x86 even when the enclosed Notepad++ is x64.
                    Match match = Regex.Match(name, @"^npp\.(\d+(?:\.\d+){1,3})\.Installer\.x64\.exe$", RegexOptions.IgnoreCase);
                    if (!match.Success) throw new InvalidDataException("Нужен установщик Notepad++ Installer.x64.exe"); version = match.Groups[1].Value; arch = "x64";
                }
                else if (id == "7zip")
                {
                    Match match = Regex.Match(name, @"^7z(\d{2})(\d{2})-x64\.exe$", RegexOptions.IgnoreCase);
                    if (!match.Success || arch != "x64") throw new InvalidDataException("Нужен установщик 7-Zip x64"); version = Int32.Parse(match.Groups[1].Value) + "." + match.Groups[2].Value;
                }
                else { version = Regex.Match(metadata.FileVersion ?? "", @"^\d+(?:\.\d+){1,3}").Value; }
            }
            Version parsed; if (!Version.TryParse(version, out parsed)) throw new InvalidDataException("Не найдена версия установщика");
            return new SoftwarePackage { Id=id, File=Path.GetFullPath(file), Version=version, Architecture=arch, Sha256=Hash(file), Source=source, Url="" };
        }
        internal static void Validate(SoftwarePackage package, bool allowAnyDesk32)
        {
            Find(package.Id);
            if (!Environment.Is64BitOperatingSystem) throw new InvalidOperationException("Этот модуль устанавливает программы на Windows x64");
            if (package.Architecture != "x64" && !(package.Architecture == "x86" &&
                (package.Id == "anydesk" || package.Id == Win10Tweaker.Id)))
                throw new InvalidOperationException("Требуется x64; AnyDesk поддерживается также в разрядности x86");
            if (!Regex.IsMatch(package.Sha256 ?? "", @"\A[0-9a-fA-F]{64}\z")) throw new InvalidDataException("Нет контрольной суммы пакета");
        }
        internal static string FindFolder()
        {
            string adjacent = BundleFolders.FindSibling("_soft"); if (adjacent != null) return adjacent;
            return SoftwarePackageStorage.Folder(BundlePreferences.Load());
        }
        internal static List<SoftwarePackage> Local(string folder, Action<string> progress, string sourceLabel="Локальный _soft")
        { return Local(folder,progress,sourceLabel,true); }
        internal static List<SoftwarePackage> Local(string folder, Action<string> progress, string sourceLabel, bool onlineDigest)
        { return Local(folder,progress,sourceLabel,onlineDigest,false); }
        internal static List<SoftwarePackage> Local(string folder, Action<string> progress, string sourceLabel, bool onlineDigest, bool serviceOnly)
        {
            var packages = new List<SoftwarePackage>(); if (String.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return packages;
            ToolsDeployment.SafePath(folder);
            foreach (string file in Directory.GetFiles(folder))
            {
                LibraryCancellation.Check();
                var service = serviceOnly ? FindServicePackage(file) : null;
                string id = serviceOnly ? (service == null ? null : service.Id) : PackageId(file);
                if (id == null) continue;
                try { packages.Add(SoftwareTrust.ReadLocal(id, file, sourceLabel, onlineDigest)); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { progress(Path.GetFileName(file) + ": " + ex.Message); }
            }
            return packages;
        }
        internal static string PackageId(string file)
        {
            string name=Path.GetFileName(file).ToLowerInvariant();
            return name=="googlechromestandaloneenterprise64.msi"?"chrome":name.StartsWith("npp.")?"notepad":Regex.IsMatch(name,@"^7z\d+-x64\.exe$")?"7zip":name=="anydesk.exe"?"anydesk":name.StartsWith("rudesktop-")&&name.EndsWith("-x64.msi")?"rudesktop":null;
        }
    }
    internal static class SoftwareTrust
    {
        // The vendor's EXE is unsigned. This hash is independently matched to the official
        // ip7z/7zip release asset; future unsigned versions need a fresh official digest.
        internal const string Local7ZipHash = "d54bf805f9f3704d1e8db2fa3498ae7ef2df0312b40b558e7c71c734430a665d";
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct FileInfo { public uint Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, Subject; }
        [StructLayout(LayoutKind.Sequential)] private struct TrustData { public uint Size; public IntPtr Callback, Sip; public uint UI, Revocation, Union; public IntPtr File; public uint State; public IntPtr StateData, Url; public uint Flags, Context; }
        [DllImport("wintrust.dll",ExactSpelling=true,PreserveSig=true)] private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
        [DllImport("wintrust.dll",ExactSpelling=true)] private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll",ExactSpelling=true)] private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint index, [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterIndex);
        [DllImport("wintrust.dll",ExactSpelling=true)] private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);
        [StructLayout(LayoutKind.Sequential)] private struct ProviderCertHeader { public uint Size; public IntPtr Certificate; }
        internal static void Signature(string file, string publisher)
        {
            VerifySignature(file, publisher, null, IntPtr.Zero);
        }

        internal static void PinnedSignature(string file, FileStream input, params string[] certificateHashes)
        {
            VerifySignature(file, null, certificateHashes, input.SafeFileHandle.DangerousGetHandle());
            GC.KeepAlive(input);
        }

        internal static bool MatchesPublisher(string actual, string expected, bool installedAnyDesk)
        {
            return String.Equals(actual,expected,StringComparison.OrdinalIgnoreCase) ||
                (installedAnyDesk && expected == SoftwareCatalog.Find("anydesk").Publisher &&
                 String.Equals(actual,"philandro Software GmbH",StringComparison.OrdinalIgnoreCase));
        }

        internal static void CheckAnyDeskUpgradeTarget(string file)
        {
            if (!String.Equals(Path.GetFileName(file),"AnyDesk.exe",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Проверь путь установленного AnyDesk.");
            using (var input = File.OpenRead(file))
            {
                VerifySignature(file, SoftwareCatalog.Find("anydesk").Publisher, null,
                    input.SafeFileHandle.DangerousGetHandle(), true);
                GC.KeepAlive(input);
            }
        }

        private static void VerifySignature(string file, string publisher, string[] certificateHashes, IntPtr handle,
            bool installedAnyDesk = false)
        {
            var entry = new FileInfo { Size=(uint)Marshal.SizeOf(typeof(FileInfo)), Path=file, Handle=handle };
            IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FileInfo))); Marshal.StructureToPtr(entry,pointer,false);
            var data = new TrustData { Size=(uint)Marshal.SizeOf(typeof(TrustData)), UI=2, Union=1, File=pointer, State=1, Flags=0x1000|0x10 };
            Guid action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            try
            {
                int result = WinVerifyTrust(new IntPtr(-1),ref action,ref data);
                if (certificateHashes != null)
                {
                    const int untrustedRoot = unchecked((int)0x800B0109);
                    if ((result != 0 && result != untrustedRoot) || data.StateData == IntPtr.Zero)
                        throw new InvalidDataException("Подпись winac.exe не подтверждена.");
                    VerifyPinnedPublisher(data.StateData, certificateHashes);
                }
                else
                {
                    if (result != 0) throw new InvalidDataException("Windows не подтвердила подпись файла «"+file+"» (0x"+result.ToString("X8")+").");
                    using (var cert = installedAnyDesk ? VerifiedSigner(data.StateData) : new X509Certificate2(X509Certificate.CreateFromSignedFile(file)))
                    {
                        string actual = cert.GetNameInfo(X509NameType.SimpleName,false);
                        if (!MatchesPublisher(actual,publisher,installedAnyDesk))
                            throw new InvalidDataException("Неожиданный издатель файла «"+file+"». Ожидался «"+
                                publisher+"», подпись принадлежит «"+actual+"». Операция остановлена.");
                    }
                }
            }
            finally { data.State=2; WinVerifyTrust(new IntPtr(-1),ref action,ref data); Marshal.DestroyStructure(pointer,typeof(FileInfo)); Marshal.FreeHGlobal(pointer); }
        }

        private static X509Certificate2 VerifiedSigner(IntPtr state)
        {
            IntPtr provider = WTHelperProvDataFromStateData(state);
            IntPtr signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            IntPtr item = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
            if (item == IntPtr.Zero) throw new InvalidDataException("Не удалось определить издателя файла.");
            var header = (ProviderCertHeader)Marshal.PtrToStructure(item, typeof(ProviderCertHeader));
            if (header.Certificate == IntPtr.Zero) throw new InvalidDataException("Не удалось определить издателя файла.");
            return new X509Certificate2(header.Certificate);
        }

        private static void VerifyPinnedPublisher(IntPtr state, string[] expected)
        {
            using (var cert = VerifiedSigner(state))
            using (var sha256 = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha256.ComputeHash(cert.RawData)).Replace("-", "");
                if (!expected.Contains(actual, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("winac.exe подписан другим сертификатом.");
            }
        }
        private static readonly Dictionary<string,string> sessionDigests = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        private static string ApprovalFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"BARS\Manager\SoftwareApprovals"); } }
        private static bool Approved(SoftwarePackage package)
        {
            try
            {
                string folder=ApprovalFolder; if(!Directory.Exists(folder)) return false; ToolsDeployment.SafePath(folder);
                var acl=Directory.GetAccessControl(folder);
                string owner=acl.GetOwner(typeof(SecurityIdentifier)).Value;
                if(owner!="S-1-5-32-544" && owner!="S-1-5-18") return false;
                foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                {
                    string sid=rule.IdentityReference.Value;
                    if(rule.AccessControlType==AccessControlType.Allow && sid!="S-1-5-32-544" && sid!="S-1-5-18" &&
                        (rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.DeleteSubdirectoriesAndFiles))!=0) return false;
                }
                string path=Path.Combine(folder,package.Sha256.ToLowerInvariant()+".bin"); ToolsDeployment.SafePath(path);
                var fileAcl=File.GetAccessControl(path);
                if(fileAcl.GetOwner(typeof(SecurityIdentifier)).Value!="S-1-5-32-544") return false;
                foreach(FileSystemAccessRule rule in fileAcl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                    if(rule.AccessControlType==AccessControlType.Allow && rule.IdentityReference.Value!="S-1-5-32-544" && rule.IdentityReference.Value!="S-1-5-18" && (rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership))!=0) return false;
                byte[] bytes;
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var reader=new BinaryReader(stream))
                {
                    if(stream.Length>4096) return false;
                    bytes=reader.ReadBytes((int)stream.Length);
                }
                string value=Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes,null,DataProtectionScope.LocalMachine));
                return value==package.Id+"|"+package.Version+"|"+package.Sha256.ToLowerInvariant();
            }
            catch(IOException){return false;} catch(UnauthorizedAccessException){return false;} catch(CryptographicException){return false;}
        }
        private static void Remember(SoftwarePackage package)
        {
            if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return;
            string folder=ApprovalFolder; ToolsDeployment.SafePath(folder);
            var acl=new DirectorySecurity(); acl.SetAccessRuleProtection(true,false);
            acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null));
            foreach(var sid in new[]{WellKnownSidType.BuiltinAdministratorsSid,WellKnownSidType.LocalSystemSid}) acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid,null),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid,null),FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            Directory.CreateDirectory(folder,acl); Directory.SetAccessControl(folder,acl);
            string path=Path.Combine(folder,package.Sha256.ToLowerInvariant()+".bin"); ToolsDeployment.SafePath(path);
            byte[] value=ProtectedData.Protect(Encoding.UTF8.GetBytes(package.Id+"|"+package.Version+"|"+package.Sha256.ToLowerInvariant()),null,DataProtectionScope.LocalMachine);
            // Replace a pre-existing file so it inherits the protected directory's permissions.
            string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            try {File.WriteAllBytes(temp,value); var fileAcl=File.GetAccessControl(temp); fileAcl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)); File.SetAccessControl(temp,fileAcl); if(File.Exists(path))File.Delete(path); File.Move(temp,path);}
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
        // Describe computes the digest while this read lease excludes replacement and writes.
        // Never reuse it for an installer or a subsequent operation.
        internal static SoftwarePackage ReadLocal(string id, string file, string source, bool onlineDigest)
        {
            ToolsDeployment.SafePath(file);
            using (var lease = File.OpenRead(file))
            {
                var package = SoftwareCatalog.Describe(id, file, source);
                if (!String.Equals(Path.GetFullPath(package.File), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Изменился путь пакета.");
                LibraryCancellation.Check();
                VerifyPublisher(package, onlineDigest, lease);
                return package;
            }
        }

        internal static void Verify(SoftwarePackage package, bool onlineDigest)
        {
            if (!String.Equals(SoftwareCatalog.Hash(package.File),package.Sha256,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Файл изменился после проверки SHA-256");
            VerifyPublisher(package, onlineDigest, null);
        }

        private static void VerifyPublisher(SoftwarePackage package, bool onlineDigest, FileStream lease)
        {
            var definition = SoftwareCatalog.Find(package.Id);
            if (package.Id == Win10Tweaker.Id)
            {
                Win10Tweaker.VerifyArchiveHash(package.Sha256);
                return;
            }
            if (definition.IsServicePackage)
            {
                if (definition.IsVersionedArchive(package.File))
                {
                    if (String.IsNullOrEmpty(package.PayloadName))
                        throw new InvalidDataException("Содержимое архива установщика не проверено.");
                    return;
                }
                var profile = definition.FindInstaller(package.File);
                if (profile==null || profile.Version!=package.Version || !String.Equals(package.Sha256,profile.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 отличается от установщика, проверенного в виртуальной машине.");
                return;
            }
            if (package.Id == "7zip")
            {
                if (String.Equals(package.Sha256,Local7ZipHash,StringComparison.OrdinalIgnoreCase)) return;
                // Official ip7z/7zip release 26.06, 7z2606-x64.exe. Offline bootstrap on a clean machine.
                if (package.Architecture == "x64" && SoftwareCatalog.Compare(package.Version, "26.06") == 0 &&
                    String.Equals(package.Sha256, "9b697f65ecc2d9b0152f5ee96d72dde522a7827690349d9307935dacf40f42ec", StringComparison.OrdinalIgnoreCase)) return;
                lock (sessionDigests)
                {
                    string version;
                    if (sessionDigests.TryGetValue(package.Sha256, out version) && version == package.Version) return;
                }
                if (Approved(package)) return;
                if (!onlineDigest) throw new InvalidDataException("Для этой неподписанной версии 7-Zip нужен SHA-256 из официального релиза");
                var release = SoftwareSources.GitHubVersion(package.Version);
                if (!String.Equals(release.Sha256,package.Sha256,StringComparison.OrdinalIgnoreCase) || SoftwareCatalog.Compare(release.Version,package.Version)!=0) throw new InvalidDataException("7-Zip не совпадает с официальным релизом");
                Remember(package);
                lock (sessionDigests) sessionDigests[package.Sha256] = package.Version;
                return;
            }
            if (lease == null) Signature(package.File, definition.Publisher);
            else
            {
                VerifySignature(package.File, definition.Publisher, null, lease.SafeFileHandle.DangerousGetHandle());
                GC.KeepAlive(lease);
            }
        }
    }
}
