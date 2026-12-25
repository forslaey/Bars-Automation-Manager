using System;
using System.IO;
using System.Net;
using System.Threading;

namespace ServiceTool
{
    internal sealed class BundleArchiveException : IOException
    { internal BundleArchiveException(string message,Exception inner=null):base(message,inner){} }
    internal sealed class BundleTransientException : IOException
    { internal BundleTransientException(string message,Exception inner):base(message,inner){} }
    internal sealed class BundleTransfer
    {
        readonly Func<BundleRemoteFile,CancellationToken,Uri> linkProvider;
        readonly bool testLoopback;
        internal BundleTransfer(YandexBundleSource source){linkProvider=source.DownloadLink;}
        internal BundleTransfer(Func<BundleRemoteFile,CancellationToken,Uri> provider){linkProvider=provider;testLoopback=true;}
        // Parts are owned by this manager and tied to the remote content hash.
        internal static string PartPath(string root,BundleRemoteFile file)
        {
            string identity = file.Sha256 ?? file.TransferId;
            string relative = LegacyPartName(file);
            if (Path.GetFullPath(root).Length + relative.Length <= 230)
                return YandexBundleSource.LocalPath(root, relative);
            BundleFolders.PackageDestination(root, file.Path);
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                byte[] key = System.Text.Encoding.UTF8.GetBytes(identity + "\n" + file.Path);
                string compact = BitConverter.ToString(hash.ComputeHash(key), 0, 12).Replace("-", "").ToLowerInvariant();
                return YandexBundleSource.LocalPath(root, "/.bars-download/" + compact + ".part");
            }
        }
        private static string LegacyPartName(BundleRemoteFile file)
        {
            return "/.bars-download/" + (file.Sha256 ?? file.TransferId) + "/" + file.Path.TrimStart('/') + ".part";
        }

        private static void MigratePartial(string root, BundleRemoteFile file, string destination)
        {
            string relative = LegacyPartName(file);
            int length = Path.GetFullPath(root).Length + relative.Length;
            if (length <= 230 || length >= 260 || File.Exists(destination)) return;
            string previous = YandexBundleSource.LocalPath(root, relative);
            if (File.Exists(previous)) File.Move(previous, destination);
        }

        private void ValidateDownloadUri(Uri uri)
        {
            if(uri.Scheme!=Uri.UriSchemeHttps&&!(testLoopback&&uri.IsLoopback))
                throw new IOException("Требуется HTTPS.");
        }

        private static void Quarantine(string root, string part)
        {
            string name = Guid.NewGuid().ToString("N").Substring(0, 16) + ".bad";
            string target = YandexBundleSource.LocalPath(root, "/.bars-download/" + name);
            File.Move(part, target);
        }

