using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Net;
using System.Reflection;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Collections.Generic;
namespace ServiceTool
{
    internal static class DownloadProgressTests
    {
        static int count;
        static void Check(bool value,string message){count++;if(!value)throw new Exception(message);}
        static IEnumerable<Control> Walk(Control root){foreach(Control c in root.Controls){yield return c;foreach(var child in Walk(c))yield return child;}}
        static void Pump(int ms){var end=DateTime.UtcNow.AddMilliseconds(ms);while(DateTime.UtcNow<end){Application.DoEvents();Thread.Sleep(5);}}

        private static void CheckPauseButton(DownloadProgressView view)
        {
            using (var cancellation = new CancellationTokenSource())
            using (var entered = new ManualResetEventSlim())
            using (var interrupted = new ManualResetEventSlim())
            {
                BrandButton button;
                using (var pause = new DownloadPause(view, cancellation.Token))
                {
                    button = Walk(view).OfType<BrandButton>().Single();
                    Check(button.Visible && button.Text == "Пауза" && button.Top == 0 &&
                        button.Right == view.ClientSize.Width, "Pause appears at the right of the download progress line");
                    int attempts = 0;
                    var worker = Task.Run(() =>
                    {
                        try
                        {
                            DownloadPause.Run(cancellation.Token, attempt =>
                            {
                                if (Interlocked.Increment(ref attempts) != 1) return;
                                entered.Set();
                                if (!attempt.WaitHandle.WaitOne(5000)) throw new TimeoutException("The transfer was not interrupted");
                                interrupted.Set();
                                attempt.ThrowIfCancellationRequested();
                            });
                        }
                        catch (OperationCanceledException) { if (!cancellation.IsCancellationRequested) throw; }
                    });
                    try
                    {
                        Check(entered.Wait(3000), "The first download attempt starts");
                        button.PerformClick();
                        Check(button.Text == "Продолжить" && interrupted.Wait(3000) && Volatile.Read(ref attempts) == 1,
                            "Pause interrupts the active attempt and waits for Continue");
                        button.PerformClick();
                        Check(button.Text == "Пауза" && worker.Wait(3000) && Volatile.Read(ref attempts) == 2,
                            "Continue starts the next attempt");
                    }
                    finally
                    {
                        cancellation.Cancel();
                        if (!worker.Wait(6000)) throw new TimeoutException("The download fixture did not finish");
                    }
                }
                Check(!button.Visible, "Pause hides when the download ends");
            }
        }

        private static void CheckUnknownProgress(bool dark)
        {
            using (var form = new Form())
            using (var view = new DownloadProgressView { Dock = DockStyle.Fill, Palette = ThemePalette.Create(dark) })
            {
                form.BackColor = view.Palette.Canvas;
                form.Controls.Add(view);
                form.Show();
                int y = BarCenter(view);
                using (var idle = new Bitmap(view.Width, view.Height))
                using (var active = new Bitmap(view.Width, view.Height))
                {
                    view.DrawToBitmap(idle, view.ClientRectangle);
                    view.BeginOperation("Установка…", tasks: 0);
                    view.DrawToBitmap(active, view.ClientRectangle);
                    Check(view.Snapshot.Overall < 0 && view.DisplayedFraction == 0 &&
                        idle.GetPixel(view.Width / 2, y) != active.GetPixel(view.Width / 2, y),
                        "A task without a known total shows a sheen and does not invent a percentage");
                }
            }
        }

