using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ServiceTool
{
    // Attach with the original successful-install lifetime. Until the wizard owns the
    // medium, this handle is also our proof of ownership for rollback.
    internal sealed class SqlIsoAttachment : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct StorageType { public uint Device; public Guid Vendor; }
        [StructLayout(LayoutKind.Sequential)] struct OpenOptions { public uint Version, Depth; }
        [StructLayout(LayoutKind.Sequential)] struct AttachOptions { public uint Version, Reserved; }
        [StructLayout(LayoutKind.Sequential)] struct Overlap { public IntPtr Internal, High; public uint Offset, OffsetHigh; public IntPtr Event; }
        [StructLayout(LayoutKind.Sequential)] struct Progress { public uint Status; public ulong Current, Total; }

        [DllImport("virtdisk.dll", CharSet=CharSet.Unicode)]
        static extern int OpenVirtualDisk(ref StorageType type, string path, uint access, uint flags, ref OpenOptions options, out SafeFileHandle handle);
        [DllImport("virtdisk.dll")]
        static extern int AttachVirtualDisk(SafeFileHandle disk, IntPtr security, uint flags, uint providerFlags, ref AttachOptions options, IntPtr overlap);
        [DllImport("virtdisk.dll")] static extern int GetVirtualDiskOperationProgress(SafeFileHandle handle, IntPtr overlap, out Progress status);
        [DllImport("virtdisk.dll")] static extern int DetachVirtualDisk(SafeFileHandle handle, uint flags, uint providerFlags);
        [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlap);

        SafeFileHandle disk;
        bool attached;
        internal void KeepForWizard() { attached = false; }

        internal static SqlIsoAttachment Mount(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var lease = new SqlIsoAttachment();
            try
            {
                var type = new StorageType { Device=1, Vendor=new Guid("ec984aec-a0f9-47e9-901f-71415a66345b") };
                var options = new OpenOptions { Version=1, Depth=1 };
                // VIRTUAL_DISK_ACCESS_ATTACH_RO | DETACH
                int error=OpenVirtualDisk(ref type,path,0x50000,0,ref options,out lease.disk);
                if(error!=0) throw new Win32Exception(error);
                using(var completed=new ManualResetEvent(false))
                {
                    var overlap=new Overlap { Event=completed.SafeWaitHandle.DangerousGetHandle() };
                    IntPtr address=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Overlap)));
                    try
                    {
                        Marshal.StructureToPtr(overlap,address,false);
                        var attach=new AttachOptions { Version=1 };
                        token.ThrowIfCancellationRequested();
                        // READ_ONLY | PERMANENT_LIFETIME: an already launched wizard may outlive Bars.
                        error=AttachVirtualDisk(lease.disk,IntPtr.Zero,5,0,ref attach,address);
                        if(error==997) // ERROR_IO_PENDING
                        {
                            var clock=Stopwatch.StartNew();
                            bool stopping=false;
                            while(!completed.WaitOne(100))
                                if(!stopping && (token.IsCancellationRequested || clock.Elapsed>=TimeSpan.FromSeconds(60)))
                                {
                                    stopping=true;
                                    CancelIoEx(lease.disk,address);
                                }
                            Progress result;
                            error=GetVirtualDiskOperationProgress(lease.disk,address,out result);
                            if(error==0) error=unchecked((int)result.Status);
                            lease.attached=error==0;
                            token.ThrowIfCancellationRequested();
                            if(stopping) throw new TimeoutException("Windows за минуту не подтвердила подключение ISO.");
                        }
                        if(error!=0) throw new Win32Exception(error);
                        lease.attached=true;
                        token.ThrowIfCancellationRequested();
                    }
                    finally { Marshal.FreeHGlobal(address); }
                }
                return lease;
            }
            catch { lease.Dispose(); throw; }
        }

        public void Dispose()
        {
            if(disk==null) return;
            try
            {
                if(attached && !disk.IsInvalid && !disk.IsClosed)
                {
                    int error=DetachVirtualDisk(disk,0,0);
                    if(error!=0) ApplicationJournal.Failure("SQL Server и SSMS","sql.iso.detach",new Win32Exception(error));
                }
            }
            finally { disk.Dispose(); disk=null; }
        }
    }
}
