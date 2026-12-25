using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
namespace ServiceTool
{
    internal static class InternetSpeedCheck
    {
        internal static string Run(CancellationToken token, Action<string> report)
        { return Run(token, report, Transfer); }

        internal struct Measurement
        {
            internal long Bytes;
            internal double Milliseconds;
        }

        internal static string Run(CancellationToken token, Action<string> report, Func<bool, int, CancellationToken, Measurement> transfer)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            double latency = 0;
            for (int i = 0; i < 3; i++)
            {
                report("Измеряем задержку…");
                latency += transfer(false, 0, token).Milliseconds;
            }
            report("Измеряем скачивание…");
            const int down = 10000000;
            var download = transfer(false, down, token);
            if (download.Bytes <= 0) throw new IOException("Сервис не передал данные для измерения.");
            report("Измеряем отдачу…");
            // Scale upload traffic to the observed connection; retain the 14 MB
            // maximum payload budget instead of forcing 4 MB on a slow link.
            int up = (int)Math.Max(8192, Math.Min(4000000, download.Bytes / Math.Max(1, download.Milliseconds) * 1500));
            var upload = transfer(true, up, token);
            if (upload.Bytes != up) throw new IOException("Сервис не подтвердил отправку тестовых данных.");
            return "Скачивание: " + (download.Bytes * 8 / Math.Max(1, download.Milliseconds) / 1000).ToString("0.0") + " Мбит/с" +
                Environment.NewLine + "Отдача: " + (upload.Bytes * 8 / Math.Max(1, upload.Milliseconds) / 1000).ToString("0.0") + " Мбит/с" +
                Environment.NewLine + "Задержка HTTPS: " + (latency / 3).ToString("0") + " мс";
        }

        private static Measurement Transfer(bool upload, int bytes, CancellationToken token)
        {
            var request = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/" +
                (upload ? "__up" : "__down") + "?bytes=" + bytes + "&nonce=" + Guid.NewGuid().ToString("N"));
            request.Method = upload ? "POST" : "GET";
            request.Timeout = request.ReadWriteTimeout = 15000;
            request.AllowAutoRedirect = false;
            request.AutomaticDecompression = DecompressionMethods.None;
            request.UserAgent = "Bars-Automation-Manager";
            var clock = Stopwatch.StartNew();
            long transferred = 0;
            double elapsed = 0;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(20000);
                using (deadline.Token.Register(request.Abort))
                {
                    try
                    {
                        if (upload)
                        {
                            request.ContentType = "application/octet-stream";
                            request.ContentLength = bytes;
                            request.AllowWriteStreamBuffering = false;
                            var payload = new byte[65536];
                            new Random().NextBytes(payload);
                            using (var stream = request.GetRequestStream())
                            {
                                clock.Restart();
                                for (int sent = 0; sent < bytes;)
                                {
                                    deadline.Token.ThrowIfCancellationRequested();
                                    int count = Math.Min(payload.Length, bytes - sent);
                                    stream.Write(payload, 0, count);
                                    sent += count;
                                }
                            }
                        }
                        using (var response = (HttpWebResponse)request.GetResponse())
                        using (var stream = response.GetResponseStream())
                        {
                            if (response.StatusCode != HttpStatusCode.OK) throw new IOException("Сервис не подтвердил измерение.");
                            if (!upload && bytes > 0) clock.Restart();
                            long received = 0;
                            var buffer = new byte[65536];
                            int count;
                            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                            {
                                deadline.Token.ThrowIfCancellationRequested();
                                received += count;
                                if (!upload && bytes > 0 && clock.ElapsedMilliseconds >= 10000) break;
                            }
                            if (!upload && received != bytes && clock.ElapsedMilliseconds < 10000)
                                throw new IOException("Тестовые данные получены не полностью.");
                            transferred = upload ? bytes : received;
                            elapsed = clock.Elapsed.TotalMilliseconds;
                        }
                    }
                    catch (WebException)
                    {
                        token.ThrowIfCancellationRequested();
                        if (deadline.IsCancellationRequested) throw new TimeoutException("Сервис измерения не ответил вовремя.");
                        throw;
                    }
                }
            }
            return new Measurement { Bytes = transferred, Milliseconds = Math.Max(1, elapsed) };
        }
    }
}
