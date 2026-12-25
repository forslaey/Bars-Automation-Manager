using System;
using System.Data.SqlClient;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class WorkstationPasswordTests
    {
        private const string TestPassword = "fixture-only-A93!";
        private const string NextPassword = "fixture-only-B41!";
        private const string KeysText = "Standard: тестовый-123\r\nEnterprise: fixture-key\r\n";

        private static void Check(bool success, string scenario)
        {
            if (!success) throw new InvalidOperationException(scenario);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (CryptographicException) { return; }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid envelope was accepted.");
        }

        private static void WaitFor(Func<bool> ready)
        {
            for (int step = 0; step < 1000 && !ready(); step++)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            Check(ready(), "Timed out waiting for password or config action.");
        }

        private static void CheckStorageAndDialog(string root)
        {
            string profile = Path.Combine(root, "profile", "password.bin");
            string controlPath = WorkstationAuthorization.FileIn(root);
            Directory.CreateDirectory(Path.GetDirectoryName(controlPath));
            using (var signer = new RSACng(2048))
            using (var verifier = new RSACng())
            {
            verifier.ImportParameters(signer.ExportParameters(false));
            byte[] controlFile = WorkstationAuthorization.Issue(TestPassword, signer);
            File.WriteAllBytes(controlPath, controlFile);
            Check(WorkstationAuthorization.FileIn(Path.GetDirectoryName(controlPath)) == controlPath, "Direct selection of _barsmanager");
            var flat = Path.Combine(root, "flat");
            Directory.CreateDirectory(flat);
            string direct = Path.Combine(flat, "service.dtk");
            File.Copy(controlPath, direct);
            Check(WorkstationAuthorization.Load(WorkstationAuthorization.FileIn(flat), verifier).Path == direct, "Signed control in arbitrary folder");
            string history = Path.Combine(root, "history.txt");
            BrandPathDialog.RememberDirectory(history, flat);
            Check(BrandPathDialog.RememberedDirectory(history) == flat, "Picker remembers confirmed directory");
            File.Delete(direct);
            Directory.Delete(flat);
            Check(BrandPathDialog.RememberedDirectory(history) == null, "Removed folder does not block picker");
            var control = WorkstationAuthorization.Load(controlPath, verifier);
            Check(WorkstationMasterPassword.Save(TestPassword, control, profile, verifier), "Save unified module credential");
            Check(WorkstationMasterPassword.Verify(TestPassword, profile, verifier), "Unified credential accepts master password");
            Check(!WorkstationMasterPassword.Verify(NextPassword, profile, verifier), "Unified credential rejects a different module password");
            File.Delete(profile);
            Reject(() => WorkstationAuthorization.Load(controlPath));
            Check(WorkstationMasterPassword.Read(profile, verifier) == null &&
                !WorkstationMasterPassword.Save(TestPassword, null, profile), "A fresh profile with no trusted control file cannot save a credential.");
            Directory.CreateDirectory(Path.GetDirectoryName(profile));
            File.WriteAllBytes(profile, ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(NextPassword),
                System.Text.Encoding.UTF8.GetBytes("BARS.WorkstationMasterPassword.v1"), DataProtectionScope.CurrentUser));
            Check(!WorkstationMasterPassword.Migrate(control, profile, verifier), "A legacy typo is rejected during migration.");
            Func<string> credential = () => BarsWorkstationSettings.Read(BarsWorkstationSettings.RemotePassword, profile, verifier);
            Check(credential() == null, "Mismatched legacy credentials are not available to modules.");
            foreach (bool dark in new[] { false, true })
            {
                using (var dialog = new WorkstationPasswordDialog(ThemePalette.Create(dark), requireAccess: true,
                    storage: profile, control: control, verifier: verifier))
                {
                    dialog.Show();
                    Application.DoEvents();
                    var frame = dialog.Controls.OfType<Card>().Single();
                    var layout = frame.Controls.OfType<TableLayoutPanel>().Single();
                    var actions = layout.GetControlFromPosition(0, 4).Controls[0];
                    var input = layout.GetControlFromPosition(0, 2).Controls.OfType<TextBox>().Single();
                    var save = actions.Controls.OfType<Button>().Single(button => button.Text == "Получить доступ");
                    var choose = actions.Controls.OfType<Button>().Single(button => button.Text == "Выбрать папку");
                    var dismiss = actions.Controls.OfType<Button>().Single(button => button.Text == "Закрыть");
                    Check(input.UseSystemPasswordChar && !save.Enabled && choose.Enabled, "Password starts masked and the folder picker is available.");
                    Check(actions.Controls.OfType<Button>().Count() == 3 &&
                        actions.Controls.OfType<Button>().All(button => Math.Abs(button.Width - save.Width) <= 1 &&
                            button.Height == save.Height && button.Top == save.Top) &&
                        choose.Left - save.Right == dismiss.Left - choose.Right && choose.Left > save.Right &&
                        dismiss.Right == actions.ClientSize.Width,
                        "All three buttons have the same size and share one aligned row.");
                    var status = (Label)layout.GetControlFromPosition(0, 3);
                        input.Text = NextPassword;
                        save.PerformClick();
                        WaitFor(() => status.Text.Contains("не подходит") && input.Enabled);
                        Check(credential() == null && dialog.Visible && dialog.DialogResult == DialogResult.None,
                            "Wrong password never reaches the protected store or module default.");
                        ConfigureSql(root, credential, false);
                    for (int step = 0; step < 20; step++) { Application.DoEvents(); Thread.Sleep(10); }
                    CheckMatchesPalette((BrandButton)save, Color.FromArgb(21, 92, 85), Color.FromArgb(255, 195, 134));
                    CheckMatchesPalette((BrandButton)choose, Color.FromArgb(21, 92, 85), Color.FromArgb(255, 195, 134));
                    CheckMatchesPalette((BrandButton)dismiss, Color.FromArgb(211, 69, 22), Color.White);
                    using (var image = new Bitmap(dialog.Width, dialog.Height))
                    {
                        using (var border = new Bitmap(frame.Width, frame.Height))
                        {
                            frame.DrawToBitmap(border, new Rectangle(Point.Empty, border.Size));
                            Check(Enumerable.Range(0, 5).Any(y => border.GetPixel(border.Width / 2, y).ToArgb() ==
                                ThemePalette.Create(dark).SeaWave.ToArgb()), "The window retains its turquoise frame in both themes.");
                        }
                        dialog.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                        image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "object-settings-dark.png" : "object-settings-light.png"));
                    }
                    Check(save.Text == "Получить доступ", "One stable access action, no second open-manager step.");
                    input.Text = TestPassword;
                    save.PerformClick();
                    Check(!save.Enabled && !choose.Enabled, "Repeated submit and folder changes are blocked during verification.");
                    WaitFor(() => dialog.DialogResult == DialogResult.OK && !dialog.Visible);
                    Check(input.TextLength == 0, "Successful access clears the input and immediately closes the dialog.");
                }
                Check(WorkstationMasterPassword.Read(profile, verifier, verifyPassword: true) == TestPassword,
                    "Offline startup validates the saved password against the signed control.");
                if (!dark) File.Delete(profile);
            }
            ConfigureSql(root, credential, true);
            Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(profile)).Contains(TestPassword),
                "The profile only contains the protected Windows blob.");
            var damaged = (byte[])controlFile.Clone();
            damaged[30] ^= 0x80;
            File.WriteAllBytes(controlPath, damaged);
            Check(credential() == null, "Signature failure blocks even a saved profile.");
            File.Delete(controlPath);
            Check(credential() == null, "Missing control file blocks even a saved profile.");
            File.WriteAllBytes(controlPath, controlFile);
            File.WriteAllBytes(profile, new byte[] { 1, 2, 3 });
            Check(credential() == null, "An invalid blob triggers reconfiguration.");
            }
        }

        private static void CheckMatchesPalette(BrandButton button, Color expectedFill, Color expectedText)
        {
            Color fill, text, edge;
            Color? end;
            button.ResolveColors(out fill, out text, out edge, out end);
            Check(fill == expectedFill && text.ToArgb() == expectedText.ToArgb() && end.HasValue,
                "Role palette: " + button.Text + "; enabled=" + button.Enabled + "; fill=" + fill + "; text=" + text);
        }

        private static void ConfigureSql(string root, Func<string> credential, bool valid)
        {
            string folder = Path.Combine(root, "stub-install");
            Directory.CreateDirectory(folder);
            var target = BarsSqlConfiguration.ForInstalledPackage("Bars.Administrator.exe", folder,
                Path.Combine(root, "standard"), Path.Combine(root, "shared"));
            string observed = null;
            using (var dialog = new BarsSqlDialog(ThemePalette.Create(false), null, new[] { target },
                connect: (settings, _, __) =>
                {
                    observed = settings.Password;
                    return Task.FromResult(new string[0]);
                }, initialPassword: credential))
            {
                dialog.Show();
                var frame = dialog.Controls.OfType<TableLayoutPanel>().Single();
                var layout = frame.GetControlFromPosition(0, 0).Controls.OfType<TableLayoutPanel>().Single();
                var standard = (BrandCheckBox)layout.GetControlFromPosition(0, 3);
                Check(standard.Enabled == valid, "Only a verified password can be selected in a config dialog.");
                if (!valid)
                {
                    Check(!File.Exists(target.Path) && observed == null, "No invalid password is sent or saved to SQL.");
                    return;
                }
                layout.GetControlFromPosition(1, 0).Controls.OfType<SqlChoiceField>().Single().Text = "fixture-host";
                layout.GetControlFromPosition(1, 4).Controls.OfType<SqlChoiceField>().Single().Text = "fixture-db";
                standard.Checked = true;
                var footer = frame.GetControlFromPosition(0, 1);
                footer.Controls[0].Controls.OfType<Button>().Single(button => button.Text == "Сохранить").PerformClick();
                WaitFor(() => dialog.DialogResult == DialogResult.OK);
                var xml = new System.Xml.XmlDocument();
                xml.Load(target.Path);
                var settingsWritten = new SqlConnectionStringBuilder(xml.GetElementsByTagName("ConnectionString")[0].InnerText);
                Check(observed == TestPassword && settingsWritten.Password == TestPassword,
                    "Only the correct password reaches both the connection and the generated config.");
            }
        }

        private static void CheckStartupActivation()
        {
            using (var prompt = new Form { Text = "Тест окна пароля", ShowInTaskbar = false })
            using (var other = new Form { Text = "Тест перекрывающего окна" })
            using (var activation = new EventWaitHandle(false, EventResetMode.AutoReset))
            using (var timer = new System.Windows.Forms.Timer { Interval = 40 })
            {
                int stage = 0, ticks = 0;
                timer.Tick += delegate
                {
                    if (++ticks > 120) { prompt.Close(); return; }
                    if (stage == 0 && prompt.TopMost && prompt.ShowInTaskbar) stage = 1;
                    else if (stage == 1 && !prompt.TopMost)
                    {
                        other.Show();
                        other.Activate();
                        activation.Set();
                        stage = 2;
                    }
                    else if (stage == 2 && prompt.TopMost) stage = 3;
                    else if (stage == 3 && !prompt.TopMost)
                    {
                        stage = 4;
                        prompt.Close();
                    }
                };
                prompt.Shown += delegate { timer.Start(); };
                StartupPasswordPrompt.Show(prompt, activation);
                Check(stage == 4 && !prompt.TopMost,
                    "The startup dialog is on the taskbar, rises on launch and reactivation, and releases topmost state.");
            }
        }

        private static void CheckSqlEnvelope(string root)
        {
            string bundle = Path.Combine(root, "SQL Server 2022");
            string nested = Path.Combine(bundle, "x64");
            Directory.CreateDirectory(nested);
            string key = Path.Combine(bundle, "key.txt"), nestedKey = Path.Combine(nested, "ket.txt"),
                installer = Path.Combine(nested, "setup.exe");
            File.WriteAllText(key, KeysText);
            File.WriteAllText(nestedKey, "Nested fixture key");
            Check(SqlInstallPackages.KeyFile(bundle, installer) == nestedKey, "Legacy nested file remains readable.");
            string envelope = SqlKeyEnvelope.ConvertLegacy(key, TestPassword);
            byte[] original = File.ReadAllBytes(envelope);
            Check(SqlInstallPackages.KeyFile(bundle, installer) == envelope &&
                SqlInstallPackages.ReadKeys(envelope, TestPassword) == KeysText, "DTK takes priority and round-trips exact key text.");
            Check(File.ReadAllText(key) == KeysText, "Conversion keeps the source.");
            Check(!System.Text.Encoding.UTF8.GetString(original).Contains("fixture-key"), "Visible key text is absent.");
            File.WriteAllText(nestedKey, KeysText);
            string encryptedNested = SqlKeyEnvelope.ConvertLegacy(nestedKey, TestPassword);
            Check(SqlInstallPackages.KeyFile(bundle, installer) == encryptedNested &&
                !File.ReadAllBytes(encryptedNested).SequenceEqual(original), "Nested envelope wins and uses fresh salt and IV.");
            Reject(() => SqlInstallPackages.ReadKeys(envelope, NextPassword));
            Reject(() => SqlInstallPackages.ReadKeys(envelope, ""));
            byte[] changed = (byte[])original.Clone();
            changed[changed.Length / 2] ^= 0x80;
            Reject(() => SqlKeyEnvelope.Open(changed, TestPassword));
            Reject(() => SqlKeyEnvelope.Open(changed.Take(12).ToArray(), TestPassword));
            try { SqlKeyEnvelope.ConvertLegacy(key, NextPassword); throw new InvalidOperationException("Existing envelope was overwritten."); }
            catch (IOException) { }
            Check(File.ReadAllBytes(envelope).SequenceEqual(original), "Existing protected list remains intact.");
        }

        [STAThread]
        private static int Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            string root = Path.Combine(Path.GetTempPath(), "bars-password-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                CheckStorageAndDialog(root);
                CheckSqlEnvelope(root);
                CheckStartupActivation();
                Console.WriteLine("PASS: offline authorization, signed control file, wrong/missing/tampered file and password, SQL config delivery, both themes, DPAPI, encrypted SQL lists.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { Directory.Delete(root, true); }
        }
    }
}
