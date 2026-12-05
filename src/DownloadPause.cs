using System;
using System.Collections.Generic;
using System.Threading;

namespace ServiceTool
{
    internal sealed class DownloadPause : IDisposable
    {
        private static readonly Dictionary<CancellationToken,DownloadPause> Sessions =
            new Dictionary<CancellationToken,DownloadPause>();
        private readonly CancellationToken token;
        private readonly DownloadProgressView view;
        private readonly ManualResetEvent resumed = new ManualResetEvent(true);
        private readonly object gate = new object();
        private CancellationTokenSource active;
        private bool paused;

        internal DownloadPause(DownloadProgressView view,CancellationToken token)
        {
            this.view=view;
            this.token=token;
            lock(Sessions)Sessions.Add(token,this);
            view.BindPause(Toggle);
        }

        private void Toggle()
        {
            bool nowPaused;
            lock(gate)
            {
                paused=!paused;
                if(paused)
                {
                    resumed.Reset();
                    if(active!=null)active.Cancel();
                }
                else resumed.Set();
                nowPaused=paused;
            }
            view.SetPaused(nowPaused);
        }

        internal static void Run(CancellationToken token,Action<CancellationToken> transfer)
        {
            DownloadPause session;
            lock(Sessions)Sessions.TryGetValue(token,out session);
            if(session==null)transfer(token);else session.Transfer(transfer);
        }

        private void Transfer(Action<CancellationToken> transfer)
        {
            while(true)
            {
                if(WaitHandle.WaitAny(new[]{resumed,token.WaitHandle})==1)token.ThrowIfCancellationRequested();
                using(var attempt=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    lock(gate)
                    {
                        if(paused)continue;
                        active=attempt;
                    }
                    try { transfer(attempt.Token);return; }
                    catch(OperationCanceledException)
                    {
                        token.ThrowIfCancellationRequested();
                        if(!attempt.IsCancellationRequested)throw;
                    }
                    finally { lock(gate)active=null; }
                }
            }
        }

        public void Dispose()
        {
            lock(Sessions)Sessions.Remove(token);
            resumed.Dispose();
            if(view.IsDisposed)return;
            if(view.InvokeRequired)
            {
                try{view.BeginInvoke((System.Windows.Forms.MethodInvoker)(()=>{if(!view.IsDisposed)view.BindPause(null);}));}
                catch(InvalidOperationException){}
            }
            else view.BindPause(null);
        }
    }
}
