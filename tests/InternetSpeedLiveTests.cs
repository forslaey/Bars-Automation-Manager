using System;
using System.Threading;
namespace ServiceTool
{
    internal static class InternetSpeedLiveTests
    {
        [STAThread] private static int Main()
        {
            if (Environment.GetEnvironmentVariable("BARS_SPEED_LIVE") != "1") { Console.WriteLine("SKIP live network test not requested"); return 0; }
            try
            {
                using (var stop = new CancellationTokenSource(90000))
                {
                    string result = InternetSpeedCheck.Run(stop.Token, text => Console.WriteLine(text));
                    if (!result.Contains("Скачивание:") || !result.Contains("Отдача:") || !result.Contains("Задержка HTTPS:")) throw new Exception("Incomplete result");
                    Console.WriteLine(result); Console.WriteLine("PASS real Cloudflare test; random payload only, maximum 14 MB");
                }
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
