using System;
using System.Diagnostics;
using System.Media;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal enum NotificationSound { None, Completed, Attention, Error }

    internal static class NotificationSounds
    {
        private static readonly object gate = new object();
        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static NotificationSound queued, last;
        private static long lastAt = -1000;
        private static bool playing;
        private static int enabled;

        internal static void Enable() { Volatile.Write(ref enabled, 1); }

        internal static void Request(NotificationSound sound)
        {
            if (Volatile.Read(ref enabled) == 0) return;
            lock (gate)
            {
                if (sound == last && clock.ElapsedMilliseconds - lastAt < 700) return;
                if ((int)sound > (int)queued) queued = sound;
                if (playing) return;
                playing = true;
            }
            Task.Run((Action)PlayQueue);
        }

        private static void PlayQueue()
        {
            while (true)
            {
                NotificationSound sound;
                lock (gate)
                {
                    sound = queued;
                    queued = NotificationSound.None;
                    if (sound == NotificationSound.None)
                    {
                        playing = false;
                        return;
                    }
                    last = sound;
                    lastAt = clock.ElapsedMilliseconds;
                }

                try
                {
                    using (var wave = typeof(NotificationSounds).Assembly.GetManifestResourceStream("BARS.Sound." + sound + ".wav"))
                    if (wave != null)
                    using (var player = new SoundPlayer(wave))
                        player.PlaySync();
                }
                catch (Exception error) { Debug.WriteLine(error); }
            }
        }
    }
}

