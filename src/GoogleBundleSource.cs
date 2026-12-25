using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
namespace ServiceTool
{
 internal enum BundleCloud {Yandex,Google,Both}
 internal sealed class GoogleBundleSource
 {
  internal const string FolderId="1hj5s-9_-d6bsKGupCwjLVHgKp976qUt4";
  readonly Dictionary<string,string> ids=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  internal static string ReadText(string url,CancellationToken token,string apiKey=null)
  {
   for(int attempt=0;;attempt++){
    var request=(HttpWebRequest)WebRequest.Create(url);
    if (!String.IsNullOrEmpty(apiKey)) request.Headers["X-Goog-Api-Key"] = apiKey;
    request.Timeout=request.ReadWriteTimeout=30000;request.UserAgent="Bars-Automation-Manager";request.ServicePoint.ConnectionLimit=6;request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
    try{using(token.Register(()=>request.Abort())){token.ThrowIfCancellationRequested();using(var response=request.GetResponse())using(var reader=new StreamReader(response.GetResponseStream(),Encoding.UTF8)){var builder=new StringBuilder();var buffer=new char[8192];int n;while((n=reader.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();if(builder.Length+n>16*1024*1024)throw new InvalidDataException("Слишком большой ответ Google");builder.Append(buffer,0,n);}return builder.ToString();}}}
    catch(WebException ex){token.ThrowIfCancellationRequested();var response=ex.Response as HttpWebResponse;int status=response==null?0:(int)response.StatusCode;if(response!=null)response.Dispose();if(attempt>=3||(status!=0&&status!=429&&status<500))throw;if(token.WaitHandle.WaitOne((1<<attempt)*1000))token.ThrowIfCancellationRequested();}
   }
  }
  internal static object[] Parse(string html)
  {
   var match=Regex.Match(html,@"window\['_DRIVE_ivd'\]\s*=\s*'((?:\\.|[^'])*)'",RegexOptions.Singleline);
   if(!match.Success)throw new InvalidDataException("Google не предоставил публичный каталог. Проверьте доступ к папке.");
   // Decode the enclosing JavaScript string once. JSON may still contain escapes such as \u0026.
   string data=Regex.Replace(match.Groups[1].Value,@"\\(?:x([0-9a-fA-F]{2})|u([0-9a-fA-F]{4})|(['\\/]))",escape=>
   {
    if(escape.Groups[3].Success)return escape.Groups[3].Value;
    string hex=escape.Groups[1].Success?escape.Groups[1].Value:escape.Groups[2].Value;
    return ((char)Convert.ToInt32(hex,16)).ToString();
   });
   var all=new JavaScriptSerializer {MaxJsonLength=16*1024*1024,RecursionLimit=256}.DeserializeObject(data) as object[];
   if(all==null||all.Length<2||(all[0]!=null&&!(all[0] is object[])))throw new InvalidDataException("Получен неполный каталог Google Диска.");
   if(all[1]!=null)throw new InvalidDataException("Для многостраничного каталога Google Диска укажи ключ Drive API в BARS_GOOGLE_DRIVE_API_KEY или выбери Яндекс Диск.");
   return all[0] as object[]??new object[0];
  }
  internal static IEnumerable<object[]> DrivePages(string folderId, Func<string, string> fetch, CancellationToken token)
  {
   var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
   var seen = new HashSet<string>(StringComparer.Ordinal);
   string next = null;
   int count = 0;
   do
   {
    token.ThrowIfCancellationRequested();
    string url = "https://www.googleapis.com/drive/v3/files?spaces=drive&pageSize=100" +
        "&fields=nextPageToken,incompleteSearch,files(id,name,mimeType,size,version,sha256Checksum)" +
        "&q=" + Uri.EscapeDataString("'" + folderId + "' in parents and trashed = false");
    if (next != null) url += "&pageToken=" + Uri.EscapeDataString(next);
    var page = serializer.DeserializeObject(fetch(url)) as Dictionary<string, object>;
    object values;
    if (page == null || !page.TryGetValue("files", out values) || !(values is object[]) ||
        (page.ContainsKey("incompleteSearch") && Equals(page["incompleteSearch"], true)))
     throw new InvalidDataException("Drive API вернул неполный каталог.");
    foreach (var entry in (object[])values)
    {
     token.ThrowIfCancellationRequested();
     var file = entry as Dictionary<string, object>;
     if (file == null || ++count > 20000) throw new InvalidDataException("Некорректный каталог Google Диска.");
     var row = new object[16];
     row[0] = file["id"];
     row[2] = file["name"];
     row[3] = file["mimeType"];
     if (file.TryGetValue("size", out values)) row[13] = values;
     if (file.TryGetValue("version", out values)) row[14] = values;
     if (file.TryGetValue("sha256Checksum", out values)) row[15] = values;
     yield return row;
    }
    next = page.TryGetValue("nextPageToken", out values) ? Convert.ToString(values) : null;
    if (String.IsNullOrEmpty(next)) next = null;
    else if (!seen.Add(next) || seen.Count >= 300) throw new InvalidDataException("Drive API повторил страницу или превышен предел каталога.");
   } while (next != null);
  }

  internal static BundleRemoteFile IndependentFile(string path, long size, string id, object[] row)
  {
   string version = row != null && row.Length > 14 ? Convert.ToString(row[14]) : null;
   string sha = row != null && row.Length > 15 ? row[15] as string : null;
   if (!String.IsNullOrEmpty(sha) && (sha.Length != 64 || sha.Any(c => !Uri.IsHexDigit(c))))
    throw new InvalidDataException("Некорректная контрольная сумма Google Диска.");
   long revision;
   string transferId = Guid.NewGuid().ToString("N");
   if (Int64.TryParse(version, out revision) && revision > 0)
    using (var hash = System.Security.Cryptography.SHA256.Create())
    {
     string identity = "google:" + id + ":" + revision + ":" + size;
     transferId = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").ToLowerInvariant();
    }
   return new BundleRemoteFile { Path = path, Size = size, Sha256 = sha, TransferId = transferId };
  }

  internal static object[] CompletePublicPage(object[] rows, string html, string path,
      IDictionary<string,BundleRemoteFile> expected, bool selectedOnly = false)
  {
   var result = rows.ToList();
   var existing = new HashSet<string>(rows.OfType<object[]>().Select(row => row[0] as string), StringComparer.Ordinal);
   foreach (Match entry in Regex.Matches(html, @"<div class=""flip-entry"" id=""entry-([a-zA-Z0-9_-]+)""[^>]*>[\s\S]*?<div class=""flip-entry-title"">([^<]+)</div>"))
   {
    string id = entry.Groups[1].Value;
    if (!existing.Add(id)) continue;
    string name = WebUtility.HtmlDecode(entry.Groups[2].Value);
    if (String.IsNullOrEmpty(name) || name.Contains("/")) throw new InvalidDataException("Некорректное имя Google");
    string relative = path + "/" + name;
    BundleRemoteFile known;
    if (selectedOnly && !expected.ContainsKey(relative)) continue;
    if (!expected.TryGetValue(relative, out known) || String.IsNullOrEmpty(known.Sha256))
     throw new InvalidDataException("Нет проверенных метаданных Google для " + relative + ". Для полного каталога используй Google Drive API.");
    var row = new object[16];
    row[0] = id;
    row[2] = name;
    row[3] = "application/octet-stream";
    row[13] = known.Size;
    result.Add(row);
   }
   return result.ToArray();
  }

  static object[] PublicPage(string id, string path, IDictionary<string,BundleRemoteFile> expected, CancellationToken token, bool selectedOnly)
  {
   var rows = Parse(ReadText("https://drive.google.com/drive/folders/" + id, token));
   // The public folder page can stop at 50 entries without a continuation token.
   if (rows.Length < 50) return rows;
   return CompletePublicPage(rows, ReadText("https://drive.google.com/embeddedfolderview?id=" + id, token), path, expected, selectedOnly);
  }

  internal List<BundleRemoteFile> Scan(IEnumerable<BundleRemoteFile> manifest,CancellationToken token,Action<string> log,bool independentTools=false,bool toolsOnly=false,bool selectedOnly=false)
  {
   var nextIds = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
   string apiKey = Environment.GetEnvironmentVariable("BARS_GOOGLE_DRIVE_API_KEY");
   var expected=manifest.ToDictionary(f=>f.Path,StringComparer.OrdinalIgnoreCase);var result=new List<BundleRemoteFile>();
   var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   if (selectedOnly)
    foreach (string file in expected.Keys)
     for (int i=file.LastIndexOf('/'); i>0; i=file.LastIndexOf('/',i-1))
      directories.Add(file.Substring(0,i));
   var pending=new Queue<string[]>();pending.Enqueue(new[]{FolderId,""});var seen=new HashSet<string>();var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int count=0;
   while(pending.Count>0){token.ThrowIfCancellationRequested();var batch=new List<string[]>();while(batch.Count<4&&pending.Count>0)batch.Add(pending.Dequeue());
    var pages = batch.Select(directory => System.Threading.Tasks.Task.Run(() => String.IsNullOrWhiteSpace(apiKey)
        ? PublicPage(directory[0], directory[1], expected, token, selectedOnly)
        : DrivePages(directory[0], url => ReadText(url, token, apiKey), token).Cast<object>().ToArray(), token)).ToArray();
    try { System.Threading.Tasks.Task.WaitAll(pages); }
    catch (AggregateException)
    {
     token.ThrowIfCancellationRequested();
     int failed = Array.FindIndex(pages, task => task.IsFaulted);
     if (failed < 0) throw;
     string path = batch[failed][1];
     Exception error = pages[failed].Exception.GetBaseException();
     throw new IOException("Не удалось прочитать папку Google Диска " + (path.Length == 0 ? "/" : path) + ". " + error.Message, error);
    }
    for(int page=0;page<batch.Count;page++){var directory=batch[page];if(!seen.Add(directory[0]))throw new InvalidDataException("Повтор папки Google");
    object[] rows = pages[page].Result;
    foreach(object value in rows){
     var row=value as object[];if(row==null||row.Length<14)throw new InvalidDataException("Неизвестный формат каталога Google");
     string id=row[0] as string,name=row[2] as string,type=row[3] as string;if(id==null||!Regex.IsMatch(id,@"^[a-zA-Z0-9_-]+$")||String.IsNullOrEmpty(name)||name.Contains("/"))throw new InvalidDataException("Некорректное имя Google");
     string path=directory[1]+"/"+name;
     if(selectedOnly && !directories.Contains(path) && !expected.ContainsKey(path))continue;
     YandexBundleSource.LocalPath(Path.Combine(Path.GetTempPath(),"bars-google-check"),path);
     if(!paths.Add(path)||++count>20000)throw new InvalidDataException("Повтор или слишком большой каталог Google");
     if(path.Equals("/.bars-download",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Источник использует служебную папку");
     if(type=="application/vnd.google-apps.folder"){if(toolsOnly&&!(directory[1].Length==0&&name.Equals("_tools",StringComparison.OrdinalIgnoreCase)))continue;if(!path.Equals("/Журнал установки библиотек",StringComparison.OrdinalIgnoreCase))pending.Enqueue(new[]{id,path});continue;}

     if (row[13] == null) continue;
     long size=Convert.ToInt64(row[13]);BundleRemoteFile reference;
     if (expected.TryGetValue(path, out reference) && reference.Size == size && !String.IsNullOrEmpty(reference.Sha256) &&
         (path.StartsWith("/_tools/", StringComparison.OrdinalIgnoreCase) || BundlePackageIdentity.IsDynamicLibraryArchive(path)))
     {
      string googleHash = row.Length > 15 ? row[15] as string : null;
      if (String.IsNullOrEmpty(googleHash) || String.Equals(googleHash,reference.Sha256,StringComparison.OrdinalIgnoreCase))
      {
       nextIds[path] = id;
       result.Add(new BundleRemoteFile {Path=path,Size=size,Sha256=reference.Sha256});
       continue;
      }
     }
     if(independentTools&&path.StartsWith("/_tools/",StringComparison.OrdinalIgnoreCase))
     {
      if(directory[1].Equals("/_tools",StringComparison.OrdinalIgnoreCase)&&ToolArchives.Supports(path))
      {
       nextIds[path]=id;
       result.Add(IndependentFile(path,size,id,String.IsNullOrWhiteSpace(apiKey)?null:row));
      }
      continue;
     }
     if(independentTools&&directory[1].Equals("/_libraries",StringComparison.OrdinalIgnoreCase)&&BundlePackageIdentity.IsDynamicLibraryArchive(path))
     {
      nextIds[path]=id;
      result.Add(IndependentFile(path,size,id,String.IsNullOrWhiteSpace(apiKey)?null:row));
      continue;
     }
     bool matched = expected.TryGetValue(path, out reference) && reference.Size == size;
     if (independentTools && !toolsOnly && !String.IsNullOrWhiteSpace(apiKey) && IsKitPath(path))
     {
      var actual = IndependentFile(path,size,id,row);
      if (!String.IsNullOrEmpty(actual.Sha256)) { nextIds[path]=id; result.Add(actual); continue; }
     }
     if(!matched){if(log!=null)log("Google: файл не подтверждён каталогом SHA-256 и пропущен: "+path);continue;}
     nextIds[path]=id;result.Add(new BundleRemoteFile {Path=path,Size=size,Sha256=reference.Sha256});
    }
   }
   }
   ids.Clear();
   foreach (var entry in nextIds) ids.Add(entry.Key, entry.Value);
   return result;
  }
  private static readonly string[] KitBranches = {"/_libraries/", "/_soft/", "/_barsmanager/", "/_wallpers/"};
  private static bool IsKitPath(string path)
  {
   return BundleRemoteFile.IsSqlPath(path) ||
    KitBranches.Any(branch => path.StartsWith(branch, StringComparison.OrdinalIgnoreCase));
  }
  static string ReadLimited(StreamReader reader,CancellationToken token){var builder=new StringBuilder();var buffer=new char[4096];int n;while((n=reader.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();if(builder.Length+n>1024*1024)throw new IOException("Слишком большой ответ подтверждения Google");builder.Append(buffer,0,n);}return builder.ToString();}
  internal static Uri ConfirmationLink(string html)
  {
     var form=Regex.Match(html,@"<form[^>]*action=""([^""]+)""[^>]*>(.*?)</form>",RegexOptions.Singleline|RegexOptions.IgnoreCase);
     if(!form.Success)throw new IOException("Google ограничил скачивание или требует вход. Можно выбрать Яндекс.");
     Uri action;if(!Uri.TryCreate(WebUtility.HtmlDecode(form.Groups[1].Value),UriKind.Absolute,out action)||action.Scheme!="https"||action.Host!="drive.usercontent.google.com")throw new IOException("Неподдерживаемое подтверждение Google");
     var fields=new List<string>();foreach(Match input in Regex.Matches(form.Groups[2].Value,@"<input\b[^>]*>",RegexOptions.IgnoreCase)){
      var name=Regex.Match(input.Value,@"\bname=""([^""]+)""");var val=Regex.Match(input.Value,@"\bvalue=""([^""]*)""");if(name.Success&&val.Success)fields.Add(Uri.EscapeDataString(WebUtility.HtmlDecode(name.Groups[1].Value))+"="+Uri.EscapeDataString(WebUtility.HtmlDecode(val.Groups[1].Value)));
     }if(fields.Count==0)throw new IOException("Google не предоставил параметры скачивания");return new Uri(action.GetLeftPart(UriPartial.Path)+"?"+String.Join("&",fields));
  }
  internal Uri DownloadLink(BundleRemoteFile file,CancellationToken token)
  {
   string id;if(!ids.TryGetValue(file.Path,out id))throw new IOException("Файл не найден на Google; требуется проверка каталога");
   string url="https://drive.google.com/uc?export=download&id="+id;
   var request=(HttpWebRequest)WebRequest.Create(url);request.Method="GET";request.AddRange(0,0);request.Timeout=60000;request.ReadWriteTimeout=30000;request.ServicePoint.ConnectionLimit=6;
   using(token.Register(()=>request.Abort())){token.ThrowIfCancellationRequested();using(var response=(HttpWebResponse)request.GetResponse()){
    if(!(response.ContentType??"").StartsWith("text/html",StringComparison.OrdinalIgnoreCase))return response.ResponseUri;
    using(var reader=new StreamReader(response.GetResponseStream())){
     return ConfirmationLink(ReadLimited(reader,token));
    }
   }}
  }
 }
 internal sealed class BundleCloudSource
 {
  readonly GoogleBundleSource google=new GoogleBundleSource();readonly YandexBundleSource yandex=new YandexBundleSource();
  internal static List<BundleRemoteFile> CurrentLibraries(IEnumerable<BundleRemoteFile> files)
  {
   var selected = new List<BundleRemoteFile>();
   var positions = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
   foreach (var file in files)
   {
    if(!LibraryCatalog.CurrentBundlePath(file.Path)) continue;
    string key,version;
    if(!BundleMaintenance.CloudVersion(file,out key,out version)) { selected.Add(file); continue; }
    int index;
    if (!positions.TryGetValue(key,out index)) { positions.Add(key,selected.Count); selected.Add(file); continue; }
    string oldKey,oldVersion;
    BundleMaintenance.CloudVersion(selected[index],out oldKey,out oldVersion);
    if(LibraryVersions.Compare(version,oldVersion)>0) selected[index]=file;
   }
   return selected;
  }
  internal List<BundleRemoteFile> YandexFiles,GoogleFiles;
  internal static List<BundleRemoteFile> Baseline()
  {
   using(var stream=typeof(BundleCloudSource).Assembly.GetManifestResourceStream("BARS.BundleManifest.json")){
    if(stream==null)throw new IOException("Не найден проверенный каталог SHA-256");using(var reader=new StreamReader(stream)){
     var raw=new JavaScriptSerializer().DeserializeObject(reader.ReadToEnd()) as object[];
     return raw.Select(value=>{var item=(Dictionary<string,object>)value;return new BundleRemoteFile {Path=(string)item["Path"],Size=Convert.ToInt64(item["Size"]),Sha256=(string)item["Sha256"]};}).ToList();
    }
   }
  }
  internal List<BundleRemoteFile> Scan(BundleCloud cloud,CancellationToken token,Action<string> log,IEnumerable<BundleRemoteFile> expected=null,bool includeSoft=false)
  {
   includeSoft=includeSoft || (expected!=null && expected.Any(file=>BundleRemoteFile.IsBarsPackage(file.Path)));
   if(cloud!=BundleCloud.Google)YandexFiles=CurrentLibraries(yandex.Scan(token,"/",path=>includeSoft||!BundleRemoteFile.IsBarsPackage(path)));
   if(cloud!=BundleCloud.Yandex)
   {
    bool independent = expected == null && cloud == BundleCloud.Google;
    var reference = (cloud == BundleCloud.Both ? YandexFiles :
        expected ?? ReadGoogleReference(token, log, includeSoft)).ToList();
    GoogleFiles = CurrentLibraries(google.Scan(reference, token, log, independent, selectedOnly:expected!=null && cloud==BundleCloud.Google));
    if(cloud==BundleCloud.Google)
    {
     var confirmed=new HashSet<string>(GoogleFiles.Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
     foreach(var file in reference.Where(f=>(expected!=null||f.Group!="Утилиты")&&!confirmed.Contains(f.Path)))
      log("На Google Диске нет подтверждённой копии. Проверь Яндекс Диск: "+file.Path);
    }
   }
   if(cloud==BundleCloud.Both){var g=GoogleFiles.ToDictionary(f=>f.Path,StringComparer.OrdinalIgnoreCase);foreach(var file in YandexFiles)if(!g.ContainsKey(file.Path))log("Нет подтверждённой копии на Google: "+file.Path);log("Каталоги зеркал сверены по путям и размерам. Содержимое Google проверяется по SHA-256 после скачивания.");}
   if(cloud==BundleCloud.Google)log("Для разделов комплекта со сверкой зеркал используется эталонный SHA-256. Архивы утилит Google читаются из его собственного каталога.");
   return cloud==BundleCloud.Google?GoogleFiles:YandexFiles;
  }
  private List<BundleRemoteFile> ReadGoogleReference(CancellationToken token, Action<string> log, bool includeSoft)
  {
   return ReferenceOrBaseline(() =>
   {
    YandexFiles = CurrentLibraries(yandex.Scan(token, "/", path => includeSoft || !BundleRemoteFile.IsBarsPackage(path)));
    return YandexFiles;
   }, token, log);
  }
  internal static List<BundleRemoteFile> ReferenceOrBaseline(Func<List<BundleRemoteFile>> read, CancellationToken token, Action<string> log)
  {
   token.ThrowIfCancellationRequested();
   try
   {
    return read();
   }
   catch (Exception error)
   {
    token.ThrowIfCancellationRequested();
    if (!IsNetworkFailure(error)) throw;
    if (log != null) log("Яндекс Диск недоступен. Для сверки Google используется встроенный каталог SHA-256.");
    return Baseline();
   }
  }
  internal List<BundleRemoteFile> ScanGoogleSql(CancellationToken token,Action<string> log,bool includeSoft=false)
  {
   var reference = ReadGoogleReference(token, log, includeSoft);
   GoogleFiles=CurrentLibraries(google.Scan(reference,token,log,independentTools:true));
   if(includeSoft)
    return reference.Where(file=>file.Group!="Утилиты"&&!BundleRemoteFile.IsSoftContent(file.Path))
        .Concat(GoogleFiles.Where(file=>file.Group=="Утилиты"||BundleRemoteFile.IsSoftContent(file.Path))).ToList();
   return reference.Where(f=>f.Group!="Утилиты").Concat(GoogleFiles.Where(f=>f.Group=="Утилиты")).ToList();
  }
  internal List<BundleRemoteFile> ScanGoogleTools(CancellationToken token,Action<string> log)
  {
   GoogleFiles=google.Scan(new BundleRemoteFile[0],token,null,true,true);
   return GoogleFiles;
  }
  internal static bool IsNetworkFailure(Exception ex){return ex is WebException||ex is IOException;}
  internal bool Ready(BundleCloud cloud){return cloud==BundleCloud.Google?GoogleFiles!=null:YandexFiles!=null;}
  internal bool Contains(BundleCloud cloud,BundleRemoteFile file){var list=cloud==BundleCloud.Google?GoogleFiles:YandexFiles;return list!=null&&list.Any(f=>f.Path==file.Path&&f.Size==file.Size&&
      (file.Sha256!=null ? String.Equals(f.Sha256,file.Sha256,StringComparison.OrdinalIgnoreCase) :
          f.Sha256==null&&f.TransferId==file.TransferId));}
  internal BundleTransfer Transfer(BundleCloud cloud){return cloud==BundleCloud.Google?new BundleTransfer(google.DownloadLink):new BundleTransfer(yandex);}
 }
}
