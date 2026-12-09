using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ServiceTool
{
    internal static class SqlKeyEnvelope
    {
        internal const string FileName = "service.dtk";
        internal const int MaximumPlainBytes = 64 * 1024;
        private static readonly byte[] Header = Encoding.ASCII.GetBytes("BARSDTK1");
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private const int SaltBytes = 16, IvBytes = 16, TagBytes = 32, Iterations = 600000;
        private const int CipherOffset = 8 + SaltBytes + IvBytes;
        internal const int MaximumEnvelopeBytes = CipherOffset + MaximumPlainBytes + IvBytes + TagBytes;

        internal static byte[] Seal(byte[] plaintext, string password)
        {
            if (plaintext.Length == 0 || plaintext.Length > MaximumPlainBytes)
                throw new InvalidDataException("Допустимый размер списка ключей — от 1 байта до 64 КБ.");
            var salt = new byte[SaltBytes];
            var iv = new byte[IvBytes];
            using (var random = RandomNumberGenerator.Create())
            {
                random.GetBytes(salt);
                random.GetBytes(iv);
            }
            return Transform(plaintext, password, salt, iv, true);
        }

        internal static string Open(byte[] envelope, string password)
        {
            int cipherLength = envelope.Length - CipherOffset - TagBytes;
            if (cipherLength <= 0 || cipherLength % IvBytes != 0 || envelope.Length > MaximumEnvelopeBytes ||
                !Matches(Header, envelope, 0))
                throw new InvalidDataException("Формат service.dtk не распознан.");
            var salt = new byte[SaltBytes];
            var iv = new byte[IvBytes];
            Buffer.BlockCopy(envelope, Header.Length, salt, 0, salt.Length);
            Buffer.BlockCopy(envelope, Header.Length + salt.Length, iv, 0, iv.Length);
            byte[] plaintext = Transform(envelope, password, salt, iv, false);
            try
            {
                if (plaintext.Length == 0 || plaintext.Length > MaximumPlainBytes)
                    throw new InvalidDataException("Недопустимый размер расшифрованного списка ключей.");
                return Utf8.GetString(plaintext);
            }
            finally { Array.Clear(plaintext, 0, plaintext.Length); }
        }

        // Version 1 uses AES-256-CBC and HMAC-SHA256 (encrypt-then-MAC), with independently derived keys.
        // Authentication covers the version, salt, IV and ciphertext, and is verified before decryption.
        private static byte[] Transform(byte[] input, string password, byte[] salt, byte[] iv, bool encrypt)
        {
            if (!WorkstationMasterPassword.IsValid(password))
                throw new CryptographicException("Сначала сохрани мастер-пароль в настройках объекта.");
            byte[] root;
            using (var derivation = new Rfc2898DeriveBytes(password, salt, Iterations, HashAlgorithmName.SHA256))
                root = derivation.GetBytes(32);
            byte[] encryptionKey = null, authenticationKey = null;
            try
            {
                using (var deriveKey = new HMACSHA256(root))
                {
                    encryptionKey = deriveKey.ComputeHash(Encoding.ASCII.GetBytes("BARS.DTK1.encryption"));
                    authenticationKey = deriveKey.ComputeHash(Encoding.ASCII.GetBytes("BARS.DTK1.authentication"));
                }
                using (var authentication = new HMACSHA256(authenticationKey))
                using (var aes = Aes.Create())
                {
                    aes.Key = encryptionKey;
                    aes.IV = iv;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    if (!encrypt)
                    {
                        int tagOffset = input.Length - TagBytes;
                        if (!Matches(authentication.ComputeHash(input, 0, tagOffset), input, tagOffset))
                            throw new CryptographicException("Не удалось открыть service.dtk. Проверь мастер-пароль и целостность файла.");
                        using (var decryptor = aes.CreateDecryptor())
                            return decryptor.TransformFinalBlock(input, CipherOffset, tagOffset - CipherOffset);
                    }
                    using (var encryptor = aes.CreateEncryptor())
                    {
                        byte[] cipher = encryptor.TransformFinalBlock(input, 0, input.Length);
                        int tagOffset = CipherOffset + cipher.Length;
                        var result = new byte[tagOffset + TagBytes];
                        Buffer.BlockCopy(Header, 0, result, 0, Header.Length);
                        Buffer.BlockCopy(salt, 0, result, Header.Length, salt.Length);
                        Buffer.BlockCopy(iv, 0, result, Header.Length + salt.Length, iv.Length);
                        Buffer.BlockCopy(cipher, 0, result, CipherOffset, cipher.Length);
                        Buffer.BlockCopy(authentication.ComputeHash(result, 0, tagOffset), 0, result, tagOffset, TagBytes);
                        return result;
                    }
                }
            }
            finally
            {
                Array.Clear(root, 0, root.Length);
                if (encryptionKey != null) Array.Clear(encryptionKey, 0, encryptionKey.Length);
                if (authenticationKey != null) Array.Clear(authenticationKey, 0, authenticationKey.Length);
            }
        }

        private static bool Matches(byte[] expected, byte[] actual, int offset)
        {
            int difference = 0;
            for (int i = 0; i < expected.Length; i++) difference |= expected[i] ^ actual[offset + i];
            return difference == 0;
        }

        internal static string ConvertLegacy(string source, string password)
        {
            if (!Path.GetExtension(source).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Выбери текстовый список ключей SQL.");
            string destination = Path.Combine(Path.GetDirectoryName(source), FileName);
            string output = WindowsFilePath.ForIo(destination);
            if (File.Exists(output)) throw new IOException("В этой папке уже есть service.dtk.");
            string temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] plain = Utf8.GetBytes(SqlInstallPackages.ReadKeys(source));
            try
            {
                byte[] encrypted = Seal(plain, password);
                File.WriteAllBytes(temporary, encrypted);
                if (!String.Equals(Open(File.ReadAllBytes(temporary), password), Utf8.GetString(plain), StringComparison.Ordinal))
                    throw new CryptographicException("Контрольное чтение service.dtk завершилось ошибкой.");
                File.Move(temporary, output);
                return destination;
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
