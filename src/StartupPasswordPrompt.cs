using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ServiceTool
{
    internal static class StartupPasswordPrompt
    {
        internal static DialogResult Show(Form prompt, EventWaitHandle activation)
        {
            prompt.ShowInTaskbar = true;
            using (var poll = new Timer { Interval = 100 })
            using (var release = new Timer { Interval = 600 })
            {
                Form raised = null;
                bool previouslyTopmost = false;
                Action restore = delegate
                {
                    release.Stop();
                    if (raised != null && !raised.IsDisposed) raised.TopMost = previouslyTopmost;
                    raised = null;
                };
                Action raise = delegate
                {
                    if (prompt.IsDisposed || !prompt.Visible) return;
                    Form window = prompt;
                    while (!window.Enabled)
                    {
                        var popup = window.OwnedForms.LastOrDefault(form => form.Visible && !form.IsDisposed);
                        if (popup == null) break;
                        window = popup;
                    }
                    if (raised != window)
                    {
                        restore();
                        raised = window;
                        previouslyTopmost = window.TopMost;
                    }
                    if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                    window.TopMost = true;
                    window.BringToFront();
                    window.Activate();
                    release.Stop();
                    release.Start();
                };
                EventHandler shown = delegate { raise(); };
                prompt.Shown += shown;
                release.Tick += delegate { restore(); };
                poll.Tick += delegate { if (activation.WaitOne(0)) raise(); };
                poll.Start();
                try { return prompt.ShowDialog(); }
                finally { prompt.Shown -= shown; restore(); }
            }
        }
    }
}
