using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace ServiceTool
{
    internal sealed class ServiceProbeResult
    {
        internal string Message;
        internal bool Responded, PingMismatch, HttpsWarning;
        internal int Code;
    }

    internal static class ServiceProbe
    {
        internal static ServiceProbeResult Check(string address, CancellationToken token, int timeout = 3000)
        {
            Uri uri;
            if (Uri.TryCreate(address, UriKind.Absolute, out uri) && uri.Scheme == "tcp")
                return CheckTcp(uri, token, timeout);
            if (uri == null || (uri.Scheme != "http" && uri.Scheme != "https") ||
                !LocalServiceAddress.IsLocal(uri))
                throw new ArgumentException("Укажи локальный адрес HTTP/HTTPS без имени пользователя и пароля.");

            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "GET";
            request.AllowAutoRedirect = false;
            request.Proxy = null;
            request.Timeout = request.ReadWriteTimeout = timeout;
            request.UserAgent = "BARS-Service-Probe";
            using (token.Register(() => request.Abort()))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        int code = (int)response.StatusCode;
                        if (code >= 200 && code < 300 && uri.AbsolutePath.EndsWith("/Info/Ping", StringComparison.OrdinalIgnoreCase))
                            return ReadPing(response, code);
                        return HttpResult(code);
                    }
                }
                catch (WebException error)
                {
                    token.ThrowIfCancellationRequested();
                    var response = error.Response as HttpWebResponse;
                    if (response != null)
                    {
                        using (response) return HttpResult((int)response.StatusCode);
                    }
                    if (error.Status == WebExceptionStatus.TrustFailure || error.Status == WebExceptionStatus.SecureChannelFailure)
                        return new ServiceProbeResult { HttpsWarning = true,
                            Message = "Не удалось проверить доверие к HTTPS-соединению. Проверь сертификат." };
                    return new ServiceProbeResult { Message = error.Status == WebExceptionStatus.Timeout
                        ? "Нет ответа за отведённое время. Зависание не подтверждено."
                        : "Не удалось соединиться. Проверь адрес, порт и состояние службы." };
                }
            }
        }

        private static ServiceProbeResult ReadPing(HttpWebResponse response, int code)
        {
            string reply = "";
            if (code == 200)
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                var buffer = new char[65];
                int count = reader.ReadBlock(buffer, 0, buffer.Length);
                if (count < buffer.Length) reply = new string(buffer, 0, count).Trim();
            }
            bool pong = reply == "Pong" || reply == "\"Pong\"";
            return new ServiceProbeResult { Responded = true, Code = code, PingMismatch = !pong,
                Message = pong ? "Служба отвечает на Ping (Pong). Оборудование и операции отдельно не проверены."
                    : "Получен HTTP " + code + ", ожидаемый ответ Pong не подтверждён." };
        }

        internal static ServiceProbeResult CheckTcp(Uri uri, CancellationToken token, int timeout)
        {
            if (!LocalServiceAddress.IsLocal(uri) || uri.Port < 1 ||
                uri.AbsolutePath != "/" || !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("TCP-проверка допускает только локальный адрес и порт.");
            using (var client = new TcpClient(uri.HostNameType == UriHostNameType.IPv6 ?
                AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork))
            using (token.Register(() => client.Close()))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var task = client.ConnectAsync(uri.DnsSafeHost, uri.Port);
                    while (!task.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        if (timeout <= 0) return new ServiceProbeResult { Message = "Нет TCP-ответа за отведённое время. Зависание не подтверждено." };
                        Thread.Sleep(Math.Min(25, timeout));
                        timeout -= 25;
                    }
                    task.GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    return new ServiceProbeResult { Responded = true,
                        Message = "TCP-соединение принято. API и оборудование не проверялись; команды не отправлялись." };
                }
                catch (Exception error)
                {
                    token.ThrowIfCancellationRequested();
                    if (error is SocketException || error is ObjectDisposedException)
                        return new ServiceProbeResult { Message = "TCP-соединение не принято. Проверь состояние службы и её журнал." };
                    throw;
                }
            }
        }

        private static ServiceProbeResult HttpResult(int code)
        {
            string message;
            if (code >= 200 && code < 300) message = "API отвечает. Исправность оборудования и операций этим ответом не подтверждена.";
            else if (code == 401) message = "Служба отвечает. Для проверки требуется вход (HTTP 401).";
            else if (code == 403) message = "Служба отвечает. Доступ к проверке запрещён (HTTP 403).";
            else if (code == 404) message = "Сервер отвечает. Диагностический адрес не найден (HTTP 404).";
            else if (code == 405) message = "HTTP 405. Служба ответила, метод GET для этого адреса не разрешён.";
            else if (code >= 300 && code < 400) message = "Сервер перенаправляет запрос. Уточни диагностический адрес.";
            else message = "Сервер отвечает с ошибкой HTTP " + code + ". Проверь собственный журнал службы.";
            return new ServiceProbeResult { Responded = true, Code = code, Message = message };
        }
    }
}
