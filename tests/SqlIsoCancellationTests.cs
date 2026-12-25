using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class SqlIsoCancellationTests
    {
        static void Check(bool success, string reason) { if (!success) throw new Exception(reason); }
        static void Races(string path)
        {
            using (var cts = new CancellationTokenSource())
            using (var entered = new ManualResetEventSlim())
            using (var finish = new ManualResetEventSlim())
            {
                bool started = false;
                var first = Task.Run(() => SqlInstallPackages.PrepareCancellable(path, cts.Token, (token, commit, beginIo) => {
                    entered.Set(); finish.Wait(); commit(); started = true; return 1;
                }));
                Check(entered.Wait(5000), "worker entered");
                var watch = Stopwatch.StartNew(); cts.Cancel();
                try { first.GetAwaiter().GetResult(); throw new Exception("cancel was ignored"); } catch (OperationCanceledException) { }
                Check(watch.ElapsedMilliseconds < 1000, "UI cancellation was delayed");
                var retry = Task.Run(() => SqlInstallPackages.PrepareCancellable(path, CancellationToken.None, (token, commit, beginIo) => { commit(); return 2; }));
                try { Check(!retry.Wait(150), "retry raced rollback"); } finally { finish.Set(); }
                Check(retry.Wait(5000) && retry.Result == 2 && !started, "cancelled wizard launched");
                Console.WriteLine("PASS cancel returns before rollback; same-image retry waits");
            }
            using (var late = new CancellationTokenSource())
                Check(SqlInstallPackages.PrepareCancellable(path, late.Token, (token, commit, beginIo) => { commit(); late.Cancel(); return 3; }) == 3, "late cancel overrode launch");
            Console.WriteLine("PASS launch wins late cancellation");
        }

        static void Buttons(bool dark)
        {
            const System.Reflection.BindingFlags f=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            string root=Path.Combine(Path.GetTempPath(),"Bars-QA-Sql-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                File.WriteAllText(Path.Combine(root,"fixture.iso"),"inert");
                using(var window=new Form { ClientSize=new System.Drawing.Size(1100,760) })
                using(var page=new SqlManagerPage(window,()=>root,delegate{},ThemePalette.Create(dark))){
                    page.Dock=DockStyle.Fill;window.Controls.Add(page);
                    Exception failure=null;
                    window.Shown += async delegate {
                    try {
                    var type=typeof(SqlManagerPage);var itemType=type.GetNestedType("Item",System.Reflection.BindingFlags.NonPublic);
                    object item=Activator.CreateInstance(itemType,true);
                    itemType.GetField("Folder",f).SetValue(item,root);
                    itemType.GetField("Available",f).SetValue(item,true);
                    itemType.GetField("Step",f).SetValue(item,new SqlInstallStep{file="fixture.iso",label="QA"});
                    var grid=(DataGridView)type.GetField("grid",f).GetValue(page);
                    int row=grid.Rows.Add();grid.Rows[row].Tag=item;grid.CurrentCell=grid.Rows[row].Cells[0];
                    type.GetMethod("UpdateActions",f).Invoke(page,null);
                    var run=(Button)type.GetField("run",f).GetValue(page);
                    if(!run.Enabled) throw new Exception("fixture cannot be launched");
                    for(int i=0;i<16;i++){
                        run.PerformClick();
                        Check(page.Busy&&!page.WizardRunning&&run.Enabled&&run.Text=="Отменить подготовку","ISO cancellation button");
                        run.PerformClick();Check(!run.Enabled,"duplicate cancel button");
                        var timer=Stopwatch.StartNew();
                        while(page.Busy && timer.ElapsedMilliseconds<4000) await Task.Delay(10);
                        Check(!page.Busy&&run.Enabled&&run.Text=="Запустить мастер установки","retry via UI: cycle="+i+" busy="+page.Busy+" enabled="+run.Enabled+" text="+run.Text+" elapsed="+timer.ElapsedMilliseconds+" formEnabled="+window.Enabled+" parentEnabled="+run.Parent.Enabled+" items="+grid.Rows.Count+" selected="+(grid.CurrentRow==null?"null":(grid.CurrentRow.Tag==item).ToString())+" preparing="+type.GetField("preparingIso",f).GetValue(page)+" available="+itemType.GetField("Available",f).GetValue(item)+" currentThread="+Thread.CurrentThread.ManagedThreadId+" journal="+((Control)type.GetField("journal",f).GetValue(page)).Text);
                    }
                    Console.WriteLine("PASS SQL start/cancel/retry buttons theme="+(dark?"dark":"light"));
                    }
                    catch(Exception ex){ failure=ex; }
                    finally{window.Close();}
                    };
                    Application.Run(window);
                    if(failure!=null) throw failure;
                }
            } finally {Directory.Delete(root,true);}
        }

        static bool Attached(string path)
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"(Get-DiskImage -ImagePath $env:BARS_QA_IMAGE -ErrorAction Stop).Attached\"")
                { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true };
            psi.EnvironmentVariables["BARS_QA_IMAGE"]=path;
            using (var p=Process.Start(psi)) {
                if (!p.WaitForExit(30000) || p.ExitCode!=0) throw new Exception("Get-DiskImage failed");
                return Boolean.Parse(p.StandardOutput.ReadToEnd().Trim());
            }
        }

        static void RealIso(string path)
        {
            Check(!Attached(path),"requires unattached QA fixture");
            using (var lease=SqlIsoAttachment.Mount(path,CancellationToken.None)) {
                Check(Attached(path),"Windows did not confirm mount");
                try { SqlInstallPackages.Run(path,CancellationToken.None); throw new Exception("absent SQL setup launched"); }
                catch(IOException) { }
                Check(Attached(path),"manually mounted ISO detached");
            }
            Check(!Attached(path),"lease rollback failed");
            try { SqlInstallPackages.Run(path,CancellationToken.None); throw new Exception("absent setup launched"); }
            catch(IOException ex) { Check(ex.GetBaseException() is FileNotFoundException, "unexpected error: "+ex); }
            Check(!Attached(path),"failed installer left image mounted");
            using (var cts=new CancellationTokenSource())
            using (var ready=new ManualResetEventSlim())
            using (var done=new ManualResetEventSlim()) {
                var job=Task.Run(()=>SqlInstallPackages.PrepareCancellable(path,cts.Token,(token,commit,beginIo)=>{
                    try { using(var lease=SqlIsoAttachment.Mount(path,token)) {
                        ready.Set(); token.WaitHandle.WaitOne(15000); token.ThrowIfCancellationRequested(); commit(); return 1;
                    } } finally { done.Set(); }
                }));
                Check(ready.Wait(12000),"ISO never mounted"); cts.Cancel();
                try { job.GetAwaiter().GetResult(); throw new Exception("late attachment not cancelled"); } catch(OperationCanceledException) { }
                Check(done.Wait(15000) && !Attached(path),"cancelled mount left an attached disk");
            }
            Console.WriteLine("PASS real ISO: attach, preserve pre-mounted disk, missing setup rollback, cancel after mount, final disk detached");
        }
        static void CheckSqlMedia(string path)
        {
            Check(!Attached(path),"QA requires an initially detached ISO");
            bool stopped=false;
            using(var cancel=new CancellationTokenSource())
            {
                try {
                    SqlInstallPackages.PrepareCancellable<int>(path,cancel.Token,(token,commit,beginIo)=>{
                        beginIo();
                        using(var lease=SqlIsoAttachment.Mount(path,token)){
                            var psi=new ProcessStartInfo("powershell.exe","-NoProfile -NonInteractive -Command \"$d=(Get-DiskImage -ImagePath $env:BARS_QA_IMAGE | Get-Volume).DriveLetter; if(!$d){exit 2}; $f=Join-Path ($d+':\\') 'setup.exe'; (Get-Item -LiteralPath $f -ErrorAction Stop).VersionInfo.ProductName\""){
                                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
                            };
                            psi.EnvironmentVariables["BARS_QA_IMAGE"]=path;
                            using(var p=Process.Start(psi)){
                                Check(p.WaitForExit(30000)&&p.ExitCode==0,"cannot locate SQL setup");
                                string product=p.StandardOutput.ReadToEnd().Trim();
                                Check(product.IndexOf("SQL",StringComparison.OrdinalIgnoreCase)>=0,"Unexpected installer: "+product);
                                Console.WriteLine("Read mounted setup product: "+product);
                            }
                            cancel.Cancel();commit();throw new Exception("Cancelled installer committed");
                        }
                    });
                }catch(OperationCanceledException){stopped=true;}
            }
            Check(stopped,"cancellation ignored");
            SqlInstallPackages.PrepareCancellable(path,CancellationToken.None,(token,commit,beginIo)=>1);
            Check(!Attached(path),"Cancelled SQL ISO was not detached");
            Console.WriteLine("PASS original SQL Server ISO: setup present, cancellation before launch, image detached");
        }
        [STAThread] static int Main(string[] args)
        {
            try { Races(Path.Combine(Path.GetTempPath(),"BarsAudit-"+Guid.NewGuid()+".iso"));
                if(args.Length==2 && args[0]=="--real-iso") RealIso(Path.GetFullPath(args[1]));
                else if(args.Length==2 && args[0]=="--sql-media") CheckSqlMedia(Path.GetFullPath(args[1]));
                else { Buttons(false); Buttons(true); } return 0; }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}