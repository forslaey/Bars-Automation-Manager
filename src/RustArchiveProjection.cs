using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ServiceTool
{
    internal static class RustArchiveProjection
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Project([In] byte[] input, uint length, [Out] byte[] output, uint capacity);

        private static readonly Lazy<Project> Metadata = new Lazy<Project>(() => RustZipCrc.Export<Project>("bars_metadata_project"));
        private static readonly Lazy<Project> Icon = new Lazy<Project>(() => RustZipCrc.Export<Project>("bars_pe_icon"));
        private static readonly Lazy<Project> Page = new Lazy<Project>(() => RustZipCrc.Export<Project>("bars_bundle_page"));

        internal static string BundlePage(string text)
        {
            if (text.Length < 65536 || Page.Value == null) return text;
            byte[] input = Encoding.UTF8.GetBytes(text);
            byte[] compact = new byte[Math.Min(input.Length, 1024 * 1024)];
            int size = Page.Value(input, (uint)input.Length, compact, (uint)compact.Length);
            return size > 0 && size < input.Length && size <= compact.Length
                ? Encoding.UTF8.GetString(compact, 0, size) : text;
        }

        internal static bool IconsAvailable { get { return Icon.Value != null; } }
        internal static bool MetadataAvailable { get { return Metadata.Value != null; } }

        internal static string MetadataText(byte[] input, int length)
        {
            var project = Metadata.Value;
            if (project != null && length >= 65536)
            {
                byte[] compact = new byte[Math.Min(length, 1024 * 1024)];
                int size = project(input, (uint)length, compact, (uint)compact.Length);
                if (size > 0 && size < length && size <= compact.Length)
                    return Encoding.UTF8.GetString(compact, 0, size);
            }
            return Encoding.UTF8.GetString(input, 0, length);
        }

        internal static int ReadIcon(byte[] input, int length, byte[] output)
        {
            var project = Icon.Value;
            return project == null || length == 0 ? -1 : project(input, (uint)length, output, (uint)output.Length);
        }
    }
}
