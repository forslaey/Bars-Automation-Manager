using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Threading;

namespace ServiceTool
{
    // Keep original DACLs outside every writable target. No owner, SACL or file data changes.
    internal static class FolderPermissionBackup
    {
        private const string Key=@"SOFTWARE\BARS\Manager\FolderPermissions";
        private const string Value="DaclV1";
        private const uint Access=4;
        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            public uint Attributes,CreatedLow,CreatedHigh,ReadLow,ReadHigh,WrittenLow,WrittenHigh,
                Serial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info info);
        [DllImport("advapi32.dll",SetLastError=true)]
        private static extern bool GetKernelObjectSecurity(SafeFileHandle h,uint flags,byte[] buffer,uint size,out uint needed);
        [DllImport("advapi32.dll",SetLastError=true)]
        private static extern bool SetKernelObjectSecurity(SafeFileHandle h,uint flags,byte[] data);

        private sealed class Entry
        {
            internal string Path,Id;
            internal byte[] Before,After;
        }

        private static byte[] Read(SafeFileHandle handle)
        {
            uint size;
            GetKernelObjectSecurity(handle,Access,null,0,out size);
            if(size==0) throw new Win32Exception();
            byte[] data=new byte[size];
            if(!GetKernelObjectSecurity(handle,Access,data,size,out size))throw new Win32Exception();
            return data;
        }

        private static string Dacl(byte[] descriptor)
        {
            return new RawSecurityDescriptor(descriptor,0).GetSddlForm(AccessControlSections.Access);
        }

        private static byte[] Inspect(Entry entry,bool restore)
        {
            using(var h=CreateFile(entry.Path,restore ? 0x60000u : 0x20000u,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero))
            {
                Info i;
                if(h.IsInvalid || !GetFileInformationByHandle(h,out i))throw new Win32Exception();
                string id=String.Join("-",i.Serial,i.IndexHigh,i.IndexLow,i.CreatedHigh,i.CreatedLow);
                if((i.Attributes & 1024)!=0 || ((i.Attributes & 16)==0 && i.Links!=1) ||
                    (entry.Id!=null && entry.Id!=id))throw new IOException("Ссылка или подмена объекта: "+entry.Path);
                entry.Id=id;
                var current=Read(h);
                if(!restore || Dacl(current)==Dacl(entry.Before))return current;
                if(entry.After==null || Dacl(current)!=Dacl(entry.After))
                    throw new IOException("Разрешения изменены с момента применения: "+entry.Path);
                // Object-specific write avoids propagating old permissions onto newly created children.
                var descriptor=new RawSecurityDescriptor(entry.Before,0);
                if((descriptor.ControlFlags & ControlFlags.DiscretionaryAclAutoInherited)!=0)
                    descriptor.SetFlags(descriptor.ControlFlags | ControlFlags.DiscretionaryAclAutoInheritRequired);
                var write=new byte[descriptor.BinaryLength];
                descriptor.GetBinaryForm(write,0);
                if(!SetKernelObjectSecurity(h,Access,write))throw new Win32Exception();
                var result=Read(h);
                if(Dacl(result)!=Dacl(entry.Before))throw new IOException("Не удалось подтвердить восстановление: "+entry.Path);
                return result;
            }
        }

        private static List<Entry> Capture(IEnumerable<string> roots)
        {
            var entries=new List<Entry>();
            var stack=new Stack<string>(roots);
            while(stack.Count!=0)
            {
                LibraryCancellation.Check();
                string path=stack.Pop();
                var attr=File.GetAttributes(path);
                if((attr & FileAttributes.ReparsePoint)!=0)continue;
                var e=new Entry{Path=path};
                e.Before=Inspect(e,false);
                entries.Add(e);
                if((attr & FileAttributes.Directory)!=0)
                    foreach(string child in Directory.EnumerateFileSystemEntries(path))stack.Push(child);
            }
            return entries;
        }

        private static void Save(RegistryKey key,List<Entry> entries)
        {
            using(var stream=new MemoryStream())
            {
                using(var writer=new BinaryWriter(new GZipStream(stream,CompressionMode.Compress,true)))
                {
                    writer.Write(entries.Count);
                    foreach(var e in entries)
                    {
                        writer.Write(e.Path);writer.Write(e.Id);
                        writer.Write(e.Before.Length);writer.Write(e.Before);
                        writer.Write(e.After==null?0:e.After.Length);
                        if(e.After!=null)writer.Write(e.After);
                    }
                }
                var bytes=stream.ToArray();
                key.SetValue(Value,bytes,RegistryValueKind.Binary);
                key.Flush();
                if(!bytes.SequenceEqual((byte[])key.GetValue(Value)))throw new IOException("Копия прав не подтверждена.");
            }
        }

