using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class RemoteAndNotificationsTests
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string root = Path.Combine(Path.GetTempPath(), "bars-reset-fixture-" + Guid.NewGuid().ToString("N"));
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                CheckReset(root);
                var publisher = SoftwareCatalog.Find("anydesk").Publisher;
                Check(SoftwareTrust.MatchesPublisher("philandro Software GmbH", publisher, true), "Legacy client allowed as upgrade target");
                Check(!SoftwareTrust.MatchesPublisher("philandro Software GmbH", publisher, false), "New installer still requires current signer");
                Check(!SoftwareTrust.MatchesPublisher("Other Software GmbH", publisher, true), "Unknown publishers rejected");
                Check(SoftwareTrust.MatchesPublisher(publisher, publisher, true), "Current signer allowed as upgrade target");
                CheckControls();
                CheckSoundResources();
                CheckTweaker(root, args.FirstOrDefault());
                Console.WriteLine("PASS: AnyDesk backup and rollback, reset UI, three WAV resources, portable archive and catalog.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private static void CheckReset(string root)
        {
            string common = Path.Combine(root, "ProgramData"), roaming = Path.Combine(root, "Roaming");
            foreach (string folder in new[] { common, roaming }) Directory.CreateDirectory(Path.Combine(folder, "AnyDesk"));
            string machineConfig = Path.Combine(common, "AnyDesk", "service.conf");
            string userConfig = Path.Combine(roaming, "AnyDesk", "service.conf");
            string userSettings = Path.Combine(roaming, "AnyDesk", "user.conf");
            File.WriteAllText(machineConfig, "test machine identity");
            File.WriteAllText(userConfig, "test roaming identity");
            File.WriteAllText(userSettings, "other configuration");
            var profiles = AnyDeskProfileReset.Profiles(common, roaming);
            Check(profiles.SequenceEqual(new[] { machineConfig, userConfig }), "Only the two expected service.conf paths");
            using (var locked = File.Open(userConfig, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { AnyDeskProfileReset.BackUpProfiles(profiles, _ => { }); throw new InvalidOperationException("Locked profile moved"); }
                catch (IOException) { }
                Check(File.ReadAllText(machineConfig) == "test machine identity", "First profile is restored if the second fails");
            }
            var backups = AnyDeskProfileReset.BackUpProfiles(profiles, _ => { });
            Check(backups.Length == 2 && !File.Exists(machineConfig) && !File.Exists(userConfig), "Both active profiles moved");
            Check(File.ReadAllText(backups[0]) == "test machine identity" && File.ReadAllText(backups[1]) == "test roaming identity",
                "Backups preserve contents");
            Check(File.ReadAllText(userSettings) == "other configuration" && AnyDeskProfileReset.Profiles(common, roaming).Length == 0,
                "Unrelated configuration preserved and rerun has no active profile to change");
            Check(ManagerSystemActions.Known("anydesk-reset-profile") && !ManagerSystemActions.IsReadOnly("anydesk-reset-profile", ""),
                "Reset is recognized as a mutating operation");
        }

        private static void CheckControls()
        {
            foreach (bool dark in new[] { false, true })
            using (var anyDesk = new SoftwareRemoteDialog(ThemePalette.Create(dark), null, "anydesk", true))
            using (var installer = new SoftwareRemoteDialog(ThemePalette.Create(dark), null, "anydesk"))
            using (var ruDesktop = new SoftwareRemoteDialog(ThemePalette.Create(dark), null, "rudesktop", true))
            {
                var reset = FindControl(anyDesk);
                Check(reset != null && reset.Enabled && reset.DialogResult == DialogResult.Retry, "Separate reset action independent of input");
                Check(FindControl(installer) != null && !FindControl(installer).Enabled && FindControl(ruDesktop) == null,
                    "Reset remains visible but disabled without installed AnyDesk and is absent for RuDesktop");
                Check(AnyDeskProfileReset.Warning.Contains("ID клиента AnyDesk изменится") &&
                    AnyDeskProfileReset.Warning.Contains("сеанс прервётся"), "Confirmation mentions ID and session");
            }
        }

        private static BrandButton FindControl(Control parent)
        {
            var button = parent as BrandButton;
            if (button != null && button.Text == AnyDeskProfileReset.Caption) return button;
            return parent.Controls.Cast<Control>().Select(FindControl).FirstOrDefault(candidate => candidate != null);
        }

        private static void CheckSoundResources()
        {
            foreach (var sound in new[] { NotificationSound.Completed, NotificationSound.Error, NotificationSound.Attention })
            using (var wav = typeof(NotificationSounds).Assembly.GetManifestResourceStream("BARS.Sound." + sound + ".wav"))
            {
                Check(wav != null && wav.Length > 44, "Packaged wave " + sound);
                using (var input = new BinaryReader(wav))
                {
                    Check(new string(input.ReadChars(4)) == "RIFF", "RIFF signature");
                    input.ReadInt32();
                    Check(new string(input.ReadChars(4)) == "WAVE", "WAVE signature");
                }
            }
        }

        private static void CheckTweaker(string root, string sample, string providedPassword = null)
        {
            Check(SoftwareCatalog.FindServicePackage(Win10Tweaker.Archive).Id == Win10Tweaker.Id &&
                SoftwareCatalog.PackageId(Win10Tweaker.Archive) == null, "Tweaker is in the additional catalog only");
            var trusted = new BundleRemoteFile { Path = "/_soft/_Soft/" + Win10Tweaker.Archive, Sha256 = Win10Tweaker.ArchiveHash };
            var accepted = ServiceSoftwareSource.Packages(new[] { trusted }, _ => { }).Single();
            Check(accepted.Id == Win10Tweaker.Id && accepted.Version == Win10Tweaker.Version && accepted.Architecture == "x86",
                "Cloud exact version and architecture");
            var old = Win10Tweaker.IdentifyInstalled(Win10Tweaker.Executable, Win10Tweaker.PreviousPayloadHash);
            Check(old.State == LibraryState.Installed && SoftwareMaintenance.CanInstall(old, accepted),
                "The approved previous executable can be replaced even when both builds report version 20.7.");
            trusted.Sha256 = new string('0', 64);
            Check(ServiceSoftwareSource.Packages(new[] { trusted }, _ => { }).Length == 0, "Cloud archive with changed bytes is excluded");
            if (String.IsNullOrEmpty(sample)) sample = Environment.GetEnvironmentVariable("BARS_TWEAKER_TEST_ARCHIVE");
            if (String.IsNullOrEmpty(sample)) return;
            string archivePassword = providedPassword;
            if (archivePassword == null)
            {
                string keyFile = Environment.GetEnvironmentVariable("BARS_TWEAKER_TEST_PASSWORD_FILE");
                if (String.IsNullOrEmpty(keyFile)) throw new InvalidOperationException("The optional archive fixture requires its local key file.");
                archivePassword = File.ReadAllText(keyFile).TrimEnd('\r', '\n');
            }
            var package = Win10Tweaker.Describe(sample, "Тестовый комплект");
            string target = Path.Combine(root, Win10Tweaker.Executable);
            Check(Win10Tweaker.Deploy(package, target, () => false, archivePassword).ExitCode == 0 && File.Exists(target), "Actual archive extracts without executing");
            string desktop = Path.Combine(root, "Desktop");
            Directory.CreateDirectory(desktop);
            var installed = Win10Tweaker.IdentifyInstalled(target, SoftwareCatalog.Hash(target));
            Check(installed.State == LibraryState.Installed && !SoftwareMaintenance.CanInstall(installed, package),
                "The newly deployed executable is recognized and does not request another upgrade.");
            string link = Path.Combine(desktop, Win10Tweaker.Name + ".lnk");
            Check(SoftwareManagerForm.CreateServiceShortcut(installed, desktop) && File.Exists(link), "Desktop shortcut generated");
            object shell = null, shortcut = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
                string destination = Convert.ToString(shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null));
                string icon = Convert.ToString(shortcut.GetType().InvokeMember("IconLocation", BindingFlags.GetProperty, null, shortcut, null));
                Check(String.Equals(destination, target, StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(icon, target + ",0", StringComparison.OrdinalIgnoreCase), "Shortcut target and icon come from the deployed executable.");
            }
            finally
            {
                if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
            Check(Win10Tweaker.Deploy(package, target, () => false, archivePassword).ExitCode == 0, "Reusing identical portable executable");
            File.WriteAllText(target, "different local file");
            try { Win10Tweaker.Deploy(package, target, () => false, archivePassword); throw new InvalidOperationException("Different file overwritten"); }
            catch (IOException) { }
            Check(File.ReadAllText(target) == "different local file", "Unrelated file is left intact");
        }

        private static void Check(bool state, string description)
        {
            if (!state) throw new InvalidOperationException(description);
        }
    }
}

