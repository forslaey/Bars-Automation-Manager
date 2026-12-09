using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal static class ZipCheckBatch
    {
        internal static readonly int DefaultWorkers = WorkerLimit(Environment.ProcessorCount);
        private static readonly SemaphoreSlim ZipSlots = new SemaphoreSlim(DefaultWorkers, DefaultWorkers);

        internal static int WorkerLimit(int logicalProcessors)
        {
            if (logicalProcessors >= 32) return 32;
            if (logicalProcessors >= 24) return 24;
            if (logicalProcessors >= 16) return 16;
            return Math.Min(12, logicalProcessors);
        }

        // Only independent ZIP reads run in parallel. Each result keeps its original index.
        internal static TResult[] Run<T, TResult>(T[] items, Func<T, bool> isZip, Func<T, CancellationToken, TResult> check,
            CancellationToken token, int workers = 0)
        {
            if (workers == 0) workers = DefaultWorkers;
            if (workers < 1 || workers > DefaultWorkers) throw new ArgumentOutOfRangeException("workers");
            var results = new TResult[items.Length];
            var zip = new List<int>();
            for (int i = 0; i < items.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (isZip(items[i])) zip.Add(i);
                else results[i] = check(items[i], token);
            }

            Action<int, CancellationToken> readZip = (index, cancel) =>
            {
                ZipSlots.Wait(cancel);
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    results[index] = check(items[index], cancel);
                }
                finally { ZipSlots.Release(); }
            };
            int count = Math.Min(workers, zip.Count);
            if (count < 2)
            {
                foreach (int index in zip) readZip(index, token);
            }
            else
            {
                int next = -1;
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    // The coordinator already runs on the pool. Independent ZIP readers should
                    // start without waiting for that pool to add another worker.
                    var jobs = Enumerable.Range(0, count).Select(_ => Task.Factory.StartNew(() =>
                    {
                        try
                        {
                            int ordinal;
                            while ((ordinal = Interlocked.Increment(ref next)) < zip.Count)
                                readZip(zip[ordinal], stop.Token);
                        }
                        catch
                        {
                            if (stop.IsCancellationRequested) throw new OperationCanceledException(stop.Token);
                            stop.Cancel();
                            throw;
                        }
                    }, stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
                    Task.WhenAll(jobs).GetAwaiter().GetResult();
                }
            }
            token.ThrowIfCancellationRequested();
            return results;
        }
    }
}
