using System;using System.Collections.Generic;using System.ComponentModel;using System.Linq;using System.Net;using System.Runtime.InteropServices;using System.IO;
namespace ServiceTool{
internal sealed class ServiceListener{internal uint Pid;internal string Address;internal int Port;internal bool Udp;internal string Display {get{return Address+":"+Port;}}}
internal sealed class ServiceEndpointInfo{internal string Summary;internal string ConfiguredCheck;internal string RestartExecutable;internal bool NoOwnedPort, RegisteredRunning, QueueCheckFailed;internal List<string> HttpAddresses=new List<string>();internal uint Pid, RegisteredPid;internal List<ServiceListener> Listeners=new List<ServiceListener>();internal List<string> Checks=new List<string>();}
internal sealed class ServiceEndpointBatch
{
    private readonly Lazy<ILookup<uint, ServiceListener>> sockets =
        new Lazy<ILookup<uint, ServiceListener>>(() => ServiceEndpoints.Listeners(null).ToLookup(listener => listener.Pid));
    private readonly Lazy<string> queues = new Lazy<string>(ServiceHttpSys.ReadSnapshot);
    internal List<ServiceListener> Listeners(uint pid) { return sockets.Value[pid].ToList(); }
    internal List<string> HttpQueues(uint pid) { return ServiceHttpSys.Parse(queues.Value, checked((int)pid)); }
}
internal static class ServiceEndpoints{
[DllImport("iphlpapi.dll",SetLastError=true)]static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool order,int family,int kind,uint reserved);
[DllImport("iphlpapi.dll", SetLastError = true)]
private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int kind, uint reserved);

internal static List<ServiceListener> Listeners(uint? pid, bool udp = false)
{
    const int ipv4 = 2, ipv6 = 23;
    const uint insufficientBuffer = 122;
    var result = new List<ServiceListener>();
    TableReader read = udp ? (TableReader)GetExtendedUdpTable : GetExtendedTcpTable;
    int kind = udp ? 1 : 3; // UDP_TABLE_OWNER_PID / TCP_TABLE_OWNER_PID_LISTENER
    foreach (int family in new[] { ipv4, ipv6 })
    {
        bool v6 = family == ipv6;
        int stride = udp ? (v6 ? 28 : 12) : (v6 ? 56 : 24);
        int addressOffset = v6 || udp ? 0 : 4;
        int portOffset = v6 ? 20 : (udp ? 4 : 8);
        int size = 0;
        uint error = read(IntPtr.Zero, ref size, false, family, kind, 0);
        if (error == 50 || error == 232) continue;
        if (error != insufficientBuffer && error != 0) throw new Win32Exception((int)error);
        IntPtr memory = IntPtr.Zero;
        try
        {
            for (int retry = 0; retry < 4; retry++)
            {
                if (memory != IntPtr.Zero) Marshal.FreeHGlobal(memory);
                memory = Marshal.AllocHGlobal(Math.Max(4, size));
                error = read(memory, ref size, false, family, kind, 0);
                if (error != insufficientBuffer) break;
            }
            if (error == 232) continue;
            if (error != 0) throw new Win32Exception((int)error);
            int count = Marshal.ReadInt32(memory);
            if (count < 0 || count > (size - 4) / stride) throw new IOException("Некорректный размер таблицы портов Windows.");
            for (int n = 0; n < count; n++)
            {
                int row = 4 + n * stride;
                uint owner = unchecked((uint)Marshal.ReadInt32(memory, row + stride - 4));
                if (pid.HasValue && pid.Value != owner) continue;
                int port = Marshal.ReadByte(memory, row + portOffset) * 256 + Marshal.ReadByte(memory, row + portOffset + 1);
                byte[] address = new byte[v6 ? 16 : 4];
                Marshal.Copy(IntPtr.Add(memory, row + addressOffset), address, 0, address.Length);
                // GetExtendedTcpTable/GetExtendedUdpTable expose the interface index
                // in the same form used by the Windows socket and .NET endpoint APIs.
                var ip = v6 ? new IPAddress(address, unchecked((uint)Marshal.ReadInt32(memory, row + 16))) : new IPAddress(address);
                result.Add(new ServiceListener { Pid = owner, Address = v6 ? "[" + ip + "]" : ip.ToString(), Port = port, Udp = udp });
            }
        }
        finally { if (memory != IntPtr.Zero) Marshal.FreeHGlobal(memory); }
    }
    return result;
}

