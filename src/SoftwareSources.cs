using System;
using System.Collections;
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
    internal static class SoftwareSources
    {
        internal static string CacheFolder { get { return Path.Combine(ApplicationStorage.DirectoryPath,"SoftwareCache"); } }
        internal const string ChromeReleaseUrl = "https://versionhistory.googleapis.com/v1/chrome/platforms/win64/channels/stable/versions/all/releases?filter=endtime%3Dnone%2Cfraction%3D1&order_by=version%20desc&pageSize=1";
        internal static bool Allowed(string id, Uri uri)
        {
            if (uri == null || uri.Scheme != "https" || !uri.IsDefaultPort || !String.IsNullOrEmpty(uri.UserInfo)) return false;
            string host = uri.DnsSafeHost.ToLowerInvariant();
            if(id=="chrome")return host=="versionhistory.googleapis.com" && uri.AbsolutePath.StartsWith("/v1/chrome/platforms/win64/channels/stable/",StringComparison.Ordinal) || host=="dl.google.com" && uri.AbsolutePath.Equals("/dl/chrome/install/googlechromestandaloneenterprise64.msi",StringComparison.OrdinalIgnoreCase);
            if (id == "notepad" || id == "7zip")
            {
                string repo = id == "notepad" ? "notepad-plus-plus/notepad-plus-plus" : "ip7z/7zip";
                return host == "api.github.com" && uri.AbsolutePath.StartsWith("/repos/"+repo+"/releases/",StringComparison.Ordinal) ||
                    host == "github.com" && Regex.IsMatch(uri.AbsolutePath, "^/"+Regex.Escape(repo)+@"/releases/(?:latest|(?:tag|expanded_assets)/v?\d+(?:\.\d+){1,3})$") ||
                    host == "github.com" && uri.AbsolutePath.StartsWith("/"+repo+"/releases/download/",StringComparison.Ordinal) ||
                    host == "release-assets.githubusercontent.com" || host == "objects.githubusercontent.com";
            }
            return id == "rudesktop" ? host == "rudesktop.ru" || host == "storage.rudesktop.ru" : id == "anydesk" && (host == "download.anydesk.com" || host == "anydesk.com");
        }
        private static T ReadOfficialResponse<T>(string id, string url, Func<HttpWebResponse,T> read,
            CancellationToken token=default(CancellationToken),long offset=0,string validator=null)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            for (int i=0;i<6;i++)
            {
                LibraryCancellation.Check();
                token.ThrowIfCancellationRequested();
                Uri uri;
                if (!Uri.TryCreate(url,UriKind.Absolute,out uri) || !Allowed(id,uri)) throw new InvalidDataException("Источник или перенаправление не входит в официальный список");
                var request=(HttpWebRequest)WebRequest.Create(uri);
                request.UserAgent="Bars-Automation-Manager";
                request.AllowAutoRedirect=false;
                request.Timeout=10000;
                request.ReadWriteTimeout=10000;
                if(validator==null)request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
                else if(offset>0)
                {
                    request.AddRange(offset);
                    request.Headers[HttpRequestHeader.IfRange]=validator;
                }
                string redirect=null;
                T result=ReadResponse(request,token,response=>
                {
                    int code=(int)response.StatusCode;
                    if(code>=300 && code<=399)
                    {
                        redirect=new Uri(uri,response.Headers["Location"]).AbsoluteUri;
                        return default(T);
                    }
                    if(code!=200 && !(offset>0 && code==206))
                        throw new IOException("Официальный сервер вернул HTTP "+code);
                    return read(response);
                });
                if(redirect==null)return result;
                url=redirect;
            }
            throw new IOException("Слишком много перенаправлений");
        }

        internal static T ReadResponse<T>(HttpWebRequest request,CancellationToken token,Func<HttpWebResponse,T> read)
        {
            using(token.Register(()=>ThreadPool.QueueUserWorkItem(_=>request.Abort())))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    using(var response=(HttpWebResponse)request.GetResponse())
                        return read(response);
                }
                catch(WebException)
                {
                    token.ThrowIfCancellationRequested();
                    throw;
                }
                catch(IOException)
                {
                    token.ThrowIfCancellationRequested();
                    throw;
                }
            }
        }

        internal static string Text(string id, string url)
        {
            return ReadOfficialResponse(id,url,response=>
            {
                string content=(response.ContentType??"").Split(';')[0].Trim();
                if(!content.StartsWith("text/",StringComparison.OrdinalIgnoreCase)&&!content.Equals("application/json",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Вместо сведений о версии сервер вернул другой тип файла");
                if(response.ContentLength>4*1024*1024)throw new InvalidDataException("Ответ метаданных слишком большой");
                using(var input=response.GetResponseStream()) using(var output=new MemoryStream())
                {
                var buffer=new byte[16384]; int n;
                while ((n=input.Read(buffer,0,buffer.Length))>0) { LibraryCancellation.Check(); if (output.Length+n>4*1024*1024) throw new InvalidDataException("Ответ метаданных слишком большой"); output.Write(buffer,0,n); }
                return Encoding.UTF8.GetString(output.ToArray());
                }
            });
        }
        internal static SoftwarePackage ParseAnyDesk(string text)
        {
            var matches=Regex.Matches(text??"",@"(?m)^\s*\d{2}\.\d{2}\.\d{4}\s+-\s+(\d+(?:\.\d+){1,3})\s+\(Windows\)[ \t]*\r?$",RegexOptions.IgnoreCase);
            if(matches.Count==0)throw new InvalidDataException("В официальном списке выпусков не найдена стабильная версия AnyDesk для Windows");
            string version=matches[0].Groups[1].Value;
            foreach(Match match in matches)if(SoftwareCatalog.Compare(match.Groups[1].Value,version)>0)version=match.Groups[1].Value;
            return new SoftwarePackage{Id="anydesk",Architecture="x86",Version=version,File="AnyDesk.exe",Url="https://download.anydesk.com/AnyDesk.exe",Source="Релиз на официальном сайте AnyDesk",Sha256=""};
        }
        internal static SoftwarePackage ParseGitHub(string id, string json)
        {
            if (id != "7zip" && id != "notepad") throw new InvalidDataException("Неизвестный репозиторий");
            var parser=new JavaScriptSerializer { MaxJsonLength=4*1024*1024, RecursionLimit=32 };
            var document=parser.DeserializeObject(json) as Dictionary<string,object>;
            if (document==null || !document.ContainsKey("prerelease") || !document.ContainsKey("draft") || Convert.ToBoolean(document["prerelease"]) || Convert.ToBoolean(document["draft"])) throw new InvalidDataException("Не найден стабильный релиз");
            var assets=document["assets"] as object[]; if (assets==null) throw new InvalidDataException("В релизе нет файлов");
            var found=new List<SoftwarePackage>();
            foreach (var raw in assets)
            {
                var asset=raw as Dictionary<string,object>; if (asset==null) continue;
                var package = GitHubAsset(id, Convert.ToString(asset["name"]), Convert.ToString(asset["browser_download_url"]),
                    asset.ContainsKey("digest") ? Convert.ToString(asset["digest"]) : "");
                if (package != null) found.Add(package);
            }
            if (found.Count!=1) throw new InvalidDataException("Не найден единственный установщик x64"); return found[0];
        }
        private static SoftwarePackage GitHubAsset(string id, string name, string url, string digest)
        {
            string pattern = id == "notepad" ? @"^npp\.(\d+(?:\.\d+){1,3})\.Installer\.x64\.exe$" : @"^7z(\d{2})(\d{2})-x64\.exe$";
            Match match = Regex.Match(name, pattern, RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            string repo = id == "notepad" ? "notepad-plus-plus/notepad-plus-plus" : "ip7z/7zip";
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || !Allowed(id, uri) ||
                !url.StartsWith("https://github.com/" + repo + "/releases/download/", StringComparison.Ordinal) ||
                !String.Equals(uri.Segments.Last(), name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Неверный адрес файла релиза");
            if (!Regex.IsMatch(digest, @"^sha256:[0-9a-fA-F]{64}$")) throw new InvalidDataException("GitHub не предоставил SHA-256 релиза");
            return new SoftwarePackage { Id = id, Architecture = "x64", File = name, Url = url, Sha256 = digest.Substring(7),
                Version = id == "notepad" ? match.Groups[1].Value : Int32.Parse(match.Groups[1].Value) + "." + match.Groups[2].Value,
                Source = "Официальный релиз на GitHub" };
        }
        internal static SoftwarePackage GitHub(string id)
        { return ReadGitHubRelease(id, null); }
        internal static SoftwarePackage GitHubVersion(string version)
        {
            Version parsed; if(!Version.TryParse(version,out parsed)) throw new InvalidDataException("Неверная версия 7-Zip");
            return ReadGitHubRelease("7zip", version);
        }
        private static SoftwarePackage ReadGitHubRelease(string id, string version)
        {
            string repo = id == "notepad" ? "notepad-plus-plus/notepad-plus-plus" : "ip7z/7zip";
            string api = "https://api.github.com/repos/" + repo + "/releases/" +
                (version == null ? "latest" : "tags/" + Uri.EscapeDataString(version));
            try { return ParseGitHub(id, Text(id, api)); }
            catch (WebException error)
            {
                var response = error.Response as HttpWebResponse;
                if (response == null) throw;
                int status = (int)response.StatusCode;
                response.Dispose();
                if (status != 403 && status != 429) throw;
            }
            string releases = "https://github.com/" + repo + "/releases/";
            string tag = version;
            if (tag == null)
                tag=ReadOfficialResponse(id,releases+"latest",page=>
                {
                    if (!page.ResponseUri.AbsolutePath.StartsWith("/"+repo+"/releases/tag/", StringComparison.Ordinal))
                        throw new InvalidDataException("GitHub не указал версию последнего выпуска.");
                    return page.ResponseUri.Segments.Last();
                });
            return ParseReleaseAssets(id, repo, tag, Text(id, releases + "expanded_assets/" + Uri.EscapeDataString(tag)));
        }

        internal static SoftwarePackage ParseReleaseAssets(string id, string repo, string tag, string html)
        {
            string prefix = "/" + repo + "/releases/download/" + tag + "/";
            string namePattern = id == "7zip" ? @"7z\d{4}-x64\.exe" : @"npp\.\d+(?:\.\d+){1,3}\.Installer\.x64\.exe";
            SoftwarePackage package = null;
            foreach (Match item in Regex.Matches(html, @"<li\b[^>]*>(.*?)</li>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                string block = item.Groups[1].Value;
                var file = Regex.Match(block, "href=\"" + Regex.Escape(prefix) + "(" + namePattern + ")\"");
                if (!file.Success) continue;
                var digest = Regex.Match(block, @">\s*(sha256:[a-fA-F0-9]{64})\s*<");
                if (!digest.Success) throw new InvalidDataException("В выпуске отсутствует контрольная сумма файла.");
                string name = file.Groups[1].Value;
                if (package != null) throw new InvalidDataException("В выпуске несколько установщиков x64.");
                package = GitHubAsset(id, name, "https://github.com" + prefix + name, digest.Groups[1].Value);
            }
            if (package == null) throw new InvalidDataException("Не найден установщик x64 на странице выпуска.");
            if (SoftwareCatalog.Compare(tag.TrimStart('v'), package.Version) != 0)
                throw new InvalidDataException("Версия файла отличается от версии выпуска.");
            return package;
        }
        internal static SoftwarePackage ParseRuDesktop(string html)
        {
            var matches=Regex.Matches(html,@"https://(?:storage\.)?rudesktop\.ru/download/rudesktop-(\d+(?:\.\d+){1,3})-x64\.msi\b",RegexOptions.IgnoreCase);
            if (matches.Count==0) throw new InvalidDataException("На официальной странице не найден MSI x64");
            Match selected=matches[0]; foreach (Match match in matches) if (SoftwareCatalog.Compare(match.Groups[1].Value,selected.Groups[1].Value)>0) selected=match;
            return new SoftwarePackage { Id="rudesktop", Version=selected.Groups[1].Value, Architecture="x64", File=Path.GetFileName(new Uri(selected.Value).AbsolutePath), Url=selected.Value, Source="Релиз на официальном сайте RuDesktop", Sha256="" };
        }
        internal static SoftwarePackage ParseChrome(string json)
        {
            var doc=new JavaScriptSerializer{MaxJsonLength=4*1024*1024,RecursionLimit=24}.DeserializeObject(json) as Dictionary<string,object>;
            object value; if(doc==null||!doc.TryGetValue("releases",out value))throw new InvalidDataException("Google не вернул сведения о распространении Chrome");
            var releases=value as object[]; if(releases==null)throw new InvalidDataException("Некорректный список выпусков Chrome");
            string selected=null;
            foreach(var item in releases)
            {
                var entry=item as Dictionary<string,object>;
                object raw;
                Version version;
                if(entry==null||!entry.TryGetValue("version",out raw)||!Version.TryParse(Convert.ToString(raw),out version)||version.Revision<0)
                    throw new InvalidDataException("Некорректная версия Chrome");
                string candidate=Convert.ToString(raw);
                if(!entry.TryGetValue("fraction",out raw)||!(raw is int||raw is long||raw is decimal||raw is double))
                    throw new InvalidDataException("Google не указал долю распространения Chrome");
                if(Convert.ToDecimal(raw)!=1M)continue;
                if(!entry.TryGetValue("serving",out raw))throw new InvalidDataException("Google не указал период распространения Chrome");
                var serving=raw as Dictionary<string,object>;
                if(serving==null)throw new InvalidDataException("Некорректный период распространения Chrome");
                if(serving.TryGetValue("endTime",out raw)&&!String.IsNullOrEmpty(Convert.ToString(raw)))continue;
                if(selected==null||SoftwareCatalog.Compare(candidate,selected)>0)selected=candidate;
            }
            if(selected==null)throw new InvalidDataException("Google пока не подтвердил полностью развёрнутый стабильный выпуск Chrome");
            return new SoftwarePackage{Id="chrome",Version=selected,Architecture="x64",File="googlechromestandaloneenterprise64.msi",Url="https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi",Source="Релиз на официальном сайте Google Chrome",Sha256=""};
        }
        internal static SoftwarePackage Latest(string id)
        {
            if(id=="chrome")return ParseChrome(Text(id,ChromeReleaseUrl));
            if (id=="notepad" || id=="7zip") return GitHub(id);
            if (id=="rudesktop") return ParseRuDesktop(Text(id,"https://rudesktop.ru/downloads/"));
            if (id=="anydesk") return ParseAnyDesk(Text(id,"https://download.anydesk.com/changelog.txt"));
            throw new InvalidDataException("Неизвестный источник");
        }
        internal static SoftwarePackage Download(SoftwarePackage remote, string cache, Action<string> progress, Func<bool> cancelled, Action<TransferProgress> transfer = null, CancellationToken token=default(CancellationToken),string partialRoot=null)
        {
            SoftwareCatalog.Find(remote.Id); string folder=Path.Combine(cache,remote.Id); Directory.CreateDirectory(folder); ToolsDeployment.SafePath(folder);
            string name=Path.GetFileName(remote.File); if (name!=remote.File || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0) throw new InvalidDataException("Неверное имя установщика");
            string final=Path.Combine(folder,name), temporary=Path.Combine(folder,Guid.NewGuid().ToString("N")+".part");
            try
            {
                Action check=()=>{token.ThrowIfCancellationRequested();LibraryCancellation.Check(cancelled);};
                if(partialRoot!=null)
                    SoftwarePartialDownload.Transfer(remote.File,String.Join("|",remote.File,remote.Url,remote.Version,remote.Sha256??""),
                        Path.Combine(partialRoot,remote.Id),temporary,token,transfer,progress,
                        (attempt,offset,etag,read)=>ReadOfficialResponse(remote.Id,remote.Url,response=>
                        {
                            check();
                            return read(response);
                        },attempt,offset,etag));
                else
                    ReadOfficialResponse(remote.Id,remote.Url,response=>
                    {
                        using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            SoftwarePartialDownload.CopyBody(response,output,0,check,transfer,name);
                        return true;
                    },token);
                LibraryCancellation.Check(cancelled);
                if(transfer!=null)transfer(new TransferProgress{Stage="Проверяем файл и подпись…",File=name});
                // Metadata readers use the vendor filename (NSIS version/architecture convention).
                string validation=Path.Combine(folder,"verify-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(validation);
                SoftwarePackage package;
                string staged=Path.Combine(validation,name);
                try
                {
                    File.Move(temporary,staged); package=SoftwareCatalog.Describe(remote.Id,staged,remote.Source); package.Url=remote.Url;
                    if (!String.IsNullOrEmpty(remote.Sha256) && !String.Equals(package.Sha256,remote.Sha256,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA-256 скачанного файла не совпал с релизом");
                    VerifyReleaseVersion(remote,package.Version);
                    SoftwareTrust.Verify(package,true);
                    token.ThrowIfCancellationRequested();
                    LibraryCancellation.Check(cancelled);
                    ToolsDeployment.SafePath(final); if (File.Exists(final)) File.Replace(staged,final,null); else File.Move(staged,final); package.File=final;
                }
                finally { CleanupDownload(staged, validation, progress); }
                return package;
            }
            finally { CleanupDownload(temporary, null, progress); }
        }

        // Cleanup is best-effort and must never replace a download/validation exception.
        internal static void VerifyReleaseVersion(SoftwarePackage remote,string actual)
        {
            if(remote.Version=="0.0")return;
            int comparison=SoftwareCatalog.Compare(actual,remote.Version);
            if(remote.Id=="chrome"&&String.IsNullOrEmpty(remote.Sha256))
            {
                if(comparison<0)throw new InvalidDataException("Каталог Google показывает Chrome "+remote.Version+
                    ", а по ссылке на установщик получена версия "+actual+". Пакет обновления не сохранён.");
                return;
            }
            if(comparison!=0)throw new InvalidDataException("Версия файла не совпала с объявленной");
        }

        // Only remove the exact temporary file and an empty private directory, never a tree.
        internal static void CleanupDownload(string file, string directory, Action<string> progress)
        {
            CleanupTemporary(() => {
                ToolsDeployment.SafePath(file);
                if (File.Exists(file)) File.Delete(file);
            }, file, progress);
            if (directory != null)
                CleanupTemporary(() => {
                    ToolsDeployment.SafePath(directory);
                    if (Directory.Exists(directory)) Directory.Delete(directory, false);
                }, directory, progress);
        }

        private static void CleanupTemporary(Action cleanup, string path, Action<string> progress)
        {
            try { cleanup(); }
            catch (IOException ex) { ReportCleanupFailure(path, ex, progress); }
            catch (UnauthorizedAccessException ex) { ReportCleanupFailure(path, ex, progress); }
            catch (System.Security.SecurityException ex) { ReportCleanupFailure(path, ex, progress); }
        }

        private static void ReportCleanupFailure(string path, Exception error, Action<string> progress)
        {
            // A disposed UI/logger must not hide the original error either.
            if (progress == null) return;
            try { progress("Не удалось убрать временный объект: " + path + ". " + error.Message); }
            catch (Exception) { }
        }
        internal static SoftwarePackage Best(IEnumerable<SoftwarePackage> packages, string id)
        {
            SoftwarePackage best = null;
            foreach (var package in packages.Where(item => item.Id == id))
            {
                int comparison = best == null ? 1 : SoftwareCatalog.Compare(package.Version, best.Version);
                if (comparison > 0 || (comparison == 0 &&
                    String.Equals(Path.GetExtension(package.File), ".7z", StringComparison.OrdinalIgnoreCase)))
                    best = package;
            }
            return best;
        }
    }
}
