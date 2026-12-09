using System;
using System.Collections.Generic;
using System.IO;

namespace ServiceTool
{
    internal static class ServiceDiagnosticRoutes
    {
        private static readonly Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Bars.Mobile.CashDesk.Service", "Info/Ping" },
            { "Bars.PaymentProcessing.Service", "Info/Ping" },
            { "Bars.Access.Service", "Info/Ping" },
            { "Bars.AccessControllers.Agent.Service", "Info/Ping" },
            { "Bars.Trainers.Service", "Info/Ping" },
            { "DK.Banking.Agent", "Info/Ping" },
            { "Bars.MobileService", "info/version" },
            { "Bars.Loyalty.Service", "health" },
            { "Bars.Integrations.PMS.Service", "health/live" },
            { "Bars.NodeSynchronization.Service", "api/Info/AppVersion" },
            { "DKLinkMark", "api/v1/version" }
        };

        internal static bool IsExcluded(string executable)
        {
            return String.Equals(Path.GetFileNameWithoutExtension(executable),
                "Bars.SyncExternal.WebApiSelfHost", StringComparison.OrdinalIgnoreCase);
        }

        internal static string Find(string executable)
        {
            string path;
            return executable != null && Paths.TryGetValue(Path.GetFileNameWithoutExtension(executable), out path) ? path : null;
        }
    }
}
