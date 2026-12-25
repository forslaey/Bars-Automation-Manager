using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Collections.Generic;
namespace ServiceTool
{
    internal static class SberbankRegistrationTests
    {
        static void Check(bool value, string text) { if (!value) throw new Exception(text); }
        static byte[] Image(ushort machine, bool dll = true)
        {
            var bytes = new byte[256];
            using (var stream = new MemoryStream(bytes))
            using (var writer = new BinaryWriter(stream))
            { writer.Write((ushort)0x5a4d); stream.Position = 60; writer.Write(64); stream.Position = 64;
              writer.Write((uint)0x4550); writer.Write(machine); stream.Position = 86; writer.Write((ushort)(dll ? 0x2000 : 0)); }
            return bytes;
        }
        static IEnumerable<Control> Controls(Control root)
        { foreach (Control child in root.Controls) { yield return child; foreach (var nested in Controls(child)) yield return nested; } }
        [STAThread] static int Main(string[] args)
        {
            try
            {
                if (args.Length == 3 && args[0] == "--library-worker") return LibrarySession.RunWorker(args);
                if (args.Length == 2 && args[0] == "--vm")
                {
                    Check(Environment.MachineName == "BARS-LAB-10", "Dedicated lab only");
                    var root = args[1];
                    for (int pass = 0; pass < 2; pass++)
                    {
                        LibraryInstallResult result;
                        if (pass == 0)
                            using (var session = LibrarySession.Start())
                                result = session.ExecuteSystem(SberbankRegistration.Action, "", root, Console.WriteLine);
                        else result = SberbankRegistration.Run(root, Console.WriteLine);
                        Check(result.ExitCode == 0, "Registration and repeat");
                        foreach (var name in SberbankRegistration.Names)
                            Check(SberbankRegistration.RegisteredClasses(Path.Combine(root, name), false) > 0, "Real COM path verified");
                    }
                    string missing = Path.Combine(root, "missing-pair"); Directory.CreateDirectory(missing);
                    File.Copy(Path.Combine(root, "sbrf.dll"), Path.Combine(missing, "sbrf.dll"), true);
                    bool rejected = false;
                    try { SberbankRegistration.Run(missing, Console.WriteLine); }
                    catch (FileNotFoundException) { rejected = true; }
                    Check(rejected && SberbankRegistration.RegisteredClasses(Path.Combine(missing, "sbrf.dll"), false) == 0,
                        "Missing second DLL prevents first registration");
                    Console.WriteLine("PASS real DLL registration, repeat, COM paths and missing-pair preflight");
                    return 0;
                }
                Check(!SberbankRegistration.Is64Bit(new MemoryStream(Image(0x14c))), "x86 PE");
                Check(SberbankRegistration.Is64Bit(new MemoryStream(Image(0x8664))), "x64 PE");
                foreach (var bytes in new[] { new byte[10], Image(0x14c, false), Image(0xaa64) })
                { bool rejected = false; try { SberbankRegistration.Is64Bit(new MemoryStream(bytes)); } catch (InvalidDataException) { rejected = true; } Check(rejected, "Invalid image rejected"); }
                Check(ManagerSystemActions.Known(SberbankRegistration.Action) && !ManagerSystemActions.IsReadOnly(SberbankRegistration.Action, ""), "Elevated write action");
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                foreach (bool dark in new[] { true, false })
                using (var form = new InitialSystemSettingsForm(true))
                {
                    form.SetTheme(dark, false); form.Show(); Application.DoEvents();
                    var buttons = Controls(form).OfType<BrandButton>().ToArray();
                    var bank = buttons.Single(x => x.Text == "Библиотеки Сбербанка");
                    var wifi = buttons.Single(x => x.Text == "Подключение по Wi-Fi");
                    Check(bank.Parent == wifi.Parent && bank.Top == wifi.Top && bank.Height == wifi.Height && bank.Width >= 150,
                        "New action uses the existing footer geometry");
                    Check(!form.MaximizeBox, "Fixed window");
                    using (var image = new Bitmap(form.Width, form.Height))
                    { form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size)); image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "sberbank-dark.png" : "sberbank-light.png")); }
                    form.Close();
                }
                Console.WriteLine("PASS PE selection, invalid files, elevated dispatch and both UI themes; no host registration"); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
