using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
namespace ServiceTool
{
    internal static class DevExpressVmIntegrationTests
    {
        private static int Main()
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            if (Environment.GetEnvironmentVariable("BARS_VM_DEVEXPRESS") != "1" || !Environment.MachineName.StartsWith("BARS-LAB", StringComparison.OrdinalIgnoreCase))
            { Console.WriteLine("SKIP destructive integration: dedicated disposable VM required"); return 0; }
            var installed = new List<LibraryPackage>();
            using (var windows = new ConsoleWindows())
            {
            int errors = 0;
            string root = Environment.GetEnvironmentVariable("BARS_DEVEXPRESS_TEST_ARCHIVES");
            foreach (var package in LibraryDevExpress.DefaultPackages())
            {
                try
                {
                    string archive = Directory.GetFiles(root, "*.7z").Single(file => LibraryDevExpress.DescribeArchives(Path.GetFileName(file)).Any(p => p.Version == package.Version));
                    Console.WriteLine("BEGIN " + package.Version); Console.Out.Flush();
                    var result = LibraryDevExpress.Install(package, archive, _ => { }, () => null);
                    if (!LibraryPlan.Success(result.ExitCode) || LibraryDevExpress.Check(package).State != LibraryState.Installed)
                        throw new Exception("Install readback failed: " + result.Message);
                    installed.Add(package);
                    result = LibraryDevExpress.Install(package, archive, _ => { }, () => null);
                    if (!LibraryPlan.Success(result.ExitCode) || LibraryDevExpress.Check(package).State != LibraryState.Installed)
                        throw new Exception("Repeat install failed: " + result.Message);
                    Console.WriteLine("PASS install + repeat " + package.Version);
                }
                catch (Exception error)
                {
                    if (package.Version == "8.2" && Environment.GetEnvironmentVariable("BARS_EXPECT_NET35") == "0" &&
                        error.Message.Contains(".NET Framework 3.5"))
                        Console.WriteLine("PASS 8.2 missing prerequisite: explicit .NET 3.5 error, no false success");
                    else { errors++; Console.WriteLine("FAIL " + package.Version + " " + error); }
                }
                Console.Out.Flush();
            }
            foreach (var package in installed.ToArray())
            {
                try
                {
                    var result = LibraryDevExpress.Remove(package, _ => { });
                    var remaining = LibraryDevExpress.Check(package);
                    if (result != null && !LibraryPlan.Success(result.ExitCode) || remaining != null && remaining.State == LibraryState.Installed)
                        throw new Exception("Removal readback failed: " + result.Message);
                    installed.Remove(package);
                    foreach (var peer in installed)
                        if (LibraryDevExpress.Check(peer).State != LibraryState.Installed) throw new Exception("Damaged peer: " + peer.Version);
                    Console.WriteLine("PASS removal + peer preservation " + package.Version);
                }
                catch (Exception error) { errors++; Console.WriteLine("FAIL remove " + package.Version + " " + error); }
                Console.Out.Flush();
            }
            if (windows.Count != 0) { errors++; Console.WriteLine("FAIL visible console windows=" + windows.Count); }
            else Console.WriteLine("PASS no visible console windows on test desktop");
            EmbeddedHelpers.Cleanup(); Console.WriteLine("TOTAL failures=" + errors); return errors == 0 ? 0 : 1;
            }
        }
        private sealed class ConsoleWindows : IDisposable
        {
            private delegate bool Callback(IntPtr window, IntPtr state);
            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback, IntPtr state);
            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
            [System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
            private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int length);
            private readonly HashSet<IntPtr> found = new HashSet<IntPtr>();
            private readonly System.Threading.Timer timer;
            internal int Count { get { lock(found) return found.Count; } }
            internal ConsoleWindows() { timer = new System.Threading.Timer(_ => Scan(), null, 0, 20); }
            private void Scan()
            {
                EnumWindows((window, state) => {
                    var name = new System.Text.StringBuilder(100); GetClassName(window, name, 100);
                    if (IsWindowVisible(window) && name.ToString() == "ConsoleWindowClass") lock(found) found.Add(window);
                    return true;
                }, IntPtr.Zero);
            }
            public void Dispose() { timer.Dispose(); }
        }
    }
}