private delegate uint TableReader(IntPtr table, ref int size, bool order, int family, int kind, uint reserved);
internal static string TcpAddress(ServiceListener listener){return LocalServiceAddress.Tcp(listener.Address,listener.Port);}
internal static ServiceEndpointInfo Inspect(string name)
{
    var snapshot = ServiceCatalog.ReadSnapshot();
    if (!snapshot.Complete) throw new IOException("Не удалось надёжно прочитать список служб. Повтори проверку.");
    var service = snapshot.Entries.FirstOrDefault(s => String.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
    if (service == null) return new ServiceEndpointInfo { Summary = "Служба больше не зарегистрирована." };
    if (service.ProcessId == 0) return new ServiceEndpointInfo { Summary = "У службы нет запущенного процесса Windows." };
    return InspectRegistered(service, snapshot);
}
internal static ServiceEndpointInfo InspectExecutable(string executable)
{
    string path = Path.GetFullPath(executable);
    if (ServiceDiagnosticRoutes.IsExcluded(path)) return Excluded();
    var snapshot = ServiceCatalog.ReadSnapshot();
    if (!snapshot.Complete) throw new IOException("Не удалось надёжно прочитать список служб. Повтори проверку.");
    var registered = ServiceCatalog.FindMatches(snapshot.Entries, path).Where(service => service.ProcessId != 0).ToList();
    if (registered.Count == 1) return InspectRegistered(registered[0], snapshot);
    if (registered.Count > 1)
        return new ServiceEndpointInfo { Summary = "Этот EXE используется несколькими работающими службами Windows. Выбери нужную службу в таблице." };
    return InspectCore(path, 0, 0);
}
internal static ServiceEndpointInfo InspectProcess(string executable, uint pid, long started, ServiceEndpointBatch batch = null)
{
    try
    {
        using (var process = System.Diagnostics.Process.GetProcessById(checked((int)pid)))
        {
            IntPtr handle = process.Handle;
            if (handle != IntPtr.Zero && process.StartTime.ToUniversalTime().Ticks == started &&
                String.Equals(Path.GetFullPath(process.MainModule.FileName), executable, StringComparison.OrdinalIgnoreCase))
                return InspectCore(executable, pid, 0, batch);
        }
    }
    catch (ArgumentException) { }
    catch (InvalidOperationException) { }
    catch (Win32Exception) { }
    return new ServiceEndpointInfo { Summary = "Выбранный процесс завершился или изменился." };
}
private static ServiceEndpointInfo InspectRegistered(ServiceEntry service, ServiceSnapshot snapshot)
{
    return InspectRegistered(service, snapshot.Entries.Count(entry => entry.ProcessId == service.ProcessId));
}
internal static ServiceEndpointInfo InspectRegistered(ServiceEntry service, int shared, ServiceEndpointBatch batch = null)
{
    string wrapper;
    var result = shared == 1 && service.ProcessId != 0 &&
        ExecutablePaths.TryGetExecutable(service.BinaryPath, out wrapper) && NssmServiceProcess.IsWrapper(wrapper)
        ? InspectNssm(service, batch)
        : InspectCore(service.BinaryPath, service.ProcessId, shared, batch);
    result.RegisteredPid = service.ProcessId;
    string executable;
    result.RegisteredRunning = result.Pid != 0 && shared == 1 && service.State == "Running";
    if (result.RegisteredRunning && service.CanStop && service.StartupKnown && service.StartMode != "Disabled" &&
        ExecutablePaths.TryGetExecutable(service.BinaryPath, out executable))
        result.RestartExecutable = executable;
    return result;
}
private static ServiceEndpointInfo InspectNssm(ServiceEntry service, ServiceEndpointBatch batch)
{
    var waiting = new ServiceEndpointInfo { Pid = service.ProcessId,
        Summary = "Служба запущена через NSSM, PID " + service.ProcessId + "." };
    string application = NssmServiceProcess.ReadApplication(service.Name);
    if (application == null)
    {
        waiting.Summary += " Путь Application в параметрах NSSM не определён. Запрос не отправлен.";
        return waiting;
    }
    if (ServiceDiagnosticRoutes.IsExcluded(application)) return Excluded();
    var children = NssmServiceProcess.FindChildren(service.ProcessId, application);
    if (children.Count != 1)
    {
        waiting.Summary += children.Count == 0
            ? " Рабочий процесс " + Path.GetFileName(application) + " не найден среди дочерних процессов NSSM. Запрос не отправлен."
            : " NSSM запустил несколько процессов с этим путём. Запрос не отправлен.";
        return waiting;
    }
    var result = InspectCore("\"" + application + "\"", children[0], 0, batch);
    result.Summary = waiting.Summary + " Рабочий " + result.Summary;
    return result;
}

private static ServiceEndpointInfo Excluded()
{
    return new ServiceEndpointInfo { Summary = "Диагностика SyncExternal отключена." };
}
private static ServiceEndpointInfo InspectCore(string binaryPath, uint processId, int shared, ServiceEndpointBatch batch = null)
{
    var result = new ServiceEndpointInfo { Pid = processId };
    string executable;
    if (!ExecutablePaths.TryGetExecutable(binaryPath, out executable)) executable = null;
    if (ServiceDiagnosticRoutes.IsExcluded(executable)) return Excluded();
    if (result.Pid == 0 && executable != null)
    {
        var matches = new List<uint>();
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        using (process)
        {
            try
            {
                if (String.Equals(Path.GetFullPath(process.MainModule.FileName), executable, StringComparison.OrdinalIgnoreCase))
                    matches.Add((uint)process.Id);
            }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
        }
        if (matches.Count == 1) result.Pid = matches[0];
        else if (matches.Count > 1)
        {
            result.Summary = "Найдено несколько процессов с тем же EXE. Принадлежность адреса неоднозначна.";
            return result;
        }
    }
    if (result.Pid == 0)
    {
        result.Summary = "Запущенный процесс не найден.";
        return result;
    }
    if (processId != 0 && shared > 1)
    {
        result.Summary = "Процесс общий для нескольких служб. Принадлежность адреса неоднозначна.";
        return result;
    }

    result.Listeners = batch == null ? Listeners(result.Pid) : batch.Listeners(result.Pid);
    result.Summary = "Процесс PID " + result.Pid + ".";
    string route = ServiceDiagnosticRoutes.Find(executable);
    var configured = route == null ? new List<string>() : ServiceHostingConfig.Read(executable);
    bool needsQueues = result.Listeners.Count == 0 || route != null &&
        !configured.Any(address => result.Listeners.Any(listener => MatchesListener(listener, new Uri(address))));
    var httpSys = new List<string>();
    if (needsQueues)
    {
        try { httpSys = batch == null ? ServiceHttpSys.Read(checked((int)result.Pid)) : batch.HttpQueues(result.Pid); }
        catch (IOException error) { result.Summary += " " + error.Message; result.QueueCheckFailed = true; }
    }
    SelectChecks(result, route, configured, httpSys);
    return result;
}

internal static void SelectChecks(ServiceEndpointInfo result, string route, List<string> configured, List<string> httpSys)
{
    result.Checks.Clear();
    result.HttpAddresses.Clear();
    result.NoOwnedPort = false;
    var assigned = LocalServiceAddress.Assigned();
    configured = configured.Where(url => LocalServiceAddress.IsLocal(new Uri(url), assigned)).ToList();
    result.ConfiguredCheck = route == null || configured.Count == 0 ? null
        : LocalServiceAddress.Route(configured[0], route);
    var ports = new HashSet<int>(configured.Select(url => new Uri(url).Port));
    var queues = httpSys.Select(url => new Uri(url))
        .Where(uri => LocalServiceAddress.IsLocal(uri, assigned))
        .Where(uri => ports.Count == 0 || ports.Contains(uri.Port))
        .OrderBy(uri => uri.AbsolutePath.Length).ToList();
    var direct = configured.Select(url => new Uri(url))
        .Where(uri => result.Listeners.Any(listener => MatchesListener(listener, uri)));
    if (route != null)
    {
        result.HttpAddresses = queues.Concat(direct)
            .Select(address => LocalServiceAddress.Base(address).TrimEnd('/') + "/")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string address in result.HttpAddresses)
            result.Checks.Add(LocalServiceAddress.Route(address, route));
        if (result.Checks.Count != 0)
        {
            result.Summary += " Штатная проверка отклика: GET «/" + route + "». Порт подтверждён процессом или HTTP.sys.";
            return;
        }
    }

    // Only TCP is used when the HTTP operation for this executable is unknown.
    // URLs owned by an HTTP.sys queue still attest to the underlying TCP port.
    foreach (var uri in queues)
    {
        string fallback = LocalServiceAddress.Tcp(uri.DnsSafeHost, uri.Port);
        if (!result.Checks.Contains(fallback)) result.Checks.Add(fallback);
    }
    foreach (var listener in result.Listeners)
    {
        if (ports.Count != 0 && !ports.Contains(listener.Port)) continue;
        string fallback = TcpAddress(listener);
        Uri uri;
        if (Uri.TryCreate(fallback, UriKind.Absolute, out uri) && LocalServiceAddress.IsLocal(uri, assigned) && !result.Checks.Contains(fallback))
            result.Checks.Add(fallback);
    }
    if (result.Checks.Count != 0)
    {
        result.Summary += route == null ? " Штатный HTTP-запрос не подтверждён. Доступна проверка TCP без отправки команд."
            : " HTTP-привязка для штатного запроса не подтверждена. Доступна проверка TCP без отправки команд.";
    }
    else
    {
        result.NoOwnedPort = !result.QueueCheckFailed &&
            !result.Listeners.Any(listener => ports.Count == 0 || ports.Contains(listener.Port));
        if (result.Listeners.Count != 0)
            result.Summary += " TCP-порты рабочего процесса: " +
                String.Join(", ", result.Listeners.Select(listener => listener.Display).Distinct()) + ".";
        if (result.QueueCheckFailed) return;
        result.Summary += ports.Count == 0 ? " Локальный порт процесса не обнаружен."
            : " Порты из конфигурации (" + String.Join(", ", ports) +
                ") не открыты выбранным процессом или его очередью HTTP.sys.";
    }
}

private static bool MatchesListener(ServiceListener listener, Uri binding)
{
    IPAddress actual, expected;
    if (listener.Port != binding.Port || !IPAddress.TryParse(listener.Address.Trim('[', ']'), out actual)) return false;
    bool wildcard = IPAddress.Any.Equals(actual) || IPAddress.IPv6Any.Equals(actual);
    if (!IPAddress.TryParse(binding.DnsSafeHost, out expected))
        return wildcard || IPAddress.IsLoopback(actual);
    return actual.Equals(expected) || wildcard && actual.AddressFamily == expected.AddressFamily;
}

internal static bool StillOwns(string name, string address)
{
    var info = Path.IsPathRooted(name) ? InspectExecutable(name) : Inspect(name);
    return info.Checks.Contains(address);
}
}}
