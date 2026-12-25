using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class UiFeedbackLayoutTests
    {
        private static int checks;
        private const string Message = "Bars.PaymentProcessing.Service: Отвечает. Служба отвечает на Ping (Pong). Оборудование и операции отдельно не проверялись. Проверка завершена без ошибок, настройки отслеживания сохранены.";
        private const string LongPath = @"C:\Users\test-profile-with-a-long-name\AppData\Local\BARS\ServiceMonitor\Bars.ServiceMonitor.1.11.94.123456.exe";
        private static IEnumerable<Control> Walk(Control parent)
        { foreach(Control child in parent.Controls) { yield return child; foreach(var nested in Walk(child))yield return nested; } }
        private static void Pump(){for(int i=0;i<20;i++)Application.DoEvents();}
        private static void Check(bool success,string message){checks++;if(!success)throw new Exception(message);}
        private static int Top(Control control){return control.PointToScreen(Point.Empty).Y;}
        private static int Bottom(Control control){return control.PointToScreen(new Point(0,control.Height)).Y;}
        private static void Fits(Control control)
        {
            var visible=control.RectangleToScreen(control.ClientRectangle);
            for(Control parent=control.Parent;parent!=null;parent=parent.Parent)visible.Intersect(parent.RectangleToScreen(parent.ClientRectangle));
            Check(visible.Size==control.ClientSize,control.Name+"/"+control.Text+" is clipped by an ancestor.");
        }
        private static void TextFits(Label label)
        {
            using(var graphics=label.CreateGraphics())
            {
                var flush = label as FlushLabel;
                string text = flush == null ? label.Text : flush.VisibleText(graphics, label.Width);
                Check(text.Replace("\r", "").Replace("\n", "") == label.Text.Replace("\r", "").Replace("\n", ""), "Wrapping preserves the complete status text.");
                var needed=TextRenderer.MeasureText(graphics,text,label.Font,new Size(label.Width,Int32.MaxValue),TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak);
                Check(needed.Width<=label.Width && needed.Height<=label.Height,"Status text is clipped: "+needed+" vs "+label.Size);
            }
            Fits(label);
        }
        private static void Shot(Form form,string name)
        {using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"));}}
        private static void Monitoring(bool dark)
        {
            int trayRequests = 0;
            var lastTray = new TaskCompletionSource<string>();
            string logDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "monitor-fixture-" + Guid.NewGuid().ToString("N"));
            using (var log = ApplicationJournal.Start("monitor-fixture", logDirectory))
            using(var form=new MonitorWindow(dark,preview:true,previewLaunchOperation:caption=>
            {
                if (caption == "Показать в трее")
                {
                    if (++trayRequests > 1) return lastTray.Task;
                    return Task.Delay(150).ContinueWith<string>(_ =>
                    {
                        throw new IOException("Мониторинг не запущен. Сначала запусти службу или процесс.");
                    });
                }
                if(caption=="Удалить службу")
                    throw new System.ComponentModel.Win32Exception(5, "Служба мониторинга удалена. Остался файл.\r\n"+LongPath);
                return Task.FromResult(Message);
            }))
            {
                form.Show();Pump();form.MinimumSize=Size.Empty;
                var feedback=(Label)Walk(form).Single(control=>control.Name=="MonitorStatus");
                var viewport=Walk(form).OfType<FillContentPanel>().Single();
                var set=typeof(MonitorWindow).GetMethod("SetFeedback",BindingFlags.NonPublic|BindingFlags.Instance);
                foreach(var size in new[]{new Size(1020,590),new Size(800,600),new Size(600,900)})
                foreach(var tone in new[]{RowStatusTone.Ready,RowStatusTone.Unavailable,RowStatusTone.Neutral})
                {
                    form.ClientSize=size;set.Invoke(form,new object[]{Message,tone,null});Pump();
                    viewport.RevealContent(feedback);Pump();TextFits(feedback);
                    var buttons=Walk(form).OfType<BrandButton>().Where(button=>button.Text=="Проверить отклик"||button.Text=="Закрыть").ToArray();
                    foreach(var button in buttons)Fits(button);
                }
                form.ClientSize=new Size(1020,650);set.Invoke(form,new object[]{Message,RowStatusTone.Ready,null});Pump();
                viewport.RevealContent(feedback);Pump();Shot(form,"monitor-status-"+dark);
                viewport.AutoScrollPosition=Point.Empty;
                Pump();
                Exception failure=null;bool done=false;int phase=0,ticks=0,transitions=0;
                using(var timer=new System.Windows.Forms.Timer{Interval=50})
                {
                    timer.Tick+=delegate
                    {
                        var dialog=form.OwnedForms.FirstOrDefault(window=>window.Text=="Управление запуском мониторинга");
                        if(dialog==null)return;
                        try
                        {
                            var all=Walk(dialog).ToArray();var buttons=all.OfType<BrandButton>().ToArray();
                            var status=all.OfType<Label>().Single(label=>label.Name=="LaunchFeedback");
                            var back=buttons.Single(button=>button.Text=="Назад");
                            if(phase==0)
                            {
                                foreach (var button in buttons) button.EnabledChanged += delegate { transitions++; };
                                phase=1;
                                buttons.Single(button=>button.Text=="Показать в трее").PerformClick();
                                return;
                            }
                            if(++ticks<4)return;ticks=0;
                            TextFits(status);foreach(var button in buttons)Fits(button);
                            Check(status.Font.Bold,"The operation status keeps bold type.");
                            if (phase == 1)
                            {
                                Check(transitions == 0 && buttons.All(button => button.Enabled) && dialog.ControlBox,
                                    "Tray check keeps the entire panel and title bar stable.");
                                Check(status.Text.Contains("Мониторинг не запущен"), "Stopped monitor explains why the tray is missing.");
                                phase = 2;
                                buttons.Single(button=>button.Text=="Завершить процесс").PerformClick();
                                return;
                            }
                            if(phase==2)
                            {
                                Check(status.ForeColor==ThemePalette.Create(dark).Good,"Success status is green.");
                                Shot(dialog,"monitor-launch-success-"+dark);phase=3;
                                buttons.Single(button=>button.Text=="Удалить службу").PerformClick();return;
                            }
                            Check(status.ForeColor==ThemePalette.Create(dark).Danger,"Error status is red.");
                            Shot(dialog,"monitor-launch-error-"+dark);
                            foreach (string caption in new[] { "Установить службу", "Запустить службу",
                                "Остановить службу", "Запустить процесс" })
                                buttons.Single(button => button.Text == caption).PerformClick();
                            buttons.Single(button => button.Text == "Показать в трее").PerformClick();
                            buttons.Single(button => button.Text == "Показать в трее").PerformClick();
                            Check(trayRequests == 2, "A repeated click cannot start a second tray request.");
                            timer.Stop();
                            dialog.FormClosed += delegate
                            {
                                done = true;
                                lastTray.TrySetResult("Запрос завершён.");
                            };
                            back.PerformClick();
                        }
                        catch(Exception error){failure=error;timer.Stop();dialog.Close();}
                    };
                    timer.Start();
                    var open=typeof(MonitorWindow).GetMethod("OpenLaunchOptions",BindingFlags.NonPublic|BindingFlags.Instance);
                    form.BeginInvoke((MethodInvoker)delegate{open.Invoke(form,null);});
                    var deadline=DateTime.UtcNow.AddSeconds(12);
                    while(!done&&failure==null&&DateTime.UtcNow<deadline){Application.DoEvents();Thread.Sleep(10);}
                    if(failure!=null)throw failure;Check(done,"Launch dialog operation fixtures completed.");
                }
                Walk(form).OfType<BrandButton>().Single(button => button.Text == "Журнал").PerformClick();
                Pump();
                var journal = form.OwnedForms.Single(window => window.Text == "Журнал мониторинга");
                var reader = Walk(journal).OfType<JournalTextBox>().Single();
                foreach (string caption in new[] { "Установить службу", "Удалить службу", "Запустить службу",
                    "Остановить службу", "Запустить процесс", "Завершить процесс", "Показать в трее" })
                {
                    int start = reader.Text.IndexOf("Нажата кнопка «" + caption + "»", StringComparison.Ordinal);
                    string prefix = "«" + caption + "». ";
                    int outcome = reader.Text.IndexOf(prefix, StringComparison.Ordinal);
                    Check(start >= 0 && outcome > start, "The monitoring journal shows the click and result: " + caption);
                }
                Check(reader.Text.Contains("«Удалить службу». Не удалось выполнить действие."),
                    "The visible journal explains a failed action.");
                log.Flush();
                string debug = log.ReadFile(log.FileFor("Мониторинг служб", true, DateTime.Now));
                Check(debug.Contains("monitor.action.start") && debug.Contains("monitor.action.complete") &&
                    debug.Contains("monitor.action.failure") && debug.Contains("Win32=5"),
                    "The technical journal records starts, results and the Windows error code.");
            }
        }
        private sealed class Packages : BarsPackagesForm
        {internal Packages(bool services,string folder):base(services,folder){}}
        private static void Catalogs(bool dark)
        {
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"empty-catalog");Directory.CreateDirectory(folder);
            foreach(bool services in new[]{false,true})using(var form=new Packages(services,folder))
            {
                form.SetTheme(dark,false);form.Show();Pump();
                var button=Walk(form).OfType<BrandButton>().Single(item=>item.Text.Contains("к базе данных"));
                var card=Walk(form).OfType<Card>().Single();
                int expected;using(var graphics=form.CreateGraphics())expected=ModuleNavigation.ScaleGap(graphics.DpiY/96F);
                Check(Top(card)-Bottom(button)>=expected,"SQL button/table gap is too small: "+(Top(card)-Bottom(button))+"/"+expected);
                Shot(form,"catalog-sql-"+services+"-"+dark);
            }
        }
        private static void Components(bool dark)
        {
            using(var form=new WindowsFeaturesForm(true,true))
            {
                form.SetTheme(dark,false);form.Show();Pump();
                var all=Walk(form).ToArray();var install=(BrandButton)typeof(WindowsFeaturesForm).GetField("action",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
                var back=all.OfType<BrandButton>().Single(button=>button.Text=="Назад");
                int above=Top(install)-all.OfType<Card>().Max(card=>Bottom(card)),below=Top(back)-Bottom(install);
                Check(above>=ModuleNavigation.ActionGap && Math.Abs(above-below)<=2,"Component action gaps differ: "+above+"/"+below);
                Fits(install);Fits(back);Shot(form,"components-spacing-"+dark);
            }
        }
        [STAThread]private static int Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            try{Application.EnableVisualStyles();foreach(bool dark in new[]{true,false}){Monitoring(dark);Catalogs(dark);Components(dark);}Console.WriteLine("PASS UI feedback: "+checks+" rendered text/bounds/gaps checks; both themes; inert operations.");return 0;}
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
    }
}
