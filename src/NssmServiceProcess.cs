using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ServiceTool
{
    internal sealed class NssmAccessDeniedException : UnauthorizedAccessException
    {
        internal NssmAccessDeniedException(string message) : base(message) { }
    }

    internal static class NssmServiceProcess
    {
        internal static bool IsWrapper(string executable)
        {
            return String.Equals(Path.GetFileName(executable), "nssm.exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ReadApplication(string service)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service + @"\Parameters"))
            {
                var value = key == null ? null : key.GetValue("Application") as string;
                if (String.IsNullOrWhiteSpace(value)) return null;
                value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                if (!Path.IsPathRooted(value)) return null;
                return Path.GetFullPath(value);
            }
        }

        internal static List<uint> FindChildren(uint parentId, string executable)
        {
            var result = new List<uint>();
            if (executable == null) return result;
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == new IntPtr(-1)) throw new Win32Exception();
            try
            {
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                if (!Process32First(snapshot, ref entry)) throw new Win32Exception();
                IntPtr parent = OpenForQuery(parentId, "NSSM");
                if (parent == IntPtr.Zero) return result;
                try
                {
                    long started, exited, kernel, user;
                    if (!GetProcessTimes(parent, out started, out exited, out kernel, out user))
                        throw QueryFailure("время запуска NSSM", parentId);
                    if (exited != 0) return result;

                    do
                    {
                        if (entry.ParentId != parentId || !String.Equals(entry.FileName,
                            Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase)) continue;
                        IntPtr child = OpenForQuery(entry.ProcessId, "дочернего процесса NSSM");
                        if (child == IntPtr.Zero) continue;
                        try
                        {
                            long childStarted;
                            if (!GetProcessTimes(child, out childStarted, out exited, out kernel, out user))
                                throw QueryFailure("время запуска дочернего процесса NSSM", entry.ProcessId);
                            if (exited != 0 || childStarted < started) continue;
                            var path = new StringBuilder(32768);
                            int length = path.Capacity;
                            if (!QueryFullProcessImageName(child, 0, path, ref length))
                                throw QueryFailure("путь дочернего процесса NSSM", entry.ProcessId);
                            if (String.Equals(path.ToString(), executable, StringComparison.OrdinalIgnoreCase))
                                result.Add(entry.ProcessId);
                        }
                        finally { CloseHandle(child); }
                    } while (Process32Next(snapshot, ref entry));
                    int error = Marshal.GetLastWin32Error();
                    if (error != 18) throw new Win32Exception(error);

                    if (!GetProcessTimes(parent, out started, out exited, out kernel, out user))
                        throw QueryFailure("состояние NSSM", parentId);
                    if (exited != 0) result.Clear();
                }
                finally { CloseHandle(parent); }
            }
            finally { CloseHandle(snapshot); }
            return result;
        }

        private static IntPtr OpenForQuery(uint pid, string process)
        {
            const uint queryLimitedInformation = 0x1000;
            IntPtr handle = OpenProcess(queryLimitedInformation, false, pid);
            if (handle != IntPtr.Zero) return handle;
            int error = Marshal.GetLastWin32Error();
            if (error == 87) return IntPtr.Zero; // PID disappeared after the snapshot.
            throw QueryFailure("данные " + process, pid, error);
        }

        private static Exception QueryFailure(string field, uint pid)
        {
            int error = Marshal.GetLastWin32Error();
            return QueryFailure(field, pid, error);
        }

        private static Exception QueryFailure(string field, uint pid, int error)
        {
            string message = "Не удалось прочитать " + field + " (PID " + pid + "). " +
                new Win32Exception(error).Message;
            return error == 5 ? (Exception)new NssmAccessDeniedException(message) : new IOException(message);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint rights, bool inherit, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit,
            out long kernel, out long user);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            internal uint Size, Usage, ProcessId;
            internal UIntPtr DefaultHeap;
            internal uint ModuleId, Threads, ParentId;
            internal int Priority;
            internal uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            internal string FileName;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
        private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
        private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
