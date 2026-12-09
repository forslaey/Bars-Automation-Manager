using System;
using System.Data.SqlClient;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;

namespace ServiceTool
{
    internal static class SqlBackupScheduleTests
    {
        private static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        private static int Main(string[] args)
        {
            string root = Path.Combine(args.Length > 0 ? args[0] : Path.GetTempPath(), "Bars.SqlBackup." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                bool live = args.Length > 1;
                var plan = new SqlBackupSchedule { Server = live ? args[1] : @"TEST\SQL", Database = "BarsBackup_" + Path.GetFileName(root).Split('.').Last(),
                    Source = root, Destination = root, Hour = 23, Minute = 5, Account = SqlBackupSchedule.CurrentAccount(),
                    DatabaseId = Guid.NewGuid(), FamilyId = Guid.NewGuid(), DataFile = Path.Combine(root, "lab.mdf") };
                CheckPlans(plan);
                if (live) CheckLive(plan, Console.ReadLine());
                Console.WriteLine("PASS: 2 scenarios x 2 Windows modes, CMD rollback and daily task definition" +
                    (live ? ", Windows registration and SQL backup files in the lab." : "."));
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.GetBaseException().Message);
                return 1;
            }
            finally { Directory.Delete(root, true); }
        }

        private static void CheckPlans(SqlBackupSchedule plan)
        {
            var now = new DateTime(2026, 12, 9, 23, 6, 0);
            Check(plan.FirstRun(now) == now.Date.AddDays(1).AddHours(23).AddMinutes(5), "First run must be in the future");
            foreach (bool calendar in new[] { false, true })
            foreach (bool elevated in new[] { false, true })
            {
                plan.Calendar = calendar;
                plan.Elevated = elevated;
                var xml = new XmlDocument();
                xml.LoadXml(plan.TaskXml(now));
                Check(Value(xml, "DaysInterval") == "1", "Task must use a daily trigger");
                CheckTaskSettings(xml);
                Check(Value(xml, "LogonType") == (elevated ? "Password" : "InteractiveToken") &&
                    Value(xml, "RunLevel") == (elevated ? "HighestAvailable" : "LeastPrivilege"), "Wrong Windows run mode");
                string cmd = plan.CmdText();
                string payload = plan.Payload();
                string sql = Encoding.Unicode.GetString(Convert.FromBase64String(payload));
                Check(cmd.EndsWith(sql, StringComparison.Ordinal) && Value(xml, "Arguments").EndsWith(payload, StringComparison.Ordinal),
                    "Manual CMD and the scheduler must use the same backup logic");
                Check(cmd.Contains("$db = '" + plan.Database + "'") && cmd.Contains("$folder = '" + plan.Destination + "'") &&
                    !cmd.Contains("-EncodedCommand") && cmd.Split('\n').Max(line => line.Length) < 8191,
                    "CMD shows parameters and SQL in plain text");
                Check(sql.Contains(calendar ? "GETDATE(),112" : "DATEPART(weekday,GETDATE())") &&
                    sql.Contains("['Integrated Security'] = $true") && sql.Contains("BACKUP DATABASE @db TO DISK = @file"),
                    "The plan must compute the right filename and use Windows authentication and SQL parameters");
                try
                {
                    plan.Persist(() => { throw new IOException("test"); });
                    throw new InvalidOperationException("Registration rejection must reach the caller");
                }
                catch (IOException error) { Check(error.Message == "test", "Wrong rollback error"); }
                Check(!File.Exists(plan.CmdPath), "Registration rejection left a CMD");
            }

            plan.Persist(() => { });
            string saved = File.ReadAllText(plan.CmdPath);
            plan.Calendar = !plan.Calendar;
            try { plan.Persist(() => { throw new IOException("test"); }); }
            catch (IOException) { }
            Check(File.ReadAllText(plan.CmdPath) == saved, "Existing CMD was not restored");
            File.Delete(plan.CmdPath);
        }

        private static void CheckTaskSettings(XmlDocument xml)
        {
            foreach (string name in new[] { "DisallowStartIfOnBatteries", "WakeToRun", "AllowStartOnDemand",
                "StartWhenAvailable", "RunOnlyIfIdle", "StopOnIdleEnd", "RestartOnIdle", "AllowHardTerminate" })
                Check(Value(xml, name) == "true", name + " must be enabled");
            foreach (string name in new[] { "RunOnlyIfNetworkAvailable", "StopIfGoingOnBatteries" })
                Check(Value(xml, name) == "false", name + " must be disabled");
            Check(Value(xml, "Duration") == "PT10M" && Value(xml, "WaitTimeout") == "PT1H",
                "Set 10 minutes of idle time and one hour of waiting");
            Check(Value(xml, "Interval") == "PT1M" && Value(xml, "Count") == "3",
                "Set one-minute retries, three attempts");
            Check(XmlConvert.ToTimeSpan(Value(xml, "ExecutionTimeLimit")) == TimeSpan.FromDays(3) &&
                Value(xml, "MultipleInstancesPolicy") == "IgnoreNew" &&
                xml.SelectSingleNode("//*[local-name()='DeleteExpiredTaskAfter']") == null,
                "Task must have a three-day limit, avoid overlap, and stay registered");
        }

