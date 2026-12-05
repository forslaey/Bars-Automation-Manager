using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class DesktopComputerIcon
    {
        internal const string Computer = "{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        private const string Root = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\";
        private static readonly string[] Layouts = { "NewStartPanel", "ClassicStartMenu" };

        internal static bool Visible()
        {
            return Object.Equals(ReadFlag("NewStartPanel"), 0);
        }

        internal static void Change(bool visible)
        {
            int value = visible ? 0 : 1;
            foreach (string layout in Layouts)
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Root + layout))
                {
                    if (key == null) throw new IOException("Windows не открыла настройки значков рабочего стола.");
                    key.SetValue(Computer, value, RegistryValueKind.DWord);
                }
                if (!Object.Equals(ReadFlag(layout), value))
                    throw new IOException("Windows не подтвердила настройку значка.");
            }
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!String.IsNullOrEmpty(desktop)) SHChangeNotify(0x00001000, 0x0005, desktop, IntPtr.Zero);
            SHChangeNotify(0x08000000, 0, null, IntPtr.Zero);
        }

        private static object ReadFlag(string layout)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Root + layout))
                return key == null ? null : key.GetValue(Computer);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern void SHChangeNotify(int change, uint flags, string item, IntPtr unused);
    }
}
