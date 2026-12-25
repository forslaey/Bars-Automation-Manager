using System;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ServiceTool
{
    internal sealed class WorkstationAuthorization
    {
        private static readonly byte[] Header = Encoding.ASCII.GetBytes("BARSLCK1");
        private static readonly byte[] CatalogHeader = Encoding.ASCII.GetBytes("BARSLCK2");
        private const string CatalogPurpose = "BARS.ReleaseCatalog.service.v1\0";
        private readonly byte[] catalog;
        private const string Proof = "BARS Workstation Authorization v1";
        private const string Resource = "BARS.WorkstationControlSigner";
        private const int MaxFileBytes = 8192;
        private readonly byte[] encrypted;
        internal readonly string Path, Fingerprint;

        private WorkstationAuthorization(string path, byte[] encrypted, byte[] signed, byte[] catalog = null)
        {
            this.catalog = catalog;
            Path = path;
            this.encrypted = encrypted;
            using (var sha = SHA256.Create()) Fingerprint = Convert.ToBase64String(sha.ComputeHash(signed));
        }

        internal static string FileIn(string folder)
        {
            string root = System.IO.Path.GetFullPath(folder);
            string direct = System.IO.Path.Combine(root, SqlKeyEnvelope.FileName);
            if (File.Exists(direct) || String.Equals(new DirectoryInfo(root).Name, "_barsmanager", StringComparison.OrdinalIgnoreCase))
                return direct;
            return System.IO.Path.Combine(root, "_barsmanager", SqlKeyEnvelope.FileName);
        }
        internal static bool HasConflict(string folder)
        {
            return !String.Equals(new DirectoryInfo(folder).Name, "_barsmanager", StringComparison.OrdinalIgnoreCase)
                && File.Exists(System.IO.Path.Combine(folder, SqlKeyEnvelope.FileName))
                && File.Exists(System.IO.Path.Combine(folder, "_barsmanager", SqlKeyEnvelope.FileName));
        }

        private static string AutomaticPath(string folder)
        {
            return HasConflict(folder) ? null : FileIn(folder);
        }

        internal static WorkstationAuthorization Find(string storedPath)
        {
            foreach (string path in new[] { storedPath, AutomaticPath(BundleFolders.ExecutableDirectory), AutomaticPath(BundleFolders.DefaultRoot) })
            {
                if (path == null) continue;
                try { return Load(path); }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidDataException ||
                        error is CryptographicException || error is ArgumentException || error is SecurityException)) throw;
                }
            }
            return null;
        }

        internal static WorkstationAuthorization Load(string path, RSA verifier = null)
        {
            path = System.IO.Path.GetFullPath(path);
            byte[] data;
            using (var file = File.OpenRead(WindowsFilePath.ForIo(path)))
            using (var reader = new BinaryReader(file))
            {
                if (file.Length > MaxFileBytes) throw new InvalidDataException("Слишком большой контрольный файл.");
                data = reader.ReadBytes((int)file.Length);
            }
            int headerLength = Header.Length + sizeof(int);
            bool extended = data.Length > headerLength && BitConverter.ToUInt64(data, 0) == BitConverter.ToUInt64(CatalogHeader, 0);
            if (data.Length <= headerLength || (!extended && BitConverter.ToUInt64(data, 0) != BitConverter.ToUInt64(Header, 0)))
                throw new InvalidDataException("Выбранный файл не является контрольным файлом Барса.");
            int count = BitConverter.ToInt32(data, Header.Length);
            if (count < 1 || count >= data.Length - headerLength)
                throw new InvalidDataException("Контрольный файл повреждён.");
            int signatureOffset = headerLength + count;
            var signed = new byte[signatureOffset];
            var signature = new byte[data.Length - signatureOffset];
            Buffer.BlockCopy(data, 0, signed, 0, signed.Length);
            Buffer.BlockCopy(data, signatureOffset, signature, 0, signature.Length);
            bool trusted;
            if (verifier != null) trusted = Verify(verifier, signed, signature);
            else
            {
                using (var certificate = ReadSigner())
                using (var key = certificate.GetRSAPublicKey())
                    trusted = key != null && Verify(key, signed, signature);
            }
            if (!trusted) throw new CryptographicException("Подпись контрольного файла недействительна.");
            if (extended)
            {
                // Preserve the original signed payload as the identity of the workstation.
                if (count <= headerLength || BitConverter.ToUInt64(signed, headerLength) != BitConverter.ToUInt64(Header, 0))
                    throw new InvalidDataException("Повреждён блок авторизации.");
                int size = BitConverter.ToInt32(signed, headerLength + Header.Length);
                if (size <= 0 || size >= count - headerLength)
                    throw new InvalidDataException("Повреждён блок доступа к каталогу.");
                byte[] identity = new byte[headerLength + size];
                byte[] proof = new byte[size];
                byte[] secret = new byte[count - identity.Length];
                Buffer.BlockCopy(signed, headerLength, identity, 0, identity.Length);
                Buffer.BlockCopy(identity, headerLength, proof, 0, size);
                Buffer.BlockCopy(signed, headerLength + identity.Length, secret, 0, secret.Length);
                return new WorkstationAuthorization(path, proof, identity, secret);
            }
            var envelope = new byte[count];
            Buffer.BlockCopy(signed, headerLength, envelope, 0, count);
            return new WorkstationAuthorization(path, envelope, signed);
        }

        internal static X509Certificate2 ReadSigner()
        {
            using (var stream = typeof(WorkstationAuthorization).Assembly.GetManifestResourceStream(Resource))
            {
                if (stream == null) throw new InvalidDataException("В сборке отсутствует сертификат контрольного файла.");
                using (var reader = new BinaryReader(stream))
                    return new X509Certificate2(reader.ReadBytes((int)stream.Length));
            }
        }

        private static bool Verify(RSA key, byte[] signed, byte[] signature)
        {
            return signature.Length == key.KeySize / 8 &&
                key.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }

        internal bool Accepts(string password)
        {
            try { return WorkstationMasterPassword.IsValid(password) && SqlKeyEnvelope.Open(encrypted, password) == Proof; }
            catch (CryptographicException) { return false; }
            catch (InvalidDataException) { return false; }
        }

        internal static byte[] Issue(string password, RSA signer)
        {
            byte[] envelope = SqlKeyEnvelope.Seal(Encoding.UTF8.GetBytes(Proof), password);
            return Sign(Header, envelope, signer);
        }

        internal string CatalogSecret(string password)
        {
            if (catalog == null) return null;
            string value = SqlKeyEnvelope.Open(catalog, password);
            if (!value.StartsWith(CatalogPurpose, StringComparison.Ordinal) || value.Length == CatalogPurpose.Length)
                throw new InvalidDataException("Повреждены данные доступа к каталогу Барс.");
            return value.Substring(CatalogPurpose.Length);
        }

        internal byte[] WithCatalog(string master, string password, RSA signer)
        {
            if (!Accepts(master)) throw new CryptographicException("Проверь мастер-пароль.");
            if (String.IsNullOrWhiteSpace(password) || password == master || password.Length > 1024)
                throw new ArgumentException("Укажи отдельный пароль репозитория.");
            byte[] plain = Encoding.UTF8.GetBytes(CatalogPurpose + password);
            try
            {
                using (var buffer = new MemoryStream())
                using (var writer = new BinaryWriter(buffer))
                {
                    writer.Write(Header);
                    writer.Write(encrypted.Length);
                    writer.Write(encrypted);
                    writer.Write(SqlKeyEnvelope.Seal(plain, master));
                    byte[] result = Sign(CatalogHeader, buffer.ToArray(), signer);
                    if (result.Length > MaxFileBytes) throw new InvalidDataException("Превышен размер service.dtk.");
                    return result;
                }
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private static byte[] Sign(byte[] header, byte[] envelope, RSA signer)
        {
            using (var file = new MemoryStream())
            using (var writer = new BinaryWriter(file))
            {
                writer.Write(header);
                writer.Write(envelope.Length);
                writer.Write(envelope);
                writer.Write(signer.SignData(file.ToArray(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                return file.ToArray();
            }
        }
    }
}
