using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal static class TestDesktopRunner
{
    private const uint DesktopCreateWindow = 0x0002;
    private const uint StartfUseStdHandles = 0x0100;
    private const uint CreateNoWindow = 0x08000000;
    private const uint WaitTimeout = 0x0102;
    private const int TimeoutExitCode = 124;

    private static int Main(string[] args)
    {
        try
        {
            string executable = Path.GetFullPath(args[0]);
            uint timeout = UInt32.Parse(args[1], CultureInfo.InvariantCulture);
            return Run(executable, timeout, BuildCommandLine(executable, args));
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 125;
        }
    }

    private static StringBuilder BuildCommandLine(string executable, string[] arguments)
    {
        if (arguments.Length == 2) return null;

        var commandLine = new StringBuilder();
        AppendArgument(commandLine, executable);
        for (int i = 2; i < arguments.Length; i++)
        {
            commandLine.Append(' ');
            AppendArgument(commandLine, arguments[i]);
        }
        return commandLine;
    }

    private static void AppendArgument(StringBuilder commandLine, string argument)
    {
        commandLine.Append('"');
        int backslashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            if (character == '"') backslashes = 2 * backslashes + 1;
            commandLine.Append('\\', backslashes).Append(character);
            backslashes = 0;
        }
        commandLine.Append('\\', 2 * backslashes).Append('"');
    }

    private static int Run(string executable, uint timeout, StringBuilder commandLine)
    {
        string desktopName = "BarsTest-" + Guid.NewGuid().ToString("N");
        IntPtr desktop = CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, DesktopCreateWindow, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw NativeError("CreateDesktopW");

        try
        {
            var startup = new StartupInfo
            {
                Size = Marshal.SizeOf(typeof(StartupInfo)),
                Desktop = desktopName,
                Flags = StartfUseStdHandles,
                StandardInput = GetStdHandle(-10),
                StandardOutput = GetStdHandle(-11),
                StandardError = GetStdHandle(-12)
            };
            ProcessInformation process;
            if (!CreateProcess(executable, commandLine, IntPtr.Zero, IntPtr.Zero,
                true, CreateNoWindow, IntPtr.Zero, null, ref startup, out process))
                throw NativeError("CreateProcessW");

            CloseHandle(process.Thread);
            try
            {
                uint wait = WaitForSingleObject(process.Process, timeout);
                if (wait == WaitTimeout)
                {
                    if (!TerminateProcess(process.Process, TimeoutExitCode))
                    {
                        var error = NativeError("TerminateProcess");
                        if (WaitForSingleObject(process.Process, 0) != 0) throw error;
                    }

                    if (WaitForSingleObject(process.Process, 5000) != 0)
                        throw new TimeoutException("Test process did not exit after termination.");
                    return TimeoutExitCode;
                }
                if (wait != 0) throw NativeError("WaitForSingleObject");

                int exitCode;
                if (!GetExitCodeProcess(process.Process, out exitCode))
                    throw NativeError("GetExitCodeProcess");
                return exitCode;
            }
            finally { CloseHandle(process.Process); }
        }
        finally { CloseDesktop(desktop); }
    }

    private static Win32Exception NativeError(string operation)
    {
        int error = Marshal.GetLastWin32Error();
        return new Win32Exception(error, operation + ": " + new Win32Exception(error).Message);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved;
        public string Desktop;
        public IntPtr Title;
        public int X, Y, Width, Height, ConsoleWidth, ConsoleHeight, FillAttribute;
        public uint Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr ReservedData, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode,
        uint flags, uint access, IntPtr attributes);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string workingDirectory,
        ref StartupInfo startup, out ProcessInformation process);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint timeout);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, int exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out int exitCode);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
