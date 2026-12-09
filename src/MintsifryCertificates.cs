using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ServiceTool
{
    internal static class MintsifryCertificates
    {
        private const int SystemRegistryProvider = 13;
        private const uint LocalMachine = 0x00020000, OpenExisting = 0x00004000, ReadOnly = 0x00008000;

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CertOpenStore(IntPtr provider, uint encoding, IntPtr cryptProvider, uint flags, string name);
        [DllImport("crypt32.dll", ExactSpelling = true)]
        private static extern bool CertCloseStore(IntPtr store, uint flags);
        private sealed class Entry
        {
            internal readonly string File, Hash, Name;
            internal readonly StoreName Store;
            internal Entry(string file, string hash, string name, StoreName store)
            { File = file; Hash = hash; Name = name; Store = store; }

            internal X509Certificate2 Read()
            {
                using (var stream = typeof(MintsifryCertificates).Assembly.GetManifestResourceStream("BARS.Mintsifry." + File))
                using (var data = new MemoryStream())
                using (var sha = SHA256.Create())
                {
                    if (stream == null) throw new InvalidDataException("В сборке отсутствует " + File);
                    stream.CopyTo(data);
                    byte[] content = data.ToArray();
                    if (BitConverter.ToString(sha.ComputeHash(content)).Replace("-", "") != Hash)
                        throw new InvalidDataException("Не совпадает SHA-256: " + File);
                    return new X509Certificate2(content);
                }
            }
        }

        private static readonly Entry[] Catalog =
        {
            new Entry("russian_trusted_root_ca.cer", "936A43FEA6E8E525BCC0F81ACD9C3D21B4FC4B9B68ACEA7906D698005AFC6504", "Корневой RSA", StoreName.Root),
            new Entry("russian_trusted_root_ca_gost_2025.cer", "5B51DB721B7C34958ED7432AE917A91297DD37508B2CAE4F858FFBAC6BC525EF", "Корневой ГОСТ", StoreName.Root),
            new Entry("russian_trusted_sub_ca_2024.cer", "6F9D829C8E6712444FCE3624658D8788672849C5D5B7B53FD9CF7E83EAC4193E", "Выпускающий RSA 2024", StoreName.CertificateAuthority),
            new Entry("russian_trusted_sub_ca_gost_2025.cer", "B809281BF07B865BCDD7F5746BF1EBB7CCEE093D5C63B016DD91EE3B22CDA8D1", "Выпускающий ГОСТ 2025", StoreName.CertificateAuthority)
        };
        internal static int Count { get { return Catalog.Length; } }

        internal static LibraryInstallResult Run(string operation, Action<string> progress)
        {
            bool apply = operation == "apply";
            bool remove = operation == "remove";
            if (!apply && !remove && operation != "query") throw new InvalidDataException("Неизвестная операция с сертификатами.");
            var certificates = new List<X509Certificate2>();
            var lines = new List<string>();
            int present = 0, added = 0, removed = 0, removable = 0;
            bool failed = false;
            try
            {
                foreach (var entry in Catalog) certificates.Add(entry.Read());
                for (int offset = 0; offset < Catalog.Length; offset++)
                {
                    LibraryCancellation.Check();
                    int i = remove ? Catalog.Length - 1 - offset : offset;
                    var entry = Catalog[i];
                    var certificate = certificates[i];
                    var now = DateTime.Now;
                    string state;
                    bool local = false;
                    try
                    {
                        using (var store = OpenPhysicalStore(entry.Store, false))
                            local = store != null && FindExact(store, certificate, null);
                        bool installed = Contains(entry.Store, certificate);
                        state = installed ? "уже установлен" : "отсутствует";
                        if (remove && local)
                        {
                            if (progress != null) progress("Удаляем сертификат Минцифры: " + entry.Name);
                            using (var store = OpenPhysicalStore(entry.Store, true))
                                if (store != null && FindExact(store, certificate, store.Remove)) removed++;
                            using (var store = OpenPhysicalStore(entry.Store, false))
                                local = store != null && FindExact(store, certificate, null);
                            if (local) throw new InvalidOperationException("Windows не подтвердила удаление локальной копии.");
                            installed = Contains(entry.Store, certificate);
                            state = "локальная копия удалена";
                        }
                        if (remove && installed)
                            state += ". Сертификат остаётся доступен из другого системного хранилища";
                        if (!remove && (certificate.NotBefore > now || certificate.NotAfter < now))
                            throw new InvalidOperationException("Сертификат вне срока действия. Проверь дату и время Windows.");
                        if (!installed && apply)
                        {
                            if (progress != null) progress("Устанавливаем сертификат Минцифры: " + entry.Name);
                            using (var store = new X509Store(entry.Store, StoreLocation.LocalMachine))
                            {
                                store.Open(OpenFlags.OpenExistingOnly | OpenFlags.ReadWrite);
                                store.Add(certificate);
                            }
                            if (!Contains(entry.Store, certificate))
                                throw new InvalidOperationException("Windows не подтвердила установку.");
                            installed = true;
                            using (var store = OpenPhysicalStore(entry.Store, false))
                                local = store != null && FindExact(store, certificate, null);
                            added++;
                            state = "установлен";
                        }
                        if (installed) present++;
                    }
                    catch (Exception error)
                    {
                        if (!(error is CryptographicException || error is UnauthorizedAccessException ||
                            error is System.Security.SecurityException || error is InvalidOperationException)) throw;
                        failed = true;
                        state = "ошибка: " + error.Message.Replace('\r', ' ').Replace('\n', ' ');
                    }
                    if (local) removable++;
                    lines.Add("certificates.Detail" + i + "=" + entry.Name + ": " + OperationMessage.FinishSentence(state) +
                        " Действует до " + certificate.NotAfter.ToString("dd.MM.yyyy") + ".");
                }
            }
            finally { foreach (var certificate in certificates) certificate.Dispose(); }
            lines.Add("certificates.Present=" + present);
            lines.Add("certificates.Added=" + added);
            lines.Add("certificates.Removed=" + removed);
            lines.Add("certificates.Removable=" + removable);
            if (failed) lines.Add("certificates.Error=Один или несколько сертификатов не удалось подтвердить.");
            return new LibraryInstallResult
            {
                ExitCode = (apply && (failed || present != Count)) || (remove && (failed || removable != 0)) ? 1 : 0,
                State = present == Count ? LibraryState.Installed : failed ? LibraryState.Unknown : LibraryState.Missing,
                Message = String.Join(Environment.NewLine, lines)
            };
        }

        private static X509Store OpenPhysicalStore(StoreName name, bool writable)
        {
            // The system registry provider uses the local physical store, outside the group-policy collection.
            IntPtr handle = CertOpenStore(new IntPtr(SystemRegistryProvider), 0, IntPtr.Zero,
                LocalMachine | OpenExisting | (writable ? 0U : ReadOnly), name == StoreName.Root ? "Root" : "CA");
            if (handle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 2 || error == unchecked((int)0x80092004)) return null;
                throw new CryptographicException(error);
            }
            try { return new X509Store(handle); }
            finally { CertCloseStore(handle, 0); }
        }

        private static bool Contains(StoreName name, X509Certificate2 certificate)
        {
            using (var store = new X509Store(name, StoreLocation.LocalMachine))
            {
                store.Open(OpenFlags.OpenExistingOnly | OpenFlags.ReadOnly);
                return FindExact(store, certificate, null);
            }
        }

        private static bool FindExact(X509Store store, X509Certificate2 certificate, Action<X509Certificate2> action)
        {
            var existing = store.Certificates;
            try
            {
                string thumbprint = certificate.Thumbprint;
                byte[] rawData = certificate.RawData;
                var match = existing.Cast<X509Certificate2>().FirstOrDefault(candidate =>
                    candidate.Thumbprint == thumbprint && candidate.RawData.SequenceEqual(rawData));
                if (match == null) return false;
                if (action != null) action(match);
                return true;
            }
            finally { foreach (var item in existing) item.Dispose(); }
        }
    }
}
