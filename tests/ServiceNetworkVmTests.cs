using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ServiceTool
{
    internal static class ServiceNetworkVmTests
    {
        private static int checks;
        private static void Check(bool value, string name) { if (!value) throw new Exception(name); checks++; }
        private static bool Bindable(IPAddress address)
        {
            var socket = new TcpListener(address, 0);
            try { socket.Start(); return true; }
            catch (SocketException) { return false; }
            finally { socket.Stop(); }
        }
        private static string Run(string exe, string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Unicode, StandardErrorEncoding = Encoding.Unicode }))
            {
                var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000)) { process.Kill(); throw new TimeoutException(arguments); }
                string text = output.Result + errors.Result;
                if (process.ExitCode != 0 && !(arguments.StartsWith("start ") && text.Contains("SERVICE_START_PENDING")) &&
                    !(arguments.StartsWith("stop ") && text.Contains("SERVICE_STOP_PENDING")))
                    throw new Exception(arguments + ": " + text);
                return text;
            }
        }
        private static void Worker(string[] args)
        {
            using (var listener = new HttpListener())
            {
                listener.Prefixes.Add("http://+:" + args[1] + "/"); listener.Start(); File.WriteAllText(args[2], "ready");
                while (true)
                {
                    var context = listener.GetContext(); byte[] body = Encoding.ASCII.GetBytes("\"Pong\"");
                    context.Response.ContentLength64 = body.Length;
                    context.Response.OutputStream.Write(body, 0, body.Length); context.Response.Close();
                }
            }
        }
        [STAThread] private static int Main(string[] args)
        {
            if (args.Length == 3 && args[0] == "--vm-worker") { Worker(args); return 0; }
            if (Environment.GetEnvironmentVariable("BARS_ISOLATED_VM") != "1")
            { Console.WriteLine("SKIP: disposable VM only; no host service changes"); return 0; }
            string root = Path.Combine(Path.GetTempPath(), "bars-network-vm-" + Guid.NewGuid().ToString("N"));
            string service = "Bars.Audit.Fixture." + Guid.NewGuid().ToString("N");
            string nssm = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nssm.exe");
            bool installed = false;
            try
            {
                Directory.CreateDirectory(root);
                string worker = Path.Combine(root, "Bars.Mobile.CashDesk.Service.exe");
                File.Copy(Process.GetCurrentProcess().MainModule.FileName, worker);
                var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
                string ready = Path.Combine(root, "ready.txt");
                var nic = LocalServiceAddress.Assigned().First(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip) && Bindable(ip));
                string url = "http://" + nic + ":" + port + "/";
                File.WriteAllText(Path.Combine(root, "appsettings.json"), "{\"urls\":\"" + url + "\"}");
                Run(nssm, "install " + service + " \"" + worker + "\" --vm-worker " + port + " \"" + ready + "\""); installed = true;
                Run(nssm, "set " + service + " AppDirectory \"" + root + "\""); Run(nssm, "start " + service);
                var deadline = DateTime.UtcNow.AddSeconds(25);
                while (!File.Exists(ready) && DateTime.UtcNow < deadline) Thread.Sleep(100);
                Check(File.Exists(ready), "Real NSSM worker started");
                var endpoint = ServiceEndpoints.Inspect(service);
                while (!endpoint.RegisteredRunning && DateTime.UtcNow < deadline) { Thread.Sleep(100); endpoint = ServiceEndpoints.Inspect(service); }
                Check(endpoint.Pid != 0 && endpoint.RegisteredPid != endpoint.Pid && endpoint.RegisteredRunning, "SCM wrapper/worker PID separated");
                Check(endpoint.Checks.Any(item => item.Contains(port.ToString())), "Actual HTTP.sys queue discovered through NSSM");
                Check(endpoint.Checks.All(item => ServiceProbe.Check(item, CancellationToken.None).Responded), "Discovered NSSM diagnostic routes respond");
                var response = ServiceProbe.Check(url + "Info/Ping", CancellationToken.None);
                Check(response.Responded && response.Code == 200 && !response.PingMismatch,
                    "NIC HTTP.sys Ping: " + url + " code=" + response.Code + " " + response.Message);
                Check(!endpoint.NoOwnedPort, "Owned HTTP.sys listener never reported missing");
                Run(nssm, "stop " + service);
                var stopped = ServiceEndpoints.Inspect(service);
                deadline = DateTime.UtcNow.AddSeconds(15);
                while (stopped.Pid != 0 && DateTime.UtcNow < deadline) { Thread.Sleep(100); stopped = ServiceEndpoints.Inspect(service); }
                Check(stopped.Pid == 0 && stopped.Checks.Count == 0, "Stopped NSSM never has a diagnostic target");
                Console.WriteLine("PASS " + checks + " real NSSM 2.24 / HTTP.sys / NIC / stopped status checks; fixture service removed in finally");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally
            {
                if (installed) { try { Run(nssm, "stop " + service); } catch { } Run(nssm, "remove " + service + " confirm"); }
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
