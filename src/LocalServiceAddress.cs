using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;

namespace ServiceTool
{
    internal static class LocalServiceAddress
    {
        internal static IPAddress[] Assigned()
        {
            try
            {
                var addresses = new List<IPAddress>();
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                    try { addresses.AddRange(adapter.GetIPProperties().UnicastAddresses.Select(entry => entry.Address)); }
                    catch (NetworkInformationException) { }
                return addresses.Distinct().ToArray();
            }
            catch (NetworkInformationException) { return new IPAddress[0]; }
        }

        internal static bool IsLocal(Uri uri, IEnumerable<IPAddress> assigned = null)
        {
            if (uri == null || !uri.IsAbsoluteUri || !String.IsNullOrEmpty(uri.UserInfo)) return false;
            if (uri.IsLoopback) return true;
            IPAddress address;
            if (!IPAddress.TryParse(uri.DnsSafeHost, out address)) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return true;
            return (assigned ?? Assigned()).Any(local => Same(address, local));
        }

        private static bool Same(IPAddress address, IPAddress local)
        {
            if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
            // A link-local IPv6 address is meaningful only on its explicit interface.
            if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 &&
                address.IsIPv6LinkLocal && address.ScopeId == 0) return false;
            return address.Equals(local);
        }

        internal static string Text(Uri uri)
        {
            // AbsoluteUri/Host omit the IPv6 zone in .NET Framework.
            return uri.GetComponents(UriComponents.SerializationInfoString, UriFormat.UriEscaped);
        }

        internal static string Base(Uri uri)
        {
            return Text(uri).Split('?', '#')[0];
        }

        internal static string Route(string root, string route)
        {
            return Text(new Uri(new Uri(root.TrimEnd('/') + "/"), route));
        }

        internal static string Tcp(string address, int port)
        {
            address = address.Trim('[', ']');
            if (address == "::") address = "::1";
            if (address == "0.0.0.0") address = "127.0.0.1";
            if (address.IndexOf(':') >= 0) address = "[" + address + "]";
            return Text(new Uri("tcp://" + address + ":" + port + "/"));
        }
    }
}
