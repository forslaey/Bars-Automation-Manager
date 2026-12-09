using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class TenantHostsTests
    {
        private static int checks;
        private static readonly IPAddress TestAddress = IPAddress.Parse("192.0.2.98");

        private static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }

        private static void VerifyFile(string folder)
        {
            string path = Path.Combine(folder, "hosts");
            string originalText = "# Комментарий\r\n192.0.2.1 OTHER PAVEL # сосед\r\n192.0.2.2 pavel\r\n" +
                "192.0.2.3 PAVEL # оставить\r\n127.0.0.1 localhost\r\n";
            byte[] original = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(originalText)).ToArray();
            File.WriteAllBytes(path, original);
            int calls = 0;
            var result = TenantHostsSettings.Apply(path, TestAddress, "PAVEL", () =>
            {
                calls++;
                Check(File.ReadAllLines(path)[0] == "192.0.2.98 PAVEL", "Edit must be committed before flushing DNS");
                return true;
            }, (host, address) => calls == 1 && host == "PAVEL" && address.Equals(TestAddress), null);
            Check(result.ExitCode == 0 && result.State == LibraryState.Installed, "Successful save is confirmed");
            Check(result.Message == "Сетевая запись 192.0.2.98 PAVEL внесена.\r\nСброс кэша DNS осуществлён.",
                "Successful save uses the requested wording");
            Check(File.ReadAllBytes(result.LogPath).SequenceEqual(original), "Backup preserves original bytes exactly");
            var current = File.ReadAllBytes(path);
            Check(current.Take(3).SequenceEqual(Encoding.UTF8.GetPreamble()), "UTF-8 BOM is retained");
            Check(File.ReadAllText(path) == "192.0.2.98 PAVEL\r\n# Комментарий\r\n192.0.2.1 OTHER # сосед\r\n" +
                "# оставить\r\n127.0.0.1 localhost\r\n", "Only the matching aliases were removed; comments remain");
            Check(TenantHostsSettings.WithEntry(current, TestAddress, "PAVEL").SequenceEqual(current), "Applying the same record is idempotent");

            var error = TenantHostsSettings.Apply(path, TestAddress, "PAVEL", () => false,
                (host, address) => { throw new Exception("Verification must not run after flush failure"); }, null);
            Check(error.ExitCode != 0 && error.State == LibraryState.Installed && error.LogPath.Length == 0,
                "DNS failure preserves saved state and does not create redundant backups");
            Check(error.Message.EndsWith("Сброс кэша DNS не осуществлён.", StringComparison.Ordinal), "DNS failure is reported separately");
            var mismatch = TenantHostsSettings.Apply(path, TestAddress, "PAVEL", () => true, (host, address) => false, null);
            Check(mismatch.ExitCode != 0 && mismatch.Message.Contains(TenantHostsSettings.AddressUnconfirmed), "Wrong resolution is reported separately");
            Check(Directory.GetFiles(folder, "*.tmp").Length == 0, "No temporary files survive");

            string name;
            Check(!TenantHostsSettings.TryNormalizeName("SERVER # injected", out name), "Host syntax rejects inline directives");
            Check(TenantHostsSettings.TryNormalizeName(" pavel.local. ", out name) && name == "pavel.local", "FQDNs are accepted");
            try
            {
                ManagerSystemActions.Execute(TenantHostsSettings.Action, "192.0.2.98\tPAVEL", path, null);
                throw new Exception("Privileged action accepted a caller-selected file");
            }
            catch (InvalidDataException) { checks++; }
        }

        private static async Task VerifyDiscovery()
        {
            using (var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var endpoint = (IPEndPoint)socket.Client.LocalEndPoint;
                var query = TenantHostsSettings.QueryServer(IPAddress.Loopback, CancellationToken.None, endpoint.Port);
                var receive = socket.ReceiveAsync();
                Check(await Task.WhenAny(receive, Task.Delay(2500)) == receive, "The probe reached only the test endpoint");
                var request = await receive;
                Check(request.Buffer.SequenceEqual(new byte[] { 3 }), "The probe used directed SQL discovery");
                var body = Encoding.ASCII.GetBytes("ServerName;PAVEL;InstanceName;SQLEXPRESS;;");
                var reply = new byte[3 + body.Length];
                reply[0] = 5;
                reply[1] = (byte)body.Length;
                Buffer.BlockCopy(body, 0, reply, 3, body.Length);
                await socket.SendAsync(reply, reply.Length, request.RemoteEndPoint);
                Check((await query).SequenceEqual(new[] { "PAVEL" }), "The name is taken from the actual reply");
                Check((await TenantHostsSettings.QueryServer(IPAddress.Loopback, CancellationToken.None, endpoint.Port)).Length == 0,
                    "A silent endpoint does not confirm the requested server");
            }
        }

        private static async Task WaitFor(Func<bool> done)
        {
            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (!done() && DateTime.UtcNow < deadline) await Task.Delay(20);
            Check(done(), "The UI reached the expected state");
        }

        private sealed class Packages : BarsPackagesForm
        {
            internal Packages(bool services, string folder) : base(services, folder) { }
        }

        private static System.Collections.Generic.IEnumerable<Control> ControlsUnder(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (Control nested in ControlsUnder(child)) yield return nested;
            }
        }

        private static async Task VerifyUi(string folder)
        {
            foreach (bool dark in new[] { false, true })
            {
                var colors = ThemePalette.Create(dark);
                using (var form = new TenantHostsDialog(colors, null,
                    (ip, token) => Task.FromResult(new[] { "PAVEL" }),
                    (ip, name) => Task.FromResult(new LibraryInstallResult { ExitCode = 0, State = LibraryState.Installed,
                        Message = "Сетевая запись " + ip + " " + name + " внесена.\r\nСброс кэша DNS осуществлён." })))
                {
                    form.Show();
                    var controls = ControlsUnder(form).ToArray();
                    var input = controls.OfType<Ipv4Input>().Single();
                    var name = controls.OfType<BrandTextBox>().Single();
                    var check = controls.OfType<BrandButton>().Single(button => button.Text == "Проверить");
                    var save = controls.OfType<BrandButton>().Single(button => button.Text == "Сохранить");
                    var status = controls.OfType<Label>().Single(label => label.AccessibleName == "Результат проверки");
                    Check(!check.Enabled && !save.Enabled, "Empty input cannot send a probe or save");
                    input.Text = "192.0.2.98";
                    name.Text = "OTHER";
                    check.PerformClick();
                    await WaitFor(() => status.Text.StartsWith("Сервер не обнаружен.", StringComparison.Ordinal));
                    Check(status.ForeColor.ToArgb() == colors.Danger.ToArgb(), "Mismatched server name is red");
                    name.Text = "PAVEL";
                    check.PerformClick();
                    await WaitFor(() => status.Text == "Сервер обнаружен.");
                    Check(status.ForeColor.ToArgb() == colors.Good.ToArgb(), "Verified server name is green");
                    save.PerformClick();
                    await WaitFor(() => status.Text.EndsWith("Сброс кэша DNS осуществлён.", StringComparison.Ordinal));
                    Check(status.Text.All(ch => ch != '…') && status.BackColor == form.BackColor, "Status uses periods and no separate background");
                    form.Close();
                }
                using (var programs = new Packages(false, folder))
                using (var services = new Packages(true, folder))
                using (var settings = new InitialSystemSettingsForm(previewMode: true))
                {
                    const string caption = "Подключение по Wi-Fi";
                    Check(!new Form[] { programs, services }.SelectMany(ControlsUnder).Any(control =>
                        control.Text == caption || control.Text == TenantHostsDialog.CaptionText),
                        "The hosts action no longer appears in either package module");
                    settings.SetTheme(dark, false);
                    settings.Show();
                    var access = ControlsUnder(settings).OfType<BrandButton>().Single(button => button.Text == caption);
                    Check(access.Enabled, "The hosts action is available from system settings");
                    bool opened = false;
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    using (var timer = new System.Windows.Forms.Timer { Interval = 50 })
                    {
                        timer.Tick += delegate
                        {
                            var dialog = Application.OpenForms.OfType<TenantHostsDialog>().SingleOrDefault(form => form.Visible);
                            if (dialog == null)
                            {
                                if (DateTime.UtcNow >= deadline) settings.Close();
                                return;
                            }
                            opened = dialog.Owner == settings && dialog.BackColor == settings.BackColor;
                            dialog.Close();
                        };
                        timer.Start();
                        access.PerformClick();
                    }
                    Check(opened && settings.Enabled, "The Wi-Fi dialog opens from settings with the matching theme");
                    settings.Close();
                }
            }
        }

        [STAThread]
        private static int Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string folder = Path.Combine(Path.GetTempPath(), "bars-tenant-hosts-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            int exit = 1;
            try
            {
                VerifyFile(folder);
                VerifyDiscovery().GetAwaiter().GetResult();
                using (var harness = new Form())
                {
                    harness.Shown += async delegate
                    {
                        try { await VerifyUi(folder); exit = 0; }
                        catch (Exception error) { Console.Error.WriteLine(error); }
                        finally { harness.Close(); }
                    };
                    Application.Run(harness);
                }
                if (exit == 0) Console.WriteLine("PASS: " + checks + " hosts checks. Test files and loopback only; Windows settings were not changed.");
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { foreach (string file in Directory.GetFiles(folder)) File.Delete(file); Directory.Delete(folder); }
            return exit;
        }
    }
}
