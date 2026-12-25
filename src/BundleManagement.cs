using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;

namespace ServiceTool
{
    // Shared package identity: use the same metadata rules as the installers.
    internal sealed class BundlePackageIdentity
    {
        internal string Key, Version;
        internal static bool IsDynamicLibraryArchive(string path)
        { return VcArchivePackage.Matches(path) || LibraryDevExpress.MatchesArchive(path); }

        internal static void ValidateLibraryArchive(string path, string expectedName)
        {
            if (LibraryDevExpress.MatchesArchive(expectedName)) VcArchivePackage.ValidateSevenZip(path, "DevExpress");
            else VcArchivePackage.ValidateContainer(path);
        }

        internal static BundlePackageIdentity Read(string path,string relative)
        {
            if(relative.StartsWith("/_tools/",StringComparison.OrdinalIgnoreCase)||BundleRemoteFile.IsBarsPackage(relative))return null;
            if (relative.StartsWith("/_libraries/", StringComparison.OrdinalIgnoreCase) && VcArchivePackage.Matches(relative))
            {
                var archive = VcArchivePackage.Describe(relative);
                var profileId = archive.Id + "|x86";
                return new BundlePackageIdentity { Key = "library|" + profileId + "|" + archive.Architecture, Version = archive.Version };
            }
            if (relative.StartsWith("/_libraries/", StringComparison.OrdinalIgnoreCase) && LibraryDevExpress.MatchesArchive(relative))
            {
                var profiles = LibraryDevExpress.DescribeArchives(relative).ToArray();
                if (profiles.Length == 1)
                    return new BundlePackageIdentity { Key = "library|" + profiles[0].Id, Version = profiles[0].Version };
                return new BundlePackageIdentity { Key = "library|devexpress-combined", Version = profiles.Last().Version };
            }
            string ext=Path.GetExtension(relative);
            if(!ext.Equals(".exe",StringComparison.OrdinalIgnoreCase)&&!ext.Equals(".msi",StringComparison.OrdinalIgnoreCase))return null;
            // Staging names end in .part: MSI metadata still needs its real extension.
            string metadata=path, alias=null, copy=null;
            try
            {
                if(!Path.GetFileName(path).Equals(Path.GetFileName(relative),StringComparison.OrdinalIgnoreCase))
                {
                    alias = Path.Combine(Path.GetTempPath(), "bmi-" + Guid.NewGuid().ToString("N").Substring(0, 12));
                    Directory.CreateDirectory(alias);
                    copy = Path.Combine(alias, Path.GetFileName(relative));
                    File.Copy(path, copy, false);
                    metadata = copy;
                }
                string id=SoftwareCatalog.PackageId(relative);
                if(!String.IsNullOrEmpty(id))
                {
                        var p=SoftwareCatalog.Describe(id,metadata,"Комплект");
                        return new BundlePackageIdentity {Key="software|"+id+"|"+p.Architecture,Version=p.Version};
                }
                var library=LibraryDiscovery.Describe(metadata,relative);
                if(library!=null&&(library.Kind==LibraryKind.Access||library.Kind==LibraryKind.Framework||library.Kind==LibraryKind.Inno||library.Kind==LibraryKind.VcBundle))
                {
                    string arch=ExecutableArchitecture.Read(metadata);library.Id+="|"+arch;
                }
                if(library==null||LibraryVersions.Number(library.Version)==null)return null;
                return new BundlePackageIdentity {Key="library|"+library.Id+"|"+library.Architecture,Version=library.Version};
            }
            catch(Exception ex){if(ex is IOException||ex is ArgumentException||ex is System.Runtime.InteropServices.COMException||ex is UnauthorizedAccessException)return null;throw;}
            finally
            {
                if (alias != null)
                    try
                    {
                        if (copy != null) File.Delete(copy);
                        if (Directory.Exists(alias)) Directory.Delete(alias);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }
        internal static void ValidateUpgrade(string oldFile,string newFile,string relative)
        {
            var before=Read(oldFile,relative);var after=Read(newFile,relative);
            if(before==null||after==null||before.Key!=after.Key||!LibraryVersions.SameChannel(before.Version,after.Version)||LibraryVersions.Compare(after.Version,before.Version)<0)
                throw new IOException("Продукт, архитектура, ветка или версия обновления не подтверждены; локальный файл сохранён");
        }
    }
    internal static class BundlePreferences
    {
        static string FileName {get{return ApplicationStorage.FilePath("bundle-root.txt");}}
        private static readonly System.Collections.Generic.Dictionary<BundleSection,string> discovered =
            new System.Collections.Generic.Dictionary<BundleSection,string>();

        internal static string RememberedRoot()
        {
            try
            {
                if(File.Exists(FileName))
                {
                    string value=File.ReadAllText(FileName).Trim();
                    if(Path.IsPathRooted(value))
                    {
                        string trimmed=value.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
                        string root=BundleFolders.BundleRoot(trimmed.Length>Path.GetPathRoot(value).Length?trimmed:value);
                        if(!String.Equals(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)),
                            "Библиотеки", StringComparison.OrdinalIgnoreCase)) return root;
                    }
                }
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            catch(ArgumentException){}
            return null;
        }

        internal static string DiscoveredRoot(BundleSection section)
        {
            string value;
            lock (discovered) return discovered.TryGetValue(section, out value) && Directory.Exists(value) ? value : null;
        }

        internal static void UseDiscoveredRoot(BundleSection section, string root)
        {
            lock (discovered)
            {
                if (root == null) discovered.Remove(section);
                else discovered[section] = root;
            }
        }

        internal static string Load() { return Load(BundleSection.Any); }
        internal static string Load(BundleSection section)
        {
            return DiscoveredRoot(section) ?? RememberedRoot() ?? BundleFolders.DefaultRoot;
        }

        internal static void Save(string root)
        {
            Directory.CreateDirectory(ApplicationStorage.DirectoryPath);
            File.WriteAllText(FileName,Path.GetFullPath(root));
            lock (discovered) discovered.Clear();
        }
    }

