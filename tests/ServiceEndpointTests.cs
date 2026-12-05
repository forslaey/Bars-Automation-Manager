using System;using System.Linq;using System.Net;using System.Net.Sockets;using System.Diagnostics;using System.Threading;
namespace ServiceTool{internal static class ServiceEndpointTests{
[STAThread]static int Main(string[] args){try{uint pid=(uint)Process.GetCurrentProcess().Id;foreach(var ip in new[]{IPAddress.Loopback,IPAddress.IPv6Loopback}){var server=new TcpListener(ip,0);server.Start();try{int port=((IPEndPoint)server.LocalEndpoint).Port;if(!ServiceEndpoints.Listeners(pid).Any(l=>l.Port==port&&l.Pid==pid))throw new Exception("Native PID/port mismatch "+ip);}finally{server.Stop();}}Console.WriteLine("PASS native IPv4/IPv6 listeners linked to exact PID");StartupPortChecks(pid);if(!args.Contains("--live"))return 0;var info=ServiceEndpoints.Inspect("DK.Banking.Agent");Console.WriteLine(info.Summary);if(info.Checks.Count>0){foreach(var url in info.Checks){if(!ServiceEndpoints.StillOwns("DK.Banking.Agent",url))throw new Exception("Ownership lost");var result=ServiceProbe.Check(url,CancellationToken.None);if(!result.Message.Contains("Служба отвечает"))throw new Exception(result.Message);Console.WriteLine("PASS discovered Banking address -> HTTP200 Pong: "+url);}}else if(info.Pid==0)Console.WriteLine("SKIP: live Banking agent is not running");else throw new Exception("Running Banking agent has no verified HTTP endpoint");var stopped=ServiceEndpoints.Inspect("DK.Fiscalization.Agent.Atol");if(stopped.Pid==0&&stopped.Checks.Count!=0)throw new Exception("Stopped service has check URL");Console.WriteLine("PASS stopped-service read, no start operation");return 0;}catch(Exception e){Console.WriteLine(e);return 1;}}

private static void StartupPortChecks(uint pid)
{
    string folder = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "port-test-" + Guid.NewGuid().ToString("N"));
    System.IO.Directory.CreateDirectory(folder);
    string executable = System.IO.Path.Combine(folder, "DKLinkMark.exe");
    string xml = System.IO.Path.ChangeExtension(executable, ".cfg");
    string json = System.IO.Path.Combine(folder, "appsettings.json");
    var tcp = new TcpListener(IPAddress.Loopback, 0);
    var tcp6 = new TcpListener(IPAddress.IPv6Loopback, 0);
    try
    {
        tcp.Start();
        tcp6.Start();
        using (var udp = new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback, 0)))
        {
            int tcpPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
            int tcp6Port = ((IPEndPoint)tcp6.LocalEndpoint).Port;
            int udpPort = ((IPEndPoint)udp.Client.LocalEndPoint).Port;
            var listener = ServiceEndpoints.Listeners(null, true).SingleOrDefault(item =>
                item.Pid == pid && item.Port == udpPort && item.Address == "[::1]");
            if (listener == null) throw new Exception("Windows UDP IPv6 PID lookup failed");
            System.IO.File.WriteAllText(xml, "<Configuration><ServicePort>" + tcpPort + "</ServicePort>" +
                "<UdpListenPort>" + udpPort + "</UdpListenPort><Client><Port>3306</Port></Client></Configuration>");
            System.IO.File.WriteAllText(json, "{\"Kestrel\":{\"Endpoints\":{\"Local\":{\"Url\":\"https://[::1]:" +
                tcp6Port + "\"}}},\"ApiHost\":\"https://example.test:8433\"}");
            var found = ServiceStartupPorts.Check(executable, 0);
            foreach (string expected in new[] { "TCP " + tcpPort, "TCP " + tcp6Port, "UDP " + udpPort })
                if (!found.Any(line => line.Contains(expected + " из конфигурации занят") &&
                    line.Contains("PID " + pid) && line.Contains(Process.GetCurrentProcess().ProcessName)))
                    throw new Exception("Configured port and owner were missing: " + expected);
            if (ServiceStartupPorts.Check(executable, pid).Any(line => line.Contains("занят")))
                throw new Exception("Already running service reported its own listener");
            System.IO.File.WriteAllText(xml, "<Configuration><ApiHost>https://localhost:" + tcpPort +
                "</ApiHost><WebApiPort>http://127.0.0.2:" + tcpPort + "</WebApiPort></Configuration>");
            System.IO.File.Delete(json);
            if (ServiceStartupPorts.Check(executable, 0).Any(line => line.Contains("занят")))
                throw new Exception("Remote endpoint or separate local address was reported as a collision");
            System.IO.File.WriteAllText(xml, "<Configuration><ServicePort>test_secret_395<");
            var failure = ServiceStartupPorts.Check(executable, 0).Single();
            if (!failure.Contains("Не удалось прочитать") || failure.Contains("test_secret_395"))
                throw new Exception("Invalid XML was not handled without leaking configuration values");
        }
        Console.WriteLine("PASS config TCP/UDP conflicts, ownership, unrelated endpoints, already running process and config errors");
    }
    finally
    {
        tcp.Stop();
        tcp6.Stop();
        System.IO.File.Delete(xml);
        System.IO.File.Delete(json);
        System.IO.Directory.Delete(folder);
    }
}
}}
