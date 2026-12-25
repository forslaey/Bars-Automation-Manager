using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ServiceTool
{
    internal sealed class BundleRemoteFile
    {
        internal string Path;
        internal long Size;
        internal string Sha256;
        internal string TransferId;
        internal static bool IsBarsPackage(string path) { return path.Equals("/_soft/_Bars", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/_soft/_Bars/", StringComparison.OrdinalIgnoreCase); }
        internal static bool IsSqlPath(string path)
        {
            return IsBranch(path,"/_soft/_SQL") || IsBranch(path,"/_sql") || IsBranch(path,"/SQL");
        }
        internal static bool IsSoftContent(string path)
        {
            return path.StartsWith("/_soft/",StringComparison.OrdinalIgnoreCase) && !IsSqlPath(path);
        }
        private static bool IsBranch(string path,string branch)
        {
            return path.Equals(branch,StringComparison.OrdinalIgnoreCase) || path.StartsWith(branch+"/",StringComparison.OrdinalIgnoreCase);
        }
        internal string Group
        {
            get
            {
                if (IsSqlPath(Path)) return "SQL";
                if (IsBranch(Path, DualConnector.Branch)) return DualConnector.BankGroup;
                if (IsBranch(Path, "/_soft/_Drivers")) return "Драйверы ККТ";
                const string softwareRoot = "/_soft/";
                if (Path.StartsWith(softwareRoot, StringComparison.OrdinalIgnoreCase))
                    return Path.IndexOf('/', softwareRoot.Length) < 0 && !IsBarsPackage(Path)
                        ? "Программы" : "Программы, службы и агенты Барс";
                if (Path.StartsWith("/_tools/", StringComparison.OrdinalIgnoreCase)) return "Утилиты";
                if (Path.StartsWith("/_wallpers/", StringComparison.OrdinalIgnoreCase)) return "Обои";
                if (Path.StartsWith("/_barsmanager/", StringComparison.OrdinalIgnoreCase)) return "Запускатель";
                return "Библиотеки";
            }
        }
    }

    // Public metadata only. No OAuth, no execution of downloaded content.
    internal sealed class YandexBundleSource
    {
        internal const string PublicLink="https://disk.yandex.ru/d/gqWQtg7O3cHX6w";
        const string Api="https://cloud-api.yandex.net/v1/disk/public/resources";
        readonly JavaScriptSerializer json=new JavaScriptSerializer { MaxJsonLength=8*1024*1024 };
        internal static string LocalPath(string root,string remote)
        {
            if(String.IsNullOrWhiteSpace(root)||String.IsNullOrEmpty(remote)||!remote.StartsWith("/",StringComparison.Ordinal))throw new InvalidDataException("Некорректный путь комплекта");
            string[] parts=remote.Substring(1).Split('/');
            foreach(string part in parts)
            {
                if(String.IsNullOrEmpty(part)||part=="."||part==".."||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||part.EndsWith(".")||part.EndsWith(" "))throw new InvalidDataException("Небезопасный путь комплекта");
                string name=part.Split('.')[0].ToUpperInvariant();
                if(name=="CON"||name=="PRN"||name=="AUX"||name=="NUL"||Enumerable.Range(1,9).Any(n=>name=="COM"+n||name=="LPT"+n))throw new InvalidDataException("Зарезервированное имя файла");
            }
            string fullRoot=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            string result=Path.GetFullPath(Path.Combine(fullRoot,String.Join(Path.DirectorySeparatorChar.ToString(),parts)));
            if(!result.StartsWith(fullRoot,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Путь за пределами папки комплекта");
            for(string current=Path.GetDirectoryName(result);!String.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
                if(WindowsFilePath.IsReparsePoint(current))throw new IOException("Папка комплекта содержит ссылку: "+current);
            if(WindowsFilePath.IsReparsePoint(result))throw new IOException("Файл комплекта является ссылкой");
            return result;
        }
        internal static string Hash(string file,CancellationToken token)
        {
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))return HashStream(input,token);
        }
        internal static string HashStream(Stream input,CancellationToken token)
        {
            using(var hash=SHA256.Create())
            {
                var buffer=new byte[128*1024];int count;
                while((count=input.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();hash.TransformBlock(buffer,0,count,buffer,0);}
                token.ThrowIfCancellationRequested();hash.TransformFinalBlock(buffer,0,0);return BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant();
            }
        }
        Dictionary<string,object> Get(string suffix,string path,int offset,CancellationToken token)
        {
            for(int attempt=0;;attempt++)
            {
                try{return GetOnce(suffix,path,offset,token);}
                catch(WebException ex)
                {
                    token.ThrowIfCancellationRequested();var response=ex.Response as HttpWebResponse;int code=response==null?0:(int)response.StatusCode;
                    bool transient=code==408||code==429||code>=500||ex.Status==WebExceptionStatus.Timeout||ex.Status==WebExceptionStatus.ConnectFailure||ex.Status==WebExceptionStatus.ReceiveFailure||ex.Status==WebExceptionStatus.ConnectionClosed||ex.Status==WebExceptionStatus.NameResolutionFailure;
                    int delay=(1<<attempt)*1000,seconds;
                    if(response!=null&&Int32.TryParse(response.Headers["Retry-After"],out seconds))delay=Math.Max(delay,Math.Min(60,Math.Max(0,seconds))*1000);
                    if(response!=null)response.Dispose();if(!transient||attempt>=3)throw;
                    if(token.WaitHandle.WaitOne(delay))token.ThrowIfCancellationRequested();
                }
            }
        }
        Dictionary<string,object> GetOnce(string suffix,string path,int offset,CancellationToken token)
        {
            var uri=Api+suffix+"?public_key="+Uri.EscapeDataString(PublicLink)+"&path="+Uri.EscapeDataString(path)+"&limit=100&offset="+offset+(suffix.Length==0?"&sort=name":"");
            var request=(HttpWebRequest)WebRequest.Create(uri);request.Timeout=30000;request.ReadWriteTimeout=30000;
            request.UserAgent="Bars-Automation-Manager";
            using(token.Register(()=>request.Abort()))
            {
                token.ThrowIfCancellationRequested();
                using(var response=request.GetResponse())using(var reader=new StreamReader(response.GetResponseStream(),Encoding.UTF8))
                {
                    var text=new StringBuilder();var buffer=new char[4096];int count;
                    while((count=reader.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();if(text.Length+count>8*1024*1024)throw new InvalidDataException("Слишком большой ответ Яндекс Диска");text.Append(buffer,0,count);}
                    string body = text.ToString();
                    if (suffix.Length == 0) body = RustArchiveProjection.BundlePage(body);
                    return json.Deserialize<Dictionary<string,object>>(body);
                }
            }
        }
        internal List<BundleRemoteFile> Scan(CancellationToken token, string root = "/", Func<string,bool> include = null)
        {
            return ScanPages(root, include, (directory, offset) => Get("", directory, offset, token), token,
                directory => BundleCloudSource.Baseline().Where(file =>
                    String.Equals(file.Path.Substring(0, file.Path.LastIndexOf('/')), directory == "/" ? "" : directory,
                        StringComparison.OrdinalIgnoreCase)).Select(file => file.Path),
                path =>
                {
                    try { return Get("", path, 0, token); }
                    catch (WebException error)
                    {
                        using (var response = error.Response as HttpWebResponse)
                            if (response != null && response.StatusCode == HttpStatusCode.NotFound) return null;
                        throw;
                    }
                });
        }

        internal static List<BundleRemoteFile> ScanPages(string root, Func<string,bool> include,
            Func<string,int,Dictionary<string,object>> readPage, CancellationToken token,
            Func<string,IEnumerable<string>> knownPaths = null, Func<string,Dictionary<string,object>> readFile = null)
        {
            var queue=new Queue<string>();queue.Enqueue(root);var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var files=new List<BundleRemoteFile>();
            while(queue.Count>0)
            {
                token.ThrowIfCancellationRequested();string directory=queue.Dequeue();if(!visited.Add(directory))throw new InvalidDataException("Повтор каталога в ответе источника");
                int expectedTotal = -1;
                int missingSlots = 0;
                for(int offset=0;;)
                {
                    token.ThrowIfCancellationRequested();
                    var page=readPage(directory,offset);var embedded=(Dictionary<string,object>)page["_embedded"];
                    int total = Convert.ToInt32(embedded["total"]);
                    if (total < 0 || total > 20000) throw new InvalidDataException("Некорректный размер каталога");
                    if ((expectedTotal >= 0 && total != expectedTotal) ||
                        (embedded.ContainsKey("offset") && Convert.ToInt32(embedded["offset"]) != offset))
                        throw new InvalidDataException("Каталог Яндекс Диска изменился. Повтори проверку: " + directory);
                    expectedTotal = total;
                    int received = 0;
                    foreach(var value in (System.Collections.IEnumerable)embedded["items"])
                    {
                        token.ThrowIfCancellationRequested();
                        received++;
                        var item=(Dictionary<string,object>)value;string path=(string)item["path"];
                        if(path.Equals("/.bars-download",StringComparison.OrdinalIgnoreCase)||path.StartsWith("/.bars-download/",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Источник использует служебную папку загрузчика");
                        // Validate metadata paths independently of the actual destination.
                        LocalPath(Path.Combine(Path.GetTempPath(),"bars-bundle-path-check"),path);
                        if(!path.StartsWith(directory=="/"?"/":directory+"/",StringComparison.Ordinal)||path.Substring(directory=="/"?1:directory.Length+1).Contains("/"))throw new InvalidDataException("Некорректная вложенность каталога");
                        if(!paths.Add(path))throw new InvalidDataException("Яндекс Диск вернул повторяющийся путь: " + path + ". Повтори проверку каталога.");
                        if (paths.Count > 20000) throw new InvalidDataException("Превышен предел размера каталога");
                        if (include != null && !include(path)) continue;
                        if((string)item["type"]=="dir")
                        {
                            if(!path.Equals("/Журнал установки библиотек",StringComparison.OrdinalIgnoreCase))queue.Enqueue(path);
                        }
                        else if((string)item["type"]=="file")
                        {
                            files.Add(ReadFileMetadata(item, path));
                        }
                        else throw new InvalidDataException("Неизвестный тип ресурса");
                    }
                    int remaining = total - offset;
                    int span = received;
                    if (embedded.ContainsKey("limit"))
                    {
                        // Disk counts unavailable slots in total and offset, even when it omits them from items.
                        int limit = Convert.ToInt32(embedded["limit"]);
                        if (limit <= 0) throw new InvalidDataException("Некорректный размер страницы Яндекс Диска.");
                        span = Math.Min(limit, remaining);
                    }
                    if (received > span || received > remaining)
                        throw new InvalidDataException("Количество файлов в ответе Яндекс Диска изменилось. Повтори проверку: " + directory);
                    missingSlots += span - received;
                    offset += span;
                    if (offset == total) break;
                    if (span == 0) throw new InvalidDataException("Яндекс Диск вернул неполный каталог: " + directory);
                }
                if (missingSlots > 0 && knownPaths != null && readFile != null)
                {
                    foreach (string path in knownPaths(directory))
                    {
                        token.ThrowIfCancellationRequested();
                        if (paths.Contains(path) || (include != null && !include(path))) continue;
                        var item = readFile(path);
                        if (item == null) continue;
                        if (!String.Equals(item["path"] as string, path, StringComparison.Ordinal) || !Equals(item["type"], "file"))
                            throw new InvalidDataException("Некорректный ответ Яндекс Диска для " + path);
                        LocalPath(Path.Combine(Path.GetTempPath(), "bars-bundle-path-check"), path);
                        paths.Add(path);
                        files.Add(ReadFileMetadata(item, path));
                        if (--missingSlots == 0) break;
                    }
                }
            }
            return files.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToList();
        }
        private static BundleRemoteFile ReadFileMetadata(Dictionary<string,object> item, string path)
        {
            string sha = item.ContainsKey("sha256") ? item["sha256"] as string : null;
            long size = Convert.ToInt64(item["size"]);
            if (size < 0 || sha == null || sha.Length != 64 || sha.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidDataException("Нет надёжных метаданных файла: " + path);
            return new BundleRemoteFile { Path = path, Size = size, Sha256 = sha.ToLowerInvariant() };
        }

        internal Uri DownloadLink(BundleRemoteFile file,CancellationToken token)
        {
            var item=Get("/download",file.Path,0,token);Uri uri;
            if(!Uri.TryCreate(item["href"] as string,UriKind.Absolute,out uri)||uri.Scheme!=Uri.UriSchemeHttps||!String.IsNullOrEmpty(uri.UserInfo))throw new InvalidDataException("Некорректная ссылка скачивания");
            return uri;
        }
    }
}
