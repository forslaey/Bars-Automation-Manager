using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;

namespace ServiceTool
{
    internal static class RustZipCrc
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate uint UpdateChecksum(uint previous, [In] byte[] bytes, uint length);

        private static readonly Lazy<IntPtr> Native = new Lazy<IntPtr>(Load);
        private static readonly Lazy<UpdateChecksum> Crc = new Lazy<UpdateChecksum>(() => Export<UpdateChecksum>("bars_zip_crc32"));
        internal static UpdateChecksum Update { get { return Crc.Value; } }

        internal static T Export<T>(string name) where T : class
        {
            if (Native.Value == IntPtr.Zero) return null;
            var address = GetProcAddress(Native.Value, name);
            return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(address, typeof(T)) as T;
        }

        private static IntPtr Load()
        {
            if (!Environment.Is64BitProcess) return IntPtr.Zero;
            try
            {
                string path;
                using (var lease = EmbeddedHelpers.OpenZipCrc(out path))
                {
                    if (lease == null) return IntPtr.Zero;
                    const uint SearchSystem32 = 0x00000800;
                    var module = LoadLibraryEx(path, IntPtr.Zero, SearchSystem32);
                    if (module == IntPtr.Zero)
                        Trace.TraceWarning("Не удалось загрузить библиотеку архивов: " + Marshal.GetLastWin32Error());
                    return module;
                }
            }
            catch (IOException ex) { Trace.TraceWarning(ex.Message); }
            catch (UnauthorizedAccessException ex) { Trace.TraceWarning(ex.Message); }
            catch (SecurityException ex) { Trace.TraceWarning(ex.Message); }
            return IntPtr.Zero;
        }

        [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

    }
}