        private static void CheckAnchoredPause(DownloadProgressView view, bool dark)
        {
            using (var cancellation = new CancellationTokenSource())
            {
                var upper = view.PauseUpperButton;
                var viewport = Walk(view.FindForm()).OfType<FillContentPanel>().FirstOrDefault(panel => panel.Contains(upper));
                if (viewport != null) viewport.ScrollControlIntoView(upper);
                Pump(50);
            using (var pause = new DownloadPause(view, cancellation.Token))
            using (var preview = new Bitmap(view.Width, view.Height))
            {
                var button = view.Controls.OfType<BrandButton>().Single();
                view.DrawToBitmap(preview, view.ClientRectangle);
                var track = dark ? view.Palette.SurfaceAlt : Color.FromArgb(211, 223, 216);
                int trackY = Enumerable.Range(0, preview.Height).First(y => preview.GetPixel(preview.Width * 4 / 5, y).ToArgb() == track.ToArgb());
                int upperBottom = upper.PointToScreen(new Point(0, upper.Height)).Y;
                int pauseTop = button.PointToScreen(Point.Empty).Y;
                int trackTop = view.PointToScreen(new Point(0, trackY)).Y;
                int gapBefore = pauseTop - upperBottom;
                int gapAfter = trackTop - pauseTop - button.Height;
                Check(gapBefore > 0 && gapAfter > 0 && Math.Abs(gapBefore - gapAfter) <= 2,
                    "Pause is centered between Cancel and the progress track: " + gapBefore + "/" + gapAfter);
                Check(button.PointToScreen(new Point(button.Width, 0)).X == upper.PointToScreen(new Point(upper.Width, 0)).X,
                    "Pause is aligned to the right edge of Cancel");
            }
            }
        }

