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
        private const string Proof = "BARS Workstation Authorization v1";
        private const string Resource = "BARS.WorkstationControlSigner";
        private const int MaxFileBytes = 8192;
        private readonly byte[] encrypted;
        internal readonly string Path, Fingerprint;

        private WorkstationAuthorization(string path, byte[] encrypted, byte[] signed)
        {
            Path = path;
            this.encrypted = encrypted;
            using (var sha = SHA256.Create()) Fingerprint = Convert.ToBase64String(sha.ComputeHash(signed));
        }

        internal static string FileIn(string folder)
        {
            string root = System.IO.Path.GetFullPath(folder).TrimEnd('\\', '/');
            if (!System.IO.Path.GetFileName(root).Equals("_barsmanager", StringComparison.OrdinalIgnoreCase))
                root = System.IO.Path.Combine(root + System.IO.Path.DirectorySeparatorChar, "_barsmanager");
            return System.IO.Path.Combine(root, SqlKeyEnvelope.FileName);
        }

        internal static WorkstationAuthorization Find(string storedPath)
        {
            foreach (string path in new[] { storedPath, FileIn(BundleFolders.ExecutableDirectory), FileIn(BundleFolders.DefaultRoot) })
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
            if (data.Length <= headerLength || BitConverter.ToUInt64(data, 0) != BitConverter.ToUInt64(Header, 0))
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
            using (var file = new MemoryStream())
            using (var writer = new BinaryWriter(file))
            {
                writer.Write(Header);
                writer.Write(envelope.Length);
                writer.Write(envelope);
                writer.Write(signer.SignData(file.ToArray(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                return file.ToArray();
            }
        }
    }
}
