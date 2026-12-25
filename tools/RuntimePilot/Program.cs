// Standalone benchmark. No UI, setup, network calls or writes to the selected kit.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using ServiceTool;

internal static class RuntimePilot
{
    // Same 128 KiB streaming workload on both runtimes.
    private static string Digest(string path, CancellationToken token)
    {
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
        {
            var buffer = new byte[128 * 1024];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                sha.TransformBlock(buffer, 0, count, buffer, 0);
            }
            token.ThrowIfCancellationRequested();
            sha.TransformFinalBlock(buffer, 0, 0);
            return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
        }
    }

    private static void CheckBatch()
    {
        int[] input = Enumerable.Range(0, 500).ToArray();
        int[] result = ZipCheckBatch.Run(input, i => i % 2 == 0, (i, ct) => i, CancellationToken.None, fileWorkers: 2);
        if (!input.SequenceEqual(result)) throw new InvalidDataException("Order changed");
        using (var cancel = new CancellationTokenSource())
        {
            try
            {
                ZipCheckBatch.Run(input, i => true, (i, ct) => { cancel.Cancel(); return i; }, cancel.Token);
                throw new InvalidOperationException("Cancellation lost");
            }
            catch (OperationCanceledException) { if (!cancel.IsCancellationRequested) throw; }
        }
    }

    private static int Main(string[] args)
    {
        if (args.Length != 1 || !Directory.Exists(args[0])) return 2;
        CheckBatch();
        var paths = Directory.GetFiles(args[0], "*", SearchOption.AllDirectories)
            .Where(p => !p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => new FileInfo(p).Length).ThenBy(p => p, StringComparer.Ordinal).ToArray();
        if (paths.Length == 0) return 3;
        var clock = Stopwatch.StartNew();
        var results = ZipCheckBatch.Run(paths, p => false, Digest, CancellationToken.None, fileWorkers: 2);
        clock.Stop();
        using (var sha = SHA256.Create())
            Console.WriteLine("{0} {1} {2} {3}", Environment.Version, results.Length, clock.ElapsedMilliseconds,
                Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", results)))));
        return 0;
    }
}