        private static byte[] Block(BinaryReader reader)
        {
            int length=reader.ReadInt32();
            if(length==0)return null;
            if(length<20 || length>131072)throw new InvalidDataException("Повреждена копия прав.");
            byte[] data=reader.ReadBytes(length);
            if(data.Length!=length || new RawSecurityDescriptor(data,0).DiscretionaryAcl==null)
                throw new InvalidDataException("Неверная копия разрешений.");
            return data;
        }

        private static List<Entry> Load(byte[] bytes)
        {
            var entries=new List<Entry>();
            using(var reader=new BinaryReader(new GZipStream(new MemoryStream(bytes),CompressionMode.Decompress)))
            {
                int count=reader.ReadInt32();
                if(count<=0) throw new InvalidDataException("Копия пуста.");
                for(int n=0;n<count;n++)
                {
                    var e=new Entry{Path=reader.ReadString(),Id=reader.ReadString(),Before=Block(reader),After=Block(reader)};
                    if(e.Before==null)throw new InvalidDataException("Отсутствуют исходные права.");
                    entries.Add(e);
                }
                if(reader.BaseStream.ReadByte()!=-1)throw new InvalidDataException("Лишние данные в копии.");
            }
            return entries;
        }

        internal static bool Available()
        {
            using(var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            using(var key=machine.OpenSubKey(Key))
                return key!=null && key.GetValueNames().Contains(Value);
        }

        internal static LibraryInstallResult Run(bool restore,Func<LibraryInstallResult> grant,Action<string> progress)
        {
            using(var mutex=new Mutex(false,@"Global\BARS.FolderPermissions.V1"))
            {
                try { if(!mutex.WaitOne(0))throw new IOException("Разрешения уже изменяются."); }
                catch(AbandonedMutexException) { }
                try
                {
                    using(var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                    using(var key=machine.CreateSubKey(Key))
                    {
                        byte[] bytes=key.GetValue(Value) as byte[];
                        if(!restore && key.GetValueNames().Contains(Value,StringComparer.OrdinalIgnoreCase))throw new IOException("Уже есть исходная копия. Сначала выполни откат.");
                        var roots=BarsFolderPermissions.BackupRoots();
                        var current=Capture(roots);
                        if(!restore)
                        {
                            if(current.Count==0)throw new IOException("Папки для резервирования не найдены.");
                            Save(key,current);
                            if(progress!=null)progress("Исходные права сохранены. Объектов: "+current.Count);
                            try { return grant(); }
                            finally
                            {
                                int missing=0;
                                foreach(var e in current)
                                {
                                    try { e.After=Inspect(e,false); }
                                    catch(IOException) { missing++; }
                                    catch(Win32Exception) { missing++; }
                                }
                                Save(key,current);
                                if(missing>0)throw new IOException("Не удалось подтвердить права после изменения. Объектов: "+missing);
                            }
                        }
                        if(bytes==null)throw new IOException("Нет сохранённых разрешений. Изменения не выполнялись.");
                        var saved=Load(bytes);
                        var lookup=current.ToDictionary(e=>e.Path,StringComparer.OrdinalIgnoreCase);
                        foreach(var e in saved)
                        {
                            Entry actual;
                            if(!lookup.TryGetValue(e.Path,out actual) || actual.Id!=e.Id ||
                                (Dacl(actual.Before)!=Dacl(e.Before) && (e.After==null || Dacl(actual.Before)!=Dacl(e.After))))
                                throw new IOException("Объект отсутствует, заменён или права изменены. Копия сохранена: "+e.Path);
                        }
                        // Restore the parent before Windows recomputes a child's inherited entries.
                        foreach(var e in saved)
                        {
                            LibraryCancellation.Check();
                            if(Dacl(lookup[e.Path].Before)!=Dacl(e.Before))Inspect(e,true);
                        }
                        foreach(var e in saved)
                            if(Dacl(Inspect(e,false))!=Dacl(e.Before))throw new IOException("Проверь разрешения: "+e.Path);
                        key.DeleteValue(Value);
                        if(progress!=null)progress("Исходные разрешения проверены. Объектов: "+saved.Count);
                        return new LibraryInstallResult{ExitCode=0,Message="Restored="+saved.Count,State=LibraryState.Unknown};
                    }
                }
                finally {mutex.ReleaseMutex();}
            }
        }
    }
}
