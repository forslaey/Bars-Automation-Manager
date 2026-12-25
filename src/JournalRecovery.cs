using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ServiceTool
{
    // Each destination belongs to one session. Immutable batches remain under logs
    // when an editor or backup program holds a destination open across shutdown.
    internal sealed class JournalRecovery
    {
        private readonly string root, folder, prefix;
        private long sequence;
        internal JournalRecovery(string root, string session)
        {
            this.root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            folder = Path.Combine(root, ".pending");
            prefix = session;
        }

        internal bool HasWork { get { try { return Directory.Exists(folder) && Directory.EnumerateFiles(folder,"*.queue").Any(); } catch(Exception e) { if(!StorageFailure(e)) throw; return true; } } }

        internal static bool StorageFailure(Exception e)
        { return e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException; }

        internal void Save(string path, byte[] payload)
        {
            Directory.CreateDirectory(folder);
            string name = Path.Combine(folder,prefix + "-" + (++sequence).ToString("D12") + ".queue");
            string temp = name + ".tmp";
            try
            {
                using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using (var data = new BinaryWriter(stream,Encoding.UTF8))
                {
                    data.Write((long)-1);
                    data.Write(Contained(path).Substring(root.Length));
                    data.Write(payload);
                    data.Flush(); stream.Flush(true);
                }
                File.Move(temp,name);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private string Contained(string path)
        {
            string full = Path.GetFullPath(path);
            if (!full.StartsWith(root,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Путь журнала вне папки logs.");
            ToolsDeployment.SafePath(full);
            return full;
        }

        internal HashSet<string> Replay()
        {
            var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(folder)) return blocked;
            var unreadableSessions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in Directory.GetFiles(folder,"*.queue").OrderBy(p=>p,StringComparer.Ordinal))
            {
                string stem=Path.GetFileNameWithoutExtension(name);
                int separator=stem.LastIndexOf('-');
                string owner=separator<0 ? stem : stem.Substring(0,separator);
                if(unreadableSessions.Contains(owner)) continue;
                string target = null;
                try
                {
                    using (var stream = new FileStream(name,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                    using (var data = new BinaryReader(stream,Encoding.UTF8,true))
                    {
                        long offset = data.ReadInt64();
                        target = Contained(Path.Combine(root,data.ReadString()));
                        if (blocked.Contains(target)) continue;
                        long start = stream.Position;
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        using (var output = new FileStream(target,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read))
                        {
                            if (output.Length == 0) output.Write(new byte[]{0xef,0xbb,0xbf},0,3);
                            if (offset == -1)
                            {
                                output.Flush(true);
                                offset = output.Length;
                                stream.Position = 0;
                                using(var header = new BinaryWriter(stream,Encoding.UTF8,true)) header.Write(offset);
                                stream.Flush(true); stream.Position = start;
                            }
                            long copied = output.Length-offset;
                            if (offset < 0 || copied < 0 || copied > stream.Length-start) throw new IOException("Изменился файл журнала, отложенные записи сохранены.");
                            output.Position=offset;
                            var expected=new byte[8192]; var actual=new byte[8192];
                            while(copied>0)
                            {
                                int count=(int)Math.Min(copied,expected.Length);
                                if(stream.Read(expected,0,count)!=count || output.Read(actual,0,count)!=count) throw new EndOfStreamException();
                                for(int i=0;i<count;i++) if(actual[i]!=expected[i]) throw new IOException("Изменилось содержимое журнала.");
                                copied-=count;
                            }
                            stream.CopyTo(output); output.Flush(true);
                        }
                    }
                    File.Delete(name);
                }
                catch (FileNotFoundException) { if(File.Exists(name) && target!=null) blocked.Add(target); }
                catch(Exception e)
                {
                    if (!StorageFailure(e) && !(e is InvalidDataException || e is FormatException)) throw;
                    if(target!=null) blocked.Add(target);
                    else
                    {
                        unreadableSessions.Add(owner);
                        if(owner==prefix) blocked.Add("*");
                        System.Diagnostics.Trace.WriteLine("Не удалось восстановить пакет журнала "+Path.GetFileName(name)+": "+e.GetType().Name);
                    }
                }
            }
            try { Directory.Delete(folder,false); } catch(IOException) { } catch(UnauthorizedAccessException) { }
            return blocked;
        }

        internal Mutex CreateMutex()
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return new Mutex(false,@"Local\BARS.Journal."+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(root.ToUpperInvariant())),0,16).Replace("-",""));
        }
    }
}