        internal void Download(BundleRemoteFile file,string root,string originalHash,Action<long> progress,CancellationToken token)
        { Download(file,root,originalHash,progress,token,null,null); }
        internal void Download(BundleRemoteFile file,string root,string originalHash,Action<long> progress,CancellationToken token,Action<long> received,Action<string> stage,Action<string> verify = null,BundleMaintenance.IdentityCache identities = null,string cacheRoot=null)
        {
            for(int attempt=0;;attempt++)
            {
                token.ThrowIfCancellationRequested();
                try { DownloadOnce(file,root,originalHash,progress,token,received,stage,verify,identities,cacheRoot);return; }
                catch(BundleTransientException)
                {
                    if(attempt>=3)throw;
                    if(stage!=null)stage("Ожидание повтора");
                    WaitRetry((1<<attempt)*1000,token,stage,"Соединение прервано");
                }
                catch(WebException ex)
                {
                    token.ThrowIfCancellationRequested();
                    var response=ex.Response as HttpWebResponse;
                    int code=response==null?0:(int)response.StatusCode;
                    bool transient=code==429||code==408||code>=500||ex.Status==WebExceptionStatus.Timeout||ex.Status==WebExceptionStatus.ConnectFailure||ex.Status==WebExceptionStatus.ConnectionClosed||ex.Status==WebExceptionStatus.ReceiveFailure||ex.Status==WebExceptionStatus.NameResolutionFailure;
                    int delay=(int)Math.Pow(2,attempt)*1000;
                    int retryAfter;
                    if(response!=null&&Int32.TryParse(response.Headers["Retry-After"],out retryAfter))delay=Math.Max(delay,Math.Min(60,Math.Max(0,retryAfter))*1000);
                    if(response!=null)response.Dispose();
                    if(!transient||attempt>=3)throw;
                    if(stage!=null)stage("Ожидание повтора");
                    WaitRetry(delay,token,stage,code==0?"Источник не отвечает":"HTTP "+code);
                }
            }
        }
        internal static bool IsLocalStorageFailure(Exception error)
        {
            if (error is UnauthorizedAccessException) return true;
            if (!(error is IOException)) return false;
            switch (unchecked((uint)error.HResult))
            {
                case 0x80070003: // Path not found
                case 0x80070005: // Access denied
                case 0x80070020: // Sharing violation
                case 0x80070021: // Lock violation
                case 0x80070027: // Handle disk full
                case 0x80070070: // Disk full
                case 0x800700CE: // Path too long
                    return true;
                default:
                    return false;
            }
        }