    internal sealed class BundleOldFile
    {internal string Path,Hash;}
    internal static class BundleMaintenance
    {
        private static bool IsPackageEntry(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal static System.Collections.Generic.IEnumerable<string> PackageFiles(string root,CancellationToken token, IdentityCache cache = null)
        {
            string full=Path.GetFullPath(root);YandexBundleSource.LocalPath(full,"/containment-check");
            if(!Directory.Exists(full))yield break;
            var pending=new System.Collections.Generic.Stack<string>();pending.Push(full);int count=0;
            while(pending.Count>0)
            {
                token.ThrowIfCancellationRequested();string dir=pending.Pop();
                if (!IsPackageEntry(dir)) continue;
                IdentityCache.Listing listing;
                try { listing = cache == null ? IdentityCache.ListDirectory(dir) : cache.DirectoryEntries(dir); }
                catch (DirectoryNotFoundException) { continue; }
                foreach(string child in listing.Folders)
                {
                    token.ThrowIfCancellationRequested();
                    string name=Path.GetFileName(child);
                    if(name.Equals(".bars-download",StringComparison.OrdinalIgnoreCase)||name.Equals(".bars-resume",StringComparison.OrdinalIgnoreCase)||name.Equals("_tools",StringComparison.OrdinalIgnoreCase)||name.Equals("Журнал установки библиотек",StringComparison.OrdinalIgnoreCase))continue;
                    pending.Push(child);
                }
                foreach(string path in listing.Files)
                {
                    token.ThrowIfCancellationRequested();if(++count>20000)throw new IOException("Превышен предел локального каталога");
                    string ext=Path.GetExtension(path);
                    if((ext.Equals(".exe",StringComparison.OrdinalIgnoreCase)||ext.Equals(".msi",StringComparison.OrdinalIgnoreCase)) && IsPackageEntry(path)) yield return path;
                }
            }
        }
        internal sealed class IdentityCache : IDisposable
        {
            internal sealed class Listing
            {
                internal DateTime Written, Created;
                internal string[] Files, Folders;
                internal DirectoryChange Change;
            }
            // Directory timestamps alone can survive a restore or have coarse resolution.
            // Watch name changes only. File contents are checked separately at publication.
            internal sealed class DirectoryChange : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
            {
                private DirectoryChange() : base(true) { }
                [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
                internal static extern DirectoryChange FindFirstChangeNotification(string directory, bool subtree, uint filter);
                [System.Runtime.InteropServices.DllImport("kernel32.dll")]
                private static extern uint WaitForSingleObject(DirectoryChange handle, uint timeout);
                [System.Runtime.InteropServices.DllImport("kernel32.dll")]
                private static extern bool FindCloseChangeNotification(IntPtr handle);
                internal bool Unchanged { get { return !IsInvalid && WaitForSingleObject(this, 0) == 258; } }
                protected override bool ReleaseHandle() { return FindCloseChangeNotification(handle); }
            }
            private readonly System.Collections.Generic.Dictionary<string, Listing> directories =
                new System.Collections.Generic.Dictionary<string, Listing>(StringComparer.OrdinalIgnoreCase);
            internal static Listing ListDirectory(string path)
            {
                var info = new DirectoryInfo(path);
                return new Listing { Written = info.LastWriteTimeUtc, Created = info.CreationTimeUtc,
                    Files = Directory.GetFiles(path), Folders = Directory.GetDirectories(path) };
            }
            internal Listing DirectoryEntries(string path)
            {
                var info = new DirectoryInfo(path);
                Listing cached;
                if (directories.TryGetValue(path, out cached) && info.LastWriteTimeUtc == cached.Written &&
                    info.CreationTimeUtc == cached.Created && cached.Change.Unchanged) return cached;
                ForgetDirectory(path);
                if (directories.Count >= 128) return ListDirectory(path);
                var change = DirectoryChange.FindFirstChangeNotification(path, false, 3);
                try
                {
                    var listing = ListDirectory(path);
                    if (change.Unchanged)
                    {
                        listing.Change = change;
                        directories[path] = listing;
                        change = null;
                    }
                    return listing;
                }
                finally { if (change != null) change.Dispose(); }
            }
            private void ForgetDirectory(string path)
            {
                Listing existing;
                if (!directories.TryGetValue(path, out existing)) return;
                directories.Remove(path);
                existing.Change.Dispose();
            }
            public void Dispose()
            {
                foreach (var listing in directories.Values) listing.Change.Dispose();
                directories.Clear();
                entries.Clear();
            }
            internal void Published(string file)
            {
                ForgetDirectory(Path.GetDirectoryName(file));
                entries.Remove(file);
            }
            private sealed class Entry
            {
                internal long Length;
                internal DateTime Written, Created;
                internal BundlePackageIdentity Identity;
            }

            private readonly System.Collections.Generic.Dictionary<string, Entry> entries =
                new System.Collections.Generic.Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

            // The publication gate owns this instance while local candidates are checked.
            internal BundlePackageIdentity Read(string path, string relative)
            {
                var file = new FileInfo(path);
                long length = file.Length;
                var written = file.LastWriteTimeUtc;
                var created = file.CreationTimeUtc;
                Entry entry;
                if (entries.TryGetValue(path, out entry) && entry.Length == length &&
                    entry.Written == written && entry.Created == created) return entry.Identity;
                var identity = BundlePackageIdentity.Read(path, relative);
                if (identity == null) entries.Remove(path);
                else entries[path] = new Entry { Length = length, Written = written, Created = created, Identity = identity };
                return identity;
            }
        }

        internal static bool CloudVersion(BundleRemoteFile file, out string key, out string version)
        {
            key=null; version=null;
            var runtime=LibraryCatalog.RuntimeForBundle(file.Path);
            if(runtime!=null) { key=runtime.Id;version=runtime.Version;return true; }
            if(file.Path.StartsWith("/_libraries/",StringComparison.OrdinalIgnoreCase) && IsCatalogArchive(file.Path))
            {
                var identity=BundlePackageIdentity.Read(null,file.Path);
                if(identity!=null) { key=identity.Key;version=identity.Version;return true; }
            }
            if(file.Group!="Программы") return false;
            string name=Path.GetFileName(file.Path);
            string id=SoftwareCatalog.PackageId(name);
            string pattern = id=="notepad" ? @"^npp\.(\d+(?:\.\d+){1,3})\.Installer\.x64\.exe$" :
                id=="rudesktop" ? @"^rudesktop-(\d+(?:\.\d+){1,3})-x64\.msi$" :
                id=="7zip" ? @"^7z(\d{2})(\d{2})-x64\.exe$" : null;
            if(pattern==null) return false;
            var match=System.Text.RegularExpressions.Regex.Match(name,pattern,System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if(!match.Success) return false;
            key="software|"+id+"|x64";version=match.Groups[1].Value+(id=="7zip"?"."+match.Groups[2].Value:"");
            return true;
        }

        private static bool IsCatalogArchive(string path)
        {
            return path.LastIndexOf('/')=="/_libraries".Length && BundlePackageIdentity.IsDynamicLibraryArchive(path);
        }

        internal static bool HasVersionSibling(string root, BundleRemoteFile file, bool newer, CancellationToken token)
        {
            var runtime = LibraryCatalog.RuntimeForBundle(file.Path);
            string key, version;
            if ((runtime==null && file.Group!="Программы") || !CloudVersion(file,out key,out version)) return false;
            string folder = Path.GetDirectoryName(BundleFolders.PackageDestination(root, file.Path));
            if (!Directory.Exists(folder)) return false;
            string prefix = file.Path.Substring(0, file.Path.LastIndexOf('/') + 1);
            foreach (string candidate in Directory.EnumerateFiles(folder,"*"+Path.GetExtension(file.Path)))
            {
                token.ThrowIfCancellationRequested();
                string candidateKey,candidateVersion;
                var sibling = new BundleRemoteFile {Path=prefix+Path.GetFileName(candidate)};
                if (!CloudVersion(sibling,out candidateKey,out candidateVersion) || candidateKey!=key) continue;
                int comparison=LibraryVersions.Compare(candidateVersion,version);
                if (newer ? comparison<=0 : comparison>=0) continue;
                try
                {
                    ToolsDeployment.SafePath(candidate);
                    if (runtime != null)
                    {
                        var actual=LibraryDiscovery.Describe(candidate,sibling.Path);
                        if(actual!=null && actual.Id==runtime.Id && actual.Version==candidateVersion) return true;
                    }
                    else
                    {
                        var product=SoftwareCatalog.Describe(SoftwareCatalog.PackageId(candidate),candidate,"Комплект");
                        if(product.Architecture=="x64" && SoftwareCatalog.Compare(product.Version,candidateVersion)==0) return true;
                    }
                }
                catch(Exception error)
                {
                    if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is System.ComponentModel.Win32Exception)) throw;
                    ApplicationJournal.Event("Скачать комплект","bundle.sibling.inspect",null,Path.GetFileName(candidate)+" | "+error.GetType().Name);
                }
            }
            return false;
        }

        internal static bool VerifiedSoftwareAt(string file, BundleRemoteFile remote)
        {
            if(remote.Group!="Программы" || String.IsNullOrEmpty(remote.Sha256)) return false;
            string id=SoftwareCatalog.PackageId(remote.Path);
            if(id==null) return false;
            try
            {
                var old=SoftwareCatalog.Describe(id,file,"Комплект");
                SoftwareTrust.Verify(old,false);
                return true;
            }
            catch(Exception error)
            {
                if(!(error is InvalidDataException || error is IOException || error is UnauthorizedAccessException ||
                    error is System.Security.Cryptography.CryptographicException || error is System.ComponentModel.Win32Exception)) throw;
                return false;
            }
        }

        internal static void RetirePrevious(BundleRemoteFile file, string destination, Action<string> log)
        {
            if (String.IsNullOrEmpty(file.Sha256)) return;
            var runtime = LibraryCatalog.RuntimeForBundle(file.Path);
            bool regular = file.Group == "Программы" && SoftwareCatalog.PackageId(file.Path) != null;
            if (runtime == null && !regular) return;
            try
            {
                ToolsDeployment.SafePath(destination);
                using (var guard = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!String.Equals(LibraryCancellation.Hash(guard,null), file.Sha256, StringComparison.OrdinalIgnoreCase)) return;
                    if (runtime != null)
                    {
                        var package = LibraryDiscovery.Describe(destination, file.Path);
                        if (package == null || package.Id != runtime.Id || package.Version != runtime.Version)
                            throw new InvalidDataException("Содержимое установщика не соответствует имени.");
                        if (!InstallerRetention.PublishDotNet(package, destination, false, log))
                            log("Новый файл сохранён. Очистка прежнего установщика отложена.");
                    }
                    else
                    {
                        var product = SoftwareCatalog.Describe(SoftwareCatalog.PackageId(file.Path), destination, "Комплект");
                        SoftwarePackageStorage.CleanupPrevious(product, Path.GetDirectoryName(destination), log);
                    }
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidDataException)) throw;
                log("Новый файл сохранён. Очистка прежней версии: " + error.Message);
            }
        }

