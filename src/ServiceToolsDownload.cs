using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

namespace ServiceTool
{
    internal sealed class ServiceToolsDownload
    {
        internal const string RemotePath = "/_barsmanager/winac.exe";
        private readonly Func<CancellationToken, BundleRemoteFile> locate;
        private readonly Func<BundleRemoteFile, CancellationToken, Uri> link;
        private readonly Action<string> verify;
        private readonly bool loopbackFixture;

        internal ServiceToolsDownload()
        {
            var source = new YandexBundleSource();
            locate = token => source.Scan(token, "/_barsmanager", path => path.Equals(RemotePath, StringComparison.OrdinalIgnoreCase)).SingleOrDefault();
            link = source.DownloadLink;
            verify = file => { using (ServiceToolsShortcut.OpenVerifiedCashDeskLauncher(file)) { } };
        }

        internal ServiceToolsDownload(Func<CancellationToken, BundleRemoteFile> locate,
            Func<BundleRemoteFile, CancellationToken, Uri> link, Action<string> verify)
        {
            this.locate = locate; this.link = link; this.verify = verify; loopbackFixture = true;
        }

        internal void Restore(string root, Action<TransferProgress> progress, CancellationToken token)
        {
            Report(progress, "Яндекс Диск: получение сведений", 0, 0, false);
            var file = locate(token);
            if (file == null) throw new FileNotFoundException("Файл не найден на Яндекс Диске.");
            if (!String.Equals(file.Path, RemotePath, StringComparison.OrdinalIgnoreCase) || file.Size <= 0 ||
                file.Sha256 == null || file.Sha256.Length != 64 || file.Sha256.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidDataException("Яндекс Диск вернул неверные сведения о файле.");
            string destination = YandexBundleSource.LocalPath(root, RemotePath);
            string expected = File.Exists(destination) ? YandexBundleSource.Hash(destination, token) : null;
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string temporary = Path.Combine(Path.GetDirectoryName(destination), ".winac-download-" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                string identity=String.Join("|",RemotePath,file.Size,file.Sha256);
                SoftwarePartialDownload.Transfer("winac.exe",identity,SoftwarePartialDownload.Cache(Path.GetDirectoryName(destination),identity),
                    temporary,token,p=>Report(progress,p.Stage,Math.Min(p.Bytes,file.Size-1),file.Size,false),
                    null,(attempt,offset,etag,read)=>
                    {
                        Uri uri=link(file,attempt);
                        ValidateUri(uri);
                        return SoftwarePartialDownload.Http(uri,attempt,offset,etag,read,null,ValidateUri);
                    },file.Size,file.Size,true);
                token.ThrowIfCancellationRequested();
                Report(progress, "Проверка файла", file.Size - 1, file.Size, false);
                if (!String.Equals(YandexBundleSource.Hash(temporary, token), file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Контрольная сумма скачанного файла не совпала.");
                verify(temporary);
                token.ThrowIfCancellationRequested();
                destination = YandexBundleSource.LocalPath(root, RemotePath);
                lock (BundlePublication.Gate) BundlePublication.Publish(temporary, destination, expected, token, null);
                Report(progress, "Файл скачан и проверен", file.Size, file.Size, true);
            }
            catch (WebException) { token.ThrowIfCancellationRequested(); throw; }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException error) { System.Diagnostics.Trace.WriteLine("Временный файл загрузки сохранён: " + error.Message); }
                catch (UnauthorizedAccessException error) { System.Diagnostics.Trace.WriteLine("Временный файл загрузки сохранён: " + error.Message); }
            }
        }

        private void ValidateUri(Uri uri)
        {
            if(uri.Scheme!=Uri.UriSchemeHttps&&!(loopbackFixture&&uri.IsLoopback))
                throw new InvalidDataException("Неверная ссылка скачивания.");
        }

        private static void Report(Action<TransferProgress> progress, string stage, long bytes, long total, bool complete)
        {
            if (progress != null) progress(new TransferProgress { Stage = stage, File = "winac.exe", Bytes = bytes, Total = total,
                Overall = total > 0 ? bytes / (double)total : -1, Complete = complete, Active = !complete });
        }
    }
}
