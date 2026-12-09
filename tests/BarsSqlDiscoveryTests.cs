using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class BarsSqlDiscoveryTests
    {
        private const string FixtureInstance = "ServerName;SQL-FIXTURE;InstanceName;Named_SQL;IsClustered;No;Version;16.0.1;tcp;51433;;";

        private static void Check(bool condition, string label)
        {
            if (!condition) throw new Exception(label);
        }

        private static byte[] Reply(string entries)
        {
            byte[] data = Encoding.Default.GetBytes(entries);
            byte[] packet = new byte[data.Length + 3];
            packet[0] = 0x05;
            packet[1] = (byte)data.Length;
            packet[2] = (byte)(data.Length >> 8);
            Array.Copy(data, 0, packet, 3, data.Length);
            return packet;
        }

        private static void CheckProtocol()
        {
            string entries = FixtureInstance + "ServerName;SQL-FIXTURE;InstanceName;MSSQLSERVER;;";
            byte[] packet = Reply(entries);
            Check(BarsSqlDiscovery.ParseReply(packet, null).SequenceEqual(new[] { @"SQL-FIXTURE\Named_SQL", "SQL-FIXTURE" }),
                "One Browser packet lists both the named and default instance");
            Check(BarsSqlDiscovery.ParseReply(packet, "site-db.example").SequenceEqual(new[] { @"site-db.example\Named_SQL", "site-db.example" }),
                "A directed reply uses the reachable name rather than the server's advertised name");
            Check(BarsSqlDiscovery.ParseReply(Reply("ServerName;bad,host;InstanceName;Named;;"), null).Length == 0 &&
                BarsSqlDiscovery.ParseReply(packet.Take(packet.Length - 1).ToArray(), null).Length == 0,
                "Malformed names and truncated datagrams add no addresses");
            Check(BarsSqlDiscovery.DirectedHost(@"tcp:site-db.example\Named_SQL") == "site-db.example" &&
                BarsSqlDiscovery.DirectedHost(@".\Named_SQL") == null &&
                BarsSqlDiscovery.DirectedHost("tcp:site-db.example,51433") == null,
                "Directed lookup skips local aliases and manually supplied ports");
            var address = IPAddress.Parse("192.168.10.34");
            Check(BarsSqlDiscovery.BroadcastAddress(address, IPAddress.Parse("255.255.255.224")).ToString() == "192.168.10.63" &&
                BarsSqlDiscovery.BroadcastAddress(address, IPAddress.Parse("255.255.255.254")) == null,
                "Broadcast target respects the actual prefix and point-to-point networks");
        }

        private static void CheckUdp(bool broadcast)
        {
            using (var browser = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var cancellation = new CancellationTokenSource())
            using (var received = new ManualResetEventSlim(false))
            {
                var names = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var endpoint = (IPEndPoint)browser.Client.LocalEndPoint;
                var receiveRequest = browser.ReceiveAsync();
                var probe = BarsSqlDiscovery.Probe(endpoint, broadcast ? IPAddress.Loopback : null, broadcast ? null : "fixture.example",
                    name => { names.Enqueue(name); if (names.Count == (broadcast ? 2 : 1)) received.Set(); }, cancellation.Token);
                try
                {
                    Check(receiveRequest.Wait(2500), "A real UDP request reached the loopback Browser fixture");
                    var request = receiveRequest.Result;
                    Check(request.Buffer.SequenceEqual(new byte[] { broadcast ? (byte)2 : (byte)3 }), "The request uses the matching SSRP message");
                    var packet = Reply(FixtureInstance);
                    browser.Send(packet, packet.Length, request.RemoteEndPoint);
                    if (broadcast)
                    {
                        var other = Reply("ServerName;SQL-OTHER;InstanceName;MSSQLSERVER;;");
                        browser.Send(other, other.Length, request.RemoteEndPoint);
                    }
                    Check(received.Wait(2500), "SSRP reports each response while the receive window is open");
                    if (broadcast) Check(!probe.IsCompleted, "Broadcast stays open for additional results until cancellation");
                    else Check(probe.Wait(2500), "A directed query finishes after the first valid response");
                    Check(names.Contains(broadcast ? @"SQL-FIXTURE\Named_SQL" : @"fixture.example\Named_SQL"),
                        "The UDP response provides a selectable SQL address");
                }
                finally
                {
                    var timer = Stopwatch.StartNew();
                    cancellation.Cancel();
                    Check(probe.Wait(1500), "Cancelling discovery closes the waiting socket");
                    Check(timer.ElapsedMilliseconds < 1500, "No receive continues after cancellation");
                }
            }
        }

        private static void CheckHistory()
        {
            string path = @"Software\BARS\SqlDiscoveryTest-" + Guid.NewGuid().ToString("N");
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    BarsSqlDiscovery.RememberServer("fixture-" + i, path);
                    Thread.Sleep(2);
                }
                BarsSqlDiscovery.RememberServer("FIXTURE-17", path);
                string[] recent = BarsSqlDiscovery.RecentServers(path);
                Check(recent.Length == 16 && recent[0].Equals("fixture-17", StringComparison.OrdinalIgnoreCase) &&
                    !recent.Contains("fixture-0"), "History persists, is bounded and refreshes repeated addresses");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(path, false); }
        }

        private static void CheckBroadcastNames()
        {
            var source = IPAddress.Parse("192.0.2.12");
            var stopped = new TaskCompletionSource<bool>();
            Check(BarsSqlDiscovery.MatchesBroadcastSource(@"SQL-FIXTURE\Named_SQL", source,
                host => Task.FromResult(host == "SQL-FIXTURE" ? new[] { source } : new IPAddress[0]),
                stopped.Task, CancellationToken.None).GetAwaiter().GetResult(), "Matching SQL Browser name is selectable");
            Check(!BarsSqlDiscovery.MatchesBroadcastSource(@"SQL-FIXTURE\Named_SQL", source,
                host => Task.FromResult(new[] { IPAddress.Parse("192.0.2.99") }),
                stopped.Task, CancellationToken.None).GetAwaiter().GetResult(), "Conflicting hosts mapping is excluded");
            stopped.SetResult(true);
            var unfinished = new TaskCompletionSource<IPAddress[]>();
            Check(!BarsSqlDiscovery.MatchesBroadcastSource("SQL-FIXTURE", source, host => unfinished.Task,
                stopped.Task, CancellationToken.None).GetAwaiter().GetResult(), "DNS cannot exceed the search window");
        }

        private static int Main()
        {
            try
            {
                CheckProtocol();
                CheckUdp(false);
                CheckUdp(true);
                CheckHistory();
                CheckBroadcastNames();
                Console.WriteLine("PASS: SSRP parsing, directed UDP, multiple replies, cancellation, subnet masks and recent servers.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