        private static void CheckBundleProgressActions(bool dark, bool tools)
        {
            using (var form = tools ? (BundleDownloadForm)new ToolsDeploymentForm(true) : new BundleDownloadForm(null))
            {
                form.SetTheme(dark, false);
                form.Show();
                Pump(50);
                var buttons = Walk(form).OfType<BrandButton>().ToArray();
                var menu = buttons.Single(button => button.Text == "В меню");
                var close = buttons.Single(button => button.Text == "Закрыть");
                var pause = buttons.Single(button => button.Text == "Пауза");
                var cancel = buttons.Single(button => button.Text == "Отменить");
                var progress = Walk(form).OfType<DownloadProgressView>().Single();
                Rectangle menuBounds = menu.RectangleToScreen(menu.ClientRectangle);
                Rectangle closeBounds = close.RectangleToScreen(close.ClientRectangle);
                Check(!pause.Visible && !cancel.Visible && menu.Right < close.Left &&
                    close.Right == close.Parent.ClientSize.Width, "Idle Tools footer ends with Menu and Close, without download commands");
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var busy = typeof(BundleDownloadForm).GetField("busy", flags);
                var downloading = typeof(BundleDownloadForm).GetField("downloading", flags);
                var update = typeof(BundleDownloadForm).GetMethod("UpdateState", flags);
                try
                {
                    busy.SetValue(form, true);
                    update.Invoke(form, null);
                    Check(!cancel.Visible && !pause.Visible, "Scanning keeps both download actions hidden");
                    downloading.SetValue(form, true);
                    update.Invoke(form, null);
                    Pump(50);
                    int expectedGap;
                    using (var graphics = progress.CreateGraphics())
                        expectedGap = ModuleNavigation.ScaleGap(graphics.DpiY / 96F);
                    Check(pause.Visible && cancel.Visible && pause.Parent == progress && cancel.Parent == progress &&
                        cancel.Left - pause.Right == expectedGap && pause.Top == cancel.Top && cancel.Bottom <= progress.ClientSize.Height,
                        "Download actions share a row inside the progress area: " + pause.Bounds + " / " + cancel.Bounds + " gap " + expectedGap);
                    Check(menuBounds == menu.RectangleToScreen(menu.ClientRectangle) &&
                        closeBounds == close.RectangleToScreen(close.ClientRectangle), "Download does not shift navigation");
                    Rectangle pauseBounds = pause.Bounds;
                    pause.Text = "Продолжить";
                    progress.RefreshPauseLayout();
                    Pump(50);
                    Check(pause.Bounds == pauseBounds && menuBounds == menu.RectangleToScreen(menu.ClientRectangle) &&
                        closeBounds == close.RectangleToScreen(close.ClientRectangle), "Paused transfer keeps all three button positions");
                    using (var shot = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
                        shot.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, (tools ? "tools" : "bundle") + (dark ? "-transfer-dark.png" : "-transfer-light.png")));
                    }
                }
                finally
                {
                    busy.SetValue(form, false);
                    downloading.SetValue(form, false);
                    update.Invoke(form, null);
                }
                Check(!pause.Visible && !cancel.Visible, "Transfer actions disappear after completion");
                Check(menuBounds == menu.RectangleToScreen(menu.ClientRectangle) &&
                    closeBounds == close.RectangleToScreen(close.ClientRectangle), "Finishing keeps navigation in place");
            }
        }

        [STAThread] static int Main(){try{
            Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"previews"));
            foreach (bool dark in new[] { false, true })
            {
                CheckUnknownProgress(dark);
                CheckBundleProgressActions(dark, true);
                CheckBundleProgressActions(dark, false);
            }
            foreach(string mode in new[]{"known","unknown","short","limit","cancel"})Transfer(mode);
            using(var form=new Form())using(var view=new DownloadProgressView{Dock=DockStyle.Fill}){
                form.Controls.Add(view);form.Show();view.Report(new TransferProgress{Stage="Скачивание",File="fixture",Bytes=0,Total=100});Pump(100);
                view.Report(new TransferProgress{Stage="Скачивание",File="fixture",Bytes=80,Total=100});for(int attempt=0;attempt<20&&view.DisplayedFraction==0;attempt++)Pump(25);double first=view.DisplayedFraction;
                Check(first>0&&first<=.8,"Progress starts without overshoot");Pump(400);Check(view.DisplayedFraction>=first&&view.DisplayedFraction<=.8,"Animation converges");
                Check(!SystemInformation.IsMenuAnimationEnabled || view.SheenPhase>0,"The sheen advances when Windows allows motion");
                double before=view.DisplayedFraction, phase=view.SheenPhase;
                view.Report(new TransferProgress{Stage="Пауза",File="fixture",Bytes=80,Total=100,Paused=true});
                Pump(200);
                Check(Math.Abs(before-view.DisplayedFraction)<.001&&phase==view.SheenPhase,"Pause freezes the fill and sheen");
                Check(DownloadProgressView.HasProgressSheen(view.Snapshot),"Paused download keeps its accent");
                var clock = (System.Windows.Forms.Timer)typeof(DownloadProgressView).GetField("animation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(view);
                Check(clock.Interval >= 100, "Paused transfer releases the high frequency animation timer");
                view.Report(new TransferProgress{Stage="Скачивание",File="fixture",Bytes=100,Total=100});
                Pump(200);
                Check(!SystemInformation.IsMenuAnimationEnabled || phase!=view.SheenPhase,"Continue restarts the sheen");
                Check(view.DisplayedFraction<1,"Bytes do not imply verified completion");
                view.Stage("Готово",complete:true);
                Check(!DownloadProgressView.HasProgressSheen(view.Snapshot),"Verified completion stops the animated sheen");
                CheckCompletedFill(view);
                Pump(120);
                double completedPhase = view.SheenPhase;
                Pump(380);Check(view.DisplayedFraction>.999&&view.SheenPhase==completedPhase,"Verified completion stays full and motionless");
                CheckPauseButton(view);
                Console.WriteLine("PASS: Pause stops an active transfer and Continue restarts it.");
                form.Close();
            }
            using(var lifecycle=new DownloadProgressView()){
                lifecycle.BeginOperation("Установка");var old=lifecycle.OperationReporter;old("Устанавливаем");Check(lifecycle.Snapshot.Active,"Explicit operation starts");
                lifecycle.FinishOperation("Готово",success:true);old("Поздний heartbeat");Check(lifecycle.Snapshot.Complete&&!lifecycle.Snapshot.Active,"Late callback cannot restart completed operation");
                lifecycle.BeginOperation("Проверка списка",false);var quiet=lifecycle.OperationReporter;quiet("Читаем список");Check(!lifecycle.Snapshot.Active,"Background scan stays quiet");
                old("Старый процесс");Check(lifecycle.Snapshot.Stage=="Читаем список","Old generation cannot overwrite new operation");
                lifecycle.FinishOperation("Отменено",cancelled:true);quiet("Запоздалый запрос");Check(lifecycle.Snapshot.Cancelled&&!lifecycle.Snapshot.Complete&&!lifecycle.Snapshot.Active,"Cancel stops without 100 percent");
                lifecycle.BeginOperation("Применяем");lifecycle.FinishOperation("Не подтверждено",failed:true);Check(lifecycle.Snapshot.Failed&&!lifecycle.Snapshot.Complete&&!lifecycle.Snapshot.Active,"Failure stops without success");
            }
            using(var queue=new DownloadProgressView()){
                queue.BeginOperation("Очередь",true,3);Check(queue.Snapshot.Overall==0,"Queue starts empty");
                queue.CompleteStep();double one=queue.Snapshot.Overall;Check(Math.Abs(one-1D/3)<.0001,"One of three tasks");
                var reporter=queue.OperationReporter;reporter("Установка без процентов");Check(queue.Snapshot.Overall==one,"Unknown installer progress holds achieved fraction");
                queue.Report(new TransferProgress{Stage="Скачивание",Bytes=50,Total=100});Check(Math.Abs(queue.Snapshot.Overall-.5)<.0001&&DownloadProgressView.HasProgressSheen(queue.Snapshot),"Byte progress and download accent contribute within a task");
                reporter("Проверяем файл");Check(Math.Abs(queue.Snapshot.Overall-.5)<.0001,"Validation does not reset fraction");
                Check(DownloadProgressView.HasProgressSheen(queue.Snapshot),"Validation uses the active progress accent");
                queue.CompleteStep();Check(Math.Abs(queue.Snapshot.Overall-2D/3)<.0001,"Second task commits");
                queue.FinishOperation("Ошибка",failed:true);Check(Math.Abs(queue.Snapshot.Overall-2D/3)<.0001&&!queue.Snapshot.Complete,"Failure preserves partial queue");
                queue.BeginOperation("Файлы",true,3);queue.OperationReporter("BARS_FRACTION|2|4|Обработаны файлы");Check(Math.Abs(queue.Snapshot.Overall-1D/6)<.0001,"Copy reports processed files");
                queue.CompleteStep();queue.CompleteStep();queue.CompleteStep();queue.FinishOperation("Готово",success:true);Check(queue.Snapshot.Complete&&queue.WorkFinished,"All steps verified");
            }
            var failures=new List<string>();
            string[] modules={"Скачать комплект","Прикладные программы","Обновления .NET","Менеджер библиотек","Утилиты и прошивки","Первичные системные настройки"};
            foreach(bool dark in new[]{false,true})foreach(float scale in new[]{1F,1.25F,1.5F,2F})foreach(int module in Enumerable.Range(0,modules.Length)){
              try {
                using(ManagerModuleForm form=module==0?(ManagerModuleForm)new BundleDownloadForm(null):module==1?(ManagerModuleForm)new SoftwareManagerForm(true):module==2?(ManagerModuleForm)new DotNetUpdatesForm(()=>null):module==3?(ManagerModuleForm)new LibraryManagerForm(true):module==4?(ManagerModuleForm)new ToolsDeploymentForm(true):new InitialSystemSettingsForm(true)){
                    form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-20000,-20000);form.SetTheme(dark,false);form.Show();if(scale!=1)form.Scale(new SizeF(scale,scale));Pump(180);
                    var view=Walk(form).OfType<DownloadProgressView>().Single();Check(!view.Snapshot.Active,"Opening a module leaves progress idle module="+module);view.Report(new TransferProgress{Stage="Получаем сведения…",File="Microsoft .NET ASP.NET Core Runtime — длинное название пакета x64.exe",Bytes=42*1048576L,Total=68*1048576L});
                    for(int attempt=0;attempt<25&&view.DisplayedFraction<.25;attempt++)Pump(25);
                    using(var preview=new Bitmap(view.Width,view.Height)){
                        view.DrawToBitmap(preview,view.ClientRectangle);
                        int y=BarCenter(view);
                        var fill=preview.GetPixel(Math.Max(12,(int)(view.Width*view.DisplayedFraction*.4)),y);
                        var track=preview.GetPixel((int)(view.Width*.85),y);
                        Check(fill.B>fill.R+20&&fill.ToArgb()!=track.ToArgb(),"Verification progress uses teal within its bounds");
                        if(scale==1&&module==0)preview.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"previews","sea-wave-download-"+dark+".png"));
                    }
                    Check(view.Parent.ClientRectangle.Contains(view.Bounds),"Progress inside parent module="+module+" scale="+scale);
                    foreach(var journal in Walk(form).OfType<JournalTextBox>().Where(j => j.Visible))Check(journal.Height>=journal.Font.Height,"Journal text viewport remains readable module="+module+" scale="+scale);
                    int requiredHeight = RequiredHeight(view);
                    Check(view.Height>=requiredHeight,"Progress has room for all lines module="+module+" scale="+scale+" height="+view.Height+" required="+requiredHeight);
                    foreach(Control peer in view.Parent.Controls)if(peer!=view&&peer.Visible)Check(!peer.Bounds.IntersectsWith(view.Bounds),"Progress does not overlap siblings module="+module+" scale="+scale+" view="+view.Bounds+" peer="+peer.GetType().Name+" "+peer.Bounds);
                    if(!dark){
                        view.Report(new TransferProgress{Stage="Ожидание загрузки",Active=false});
                        using(var empty=new Bitmap(view.Width,view.Height)){view.DrawToBitmap(empty,view.ClientRectangle);var inside=empty.GetPixel(view.Width/2,Math.Max(view.Font.Height,18)+21);var outside=empty.GetPixel(view.Width/2,0);Check(outside.R-inside.R>=25&&outside.G-inside.G>=20,"Light empty track visibly distinct from canvas");}
                    }
                    if (module == 1) CheckAnchoredPause(view, dark);
                    view.Stage("Готово.",complete:true);
                    if(module==1){
                        typeof(SoftwareManagerForm).GetMethod("Progress",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(form,new object[]{"Операция выполняется…"});
                        Check(view.Snapshot.Complete,"Late installer progress cannot replace confirmed completion");
                    }
                    CheckCompletedFill(view);
                    if(scale==1)using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"previews","progress-"+module+"-"+dark+".png"));}
                    form.MinimumSize=Size.Empty;form.ClientSize=new Size(module==0?650:1000,(int)(560*scale));Pump(160);
                    var back=Walk(form).OfType<BrandButton>().First(b=>b.Text=="В меню"||b.Text=="Назад");var screenBounds=form.RectangleToScreen(form.ClientRectangle);
                    if(!screenBounds.Contains(back.RectangleToScreen(back.ClientRectangle))){
                        var viewport=Walk(form).OfType<FillContentPanel>().FirstOrDefault(p=>p.Contains(back));
                        if(viewport!=null){viewport.ScrollControlIntoView(back);Pump(40);}
                    }
                    Check(screenBounds.Contains(back.RectangleToScreen(back.ClientRectangle)),"Navigation remains reachable on short surface module="+module+" scale="+scale);
                    requiredHeight = RequiredHeight(view);
                    Check(view.Height >= requiredHeight, "Progress fits the current layout on short surface: " +
                        view.Height + " available, " + requiredHeight + " required");
                    form.Close();
                }
              } catch(Exception problem) {
                failures.Add(modules[module]+" / "+scale+" / "+(dark?"dark":"light")+" / "+problem.Message);
              }
            }
            foreach(string failure in failures)Console.Error.WriteLine(failure);
            if(failures.Count>0){Console.WriteLine(count+" progress assertions, "+failures.Count+" failing viewport cases.");return 1;}
            Console.WriteLine("PASS: "+count+" progress checks: HTTP transfer, cancel/truncation/limit, animation, pause, verified completion, all six modules/two themes/100–200%.");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}}

        private static void CheckCompletedFill(DownloadProgressView view)
        {
            using (var image = new Bitmap(view.Width, view.Height))
            {
                view.DrawToBitmap(image, view.ClientRectangle);
                int y = BarCenter(view);
                foreach (double position in new[] { .05, .5, .95 })
                {
                    var pixel = image.GetPixel((int)(view.Width * position), y);
                    Check(pixel.G - pixel.R > 60 && pixel.B >= pixel.G - 15 && pixel.B - pixel.R > 55,
                        "100% immediately paints a full teal bar at " + position + ", got " + pixel);
                }
            }
        }

        private static int BarCenter(DownloadProgressView view)
        {
            using (var graphics = view.CreateGraphics())
            {
                float scale = graphics.DpiX / 96F;
                return Math.Max(view.Font.Height,(int)Math.Round(18*scale))+(int)Math.Round(21*scale);
            }
        }

        private static int RequiredHeight(DownloadProgressView view)
        {
            using (var graphics = view.CreateGraphics())
            {
                float dpi = graphics.DpiX / 96F;
                int line = Math.Max(view.Font.Height, (int)Math.Round(18 * dpi));
                int gap = (int)Math.Round(10 * dpi);
                var progress = view.Snapshot;
                bool hasDetails = progress.Total > 0 || progress.Bytes > 0 ||
                    !string.IsNullOrEmpty(progress.File) || !string.IsNullOrEmpty(progress.WorkText);
                bool reserveDetails = !view.InlineDetails && (!view.CompactEmptyDetails || hasDetails);
                return line + gap + (int)Math.Round(22 * dpi) + (reserveDetails ? gap + 2 * line : 0);
            }
        }

        static void Transfer(string mode){
            byte[] data=Enumerable.Range(0,200000).Select(i=>(byte)(i%251)).ToArray();var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;
            var server=Task.Run(()=>{try{using(var client=listener.AcceptTcpClient())using(var stream=client.GetStream()){
                string headers="";int b;while((b=stream.ReadByte())>=0){headers+=(char)b;if(headers.EndsWith("\r\n\r\n"))break;}
                byte[] prefix=System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\n"+(mode=="unknown"?"":"Content-Length: "+data.Length+"\r\n")+"Connection: close\r\n\r\n");stream.Write(prefix,0,prefix.Length);
                int length=mode=="short"?40000:data.Length;for(int offset=0;offset<length;offset+=8192){stream.Write(data,offset,Math.Min(8192,length-offset));Thread.Sleep(2);}
            }}catch(IOException){}catch(SocketException){}});
            try{var request=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+port);request.Proxy=null;request.ReadWriteTimeout=3000;
                using(var response=(HttpWebResponse)request.GetResponse())using(var input=response.GetResponseStream())using(var output=new MemoryStream()){
                    bool cancelled=false,failed=false;long previous=-1;int events=0;
                    try{DownloadTransfer.Copy(input,output,response.ContentLength,mode=="limit"?1000:300000,()=>{if(cancelled)throw new OperationCanceledException();},p=>{Check(p.Bytes>=previous,"Monotonic transfer "+mode);previous=p.Bytes;events++;Check(!p.Complete&&DownloadProgressView.HasProgressSheen(p),"Receiving bytes is active transport without verification");if(mode=="cancel"&&p.Bytes>0)cancelled=true;},"fixture.bin");}
                    catch(Exception e){if(!(e is IOException)&&!(e is InvalidDataException)&&!(e is OperationCanceledException))throw;failed=true;}
                    Check(failed==(mode=="short"||mode=="cancel"||mode=="limit"),"Transfer outcome "+mode);Check(events>0,"Progress delivered "+mode);
                    if(!failed)Check(output.ToArray().SequenceEqual(data),"Downloaded content "+mode);
                }
            }finally{listener.Stop();server.Wait(5000);}
        }
    }
}
