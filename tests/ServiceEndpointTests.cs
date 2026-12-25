using System;using System.Linq;using System.Net;using System.Net.Sockets;using System.Diagnostics;using System.Threading;
namespace ServiceTool{internal static class ServiceEndpointTests{
[STAThread]static int Main(string[] args){try{WrapperChildCheck();uint pid=(uint)Process.GetCurrentProcess().Id;foreach(var ip in new[]{IPAddress.Loopback,IPAddress.IPv6Loopback}){var server=new TcpListener(ip,0);server.Start();try{int port=((IPEndPoint)server.LocalEndpoint).Port;if(!ServiceEndpoints.Listeners(pid).Any(l=>l.Port==port&&l.Pid==pid))throw new Exception("Native PID/port mismatch "+ip);}finally{server.Stop();}}Console.WriteLine("PASS native IPv4/IPv6 listeners linked to exact PID");StartupPortChecks(pid);MobileChecks();if(!args.Contains("--live"))return 0;var info=ServiceEndpoints.Inspect("DK.Banking.Agent");Console.WriteLine(info.Summary);if(info.Checks.Count>0){foreach(var url in info.Checks){if(!ServiceEndpoints.StillOwns("DK.Banking.Agent",url))throw new Exception("Ownership lost");var result=ServiceProbe.Check(url,CancellationToken.None);if(!result.Message.Contains("Служба отвечает"))throw new Exception(result.Message);Console.WriteLine("PASS discovered Banking address -> HTTP200 Pong: "+url);}}else if(info.Pid==0)Console.WriteLine("SKIP: live Banking agent is not running");else throw new Exception("Running Banking agent has no verified HTTP endpoint");var stopped=ServiceEndpoints.Inspect("DK.Fiscalization.Agent.Atol");if(stopped.Pid==0&&stopped.Checks.Count!=0)throw new Exception("Stopped service has check URL");Console.WriteLine("PASS stopped-service read, no start operation");return 0;}catch(Exception e){Console.WriteLine(e);return 1;}}


private static void WrapperChildCheck()
{
    string executable = System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe");
    using (var child = Process.Start(new ProcessStartInfo(executable, "/d /k")
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
    }))
    {
        try
        {
            uint parent = (uint)Process.GetCurrentProcess().Id;
            if (!NssmServiceProcess.FindChildren(parent, executable).Contains((uint)child.Id) ||
                NssmServiceProcess.FindChildren(parent, executable + ".other").Count != 0)
                throw new Exception("NSSM child matching must verify native parent PID and executable path");
            Console.WriteLine("PASS NSSM ownership filter with a real Windows child process");
        }
        finally
        {
            child.StandardInput.WriteLine("exit");
            if (!child.WaitForExit(3000)) child.Kill();
        }
    }
}

private static void MobileChecks()
{
    string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bars-mobile-config-" + Guid.NewGuid().ToString("N"));
    System.IO.Directory.CreateDirectory(directory);
    string config = System.IO.Path.Combine(directory, "Config.xml");
    string settings = System.IO.Path.Combine(directory, "appsettings.json");
    string linkConfig = System.IO.Path.Combine(directory, "DKLinkMark.cfg");
    try
    {
        System.IO.File.WriteAllText(config, "<Config><Port>8881</Port></Config>");
        string executable = System.IO.Path.Combine(directory, "Bars.Mobile.CashDesk.Service.exe");
        var configured = ServiceHostingConfig.Read(executable);
        var other = ServiceHttpSys.Parse(
            "  Request queue name: mobile\r\n   Controller process:\r\n    ID: 300, controller.exe\r\n" +
            "   Processes:\r\n    ID: 100, a.exe\r\n   Request queue name: mobile\r\n   HTTP://+:8881/\r\n" +
            "  Request queue name: other\r\n   Processes:\r\n    ID: 200, b.exe\r\n   HTTP://+:80/\r\n", 100);
        if (other.Count != 1 || other[0] != "http://localhost:8881/")
            throw new Exception("HTTP.sys accepted a different queue");
        var detected = new ServiceEndpointInfo();
        string mobileRoute = ServiceDiagnosticRoutes.Find(executable);
        ServiceEndpoints.SelectChecks(detected, mobileRoute, configured, other);
        if (detected.Checks.Single() != "http://localhost:8881/Info/Ping" ||
            detected.HttpAddresses.Single() != "http://localhost:8881/")
            throw new Exception("Configured port was not selected from the owned queue");
        other = new System.Collections.Generic.List<string> { "http://localhost/" };
        detected = new ServiceEndpointInfo();
        ServiceEndpoints.SelectChecks(detected, mobileRoute, configured, other);
        if (detected.Checks.Count != 0 || !detected.Summary.Contains("8881") ||
            detected.ConfiguredCheck != "http://localhost:8881/Info/Ping")
            throw new Exception("Unrelated port 80 was accepted for Mobile CashDesk");
        System.IO.File.WriteAllText(config, "<Config><Port>18881</Port></Config>");
        detected.Listeners.Add(new ServiceListener { Address = "[::]", Port = 18881 });
        ServiceEndpoints.SelectChecks(detected, mobileRoute, ServiceHostingConfig.Read(executable), other);
        if (detected.Checks.Single() != "http://localhost:18881/Info/Ping")
            throw new Exception("Changed port was not discovered through process ownership");
        var prefixed = new ServiceEndpointInfo();
        ServiceEndpoints.SelectChecks(prefixed, mobileRoute, ServiceHostingConfig.Read(executable),
            new System.Collections.Generic.List<string> { "http://localhost:18881/mobile/" });
        if (prefixed.Checks.Single() != "http://localhost:18881/mobile/Info/Ping")
            throw new Exception("Diagnostic path lost the registered URL prefix");
        prefixed = new ServiceEndpointInfo();
        ServiceEndpoints.SelectChecks(prefixed, null, new System.Collections.Generic.List<string>(),
            new System.Collections.Generic.List<string> { "http://localhost:18881/mobile/" });
        if (prefixed.Checks.Single() != "tcp://localhost:18881/" || prefixed.HttpAddresses.Count != 0)
            throw new Exception("Unknown service must not request the HTTP root or look for Swagger");

        System.IO.File.WriteAllText(settings, "{// comment\n\"Urls\":\"http://*:43800\", " +
            "\"Client\":{\"Urls\":\"http://localhost:43801\"}, " +
            "\"Kestrel\":{\"Endpoints\":{\"Secure\":{\"Url\":\"https://[::]:43802/\"}}}}");
        var known = ServiceHostingConfig.Read(System.IO.Path.Combine(directory, "Bars.PaymentProcessing.Service.exe"));
        if (!known.Contains("http://localhost:43800/") || !known.Contains("https://localhost:43802/") ||
            known.Any(url => url.Contains("43801")))
            throw new Exception("Only ASP.NET hosting URLs are used, including Kestrel HTTPS URLs");
        System.IO.File.Delete(settings);
        System.IO.File.Delete(config);
        System.IO.File.WriteAllText(linkConfig,
            "<Configuration><ServicePort>50199</ServicePort><ServicePortNoSsl>50198</ServicePortNoSsl></Configuration>");
        var link = ServiceHostingConfig.Read(System.IO.Path.Combine(directory, "DKLinkMark.exe"));
        if (!link.SequenceEqual(new[] { "http://localhost:50198/", "https://localhost:50199/" }))
            throw new Exception("DKLinkMark scheme must come from the corresponding binding");
        if (ServiceHttpSys.Parse("  Имя очереди запросов: общая\r\n Процессы:\r\n ИД: 100, a.exe\r\n ИД: 200, b.exe\r\n HTTP://+:80/\r\n", 100).Count != 0)
            throw new Exception("Shared HTTP.sys queue was attributed to one process");
    }
    finally
    {
        System.IO.File.Delete(config);
        System.IO.File.Delete(settings);
        System.IO.File.Delete(linkConfig);
        System.IO.Directory.Delete(directory);
    }
    Console.WriteLine("PASS Mobile CashDesk port from config, conflicting port 80, changed port and HTTP.sys queues");
    var modern = new[] {
        new[] { "Bars.Access.Service", "Info/Ping" },
        new[] { "Bars.AccessControllers.Agent.Service", "Info/Ping" },
        new[] { "Bars.PaymentProcessing.Service", "Info/Ping" },
        new[] { "Bars.Trainers.Service", "Info/Ping" },
        new[] { "DK.Banking.Agent", "Info/Ping" },
        new[] { "Bars.MobileService", "info/version" },
        new[] { "Bars.Loyalty.Service", "health" },
        new[] { "Bars.Integrations.PMS.Service", "health/live" },
        new[] { "Bars.NodeSynchronization.Service", "api/Info/AppVersion" },
        new[] { "DKLinkMark", "api/v1/version" }
    };
    foreach (var fixture in modern)
    {
        var sample = new ServiceEndpointInfo();
        sample.Listeners.Add(new ServiceListener { Address = "[::]", Port = 18323 });
        var urls = new System.Collections.Generic.List<string> { "http://localhost:18323/", "http://localhost:18324/" };
        ServiceEndpoints.SelectChecks(sample, ServiceDiagnosticRoutes.Find(fixture[0] + ".exe"), urls,
            new System.Collections.Generic.List<string>());
        if (sample.Checks.Single() != "http://localhost:18323/" + fixture[1])
            throw new Exception("Incorrect diagnostic operation or port for " + fixture[0]);
    }
    string retired = System.IO.Path.GetFullPath("BARS.SyncExternal.WebApiSelfHost.exe");
    var excluded = ServiceEndpoints.InspectExecutable(retired);
    if (ServiceDiagnosticRoutes.Find(retired) != null || excluded.Checks.Count != 0 ||
        excluded.HttpAddresses.Count != 0 || !excluded.Summary.Contains("отключена"))
        throw new Exception("Retired SyncExternal must have no diagnostics, including TCP fallback");
    Console.WriteLine("PASS documented diagnostic route profiles, production binding rules and TCP-only fallback");
}

private static void StartupPortChecks(uint pid)
{
    string folder = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "port-test-" + Guid.NewGuid().ToString("N"));
    System.IO.Directory.CreateDirectory(folder);
    string executable = System.IO.Path.Combine(folder, "DKLinkMark.exe");
    string xml = System.IO.Path.ChangeExtension(executable, ".cfg");
    string json = System.IO.Path.Combine(folder, "appsettings.json");
    string legacyExe = System.IO.Path.Combine(folder, "HttpService.exe");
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
            System.IO.File.WriteAllText(legacyExe + ".config",
                "<configuration><applicationSettings><HttpService.Properties.Settings>" +
                "<setting name=\"Port\" serializeAs=\"String\"><value>" + tcpPort + "</value></setting>" +
                "</HttpService.Properties.Settings></applicationSettings></configuration>");
            if (!ServiceStartupPorts.Check(legacyExe, 0).Any(line =>
                line.Contains("TCP " + tcpPort + " из конфигурации занят") && line.Contains("PID " + pid)))
                throw new Exception("Legacy .NET applicationSettings port must be checked before Windows service startup");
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
        System.IO.File.Delete(legacyExe + ".config");
        System.IO.Directory.Delete(folder);
    }
}
}}
