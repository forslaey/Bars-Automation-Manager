using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ServiceTool
{
    // Holds the current user's desktop settings while the preview window is open.
    internal sealed class DesktopWallpaperSession : IDisposable
    {
        private const uint BackgroundEnabled = 1, SlideshowConfigured = 2;
        private readonly IDesktopWallpaper desktop;
        private readonly Dictionary<string, string> originals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly uint status, slideOptions, interval;
        private IntPtr slides;
        private bool changed;

        internal DesktopWallpaperSession()
        {
            var clsid = new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");
            desktop = (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true));
            try
            {
                desktop.GetStatus(out status);
                if ((status & SlideshowConfigured) != 0)
                {
                    desktop.GetSlideshow(out slides);
                    if (slides == IntPtr.Zero) throw new IOException("Не удалось запомнить исходное слайд-шоу Windows.");
                    desktop.GetSlideshowOptions(out slideOptions, out interval);
                }
                else
                {
                    uint count;
                    desktop.GetMonitorDevicePathCount(out count);
                    if (count == 0) throw new IOException("Windows не вернула список мониторов.");
                    for (uint index = 0; index < count; index++)
                    {
                        string monitor, wallpaper;
                        desktop.GetMonitorDevicePathAt(index, out monitor);
                        desktop.GetWallpaper(monitor, out wallpaper);
                        originals.Add(monitor, wallpaper ?? "");
                    }
                }
            }
            catch { Dispose(); throw; }
        }

        internal void Show(string path)
        {
            changed = true;
            desktop.SetWallpaper(null, path);
        }

        internal void Commit(string path) { Show(path); }

        internal void Restore()
        {
            if (!changed) return;
            try
            {
                if (slides != IntPtr.Zero)
                {
                    desktop.SetSlideshow(slides);
                    desktop.SetSlideshowOptions(slideOptions, interval);
                }
                else if (originals.Values.Any(path => path.Length != 0))
                {
                    string first = originals.Values.First();
                    if (originals.Values.All(path => String.Equals(path, first, StringComparison.OrdinalIgnoreCase)))
                        desktop.SetWallpaper(null, first);
                    else
                        foreach (var monitor in originals) desktop.SetWallpaper(monitor.Key, monitor.Value);
                }
                if ((status & BackgroundEnabled) == 0 || (slides == IntPtr.Zero && originals.Values.All(path => path.Length == 0)))
                    desktop.Enable(false);
                changed = false;
            }
            catch (COMException error)
            {
                throw new IOException("Не удалось вернуть исходные обои Windows. " + error.Message, error);
            }
        }

        public void Dispose()
        {
            if (slides != IntPtr.Zero) { Marshal.Release(slides); slides = IntPtr.Zero; }
            Marshal.FinalReleaseComObject(desktop);
        }

        // Declaration order matches the Windows SDK's IDesktopWallpaper vtable.
        [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDesktopWallpaper
        {
            void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] out string path);
            void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitor);
            void GetMonitorDevicePathCount(out uint count);
            void GetMonitorRect([MarshalAs(UnmanagedType.LPWStr)] string monitor, out NativeRect bounds);
            void SetBackgroundColor(uint color);
            void GetBackgroundColor(out uint color);
            void SetPosition(uint position);
            void GetPosition(out uint position);
            void SetSlideshow(IntPtr items);
            void GetSlideshow(out IntPtr items);
            void SetSlideshowOptions(uint options, uint interval);
            void GetSlideshowOptions(out uint options, out uint interval);
            void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitor, uint direction);
            void GetStatus(out uint status);
            void Enable([MarshalAs(UnmanagedType.Bool)] bool enabled);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }
    }
}
