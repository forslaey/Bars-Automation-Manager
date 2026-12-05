using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace ServiceTool
{
    internal static class GoogleBundleOnlineTests
    {
        [STAThread]
        static int Main()
        {
            try
            {
                var source = new BundleCloudSource();
                var token = CancellationToken.None;
                var files = source.Scan(BundleCloud.Google, token, Console.WriteLine);
                var wallpaper = files.Where(f => f.Group == "Обои" && f.Size > 0).OrderBy(f => f.Size).First();
                var directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "google-text");
                var sample = files.Where(f => f.Path.StartsWith("/_soft/", StringComparison.OrdinalIgnoreCase)
                    && SoftwareCatalog.PackageId(Path.GetFileName(f.Path)) != null && f.Size > 0
                    && !String.IsNullOrEmpty(f.Sha256)).OrderBy(f => f.Size).FirstOrDefault();
                Directory.CreateDirectory(directory);
                foreach (var file in new[] { wallpaper, sample }.Where(f => f != null))
                {
                    source.Transfer(BundleCloud.Google).Download(file, directory, null, ignored => {}, token);
                    if (!BundlePublication.Matches(directory, file, token))
                        throw new Exception("Google sample SHA-256 mismatch: " + file.Path);
                    Console.WriteLine("Verified from Google: " + file.Path + " (" + file.Size + " bytes)");
                }
                if (sample == null) Console.WriteLine("SKIP: mirror currently contains no verifiable vendor installer.");
                Console.WriteLine("PASS: Google recursive listing, " + files.Count + " files. Samples verified after transfer. No installer executed.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
