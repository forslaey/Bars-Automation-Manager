using System;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal static class WindowsOperationQueue
    {
        internal enum Resource { Installers, BarsPrograms, Services, Settings, WindowsFeatures, Wallpaper, Tools, RemoteAccess }

        private sealed class Slot
        {
            internal readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
            internal string Owner;
        }

        private static readonly Slot[] Slots = Array.ConvertAll(
            (Resource[])Enum.GetValues(typeof(Resource)), ignored => new Slot());

        internal static string WaitingMessage { get { return WaitingFor(Resource.Installers); } }

        internal static string WaitingFor(Resource resource)
        {
            string owner = Volatile.Read(ref Slots[(int)resource].Owner);
            if (owner != null) return "Ожидаем завершения операции «" + owner + "»…";
            switch (resource)
            {
                case Resource.BarsPrograms: return "Ожидаем завершения установки программ Барс…";
                case Resource.Services: return "Ожидаем завершения операции со службами Windows…";
                case Resource.Settings: return "Ожидаем завершения изменения системных настроек…";
                case Resource.Tools: return "Ожидаем завершения изменения комплекта утилит…";
                case Resource.RemoteAccess: return "Ожидаем завершения настройки удалённого доступа…";
                case Resource.Wallpaper: return "Ожидаем завершения обновления обоев для других профилей…";
                case Resource.WindowsFeatures: return "Ожидаем завершения изменения компонентов Windows…";
                default: return "Ожидаем освобождения очереди системных установщиков…";
            }
        }

        internal static bool TryEnter(out IDisposable lease, Resource resource = Resource.Installers)
        {
            Slot slot = Slots[(int)resource];
            lease = slot.Gate.Wait(0) ? new Lease(slot, null) : null;
            return lease != null;
        }

        internal static bool TryEnterForRestart(out IDisposable lease)
        {
            var held = new System.Collections.Generic.List<Lease>();
            foreach (Slot slot in Slots)
            {
                if (!slot.Gate.Wait(0))
                {
                    foreach (Lease item in held) item.Dispose();
                    lease = null;
                    return false;
                }
                held.Add(new Lease(slot, "перезагрузка Windows"));
            }
            lease = new LeaseGroup(held);
            return true;
        }

        internal static async Task<IDisposable> EnterAsync(Action waiting, Func<bool> cancelled = null,
            Resource resource = Resource.Installers, string owner = null)
        {
            CheckCancellation(cancelled);
            Slot slot = Slots[(int)resource];
            if (!slot.Gate.Wait(0))
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string message = WaitingFor(resource);
                waiting();
                while (!await slot.Gate.WaitAsync(100))
                {
                    CheckCancellation(cancelled);
                    string current = WaitingFor(resource);
                    if (current != message) { message = current; waiting(); }
                    if (clock.ElapsedMilliseconds >= 120000)
                        throw new TimeoutException(message + " Новая операция не запущена. Проверь текущую процедуру и повтори.");
                }
            }

            var lease = new Lease(slot, owner);
            if (cancelled != null && cancelled())
            {
                lease.Dispose();
                throw new OperationCanceledException();
            }
            return lease;
        }

        internal static void ReleaseAfter(IDisposable lease, Task completion, string owner = null)
        {
            if (completion == null) lease.Dispose();
            else
            {
                var turn = lease as Lease;
                if (turn != null && owner != null) turn.SetOwner(owner);
                completion.ContinueWith(task =>
                {
                    if (task.IsFaulted) System.Diagnostics.Trace.WriteLine(task.Exception);
                    lease.Dispose();
                }, TaskScheduler.Default);
            }
        }

        private static void CheckCancellation(Func<bool> cancelled)
        {
            if (cancelled != null && cancelled()) throw new OperationCanceledException();
        }

        private sealed class Lease : IDisposable
        {
            private readonly Slot slot;
            private int released;
            internal Lease(Slot slot, string owner) { this.slot = slot; SetOwner(owner); }
            internal void SetOwner(string owner) { Volatile.Write(ref slot.Owner, owner); }
            public void Dispose()
            {
                if (Interlocked.Exchange(ref released, 1) != 0) return;
                SetOwner(null);
                slot.Gate.Release();
            }
        }

        private sealed class LeaseGroup : IDisposable
        {
            private readonly System.Collections.Generic.List<Lease> leases;
            internal LeaseGroup(System.Collections.Generic.List<Lease> leases) { this.leases = leases; }
            public void Dispose()
            {
                foreach (Lease item in leases) item.Dispose();
            }
        }
    }
}
