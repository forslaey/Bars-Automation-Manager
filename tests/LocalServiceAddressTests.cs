using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal static class LocalServiceAddressTests
    {
        private static int checks;
        private static void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
        [STAThread] private static int Main()
        {
            try
            {
                var scope = IPAddress.Parse("fe80::1234%26");
                var assigned = new[] { IPAddress.Parse("192.0.2.10"), scope };
                Check(LocalServiceAddress.IsLocal(new Uri("http://192.0.2.10:8881/"), assigned), "Assigned IPv4");
                Check(!LocalServiceAddress.IsLocal(new Uri("http://192.0.2.11:8881/"), assigned), "Foreign IPv4 rejected without DNS");
                Check(!LocalServiceAddress.IsLocal(new Uri("http://example.test/"), assigned), "Foreign hostname rejected");
                Check(!LocalServiceAddress.IsLocal(new Uri("http://user@192.0.2.10/"), assigned), "Userinfo rejected");
                foreach (string text in new[] { "http://127.0.0.1/", "http://[::1]/", "http://localhost/" })
                    Check(LocalServiceAddress.IsLocal(new Uri(text), new IPAddress[0]), "Loopback unchanged");
                string scoped = LocalServiceAddress.Tcp(scope.ToString(), 8881);
                Check(new Uri(scoped).DnsSafeHost.Contains("%26"), "IPv6 interface retained by URI serialization");
                Check(LocalServiceAddress.IsLocal(new Uri(scoped), assigned), "Assigned scoped IPv6");
                Check(!LocalServiceAddress.IsLocal(new Uri("tcp://[fe80::1234%27]:8881/"), assigned), "Wrong IPv6 interface rejected");
                Check(!LocalServiceAddress.IsLocal(new Uri("tcp://[fe80::1234]:8881/"), assigned), "Ambiguous IPv6 interface rejected");
                Check(new Uri(LocalServiceAddress.Route("http://[fe80::1234%26]:8881/base/", "Info/Ping")).DnsSafeHost.Contains("%26"), "HTTP route preserves interface");
                int nic = 0, scopedLive = 0;
                foreach (var address in LocalServiceAddress.Assigned().Where(ip => !IPAddress.IsLoopback(ip)))
                {
                    TcpListener listener = null;
                    try
                    {
                        listener = new TcpListener(address, 0); listener.Start();
                        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                        uint pid = (uint)Process.GetCurrentProcess().Id;
                        var owned = ServiceEndpoints.Listeners(pid).Single(item => item.Port == port);
                        Check(IPAddress.Parse(owned.Address.Trim('[', ']')).Equals(address), "Native address/scope agrees with socket endpoint: " + address.AddressFamily);
                        Check(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep => ep.Port == port && ep.Address.Equals(address)), "Independent Windows endpoint API agrees");
                        var endpoint = new ServiceEndpointInfo(); endpoint.Listeners.Add(owned);
                        ServiceEndpoints.SelectChecks(endpoint, null, new List<string>(), new List<string>());
                        Check(endpoint.Checks.Count == 1 && !endpoint.NoOwnedPort, "Owned NIC listener produces TCP check");
                        Check(ServiceProbe.Check(endpoint.Checks[0], CancellationToken.None).Responded, "TCP probe reaches NIC listener");
                        // Drain the no-payload TCP probe before serving HTTP.
                        using (var pending = listener.AcceptTcpClient()) { }
                        var serve = Task.Run(() => {
                            using (var client = listener.AcceptTcpClient())
                            using (var stream = client.GetStream())
                            {
                                var data = new byte[4096]; stream.Read(data, 0, data.Length);
                                var response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 6\r\nConnection: close\r\n\r\n\"Pong\"");
                                stream.Write(response, 0, response.Length);
                            }
                        });
                        string http = LocalServiceAddress.Tcp(address.ToString(), port).Replace("tcp:", "http:") + "Info/Ping";
                        Check(ServiceProbe.Check(http, CancellationToken.None, 3000).Responded, "Real HTTP on NIC/scoped IPv6");
                        Check(serve.Wait(4000), "NIC HTTP server completed");
                        string root = Path.Combine(Path.GetTempPath(), "bars-local-bind-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(root);
                        try
                        {
                            string exe = Path.Combine(root, "Bars.Mobile.CashDesk.Service.exe");
                            string url = LocalServiceAddress.Tcp(address.ToString(), port).Replace("tcp:", "http:") + "base/";
                            File.WriteAllText(Path.Combine(root, "appsettings.json"), "{\"Urls\":\"" + url + "\"}");
                            var configured = ServiceHostingConfig.Read(exe);
                            Check(configured.Count == 1, "NIC config accepted");
                            ServiceEndpoints.SelectChecks(endpoint, "Info/Ping", configured, new List<string>());
                            Check(endpoint.Checks.Count == 1 && endpoint.Checks[0].EndsWith("/base/Info/Ping"), "Confirmed NIC HTTP path");
                            var foreign = new ServiceEndpointInfo();
                            ServiceEndpoints.SelectChecks(foreign, "Info/Ping", configured, new List<string>());
                            Check(foreign.Checks.Count == 0 && foreign.NoOwnedPort, "Config without owned listener never triggers request");
                            string queue = "Request queue name: fixture\n Processes:\n  ID: " + pid + ", image: fixture.exe\n " + url + "\n";
                            var urls = ServiceHttpSys.Parse(queue, (int)pid);
                            Check(urls.Count == 1 && new Uri(urls[0]).DnsSafeHost == address.ToString(), "HTTP.sys NIC address and scope retained");
                            Check(ServiceHttpSys.Parse(queue, (int)pid + 1).Count == 0, "Foreign PID rejected");
                        }
                        finally { Directory.Delete(root, true); }
                        if (address.AddressFamily == AddressFamily.InterNetworkV6)
                        {
                            using (var udp = new UdpClient(new IPEndPoint(address, 0)))
                            {
                                int udpPort = ((IPEndPoint)udp.Client.LocalEndPoint).Port;
                                var row = ServiceEndpoints.Listeners(pid, true).Single(item => item.Port == udpPort);
                                Check(IPAddress.Parse(row.Address.Trim('[', ']')).Equals(address), "Native UDP IPv6 scope agrees with socket");
                            }
                            if (address.IsIPv6LinkLocal) scopedLive++;
                        }
                        nic++;
                    }
                    catch (SocketException error) { Console.WriteLine("SKIP unavailable interface: " + error.SocketErrorCode); }
                    finally { if (listener != null) listener.Stop(); }
                }
                Console.WriteLine("PASS " + checks + " local interface/IPv6/config/HTTP.sys/ownership checks; live interfaces=" + nic + "; scoped IPv6=" + scopedLive + ". No service changes.");
                if (nic == 0) Console.WriteLine("SKIP live NIC coverage: no bindable assigned address.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
