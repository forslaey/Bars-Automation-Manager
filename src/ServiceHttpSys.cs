using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ServiceTool
{
    internal static class ServiceHttpSys
    {
        private const string QueueHeading = @"(?im)^([ \t]*)(?:Request queue name|Имя очереди запросов)[ \t]*:";

        internal static List<string> Parse(string text, int pid)
        {
            var urls = new List<string>();
            var headings = Regex.Matches(text, QueueHeading).Cast<Match>().ToList();
            if (headings.Count == 0) return urls;
            int indentation = headings.Min(heading => heading.Groups[1].Length);
            var queues = headings.Where(heading => heading.Groups[1].Length == indentation).ToList();
            for (int i = 0; i < queues.Count; i++)
            {
                int start = queues[i].Index;
                int end = i + 1 < queues.Count ? queues[i + 1].Index : text.Length;
                string block = text.Substring(start, end - start);
                var processes = Regex.Match(block, @"(?im)^[ \t]*(?:Processes|Процессы)[ \t]*:[ \t]*\r?\n" +
                    @"(?<ids>(?:[ \t]*(?:ID|ИД|Идентификатор)[ \t]*:[^\r\n]*\r?\n?)+)");
                if (!processes.Success) continue;
                var owners = Regex.Matches(processes.Groups["ids"].Value,
                    @"(?im)^[ \t]*(?:ID|ИД|Идентификатор)[ \t]*:[ \t]*(\d+)[ \t]*,")
                    .Cast<Match>().Select(match => match.Groups[1].Value).Distinct().ToList();
                if (owners.Count != 1 || owners[0] != pid.ToString(CultureInfo.InvariantCulture)) continue;
                foreach (Match match in Regex.Matches(block, @"(?im)^[ \t]*(https?://[^\s]+)[ \t]*\r?$"))
                {
                    string raw = Regex.Replace(match.Groups[1].Value, @"(?i)^(https?://)[*+]", "$1localhost");
                    Uri uri;
                    if (Uri.TryCreate(raw, UriKind.Absolute, out uri) && uri.IsLoopback && String.IsNullOrEmpty(uri.UserInfo))
                        urls.Add(uri.AbsoluteUri);
                }
            }
            return urls.Distinct().ToList();
        }

        internal static List<string> Read(int pid) { return Parse(ReadSnapshot(), pid); }

        internal static string ReadSnapshot()
        {
            using (var process = Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "netsh.exe"), "http show servicestate view=requestq verbose=yes")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            }))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(5000))
                {
                    process.Kill();
                    return String.Empty;
                }
                if (process.ExitCode != 0) return String.Empty;
                return stdout.GetAwaiter().GetResult();
            }
        }
    }
}
