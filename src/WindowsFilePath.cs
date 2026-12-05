using System;
using System.IO;
using System.Linq;

namespace ServiceTool
{
    internal static class WindowsFilePath
    {
        private const string Device = @"\\?\";
        private const string UncDevice = @"\\?\UNC\";

        // Use the extended namespace at the file-system boundary. Keep ordinary paths in UI,
        // manifests, shell commands and path comparisons.
        internal static string ForIo(string path, bool force = false)
        {
            if (String.IsNullOrEmpty(path) || path.StartsWith(Device, StringComparison.Ordinal) ||
                (!force && path.Length < 248)) return path;
            string full = Path.GetFullPath(path);
            return full.StartsWith(@"\\", StringComparison.Ordinal)
                ? UncDevice + full.Substring(2) : Device + full;
        }

        private static string DisplayPath(string path)
        {
            if (path.StartsWith(UncDevice, StringComparison.OrdinalIgnoreCase)) return @"\\" + path.Substring(UncDevice.Length);
            return path.StartsWith(Device, StringComparison.Ordinal) ? path.Substring(Device.Length) : path;
        }

        internal static string[] Directories(string path)
        { return Directory.GetDirectories(ForIo(path)).Select(DisplayPath).ToArray(); }

        internal static string[] Files(string path, string pattern = "*")
        { return Directory.GetFiles(ForIo(path), pattern).Select(DisplayPath).ToArray(); }

        internal static bool IsReparsePoint(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal) &&
                String.Equals(path.TrimEnd('\\'), Path.GetPathRoot(path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return false; // GetFileAttributes cannot query a bare UNC share.
            try { return (File.GetAttributes(ForIo(path)) & FileAttributes.ReparsePoint) != 0; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
    }
}
