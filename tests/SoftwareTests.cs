using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class SoftwareTests
    {
        private static int count;
        private static void Check(bool value,string message){if(!value)throw new Exception(message);count++;}
        private static void Reject(Action action,string message){try{action();}catch(Exception){count++;return;}throw new Exception(message);}
        private static IEnumerable<Control> Children(Control parent){foreach(Control child in parent.Controls){yield return child;foreach(var nested in Children(child))yield return nested;}}
        private static void CheckPackageSources()
        {
            var local = new SoftwarePackage { Version = "9.8", Architecture = "x64", Source = "Локальный _soft" };
            var official = new SoftwarePackage { Version = "9.8.0", Architecture = "x64", Source = "Официальный релиз на GitHub" };
            var yandex = new SoftwarePackage { Version = "0.0", Architecture = "x64", Source = "Яндекс Диск", Sha256 = new string('A', 64) };
            Check(SoftwareManagerForm.FormatAvailability(local, local, null).EndsWith(" / Локальный комплект"),
                "Only local packages use the usual local source caption");
            Check(SoftwareManagerForm.FormatAvailability(official, null, official).EndsWith(" / Официальный релиз на GitHub"),
                "An online-only package lists the checked official source");
            Check(SoftwareManagerForm.FormatAvailability(official, local, official).EndsWith(" / Локальный комплект / Официальный релиз на GitHub"),
                "Matching versions present both local and official sources");
            official.Version = "10.0";
            var descriptions = SoftwareManagerForm.FormatAvailability(official, local, official).Split(new[] { "\r\n" }, StringSplitOptions.None);
            Check(descriptions.Length == 2 && descriptions[0].StartsWith("10.0,") &&
                descriptions[0].EndsWith(official.Source) && descriptions[1].StartsWith("9.8,") &&
                descriptions[1].EndsWith(PackageSourceLabels.LocalBundle), "Different versions retain their respective sources");
            local.Sha256 = yandex.Sha256;
            Check(SoftwareManagerForm.FormatAvailability(local, local, yandex).EndsWith(" / Локальный комплект / Яндекс Диск"),
                "The same archive by SHA-256 lists both sources when the catalogue has no version");
        }

        private static void Show(Form form){form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=form is SoftwareRemoteDialog ? Screen.PrimaryScreen.WorkingArea.Location : new Point(-20000,-20000);form.Show();Application.DoEvents();}
        private static void CheckDownloadCancellation()
        {
            foreach(bool stallAfterHeaders in new[]{false,true})
            using(var cancel=new CancellationTokenSource())
            using(var waiting=new ManualResetEventSlim())
            {
                var server=new TcpListener(IPAddress.Loopback,0);
                server.Start();
                var peer=Task.Run(()=>
                {
                    using(var client=server.AcceptTcpClient())
                    using(var stream=client.GetStream())
                    {
                        if(stallAfterHeaders)
                        {
                            byte[] header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1000000\r\nConnection: close\r\n\r\n");
                            stream.Write(header,0,header.Length);
                        }
                        else waiting.Set();
                        Thread.Sleep(2600);
                    }
                });
                try
                {
                    var request=(HttpWebRequest)WebRequest.Create("http://"+server.LocalEndpoint+"/installer.msi");
                    request.Proxy=null;
                    request.Timeout=request.ReadWriteTimeout=10000;
                    var download=Task.Run(()=>
                    {
                        try
                        {
                            return SoftwareSources.ReadResponse(request,cancel.Token,response=>
                            {
                                waiting.Set();
                                using(var input=response.GetResponseStream())return input.ReadByte();
                            });
                        }
                        catch(OperationCanceledException){return -2;}
                    });
                    Check(waiting.Wait(2000),"The local server reached the stalled download phase");
                    cancel.Cancel();
                    Check(download.Wait(1800)&&download.Result==-2,
                        "Cancellation interrupts the HTTP request before its timeout or the server closing");
                }
                finally{server.Stop();peer.Wait(4000);}
            }

            using(var form=new SoftwareManagerForm(true))
            using(var cancel=new CancellationTokenSource())
            {
                Show(form);
                var fields=BindingFlags.Instance|BindingFlags.NonPublic;
                typeof(SoftwareManagerForm).GetField("busy",fields).SetValue(form,true);
                typeof(SoftwareManagerForm).GetField("downloadCancellation",fields).SetValue(form,cancel);
                Children(form).OfType<BrandButton>().Single(button=>button.Text=="Закрыть").PerformClick();
                Check(form.IsDisposed&&cancel.IsCancellationRequested,
                    "Closing the module during a download immediately cancels and releases the window");
            }
        }

        private static void CheckBandicamShortcut()
        {
            string root=Path.Combine(Path.GetTempPath(),"bars-bandicam-link-"+Guid.NewGuid().ToString("N"));
            string desktop=Path.Combine(root,"Desktop");
            string executable=Path.Combine(Directory.CreateDirectory(root).FullName,"bdcam.exe");
            File.WriteAllText(executable,"inert shortcut target");
            try
            {
                foreach(string id in new[]{"winrar","startallback"})
                    Check(!SoftwareManagerForm.CreateServiceShortcut(new SoftwareCheck{Id=id,State=LibraryState.Installed},desktop),
                        id+" does not get a shortcut");
                var bandicam=new SoftwareCheck{Id="bandicam",Executable=executable,State=LibraryState.Unknown};
                Check(!SoftwareManagerForm.CreateServiceShortcut(bandicam,desktop),"Unconfirmed Bandicam does not get a shortcut");
                bandicam.State=LibraryState.Installed;
                Check(SoftwareManagerForm.CreateServiceShortcut(bandicam,desktop),"Confirmed Bandicam gets a shortcut");
                SoftwareManagerForm.CreateServiceShortcut(bandicam,desktop);
                string path=Directory.GetFiles(desktop,"*.lnk").Single();
                Check(Path.GetFileName(path)=="Bandicam.lnk","Repeated installation keeps one Bandicam shortcut");
                object shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)), link=null;
                try
                {
                    link=shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{path});
                    Check(Convert.ToString(link.GetType().InvokeMember("TargetPath",BindingFlags.GetProperty,null,link,null))==executable,
                        "Bandicam shortcut targets the installed executable");
                    Check(Convert.ToString(link.GetType().InvokeMember("IconLocation",BindingFlags.GetProperty,null,link,null)).Replace(", ",",")==executable+",0",
                        "Bandicam shortcut uses its application icon");
                }
                finally
                {
                    if(link!=null)System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
                }
            }
            finally { Directory.Delete(root,true); }
        }

        [STAThread] public static int Main()
        {
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                CheckPackageSources();
                Check(SoftwareCatalog.Apps.Length==5&&!SoftwareCatalog.Apps.Any(a=>a.Id.Contains("atol")),"Only four requested programs, no ATOL");
                Check(SoftwareDetection.DisplayVersion("winrar","WinRAR 7.30 бета 1 (64-разрядная)",new Version("7.30.1"))=="7.30 beta 1",
                    "WinRAR shows its registered beta label rather than a numeric build suffix");
                Check(SoftwareDetection.DisplayVersion("bandicam","Bandicam 27.0.6.2686",new Version("27.0.6.2686"))=="27.0.6 (сборка 2686)",
                    "Bandicam separates the release number and build");
                var known=SoftwareCatalog.Find("bandicam").Installers[0];
                var current=SoftwareCatalog.Find("bandicam").FindInstaller("Bandicam 27.0.7.2687.exe");
                var cloud=new BundleRemoteFile {Path=ServiceSoftwareSource.Branch+"/"+known.Name,Sha256=known.Sha256.ToLowerInvariant()};
                var listed=ServiceSoftwareSource.Packages(new[]{cloud},_=>{});
                Check(listed.Length==1 && listed[0].YandexFile==cloud && listed[0].Version==known.Version,
                    "Yandex catalog uses the approved version, checksum and download metadata");
                var currentCloud=new BundleRemoteFile {Path=ServiceSoftwareSource.Branch+"/"+current.Name,Sha256=current.Sha256};
                Check(ServiceSoftwareSource.Packages(new[]{cloud,currentCloud},_=>{}).Single().Version=="27.0.7.2687",
                    "The newest verified Bandicam build wins when both versions are available");
                cloud.Sha256=new string('a',64);
                Check(ServiceSoftwareSource.Packages(new[]{cloud},_=>{}).Length==0,"A different installer with the same name is not approved");
                foreach (var app in SoftwareCatalog.ServiceApps.Where(definition => definition.Installers != null && definition.Id != Win10Tweaker.Id))
                {
                    var archive = app.Installers.Single(profile => profile.PayloadName != null);
                    var executable = app.FindInstaller(archive.PayloadName);
                    Check(executable != null && archive.Version == executable.Version && archive.Sha256 != executable.Sha256,
                        app.Name + " archive and extracted EXE have separate checksums for the same installed version");
                    var archiveCloud = new BundleRemoteFile {Path=ServiceSoftwareSource.Branch+"/"+archive.Name,Sha256=archive.Sha256};
                    var executableCloud = new BundleRemoteFile {Path=ServiceSoftwareSource.Branch+"/"+executable.Name,Sha256=executable.Sha256};
                    var selected = ServiceSoftwareSource.Packages(new[]{executableCloud,archiveCloud},_=>{}).Single();
                    Check(selected.YandexFile == archiveCloud, app.Name + " prefers the verified archive at the same version");
                    archiveCloud.Sha256=executable.Sha256;
                    Check(ServiceSoftwareSource.Packages(new[]{archiveCloud},_=>{}).Length==0,
                        app.Name + " rejects an archive whose SHA-256 does not match");
                }
                var telegram = SoftwareCatalog.Find("telegram");
                var newTelegram = new BundleRemoteFile {Path=ServiceSoftwareSource.Branch+"/Telegram.7z",Sha256=new string('b',64)};
                Check(ServiceSoftwareSource.Packages(new[]{newTelegram},_=>{}).Single().Version=="0.0",
                    "A new universal cloud archive is listed before its inner version is known");
                var renamed = new BundleRemoteFile {Path=ServiceSoftwareSource.Branch+"/Telegram-v19.9.4.7z",Sha256=new string('a',64)};
                var renamedOlder = new BundleRemoteFile {Path=ServiceSoftwareSource.Branch+"/Telegram_19.8.12.7z",Sha256=new string('c',64)};
                var chosen = ServiceSoftwareSource.Packages(new[]{renamedOlder,renamed},_=>{}).Single();
                Check(chosen.YandexFile == renamed && chosen.File == "Telegram-v19.9.4.7z" && chosen.Version == "0.0",
                    "Versioned archives use their real path, and the payload remains the source of the actual installed version");
                renamed.Sha256 = new string('z', 64);
                Check(ServiceSoftwareSource.Packages(new[]{renamed},_=>{}).Length==0,
                    "Dynamic archive still requires a valid published digest");
                Check(SoftwareCatalog.FindServicePackage("Bandicam-99.20.4.7z").Id=="bandicam" &&
                    SoftwareCatalog.FindServicePackage("Bandicam-99.20.4.exe")==null,
                    "New versioned archives use the archive workflow; standalone legacy installers retain their profile");
                Check(ServiceSoftwareArchive.SelectInstaller(telegram,new[]{"td-setup-win-x64-9.2.1.exe",ServiceSoftwareArchive.DesktopFile}).Groups["version"].Value=="9.2.1",
                    "The Telegram archive recognizes a different installer version and ignores the extra file");
                Reject(()=>ServiceSoftwareArchive.SelectInstaller(telegram,new[]{"td-setup-win-x64-7.5.1.exe","td-setup-win-x64-8.0.0.exe"}),
                    "An ambiguous Telegram archive must not run an installer");
                var installedTelegram=new SoftwareCheck {Id="telegram",State=LibraryState.Installed,Version="7.5.1"};
                var telegramPackage=new SoftwarePackage {Id="telegram",Version="7.5.1"};
                Check(!SoftwareMaintenance.CanInstall(installedTelegram,telegramPackage) &&
                    !SoftwareDetection.ShouldInstall(installedTelegram,telegramPackage),
                    "Selecting the same Telegram version never launches the installer");
                telegramPackage.Version="7.5.2";
                Check(SoftwareMaintenance.CanInstall(installedTelegram,telegramPackage) &&
                    SoftwareDetection.ShouldInstall(installedTelegram,telegramPackage),"Telegram accepts a newer version");
                telegramPackage.Version="7.5.0";
                Check(!SoftwareMaintenance.CanInstall(installedTelegram,telegramPackage) &&
                    !SoftwareDetection.ShouldInstall(installedTelegram,telegramPackage),
                    "Telegram does not downgrade an installed version");
                CheckBandicamShortcut();
                CheckDownloadCancellation();
                string chromeRollout="{\"releases\":[{\"version\":\"158.0.8127.37\",\"fraction\":0,\"serving\":{}},{\"version\":\"158.0.8127.36\",\"fraction\":0.005,\"serving\":{}},{\"version\":\"158.0.8127.35\",\"fraction\":1,\"serving\":{\"endTime\":\"2026-11-15T00:00:00Z\"}},{\"version\":\"157.0.8103.79\",\"fraction\":1,\"serving\":{\"startTime\":\"2026-11-11T19:50:36Z\"}}]}";
                var stableChrome=SoftwareSources.ParseChrome(chromeRollout);
                Check(stableChrome.Version=="157.0.8103.79","Chrome ignores zero, partial and ended rollouts");
                Check(!SoftwareMaintenance.CanInstall(new SoftwareCheck {State=LibraryState.Installed,Version=stableChrome.Version},stableChrome),"Current fully rolled-out Chrome does not trigger a repeated update");
                Check(SoftwareMaintenance.CanInstall(new SoftwareCheck {State=LibraryState.Installed,Version="156.0.8078.48"},stableChrome),"Older Chrome can update to a fully rolled-out release");
                var nextChrome=SoftwareSources.ParseChrome(chromeRollout.Replace("\"fraction\":0,","\"fraction\":1,"));
                Check(nextChrome.Version=="158.0.8127.37","A new fully rolled-out Chrome release becomes available automatically");
                Reject(()=>SoftwareSources.ParseChrome("{\"versions\":[{\"version\":\"158.0.8127.37\"}]}"),"Version history alone cannot advertise a Chrome update");
                Reject(()=>SoftwareSources.ParseChrome("{\"releases\":[{\"version\":\"158.0.8127.37\",\"fraction\":0,\"serving\":{}}]}"),"No complete rollout is not a guessed version");
                Reject(()=>SoftwareSources.ParseChrome("{\"releases\":[{\"version\":\"158.0.8127.37\",\"serving\":{}}]}"),"Missing rollout fraction is rejected");
                var chromeRelease=new SoftwarePackage {Id="chrome",Version="158.0.8127.37"};
                bool oldChromeRejected=false;
                try{SoftwareSources.VerifyReleaseVersion(chromeRelease,"157.0.8103.79");}
                catch(InvalidDataException ex){oldChromeRejected=ex.Message.Contains("157.0.8103.79")&&ex.Message.Contains(chromeRelease.Version);}
                Check(oldChromeRejected,"Outdated official Chrome MSI is rejected with both versions");
                SoftwareSources.VerifyReleaseVersion(chromeRelease,chromeRelease.Version);
                SoftwareSources.VerifyReleaseVersion(chromeRelease,"158.0.8127.38");
                chromeRelease.Sha256=new string('a',64);
                Reject(()=>SoftwareSources.VerifyReleaseVersion(chromeRelease,"158.0.8127.38"),"Pinned Chrome release still requires exact version");
                Check(SoftwareCatalog.Compare("26.04","26.4.0.0")==0,"Version normalization");Check(SoftwareCatalog.Compare("8.9.8.1","8.9.8")>0,"Revision comparison");Reject(()=>SoftwareCatalog.Compare("unknown","1.0"),"Unknown versions aren't guessed");
                string digest=new string('a',64),json="{\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"npp.8.9.8.1.Installer.x64.exe\",\"digest\":\"sha256:"+digest+"\",\"browser_download_url\":\"https://github.com/notepad-plus-plus/notepad-plus-plus/releases/download/v8.9.8.1/npp.8.9.8.1.Installer.x64.exe\"}]}";
                string block = "<li><a href=\"/ip7z/7zip/releases/download/26.06/7z2606-x64.exe\">7z</a><span>sha256:" + digest + "</span></li>";
                Check(SoftwareSources.ParseReleaseAssets("7zip","ip7z/7zip","26.06",block).Sha256==digest,"Digest belongs to the matching asset");
                Reject(()=>SoftwareSources.ParseReleaseAssets("7zip","ip7z/7zip","26.06",block.Replace("</a>","</a></li><li>")),"Digest from another asset rejected");
                var npp=SoftwareSources.ParseGitHub("notepad",json);Check(npp.Version=="8.9.8.1"&&npp.Architecture=="x64"&&npp.Sha256==digest,"Notepad++ x64 release parsed from GitHub, no website dependency");
                Reject(()=>SoftwareSources.ParseGitHub("notepad",json.Replace("\"prerelease\":false","\"prerelease\":true")),"Preview rejected");Reject(()=>SoftwareSources.ParseGitHub("notepad",json.Replace("sha256:","md5:")),"Missing digest rejected");Reject(()=>SoftwareSources.ParseGitHub("notepad",json.Replace("https://github.com/","http://github.com/")),"Non-HTTPS release rejected");Reject(()=>SoftwareSources.ParseGitHub("notepad",json.Replace("/notepad-plus-plus/notepad-plus-plus/releases/","/evil/repo/releases/")),"Wrong repo rejected");Reject(()=>SoftwareSources.ParseGitHub("notepad",json.Replace("Installer.x64.exe","Installer.arm64.exe")),"ARM package not mistaken for x64");
                foreach(string url in new[]{"http://github.com/notepad-plus-plus/notepad-plus-plus/releases/download/a/file.exe","https://github.com.evil.test/notepad-plus-plus/notepad-plus-plus/releases/download/a/file.exe","https://user:pass@github.com/notepad-plus-plus/notepad-plus-plus/releases/download/a/file.exe","https://notepad-plus-plus.org/downloads/","https://github.com/evil/repo/releases/download/a/file.exe"})Check(!SoftwareSources.Allowed("notepad",new Uri(url)),"Unapproved source rejected");
                var ru=SoftwareSources.ParseRuDesktop("<a href='https://storage.rudesktop.ru/download/rudesktop-3.0.1563-x64.msi'>a</a><a href='https://storage.rudesktop.ru/download/rudesktop-3.0.1500-x64.msi'>b</a><a href='https://storage.rudesktop.ru/download/rudesktop-4.0.0-x32.msi'>c</a>");Check(ru.Version=="3.0.1563"&&ru.Architecture=="x64","Latest x64 RuDesktop selected; x86 ignored");Reject(()=>SoftwareSources.ParseRuDesktop("https://malicious.example/rudesktop-3.0.1563-x64.msi"),"Third-party download rejected");
                var ruCurrent = SoftwareSources.ParseRuDesktop("<a href='https://rudesktop.ru/download/rudesktop-3.1.278-x64.msi'>Windows</a>");
                Check(ruCurrent.Version == "3.1.278" && SoftwareSources.Allowed("rudesktop", new Uri(ruCurrent.Url)), "Current official site serves x64 MSI from its main host");
                Check(SoftwareDetection.NormalizePath("\"C:\\Program Files (x86)\\AnyDesk\"")==@"C:\Program Files (x86)\AnyDesk", "Quoted InstallLocation accepted");
                Check(SoftwareDetection.NormalizePath("C:\\bad\"path")==null && SoftwareDetection.NormalizePath("relative/path")==null, "Broken registry paths don't crash inventory");
                Check(SoftwareDetection.NormalizeVersion("anydesk","ad 9.8.1")=="9.8.1", "AnyDesk vendor ARP prefix normalized without losing patch version");
                Check(SoftwareDetection.NormalizeVersion("anydesk","ad unknown")=="", "Unknown AnyDesk version stays unknown");
                var any=new SoftwarePackage {Id="anydesk",Version="9.8",Architecture="x86",Sha256=digest};SoftwareCatalog.Validate(any,false);count++;SoftwareCatalog.Validate(any,true);count++;var bad=new SoftwarePackage {Id="notepad",Version="1.0",Architecture="x86",Sha256=digest};Reject(()=>SoftwareCatalog.Validate(bad,true),"AnyDesk exception never permits x86 Notepad++");
                var local=new SoftwarePackage {Id="notepad",Version="8.9.8.1"};var old=new SoftwarePackage {Id="notepad",Version="8.8"};Check(SoftwareSources.Best(new[]{local,old},"notepad")==local,"Newest local package selected");
                Check(!SoftwareDetection.ShouldInstall(new SoftwareCheck {State=LibraryState.Installed,Version="8.9.9"},local),"No downgrade");Check(SoftwareDetection.ShouldInstall(new SoftwareCheck {State=LibraryState.Missing},local),"Missing installation planned");Reject(()=>SoftwareDetection.ShouldInstall(new SoftwareCheck {State=LibraryState.Unknown},local),"Uncertain registration blocks installation");
                var request=new SoftwareInstallRequest {Id="rudesktop",Version="3.0.1563",Sha256=digest,ConfigureRemote=true,Password="Fixture<&\"Pass\\",AllowAnyDesk32=false};Check(SoftwareInstallRequest.Parse(request.Serialize()).Password==request.Password,"Secret transported correctly through escaped XML");Reject(()=>SoftwareInstallRequest.Parse(request.Serialize().Replace("id=\"rudesktop\"","id=\"notepad\"")),"Remote settings rejected for a text editor");Reject(()=>SoftwareInstallRequest.Parse("<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///C:/Windows/win.ini'>]><software>&e;</software>"),"XML external entities rejected");request.Password="bad\nsecret";Reject(()=>SoftwareInstallRequest.Parse(request.Serialize()),"Multiline password rejected");
                var command=SoftwareInstaller.Command("anydesk",@"C:\fixture\AnyDesk.exe","x.log");Check(command.Arguments.Contains("--silent")&&!command.Arguments.Contains("--install-printer"),"AnyDesk silent profile excludes printer flag");Check(command.Arguments.Contains("--update-manually"),"Updates controlled by manager");
                Check(SoftwareInstaller.AnyDeskProfile=="_unattended_access","AnyDesk password targets the documented Unattended Access profile, value only via stdin");
                command=SoftwareInstaller.Command("rudesktop",@"C:\fixture\rudesktop.msi",@"C:\logs\install.log");Check(command.Arguments.Contains("/qn /norestart REBOOT=ReallySuppress")&&command.Arguments.Contains("/L*v"),"RuDesktop silent MSI, no reboot, log");Check(SoftwareInstaller.Command("notepad","x.exe","x.log").Arguments=="/S"&&SoftwareInstaller.Command("7zip","x.exe","x.log").Arguments=="/S","Exact case-sensitive silent switches");
                var remoteCalls=new System.Collections.Generic.List<string>();
                SoftwareInstaller.ConfigureRemote("anydesk","FixtureSecret!",(args,input)=>{remoteCalls.Add(args);Check(input=="FixtureSecret!"&&!args.Contains("FixtureSecret!"),"AnyDesk password only on stdin");});
                Check(remoteCalls.Count==1&&remoteCalls[0]=="--set-password _unattended_access","Single AnyDesk unattended profile command");
                remoteCalls.Clear();SoftwareInstaller.ConfigureRemote("rudesktop","FixtureSecret!",(args,input)=>{remoteCalls.Add(args);Check(input==null,"RuDesktop documented argument protocol");});
                Check(remoteCalls.Count==2&&remoteCalls[1]=="--set-option verification-method use-permanent-password","RuDesktop permanent-password mode follows password assignment");
                int attempts=0;try{SoftwareInstaller.ConfigureRemote("anydesk","FixtureSecret!",(args,input)=>{attempts++;throw new OperationCanceledException();});}catch(OperationCanceledException){}Check(attempts==1,"Cancellation never retries AnyDesk configuration");
                attempts=0;LibraryCancellation.Current=()=>true;try{try{SoftwareInstaller.ConfigureRemote("rudesktop","FixtureSecret!",(args,input)=>attempts++);}catch(OperationCanceledException){}Check(attempts==0,"Already cancelled configuration never launches a client");}finally{LibraryCancellation.Current=null;}
                foreach(bool dark in new[]{false,true})foreach(float scale in new[]{1F,1.25F,1.5F,2F})using(var form=new SoftwareManagerForm(true))
                {
                    form.SetTheme(dark,false);Show(form);if(scale!=1){form.Scale(new SizeF(scale,scale));Application.DoEvents();}
                    var controls=Children(form).ToArray();Check(!controls.OfType<Button>().Any(b=>b.Text=="О программе"),"About exists only in launcher");Check(controls.OfType<Button>().Any(b=>b.Text=="Выбрать папку"),"Short source picker caption");var boxes=controls.OfType<BrandCheckBox>().ToArray();Check(boxes.Length==1,"Only remote access option; no automatic defaults");var grid=controls.OfType<ServiceGrid>().Single();Check(grid.Rows.Count==5&&grid.Columns.Count==4,"Programs use a bordered five-row grid");Check(grid.CellBorderStyle==DataGridViewCellBorderStyle.Single&&grid.ColumnHeadersDefaultCellStyle.Font.Bold,"Grid matches library borders and bold headers");
                    foreach(var button in controls.OfType<BrandButton>()){Check(button.Parent.ClientRectangle.Contains(button.Bounds),"Buttons remain inside slots at all scales");Check(button.Height>=button.Font.Height+6,"Useful action button height: "+button.Text+" height="+button.Height+" scale="+scale);foreach(string line in button.Text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))Check(TextRenderer.MeasureText(line,button.Font).Width<button.Width-6,"Button text fits");}
                    foreach(var checkbox in boxes)Check(checkbox.Width>250*scale,"Large checkbox click area");using(var image=new Bitmap(form.Width,form.Height))form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                    controls.OfType<Button>().Single(b=>b.Text=="В меню").PerformClick();Check(form.MenuRequested&&!form.Visible,"New module returns to menu");
                }
                foreach(bool dark in new[]{false,true})foreach(string id in new[]{"anydesk","rudesktop"})using(var dialog=new SoftwareRemoteDialog(ThemePalette.Create(dark),null,id))
                {
                    Show(dialog);var inputs=Children(dialog).OfType<BrandTextBox>().ToArray();Check(inputs.Length==2&&inputs.All(b=>b.UseSystemPasswordChar&&b.MaxLength==128),"Both password fields masked; no live saved credentials read");
                    var next=Children(dialog).OfType<Button>().Single(b=>b.Text=="Продолжить");Check(!next.Enabled,"Empty confirmation blocks continuation");inputs[0].Text="FixturePassword!";Check(!next.Enabled,"First entry alone cannot continue");inputs[1].Text="FixturePassword?";Check(!next.Enabled,"Different confirmation cannot continue");inputs[1].Text=inputs[0].Text;Check(next.Enabled,"Matching confirmation enables continuation immediately");inputs[0].Text="fixturePassword!";Check(!next.Enabled,"Changing original invalidates confirmation; comparison is case sensitive");
                    Check(Children(dialog).OfType<PictureBox>().Any(p=>p.Image!=null),"App-specific icon visible inside password dialog");foreach(var button in Children(dialog).OfType<Button>())Check(button.Parent.ClientRectangle.Contains(button.Bounds),"Credential actions inside dialog");dialog.Close();
                }
                Console.WriteLine("PASS: "+count+" software metadata/source/version/command/policy/UI checks. No real installer, defaults policy, remote-access configuration or reboot executed.");return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
