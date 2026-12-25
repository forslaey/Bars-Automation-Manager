using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ServiceTool
{
    internal static class ServiceSoftwareSource
    {
        internal const string Branch = "/_soft/_Soft";
        internal const string Label = "Яндекс Диск";

        internal static SoftwarePackage[] Scan(Action<string> log, Func<bool> cancelled)
        {
            return WithCancellation(cancelled, token =>
                Packages(new YandexBundleSource().Scan(token, Branch, BarsPackagePaths.Include), log));
        }

        internal static SoftwarePackage[] Packages(IEnumerable<BundleRemoteFile> files, Action<string> log)
        {
            var result = new List<SoftwarePackage>();
            foreach (var file in files)
            {
                string name = Path.GetFileName(file.Path);
                var app = SoftwareCatalog.FindServicePackage(name);
                var profile = app==null ? null : app.FindInstaller(name);
                bool universal = app != null && app.IsVersionedArchive(name);
                if (universal)
                {
                    if (String.IsNullOrEmpty(file.Sha256) || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                    {
                        log(name + ": на Яндекс Диске отсутствует SHA-256 архива.");
                        continue;
                    }
                    var known = (app.Installers ?? new SoftwareInstallerProfile[0]).FirstOrDefault(candidate =>
                        candidate.PayloadName != null && String.Equals(candidate.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase));
                    if (app.Id == Win10Tweaker.Id && known == null)
                    {
                        log(name + ": контрольная сумма отличается от принятой версии.");
                        continue;
                    }
                    result.Add(new SoftwarePackage { Id=app.Id, Version=known==null ? "0.0" : known.Version,
                        Architecture=app.Id==Win10Tweaker.Id ? "x86" : "x64", File=name,
                        Sha256=file.Sha256, Source=Label, YandexFile=file });
                    continue;
                }
                if (profile == null || !String.Equals(profile.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    if (new[] { ".exe", ".7z" }.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
                        log(name + ": для этого файла в каталоге Яндекс Диска нет проверенного профиля установки.");
                    continue;
                }
                result.Add(new SoftwarePackage { Id = app.Id, Version = profile.Version, Architecture = "x64",
                    File = name, Sha256 = profile.Sha256, Source = Label, YandexFile = file });
            }
            return result.GroupBy(package=>package.Id).Select(group =>
            {
                var app = SoftwareCatalog.Find(group.Key);
                return group.OrderByDescending(package => {
                    var namedVersion=app.ArchiveVersion(package.File);
                    return LibraryVersions.Number(package.Version!="0.0" || namedVersion==null ? package.Version : namedVersion.ToString());
                })
                    .ThenByDescending(package => String.Equals(package.File,app.ArchiveName,StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(package => Path.GetExtension(package.File).Equals(".7z",StringComparison.OrdinalIgnoreCase)).First();
            }).ToArray();
        }

        internal static SoftwarePackage Download(SoftwarePackage remote, string folder, Action<string> log,
            Func<bool> cancelled, Action<TransferProgress> report, CancellationToken parent=default(CancellationToken))
        {
            var app = SoftwareCatalog.Find(remote.Id);
            var file = remote.YandexFile;
            string name = file == null ? null : Path.GetFileName(file.Path);
            if (file == null || SoftwareCatalog.FindServicePackage(name) != app ||
                !String.Equals(remote.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Пакет Яндекс Диска больше не соответствует выбранному архиву.");
            string destination = YandexBundleSource.LocalPath(folder, "/" + name);
            string previous = File.Exists(destination) ? SoftwareCatalog.Hash(destination) : null;
            if (String.Equals(previous, remote.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                var existing = SoftwareCatalog.Describe(app.Id, destination, "Локальный _Soft");
                SoftwareTrust.Verify(existing, false);
                InstallerRetention.CleanupServiceSoftware(existing,folder,log);
                return existing;
            }
            Directory.CreateDirectory(folder);
            string stage = Path.Combine(folder, ".bars-soft-" + Guid.NewGuid().ToString("N"));
            return WithCancellation(cancelled, token =>
            {
                try
                {
                    new BundleTransfer(new YandexBundleSource()).Download(remote.YandexFile, stage, null,
                        bytes => report(new TransferProgress { Stage = "Скачиваем с Яндекс Диска", File = name,
                            Total = remote.YandexFile.Size, Bytes = bytes }), token,null,null,cacheRoot:folder);
                    string staged = BundleFolders.PackageDestination(stage, remote.YandexFile.Path);
                    var package = SoftwareCatalog.Describe(app.Id, staged, Label);
                    SoftwareTrust.Verify(package, false);
                    if (!String.Equals(package.Sha256, remote.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Скачанный архив отличается от записи на Яндекс Диске.");
                    lock (BundlePublication.Gate)
                    {
                        foreach(string local in Directory.EnumerateFiles(folder))
                        {
                            if(SoftwareCatalog.FindServicePackage(Path.GetFileName(local))!=app) continue;
                            ToolsDeployment.SafePath(local);
                            var old=SoftwareCatalog.Describe(app.Id,local,"Локальный комплект");
                            if(old.Architecture==package.Architecture && SoftwareCatalog.Compare(old.Version,package.Version)>0)
                                throw new IOException("В комплекте уже есть более новая версия "+app.Name+".");
                        }
                        BundlePublication.Publish(staged, destination, previous, token, null);
                        package.File = destination;
                        InstallerRetention.CleanupServiceSoftware(package,folder,log);
                    }
                    log("Установщик сохранён: " + destination);
                    return package;
                }
                finally
                {
                    try { if (Directory.Exists(stage)) { ToolsDeployment.SafePath(stage); Directory.Delete(stage, true); } }
                    catch (IOException error) { log("Временная папка установщика: " + error.Message); }
                    catch (UnauthorizedAccessException error) { log("Временная папка установщика: " + error.Message); }
                }
            },parent);
        }

        private static T WithCancellation<T>(Func<bool> cancelled, Func<CancellationToken, T> action,
            CancellationToken parent=default(CancellationToken))
        {
            if(parent.CanBeCanceled)
            {
                parent.ThrowIfCancellationRequested();
                return action(parent);
            }
            using (var cancellation = new CancellationTokenSource())
            using (var stopped = new ManualResetEvent(false))
            {
                var timer = new Timer(_ => { if (cancelled()) cancellation.Cancel(); }, null, 0, 100);
                var previousCancellation = LibraryCancellation.Current;
                LibraryCancellation.Current = () => cancellation.IsCancellationRequested ||
                    previousCancellation != null && previousCancellation();
                try
                {
                    if (cancelled()) cancellation.Cancel();
                    cancellation.Token.ThrowIfCancellationRequested();
                    return action(cancellation.Token);
                }
                finally
                {
                    LibraryCancellation.Current = previousCancellation;
                    if (timer.Dispose(stopped)) stopped.WaitOne();
                }
            }
        }
    }
}
