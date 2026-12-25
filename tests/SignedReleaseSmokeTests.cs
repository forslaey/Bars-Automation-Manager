using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace ServiceTool
{
    internal static class SignedReleaseSmokeTests
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Entry { internal uint Size, Usage, Id; internal IntPtr Heap; internal uint Module, Threads, Parent; internal int Priority; internal uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name; }
        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref Entry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref Entry entry);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, System.Text.StringBuilder path, ref int size);

        private static Process Child(int parent)
        {
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
            try
            {
                var row = new Entry { Size = (uint)Marshal.SizeOf(typeof(Entry)) };
                if (Process32FirstW(snapshot, ref row)) do
                {
                    if (row.Parent == parent)
                        try { return Process.GetProcessById((int)row.Id); }
                        catch (ArgumentException) { } // The preview may already have finished.
                } while (Process32NextW(snapshot, ref row));
                return null;
            }
            finally { CloseHandle(snapshot); }
        }
        [STAThread] private static int Main()
        {
            string release = Environment.GetEnvironmentVariable("BARS_SIGNED_RELEASE");
            if (String.IsNullOrEmpty(release)) { Console.WriteLine("SKIP signed release path not supplied"); return 0; }
            try
            {
                int previousBrightness=-1;
                foreach (string theme in new[] { "dark", "light" })
                {
                    string output=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"signed-launcher-"+theme+".png");
                    if(File.Exists(output)) File.Delete(output);
                    var info=new ProcessStartInfo(release,"--preview-hub \""+output+"\" "+theme){UseShellExecute=false};
                    using(var native=Process.Start(info))
                    {
                        string image=null;
                        var timer=Stopwatch.StartNew();
                        try
                        {
                            while (!native.WaitForExit(20))
                            {
                                if(timer.ElapsedMilliseconds>30000) throw new TimeoutException("Signed launcher preview timed out.");
                                if(image==null)
                                    using(var child=Child(native.Id))
                                        if(child!=null) try
                                        {
                                            var buffer=new System.Text.StringBuilder(32768);
                                            int size=buffer.Capacity;
                                            if(QueryFullProcessImageName(child.Handle,0,buffer,ref size)) image=buffer.ToString();
                                        }
                                        catch(InvalidOperationException) { }
                                        catch(System.ComponentModel.Win32Exception) { }
                            }
                            if(native.ExitCode!=0 || !File.Exists(output)) throw new Exception("Signed manager did not render the requested launcher.");
                        }
                        finally { if(!native.HasExited) native.Kill(); }
                        using(var bitmap=new Bitmap(output))
                        {
                            if(bitmap.Width<500 || bitmap.Height<300) throw new Exception("Launcher screenshot is clipped.");
                            int total=0,samples=0,ink=0;
                            var colors=new System.Collections.Generic.HashSet<int>();
                            for(int y=40;y<bitmap.Height-10;y+=5)
                                for(int x=10;x<bitmap.Width-10;x+=5)
                                {
                                    var color=bitmap.GetPixel(x,y);
                                    if(color.A>200 && Math.Max(color.R,Math.Max(color.G,color.B))>32) ink++;
                                    total+=color.G; samples++; colors.Add(color.ToArgb());
                                }
                            int brightness=total/samples;
                            if(colors.Count<50 || ink<samples/5 || (theme=="light" && brightness-previousBrightness<45))
                                throw new Exception("Launcher content or theme difference is missing.");
                            previousBrightness=brightness;
                        }
                        if(image!=null)
                        {
                            string folder=Path.GetDirectoryName(image);
                            if(folder.StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase) && Path.GetFileName(folder).StartsWith("bars-manager-") && Directory.Exists(folder))
                                throw new Exception("Temporary image remains after preview.");
                        }
                        Console.WriteLine("PASS signed launcher {0}: rendered PNG, theme colors, normal exit ({1} ms)",theme,timer.ElapsedMilliseconds);
                    }
                }
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