        private static string Value(XmlDocument doc, string name)
        {
            return doc.SelectSingleNode("//*[local-name()='" + name + "']").InnerText;
        }

        private static void CheckLive(SqlBackupSchedule plan, string password)
        {
            Check(!String.IsNullOrEmpty(password), "Lab task password unavailable");
            var settings = new SqlConnectionStringBuilder { DataSource = plan.Server, InitialCatalog = "master",
                IntegratedSecurity = true, TrustServerCertificate = true };
            plan.Validate();
            var clock = DateTime.Now.AddMinutes(20);
            plan.Hour = clock.Hour;
            plan.Minute = clock.Minute;
            using (var connection = new SqlConnection(settings.ConnectionString))
            {
                connection.Open();
                string path = plan.Source.Replace("'", "''");
                Sql(connection, "CREATE DATABASE [" + plan.Database + "] ON (NAME='LabData', FILENAME=N'" +
                    Path.Combine(path, "lab.mdf") + "') LOG ON (NAME='LabLog', FILENAME=N'" + Path.Combine(path, "lab.ldf") + "')");
                try
                {
                    plan.ReadIdentity();
                    foreach (bool calendar in new[] { false, true })
                    foreach (bool elevated in new[] { false, true })
                    {
                        plan.Calendar = calendar;
                        plan.Elevated = elevated;
                        plan.Persist(() => SqlBackupSchedule.Register(plan.TaskName, plan.TaskXml(DateTime.Now), plan.Account,
                            elevated ? password : null, elevated, 6));
                        var service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
                        Com(service, "Connect", BindingFlags.InvokeMethod, null, null, null, null);
                        var folder = Com(service, "GetFolder", BindingFlags.InvokeMethod, "\\");
                        var scheduled = Com(folder, "GetTask", BindingFlags.InvokeMethod, plan.TaskName);
                        var xml = new XmlDocument();
                        xml.LoadXml((string)Com(scheduled, "Xml", BindingFlags.GetProperty));
                        CheckTaskSettings(xml);
                        Check(Value(xml, "LogonType") == (elevated ? "Password" : "InteractiveToken") &&
                            Value(xml, "DaysInterval") == "1", "Windows registered a different mode");
                        string slot = Convert.ToString(Sql(connection, calendar
                            ? "SELECT CONVERT(char(8),GETDATE(),112)" : "SELECT DATEPART(weekday,GETDATE())"));
                        string backup = Path.Combine(plan.Destination, plan.FileStem + "_" + slot + ".bak");
                        if (elevated)
                        {
                            // Also cover replacement of the copy made by the preceding interactive case.
                            DateTime previous = File.GetLastWriteTimeUtc(backup);
                            Com(scheduled, "RunEx", BindingFlags.InvokeMethod, null, 2, 0, null);
                            DateTime deadline = DateTime.UtcNow.AddSeconds(60);
                            while (File.GetLastWriteTimeUtc(backup) <= previous && DateTime.UtcNow < deadline)
                                System.Threading.Thread.Sleep(150);
                            Check(File.GetLastWriteTimeUtc(backup) > previous, "Scheduled execution did not replace the existing backup (Windows result " +
                                Com(scheduled, "LastTaskResult", BindingFlags.GetProperty) + ")");
                        }
                        else
                            Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /s /c \"\"" + plan.CmdPath + "\"\"");
                        Check(File.Exists(backup) && new FileInfo(backup).Length > 0, "Backup file was not created");
                        Sql(connection, "RESTORE VERIFYONLY FROM DISK = N'" + backup.Replace("'", "''") + "' WITH CHECKSUM");
                        Console.WriteLine("PASS lab " + (calendar ? "calendar" : "weekly") + "/" +
                            (elevated ? "highest" : "interactive") + ": SQL backup and restore verification.");
                    }
                }
                finally
                {
                    try { Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/delete /tn \"" + plan.TaskName + "\" /f"); }
                    finally { Sql(connection, "DROP DATABASE [" + plan.Database + "]"); }
                }
            }
        }

        private static object Com(object instance, string member, BindingFlags flags, params object[] args)
        {
            return instance.GetType().InvokeMember(member, flags, null, instance, args);
        }

        private static object Sql(SqlConnection connection, string query)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = query;
                return command.ExecuteScalar();
            }
        }

        private static string Run(string file, string arguments)
        {
            var start = new ProcessStartInfo(file, arguments) { UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.Unicode };
            if (!file.EndsWith("schtasks.exe", StringComparison.OrdinalIgnoreCase)) start.StandardOutputEncoding = null;
            using (var process = Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000)) { process.Kill(); throw new TimeoutException("Lab command timed out: " + file); }
                if (process.ExitCode != 0) throw new InvalidOperationException(error.Result + " (" + process.ExitCode + ")");
                return output.Result;
            }
        }
    }
}
