using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace ServiceTool
{
    internal static class RustZipPayload
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Block(IntPtr bytes, uint length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Inflate(Block read, Block write, ulong length, uint checksum);
        private static readonly Lazy<Inflate> Native = new Lazy<Inflate>(() => RustZipCrc.Export<Inflate>("bars_zip_inflate"));
        internal static bool Available { get { return Native.Value != null; } }

        internal static bool TryInflate(Stream source, ZipArchiveEntry entry, ZipIntegrity.EntryRecord record,
            Stream output, byte[] buffer, CancellationToken token, Action<int> report)
        {
            // The managed ZIP reader stays authoritative for names and directory formats, including ZIP64.
            if (record.Method != 8 || (record.Flags & ~0x080e) != 0 || record.LocalHeader == UInt32.MaxValue ||
                record.PackedSize == UInt32.MaxValue || record.PackedSize != entry.CompressedLength ||
                record.LocalHeader > record.DirectoryStart - 30 || !Available)
                return false;
            using (var header = new BinaryReader(source, System.Text.Encoding.UTF8, true))
            {
                source.Position = record.LocalHeader;
                if (header.ReadUInt32() != 0x04034b50) return false;
                header.ReadUInt16();
                if (header.ReadUInt16() != record.Flags || header.ReadUInt16() != record.Method) return false;
                source.Position = record.LocalHeader + 26L;
                long start = record.LocalHeader + 30L + header.ReadUInt16() + header.ReadUInt16();
                if (start > record.DirectoryStart - record.PackedSize) return false;
                source.Position = start;
            }

            long remaining = record.PackedSize;
            ExceptionDispatchInfo failure = null;
            Block read = (pointer, length) =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (remaining == 0) return 0;
                    int count = source.Read(buffer, 0, (int)Math.Min(Math.Min(length, buffer.Length), remaining));
                    if (count == 0) throw ZipIntegrity.InvalidEntry(entry);
                    Marshal.Copy(buffer, 0, pointer, count);
                    remaining -= count;
                    return count;
                }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); return -1; }
            };
            Block write = (pointer, length) =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    int written = (int)length;
                    for (int offset = 0; output != null && offset < written; offset += buffer.Length)
                    {
                        int count = Math.Min(buffer.Length, written - offset);
                        Marshal.Copy(IntPtr.Add(pointer, offset), buffer, 0, count);
                        output.Write(buffer, 0, count);
                    }
                    if (report != null) report(written);
                    return 0;
                }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); return -1; }
            };
            int status = Native.Value(read, write, (ulong)entry.Length, record.Crc);
            if (failure != null) failure.Throw();
            token.ThrowIfCancellationRequested();
            if (status != 0) throw ZipIntegrity.InvalidEntry(entry);
            return true;
        }
    }
}
