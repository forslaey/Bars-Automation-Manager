using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ServiceTool
{
    internal sealed class RustLogWriter : Stream
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr OpenArchive([MarshalAs(UnmanagedType.LPWStr)] string path, uint length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int StartEntry(IntPtr archive, [In] byte[] name, uint size, ulong length, ushort date, ushort time);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int WriteBlock(IntPtr archive, IntPtr bytes, uint length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int CloseArchive(IntPtr archive, int finish);

        private static readonly Lazy<OpenArchive> Open = new Lazy<OpenArchive>(() => RustZipCrc.Export<OpenArchive>("bars_zip_writer_open"));
        private static readonly Lazy<StartEntry> Start = new Lazy<StartEntry>(() => RustZipCrc.Export<StartEntry>("bars_zip_writer_entry"));
        private static readonly Lazy<WriteBlock> Send = new Lazy<WriteBlock>(() => RustZipCrc.Export<WriteBlock>("bars_zip_writer_write"));
        private static readonly Lazy<CloseArchive> CloseWriter = new Lazy<CloseArchive>(() => RustZipCrc.Export<CloseArchive>("bars_zip_writer_close"));
        private IntPtr writer;
        private RustLogWriter(IntPtr writer) { this.writer = writer; }

        internal static bool Available
        {
            get { return Open.Value != null && Start.Value != null && Send.Value != null && CloseWriter.Value != null; }
        }

        internal static RustLogWriter OpenIfAvailable(string path)
        {
            if (!Available) return null;
            path = WindowsFilePath.ForIo(path);
            IntPtr writer = Open.Value(path, (uint)path.Length);
            if (writer == IntPtr.Zero) throw new IOException("Не удалось создать временный ZIP журналов.");
            return new RustLogWriter(writer);
        }

        internal void BeginEntry(string name, long length, DateTime modified)
        {
            if (!CanWrite) throw new ObjectDisposedException("RustLogWriter");
            if (modified.Year < 1980 || modified.Year > 2107) modified = DateTime.Now;
            ushort date = (ushort)(((modified.Year - 1980) << 9) | (modified.Month << 5) | modified.Day);
            ushort time = (ushort)((modified.Hour << 11) | (modified.Minute << 5) | (modified.Second / 2));
            byte[] encoded = Encoding.UTF8.GetBytes(name);
            if (Start.Value(writer, encoded, (uint)encoded.Length, (ulong)length, date, time) != 0)
                throw new IOException("Не удалось записать заголовок файла в ZIP.");
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!CanWrite) throw new ObjectDisposedException("RustLogWriter");
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException();
            if (count == 0) return;
            var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                if (Send.Value(writer, IntPtr.Add(pinned.AddrOfPinnedObject(), offset), (uint)count) != 0)
                    throw new IOException("Не удалось записать данные в ZIP.");
            }
            finally { pinned.Free(); }
        }

        internal void Finish()
        {
            if (!CanWrite) throw new ObjectDisposedException("RustLogWriter");
            var handle = writer;
            writer = IntPtr.Zero;
            if (CloseWriter.Value(handle, 1) != 0) throw new IOException("Не удалось сохранить ZIP журналов.");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && writer != IntPtr.Zero)
            {
                CloseWriter.Value(writer, 0);
                writer = IntPtr.Zero;
            }
            base.Dispose(disposing);
        }

        public override bool CanRead { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return writer != IntPtr.Zero; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Flush() { throw new NotSupportedException(); }
    }
}
