using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal static class KitRuntimeCloudTests
    {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }

        // A loopback responder cuts a real prefix from this mirror short. On the next
        // request the transport goes directly to that mirror with its normal Range logic.
        private static void DisconnectAndRetry(BundleTransfer online,BundleRemoteFile file,string root,
            string old,string oldHash,byte[] prefix,CancellationToken token)
        {
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            var server=Task.Run(()=>{
                using(var client=listener.AcceptTcpClient())
                using(var stream=client.GetStream())
                using(var reader=new StreamReader(stream))
                {
                    while(!String.IsNullOrEmpty(reader.ReadLine())) { }
                    byte[] header=System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: "+file.Size+"\r\nConnection: close\r\n\r\n");
                    stream.Write(header,0,header.Length);
                    stream.Write(prefix,0,prefix.Length);
                }
            });
            var link=(Func<BundleRemoteFile,CancellationToken,Uri>)typeof(BundleTransfer)
                .GetField("linkProvider",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(online);
            int requests=0;
            try
            {
                var transfer=new BundleTransfer((f,t)=>{
                    if(++requests==1) return new Uri("http://127.0.0.1:"+port+"/runtime.exe");
                    Check(YandexBundleSource.Hash(old,t)==oldHash && !File.Exists(BundleFolders.PackageDestination(root,f.Path)),
                        "При обрыве HTTP рабочая копия изменилась");
                    return link(f,t);
                });
                transfer.Download(file,root,null,n=>{},token);
                server.GetAwaiter().GetResult();
                Check(requests>=2,"Преждевременный конец HTTP не вызвал повтор.");
            }
            finally { listener.Stop(); }
        }

        [STAThread] static int Main()
        {
            string fixtures = Environment.GetEnvironmentVariable("BARS_RUNTIME_FIXTURES");
            if (String.IsNullOrEmpty(fixtures)) throw new InvalidOperationException("Укажи папку BARS_RUNTIME_FIXTURES с оригинальными установщиками .15.");
            foreach (BundleCloud cloud in new[] {BundleCloud.Yandex, BundleCloud.Google})
            {
                var source = new BundleCloudSource();
                using (var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)))
                {
                    var all = source.Scan(cloud,deadline.Token,_=>{});
                    foreach (string product in new[]{"dotnet","aspnetcore"})
                    {
                        string prefix="/_libraries/Microsoft .NET/.NET 10/"+product+"-runtime-10.0.";
                        var file=all.Single(f=>f.Path==prefix+"16-win-x64.exe");
                        byte[] verifiedPrefix=new byte[128*1024];
                        foreach (string scenario in new[]{"empty","upgrade","interrupt","disconnect"})
                        {
                            string root = Path.Combine(Path.GetTempPath(),"bars-runtime-qa-"+Guid.NewGuid().ToString("N"));
                            Directory.CreateDirectory(root);
                            try
                            {
                                string dst=BundleFolders.PackageDestination(root,file.Path);
                                string old=BundleFolders.PackageDestination(root,prefix+"15-win-x64.exe");
                                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                                string oldHash=null;
                                if(scenario!="empty") {
                                    File.Copy(Path.Combine(fixtures,Path.GetFileName(old)),old);
                                    oldHash=YandexBundleSource.Hash(old,deadline.Token);
                                }
                                string protectedPath=BundleFolders.PackageDestination(root,"/_soft/_Bars/Archive/"+Path.GetFileName(old));
                                Directory.CreateDirectory(Path.GetDirectoryName(protectedPath));
                                File.WriteAllText(protectedPath,"protected");
                                // Exercise the same scan result the selection dialog restores after an interruption.
                                var check=typeof(BundleDownloadForm).GetMethod("CheckLocal",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
                                var entry=check.Invoke(null,new object[]{root,file,deadline.Token});
                                var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic;
                                bool selected=(bool)entry.GetType().GetField("Selected",flags).GetValue(entry);
                                var previous=new System.Collections.Generic.HashSet<string>{prefix+"15-win-x64.exe|old"};
                                Check(selected && BundleSession.RestoreSelection(file,selected,!File.Exists(dst),previous,BundleSession.SelectedSoftwareFamilies(previous)),"Актуальный патч пропал из восстановленной очереди");
                                var transfer=source.Transfer(cloud);
                                if(scenario=="interrupt")
                                {
                                    using(var stop=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token))
                                    {
                                        bool received=false;
                                        try {transfer.Download(file,root,null,x=>{},stop.Token,n=>{if(n>0){received=true;stop.Cancel();}},null);}
                                        catch(OperationCanceledException) { }
                                        Check(received && !File.Exists(dst) && YandexBundleSource.Hash(old,deadline.Token)==oldHash,"Обрыв изменил комплект");
                                    }
                                }
                                if(scenario=="disconnect")
                                    DisconnectAndRetry(transfer,file,root,old,oldHash,verifiedPrefix,deadline.Token);
                                else transfer.Download(file,root,null,x=>{},deadline.Token);
                                if(scenario=="empty") using(var sample=new BinaryReader(File.OpenRead(dst)))
                                    verifiedPrefix=sample.ReadBytes(verifiedPrefix.Length);
                                Check(!File.Exists(old) && YandexBundleSource.Hash(dst,deadline.Token)==file.Sha256,"Не удалось обновить "+file.Path);
                                Check(File.ReadAllText(protectedPath)=="protected","Затронут архив Барса");
                                Console.WriteLine("PASS {0} {1} {2} {3}",cloud,product,scenario,file.Sha256);
                            }
                            finally {Directory.Delete(root,true);}
                        }
                    }
                }
            }
            return 0;
        }
    }
}
