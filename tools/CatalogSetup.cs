using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

namespace ServiceTool
{
    internal static class CatalogSetup
    {
        private static string Prompt(string title)
        {
            Console.WriteLine(title + " (ввод скрыт, Esc для отмены)");
            char[] chars = new char[1024];
            int length = 0;
            try
            {
                while (true)
                {
                    var key = Console.ReadKey(true);
                    if (key.Key == ConsoleKey.Escape) throw new OperationCanceledException();
                    if (key.Key == ConsoleKey.Enter) return new string(chars, 0, length);
                    if (key.Key == ConsoleKey.Backspace && length > 0) length--;
                    if (!Char.IsControl(key.KeyChar))
                    {
                        if (length == chars.Length) throw new ArgumentException("Слишком длинный пароль.");
                        chars[length++] = key.KeyChar;
                    }
                }
            }
            finally { Array.Clear(chars, 0, chars.Length); }
        }

        private static RSA SigningKey()
        {
            using (var signer = WorkstationAuthorization.ReadSigner())
            foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            using (var store = new X509Store(StoreName.My, location))
            {
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                foreach (var cert in store.Certificates)
                using (cert)
                    if (cert.Thumbprint == signer.Thumbprint && cert.HasPrivateKey)
                        return cert.GetRSAPrivateKey();
            }
            throw new CryptographicException("На этом ПК отсутствует ключ подписи service.dtk.");
        }

        private static void Configure(string file, bool checkOnly)
        {
            Console.WriteLine(file);
            var original = WorkstationAuthorization.Load(file);
            using (var signer = SigningKey())
            {
                if (signer == null) throw new CryptographicException("Ключ подписи недоступен.");
                if (checkOnly) { Console.WriteLine("Подпись файла и наличие ключа проверены."); return; }
                var master = WorkstationMasterPassword.Read();
                if (master == null || !original.Accepts(master)) master = Prompt("Мастер-пароль объекта");
                if (!original.Accepts(master)) throw new CryptographicException("Мастер-пароль не подходит.");
                string password = Prompt("Пароль официального репозитория Барс для service");
                byte[] updated = original.WithCatalog(master, password, signer);
                Console.WriteLine("Проверяю вход в официальный репозиторий…");
                new BarsReleaseCatalog().LoginWithPassword(password, CancellationToken.None);
                string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                string backup = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "service-" + DateTime.Now.ToString("yyyyMMdd-HHmmssfff") + ".dtk.bak");
                try
                {
                    File.WriteAllBytes(temp, updated);
                    var check = WorkstationAuthorization.Load(temp);
                    if (check.Fingerprint != original.Fingerprint || !check.Accepts(master) || check.CatalogSecret(master) != password)
                        throw new CryptographicException("Ошибка проверки service.dtk.");
                    File.Replace(temp, file, backup);
                    Console.WriteLine("Готово. Предыдущий файл сохранён в " + backup);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        public static int Main(string[] args)
        {
            bool checkOnly = args.Length == 1 && args[0] == "--check";
            try
            {
                Configure(WorkstationAuthorization.FileIn(@"C:\Менеджер автоматизации Барс"), checkOnly);
                return 0;
            }
            catch (OperationCanceledException) { Console.WriteLine("Отменено."); return 1; }
            catch (Exception error) { Console.WriteLine("Ошибка. " + error.Message); return 1; }
            finally { if (!checkOnly) { Console.WriteLine("Нажми Enter для выхода."); Console.ReadLine(); } }
        }
    }
}
