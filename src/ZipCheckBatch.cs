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
        private static readonly ReaderScheduler Readers = new ReaderScheduler();

        internal static int WorkerLimit(int logicalProcessors)
        {
            if (logicalProcessors >= 32) return 32;
            if (logicalProcessors >= 24) return 24;
            if (logicalProcessors >= 16) return 16;
            return Math.Min(12, logicalProcessors);
        }

        // Callers opt in for independent plain files. Results always retain their original indices.
        internal static TResult[] Run<T, TResult>(T[] items, Func<T, bool> isZip, Func<T, CancellationToken, TResult> check,
            CancellationToken token, int workers = 0, int fileWorkers = 1)
        {
            if (workers == 0) workers = DefaultWorkers;
            if (workers < 1 || workers > DefaultWorkers) throw new ArgumentOutOfRangeException("workers");
            var results = new TResult[items.Length];
            var zip = new List<int>();
            var plain = new List<int>();
            for (int i = 0; i < items.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (isZip(items[i])) zip.Add(i);
                else if (fileWorkers > 1) plain.Add(i);
                else results[i] = check(items[i], token);
            }

            RunGroup(plain, Math.Min(workers, Math.Min(2, fileWorkers)), (i, ct) => results[i] = check(items[i], ct), token);
            RunGroup(zip, workers, (i, ct) => results[i] = check(items[i], ct), token);
            token.ThrowIfCancellationRequested();
            return results;
        }

        private static void RunGroup(List<int> indices, int workers, Action<int, CancellationToken> read, CancellationToken token)
        {
            int count = Math.Min(workers, indices.Count);
            if (count > 0)
            {
                int next = -1;
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    var jobs = new Task[count];
                    for (int i = 0; i < jobs.Length; i++)
                        jobs[i] = ReadQueued(() => Interlocked.Increment(ref next), indices.Count,
                            (ordinal, cancel) => read(indices[ordinal], cancel), stop);
                    Task.WhenAll(jobs).GetAwaiter().GetResult();
                }
            }
            token.ThrowIfCancellationRequested();
        }

        private static async Task ReadQueued(Func<int> take, int entries, Action<int, CancellationToken> read, CancellationTokenSource stop)
        {
            CancellationToken token = stop.Token;
            try
            {
                int ordinal;
                while ((ordinal = take()) < entries)
                {
                    int entry = ordinal;
                    await Task.Factory.StartNew(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        read(entry, token);
                    }, token, TaskCreationOptions.DenyChildAttach | TaskCreationOptions.HideScheduler, Readers).ConfigureAwait(false);
                }
            }
            catch
            {
                token.ThrowIfCancellationRequested();
                stop.Cancel();
                throw;
            }
        }

        // Queue one archive at a time per lane so different modules can share the readers.
        // Idle readers retire instead of occupying threads for the lifetime of the program.
        private sealed class ReaderScheduler : TaskScheduler
        {
            private readonly LinkedList<Task> pending = new LinkedList<Task>();
            private int readers, busy;

            public override int MaximumConcurrencyLevel { get { return DefaultWorkers; } }

            protected override void QueueTask(Task task)
            {
                lock (pending)
                {
                    var node = pending.AddLast(task);
                    if (readers < DefaultWorkers && pending.Count > readers - busy)
                    {
                        var reader = new Thread(Consume)
                        {
                            IsBackground = true, Name = "Bars ZIP reader", Priority = ThreadPriority.BelowNormal
                        };
                        try { reader.Start(); }
                        catch { pending.Remove(node); throw; }
                        readers++;
                    }
                    Monitor.Pulse(pending);
                }
            }

            protected override bool TryDequeue(Task task)
            {
                lock (pending) return pending.Remove(task);
            }

            protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) { return false; }

            protected override IEnumerable<Task> GetScheduledTasks()
            {
                lock (pending) return pending.ToArray();
            }

            private void Consume()
            {
                while (true)
                {
                    Task task;
                    lock (pending)
                    {
                        while (pending.Count == 0)
                            if (!Monitor.Wait(pending, 15000) && pending.Count == 0)
                            {
                                readers--;
                                return;
                            }
                        task = pending.First.Value;
                        pending.RemoveFirst();
                        busy++;
                    }
                    try { TryExecuteTask(task); }
                    finally { lock (pending) busy--; }
                }
            }
        }
    }
}
