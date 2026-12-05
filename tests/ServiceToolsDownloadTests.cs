using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal static class ServiceToolsDownloadTests
    {
        private sealed class Server : IDisposable
        {
            private readonly HttpListener listener = new HttpListener();
            private readonly Task worker;
            internal readonly Uri Link;
            internal Server(byte[] bytes)
            {
                var port = new TcpListener(IPAddress.Loopback, 0); port.Start(); int number = ((IPEndPoint)port.LocalEndpoint).Port; port.Stop();
                Link = new Uri("http://127.0.0.1:" + number + "/winac.exe"); listener.Prefixes.Add("http://127.0.0.1:" + number + "/"); listener.Start();
                worker = Task.Run(() => {
                    try { var context = listener.GetContext(); context.Response.ContentLength64 = bytes.Length;
                        using (var output = context.Response.OutputStream) output.Write(bytes, 0, bytes.Length); }
                    catch (HttpListenerException) { } catch (IOException) { } catch (ObjectDisposedException) { }
                });
            }
            public void Dispose() { listener.Stop(); listener.Close(); if (!worker.Wait(3000)) throw new TimeoutException("Fixture server did not stop"); }
        }

        private static string Hash(byte[] bytes) { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        private static int Main(string[] args)
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "service-tools-download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                if (args.Length == 1 && args[0] == "--yandex-readonly")
                {
                    new ServiceToolsDownload().Restore(root, null, CancellationToken.None);
                    Check(File.Exists(Path.Combine(root, "_barsmanager", "winac.exe")), "Live Yandex file restored only to isolated fixture root");
                    Console.WriteLine("PASS: live Yandex metadata, SHA-256, pinned publisher and mirrored local path; EXE not executed");
                    return 0;
                }
                byte[] body = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
                var metadata = new BundleRemoteFile { Path = ServiceToolsDownload.RemotePath, Size = body.Length, Sha256 = Hash(body) };
                string target = Path.Combine(root, "_barsmanager", "winac.exe");
                for (int replacement = 0; replacement < 2; replacement++)
                using (var server = new Server(body))
                {
                    if (replacement != 0) File.WriteAllText(target, "corrupt original");
                    var progress = new List<TransferProgress>();
                    bool verified = false;
                    var download = new ServiceToolsDownload(token => metadata, (file, token) => server.Link,
                        file => { verified = File.ReadAllBytes(file).SequenceEqual(body); Check(verified, "Exact candidate verified before publishing"); });
                    download.Restore(root, progress.Add, CancellationToken.None);
                    Check(File.ReadAllBytes(target).SequenceEqual(body), "Missing/corrupt target restored in _barsmanager");
                    Check(verified && progress.Last().Complete && progress.Last().Bytes == body.Length, "Completion after verification and publication");
                    Check(progress.Take(progress.Count - 1).All(p => !p.Complete && p.Overall < 1), "No premature 100 percent");
                }
                File.WriteAllText(target, "keep old");
                string expected = File.ReadAllText(target);
                bool missingRemote = false;
                try { new ServiceToolsDownload(token => null, (file, token) => { throw new Exception("must not request link"); }, file => { }).Restore(root, null, CancellationToken.None); }
                catch (FileNotFoundException) { missingRemote = true; }
                Check(missingRemote && File.ReadAllText(target) == expected, "Missing remote file preserves local copy");
                using (var server = new Server(body.Select(b => (byte)(b ^ 1)).ToArray()))
                {
                    bool rejected = false;
                    try { new ServiceToolsDownload(token => metadata, (file, token) => server.Link, file => { }).Restore(root, null, CancellationToken.None); }
                    catch (InvalidDataException) { rejected = true; }
                    Check(rejected && File.ReadAllText(target) == expected, "Wrong SHA-256 preserves original");
                }
                using (var server = new Server(body))
                {
                    bool rejected = false;
                    try { new ServiceToolsDownload(token => metadata, (file, token) => server.Link, file => { throw new InvalidDataException("wrong publisher fixture"); }).Restore(root, null, CancellationToken.None); }
                    catch (InvalidDataException) { rejected = true; }
                    Check(rejected && File.ReadAllText(target) == expected, "Rejected candidate preserves original");
                }
                using (var server = new Server(body))
                using (var cancel = new CancellationTokenSource())
                {
                    bool cancelled = false;
                    try { new ServiceToolsDownload(token => metadata, (file, token) => server.Link, file => { }).Restore(root,
                        p => { if (p.Bytes > 0) cancel.Cancel(); }, cancel.Token); }
                    catch (OperationCanceledException) { cancelled = true; }
                    Check(cancelled && File.ReadAllText(target) == expected, "Cancellation preserves original");
                }
                using (var server = new Server(body))
                {
                    bool rejected = false;
                    try { new ServiceToolsDownload(token => metadata, (file, token) => server.Link,
                        file => File.WriteAllText(target, "changed during transfer")).Restore(root, null, CancellationToken.None); }
                    catch (IOException) { rejected = true; }
                    Check(rejected && File.ReadAllText(target) == "changed during transfer", "Concurrent local edits are retained");
                }
                Check(Directory.GetFiles(Path.GetDirectoryName(target), ".winac-download-*").Length == 0, "Owned temporary files cleaned");
                Console.WriteLine("PASS: matching paths, missing/corrupt recovery, progress, SHA-256, verification, cancellation, concurrent change and cleanup");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
