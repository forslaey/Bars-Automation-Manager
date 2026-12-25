using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Windows.Forms;
namespace ServiceTool
{
    internal static class RepositoryStatusTests
    {
        sealed class Window : BarsPackagesForm
        {
            internal Window(bool services, string path) : base(services, path) { }
        }
        static void Check(bool ok) { if (!ok) throw new Exception("Repository status regression"); }
        static void Pump(string stage, Func<bool> done)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do { Application.DoEvents(); Thread.Sleep(10); } while (!done() && clock.ElapsedMilliseconds < 30000);
            if (!done()) throw new TimeoutException(stage);
        }
        [STAThread] static int Main()
        {
            try
            {
                const string normal = "Другая ошибка";
                foreach (int code in new[] {401,403,404,407,408,429,500,502,503,504})
                {
                    var value = BarsReleaseCatalog.Failure(WebExceptionStatus.ProtocolError, code, normal);
                    Check(value == (code == 401 || code == 403 ? BarsReleaseCatalog.Denied :
                        code == 408 || code == 502 || code == 503 || code == 504 ? BarsReleaseCatalog.Offline : normal));
                }
                foreach (var status in new[] { WebExceptionStatus.Timeout, WebExceptionStatus.NameResolutionFailure,
                    WebExceptionStatus.ConnectFailure, WebExceptionStatus.ReceiveFailure, WebExceptionStatus.ConnectionClosed })
                    Check(BarsReleaseCatalog.Failure(status,0,normal) == BarsReleaseCatalog.Offline);
                foreach (var status in new[] { WebExceptionStatus.RequestCanceled, WebExceptionStatus.TrustFailure, WebExceptionStatus.SecureChannelFailure })
                    Check(BarsReleaseCatalog.Failure(status,0,normal) == normal);
                Application.EnableVisualStyles();
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                EventHandler start = null;
                start = delegate {
                    Application.Idle -= start;
                    try { VerifyForms(normal); }
                    finally { Application.ExitThread(); }
                };
                Application.Idle += start;
                Application.Run();
                Console.WriteLine("PASS repository status, 18 classifications and 4 UI cases");
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }

        static void VerifyForms(string normal)
        {
                var t = typeof(BarsPackagesForm);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                foreach (bool services in new[] {false,true})
                foreach (bool dark in new[] {false,true})
                {
                    string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "repo-fixture", "_soft", "_Bars", services ? "Services" : "Soft");
                    Directory.CreateDirectory(dir);
                    using (var form = new Window(services,dir))
                    {
                        Console.WriteLine("services="+services+" dark="+dark);
                        bool shown = false;
                        form.Shown += delegate { shown = true; };
                        form.SetTheme(dark,false);
                        form.Show();
                        var view = (DownloadProgressView)t.GetField("progress",flags).GetValue(form);
                        Pump("local scan",()=>shown && t.GetField("operation",flags).GetValue(form)==null && view.Snapshot.Complete);
                        Action<CancellationToken> work = token => { throw BarsReleaseCatalog.RequestError(new WebException("timeout", WebExceptionStatus.Timeout), normal); };
                        var task = (Task)t.GetMethod("Run", flags).Invoke(form,new object[]{"Проверяем официальный репозиторий Барс…", false, work, 0,false,null});
                        Pump("network",()=>task.IsCompleted);
                        task.GetAwaiter().GetResult();
                        Console.WriteLine("Status "+view.Snapshot.Failed+" "+view.Snapshot.Stage);
                        Check(view.Snapshot.Failed);
                        Check(view.Snapshot.Stage == BarsReleaseCatalog.Offline);
                        Check(view.Snapshot.Stage.Contains("Обратись к Паше или Артёму Пелевину."));
                        form.Refresh();
                        using(var b=new Bitmap(form.Width,form.Height)){
                            form.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));
                            b.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"repo-"+(services?"services":"apps")+(dark?"-dark":"-light")+".png"));
                        }
                    }
                }

        }
    }
}
