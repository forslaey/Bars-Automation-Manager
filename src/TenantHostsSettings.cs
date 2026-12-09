using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceTool
{
    internal static class TenantHostsSettings
    {
        internal const string Action = "tenant-hosts-apply";
        internal const string AddressUnconfirmed = "Windows не подтвердила новый IP-адрес.";
        private const int DnsFlushFailed = 1;
        private static readonly Regex Names = new Regex(@"\S+");
        private static readonly Regex Lines = new Regex(@"([^\r\n]*)(\r\n|\n|\r|$)");

        internal static bool TryNormalizeName(string input, out string name)
        {
            name = (input ?? "").Trim();
            if (name.EndsWith(".", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 1);
            return name.Length <= 253 && Uri.CheckHostName(name) == UriHostNameType.Dns &&
                name.Split('.').All(label => label.Length > 0 && label.Length <= 63 &&
                    label[0] != '-' && label[label.Length - 1] != '-' &&
                    label.All(ch => ch >= 'A' && ch <= 'Z' || ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9' || ch == '-'));
        }

        internal static async Task<string[]> QueryServer(IPAddress address, CancellationToken token, int browserPort = 1434)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(BarsSqlDiscovery.SearchMilliseconds);
                await BarsSqlDiscovery.Probe(new IPEndPoint(address, browserPort), null, null,
                    value => names.Add(value.Split('\\')[0].TrimEnd('.')), deadline.Token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            return names.ToArray();
        }

        internal static LibraryInstallResult Run(string data, string path, Action<string> progress)
        {
            string[] fields = (data ?? "").Split('\t');
            IPAddress address;
            string name;
            if (path != "" || fields.Length != 2 || !IPAddress.TryParse(fields[0], out address) ||
                address.AddressFamily != AddressFamily.InterNetwork || address.ToString() != fields[0] ||
                !TryNormalizeName(fields[1], out name))
                throw new InvalidDataException("Проверь IP-адрес и имя сервера.");

            using (var gate = new Mutex(false, @"Global\BARS.TenantHosts"))
            {
                bool acquired;
                try { acquired = gate.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new InvalidOperationException("Другая запись hosts ещё сохраняется.");
                try
                {
                    string hosts = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
                    return Apply(hosts, address, name, FlushDns, Resolves, progress);
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        internal static LibraryInstallResult Apply(string hosts, IPAddress address, string name, Func<bool> flush,
            Func<string, IPAddress, bool> resolves, Action<string> progress)
        {
            Report(progress, "Сохраняем сетевую запись…");
            string backup = Save(hosts, address, name);
            Report(progress, "Сбрасываем кэш DNS…");
            bool flushed = flush();
            bool verified = flushed && resolves(name, address);
            var message = "Сетевая запись " + address + " " + name + " внесена.\r\nСброс кэша DNS " +
                (flushed ? "осуществлён." : "не осуществлён.");
            if (flushed && !verified) message += "\r\n" + AddressUnconfirmed;
            return new LibraryInstallResult { ExitCode = flushed && verified ? 0 : DnsFlushFailed,
                State = LibraryState.Installed, Message = message, LogPath = backup ?? "" };
        }

        private static string Save(string hosts, IPAddress address, string name)
        {
            LibraryCancellation.Check();
            bool exists = File.Exists(hosts);
            if (exists && (File.GetAttributes(hosts) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Файл hosts является ссылкой.");
            byte[] original = exists ? File.ReadAllBytes(hosts) : new byte[0];
            byte[] updated = WithEntry(original, address, name);
            if (original.SequenceEqual(updated)) return null;

            string temp = hosts + ".bars-" + Guid.NewGuid().ToString("N") + ".tmp";
            string backup = exists ? hosts + ".bars-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" +
                Guid.NewGuid().ToString("N").Substring(0, 8) + ".bak" : null;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(updated, 0, updated.Length);
                    file.Flush(true);
                }
                LibraryCancellation.Check();
                if (exists)
                {
                    if ((File.GetAttributes(hosts) & FileAttributes.ReparsePoint) != 0 ||
                        !original.SequenceEqual(File.ReadAllBytes(hosts)))
                        throw new IOException("Файл hosts изменился во время сохранения. Повтори действие.");
                    File.Replace(temp, hosts, backup);
                }
                else File.Move(temp, hosts);
            }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException error) { Trace.TraceWarning(error.Message); }
                catch (UnauthorizedAccessException error) { Trace.TraceWarning(error.Message); }
            }
            if (!updated.SequenceEqual(File.ReadAllBytes(hosts)))
                throw new IOException("Содержимое hosts изменилось после записи. Проверь файл и его резервную копию.");
            return backup;
        }

        internal static byte[] WithEntry(byte[] original, IPAddress address, string name)
        {
            Encoding encoding = Encoding.GetEncoding(28591);
            byte[] prefix = new byte[0];
            foreach (var candidate in new[] { Encoding.UTF8, Encoding.UTF32, new UTF32Encoding(true, true),
                Encoding.Unicode, Encoding.BigEndianUnicode })
            {
                var preamble = candidate.GetPreamble();
                if (!original.Take(preamble.Length).SequenceEqual(preamble)) continue;
                encoding = candidate;
                prefix = preamble;
                break;
            }
            string text = encoding.GetString(original, prefix.Length, original.Length - prefix.Length);
            if (text.IndexOf('\0') >= 0) throw new InvalidDataException("Не удалось прочитать формат файла hosts.");
            var newline = Regex.Match(text, @"\r\n|\n|\r");
            var output = new StringBuilder().Append(address).Append(' ').Append(name)
                .Append(newline.Success ? newline.Value : Environment.NewLine);
            foreach (Match line in Lines.Matches(text))
            {
                if (line.Length == 0) continue;
                string content = WithoutAlias(line.Groups[1].Value, name);
                if (content != null) output.Append(content).Append(line.Groups[2].Value);
            }
            return prefix.Concat(encoding.GetBytes(output.ToString())).ToArray();
        }

        private static string WithoutAlias(string line, string host)
        {
            int comment = line.IndexOf('#');
            var aliases = Names.Matches(comment < 0 ? line : line.Substring(0, comment)).Cast<Match>().ToArray();
            IPAddress ignored;
            if (aliases.Length < 2 || !IPAddress.TryParse(aliases[0].Value, out ignored)) return line;
            var remove = aliases.Skip(1).Where(alias => String.Equals(alias.Value.TrimEnd('.'), host, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (remove.Length == 0) return line;
            if (remove.Length == aliases.Length - 1)
                return comment < 0 ? null : line.Substring(0, aliases[0].Index) + line.Substring(comment);
            foreach (var alias in remove.Reverse())
            {
                int start = alias.Index;
                while (start > 0 && Char.IsWhiteSpace(line[start - 1])) start--;
                line = line.Remove(start, alias.Index + alias.Length - start);
            }
            return line;
        }

        private static bool FlushDns()
        {
            try
            {
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns")
                { UseShellExecute = false, CreateNoWindow = true };
                using (var process = Process.Start(start))
                {
                    if (process == null) return false;
                    if (process.WaitForExit(8000)) return process.ExitCode == 0;
                    if (!process.HasExited) process.Kill();
                    return false;
                }
            }
            catch (Win32Exception error) { Trace.TraceWarning(error.Message); return false; }
            catch (InvalidOperationException error) { Trace.TraceWarning(error.Message); return false; }
        }

        private static bool Resolves(string host, IPAddress expected)
        {
            try
            {
                var lookup = Dns.GetHostAddressesAsync(host);
                if (Task.WhenAny(lookup, Task.Delay(3500)).GetAwaiter().GetResult() != lookup)
                {
                    lookup.ContinueWith(task => Trace.TraceWarning(task.Exception.GetBaseException().Message),
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    return false;
                }
                return lookup.GetAwaiter().GetResult().Where(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                    .Distinct().SequenceEqual(new[] { expected });
            }
            catch (SocketException error) { Trace.TraceWarning(error.Message); return false; }
            catch (ArgumentException error) { Trace.TraceWarning(error.Message); return false; }
        }

        private static void Report(Action<string> progress, string text) { if (progress != null) progress(text); }
    }
}
