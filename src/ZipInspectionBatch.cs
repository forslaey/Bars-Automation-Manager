using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ServiceTool
{
    // Private to a single scan. A read lease prevents in-place changes while its catalogue is reused.
    internal sealed class ZipInspectionBatch : IDisposable
    {
        private sealed class Inspection
        {
            internal FileStream Lease;
            internal FileIdentity Identity;
            internal string[] Entries;
        }

        private readonly Dictionary<string, Inspection> verified =
            new Dictionary<string, Inspection>(StringComparer.OrdinalIgnoreCase);

        internal ToolArchives.ReadState Inspect(string path, CancellationToken token, out string hash)
        {
            hash = null;
            FileStream lease = null;
            try
            {
                token.ThrowIfCancellationRequested();
                lease = File.OpenRead(WindowsFilePath.ForIo(path));
                string[] entries = null;
                var state = ToolArchives.ReadState.Ready;
                try { entries = ToolArchives.ValidateOpenZip(lease, path, token); }
                catch (InvalidDataException) { state = ToolArchives.ReadState.Damaged; }
                lease.Position = 0;
                hash = YandexBundleSource.HashStream(lease, token);
                FileIdentity identity;
                if (state == ToolArchives.ReadState.Ready && ReadIdentity(lease, out identity))
                {
                    lock (verified)
                    {
                        if (verified.Count < 32 && !verified.ContainsKey(path))
                        {
                            verified.Add(path, new Inspection { Lease = lease, Identity = identity, Entries = entries });
                            lease = null;
                        }
                    }
                }
                return state;
            }
            catch (IOException) { return ToolArchives.ReadState.Unavailable; }
            catch (UnauthorizedAccessException) { return ToolArchives.ReadState.Unavailable; }
            finally { if (lease != null) lease.Dispose(); }
        }

        internal bool TryGet(string path, out string[] entries)
        {
            entries = null;
            Inspection inspection;
            lock (verified) if (!verified.TryGetValue(path, out inspection)) return false;
            try
            {
                using (var current = File.OpenRead(WindowsFilePath.ForIo(path)))
                {
                    FileIdentity identity;
                    if (!ReadIdentity(current, out identity) || !identity.Equals(inspection.Identity)) return false;
                    entries = inspection.Entries;
                    return true;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static bool ReadIdentity(FileStream file, out FileIdentity identity)
        {
            const int FileIdInfo = 18;
            return GetFileInformationByHandleEx(file.SafeFileHandle, FileIdInfo, out identity, 24) &&
                (identity.IndexHigh | identity.IndexLow) != 0;
        }

        public void Dispose()
        {
            lock (verified)
            {
                foreach (var item in verified.Values) item.Lease.Dispose();
                verified.Clear();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FileIdentity : IEquatable<FileIdentity>
        {
            internal ulong Volume, IndexLow, IndexHigh;
            public bool Equals(FileIdentity other)
            {
                return Volume == other.Volume && IndexLow == other.IndexLow && IndexHigh == other.IndexHigh;
            }
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, out FileIdentity information, uint length);
    }
}
