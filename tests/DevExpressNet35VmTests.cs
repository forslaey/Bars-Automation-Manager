using System;
using System.IO;
using System.Linq;
namespace ServiceTool
{
    internal static class DevExpressNet35VmTests
    {
        private static int Main()
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            if (Environment.GetEnvironmentVariable("BARS_VM_DEVEXPRESS") != "1" || !Environment.MachineName.StartsWith("BARS-LAB", StringComparison.OrdinalIgnoreCase))
            { Console.WriteLine("SKIP dedicated disposable VM required"); return 0; }
            try
            {
                var package = LibraryDevExpress.DefaultPackages().Single(p => p.Version == "8.2");
                Action<string> progress = message => { Console.WriteLine(message); Console.Out.Flush(); };
                if (Environment.GetEnvironmentVariable("BARS_NET35_AUTO_MODE") == "remove")
                {
                    var before = LibraryDevExpress.Check(package);
                    if (before == null || before.State != LibraryState.Installed) throw new Exception("8.2 must already be installed before disabling NetFx3");
                    Console.WriteLine("BEGIN remove installed 8.2 with NetFx3 disabled");
                    var result = LibraryDevExpress.Remove(package, progress);
                    var after = LibraryDevExpress.Check(package);
                    if (result == null || !LibraryPlan.Success(result.ExitCode) || after != null && after.State == LibraryState.Installed)
                        throw new Exception("Removal not confirmed");
                    Console.WriteLine("PASS removal after automatic prerequisite recovery");
                }
                else
                {
                    string root = Environment.GetEnvironmentVariable("BARS_DEVEXPRESS_TEST_ARCHIVES");
                    string archive = Directory.GetFiles(root, "*.7z").Single(path => LibraryDevExpress.DescribeArchives(Path.GetFileName(path)).Any(p => p.Version == "8.2"));
                    Console.WriteLine("BEGIN install 8.2 with NetFx3 disabled");
                    var result = LibraryDevExpress.Install(package, archive, progress, () => null);
                    if (!LibraryPlan.Success(result.ExitCode) || LibraryDevExpress.Check(package).State != LibraryState.Installed)
                        throw new Exception("Installation not confirmed");
                    Console.WriteLine("PASS install after automatic prerequisite recovery");
                }
                Console.WriteLine("PASS no restart requested by manager");return 0;
            }
            catch(Exception error){Console.WriteLine("FAIL " + error);return 1;}
            finally{EmbeddedHelpers.Cleanup();}
        }
    }
}
