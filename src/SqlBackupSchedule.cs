using System;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ServiceTool
{
    internal sealed class SqlBackupSchedule
    {
        internal const string Action = "sql-backup-schedule";
        private const string CmdHeader = "@echo off\r\nrem BARS SQL backup ";
        private const string ScriptMarker = "# BARS backup script";
        private const string ReadCmdScript =
            "$source=[IO.File]::ReadAllText($env:BARS_BACKUP_CMD,[Text.Encoding]::UTF8);" +
            "$start=$source.IndexOf(([string][char]10)+'" + ScriptMarker + "',[StringComparison]::Ordinal);" +
            "if($start -lt 0){exit 2};& ([ScriptBlock]::Create($source.Substring($start+1)))";
        private const int CreateOrUpdate = 6;
        private static JavaScriptSerializer NewSerializer() { return new JavaScriptSerializer(); }

        public string Server { get; set; }
        public string Database { get; set; }
        public string Source { get; set; }
        public Guid DatabaseId { get; set; }
        public Guid FamilyId { get; set; }
        public string DataFile { get; set; }
        public string Destination { get; set; }
        public int Hour { get; set; }
        public int Minute { get; set; }
        public bool Calendar { get; set; }
        public bool Elevated { get; set; }
        public string Account { get; set; }

        internal string TaskName { get { return "Барс - Резервное копирование - " + FileStem; } }
        internal string CmdPath { get { return Path.Combine(Source, "Bars.Backup." + FileStem + ".cmd"); } }
        internal string FileStem
        {
            get
            {
                var invalid = Path.GetInvalidFileNameChars();
                string display = new string(Database.Select(letter => invalid.Contains(letter) ? '_' : letter).Take(56).ToArray());
                using (var hash = SHA256.Create())
                {
                    byte[] id = hash.ComputeHash(Encoding.UTF8.GetBytes(Server.ToUpperInvariant() + "\n" + Database));
                    return display.TrimEnd('.', ' ') + "-" + BitConverter.ToString(id, 0, 8).Replace("-", "");
                }
            }
        }

        internal void Validate()
        {
            if (String.IsNullOrWhiteSpace(Server) || !BarsSqlDiscovery.LocalInstances().Contains(Server, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("Выбери зарегистрированный локальный экземпляр SQL Server.");
            if (String.IsNullOrWhiteSpace(Database) || Database.Length > 128 || Database.Any(Char.IsControl) ||
                Hour < 0 || Hour > 23 || Minute < 0 || Minute > 59 || String.IsNullOrWhiteSpace(Account) ||
                Account.Length > 256 || Account.Any(Char.IsControl))
                throw new InvalidOperationException("Проверь имя базы, учётную запись Windows и время запуска.");
            Source = LocalFolder(Source);
            Destination = LocalFolder(Destination);
        }

        private static string LocalFolder(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || path.Length < 3 || path[1] != ':' || path[2] != '\\' || path.Any(Char.IsControl))
                throw new InvalidOperationException("Выбери папку на локальном диске.");
            string full = Path.GetFullPath(path);
            if (new DriveInfo(Path.GetPathRoot(full)).DriveType != DriveType.Fixed || !Directory.Exists(full))
                throw new IOException("Локальная папка недоступна: " + full);
            return full;
        }

        private const string IdentitySql = "SELECT r.database_guid, f.physical_name, r.family_guid FROM sys.database_recovery_status r " +
            "JOIN sys.master_files f ON f.database_id = r.database_id WHERE r.database_id = DB_ID(@db) AND f.file_id = 1";

        internal void ReadIdentity()
        {
            var settings = new SqlConnectionStringBuilder { DataSource = Server, InitialCatalog = "master",
                IntegratedSecurity = true, Encrypt = true, TrustServerCertificate = true, ConnectTimeout = 5 };
            using (var connection = new SqlConnection(settings.ConnectionString))
            using (var command = new SqlCommand(IdentitySql, connection) { CommandTimeout = 5 })
            {
                command.Parameters.Add("@db", SqlDbType.NVarChar, 128).Value = Database;
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(2))
                        throw new InvalidOperationException("Не удалось подтвердить идентификатор базы. Проверь доступ к сведениям о базе в SQL Server.");
                    string file = Path.GetFullPath(reader.GetString(1));
                    if (!String.Equals(Path.GetDirectoryName(file).TrimEnd('\\'), Source.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Основной файл базы находится в другой папке. Выбери базу заново.");
                    DatabaseId = reader.GetGuid(0);
                    FamilyId = reader.GetGuid(2);
                    DataFile = file;
                }
            }
        }

        internal DateTime FirstRun(DateTime now)
        {
            var time = now.Date.AddHours(Hour).AddMinutes(Minute);
            return time <= now ? time.AddDays(1) : time;
        }

        internal string Payload()
        {
            return Convert.ToBase64String(Encoding.Unicode.GetBytes(ScriptText()));
        }

        private string ScriptText()
        {
            if (DatabaseId == Guid.Empty || FamilyId == Guid.Empty || String.IsNullOrWhiteSpace(DataFile) || DataFile.Any(Char.IsControl))
                throw new InvalidOperationException("Не подтверждён основной файл или идентификатор базы данных.");
            return "# Полная резервная копия базы данных Барса\r\n" +
                "$server = " + PowerShellValue(Server) + "\r\n" +
                "$db = " + PowerShellValue(Database) + "\r\n" +
                "$folder = " + PowerShellValue(Destination) + "\r\n" +
                "$stem = " + PowerShellValue(FileStem) + "\r\n" +
                "$databaseId = [Guid]'" + DatabaseId.ToString("D") + "'\r\n" +
                "$familyId = [Guid]'" + FamilyId.ToString("D") + "'\r\n" +
                "$dataFile = " + PowerShellValue(DataFile) + "\r\n" +
                "$lockName = " + PowerShellValue("BARS.SqlBackup." + Database) + "\r\n" +
                "$identitySql = '" + IdentitySql + "'\r\n" +
                (Calendar ? "# По календарным датам: отдельный файл за каждый день.\r\n"
                    : "# Ежедневно: семь файлов с перезаписью по дням недели.\r\n") + @"
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$connection = $null
$pending = $null

function Confirm-Database($command) {
    $command.CommandText = $identitySql
    $reader = $command.ExecuteReader()
    try {
        if (!$reader.Read() -or $reader.IsDBNull(0) -or $reader.GetGuid(0) -ne $databaseId -or
            $reader.IsDBNull(2) -or $reader.GetGuid(2) -ne $familyId -or
            ![string]::Equals([IO.Path]::GetFullPath($reader.GetString(1)), $dataFile, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'База или путь к её основному файлу изменились. Проверь базу и создай сценарий заново.'
        }
    } finally { $reader.Dispose() }
}

try {
    if (!(Test-Path -LiteralPath $folder -PathType Container)) { throw 'Backup folder missing' }
    $settings = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $settings['Data Source'] = $server
    $settings['Initial Catalog'] = 'master'
    $settings['Integrated Security'] = $true
    $settings['Encrypt'] = $true
    $settings['TrustServerCertificate'] = $true
    $settings['Connect Timeout'] = 15
    $settings['Pooling'] = $false
    $connection = New-Object System.Data.SqlClient.SqlConnection -ArgumentList ($settings.ToString())
    $connection.Open()
    $command = $connection.CreateCommand()
    $command.CommandText = 'DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource=@lock, @LockMode=N''Exclusive'', @LockOwner=N''Session'', @LockTimeout=0; SELECT @result'
    $command.Parameters.Add('@lock',[Data.SqlDbType]::NVarChar,255).Value = $lockName
    $lock = [int]$command.ExecuteScalar()
    if ($lock -eq -1) { Write-Output 'Резервное копирование этой базы уже выполняется.'; exit 0 }
    if ($lock -lt 0) { throw ('Не удалось заблокировать параллельное копирование. Код SQL: {0}' -f $lock) }
    $command.Parameters.Clear()
    $temporary = [IO.Path]::Combine($folder,('.bars-sql-backup-' + $stem + '.pending'))
    [IO.File]::Delete($temporary)
    $pending = $temporary
    $command.Parameters.Add('@db',[Data.SqlDbType]::NVarChar,128).Value = $db
    Confirm-Database $command
    $command.CommandText = '" + (Calendar ? "SELECT CONVERT(char(8),GETDATE(),112)" : "SELECT DATEPART(weekday,GETDATE())") + @"'
    $slot = $command.ExecuteScalar()
    $final = [IO.Path]::Combine($folder,($stem + '_' + $slot + '.bak'))
    $command.CommandTimeout = 0
    $command.CommandText = 'BACKUP DATABASE @db TO DISK = @file WITH COPY_ONLY, INIT, CHECKSUM'
    $command.Parameters.Add('@file',[Data.SqlDbType]::NVarChar,4000).Value = $pending
    [void]$command.ExecuteNonQuery()
    $command.Parameters.RemoveAt('@file')
    Confirm-Database $command
    if ([IO.File]::Exists($final)) {
        [IO.File]::Replace($pending,$final,[System.Management.Automation.Language.NullString]::Value)
    } else {
        [IO.File]::Move($pending,$final)
    }
    $pending = $null
    $length = (Get-Item -LiteralPath $final).Length
    Write-Output ('{0} | {1} | {2:N2} MiB' -f $db,$final,($length / 1MB))
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.GetBaseException().Message)
    exit 1
} finally {
    try {
        if ($pending) { [IO.File]::Delete($pending) }
    } catch { [Console]::Error.WriteLine($_.Exception.Message) }
    finally { if ($null -ne $connection) { $connection.Dispose() } }
}
";
        }

        private static string PowerShellValue(string value)
        {
            // The validated values cannot contain line breaks, so they cannot end a here-string.
            if (value.IndexOfAny(new[] { (char)39, (char)0x2018, (char)0x2019 }) >= 0) return "@'\r\n" + value + "\r\n'@";
            return "'" + value + "'";
        }

        internal string CmdText()
        {
            return CmdHeader + FileStem.Split('-').Last() + "\r\n" +
                "setlocal DisableDelayedExpansion\r\n" +
                "set \"BARS_BACKUP_CMD=%~f0\"\r\n" +
                "\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -NonInteractive -Command \"" +
                ReadCmdScript + "\"\r\nexit /b %ERRORLEVEL%\r\n\r\n" + ScriptMarker + "\r\n" + ScriptText();
        }

        internal string TaskXml(DateTime now)
        {
            string principal = Elevated ? "Password" : "InteractiveToken";
            string level = Elevated ? "HighestAvailable" : "LeastPrivilege";
            string executable = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            return "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<RegistrationInfo><Description>Ежедневное резервное копирование базы данных Барса</Description></RegistrationInfo>" +
                "<Triggers><CalendarTrigger><StartBoundary>" + FirstRun(now).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) +
                "</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger></Triggers>" +
                "<Principals><Principal id=\"WindowsUser\"><UserId>" + SecurityElement.Escape(Account) +
                "</UserId><LogonType>" + principal + "</LogonType><RunLevel>" + level + "</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>true</StartWhenAvailable>" +
                "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>" +
                "<IdleSettings><Duration>PT10M</Duration><WaitTimeout>PT1H</WaitTimeout>" +
                "<StopOnIdleEnd>true</StopOnIdleEnd><RestartOnIdle>true</RestartOnIdle></IdleSettings>" +
                "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden>" +
                "<RunOnlyIfIdle>true</RunOnlyIfIdle><WakeToRun>true</WakeToRun><ExecutionTimeLimit>PT72H</ExecutionTimeLimit><Priority>7</Priority>" +
                "<RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure></Settings>" +
                "<Actions Context=\"WindowsUser\"><Exec><Command>" + SecurityElement.Escape(executable) +
                "</Command><Arguments>-NoProfile -NonInteractive -EncodedCommand " + Payload() + "</Arguments></Exec></Actions></Task>";
        }

        internal void Save(string password)
        {
            Validate();
            if (Elevated && String.IsNullOrEmpty(password)) throw new InvalidOperationException("Введи пароль Windows.");
            ReadIdentity();
            Persist(Elevated ? (Action)(() =>
            {
                using (var session = LibrarySession.Start())
                {
                    var result = session.ExecuteSystem(Action, NewSerializer().Serialize(this), password, ignored => { });
                    if (!LibraryPlan.Success(result.ExitCode)) throw new InvalidOperationException(result.Message);
                }
            }) : () => Register(TaskName, TaskXml(DateTime.Now), Account, null, false, CreateOrUpdate));
        }

        internal void Persist(Action register)
        {
            using (var gate = new Mutex(false, @"Global\BARS.SqlBackup." + FileStem.Split('-').Last()))
            {
                bool entered;
                try { entered = gate.WaitOne(0); } catch (AbandonedMutexException) { entered = true; }
                if (!entered) throw new InvalidOperationException("Для этой базы уже настраивается расписание.");
                try { PersistCore(register); }
                finally { gate.ReleaseMutex(); }
            }
        }

        private void PersistCore(Action register)
        {
            string command = CmdPath;
            string contents = CmdText();
            byte[] previous = null;
            if (File.Exists(command))
            {
                using (var input = new FileStream(command, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (input.Length > 8192) throw new IOException("В папке базы уже есть файл с таким именем: " + command);
                    using (var memory = new MemoryStream())
                    {
                        input.CopyTo(memory);
                        previous = memory.ToArray();
                    }
                }
            }
            if (previous != null && !Encoding.ASCII.GetString(previous).StartsWith(CmdHeader + FileStem.Split('-').Last() + "\r\n", StringComparison.Ordinal))
                throw new IOException("В папке базы уже есть файл с таким именем: " + command);
            ReplaceFile(command, Encoding.UTF8.GetBytes(contents), previous != null);
            try { register(); }
            catch (Exception registration)
            {
                try
                {
                    if (previous == null) File.Delete(command);
                    else ReplaceFile(command, previous, true);
                }
                catch (Exception cleanup)
                {
                    throw new IOException(registration.GetBaseException().Message +
                        " Также не удалось восстановить состояние файла " + command + ": " + cleanup.Message, registration);
                }
                throw;
            }
        }

        private static void ReplaceFile(string destination, byte[] contents, bool exists)
        {
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(contents, 0, contents.Length);
                if (exists) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static LibraryInstallResult RegisterElevated(string data, string password)
        {
            var plan = NewSerializer().Deserialize<SqlBackupSchedule>(data);
            if (plan == null || !plan.Elevated || String.IsNullOrEmpty(password))
                throw new InvalidDataException("Не указана учётная запись для задачи.");
            plan.Validate();
            Register(plan.TaskName, plan.TaskXml(DateTime.Now), plan.Account, password, true, CreateOrUpdate);
            return new LibraryInstallResult { ExitCode = 0, Message = "Ежедневная задача создана." };
        }

        internal static void Register(string name, string xml, string account, string password, bool elevated, int flags)
        {
            object service = null, folder = null, task = null;
            try
            {
                var serviceType = Type.GetTypeFromProgID("Schedule.Service", true);
                service = Activator.CreateInstance(serviceType);
                Invoke(service, "Connect", null, null, null, null);
                folder = Invoke(service, "GetFolder", "\\");
                task = Invoke(folder, "RegisterTask", name, xml, flags, account, password, elevated ? 1 : 3, null);
            }
            finally
            {
                foreach (var item in new[] { task, folder, service })
                    if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
            }
        }

        private static object Invoke(object target, string name, params object[] args)
        {
            return target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args, CultureInfo.InvariantCulture);
        }

        internal static string CurrentAccount()
        {
            using (var identity = WindowsIdentity.GetCurrent()) return identity.Name;
        }
    }
}
