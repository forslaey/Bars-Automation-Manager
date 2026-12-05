using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal static class SoftwareStorageTests
    {
        private static int count;
        private static string root,fixture;
        private static readonly List<string> messages=new List<string>();
        private static void Check(bool ok,string message){if(!ok)throw new Exception(message);count++;}
        private static void Reject(Action action,string message){bool failed=false;try{action();}catch(InvalidDataException){failed=true;}catch(IOException){failed=true;}catch(OperationCanceledException){failed=true;}Check(failed,message);}
        private static string Area(string name){string value=Path.Combine(root,name);Directory.CreateDirectory(value);return value;}
        private static SoftwarePackage Package(string area){string file=Path.Combine(area,Path.GetFileName(fixture));File.Copy(fixture,file);return Describe("notepad",file,"Inert generated fixture");}
        private static string Old(string folder){Directory.CreateDirectory(folder);string old=Path.Combine(folder,"npp.1.0.Installer.x64.exe");File.Copy(fixture,old);return old;}
        private sealed class NoHttp:IWebRequestCreate{public WebRequest Create(Uri uri){throw new WebException("Test download unavailable");}}
        private static SoftwarePackage Describe(string id,string file,string source)
        {
            var match=System.Text.RegularExpressions.Regex.Match(Path.GetFileName(file),@"^npp\.(\d+(?:\.\d+){1,3})\.Installer\.x64\.exe$");
            if(!match.Success||new FileInfo(file).Length!=65536)throw new InvalidDataException("Invalid inert fixture");
            return new SoftwarePackage {Id=id,File=file,Version=match.Groups[1].Value,Architecture="x64",Sha256=SoftwareCatalog.Hash(file),Source=source};
        }
        private static SoftwarePackage Publish(SoftwarePackage p,string folder,Action<string> log,Func<bool> cancelled)
        {return SoftwarePackageStorage.PublishVerified(p,folder,log,cancelled,x=>{SoftwareCatalog.Validate(x,true);if(SoftwareCatalog.Hash(x.File)!=x.Sha256)throw new InvalidDataException("Fixture hash mismatch");},Describe);}
        private static void CheckResumeFallback()
        {
            string partialRoot=Area("resume-cache");
            string target=Path.Combine(Area("resume-target"),"complete.bin");
            var server=new TcpListener(IPAddress.Loopback,0);
            server.Start();
            try
            {
                var remote=new SoftwarePackage {Id="chrome",Version="1.0",File="chrome.msi",Url="http://"+server.LocalEndpoint+"/installer"};
                Action<string,string> reply=(header,body)=>
                {
                    using(var client=server.AcceptTcpClient())
                    using(var stream=client.GetStream())
                    using(var reader=new StreamReader(stream,Encoding.ASCII,true,1024,true))
                    {
                        stream.ReadTimeout=5000;
                        string line;
                        do{line=reader.ReadLine();}while(!String.IsNullOrEmpty(line));
                        byte[] bytes=Encoding.ASCII.GetBytes(header+"\r\nConnection: close\r\n\r\n"+body);
                        stream.Write(bytes,0,bytes.Length);
                    }
                };
                var responses=Task.Run(()=>
                {
                    reply("HTTP/1.1 200 OK\r\nContent-Length: 8\r\nETag: \"old\"","OLD!");
                    reply("HTTP/1.1 206 Partial Content\r\nContent-Length: 4\r\nContent-Range: bytes 4-7/8\r\nETag: \"new\"","TAIL");
                    reply("HTTP/1.1 200 OK\r\nContent-Length: 8\r\nETag: \"new\"","NEW-FILE");
                });
                var offsets=new List<long>();
                Func<long,string,Func<HttpWebResponse,bool>,bool> fetch=(offset,etag,read)=>
                {
                    offsets.Add(offset);
                    var request=(HttpWebRequest)WebRequest.Create(remote.Url);
                    request.Proxy=null;
                    request.Timeout=request.ReadWriteTimeout=5000;
                    if(offset>0){request.AddRange(offset);request.Headers[HttpRequestHeader.IfRange]=etag;}
                    return SoftwareSources.ReadResponse(request,CancellationToken.None,read);
                };
                bool interrupted=false;
                try{SoftwarePartialDownload.Fetch(remote,partialRoot,target,()=>{},null,messages.Add,fetch);}
                catch(IOException){interrupted=true;}
                catch(WebException){interrupted=true;}
                Check(interrupted&&!File.Exists(target),"Broken transfer retains a partial and does not publish");
                SoftwarePartialDownload.Fetch(remote,partialRoot,target,()=>{},null,messages.Add,fetch);
                Check(File.ReadAllText(target)=="NEW-FILE" && offsets.SequenceEqual(new long[]{0,4,0}),
                    "A different ETag restarts the full download without mixing bytes");
                Check(Directory.GetFiles(partialRoot,"download.part",SearchOption.AllDirectories).Length==0,
                    "Successful completion consumes the partial download");
                Check(responses.Wait(5000),"The loopback range fixture completed");
            }
            finally{server.Stop();}
        }

        public static int Main(string[] args)
        {
            root=Path.Combine(Path.GetTempPath(),"bars-storage-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try
            {
                if(args.Length==1&&args[0]=="--live")
                {
                    string library=Area("USB path Библиотеки");var remote=SoftwareSources.Latest("anydesk");
                    var saved=SoftwarePackageStorage.Download(remote,library,Console.WriteLine,()=>false);
                    Check(saved.File==Path.Combine(library,"_soft","AnyDesk.exe")&&File.Exists(saved.File),"Live download saved directly into newly created _soft");
                    SoftwareTrust.Verify(saved,false);Check(Directory.GetDirectories(Path.Combine(library,"_soft"),".bars-download-*").Length==0 &&
                        Directory.GetFiles(library,"download.part",SearchOption.AllDirectories).Length==0,
                        "Successful live download leaves no staging directory or partial bytes");
                    Console.WriteLine("PASS live save-to-_soft: "+saved.Version+" SHA256="+saved.Sha256+"; no installer executed.");return 0;
                }
                fixture=Path.Combine(Area("fixture"),"npp.8.9.8.1.Installer.x64.exe");File.WriteAllBytes(fixture,new byte[65536]);
                string libraries=Area("Библиотеки");string soft=Path.Combine(libraries,"_soft");
                Check(SoftwarePackageStorage.Folder(libraries)==soft,"Library selection appends _soft even when missing");
                Check(SoftwarePackageStorage.Folder(soft+"\\")==soft,"Existing _soft path not nested again");
                Check(!Directory.Exists(soft),"Resolving a folder never creates directories during check");
                string drive=Area("removable root");Directory.CreateDirectory(Path.Combine(drive,"Библиотеки"));
                Check(SoftwarePackageStorage.Folder(drive)==Path.Combine(drive,"_soft"),"Selecting a container does not pick a legacy child");
                Check(SoftwarePackageStorage.Folder(@"Z:\Библиотеки")==@"Z:\Библиотеки\_soft","Removable drive letter independent of manager executable");
                Check(SoftwarePackageStorage.Folder(@"Z:\")==@"Z:\_soft","Drive root remains absolute");
                Reject(()=>SoftwarePackageStorage.Folder(@"C:relative"),"Drive-relative destination rejected");
                Reject(()=>SoftwarePackageStorage.Folder("relative"),"Relative destination rejected");

                var package=Package(Area("fresh"));string old=Old(soft);
                string unrelated=Path.Combine(soft,"keep.txt");File.WriteAllText(unrelated,"Keep user file");
                string corrupt=Path.Combine(soft,"npp.invalid.Installer.x64.exe");File.WriteAllText(corrupt,"Unrecognized file must remain");
                var savedPackage=Publish(package,libraries,messages.Add,()=>false);
                Check(savedPackage.File==Path.Combine(soft,Path.GetFileName(fixture))&&File.Exists(savedPackage.File),"Verified new package published flat into _soft");
                Check(!File.Exists(old),"Older recognized installer permanently removed after publication");
                Check(File.Exists(unrelated)&&File.Exists(corrupt),"Unrelated and unrecognized files preserved");
                Check(SoftwareCatalog.Hash(savedPackage.File)==savedPackage.Sha256,"Published installer hash unchanged");

                string rollback=Area("rollback");string rollbackSoft=Path.Combine(rollback,"_soft");Directory.CreateDirectory(rollbackSoft);
                string original=Path.Combine(rollbackSoft,Path.GetFileName(fixture));File.Copy(fixture,original);
                var lockedPackage=Package(Area("locked-source"));string previousHash=SoftwareCatalog.Hash(original);
                using(var held=new FileStream(lockedPackage.File,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Reject(()=>Publish(lockedPackage,rollback,messages.Add,()=>false),"Failed new-file rename triggers rollback");
                Check(File.Exists(original)&&SoftwareCatalog.Hash(original)==previousHash,"Same-name previous installer restored on failure");
                Check(File.Exists(lockedPackage.File),"Failed publication retains staged file for caller cleanup");
                var replacement=Package(Area("same-name"));string replacementStage=Path.GetDirectoryName(replacement.File);Publish(replacement,rollback,messages.Add,()=>false);
                Check(File.Exists(original)&&!Directory.GetFiles(replacementStage,"*.previous").Any(),"Same-name replacement committed");

                string failed=Area("bad-hash");string failedOld=Old(Path.Combine(failed,"_soft"));var bad=Package(Area("bad-source"));bad.Sha256=new string('0',64);
                Reject(()=>Publish(bad,failed,messages.Add,()=>false),"Hash failure rejected before replacing old installer");Check(File.Exists(failedOld),"Hash failure preserves previous installer");
                var cancelled=Package(Area("cancelled-source"));int probes=0;
                Reject(()=>Publish(cancelled,failed,messages.Add,()=>++probes>=2),"Cancellation at commit boundary rejected");Check(File.Exists(failedOld)&&File.Exists(cancelled.File),"Cancellation preserves old and staged files");

                string newer=Area("newer");string newerSoft=Path.Combine(newer,"_soft");Directory.CreateDirectory(newerSoft);
                string higher=Path.Combine(newerSoft,"npp.99.0.Installer.x64.exe");File.Copy(fixture,higher);var lower=Package(Area("lower-source"));
                Reject(()=>Publish(lower,newer,messages.Add,()=>false),"Newer local installer never replaced with older download");Check(File.Exists(higher),"Newer installer retained");

                string busy=Area("locked-old");string busyOld=Old(Path.Combine(busy,"_soft"));var fresh=Package(Area("busy-source"));
                using(var held=new FileStream(busyOld,FileMode.Open,FileAccess.Read,FileShare.Read))Publish(fresh,busy,messages.Add,()=>false);
                Check(File.Exists(fresh.File)&&File.Exists(busyOld),"Busy old file does not destroy verified new installer");
                Check(messages.Any(m=>m.Contains("прежний удалить не удалось")),"Incomplete old-file cleanup reported");

                CheckResumeFallback();
                Check(WebRequest.RegisterPrefix("https://",new NoHttp()),"Failure interceptor registered");
                var unavailable=new SoftwarePackage{Id="anydesk",Version="9.8.2",Architecture="x86",File="AnyDesk.exe",Url="https://download.anydesk.com/AnyDesk.exe",Sha256=""};
                bool downloadFailed=false;try{SoftwarePackageStorage.Download(unavailable,failed,messages.Add,()=>false);}catch(WebException){downloadFailed=true;}
                Check(downloadFailed&&File.Exists(failedOld),"Network failure preserves prior installers");
                Check(Directory.GetDirectories(Path.Combine(failed,"_soft"),".bars-download-*").Length==0,"Network failure removes own empty staging directories");
                string missing=Path.Combine(root,"not-yet-created","Менеджер автоматизации Барс");
                downloadFailed=false;
                try{SoftwarePackageStorage.Download(unavailable,missing,messages.Add,()=>false);}catch(WebException){downloadFailed=true;}
                Check(downloadFailed&&Directory.Exists(Path.Combine(missing,"_soft")),"Missing bundle root is created before contacting the official source");
                Console.WriteLine("PASS: "+count+" portable _soft publication/rollback/cleanup assertions. Only temporary copies touched; no installer executed.");return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally
            {
                if(root.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)&&Directory.Exists(root))Directory.Delete(root,true);
            }
        }
    }
}