        static void WaitRetry(int delay,CancellationToken token,Action<string> stage,string reason)
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<delay){
                int remaining=Math.Max(1,delay-(int)watch.ElapsedMilliseconds);
                if(stage!=null)stage("Повтор через "+((remaining+999)/1000)+" с. "+OperationMessage.FinishSentence(reason));
                if(token.WaitHandle.WaitOne(Math.Min(1000,remaining)))token.ThrowIfCancellationRequested();
            }
        }
        void DownloadOnce(BundleRemoteFile file,string root,string originalHash,Action<long> progress,CancellationToken token,Action<long> received,Action<string> stage,Action<string> verify = null,BundleMaintenance.IdentityCache identities = null,string cacheRoot=null)
        {
            string destination=BundleFolders.PackageDestination(root,file.Path),part=PartPath(root,file);
            Directory.CreateDirectory(Path.GetDirectoryName(part));
            lock (BundlePublication.Gate) MigratePartial(root, file, part);
            if(file.Size==0&&!File.Exists(part))using(var empty=File.Create(part)){}
            if(File.Exists(part)&&(File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new IOException("Временный файл является ссылкой");
            long offset=File.Exists(part)?new FileInfo(part).Length:0;
            if(offset>file.Size){Quarantine(root,part);offset=0;}
            // A complete part goes through the same final validation as a fresh download.
            // If that part is stale, retry once from zero without consuming a network retry.
            bool existingComplete = offset == file.Size && file.Size > 0;
            for (;;)
            {
                progress(offset==file.Size&&file.Size>0?file.Size-1:offset);
                if(offset<file.Size)
                {
                    string identity=String.Join("|",file.Path,file.Sha256??file.TransferId,file.Size);
                    string cache=SoftwarePartialDownload.Cache(cacheRoot??root,identity);
                    long network=0;
                    try
                    {
                        SoftwarePartialDownload.Transfer(Path.GetFileName(file.Path),identity,cache,part,token,
                            value=>
                            {
                                if(stage!=null && (value.NetworkBytes==0||value.Bytes==value.Total))stage(value.Stage);
                                long delta=value.NetworkBytes>=network?value.NetworkBytes-network:value.NetworkBytes;
                                network=value.NetworkBytes;
                                if(received!=null&&delta>0)received(delta);
                                progress(value.Bytes==file.Size&&file.Size>0?file.Size-1:value.Bytes);
                            },stage,
                            (attempt,start,etag,read)=>
                            {
                                Uri uri=linkProvider(file,attempt);
                                ValidateDownloadUri(uri);
                                return SoftwarePartialDownload.Http(uri,attempt,start,etag,read,
                                    request=>{request.Timeout=90000;request.ServicePoint.ConnectionLimit=6;},ValidateDownloadUri);
                            },file.Size,file.Size,file.Sha256!=null,part);
                    }
                    catch(DownloadReadException ex){throw new BundleTransientException(ex.Message,ex);}
                }
                token.ThrowIfCancellationRequested();
                if(new FileInfo(part).Length!=file.Size)throw new BundleTransientException("Передача оборвалась до получения полного файла: "+file.Path,null);
                if(stage!=null)stage(file.Sha256==null?"Проверка архива":"Проверка SHA-256");
                if(file.Sha256!=null&&!String.Equals(YandexBundleSource.Hash(part,token),file.Sha256,StringComparison.OrdinalIgnoreCase))
                {
                    Quarantine(root,part);
                    if (existingComplete)
                    {
                        existingComplete = false;
                        offset = 0;
                        token.ThrowIfCancellationRequested();
                        continue;
                    }
                    if(file.Group=="Утилиты"&&ToolArchives.Supports(file.Path))throw new BundleArchiveException("SHA-256 архива не совпадает.");
                    throw new BundleTransientException("SHA-256 не совпадает; повреждённая копия сохранена в карантине",null);
                }
                break;
            }
            if(file.Group=="Утилиты"&&ToolArchives.Supports(file.Path))
            {
                try { ToolArchives.ValidateDownload(part,file.Path,token); }
                catch(InvalidDataException ex){throw new BundleArchiveException("Скачанный архив не удалось прочитать.",ex);}
            }
            if (file.Group == "Библиотеки" && BundlePackageIdentity.IsDynamicLibraryArchive(file.Path))
            {
                try { BundlePackageIdentity.ValidateLibraryArchive(part, file.Path); }
                catch (InvalidDataException error)
                {
                    File.Delete(part);
                    throw new BundleArchiveException(error.Message, error);
                }
            }

            if (verify != null) verify(part);

            // Recheck the destination immediately before publishing; never replace
            // a locally edited file or an unexpected newly created file.
            destination=BundleFolders.PackageDestination(root,file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            lock(BundlePublication.Gate)
            {
                var runtime = LibraryCatalog.RuntimeForBundle(file.Path);
                if (runtime != null)
                {
                    var candidate = LibraryDiscovery.Describe(part, file.Path);
                    if (String.IsNullOrEmpty(file.Sha256) || candidate == null || candidate.Id != runtime.Id || candidate.Version != runtime.Version)
                        throw new InvalidDataException("Версия или тип установщика .NET не подтверждены.");
                    if (BundleMaintenance.HasVersionSibling(root,file,true,token)) throw new IOException("В комплекте уже есть более новая версия .NET.");
                }
                else BundleMaintenance.ValidateAgainstLocal(root,part,file,token,identities);
                bool opaqueSoft=BundleRemoteFile.IsSoftContent(file.Path) && SoftwareCatalog.PackageId(file.Path)==null;
                if(originalHash!=null&&!BundleRemoteFile.IsBarsPackage(file.Path)&&!opaqueSoft&&!(file.Group=="Утилиты"&&ToolArchives.Supports(file.Path))&&
                    !(file.Group=="Запускатель"&&BundlePackageIdentity.Read(destination,file.Path)==null))
                    BundlePackageIdentity.ValidateUpgrade(destination,part,file.Path);
                if(stage!=null)stage("Публикация");
                using (PerformanceTrace.Begin("bundle.publish"))
                    BundlePublication.Publish(part,destination,originalHash,token,null,BundleRemoteFile.IsBarsPackage(file.Path) ? root : null);
                if (identities != null) identities.Published(destination);
                BundleMaintenance.RetirePrevious(file,destination,message => {
                    ApplicationJournal.Event("Скачать комплект","bundle.retention",message,file.Path);
                    if (stage != null) stage(message);
                });
            }
            progress(file.Size);
        }
    }
}
