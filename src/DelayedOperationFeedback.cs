using System;
using System.Windows.Forms;

namespace ServiceTool
{
    // Commands still own their busy state immediately. Publish waiting UI only
    // if the operation is still pending when this one-shot UI timer fires.
    internal sealed class DelayedOperationFeedback : IDisposable
    {
        private readonly Timer timer = new Timer { Interval = 750 };

        internal DelayedOperationFeedback(Action show)
        {
            timer.Tick += delegate
            {
                timer.Stop();
                show();
            };
            timer.Start();
        }

        public void Dispose() { timer.Dispose(); }
    }
}
