using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ServiceTool
{
    public static class ServiceManagement
    {
        public const int RollbackFailed = 1003; // ERROR_CAN_NOT_COMPLETE; startup rollback needs manual verification.
        [DllImport("advapi32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteService(IntPtr service);
        private const string DkLinkMarkServiceName = "DKLinkMark";
        private const int ServiceDoesNotExist = 1060;
        private const int InvalidParameter = 87;
        private const int Timeout = 1460;
        private const int WaitMilliseconds = 30000;
        internal const int RestartStopFailure = 0x10000, RestartStartFailure = 0x20000;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal sealed class ManagementRequest
        {
            public string ServiceName, Action, Mode;
        }

        internal sealed class StartupConfiguration
        {
            public uint StartType;
            public bool Delayed;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceStatus
        {
            public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode;
            public uint ServiceSpecificExitCode, CheckPoint, WaitHint;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceStatusProcess
        {
            public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode;
            public uint ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QueryServiceConfigData
        {
            public uint ServiceType, StartType, ErrorControl;
            public IntPtr BinaryPath, LoadOrderGroup;
            public uint TagId;
            public IntPtr Dependencies, StartName, DisplayName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenSCManager(string machine, string database, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenService(IntPtr scm, string name, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateService(IntPtr scm, string name, string displayName, uint access,
            uint type, uint startType, uint errorControl, string binaryPath, string group, IntPtr tag,
            string dependencies, string account, string password);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool StartService(IntPtr service, uint argumentCount, IntPtr arguments);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr service, uint control, out ServiceStatus status);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatusEx(IntPtr service, int level,
            out ServiceStatusProcess status, uint size, out uint needed);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryServiceConfig(IntPtr service, IntPtr config, uint size, out uint needed);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryServiceConfig2(IntPtr service, uint level, out int info, uint size, out uint needed);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ChangeServiceConfig(IntPtr service, uint serviceType, uint startType,
            uint errorControl, string binaryPath, string group, IntPtr tag, string dependencies,
            string account, string password, string displayName);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ChangeServiceConfig2(IntPtr service, uint level, ref int info);

        public static ProcessStartInfo BuildHelperStartInfo(string helperExe, string serviceName, string action, string mode)
        {
            ValidateRequest(serviceName, action, mode);
            string path = ExecutablePaths.Normalize(helperExe);
            if (!String.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Выбери исполняемый файл утилиты.", "helperExe");
            if (!File.Exists(path)) throw new FileNotFoundException("Исполняемый файл утилиты не найден.", path);
            return new ProcessStartInfo
            {
                FileName = path,
                Arguments = "--manage-service " + action + " " + Convert.ToBase64String(StrictUtf8.GetBytes(serviceName)) + " " + mode,
                WorkingDirectory = Path.GetDirectoryName(path),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
        }

        // Program.Main dispatches here only when the first argument is --manage-service.
        // The helper communicates through its exit code; it creates no logs or result files.
        public static int RunHelper(string[] args)
        {
            ManagementRequest request;
            if (!TryParseRequest(args, out request)) return InvalidParameter;
            try
            {
                Execute(request.ServiceName, request.Action, request.Mode);
                return 0;
            }
            catch (Win32Exception ex) { return ex.NativeErrorCode > 0 ? ex.NativeErrorCode : 1; }
            catch (UnauthorizedAccessException) { return 5; }
            catch (System.Security.SecurityException) { return 5; }
            catch (ArgumentException) { return InvalidParameter; }
            catch (Exception) { return 1; }
        }

        internal static bool TryParseRequest(string[] args, out ManagementRequest request)
        {
            request = null;
            if (args == null || args.Length != 4 || args[0] != "--manage-service" ||
                String.IsNullOrEmpty(args[2]) || args[2].Length > 2048) return false;
            try
            {
                byte[] bytes = Convert.FromBase64String(args[2]);
                // Reject whitespace and noncanonical encodings accepted by FromBase64String.
                if (Convert.ToBase64String(bytes) != args[2]) return false;
                string name = StrictUtf8.GetString(bytes);
                ValidateRequest(name, args[1], args[3]);
                request = new ManagementRequest { ServiceName = name, Action = args[1], Mode = args[3] };
                return true;
            }
            catch (ArgumentException) { return false; }
            catch (FormatException) { return false; }
        }

        private static void ValidateRequest(string serviceName, string action, string mode)
        {
            if(action=="prepare-http"&&mode=="none")
            {
                if(String.IsNullOrWhiteSpace(serviceName)||!HttpServiceConfiguration.IsAbsolute(serviceName)||
                    !String.Equals(Path.GetFileName(serviceName),"HttpService.exe",StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Укажи полный путь к HttpService.exe.");
                ExecutablePaths.Normalize(serviceName);
                return;
            }
            if (String.IsNullOrWhiteSpace(serviceName) || serviceName.Length > 256)
                throw new ArgumentException("Некорректное системное имя службы.", "serviceName");
            foreach (char ch in serviceName)
                if (ch < 32 || ch == '/' || ch == '\\')
                    throw new ArgumentException("Некорректное системное имя службы.", "serviceName");
            StrictUtf8.GetByteCount(serviceName);
            if(action=="delete-matching" || action=="restart-matching" || action=="start-matching"){DecodeExpectedExecutable(mode);return;}
            if ((action == "start" || action == "stop" || action == "delete") && mode == "none") return;
            if (action == "startup" && (mode == "auto" || mode == "auto-delayed" || mode == "manual" || mode == "disabled")) return;
            throw new ArgumentException("Недопустимое действие или режим запуска службы.");
        }

        // Called only by the explicitly elevated helper, never during catalog reads or UI rendering.
        public static void Execute(string serviceName, string action, string mode)
        {
            ValidateRequest(serviceName, action, mode);
            if(action=="prepare-http")
            {
                HttpServiceConfiguration.Prepare(serviceName);
                return;
            }
            IntPtr scm = OpenSCManager(null, null, 0x0001);
            if (scm == IntPtr.Zero) throw NativeError();
            IntPtr service = IntPtr.Zero;
            try
            {
                uint access = action == "startup" ? 0x0001u | 0x0002u :
                    0x0004u | (action == "start" ? 0x0010u|0x0001u : 0x0020u) |
                    (action=="delete"?0x00010000u:action=="delete-matching"?0x00010000u|0x0001u:0u);
                if (action == "start-matching") access = 0x0001u | 0x0004u | 0x0010u;
                if (action == "restart-matching") access = 0x0001u | 0x0004u | 0x0010u | 0x0020u;
                service = OpenService(scm, serviceName, access);
                if (service == IntPtr.Zero) throw NativeError();
                if (action == "startup")
                {
                    StartupConfiguration before = ReadStartup(service);
                    var desired = new StartupConfiguration
                    {
                        StartType = mode == "manual" ? 3u : mode == "disabled" ? 4u : 2u,
                        Delayed = mode == "auto-delayed"
                    };
                    ApplyStartupChange(before, desired,
                        delegate(uint value) { WriteStartType(service, value); },
                        delegate(bool value) { WriteDelayed(service, value); },
                        delegate { return ReadStartup(service); });
                }
                else if (action == "start-matching")
                {
                    if (!ExecutablePaths.Matches(ReadBinaryPath(service), DecodeExpectedExecutable(mode))) throw new Win32Exception(1061);
                    ChangeRunningState(service, true, false);
                }
                else if (action == "restart-matching")
                {
                    string expected = DecodeExpectedExecutable(mode);
                    if (!ExecutablePaths.Matches(ReadBinaryPath(service), expected)) throw new Win32Exception(1061);
                    var state = ReadStatus(service);
                    if (state.CurrentState != 4 || (state.ControlsAccepted & 1) == 0)
                        throw new Win32Exception(1061);
                    if (ReadStartup(service).StartType == 4) throw new Win32Exception(1058);
                    RestartRunningService(start => ChangeRunningState(service, start, false));
                }
                else
                {
                    if(action=="delete-matching")
                        VerifyRemovalExecutable(ReadBinaryPath(service),DecodeExpectedExecutable(mode));
                    ChangeRunningState(service, action == "start");
                    if(action=="delete-matching")
                        VerifyRemovalExecutable(ReadBinaryPath(service),DecodeExpectedExecutable(mode));
                    if((action=="delete"||action=="delete-matching")&&!DeleteService(service))throw NativeError();
                }
            }
            finally
            {
                if (service != IntPtr.Zero) CloseServiceHandle(service);
                CloseServiceHandle(scm);
            }
        }

        internal static void RegisterDkLinkMark(ServiceInstallProfile profile, string password)
        {
            string path = ServiceInstallProfile.NormalizeExecutable(profile.ExecutablePath);
            if (!ServiceInstallProfile.IsDkLinkMark(path))
                throw new ArgumentException("Выбери DKLinkMark.exe.");
            string directory = Path.GetDirectoryName(path);
            foreach (string file in new[] { path, Path.Combine(directory, "DKLinkMark.dll"),
                Path.Combine(directory, "DKLinkMark.runtimeconfig.json") })
            {
                if (!File.Exists(file))
                    throw new FileNotFoundException("В комплекте DKLinkMark отсутствует файл " + Path.GetFileName(file) + ".", file);
            }
            string account = DkLinkMarkAccount(profile.Account, profile.UserName);
            if (profile.Account == InstallAccountKind.User && String.IsNullOrEmpty(password))
                throw new ArgumentException("Введи пароль учётной записи Windows.");
            if (profile.Account != InstallAccountKind.User) password = null;

            IntPtr scm = OpenSCManager(null, null, 0x0001u | 0x0002u);
            if (scm == IntPtr.Zero) throw NativeError();
            IntPtr service = IntPtr.Zero;
            try
            {
                // Register as demand-start until the remaining settings can be applied.
                const uint queryAndChangeConfigAndDelete = 0x0001u | 0x0002u | 0x00010000u;
                const uint ownProcess = 0x10, demandStart = 3, autoStart = 2, normalError = 1;
                service = CreateService(scm, DkLinkMarkServiceName, DkLinkMarkServiceName, queryAndChangeConfigAndDelete,
                    ownProcess, demandStart, normalError, "\"" + path + "\"", null, IntPtr.Zero, null, account, password);
                if (service == IntPtr.Zero) throw NativeError();
                try
                {
                    WriteStartType(service, autoStart);
                    WriteDelayed(service, true);
                    StartupConfiguration current = ReadStartup(service);
                    if (current.StartType != autoStart || !current.Delayed)
                        throw new InvalidOperationException("Windows не подтвердила отложенный автозапуск DKLinkMark.");
                }
                catch (Exception error)
                {
                    if (!DeleteService(service))
                        throw new InvalidOperationException("Не удалось откатить новую регистрацию DKLinkMark. " +
                            NativeError().Message, error);
                    throw;
                }
            }
            finally
            {
                if (service != IntPtr.Zero) CloseServiceHandle(service);
                CloseServiceHandle(scm);
            }
        }

        internal static string DkLinkMarkAccount(InstallAccountKind account, string userName)
        {
            switch (account)
            {
                case InstallAccountKind.LocalSystem: return null;
                case InstallAccountKind.LocalService: return @"NT AUTHORITY\LocalService";
                case InstallAccountKind.NetworkService: return @"NT AUTHORITY\NetworkService";
                case InstallAccountKind.User: return userName;
                default: throw new ArgumentOutOfRangeException("account");
            }
        }

        internal static void RemoveDkLinkMark(string executable)
        {
            if (!ServiceInstallProfile.IsDkLinkMark(executable)) throw new ArgumentException("Выбери DKLinkMark.exe.");
            try { Execute(DkLinkMarkServiceName, "delete-matching", EncodeExpectedExecutable(executable)); }
            catch (Win32Exception error) { if (error.NativeErrorCode != ServiceDoesNotExist) throw; }
        }

        internal enum RunningStep { Done, Wait, Start, Stop, Invalid }

        internal static RunningStep NextRunningStep(uint state, bool start, bool commandSent)
        {
            if (state == (start ? 4u : 1u)) return RunningStep.Done;
            if (state == 2 || state == 3 || state == 5 || state == 6) return RunningStep.Wait;
            if (commandSent) return RunningStep.Wait;
            if (start) return state == 1 ? RunningStep.Start : RunningStep.Invalid;
            return state == 4 || state == 7 ? RunningStep.Stop : RunningStep.Invalid;
        }

        internal static void RestartRunningService(Action<bool> changeState)
        {
            try { changeState(false); }
            catch (Win32Exception error) { throw new Win32Exception(RestartStopFailure | (error.NativeErrorCode & 0xffff)); }
            try { changeState(true); }
            catch (Win32Exception error) { throw new Win32Exception(RestartStartFailure | (error.NativeErrorCode & 0xffff)); }
        }

        private static void ChangeRunningState(IntPtr service, bool start, bool prepareConfiguration = true)
        {
            var clock = Stopwatch.StartNew();
            bool commandSent = false;
            while (true)
            {
                ServiceStatusProcess state = ReadStatus(service);
                if (start && state.CurrentState == 2) commandSent = true;
                if (start && commandSent && state.CurrentState == 1)
                    throw new Win32Exception(state.Win32ExitCode != 0 ? checked((int)state.Win32ExitCode) : 1067);
                RunningStep next = NextRunningStep(state.CurrentState, start, commandSent);
                if (next == RunningStep.Done) return;
                if (clock.ElapsedMilliseconds >= WaitMilliseconds) throw new Win32Exception(Timeout);
                if (next == RunningStep.Invalid) throw new Win32Exception(1061);
                if (next == RunningStep.Start)
                {
                    if (prepareConfiguration) PrepareServiceConfiguration(service);
                    if (!StartService(service, 0, IntPtr.Zero))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != 1056) throw new Win32Exception(error);
                    }
                    commandSent = true;
                }
                else if (next == RunningStep.Stop)
                {
                    ServiceStatus ignored;
                    // No dependent service enumeration or recursive stop: SCM returns 1051 if blocked.
                    if (!ControlService(service, 1, out ignored))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != 1062) throw new Win32Exception(error);
                    }
                    commandSent = true;
                }
                long remaining = WaitMilliseconds - clock.ElapsedMilliseconds;
                if (remaining > 0) Thread.Sleep((int)Math.Min(250, remaining));
            }
        }

        private static ServiceStatusProcess ReadStatus(IntPtr service)
        {
            ServiceStatusProcess status;
            uint needed;
            if (!QueryServiceStatusEx(service, 0, out status,
                (uint)Marshal.SizeOf(typeof(ServiceStatusProcess)), out needed)) throw NativeError();
            return status;
        }

        private static StartupConfiguration ReadStartup(IntPtr service)
        {
            uint needed;
            if (!QueryServiceConfig(service, IntPtr.Zero, 0, out needed) && Marshal.GetLastWin32Error() != 122)
                throw NativeError();
            if (needed == 0 || needed > 8192) throw new Win32Exception(InvalidParameter);
            IntPtr buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!QueryServiceConfig(service, buffer, needed, out needed)) throw NativeError();
                var config = (QueryServiceConfigData)Marshal.PtrToStructure(buffer, typeof(QueryServiceConfigData));
                int delayed;
                if (!QueryServiceConfig2(service, 3, out delayed, 4, out needed)) throw NativeError();
                return new StartupConfiguration { StartType = config.StartType, Delayed = delayed != 0 };
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static void PrepareServiceConfiguration(IntPtr service)
        {
            string executable;
            if(ExecutablePaths.TryGetExecutable(ReadBinaryPath(service),out executable))
                HttpServiceConfiguration.Prepare(executable);
        }

        internal static string EncodeExpectedExecutable(string executable)
        {
            if(String.IsNullOrWhiteSpace(executable)||!HttpServiceConfiguration.IsAbsolute(executable))
                throw new ArgumentException("Укажи полный путь к EXE.");
            return Convert.ToBase64String(StrictUtf8.GetBytes(ExecutablePaths.Normalize(executable)));
        }

        private static string DecodeExpectedExecutable(string encoded)
        {
            if(String.IsNullOrEmpty(encoded)||encoded.Length>65536)throw new ArgumentException("Некорректный путь удаления.");
            byte[] bytes=Convert.FromBase64String(encoded);
            if(Convert.ToBase64String(bytes)!=encoded)throw new ArgumentException("Некорректное кодирование пути удаления.");
            string executable=StrictUtf8.GetString(bytes);
            if(!HttpServiceConfiguration.IsAbsolute(executable))throw new ArgumentException("Укажи полный путь к EXE.");
            return ExecutablePaths.Normalize(executable);
        }

        internal static void VerifyRemovalExecutable(string registered,string expected)
        {
            if(!ExecutablePaths.Matches(registered,expected))
                throw new InvalidOperationException("Путь службы изменился после подтверждения. Удаление остановлено.");
        }

        private static string ReadBinaryPath(IntPtr service)
        {
            uint needed;
            if(!QueryServiceConfig(service,IntPtr.Zero,0,out needed)&&Marshal.GetLastWin32Error()!=122)
                throw NativeError();
            if(needed==0||needed>8192)throw new Win32Exception(InvalidParameter);
            IntPtr buffer=Marshal.AllocHGlobal((int)needed);
            try
            {
                if(!QueryServiceConfig(service,buffer,needed,out needed))throw NativeError();
                var config=(QueryServiceConfigData)Marshal.PtrToStructure(buffer,typeof(QueryServiceConfigData));
                return Marshal.PtrToStringUni(config.BinaryPath);
            }
            finally{Marshal.FreeHGlobal(buffer);}
        }

        private static void WriteStartType(IntPtr service, uint startType)
        {
            const uint noChange = 0xffffffff;
            if (!ChangeServiceConfig(service, noChange, startType, noChange,
                null, null, IntPtr.Zero, null, null, null, null)) throw NativeError();
        }

        private static void WriteDelayed(IntPtr service, bool delayed)
        {
            int flag = delayed ? 1 : 0;
            if (!ChangeServiceConfig2(service, 3, ref flag)) throw NativeError();
        }

        // Kept independent of native APIs so rollback behavior can be verified without changing Windows services.
        internal static void ApplyStartupChange(StartupConfiguration before, StartupConfiguration desired,
            Action<uint> writeStart, Action<bool> writeDelayed, Func<StartupConfiguration> readCurrent)
        {
            bool typeChanged = before.StartType != desired.StartType;
            if (typeChanged) writeStart(desired.StartType);
            if (before.Delayed == desired.Delayed) return;
            try { writeDelayed(desired.Delayed); }
            catch (Win32Exception)
            {
                if (!typeChanged) throw;
                bool rollbackOk = true;
                try { writeStart(before.StartType); } catch (Win32Exception) { rollbackOk = false; }
                try { writeDelayed(before.Delayed); } catch (Win32Exception) { rollbackOk = false; }
                if (!rollbackOk)
                {
                    try
                    {
                        StartupConfiguration current = readCurrent();
                        rollbackOk = current.StartType == before.StartType && current.Delayed == before.Delayed;
                    }
                    catch (Win32Exception) { rollbackOk = false; }
                }
                if (!rollbackOk) throw new Win32Exception(RollbackFailed);
                throw;
            }
        }

        private static Win32Exception NativeError()
        {
            return new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
