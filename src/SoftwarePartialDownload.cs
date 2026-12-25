using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace ServiceTool
{
    internal static class SoftwarePartialDownload
    {
        private const long Limit=300L*1024*1024;
        private sealed class Partial
        {
            internal string ETag, ResponseUrl;
            internal long Total;
        }

        internal static void Fetch(SoftwarePackage remote,string root,string destination,Action check,
            Action<TransferProgress> report,Action<string> log,
            Func<long,string,Func<HttpWebResponse,bool>,bool> request)
        {
            FetchFile(remote.File,String.Join("|",remote.File,remote.Url,remote.Version,remote.Sha256??""),
                Path.Combine(root,remote.Id),destination,check,report,log,request);
        }

        internal static string Cache(string targetDirectory,string identity)
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
            {
                string key=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(identity))).Replace("-","");
                return Path.Combine(targetDirectory,".bars-resume",key.Substring(0,32));
            }
        }

        internal static void Transfer(string name,string identity,string folder,string destination,
            System.Threading.CancellationToken token,Action<TransferProgress> report,Action<string> log,
            Func<System.Threading.CancellationToken,long,string,Func<HttpWebResponse,bool>,bool> request,
            long requiredSize=-1,long limit=Limit,bool trustedDigest=false,string previousPart=null)
        {
            DownloadPause.Run(token,attempt=>FetchFile(name,identity,folder,destination,attempt.ThrowIfCancellationRequested,
                report,log,(offset,etag,read)=>request(attempt,offset,etag,read),requiredSize,limit,trustedDigest,previousPart));
        }

        internal static bool Http(Uri uri,System.Threading.CancellationToken token,long offset,string etag,
            Func<HttpWebResponse,bool> read,Action<HttpWebRequest> configure=null,Action<Uri> validate=null)
        {
            ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
            var request=(HttpWebRequest)WebRequest.Create(uri);
            request.Timeout=30000;
            request.ReadWriteTimeout=30000;
            request.UserAgent="Bars-Automation-Manager";
            if(configure!=null)configure(request);
            if(offset>0)
            {
                request.AddRange(offset);
                if(!String.IsNullOrEmpty(etag))request.Headers[HttpRequestHeader.IfRange]=etag;
            }
            return SoftwareSources.ReadResponse(request,token,response=>
            {
                if(validate!=null)validate(response.ResponseUri);
                return read(response);
            });
        }

        private static void FetchFile(string name,string identity,string folder,string destination,Action check,
            Action<TransferProgress> report,Action<string> log,Func<long,string,Func<HttpWebResponse,bool>,bool> request,
            long requiredSize=-1,long limit=Limit,bool trustedDigest=false,string previousPart=null)
        {
            ToolsDeployment.SafePath(folder);
            Directory.CreateDirectory(folder);
            string part=Path.Combine(folder,"download.part"), metadata=Path.Combine(folder,"download.meta");
            string lease=Path.Combine(folder,"download.lock");
            foreach(string path in new[]{part,metadata,lease})ToolsDeployment.SafePath(path);
            log=log??(_=>{ });

            try {
            using(var owner=new FileStream(lease,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose))
            {
                if(trustedDigest && previousPart!=null && File.Exists(previousPart) && !File.Exists(part))
                {
                    ToolsDeployment.SafePath(previousPart);
                    long length=new FileInfo(previousPart).Length;
                    if(length>0&&length<requiredSize)
                    {
                        File.Move(previousPart,part);
                        File.WriteAllLines(metadata,new[]{identity,"","",requiredSize.ToString(CultureInfo.InvariantCulture)});
                    }
                }
                var old=ReadPartial(part,metadata,identity,limit,trustedDigest);
                long offset=old==null?0:new FileInfo(part).Length;
                bool keep=old!=null;
                try
                {
                    bool completed;
                    try
                    {
                        completed=request(offset,old==null?"":old.ETag,
                            response=>Receive(response,part,metadata,identity,old,offset,check,report,name,requiredSize,limit,trustedDigest,ref keep));
                    }
                    catch(WebException error)
                    {
                        var response=error.Response as HttpWebResponse;
                        if(offset==0||response==null||response.StatusCode!=HttpStatusCode.RequestedRangeNotSatisfiable)throw;
                        response.Dispose();
                        completed=false;
                    }
                    if(!completed)
                    {
                        check();
                        keep=false;
                        File.Delete(part);
                        File.Delete(metadata);
                        log("Сервер не подтвердил докачку. Скачиваем установщик заново.");
                        completed=request(0,"",
                            response=>Receive(response,part,metadata,identity,null,0,check,report,name,requiredSize,limit,trustedDigest,ref keep));
                        if(!completed)throw new IOException("Сервер не вернул полный установщик.");
                    }
                    check();
                    if(previousPart!=null&&String.Equals(destination,previousPart,StringComparison.OrdinalIgnoreCase)&&File.Exists(destination))
                        File.Delete(destination);
                    File.Move(part,destination);
                    keep=false;
                }
                finally
                {
                    if(!keep)
                    {
                        SoftwareSources.CleanupDownload(part,null,log);
                        SoftwareSources.CleanupDownload(metadata,null,log);
                    }
                }
            }
            } finally { CleanupEmptyCache(folder,log); }
        }

        internal static void CleanupEmptyCache(string folder,Action<string> log)
        {
            try {
                ToolsDeployment.SafePath(folder);
                if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder,false);
                string parent=Path.GetDirectoryName(folder),name=Path.GetFileName(parent);
                if(name!=".bars-resume"&&name!=".bars-software-parts")return;
                ToolsDeployment.SafePath(parent);
                if(!Directory.Exists(parent))return;
                foreach(string child in Directory.GetDirectories(parent))
                {
                    if(!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(child),"^[A-Fa-f0-9]{32}$")||Directory.GetLastWriteTimeUtc(child)>DateTime.UtcNow.AddMinutes(-10))continue;
                    ToolsDeployment.SafePath(child);
                    var entries=Directory.GetFileSystemEntries(child);
                    string oldLock=Path.Combine(child,"download.lock");
                    if(entries.Length==1&&String.Equals(entries[0],oldLock,StringComparison.OrdinalIgnoreCase)&&new FileInfo(oldLock).Length==0)
                    {using(var stale=new FileStream(oldLock,FileMode.Open,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose)){} }
                    if(!Directory.EnumerateFileSystemEntries(child).Any())Directory.Delete(child,false);
                }
                if(!Directory.EnumerateFileSystemEntries(parent).Any())Directory.Delete(parent,false);
            } catch(IOException e){if(log!=null)log("Временная папка ещё используется: "+e.Message);}
              catch(UnauthorizedAccessException e){if(log!=null)log("Не удалось удалить пустую временную папку: "+e.Message);}
        }

        private static bool Receive(HttpWebResponse response,string part,string metadata,string identity,
            Partial old,long offset,Action check,Action<TransferProgress> report,string name,
            long requiredSize,long limit,bool trustedDigest,ref bool keep)
        {
            string etag=response.Headers[HttpResponseHeader.ETag];
            if(response.StatusCode==HttpStatusCode.PartialContent)
            {
                if(old==null||(!trustedDigest&&(etag!=old.ETag||response.ResponseUri.AbsoluteUri!=old.ResponseUrl))||
                    !String.IsNullOrEmpty(response.ContentEncoding)||
                    !MatchesRange(response.Headers[HttpResponseHeader.ContentRange],offset,old.Total,response.ContentLength))
                    return false;
                keep=true;
                using(var output=new FileStream(part,FileMode.Append,FileAccess.Write,FileShare.None))
                    CopyBody(response,output,offset,check,report,name,limit,old.Total-offset);
                return true;
            }

            if(response.StatusCode!=HttpStatusCode.OK)return false;
            if(response.ContentLength>limit)throw new InvalidDataException("Файл превышает допустимый размер.");
            if(requiredSize>=0&&response.ContentLength>=0&&response.ContentLength!=requiredSize)
                throw new InvalidDataException("Размер ответа не совпал с каталогом.");
            long total=requiredSize>=0?requiredSize:response.ContentLength;
            using(var output=new FileStream(part,FileMode.Create,FileAccess.Write,FileShare.None))
            {
                File.Delete(metadata);
                keep=(trustedDigest||StrongETag(etag))&&total>0&&String.IsNullOrEmpty(response.ContentEncoding);
                if(keep)File.WriteAllLines(metadata,new[]{identity,etag??"",response.ResponseUri.AbsoluteUri,
                    total.ToString(CultureInfo.InvariantCulture)});
                CopyBody(response,output,0,check,report,name,limit,total);
                if(total>=0&&output.Length!=total)throw new IOException("Файл скачан не полностью.");
            }
            return true;
        }

        internal static void CopyBody(HttpWebResponse response,FileStream output,long offset,Action check,
            Action<TransferProgress> report,string name,long limit=Limit,long expected=-1)
        {
            long length=expected>=0?expected:response.ContentLength;
            if(length>limit-offset)throw new InvalidDataException("Файл превышает допустимый размер.");
            using(var input=response.GetResponseStream())
                DownloadTransfer.Copy(input,output,length,limit-offset,check,report,name,offset);
            output.Flush(true);
        }

        internal static bool MatchesRange(string header,long offset,long total,long contentLength)
        {
            long first,last,length;
            var range=Regex.Match(header??"", @"\Abytes (\d+)-(\d+)/(\d+)\z",RegexOptions.CultureInvariant);
            return range.Success&&Int64.TryParse(range.Groups[1].Value,out first)&&
                Int64.TryParse(range.Groups[2].Value,out last)&&Int64.TryParse(range.Groups[3].Value,out length)&&
                first==offset&&last==total-1&&length==total&&(contentLength<0||contentLength==total-offset);
        }

        private static Partial ReadPartial(string part,string metadata,string identity,long limit,bool trustedDigest)
        {
            if(!File.Exists(part)||!File.Exists(metadata)||new FileInfo(metadata).Length>8192)return null;
            var saved=File.ReadAllLines(metadata);
            long length,total;
            if(saved.Length!=4||saved[0]!=identity||(!trustedDigest&&!StrongETag(saved[1]))||
                !Int64.TryParse(saved[3],NumberStyles.None,CultureInfo.InvariantCulture,out total)||
                total<=0||total>limit)return null;
            length=new FileInfo(part).Length;
            if(length<=0||length>=total)return null;
            return new Partial {ETag=saved[1],ResponseUrl=saved[2],Total=total};
        }

        private static bool StrongETag(string tag)
        {
            return !String.IsNullOrEmpty(tag)&&tag.Length>=2&&tag[0]=='"'&&tag[tag.Length-1]=='"';
        }
    }
}