        internal static void ValidateAgainstLocal(string root,string staged,BundleRemoteFile file,CancellationToken token, IdentityCache identities=null)
        {
            if(file.Group=="Утилиты")return;
            var incoming=BundlePackageIdentity.Read(staged,file.Path);if(incoming==null)return;
            foreach(string local in PackageFiles(root,token,identities))
            {
                token.ThrowIfCancellationRequested();if(!IsPackageEntry(local))continue;
                string relative="/"+local.Substring(Path.GetFullPath(root).TrimEnd('\\','/').Length).TrimStart('\\','/').Replace('\\','/');
                BundlePackageIdentity existing;
                try { existing=identities == null ? BundlePackageIdentity.Read(local,relative) : identities.Read(local,relative); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                if(existing!=null&&existing.Key==incoming.Key&&LibraryVersions.SameChannel(existing.Version,incoming.Version)&&LibraryVersions.Compare(existing.Version,incoming.Version)>0)
                    throw new IOException("В комплекте уже есть более новая версия продукта; понижение заблокировано: "+relative);
            }
        }
        internal static System.Collections.Generic.List<BundleOldFile> OldFiles(string root,System.Collections.Generic.IEnumerable<BundleRemoteFile> source,CancellationToken token)
        {
            var current=source.ToList();var known=new System.Collections.Generic.Dictionary<string,System.Collections.Generic.List<BundlePackageIdentity>>();
            foreach(var file in current.Where(f=>f.Group!="Утилиты"))
            {
                token.ThrowIfCancellationRequested();string path=BundleFolders.PackageDestination(root,file.Path);
                if(!File.Exists(path)||YandexBundleSource.Hash(path,token)!=file.Sha256)continue;
                var identity=BundlePackageIdentity.Read(path,file.Path);if(identity==null)continue;
                System.Collections.Generic.List<BundlePackageIdentity> list;if(!known.TryGetValue(identity.Key,out list))known[identity.Key]=list=new System.Collections.Generic.List<BundlePackageIdentity>();list.Add(identity);
            }
            var result=new System.Collections.Generic.List<BundleOldFile>();
            var currentPaths = new System.Collections.Generic.HashSet<string>(current.Select(f => BundleFolders.DownloadPath(f.Path)), StringComparer.OrdinalIgnoreCase);
            foreach(string path in PackageFiles(root,token))
            {
                    string relative="/"+path.Substring(Path.GetFullPath(root).TrimEnd('\\','/').Length).TrimStart('\\','/').Replace('\\','/');
                    if(currentPaths.Contains(relative)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)continue;
                    string ext=Path.GetExtension(path);if(!ext.Equals(".exe",StringComparison.OrdinalIgnoreCase)&&!ext.Equals(".msi",StringComparison.OrdinalIgnoreCase))continue;
                    string hash=YandexBundleSource.Hash(path,token);var remote=new BundleRemoteFile {Path=relative,Sha256=hash};
                    if(!new BundleReceipts(root).CanReplace(remote,hash))continue;
                    var identity=BundlePackageIdentity.Read(path,relative);System.Collections.Generic.List<BundlePackageIdentity> replacements;
                    if(identity!=null&&known.TryGetValue(identity.Key,out replacements)&&replacements.Any(p=>LibraryVersions.SameChannel(identity.Version,p.Version)&&LibraryVersions.Compare(p.Version,identity.Version)>0))result.Add(new BundleOldFile {Path=relative,Hash=hash});
            }
            return result;
        }
        internal static void RemoveOld(string root,BundleOldFile old)
        {
            string path=YandexBundleSource.LocalPath(root,old.Path);
            using(var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            {
                using(var hash=System.Security.Cryptography.SHA256.Create())if(!String.Equals(BitConverter.ToString(hash.ComputeHash(held)).Replace("-",""),old.Hash,StringComparison.OrdinalIgnoreCase))throw new IOException("Старая копия изменилась; сохранена: "+old.Path);
                File.Delete(path);
            }
        }
        // Enumerate without following junctions, symlinks or unknown directories.
        internal static string[] Parts(string root)
        {
            string stage=YandexBundleSource.LocalPath(root,"/.bars-download/placeholder");stage=Path.GetDirectoryName(stage);
            if(!Directory.Exists(stage))return new string[0];
            var result=new System.Collections.Generic.List<string>();
            var ownedName = new System.Text.RegularExpressions.Regex(@"^(?:[0-9a-f]{24}\.part|[0-9a-f]{16}\.bad)$");
            result.AddRange(Directory.GetFiles(stage).Where(file => ownedName.IsMatch(Path.GetFileName(file)) &&
                (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0));
            foreach(string dir in Directory.GetDirectories(stage))
            {
                string name=Path.GetFileName(dir);
                if(name.Length!=64||name.Any(c=>!Uri.IsHexDigit(c))||(File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)continue;
                var pending=new System.Collections.Generic.Stack<string>();pending.Push(dir);
                while(pending.Count>0)
                {
                    string current=pending.Pop();
                    foreach(string child in Directory.GetDirectories(current))if((File.GetAttributes(child)&FileAttributes.ReparsePoint)==0)pending.Push(child);
                    foreach(string file in Directory.GetFiles(current))if((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0&&(file.EndsWith(".part",StringComparison.OrdinalIgnoreCase)||System.Text.RegularExpressions.Regex.IsMatch(file,@"\.part\.invalid-[0-9a-f]{32}$")))result.Add(file);
                }
            }
            return result.ToArray();
        }
        internal static long CleanParts(string root)
        {
            long bytes=0;foreach(string path in Parts(root)){string relative="/"+path.Substring(Path.GetFullPath(root).TrimEnd('\\','/').Length).TrimStart('\\','/').Replace('\\','/');string safe=YandexBundleSource.LocalPath(root,relative);bytes+=new FileInfo(safe).Length;File.Delete(safe);}return bytes;
        }
    }
}
