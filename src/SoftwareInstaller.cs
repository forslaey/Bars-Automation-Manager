using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using ServiceController = System.ServiceProcess.ServiceController;
using ServiceControllerStatus = System.ServiceProcess.ServiceControllerStatus;
using System.Text;
using System.Threading;
using System.Xml;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ServiceTool
{
    internal sealed class SoftwareInstallRequest
    {
        public string Id, Sha256, Version, Password;
        public bool AllowAnyDesk32, ConfigureRemote, StopAnyDesk;
        internal string Serialize()
        {
            var doc=new XmlDocument(); var root=doc.CreateElement("software"); doc.AppendChild(root);
            foreach (var pair in new[] {new[]{"id",Id},new[]{"hash",Sha256},new[]{"version",Version},new[]{"allow32",AllowAnyDesk32.ToString()},new[]{"remote",ConfigureRemote.ToString()},new[]{"password",Password??""}}) root.SetAttribute(pair[0],pair[1]);
            if (StopAnyDesk) root.SetAttribute("stopAnyDesk","true");
            return doc.OuterXml;
        }
        internal static SoftwareInstallRequest Parse(string xml)
        {
            var doc=new XmlDocument { XmlResolver=null };
            using (var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=12000 })) doc.Load(reader);
            var root=doc.DocumentElement; if (root==null || root.Name!="software" || root.ChildNodes.Count!=0) throw new InvalidDataException("Некорректный запрос установки");
            bool allow,remote; if (!Boolean.TryParse(root.GetAttribute("allow32"),out allow) || !Boolean.TryParse(root.GetAttribute("remote"),out remote)) throw new InvalidDataException("Некорректные параметры установки");
            var request=new SoftwareInstallRequest {Id=root.GetAttribute("id"),Sha256=root.GetAttribute("hash"),Version=root.GetAttribute("version"),Password=root.GetAttribute("password"),AllowAnyDesk32=allow,ConfigureRemote=remote};
            var app=SoftwareCatalog.Find(request.Id);
            if (root.HasAttribute("stopAnyDesk"))
            {
                if (request.Id!="anydesk" || !Boolean.TryParse(root.GetAttribute("stopAnyDesk"),out request.StopAnyDesk))
                    throw new InvalidDataException("Параметр остановки применим только к AnyDesk.");
            }
            if (remote && !app.Remote) throw new InvalidDataException("Эта программа не поддерживает удалённый доступ");
            if (remote && (request.Password.Length<8 || request.Password.Length>128 || request.Password.Any(c=>Char.IsControl(c)))) throw new InvalidDataException("Пароль должен содержать от 8 до 128 символов без переводов строки");
            return request;
        }
    }
    internal static class SoftwareInstaller
    {
        internal static ProcessStartInfo Command(string id, string file, string log, string existingDirectory = null)
        {
            string directory = existingDirectory ?? Path.Combine(
                Environment.GetFolderPath(id == "anydesk"
                    ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles),
                SoftwareCatalog.Find(id).Folder);
            var start = new ProcessStartInfo {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(file)
            };
            if (id == "rudesktop" || id == "chrome")
            {
                start.FileName = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
                start.Arguments = "/i " + LibraryPlan.Quote(file) +
                    " /qn /norestart REBOOT=ReallySuppress /L*v " + LibraryPlan.Quote(log);
            }
            else
            {
                start.FileName = file;
                start.Arguments = id == "anydesk"
                    ? "--install " + LibraryPlan.Quote(directory) +
                        " --silent --start-with-win --create-desktop-icon --update-manually"
                    : SoftwareCatalog.Find(id).IsServicePackage
                        ? "/VERYSILENT /SUPPRESSMSGBOXES /SP- /NORESTART /LOG=" + LibraryPlan.Quote(log)
                        : "/S";
            }
            if (id == "telegram") start.Arguments += " /MERGETASKS=" + LibraryPlan.Quote("!desktopicon");
            return start;
        }
        private static bool AnyDeskPrinter()
        {
            using (var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Printers"))
                return key!=null && key.GetSubKeyNames().Any(n=>n.IndexOf("AnyDesk",StringComparison.OrdinalIgnoreCase)>=0);
        }
        // Documented by AnyDesk: "echo <password> | anydesk.exe --set-password <profile>".
        // The password always travels through standard input; only the profile name is an argument.
        // _unattended_access is the built-in Unattended Access profile (AnyDesk 7+).
        internal const string AnyDeskProfile = "_unattended_access";
        internal static LibraryInstallResult Install(string xml, string source, Action<string> progress)
        {
            var request=SoftwareInstallRequest.Parse(xml); var app=SoftwareCatalog.Find(request.Id);
            if (!Path.IsPathRooted(source)) throw new InvalidDataException("Нужен полный путь установщика"); ToolsDeployment.SafePath(source);
            SoftwarePackage package=SoftwareCatalog.Describe(request.Id,source,"Выбранный пакет"); SoftwareCatalog.Validate(package,request.AllowAnyDesk32);
            if (!String.Equals(package.Sha256,request.Sha256,StringComparison.OrdinalIgnoreCase) || SoftwareCatalog.Compare(package.Version,request.Version)!=0) throw new InvalidDataException("Пакет изменился после подтверждения");
            SoftwareCheck before=SoftwareDetection.Check(package.Id,request.AllowAnyDesk32);
            bool install=SoftwareDetection.ShouldInstall(before,package);
            if (install && !app.Remote && package.Id!="telegram")
            {
                string[] names=app.IsServicePackage ? new[]{Path.GetFileNameWithoutExtension(app.Exe)} :
                    package.Id=="chrome" ? new[]{"chrome"} : package.Id=="7zip" ? new[]{"7zFM","7z"} : new[]{"notepad++"};
                foreach (string name in names) foreach (var process in Process.GetProcessesByName(name)) using(process) if (!process.HasExited) throw new InvalidOperationException("Закрой "+app.Name+" перед обновлением. Приложение принудительно не закрывалось");
            }
            if (!install) return new LibraryInstallResult { ExitCode=0,State=LibraryState.Installed,Message="Уже установлена такая же или более новая версия. Установщик пропущен" };
            if (package.Id == "anydesk" && before.State == LibraryState.Installed && !request.StopAnyDesk)
                throw new InvalidOperationException("Подтверди обновление AnyDesk. Текущий удалённый сеанс может прерваться.");
            bool printerBefore=package.Id=="anydesk" && AnyDeskPrinter();
            string stage=Path.Combine(Path.GetTempPath(),"BARS.Software."+Guid.NewGuid().ToString("N"));
            var security=new DirectorySecurity(); security.SetAccessRuleProtection(true,false); var user=WindowsIdentity.GetCurrent().User; security.SetOwner(user);
            foreach (var sid in new[]{user,new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)}) security.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            Directory.CreateDirectory(stage,security); string verified=Path.Combine(stage,Path.GetFileName(source));
            try
            {
                string reports=ApplicationJournal.InstallerFolder("SoftwareLogs"); Directory.CreateDirectory(reports);
                string log=Path.Combine(reports,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+package.Id+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".log");
                int code=0;
                if (install)
                {
                    progress("Проверяем пакет и создаём защищённую копию");
                    using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read)) using(var output=new FileStream(verified,FileMode.CreateNew,FileAccess.Write,FileShare.None)) LibraryCancellation.Copy(input,output);
                    package.File=verified;
                    using (var locked=new FileStream(verified,FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        SoftwareTrust.Verify(package,true);
                        LibraryCancellation.Check();
                        string executable = PrepareExecutable(app, package, progress);
                        using (var executableLock = executable == verified ? null :
                            new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            if (executable != verified) ServiceSoftwareArchive.VerifyPayload(app, package, executable);
                            LibraryCancellation.Check();
                            if(package.Id=="telegram" && before.State==LibraryState.Installed)
                                CloseTelegram(before.Executable,progress);
                            LibraryCancellation.Check();
                            progress("Устанавливаем "+app.Name);
                            var command=Command(package.Id,executable,log,before.State==LibraryState.Installed ? Path.GetDirectoryName(before.Executable) : null);
                            if(package.Id=="anydesk" && before.State==LibraryState.Installed)
                                code=UpdateRunningAnyDesk(command,before,package,progress);
                            else if(package.Id=="startallback")
                                code=LibraryProcess.Run(command,progress,null,pids=>FinishStartAllBack(pids,package.Version,log));
                            else code=LibraryProcess.Run(command,progress);
                        }
                    }
                }
                SoftwareCheck after;
                var incomplete = CheckInstallOutcome(code, package, log,
                    () => SoftwareDetection.Check(package.Id, request.AllowAnyDesk32), out after);
                if (incomplete != null) return incomplete;
                if (package.Id == "startallback" && package.Version == "0.0" &&
                    before.State == LibraryState.Installed && SoftwareCatalog.Compare(after.Version, before.Version) < 0)
                    return new LibraryInstallResult { ExitCode=code, State=LibraryState.Unknown, LogPath=log,
                        Message="Установщик StartBack AiO заменил StartAllBack " + before.Version + " на " + after.Version + "." };
                string note = "";
                // The vendor client has no command-line switch for the printer: AnyDesk installs the
                // AnyDesk Printer only when that box is ticked in the installer UI, which silent
                // mode never does. It is still verified, because a custom client can preset it.
                if (package.Id=="anydesk" && !printerBefore && AnyDeskPrinter()) note += " Внимание: появился виртуальный принтер AnyDesk. Удаление принтера автоматически не выполнялось.";
                if (request.ConfigureRemote)
                {
                    SoftwareTrust.Signature(after.Executable,app.Publisher); LibraryCancellation.Check(); progress("Настраиваем неконтролируемый доступ "+app.Name);
                    ConfigureRemote(package.Id,request.Password,(arguments,input)=>Configure(after.Executable,arguments,input));
                    note += package.Id=="anydesk"
                        ? " Пароль неконтролируемого доступа задан через стандартный ввод AnyDesk; подключение проверь с другого компьютера."
                        : " RuDesktop принимает пароль только аргументом процесса; во время настройки он был виден локальному администратору. Подключение проверь с другого компьютера.";
                }
                return new LibraryInstallResult {ExitCode=code,State=LibraryState.Installed,Message="Установка "+after.Version+" подтверждена."+note,LogPath=File.Exists(log)?log:""};
            }
            finally { PackageZipExtraction.CleanupFolder(stage, "Не удалось удалить временную папку: ",
                status => progress(status.Stage)); }
        }

        private static string PrepareExecutable(SoftwareDefinition app, SoftwarePackage package, Action<string> progress)
        {
            string archive = package.File;
            string payload = package.PayloadName;
            if (payload == null)
            {
                var profile = app.FindInstaller(archive);
                if (profile == null || profile.PayloadName == null) return archive;
                payload = profile.PayloadName;
            }

            string executable = Path.Combine(Path.GetDirectoryName(archive), payload);
            progress("Распаковываем " + Path.GetFileName(archive));
            VcArchivePackage.ExtractInstaller(archive, executable, app.Name, VcArchivePackage.Password, null);
            return executable;
        }

        private static void CloseTelegram(string executable, Action<string> progress)
        {
            int sessionId;
            using(var current=Process.GetCurrentProcess()) sessionId=current.SessionId;
            foreach(var process in Process.GetProcessesByName("Telegram"))
            using(process)
            {
                LibraryCancellation.Check();
                try
                {
                    if(process.HasExited || process.SessionId!=sessionId ||
                        !String.Equals(process.MainModule.FileName,executable,StringComparison.OrdinalIgnoreCase))continue;
                    progress("Закрываем Telegram перед установкой");
                    if(process.CloseMainWindow() && WaitForTelegramExit(process,TimeSpan.FromSeconds(3)))continue;

                    LibraryCancellation.Check();
                    if(!process.HasExited)process.Kill();
                    if(!WaitForTelegramExit(process,TimeSpan.FromSeconds(5)))
                        throw new IOException("Telegram не завершился. Установщик не запущен.");
                }
                catch(InvalidOperationException) { if(!process.HasExited)throw; }
                catch(System.ComponentModel.Win32Exception ex)
                {
                    if(!process.HasExited)throw new IOException("Не удалось закрыть Telegram. Установщик не запущен.",ex);
                }
            }
        }

        private static bool WaitForTelegramExit(Process process, TimeSpan timeout)
        {
            var timer=Stopwatch.StartNew();
            while(!process.WaitForExit(100))
            {
                LibraryCancellation.Check();
                if(timer.Elapsed>=timeout)return false;
            }
            return true;
        }

        private static bool FinishStartAllBack(IEnumerable<uint> pids,string version,string log)
        {
            if(!File.Exists(log) || !File.ReadLines(log).Any(line=>line.IndexOf("Installation process succeeded.",StringComparison.Ordinal)>=0))
                return false;
            var installed=SoftwareDetection.Check("startallback",false);
            if(installed.State!=LibraryState.Installed || SoftwareCatalog.Compare(installed.Version,version)<0)return false;
            string shell=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
            bool onlyShell=true;
            foreach(uint pid in pids)
            {
                try
                {
                    using(var process=Process.GetProcessById((int)pid))
                    {
                        if(process.HasExited)continue;
                        string path=process.MainModule.FileName;
                        if(String.Equals(path,shell,StringComparison.OrdinalIgnoreCase))continue;
                        onlyShell=false;
                        if(!String.Equals(path,installed.Executable,StringComparison.OrdinalIgnoreCase))continue;
                        if(!process.CloseMainWindow() || !process.WaitForExit(1500))process.Kill();
                    }
                }
                catch(ArgumentException) { }
                catch(InvalidOperationException) { }
                catch(System.ComponentModel.Win32Exception) { return false; }
            }
            return onlyShell;
        }

        private static int UpdateRunningAnyDesk(ProcessStartInfo command,SoftwareCheck before,SoftwarePackage package,Action<string> progress)
        {
            // Only the verified new installer is launched. The installed client may predate the publisher change.
            ToolsDeployment.SafePath(before.Executable);
            ValidateAnyDeskServicePath(before.Executable);
            SoftwareTrust.CheckAnyDeskUpgradeTarget(before.Executable);
            progress("Штатное обновление AnyDesk "+before.Version+" → "+package.Version+". Установщик проверен.");
            LibraryCancellation.Check();
            return LibraryProcess.Run(command, progress);
        }

        private static string ValidateAnyDeskServicePath(string executable)
        {
            string imagePath;
            using (var config=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\AnyDesk"))
                imagePath=config==null ? null : Convert.ToString(config.GetValue("ImagePath"));
            string quoted=LibraryPlan.Quote(executable);
            if (imagePath!=null && !new[]{quoted,executable}.Any(prefix =>
                imagePath.Equals(prefix,StringComparison.OrdinalIgnoreCase) || imagePath.StartsWith(prefix+" ",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Служба AnyDesk указывает на другой файл. Операция отменена.");
            return imagePath;
        }

        internal static T WithAnyDeskStopped<T>(string executable, Action<string> progress, string reason, Func<T> action, bool resettingProfile = false)
        {
            ToolsDeployment.SafePath(executable);
            SoftwareTrust.Signature(executable,SoftwareCatalog.Find("anydesk").Publisher);
            string imagePath=ValidateAnyDeskServicePath(executable);
            using (var service=imagePath==null ? null : new ServiceController("AnyDesk"))
            {
                bool restart=service!=null && service.Status!=ServiceControllerStatus.Stopped;
                try
                {
                    if (restart)
                    {
                        progress("Останавливаем службу AnyDesk для " + reason);
                        if(service.Status!=ServiceControllerStatus.StopPending)service.Stop();
                        service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(15));
                    }
                    foreach(var process in Process.GetProcessesByName("AnyDesk"))using(process)
                    {
                        try
                        {
                            if (process.HasExited) continue;
                            if (!String.Equals(process.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase))
                            {
                                if (resettingProfile) throw new IOException("Закрой другие открытые копии AnyDesk и повтори сброс.");
                                continue;
                            }
                            if (resettingProfile && process.CloseMainWindow() && process.WaitForExit(2000)) continue;
                            process.Kill();
                            if(!process.WaitForExit(5000))throw new IOException("Процесс установленного AnyDesk не завершился.");
                        }
                        catch(InvalidOperationException) { if(!process.HasExited)throw; }
                    }
                    LibraryCancellation.Check();
                    return action();
                }
                finally
                {
                    if(restart)
                    {
                        try { service.Refresh(); if(service.Status==ServiceControllerStatus.Stopped)service.Start(); }
                        catch(InvalidOperationException ex) { progress("Не удалось восстановить службу AnyDesk: "+ex.Message); }
                        catch(System.ComponentModel.Win32Exception ex) { progress("Не удалось восстановить службу AnyDesk: "+ex.Message); }
                    }
                }
            }
        }
        // Return before any post-install action if the installer failed, needs a reboot,
        // or its result cannot be confirmed. A reboot is never treated as readiness.
        internal static LibraryInstallResult CheckInstallOutcome(int code, SoftwarePackage package,
            string log, Func<SoftwareCheck> detect, out SoftwareCheck after)
        {
            after = null;
            string logPath = File.Exists(log) ? log : "";
            if (LibraryPlan.NeedsReboot(code))
                return new LibraryInstallResult {
                    ExitCode = code, State = LibraryState.Unknown,
                    Message = "Нужна перезагрузка; результат нужно проверить после неё", LogPath = logPath
                };
            if (!LibraryPlan.Success(code))
                return new LibraryInstallResult {
                    ExitCode = code, State = LibraryState.Unknown,
                    Message = "Установка не подтверждена. Код " + code + ". " + (package.Id=="anydesk" && code==11341828 ?
                        "Проверь, закрыт ли AnyDesk, и повтори установку с локальной консоли." : ""), LogPath = logPath
                };
            after = detect();
            if (after.State != LibraryState.Installed || SoftwareCatalog.Compare(after.Version, package.Version) < 0)
                return new LibraryInstallResult {
                    ExitCode = code, State = LibraryState.Unknown,
                    Message = "Установка не подтверждена. Код " + code + ". " + after.Detail, LogPath = logPath
                };
            return null;
        }

        internal static string RemoteAccessError(int code)
        {
            switch (code)
            {
                case 9010:
                    return "Служба программы удалённого доступа не запущена. Запусти программу, проверь её службу в Windows и повтори настройку.";
                case 9011:
                    return "Программа отклонила пароль. Возможно, такой пароль уже настроен. Проверь подключение с текущим паролем или задай другой.";
                default:
                    return "Программа не подтвердила настройку удалённого доступа. Код " + code + ".";
            }
        }

        internal static void ConfigureRemote(string id,string password,Action<string,string> execute)
        {
            if(id!="anydesk" && id!="rudesktop") throw new InvalidDataException("Неизвестный клиент удалённого доступа");
            LibraryCancellation.Check();
            if(id=="anydesk") execute("--set-password "+AnyDeskProfile,password);
            else
            {
                execute("--password "+LibraryPlan.Quote(password),null);
                LibraryCancellation.Check();
                execute("--set-option verification-method use-permanent-password",null);
            }
            LibraryCancellation.Check();
        }
        internal static void Configure(string exe,string arguments,string input)
        {
            LibraryCancellation.Check();
            var start=new ProcessStartInfo(exe,arguments) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            // Output is deliberately never logged: third-party clients may echo a secret.
            try
            {
                using(var process=Process.Start(start))
                {
                    process.BeginOutputReadLine(); process.BeginErrorReadLine();
                    if(input!=null) process.StandardInput.WriteLine(input); process.StandardInput.Close();
                    var watch=Stopwatch.StartNew();
                    while(!process.WaitForExit(100))
                    {
                        if(LibraryCancellation.Requested || watch.ElapsedMilliseconds>30000) {try{process.Kill();}catch(InvalidOperationException){} LibraryCancellation.Check(); throw new TimeoutException("Настройка доступа превысила время ожидания. Проверь её вручную");}
                    }
                    try{process.CancelOutputRead();process.CancelErrorRead();}catch(InvalidOperationException){}
                    if(process.ExitCode!=0) throw new InvalidOperationException(RemoteAccessError(process.ExitCode));
                }
            }
            catch(OperationCanceledException){throw;}
            catch(TimeoutException){throw;}
            catch(InvalidOperationException){throw;}
            catch(Exception){throw new InvalidOperationException("Не удалось выполнить настройку доступа. Пароль в журнал не записывался");}
        }
    }
    internal static class SoftwareMaintenance
    {
        internal static bool CanInstall(SoftwareCheck check,SoftwarePackage package)
        {
            return check != null && package != null &&
                (check.State == LibraryState.Missing || check.State == LibraryState.Installed &&
                    (check.UpdateAvailable && check.Id == package.Id ||
                        SoftwareDetection.ShouldReplaceInstalled(check.Version,package) ||
                        package.Version=="0.0" && package.YandexFile!=null &&
                        SoftwareCatalog.Find(package.Id).IsServicePackage));
        }
        internal static ProcessStartInfo RemovalCommand(string id,string exe,string code,string log)
        {
            SoftwareCatalog.Find(id);
            if(id=="rudesktop" || id=="chrome")
            {
                Guid product;if(!Guid.TryParse(code,out product))throw new InvalidDataException("Не найден код установленного RuDesktop");
                return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),"/x "+LibraryPlan.Quote(product.ToString("B"))+" /qn /norestart REBOOT=ReallySuppress /L*v "+LibraryPlan.Quote(log)){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory};
            }
            return new ProcessStartInfo(id=="anydesk"?exe:Path.Combine(Path.GetDirectoryName(exe),"uninstall.exe"),id=="anydesk"?"--remove":"/S"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)};
        }
        private static List<LibraryRegisteredProduct> Registrations(string id, bool currentUser = false)
        {
            var result=new List<LibraryRegisteredProduct>();
            foreach(var view in LibraryDetection.Views())using(var hive=RegistryKey.OpenBaseKey(currentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,view))using(var root=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
            {
                if(root==null)continue;
                foreach(string name in root.GetSubKeyNames())
                {
                    RegistryKey key;try{key=root.OpenSubKey(name);}catch(UnauthorizedAccessException){continue;}catch(System.Security.SecurityException){continue;}
                    using(key)
                    {
                        if(key==null)continue;string display=Convert.ToString(key.GetValue("DisplayName"));if(!SoftwareDetection.Matches(id,display))continue;
                        result.Add(new LibraryRegisteredProduct{Key=name,Name=display,Version=SoftwareDetection.NormalizeVersion(id,Convert.ToString(key.GetValue("DisplayVersion"))),Msi=Convert.ToInt32(key.GetValue("WindowsInstaller",0))==1,Uninstall=Convert.ToString(key.GetValue("UninstallString")),QuietUninstall=Convert.ToString(key.GetValue("QuietUninstallString"))});
                    }
                }
            }
            return result.GroupBy(v=>v.Key,StringComparer.OrdinalIgnoreCase).Select(g=>g.First()).ToList();
        }
        internal static LibraryInstallResult ConfigureAccess(string xml,Action<string> progress)
        {
            var request=SoftwareInstallRequest.Parse(xml);if(!request.ConfigureRemote)throw new InvalidDataException("Настройка доступа не подтверждена");
            var check=SoftwareDetection.Check(request.Id,true,true);if(check.State!=LibraryState.Installed)throw new IOException("Установленная программа не подтверждена");
            SoftwareTrust.Signature(check.Executable,SoftwareCatalog.Find(request.Id).Publisher);progress("Настраиваем доступ "+SoftwareCatalog.Find(request.Id).Name);
            SoftwareInstaller.ConfigureRemote(request.Id,request.Password,(args,input)=>SoftwareInstaller.Configure(check.Executable,args,input));
            return new LibraryInstallResult{ExitCode=0,State=LibraryState.Installed,Message="Команды настройки постоянного пароля выполнены. Проверь подключение с другого компьютера"};
        }
        internal static LibraryInstallResult Remove(string id,Action<string> progress,string expectedExecutable = null,bool currentUser = false)
        {
            var app=SoftwareCatalog.Find(id);
            if(app.IsServicePackage)
            {
                if(id==Win10Tweaker.Id || String.IsNullOrEmpty(expectedExecutable))
                    throw new InvalidOperationException("Путь установленной программы для удаления не подтверждён.");
                return RemoveServicePackage(id,expectedExecutable,currentUser,progress);
            }
            var check=SoftwareDetection.Check(id,true,machineOnly:!currentUser,currentUserOnly:currentUser);
            if(check.State!=LibraryState.Installed || (!String.IsNullOrEmpty(expectedExecutable) &&
                !String.Equals(check.Executable, expectedExecutable, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Установленная программа не подтверждена; удаление не запускалось");
            var records=Registrations(id,currentUser).Where(v=>{Version parsed;return Version.TryParse(v.Version,out parsed)&&SoftwareCatalog.Compare(v.Version,check.Version)==0;}).ToArray();
            if(records.Length!=1)throw new IOException("Неоднозначная регистрация удаления; нужна ручная проверка");var record=records[0];
            string directory=Path.GetDirectoryName(check.Executable);ToolsDeployment.SafePath(directory);
            if(id!="anydesk"&&id!="rudesktop")foreach(string name in id=="notepad"?new[]{"notepad++"}:id=="chrome"?new[]{"chrome"}:new[]{"7zFM","7z"})foreach(var process in Process.GetProcessesByName(name))using(process)if(!process.HasExited)throw new IOException("Закрой "+app.Name+" перед удалением");
            string logs=ApplicationJournal.InstallerFolder("SoftwareLogs");Directory.CreateDirectory(logs);string log=Path.Combine(logs,id+"-remove-"+Guid.NewGuid().ToString("N")+".log");
            bool chromeSetup=id=="chrome"&&!record.Msi;
            var start=chromeSetup ? ChromeRemoval(check.Executable,record,currentUser) : RemovalCommand(id,check.Executable,record.Msi?record.Key:null,log);
            if((id=="rudesktop"||id=="chrome"&&!chromeSetup)&&!LibraryMaintenance.ExactMsiInstalled(record.Key))throw new IOException("Регистрация Windows Installer не подтверждена; удаление не запускалось");
            if(id=="notepad"||id=="7zip")
            {
                var registered=LibraryMaintenance.Command(record,log);
                if(!Path.GetFullPath(registered.FileName).Equals(Path.GetFullPath(start.FileName),StringComparison.OrdinalIgnoreCase))throw new IOException("Деинсталлятор не соответствует установленной программе");
            }
            if(id!="7zip")SoftwareTrust.Signature(check.Executable,app.Publisher);
            if(chromeSetup)SoftwareTrust.Signature(start.FileName,app.Publisher);
            if(id!="rudesktop"&&id!="chrome"){ToolsDeployment.SafePath(start.FileName);if(!File.Exists(start.FileName))throw new FileNotFoundException("Деинсталлятор не найден");if(id=="notepad")SoftwareTrust.Signature(start.FileName,app.Publisher);}
            progress("Удаляем "+app.Name);int code=RunRemoval(start,progress,id=="anydesk"?(Func<bool>)(()=>
            {
                if(File.Exists(check.Executable)||Registrations(id,currentUser).Count>0)return false;
                using(var service=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\AnyDesk"))return service==null;
            }):null);
            if(!LibraryPlan.Success(code)||LibraryPlan.NeedsReboot(code))return new LibraryInstallResult{ExitCode=code,State=LibraryState.Unknown,Message="Удаление требует проверки"+(LibraryPlan.NeedsReboot(code)?" после перезагрузки":". Код "+code),LogPath=File.Exists(log)?log:""};
            for(int i=0;i<20&&Registrations(id,currentUser).Count>0;i++){LibraryCancellation.Check();Thread.Sleep(150);}
            if(Registrations(id,currentUser).Count>0)throw new IOException("Программа ещё зарегистрирована. Настройки не очищались");
            foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(check.Executable)))using(process)
            {
                try{if(!process.HasExited&&String.Equals(process.MainModule.FileName,check.Executable,StringComparison.OrdinalIgnoreCase))throw new IOException("Процесс программы ещё работает. Настройки не очищались; проверь завершение удаления");}
                catch(System.ComponentModel.Win32Exception){throw new IOException("Не удалось проверить завершение процесса. Настройки не очищались");}
                catch(InvalidOperationException){}
            }
            // Vendor uninstall must complete before any settings are touched.
            if(!currentUser)foreach(string path in MachineSettings(id))DeleteSettings(path,Path.GetDirectoryName(path));
            return new LibraryInstallResult{ExitCode=0,State=LibraryState.Missing,Message=currentUser ? "Программа удалена." : "Программа удалена, общие настройки очищены",LogPath=File.Exists(log)?log:""};
        }

        internal static ProcessStartInfo ChromeRemoval(string installedExecutable, LibraryRegisteredProduct record, bool currentUser)
        {
            string installed=Path.GetDirectoryName(Path.GetFullPath(installedExecutable));
            string setup=Path.GetFullPath(LibraryMaintenance.Command(record, "").FileName);
            string installer=Path.GetDirectoryName(setup), versionDirectory=Path.GetDirectoryName(installer);
            Version version;
            if(!Path.GetFileName(setup).Equals("setup.exe",StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(installer).Equals("Installer",StringComparison.OrdinalIgnoreCase) ||
                !Version.TryParse(Path.GetFileName(versionDirectory),out version) ||
                !String.Equals(Path.GetDirectoryName(versionDirectory),installed,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь деинсталлятора Chrome не совпадает с зарегистрированной установкой.");
            ToolsDeployment.SafePath(setup);
            return new ProcessStartInfo(setup,"--uninstall --force-uninstall"+(currentUser?"":" --system-level"))
                { UseShellExecute=false, WorkingDirectory=installer };
        }
        internal static ProcessStartInfo ServiceRemovalCommand(string id, string installedExecutable, LibraryRegisteredProduct record)
        {
            var app = SoftwareCatalog.Find(id);
            if (!app.IsServicePackage || id == Win10Tweaker.Id || record.Msi ||
                !String.Equals(Path.GetFileName(installedExecutable), app.Exe, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Сценарий удаления для этой регистрации не подтверждён.");
            string directory = Path.GetDirectoryName(Path.GetFullPath(installedExecutable));
            string executable = Path.GetFullPath(LibraryMaintenance.Command(record, "").FileName);
            string fileName = Path.GetFileName(executable);
            if (!String.Equals(Path.GetDirectoryName(executable), directory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Деинсталлятор должен находиться рядом с установленной программой.");
            ToolsDeployment.SafePath(executable);
            string arguments;
            if (id == "startallback" && String.Equals(executable, installedExecutable, StringComparison.OrdinalIgnoreCase))
                arguments = "/uninstall /silent";
            else if (id != "startallback" && Regex.IsMatch(fileName, @"^unins\d{3}\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
            else if ((id == "winrar" || id == "bandicam") && fileName.Equals("uninstall.exe", StringComparison.OrdinalIgnoreCase))
                arguments = "";
            else throw new InvalidDataException("Имя деинсталлятора не соответствует установленной программе.");
            return new ProcessStartInfo(executable, arguments) { UseShellExecute = false, WorkingDirectory = directory };
        }

        internal static LibraryInstallResult RemoveServicePackage(string id, string expectedExecutable, bool currentUser, Action<string> progress)
        {
            var check = SoftwareDetection.Check(id, true, machineOnly: !currentUser, currentUserOnly: currentUser);
            if (check.State != LibraryState.Installed || !String.Equals(check.Executable, expectedExecutable, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Расположение установленной программы изменилось. Повтори проверку.");
            var commands = new List<ProcessStartInfo>();
            foreach (var record in Registrations(id, currentUser))
            {
                Version version;
                if (!Version.TryParse(record.Version, out version) || SoftwareCatalog.Compare(record.Version, check.Version) != 0) continue;
                try { commands.Add(ServiceRemovalCommand(id, check.Executable, record)); }
                catch (IOException) { }
            }
            var start = commands.GroupBy(command => command.FileName, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToArray();
            if (start.Length != 1)
                throw new IOException("Не найден однозначный деинсталлятор установленной версии программы.");

            var app = SoftwareCatalog.Find(id);
            if (id != "startallback") EnsureProgramClosed(check.Executable, app.Name);
            progress("Удаляем " + app.Name);
            int code = LibraryProcess.Run(start[0], progress);
            if (!LibraryPlan.Success(code) || LibraryPlan.NeedsReboot(code))
                return new LibraryInstallResult { ExitCode = code, State = LibraryState.Unknown,
                    Message = LibraryPlan.NeedsReboot(code) ? "Нужна перезагрузка для завершения удаления." : "Деинсталлятор завершился с кодом " + code + "." };
            for (int attempt = 0; attempt < 20 && File.Exists(check.Executable); attempt++)
            {
                LibraryCancellation.Check();
                Thread.Sleep(150);
            }
            if (File.Exists(check.Executable)) throw new IOException("Исполняемый файл ещё на месте. Удаление не подтверждено.");
            var after = SoftwareDetection.Check(id, true);
            return new LibraryInstallResult { ExitCode = 0, State = LibraryState.Missing,
                Message = after.State == LibraryState.Installed ? "Выбранная копия удалена. Обнаружена другая установка."
                    : after.State == LibraryState.Unknown ? "Программа удалена. Осталась неподтверждённая запись в реестре."
                    : "Программа удалена." };
        }

        internal static void EnsureProgramClosed(string executable, string name)
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
            using (process)
            {
                if (process.HasExited) continue;
                try
                {
                    if (String.Equals(process.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Закрой " + name + " перед удалением.");
                }
                catch (InvalidOperationException) { if (!process.HasExited) throw; }
            }
        }

        internal static string[] MachineSettings(string id)
        {
            SoftwareCatalog.Find(id);
            if(id=="anydesk")return new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"AnyDesk")};
            if(id=="rudesktop")return new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),@"ServiceProfiles\LocalService\AppData\Roaming\RuDesktop\config")};
            return new string[0];
        }
        // Some AnyDesk builds remove all installed state but leave their own --remove
        // process resident. End only our job, after absence stays confirmed for two seconds.
        internal static int RunRemoval(ProcessStartInfo start,Action<string> progress,Func<bool> removed)
        {
            if(removed==null)return LibraryProcess.Run(start,progress);
            bool confirmed=false;long absentSince=-1,lastProbe=-1000;var clock=Stopwatch.StartNew();
            Func<bool> stop=()=>
            {
                if(LibraryCancellation.Requested)return true;
                if(clock.ElapsedMilliseconds-lastProbe<500)return false;lastProbe=clock.ElapsedMilliseconds;
                bool absent=false;try{absent=removed();}catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
                if(!absent){absentSince=-1;return false;}
                if(absentSince<0)absentSince=clock.ElapsedMilliseconds;
                if(clock.ElapsedMilliseconds-absentSince<2000)return false;
                confirmed=true;return true;
            };
            try{return LibraryProcess.Run(start,text=>{if(!confirmed)progress(text);},stop);}
            catch(OperationCanceledException)
            {
                if(!confirmed||LibraryCancellation.Requested)throw;
                progress("Удаление подтверждено. Оставшийся процесс деинсталлятора завершён");return 0;
            }
        }
        internal static void DeleteSettings(string path,string allowedParent)
        {
            string full=Path.GetFullPath(path),parent=Path.GetFullPath(allowedParent).TrimEnd('\\')+"\\";
            if(!full.StartsWith(parent,StringComparison.OrdinalIgnoreCase)||full.TrimEnd('\\').Equals(parent.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))throw new IOException("Путь очистки выходит за разрешённую папку");
            if(!Directory.Exists(full))return;ValidateTree(full);DeleteTree(full);
        }
        private static void ValidateTree(string path){ToolsDeployment.SafePath(path);foreach(string f in Directory.GetFiles(path))ToolsDeployment.SafePath(f);foreach(string d in Directory.GetDirectories(path))ValidateTree(d);}
        private static void DeleteTree(string path){ToolsDeployment.SafePath(path);foreach(string d in Directory.GetDirectories(path))DeleteTree(d);foreach(string f in Directory.GetFiles(path)){ToolsDeployment.SafePath(f);File.SetAttributes(f,FileAttributes.Normal);File.Delete(f);}File.SetAttributes(path,FileAttributes.Directory);Directory.Delete(path);}
        internal static void PreserveBackupDirectory(string profile,string store,Action<string> progress)
        {
            string backup=Path.Combine(profile,"backup");if(!Directory.Exists(backup))return;
            ToolsDeployment.SafePath(backup);ToolsDeployment.SafePath(store);Directory.CreateDirectory(store);
            string saved=Path.Combine(store,Guid.NewGuid().ToString("N"));Directory.Move(backup,saved);progress("Несохранённые резервные файлы Notepad++ сохранены: "+saved);
        }
        internal static void PreserveUserDocuments(string id,Action<string> progress)
        {
            SoftwareCatalog.Find(id);if(id!="notepad")return;
            foreach(var process in Process.GetProcessesByName("notepad++"))using(process)if(!process.HasExited)throw new IOException("Закрой Notepad++ перед удалением");
            string store=Path.Combine(ApplicationStorage.DirectoryPath,"UninstallBackups");
            foreach(string root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}.Distinct(StringComparer.OrdinalIgnoreCase))PreserveBackupDirectory(Path.Combine(root,"Notepad++"),store,progress);
        }
        internal static void CleanupUser(string id,Action<string> progress)
        {
            PreserveUserDocuments(id,progress);string roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(id=="chrome"){DeleteSettings(Path.Combine(local,@"Google\Chrome"),Path.Combine(local,"Google"));return;}
            string folder=id=="notepad"?"Notepad++":id=="7zip"?"7-Zip":SoftwareCatalog.Find(id).Folder;
            foreach(string root in new[]{roaming,local}.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string path=Path.Combine(root,folder);
                if(id=="rudesktop")DeleteSettings(Path.Combine(path,"config"),path);else DeleteSettings(path,root);
            }
            if(id=="7zip")using(var user=Registry.CurrentUser.OpenSubKey("Software",true)){if(user!=null)user.DeleteSubKeyTree("7-Zip",false);}
            if(SoftwareCatalog.Find(id).Remote)SoftwarePasswordStore.Forget(id);
        }
    }
    internal static class SoftwarePasswordStore
    {
        internal static void Forget(string id) {SoftwareCatalog.Find(id);string path=ApplicationStorage.FilePath("software-password-"+id+".bin");if(File.Exists(path))File.Delete(path);}

    }
}
