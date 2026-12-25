using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal static class ArchiveMetadataPerformanceTests
    {
        internal static int Main()
        {
            try
            {
                ZipCrc();
                ZipBatch();
                NativeWorkflows();
                Metadata();
                Console.WriteLine("PASS: ZIP CRC, encoding, duplicate entries and cancellation; metadata order, three workers, cancellation and failure.");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        private static void NativeWorkflows()
        {
            bool native = Assembly.GetExecutingAssembly().GetManifestResourceInfo("BARS.ZipCrc") != null && Environment.Is64BitProcess;
            Require(RustZipPayload.Available == native && RustLogWriter.Available == native &&
                RustArchiveProjection.MetadataAvailable == native && RustArchiveProjection.IconsAvailable == native,
                "The archive library exports do not match the test build.");
            string temporary = Path.GetTempPath();
            string root = Path.Combine(temporary, "bars-native-workflows-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string path = Path.Combine(root, "workflow.zip");
                var payload = Enumerable.Range(0, 250000).Select(i => (byte)(i % 251)).ToArray();
                using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
                using (var entry = zip.CreateEntry("данные.txt", CompressionLevel.Optimal).Open())
                    entry.Write(payload, 0, payload.Length);
                using (var inspected = new ZipInspectionBatch())
                {
                    string hash;
                    string[] entries;
                    Require(inspected.Inspect(path, CancellationToken.None, out hash) == ToolArchives.ReadState.Ready &&
                        hash == YandexBundleSource.Hash(path, CancellationToken.None), "Pinned ZIP status or SHA-256 differs.");
                    Require(inspected.TryGet(path, out entries) && entries.SequenceEqual(new[]{"данные.txt"}), "Verified entries were not reused.");
                    Expect<IOException>(() => { using (File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) { } });
                    string copy = Path.Combine(root, "other.zip");
                    File.Copy(path, copy);
                    Require(!inspected.TryGet(copy, out entries), "A different file reused the original result.");
                }

                using (var source = File.OpenRead(path))
                using (var zip = new ZipArchive(source, ZipArchiveMode.Read))
                using (var output = new MemoryStream())
                {
                    var records = ZipIntegrity.ReadChecksums(source, zip.Entries.Count, CancellationToken.None);
                    var entry = zip.Entries[0];
                    var buffer = new byte[65536];
                    bool accelerated = RustZipPayload.TryInflate(source, entry, records[0], output, buffer, CancellationToken.None, null);
                    Require(accelerated == native, "Expected DEFLATE route was not used.");
                    if (native) Require(output.ToArray().SequenceEqual(payload), "Native DEFLATE payload differs.");
                    using (var cancel = new CancellationTokenSource())
                    {
                        output.SetLength(0);
                        Expect<OperationCanceledException>(() => ZipIntegrity.CopyEntry(source, entry, records[0], output, buffer, cancel.Token, count => cancel.Cancel()));
                        Require(output.Length > 0 && output.Length < payload.Length, "DEFLATE did not stop during the entry.");
                    }
                }
                string extracted = PackageZipExtraction.Extract(path);
                Require(File.ReadAllBytes(Path.Combine(extracted, "данные.txt")).SequenceEqual(payload), "Extracted ZIP content differs.");
                using (var file = File.Open(path, FileMode.Truncate)) { }
                using (var newBatch = new ZipInspectionBatch())
                {
                    string hash;
                    string[] entries;
                    Require(newBatch.Inspect(path, CancellationToken.None, out hash) == ToolArchives.ReadState.Damaged &&
                        !newBatch.TryGet(path, out entries), "A changed ZIP kept the old result.");
                }

                string executable = Path.Combine(root, "fixture.exe");
                File.WriteAllText(executable, "no executable payload");
                string logs = Directory.CreateDirectory(Path.Combine(root, "Logs")).FullName;
                string log = Path.Combine(logs, "журнал.log");
                File.WriteAllBytes(log, payload);
                var adjusted = new DateTime(2024, 10, 9, 15, 20, 34);
                File.SetLastWriteTime(log, adjusted);
                string logArchive = Path.Combine(root, "logs.zip");
                ServiceLogArchive.Create(executable, "fixture", logArchive, CancellationToken.None);
                using (var archive = new ZipArchive(File.OpenRead(logArchive), ZipArchiveMode.Read))
                {
                    var entry = archive.Entries.Single();
                    Require(entry.FullName == "журнал.log" && entry.LastWriteTime.DateTime == adjusted, "Log name or timestamp changed.");
                    using (var stream = entry.Open())
                    using (var data = new MemoryStream())
                    {
                        stream.CopyTo(data);
                        Require(data.ToArray().SequenceEqual(payload), "Log ZIP payload differs.");
                    }
                }
                byte[] original = File.ReadAllBytes(logArchive);
                using (var blocked = File.Open(logArchive, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Expect<IOException>(() => ServiceLogArchive.Create(executable, "fixture", logArchive, CancellationToken.None));
                    Require(original.SequenceEqual(File.ReadAllBytes(logArchive)) && !Directory.GetFiles(root, ".bars-logs-*.tmp").Any(),
                        "A failed log publication replaced the original file or left a staged archive.");
                }
            }
            finally
            {
                if (!Path.GetFullPath(root).StartsWith(Path.GetFullPath(temporary), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unexpected temporary fixture path.");
                Directory.Delete(root, true);
            }

            var package = new LibraryPackage { Id = "fixture", Kind = LibraryKind.DotNet, Version = "8.0.0",
                Architecture = "x64", RuntimeFamily = "Microsoft.NETCore.App" };
            string full = Json("8.0").Insert(1, "\"unrelated\":\"" + new string('x', 100000) + "\",\"eol-date\":null,");
            byte[] metadata = Encoding.UTF8.GetBytes(full);
            string compact = RustArchiveProjection.MetadataText(metadata, metadata.Length);
            Require(native ? compact.Length < full.Length : compact == full, "Unexpected metadata route.");
            var before = DotNetUpdates.Parse(full, new[]{package}).Single();
            var after = DotNetUpdates.Parse(compact, new[]{package}).Single();
            Require(before.Version == after.Version && before.Url == after.Url && before.Hash == after.Hash &&
                before.FileName == after.FileName && before.SupportInfo == after.SupportInfo, "Metadata projection changed an output field.");
            string bad = full.Substring(0, full.Length - 1);
            byte[] malformed = Encoding.UTF8.GetBytes(bad);
            Require(RustArchiveProjection.MetadataText(malformed, malformed.Length) == bad, "Malformed metadata was hidden by projection.");
            Console.WriteLine("PASS: verified ZIP lease, byte-exact DEFLATE, active cancellation, log timestamps and failed publication, metadata projection.");
        }

        private static void ZipBatch()
        {
            string root = Path.Combine(Path.GetTempPath(), "bars-zip-batch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var limits = new Dictionary<int, int> { {1,1}, {8,8}, {11,11}, {12,12}, {15,12}, {16,16},
                    {18,16}, {23,16}, {24,24}, {31,24}, {32,32}, {64,32} };
                foreach (var limit in limits)
                    Require(ZipCheckBatch.WorkerLimit(limit.Key) == limit.Value, "Wrong ZIP limit for " + limit.Key + " logical processors.");
                int workers = ZipCheckBatch.DefaultWorkers;
                Require(workers == ZipCheckBatch.WorkerLimit(Environment.ProcessorCount), "The shared ZIP limit differs from the automatic limit.");
                var paths = Enumerable.Range(0, workers + 4).Select(i => Path.Combine(root, i + ".zip")).ToArray();
                foreach (string path in paths)
                    using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
                    using (var entry = zip.CreateEntry(Path.GetFileName(path) + ".txt").Open()) entry.WriteByte(42);
                File.WriteAllText(paths[1], "Broken archive");
                Func<string, CancellationToken, string> scan = (path, token) =>
                {
                    string[] entries;
                    var state = ToolArchives.Inspect(path, token, out entries);
                    return state + "|" + String.Join("|", entries);
                };
                using (var locked = File.Open(paths[4], FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var expected = ZipCheckBatch.Run(paths, ToolArchives.IsZip, scan, CancellationToken.None, 1);
                    Require(expected[1] == "Damaged|" && expected[4] == "Unavailable|", "Fixture statuses differ.");
                    foreach (int parallelism in new[] {2, 3, 6, 8, workers}.Where(value => value <= workers).Distinct())
                        Require(expected.SequenceEqual(ZipCheckBatch.Run(paths, ToolArchives.IsZip, scan, CancellationToken.None, parallelism)),
                            "Parallel ZIP check changed statuses or row order.");
                }
                using (var stop = new CancellationTokenSource(10000))
                using (var ready = new CountdownEvent(workers))
                using (var competingStop = new CancellationTokenSource(10000))
                using (var competingReady = new ManualResetEventSlim())
                {
                    int started = 0, finished = 0, competingStarted = 0;
                    var batch = Task.Run(() => ZipCheckBatch.Run(paths, ToolArchives.IsZip, (path, token) =>
                    {
                        Require(!Thread.CurrentThread.IsThreadPoolThread, "A ZIP reader used the shared thread pool.");
                        Interlocked.Increment(ref started);
                        ready.Signal();
                        try
                        {
                            token.WaitHandle.WaitOne();
                            return scan(path, token);
                        }
                        finally { Interlocked.Increment(ref finished); }
                    }, stop.Token));
                    Require(ready.Wait(5000), "The automatic number of ZIP workers did not enter the fixture.");
                    var competing = Task.Run(() => ZipCheckBatch.Run(paths.Take(1).ToArray(),
                        path => { competingReady.Set(); return true; }, (path, token) =>
                        {
                            Interlocked.Increment(ref competingStarted);
                            return scan(path, token);
                        }, competingStop.Token));
                    Require(competingReady.Wait(5000), "The competing ZIP batch did not start.");
                    competingStop.Cancel();
                    Expect<OperationCanceledException>(() => competing.GetAwaiter().GetResult());
                    Require(competingStarted == 0, "An extra ZIP worker exceeded the shared limit.");
                    stop.Cancel();
                    Expect<OperationCanceledException>(() => batch.GetAwaiter().GetResult());
                    Require(started == workers && finished == workers, "Cancellation started queued ZIPs or returned before active checks stopped.");
                }
                var previousReaders = new HashSet<int>();
                for (int round = 0; round < 2; round++)
                {
                    var current = new HashSet<int>();
                    using (var waiting = new CountdownEvent(workers))
                    using (var release = new ManualResetEventSlim())
                    {
                        var batch = Task.Run(() => ZipCheckBatch.Run(paths.Take(workers).ToArray(), ToolArchives.IsZip, (path, token) =>
                        {
                            lock (current) current.Add(Thread.CurrentThread.ManagedThreadId);
                            waiting.Signal();
                            if (!release.Wait(8000)) throw new TimeoutException("ZIP reader reuse fixture did not release its workers.");
                            return Path.GetFileName(path);
                        }, CancellationToken.None));
                        bool arrived = waiting.Wait(5000);
                        release.Set();
                        Require(arrived, "The scheduler did not provide all available readers.");
                        Require(batch.GetAwaiter().GetResult().SequenceEqual(paths.Take(workers).Select(Path.GetFileName)),
                            "The shared readers changed item order.");
                    }
                    if (round == 1) Require(current.SetEquals(previousReaders), "A second module recreated the ZIP readers instead of reusing them.");
                    previousReaders = current;
                }
                Require(ZipCheckBatch.Run(paths, ToolArchives.IsZip, scan, CancellationToken.None)[4].StartsWith("Ready|"),
                    "ZIP batch did not release its slots after cancellation.");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void ZipCrc()
        {
            bool embedded = Assembly.GetExecutingAssembly().GetManifestResourceInfo("BARS.ZipCrc") != null;
            var native = RustZipCrc.Update;
            Require((native != null) == (embedded && Environment.Is64BitProcess), "Unexpected ZIP CRC implementation.");
            var payload = new byte[131221];
            new Random(2323).NextBytes(payload);
            if (native != null)
            {
                uint checkedCrc = 0;
                for (int position = 0; position < payload.Length; position += 65536)
                {
                    var chunk = payload.Skip(position).Take(65536).ToArray();
                    checkedCrc = native(checkedCrc, chunk, (uint)chunk.Length);
                }
                using (var stream = new MemoryStream(payload))
                    Require(checkedCrc == ZipIntegrity.ReadCrc(stream, payload.Length), "Rust and managed CRC disagree.");
            }

            var encoding = Encoding.GetEncoding(866);
            using (var stream = new MemoryStream())
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true, encoding))
                {
                    using (var entry = zip.CreateEntry("данные.txt").Open()) entry.Write(payload, 0, payload.Length);
                    using (var entry = zip.CreateEntry("данные.txt").Open()) entry.WriteByte(42);
                    using (var entry = zip.CreateEntry("папка/").Open()) { }
                }
                stream.Position = 0;
                var names = PackageZipExtraction.Validate(stream, CancellationToken.None, encoding);
                Require(names.SequenceEqual(new[]{"данные.txt", "данные.txt", "папка/"}), "ZIP names or order changed.");
                using (var stop = new CancellationTokenSource())
                {
                    stop.Cancel();
                    stream.Position = 0;
                    Expect<OperationCanceledException>(() => PackageZipExtraction.Validate(stream, stop.Token, encoding));
                }
            }
            Console.WriteLine(native == null ? "ZIP: managed fallback active." : "ZIP: native Rust CRC active.");
        }

        private static void Metadata()
        {
            var packages = Enumerable.Range(6, 5).SelectMany(major => new[] { "x86", "x64" }.Select(arch =>
                new LibraryPackage { Id = major + "-" + arch, Kind = LibraryKind.DotNet, Version = major + ".0.0",
                    Architecture = arch, RuntimeFamily = "Microsoft.NETCore.App" })).ToArray();
            var visits = new List<string>();
            int calls = 0;
            using (var ready = new CountdownEvent(3))
            using (var stop = new CancellationTokenSource(10000))
            {
                var results = DotNetUpdates.CheckChannels(packages, stop.Token, () => calls++, (url, slot, token) =>
                {
                    string channel = new Uri(url).Segments[3].TrimEnd('/');
                    int visit;
                    lock (visits) { visits.Add(channel); visit = visits.Count; }
                    if (visit <= 3) { ready.Signal(); ready.Wait(token); }
                    return Json(channel);
                });
                Require(results.Select(row => row.Local.Id).SequenceEqual(packages.Select(package => package.Id)), "Metadata order changed.");
                Require(calls == 5 && visits.Distinct().Count() == 5, "Metadata was requested more than once per branch.");
            }

            using (var ready = new CountdownEvent(3))
            using (var stop = new CancellationTokenSource(10000))
            {
                int requests = 0;
                Expect<WebException>(() => DotNetUpdates.CheckChannels(packages, stop.Token, null, (url, slot, token) =>
                {
                    Interlocked.Increment(ref requests);
                    ready.Signal();
                    ready.Wait(token);
                    if (slot == 0) throw new WebException("Fixture unavailable.");
                    token.WaitHandle.WaitOne();
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("The failing wave left requests alive.");
                }));
                Require(requests == 3 && !stop.IsCancellationRequested, "Failure launched queued metadata or cancelled the caller.");
            }

            using (var stop = new CancellationTokenSource(10000))
            {
                Expect<OperationCanceledException>(() => DotNetUpdates.CheckChannels(packages, stop.Token, null, (url, slot, token) =>
                {
                    stop.Cancel();
                    token.ThrowIfCancellationRequested();
                    return "";
                }));
            }
        }

        private static string Json(string channel)
        {
            string version = channel + ".42";
            var files = new[] { "x86", "x64" }.Select(arch =>
            {
                string name = "dotnet-runtime-" + version + "-win-" + arch + ".exe";
                return "{\"rid\":\"win-" + arch + "\",\"name\":\"" + name + "\",\"url\":\"https://builds.dotnet.microsoft.com/"
                    + name + "\",\"hash\":\"" + new string('a', 128) + "\"}";
            });
            return "{\"channel-version\":\"" + channel + "\",\"releases\":[{\"runtime\":{\"version\":\"" + version
                + "\",\"files\":[" + String.Join(",", files) + "]}}]}";
        }

        private static void Expect<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
