using System;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace ServiceTool
{
    internal static class BarsAndroidPackages
    {
        internal static bool IsApk(string name)
        {
            return !String.IsNullOrEmpty(name) && String.Equals(Path.GetExtension(name), ".apk", StringComparison.OrdinalIgnoreCase);
        }

        internal static string Relative(string remotePath)
        {
            string prefix = BarsPackagePaths.AndroidBranch + "/";
            if (!remotePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !BarsPackagePaths.Include(remotePath) || !IsApk(remotePath))
                throw new InvalidDataException("APK вне каталога Android.");
            return remotePath.Substring(prefix.Length);
        }

        internal static void Validate(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var apk = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                if (apk.GetEntry("AndroidManifest.xml") == null)
                    throw new InvalidDataException("В APK отсутствует AndroidManifest.xml.");
            }
        }

        internal static void Copy(string source, string destinationRoot, string relative, CancellationToken token, Action<long> report)
        {
            string target = YandexBundleSource.LocalPath(destinationRoot, "/" + relative);
            token.ThrowIfCancellationRequested();
            if (String.Equals(Path.GetFullPath(source), target, StringComparison.OrdinalIgnoreCase))
                return;
            ToolsDeployment.SafePath(source);
            if (File.Exists(target))
            {
                if (new FileInfo(source).Length == new FileInfo(target).Length &&
                    String.Equals(YandexBundleSource.Hash(source, token), YandexBundleSource.Hash(target, token), StringComparison.OrdinalIgnoreCase))
                    return;
                throw new IOException("Файл уже существует и отличается: " + target);
            }
            string directory = Path.GetDirectoryName(target);
            Directory.CreateDirectory(directory);
            string part = Path.Combine(directory, ".bars-apk-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[128 * 1024];
                    long written = 0;
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count);
                        written += count;
                        if (report != null) report(written);
                    }
                    output.Flush(true);
                }
                Validate(part);
                target = YandexBundleSource.LocalPath(destinationRoot, "/" + relative);
                BundlePublication.Publish(part, target, null, token, null);
            }
            finally { if (File.Exists(part)) File.Delete(part); }
        }
    }
}
