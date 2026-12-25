using System;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace ServiceTool
{
    internal static class WorkstationMasterPassword
    {
        private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("BARS.WorkstationMasterPassword.v2");
        private static readonly byte[] LegacyPurpose = Encoding.UTF8.GetBytes("BARS.WorkstationMasterPassword.v1");
        private static string PathForProfile { get { return Path.Combine(ApplicationStorage.DirectoryPath, "workstation-password.bin"); } }

        internal static bool IsValid(string value)
        {
            if (value == null || value.Length < 8 || value.Length > 128) return false;
            foreach (char character in value)
                if (Char.IsControl(character)) return false;
            return !String.IsNullOrWhiteSpace(value);
        }

        internal static bool Verify(string value, string path = null, RSA verifier = null)
        {
            if (!IsValid(value)) return false;
            string saved = Read(path, verifier, verifyPassword: true);
            return saved != null && String.Equals(saved, value, StringComparison.Ordinal);
        }

        internal static string Read(string path = null, RSA verifier = null, bool verifyPassword = false)
        {
            return ReadProtected(path, verifier, verifyPassword, false);
        }

        internal static string ReadCatalogPassword(string path = null, RSA verifier = null)
        {
            return ReadProtected(path, verifier, false, true);
        }

        private static string ReadProtected(string path, RSA verifier, bool verifyPassword, bool catalog)
        {
            byte[] plain = ReadBlob(path, Purpose);
            if (plain == null) return null;
            try
            {
                using (var reader = new BinaryReader(new MemoryStream(plain, false), Encoding.UTF8))
                {
                    string controlPath = reader.ReadString(), fingerprint = reader.ReadString(), value = reader.ReadString();
                    if (!System.IO.Path.IsPathRooted(controlPath) || !IsValid(value)) return null;
                    var control = WorkstationAuthorization.Load(controlPath, verifier);
                    if (control.Fingerprint != fingerprint) return null;
                    if (catalog) return control.CatalogSecret(value);
                    return !verifyPassword || control.Accepts(value) ? value : null;
                }
            }
            catch (IOException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (CryptographicException) { return null; }
            catch (ArgumentException) { return null; }
            catch (FormatException) { return null; }
            catch (SecurityException) { return null; }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        internal static string SavedControlPath(string path = null)
        {
            byte[] plain = ReadBlob(path, Purpose);
            if (plain == null) return null;
            try
            {
                using (var reader = new BinaryReader(new MemoryStream(plain, false), Encoding.UTF8))
                {
                    string value = reader.ReadString();
                    return Path.IsPathRooted(value) ? value : null;
                }
            }
            catch (IOException) { return null; }
            catch (ArgumentException) { return null; }
            catch (FormatException) { return null; }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        internal static bool Migrate(WorkstationAuthorization control, string path = null, RSA verifier = null)
        {
            if (control == null) return false;
            byte[] plain = ReadBlob(path, LegacyPurpose);
            if (plain == null) return false;
            try { return Save(Encoding.UTF8.GetString(plain), control, path, verifier); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private static byte[] ReadBlob(string path, byte[] purpose)
        {
            try
            {
                using (var stream = File.OpenRead(path ?? PathForProfile))
                using (var reader = new BinaryReader(stream))
                {
                    if (stream.Length == 0 || stream.Length > 32768) return null;
                    return ProtectedData.Unprotect(reader.ReadBytes((int)stream.Length), purpose, DataProtectionScope.CurrentUser);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (CryptographicException) { return null; }
            catch (SecurityException) { return null; }
        }

        internal static bool Save(string value, WorkstationAuthorization control, string path = null, RSA verifier = null)
        {
            if (control == null || !IsValid(value)) return false;
            var current = WorkstationAuthorization.Load(control.Path, verifier);
            if (current.Fingerprint != control.Fingerprint || !current.Accepts(value)) return false;
            string destination = path ?? PathForProfile;
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var data = new MemoryStream())
            using (var writer = new BinaryWriter(data, Encoding.UTF8))
            {
                writer.Write(control.Path);
                writer.Write(control.Fingerprint);
                writer.Write(value);
                byte[] plain = data.ToArray();
                try
                {
                    var sealedValue = ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    File.WriteAllBytes(temporary, sealedValue);
                    if (File.Exists(destination)) File.Replace(temporary, destination, null);
                    else File.Move(temporary, destination);
                    return true;
                }
                finally
                {
                    Array.Clear(plain, 0, plain.Length);
                    Array.Clear(data.GetBuffer(), 0, (int)data.Length);
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
