using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
namespace ServiceTool
{
    internal static class BundleSession
    {
        static readonly object gate=new object();
        static string PathIn(string root,string name){return YandexBundleSource.LocalPath(root,"/.bars-download/"+name);}
        internal static string StateFolder(string root)
        {
            string full = Path.GetFullPath(root);
            string path = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                string key = BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(path))).Replace("-", "");
                return Path.Combine(ApplicationStorage.DirectoryPath, "BundleTransfers", key);
            }
        }

        internal static IDisposable Begin(string root, Action<string> report)
        {
            root = Path.GetFullPath(root);
            string state = StateFolder(root);
            Directory.CreateDirectory(state);
            var handle = new FileStream(Path.Combine(state, "active.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return new TransferSession(root, report, handle);
        }

        internal static void CleanIdle(string root, Action<string> report)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root)) return;
                if (!Directory.Exists(Path.GetDirectoryName(PathIn(root, "placeholder")))) return;
                using (Begin(root, report)) { }
            }
            catch (IOException e) { if (report != null) report("Очистка временной папки отложена. " + e.Message); }
            catch (UnauthorizedAccessException e) { if (report != null) report("Очистка временной папки отложена. " + e.Message); }
            catch (ArgumentException e) { if (report != null) report("Проверь путь к комплекту. " + e.Message); }
            catch (InvalidDataException e) { if (report != null) report("Проверь путь к комплекту. " + e.Message); }
        }

        private sealed class TransferSession : IDisposable
        {
            private readonly string root;
            private readonly Action<string> report;
            private FileStream handle;

            internal TransferSession(string root, Action<string> report, FileStream handle)
            {
                this.root = root;
                this.report = report;
                this.handle = handle;
            }

            public void Dispose()
            {
                if (handle == null) return;
                try { Cleanup(root, report); }
                catch (IOException e) { if (report != null) report("Не удалось убрать временную папку. " + e.Message); }
                catch (UnauthorizedAccessException e) { if (report != null) report("Не удалось убрать временную папку. " + e.Message); }
                finally { handle.Dispose(); handle = null; }
            }
        }

        internal static void Cleanup(string root, Action<string> report = null)
        {
            lock(gate)
            {
                string folder=Path.GetDirectoryName(PathIn(root,"placeholder"));
                if (!Directory.Exists(folder)) return;
                string receipts = Path.Combine(folder, "receipts");
                if (Directory.Exists(receipts))
                {
                    ToolsDeployment.SafePath(receipts);
                    string saved = Path.Combine(StateFolder(root), "receipts");
                    Directory.CreateDirectory(saved);
                    foreach (string file in Directory.EnumerateFiles(receipts, "*.xml"))
                    {
                        ToolsDeployment.SafePath(file);
                        string target = Path.Combine(saved, Path.GetFileName(file));
                        if (!File.Exists(target)) File.Copy(file, target);
                    }
                }
                // Old releases stored rollback copies alongside partial files. Refuse
                // to remove any that may be the last copy of a user's package.
                var pending = new Stack<string>();
                pending.Push(folder);
                while (pending.Count != 0)
                    foreach (string item in Directory.EnumerateFileSystemEntries(pending.Pop()))
                    {
                        var attributes = File.GetAttributes(item);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("Временная папка содержит ссылку.");
                        if ((attributes & FileAttributes.Directory) != 0) pending.Push(item);
                        else if (item.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
                                 item.EndsWith(".previous", StringComparison.OrdinalIgnoreCase))
                        {
                            string recovery = Path.Combine(StateFolder(root), "recovery");
                            Directory.CreateDirectory(recovery);
                            string target = Path.Combine(recovery, Guid.NewGuid().ToString("N") + Path.GetExtension(item));
                            File.Move(item, target);
                            if (report != null) report("Резервная копия сохранена: " + target);
                        }
                    }
                Directory.Delete(folder, true);
            }
        }
        internal static HashSet<string> SelectedSoftwareFamilies(IEnumerable<string> saved)
        {
            var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string item in saved)
            {
                int end = item.LastIndexOf('|');
                if (end < 1) continue;
                var file = new BundleRemoteFile { Path = item.Substring(0, end) };
                string family, version;
                if (file.Group == "Программы" && BundleMaintenance.CloudVersion(file, out family, out version))
                    families.Add(family);
            }
            return families;
        }

        internal static bool RestoreSelection(BundleRemoteFile file, bool selectedByScan, bool missing,
            HashSet<string> saved, HashSet<string> softwareFamilies)
        {
            if (saved.Contains(file.Path + "|" + file.Sha256) || (missing && file.Group == "SQL")) return true;
            if (!selectedByScan) return false;
            if (LibraryCatalog.RuntimeForBundle(file.Path) != null) return true;
            string family, version;
            return file.Group == "Программы" && BundleMaintenance.CloudVersion(file, out family, out version)
                && softwareFamilies.Contains(family);
        }

        internal static void Save(string root,IEnumerable<BundleRemoteFile> files)
        {
            string path=PathIn(root,"queue.xml");Directory.CreateDirectory(Path.GetDirectoryName(path));string temp=PathIn(root,"queue-"+Guid.NewGuid().ToString("N")+".tmp");
            var doc=new XmlDocument();var node=doc.CreateElement("queue");node.SetAttribute("source",YandexBundleSource.PublicLink);doc.AppendChild(node);
            foreach(var file in files.Where(file=>file.Sha256!=null)){var item=doc.CreateElement("file");item.SetAttribute("path",file.Path);item.SetAttribute("sha256",file.Sha256);node.AppendChild(item);}
            try{doc.Save(temp);string previous=File.Exists(path)?YandexBundleSource.Hash(path,System.Threading.CancellationToken.None):null;BundlePublication.Publish(temp,path,previous,System.Threading.CancellationToken.None,null);}finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal static HashSet<string> Load(string root)
        {
            string path=PathIn(root,"queue.xml");if(!File.Exists(path))return null;
            if(new FileInfo(path).Length>4*1024*1024)throw new InvalidDataException("Слишком большая сохранённая очередь");
            try
            {
                var settings=new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null};
                using(var reader=XmlReader.Create(path,settings))
                {
                    var doc=new XmlDocument {XmlResolver=null};doc.Load(reader);var node=doc.DocumentElement;
                    if(node==null||node.Name!="queue"||node.GetAttribute("source")!=YandexBundleSource.PublicLink)return null;
                    return new HashSet<string>(node.ChildNodes.OfType<XmlElement>().Where(n=>n.Name=="file").Select(n=>n.GetAttribute("path")+"|"+n.GetAttribute("sha256")),StringComparer.OrdinalIgnoreCase);
                }
            }catch(XmlException){return null;}
        }
    }
}
