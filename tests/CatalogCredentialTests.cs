using System;
using System.IO;
using System.Security.Cryptography;

namespace ServiceTool
{
    internal static class CatalogCredentialTests
    {
        public static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "bars-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string file = Path.Combine(root, "service.dtk");
            string profile = Path.Combine(root, "profile.bin");
            string master = Guid.NewGuid().ToString();
            try
            {
                using (var signer = new RSACng(2048))
                {
                    File.WriteAllBytes(file, WorkstationAuthorization.Issue(master, signer));
                    var original = WorkstationAuthorization.Load(file, signer);
                    if (!WorkstationMasterPassword.Save(master, original, profile, signer) ||
                        WorkstationMasterPassword.ReadCatalogPassword(profile, signer) != null) return 1;
                    foreach (string secret in new[] { "тестовый пароль 1!", Guid.NewGuid().ToString() })
                    {
                        var current = WorkstationAuthorization.Load(file, signer);
                        File.WriteAllBytes(file, current.WithCatalog(master, secret, signer));
                        if (BarsWorkstationSettings.Read(BarsWorkstationSettings.CatalogPassword, profile, signer) != secret ||
                            BarsWorkstationSettings.Read(BarsWorkstationSettings.RemotePassword, profile, signer) != master ||
                            !WorkstationMasterPassword.Verify(master, profile, signer)) return 2;
                    }
                    var data = File.ReadAllBytes(file);
                    data[data.Length / 2] ^= 1;
                    File.WriteAllBytes(file, data);
                    if (WorkstationMasterPassword.ReadCatalogPassword(profile, signer) != null) return 3;
                    Console.WriteLine("PASS legacy, signed upgrade, rotation, remote password, tamper rejection");
                    return 0;
                }
            }
            finally { File.Delete(profile); File.Delete(file); Directory.Delete(root); }
        }
    }
}
