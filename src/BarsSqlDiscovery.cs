using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class BarsSqlDiscovery
    {
        private const int BrowserPort = 1434;
        internal const int SearchMilliseconds = 1600;
        private const string InstanceKey = @"SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL";
        internal const string HistoryKey = @"Software\BARS\Менеджер автоматизации Барс\SqlServers";
        private const int HistoryLimit = 16;

        internal static string[] LocalInstances()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                if (view == RegistryView.Registry64 && !Environment.Is64BitOperatingSystem) continue;
                try
                {
                    using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = hive.OpenSubKey(InstanceKey))
                        if (key != null)
                            foreach (string name in key.GetValueNames().Where(IsName))
                                names.Add(name);
                }
                catch (Exception error)
                {
                    if (!IsRegistryError(error)) throw;
                    Trace.TraceWarning("Не удалось прочитать список локальных экземпляров SQL: " + error.Message);
                }
            }
            return names.OrderByDescending(IsLocalServiceRunning).ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name => InstanceAddress(Environment.MachineName, name)).ToArray();
        }

        private static bool IsLocalServiceRunning(string instance)
        {
            string serviceName = instance.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase)
                ? "MSSQLSERVER" : "MSSQL$" + instance;
            try
            {
                using (var service = new ServiceController(serviceName))
                    return service.Status == ServiceControllerStatus.Running;
            }
            catch (Exception error)
            {
                if (!(error is Win32Exception || error is InvalidOperationException || error is SecurityException)) throw;
                Trace.TraceWarning("Не удалось прочитать состояние локальных служб SQL: " + error.Message);
                return false;
            }
        }

        internal static string[] RecentServers(string registryPath = HistoryKey)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(registryPath))
                    return key == null ? new string[0] : OrderedHistory(key).Take(HistoryLimit).ToArray();
            }
            catch (Exception error)
            {
                if (!IsRegistryError(error)) throw;
                Trace.TraceWarning("Не удалось прочитать историю серверов SQL: " + error.Message);
                return new string[0];
            }
        }

        internal static void RememberServer(string address, string registryPath = HistoryKey)
        {
            if (!IsHistoryAddress(address)) return;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(registryPath))
                {
                    if (key == null) return;
                    key.SetValue(address.Trim(), DateTime.UtcNow.Ticks, RegistryValueKind.QWord);
                    foreach (string old in OrderedHistory(key).Skip(HistoryLimit)) key.DeleteValue(old, false);
                }
            }
            catch (Exception error)
            {
                if (!IsRegistryError(error)) throw;
                Trace.TraceWarning("Не удалось обновить историю серверов SQL: " + error.Message);
            }
        }

        private static IEnumerable<string> OrderedHistory(RegistryKey key)
        {
            return key.GetValueNames().Where(IsHistoryAddress)
                .Select(name => new { Name = name, Time = key.GetValue(name) as long? })
                .Where(entry => entry.Time.HasValue).OrderByDescending(entry => entry.Time).Select(entry => entry.Name);
        }

        private static bool IsHistoryAddress(string value)
        { return !String.IsNullOrWhiteSpace(value) && value.Length <= 512 && !value.Any(Char.IsControl); }

        private static bool IsRegistryError(Exception error)
        { return error is IOException || error is UnauthorizedAccessException || error is SecurityException; }

        private static bool IsName(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && name.Length <= 255 &&
                name.All(ch => Char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == '_' || ch == '$');
        }

        private static string InstanceAddress(string host, string instance)
        { return String.Equals(instance, "MSSQLSERVER", StringComparison.OrdinalIgnoreCase) ? host : host + "\\" + instance; }

        internal static string DirectedHost(string address)
        {
            if (String.IsNullOrWhiteSpace(address)) return null;
            address = address.Trim();
            if (address.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) address = address.Substring(4);
            // Explicit ports and other protocols already describe how to reach the server.
            if (address.Contains(",") || address.Contains(":")) return null;
            string host = address.Split('\\')[0];
            return IsName(host) && host != "." && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
                !host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) && !host.StartsWith("127.", StringComparison.Ordinal)
                ? host : null;
        }

        internal static Task Search(string[] known, Action<string> report, CancellationToken cancellation)
        {
            return Task.Run(async delegate
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    deadline.CancelAfter(SearchMilliseconds);
                    var token = deadline.Token;
                    var stopped = Task.Delay(Timeout.Infinite, token);
                    var reported = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
                    Action<string> reportOnce = address =>
                    {
                        if (!token.IsCancellationRequested && reported.Count < 512 && reported.TryAdd(address, 0)) report(address);
                    };
                    var queries = known.Select(DirectedHost).Where(host => host != null).Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(6).Select(host => ProbeKnownHost(host, reportOnce, stopped, token)).ToList();
                    try
                    {
                        queries.Add(ProbeLocalNetworks(reportOnce, stopped, token));
                        await Task.WhenAll(queries).ConfigureAwait(false);
                    }
                    finally { deadline.Cancel(); }
                }
                cancellation.ThrowIfCancellationRequested();
            }, cancellation);
        }

        private static async Task ProbeLocalNetworks(Action<string> report, Task stopped, CancellationToken token)
        {
            var readTargets = Task.Run(() => BroadcastTargets(), token);
            if (await Task.WhenAny(readTargets, stopped).ConfigureAwait(false) != readTargets || token.IsCancellationRequested) return;
            var targets = await readTargets.ConfigureAwait(false);
            var lookups = new ConcurrentDictionary<string, Lazy<Task<IPAddress[]>>>(StringComparer.OrdinalIgnoreCase);
            await Task.WhenAll(targets.Select(pair => Probe(new IPEndPoint(pair.Value, BrowserPort), pair.Key, null, report, token,
                (name, source) => MatchesBroadcastSource(name, source,
                    host => lookups.GetOrAdd(host, key => new Lazy<Task<IPAddress[]>>(() => Resolve(key))).Value, stopped, token))))
                .ConfigureAwait(false);
        }

        private static IEnumerable<KeyValuePair<IPAddress, IPAddress>> BroadcastTargets()
        {
            var addresses = new Dictionary<IPAddress, IPAddress>();
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;
                    var subnets = new HashSet<IPAddress>();
                    foreach (var entry in adapter.GetIPProperties().UnicastAddresses)
                    {
                        var address = entry.Address;
                        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) continue;
                        var broadcast = BroadcastAddress(address, entry.IPv4Mask);
                        if (broadcast != null && subnets.Add(broadcast)) addresses[address] = broadcast;
                    }
                }
            }
            catch (NetworkInformationException error)
            { Trace.TraceWarning("Не удалось прочитать сетевые интерфейсы для поиска SQL: " + error.Message); }
            return addresses;
        }

        internal static IPAddress BroadcastAddress(IPAddress address, IPAddress mask)
        {
            if (mask == null || mask.Equals(IPAddress.Any)) return null;
            byte[] bytes = address.GetAddressBytes(), maskBytes = mask.GetAddressBytes();
            if (maskBytes[0] == 255 && maskBytes[1] == 255 && maskBytes[2] == 255 && maskBytes[3] >= 254) return null;
            for (int i = 0; i < bytes.Length; i++) bytes[i] |= (byte)~maskBytes[i];
            return new IPAddress(bytes);
        }

        private static async Task ProbeKnownHost(string host, Action<string> report, Task stopped, CancellationToken token)
        {
            try
            {
                IPAddress address;
                if (!IPAddress.TryParse(host, out address))
                {
                    var lookup = Resolve(host);
                    if (await Task.WhenAny(lookup, stopped).ConfigureAwait(false) != lookup || token.IsCancellationRequested) return;
                    var addresses = await lookup.ConfigureAwait(false);
                    await Task.WhenAll(addresses.Take(4).Select(ip => Probe(new IPEndPoint(ip, BrowserPort), null, host, report, token)))
                        .ConfigureAwait(false);
                    return;
                }
                await Probe(new IPEndPoint(address, BrowserPort), null, host, report, token).ConfigureAwait(false);
            }
            catch (ArgumentException error) { Trace.TraceWarning("Не удалось прочитать сетевой адрес SQL: " + error.Message); }
        }

        private static async Task<IPAddress[]> Resolve(string host)
        {
            try { return await Dns.GetHostAddressesAsync(host).ConfigureAwait(false); }
            catch (SocketException) { return new IPAddress[0]; }
            catch (ArgumentException) { return new IPAddress[0]; }
        }

        internal static async Task<bool> MatchesBroadcastSource(string address, IPAddress source,
            Func<string, Task<IPAddress[]>> resolve, Task stopped, CancellationToken token)
        {
            string host = address.Split('\\')[0];
            var lookup = resolve(host);
            return await Task.WhenAny(lookup, stopped).ConfigureAwait(false) == lookup && !token.IsCancellationRequested &&
                (await lookup.ConfigureAwait(false)).Contains(source);
        }

        private static async Task ReportVerified(string name, IPAddress source, Func<string, IPAddress, Task<bool>> verify,
            Action<string> report)
        {
            if (await verify(name, source).ConfigureAwait(false)) report(name);
        }

        internal static async Task Probe(IPEndPoint endpoint, IPAddress broadcastSource, string knownHost, Action<string> report,
            CancellationToken token, Func<string, IPAddress, Task<bool>> verify = null)
        {
            bool broadcast = broadcastSource != null;
            if (token.IsCancellationRequested) return;
            var pending = new List<Task>();
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var socket = broadcast ? new UdpClient(new IPEndPoint(broadcastSource, 0)) : new UdpClient(endpoint.AddressFamily))
                using (token.Register(socket.Close))
                {
                    if (broadcast) socket.EnableBroadcast = true;
                    else socket.Connect(endpoint);
                    byte[] request = { broadcast ? (byte)0x02 : (byte)0x03 };
                    await socket.SendAsync(request, request.Length, broadcast ? endpoint : null).ConfigureAwait(false);
                    while (!token.IsCancellationRequested)
                    {
                        var reply = await socket.ReceiveAsync().ConfigureAwait(false);
                        if (token.IsCancellationRequested || reply.RemoteEndPoint.Port != endpoint.Port) continue;
                        var names = ParseReply(reply.Buffer, knownHost);
                        foreach (string name in names)
                        {
                            if (verify == null) report(name);
                            else if (candidates.Count < 512 && candidates.Add(reply.RemoteEndPoint.Address + "|" + name))
                                pending.Add(ReportVerified(name, reply.RemoteEndPoint.Address, verify, report));
                        }
                        if (!broadcast && names.Length != 0) return;
                    }
                }
            }
            catch (ObjectDisposedException) { if (!token.IsCancellationRequested) throw; }
            catch (SocketException error)
            {
                if (!token.IsCancellationRequested && error.SocketErrorCode != SocketError.ConnectionReset)
                    Trace.TraceWarning("Запрос SQL Browser завершился кодом " + error.SocketErrorCode + ".");
            }
            await Task.WhenAll(pending).ConfigureAwait(false);
        }

        internal static string[] ParseReply(byte[] packet, string knownHost)
        {
            if (packet.Length < 3 || packet[0] != 0x05 || (packet[1] | (packet[2] << 8)) != packet.Length - 3)
                return new string[0];
            var result = new List<string>();
            string response = Encoding.Default.GetString(packet, 3, packet.Length - 3);
            foreach (string record in response.Split(new[] { ";;" }, StringSplitOptions.RemoveEmptyEntries))
            {
                string host = null, instance = null;
                string[] fields = record.Split(';');
                for (int i = 0; i + 1 < fields.Length; i += 2)
                {
                    if (fields[i].Equals("ServerName", StringComparison.OrdinalIgnoreCase)) host = fields[i + 1];
                    if (fields[i].Equals("InstanceName", StringComparison.OrdinalIgnoreCase)) instance = fields[i + 1];
                }
                if (IsName(host) && IsName(instance)) result.Add(InstanceAddress(knownHost ?? host, instance));
            }
            return result.ToArray();
        }
    }
}
