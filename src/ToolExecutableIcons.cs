using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace ServiceTool
{
    internal static class ToolExecutableIcons
    {
        private static readonly Regex version = new Regex(@"(?<!\d)\d+(?:\.\d+){1,3}(?![.\d])", RegexOptions.CultureInvariant);
        private static readonly SemaphoreSlim NativeIconSlot = new SemaphoreSlim(1, 1);

        internal static Dictionary<string, byte[]> Read(string package, string[] paths, CancellationToken token)
        {
            var images = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            byte[] icon = null;
            foreach (string relative in paths)
            {
                token.ThrowIfCancellationRequested();
                string temporary = null;
                try
                {
                    if (File.Exists(package))
                    {
                        ToolsDeployment.SafePath(package);
                        byte[] executableBytes = null;
                        if (ToolArchives.IsZip(package) && RustArchiveProjection.IconsAvailable)
                        {
                            NativeIconSlot.Wait(token);
                            try
                            {
                                executableBytes = ToolArchives.ReadSmallZipIconExecutable(package, relative, 24 * 1024 * 1024, token);
                                if (executableBytes != null)
                                {
                                    if (icon == null) icon = new byte[1024 * 1024];
                                    int size = RustArchiveProjection.ReadIcon(executableBytes, executableBytes.Length, icon);
                                    token.ThrowIfCancellationRequested();
                                    if (size > 0 && size <= icon.Length)
                                    {
                                        byte[] inMemory = Rasterize(icon, size);
                                        if (inMemory != null)
                                        {
                                            images.Add(relative, inMemory);
                                            continue;
                                        }
                                        temporary = Path.Combine(Path.GetTempPath(), "bars-icon-" + Guid.NewGuid().ToString("N") + ".ico");
                                        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                                            stream.Write(icon, 0, size);
                                        byte[] raster = Extract(temporary);
                                        if (raster != null)
                                        {
                                            images.Add(relative, raster);
                                            continue;
                                        }
                                        File.Delete(temporary);
                                        temporary = null;
                                    }
                                    // Preserve the usual Windows extractor for groups, languages and formats it handles.
                                    token.ThrowIfCancellationRequested();
                                    temporary = Path.Combine(Path.GetTempPath(), "bars-icon-" + Guid.NewGuid().ToString("N") + ".exe");
                                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                                        stream.Write(executableBytes, 0, executableBytes.Length);
                                }
                            }
                            finally { NativeIconSlot.Release(); }
                        }
                        if (temporary == null)
                        {
                            temporary = Path.Combine(Path.GetTempPath(), "bars-icon-" + Guid.NewGuid().ToString("N") + ".exe");
                            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                                ToolArchives.CopyIconResource(package, relative, stream, token);
                        }
                    }
                    string executable = temporary ?? YandexBundleSource.LocalPath(package, "/" + relative);
                    if (temporary == null) ToolsDeployment.SafePath(executable);
                    byte[] image = Extract(executable);
                    if (image != null) images.Add(relative, image);
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                        error is ArgumentException || error is System.ComponentModel.Win32Exception)) throw;
                    System.Diagnostics.Trace.TraceInformation("Не удалось прочитать значок {0}: {1}", relative, error.Message);
                }
                finally
                {
                    if (temporary != null)
                    {
                        try { File.Delete(temporary); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
            return images;
        }


        internal static string Preferred(IEnumerable<string> paths)
        {
            return paths.OrderByDescending(path =>
            {
                string directory = Path.GetDirectoryName(path) ?? String.Empty;
                var match = version.Matches(directory).Cast<Match>().LastOrDefault();
                Version value;
                return match != null && Version.TryParse(match.Value, out value) ? value : null;
            }).ThenBy(path => path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }

        internal static Bitmap Decode(byte[] png)
        {
            if (png == null) return null;
            using (var stream = new MemoryStream(png, false))
            using (var bitmap = new Bitmap(stream)) return new Bitmap(bitmap);
        }

        private static byte[] Rasterize(byte[] data, int length)
        {
            try
            {
                using (var buffer = new MemoryStream(data, 0, length, false))
                using (var icon = new Icon(buffer, 48, 48))
                {
                    if (icon.Width != 48 || icon.Height != 48) return null;
                    using (var bitmap = icon.ToBitmap())
                    using (var stream = new MemoryStream())
                    {
                        bitmap.Save(stream, ImageFormat.Png);
                        return stream.ToArray();
                    }
                }
            }
            catch (ArgumentException) { return null; }
            catch (ExternalException) { return null; }
            catch (IOException) { return null; }
        }

        private static byte[] Extract(string path)
        {
            IntPtr handle;
            if (PrivateExtractIcons(path, 0, 48, 48, out handle, IntPtr.Zero, 1, 0) != 1 || handle == IntPtr.Zero)
                return null;
            try
            {
                using (var icon = Icon.FromHandle(handle))
                using (var bitmap = icon.ToBitmap())
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png);
                    return stream.ToArray();
                }
            }
            finally { DestroyIcon(handle); }
        }

        [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PrivateExtractIcons(string file, int index, int width, int height,
            out IntPtr icon, IntPtr iconId, uint count, uint flags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
