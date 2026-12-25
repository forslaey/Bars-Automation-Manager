using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
namespace ServiceTool
{
    internal static class SystemDeviceSummary
    {
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_List_Size(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_List(string filter, char[] buffer, uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNode(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_DevNode_Registry_Property(uint node, uint property, out uint type,
            byte[] buffer, ref uint length, uint flags);

        internal static string Read()
        {
            const uint present = 0x100;
            char[] ids = null;
            int error = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint length;
                error = CM_Get_Device_ID_List_Size(out length, null, present);
                if (error != 0) break;
                ids = new char[length];
                error = CM_Get_Device_ID_List(null, ids, length, present);
                if (error == 0) break;
            }
            if (error != 0 || ids == null) throw new InvalidOperationException("Windows не вернула список устройств. Код " + error);
            var results = new List<string>();
            int failures = 0;
            foreach (string id in new string(ids).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                uint node, status, problem;
                if (CM_Locate_DevNode(out node, id, 0) != 0 ||
                    CM_Get_DevNode_Status(out status, out problem, node, 0) != 0) { failures++; continue; }
                if ((status & 0x400) == 0) continue;
                string name = Name(node, 13) ?? Name(node, 1) ?? "Устройство без названия";
                results.Add(name + " / код проблемы: " + problem);
            }
            if (results.Count == 0 && failures == 0) results.Add("Windows не сообщила об устройствах с ошибками");
            if (failures != 0) results.Add("Не удалось проверить устройств: " + failures);
            return String.Join(Environment.NewLine, results);
        }

        private static string Name(uint node, uint property)
        {
            uint type, length = 2048;
            var bytes = new byte[length];
            if (CM_Get_DevNode_Registry_Property(node, property, out type, bytes, ref length, 0) != 0 || length < 2)
                return null;
            return Encoding.Unicode.GetString(bytes, 0, (int)length).TrimEnd('\0');
        }
    }
}
