using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class UpdateUiRegressionTests
    {
        private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;

        [STAThread]
        private static int Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            CheckUpdateResponse(new[] { 403 });
            CheckUpdateResponse(new[] { 429 }, closeOwner: true);
            CheckUpdateResponse(new[] { 503 }, manual: true);
            CheckUpdateResponse(new[] { 404, 503 });
            CheckUpdateResponse(new[] { 404, 200 });
            using (var client = (WebClient)Activator.CreateInstance(
                typeof(ManagerUpdates).GetNestedType("Client", BindingFlags.NonPublic), true))
                Check(client.Encoding.CodePage == Encoding.UTF8.CodePage, "GitHub release text uses UTF-8");

            foreach (bool dark in new[] { true, false })
            {
                var palette = ThemePalette.Create(dark);
                using (var owner = new Form { ClientSize = new Size(540, 300), BackColor = palette.Canvas })
                using (var label = new InheritedThemeLabel { Text = "Журнал загрузки комплекта", BackColor = palette.Canvas,
                    ForeColor = palette.Muted, TextAlign = ContentAlignment.MiddleLeft, Width = 260, Height = 30 })
                {
                    owner.Controls.Add(label);
                    owner.Show();
                    Console.WriteLine("Owner shown " + dark); Console.Out.Flush();
                    object asset = Activator.CreateInstance(
                        typeof(ManagerUpdates).GetNestedType("Asset", BindingFlags.NonPublic), true);
                    Check((bool)typeof(ManagerUpdates).GetMethod("ShowToast", Hidden).Invoke(null,
                        new[] { (object)owner, new Version(1, 11, 89), asset }), "Toast opens");
                    using (var toast = (Form)typeof(ManagerUpdates).GetField("toast", Hidden).GetValue(null))
                    {
                        Console.WriteLine("Toast shown " + dark); Console.Out.Flush();
                        Application.DoEvents();
                        Console.WriteLine("Toast pumped " + dark); Console.Out.Flush();
                        var link = toast.Controls.OfType<LinkLabel>().Single();
                        Check(link.Text == "Что нового?" && link.Height >= link.Font.Height * 2,
                            "Release link has room for both words");
                        using (var bitmap = new Bitmap(toast.Width, toast.Height))
                        {
                            toast.DrawToBitmap(bitmap, toast.ClientRectangle);
                            foreach (var button in toast.Controls.OfType<BrandButton>())
                            {
                                Color corner = bitmap.GetPixel(button.Left, button.Top);
                                Color above = bitmap.GetPixel(button.Left, button.Top - 1);
                                Check(Math.Abs(corner.R - above.R) <= 5 && Math.Abs(corner.G - above.G) <= 5 &&
                                    Math.Abs(corner.B - above.B) <= 5, "Rounded button corners match the toast gradient");
                            }
                            bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-toast-" + dark + ".png"));
                            Console.WriteLine("Toast captured " + dark); Console.Out.Flush();
                        }
                    }
                    using (var before = new Bitmap(label.Width, label.Height))
                    using (var during = new Bitmap(label.Width, label.Height))
                    using (var dialog = new Form())
                    {
                        Console.WriteLine("Checking modal text: dark=" + dark); Console.Out.Flush();
                        label.DrawToBitmap(before, label.ClientRectangle);
                        bool ownerLocked = false;
                        dialog.Shown += delegate
                        {
                            ownerLocked = !IsWindowEnabled(owner.Handle);
                            label.DrawToBitmap(during, label.ClientRectangle);
                            dialog.Close();
                        };
                        ScopedDialogs.Show(owner, dialog);
                        Check(ownerLocked, "The modal dialog locks its owner");
                        for (int y = 0; y < before.Height; y++)
                            for (int x = 0; x < before.Width; x++)
                                Check(before.GetPixel(x, y) == during.GetPixel(x, y), "Informational text retains its palette");
                    }
                }
            }
            Console.WriteLine("PASS: UTF-8, update toast in both themes and modal owner text");
            return 0;
        }

        private static void CheckUpdateResponse(int[] codes, bool closeOwner = false, bool manual = false)
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-regression-" + Guid.NewGuid().ToString("N"));
            var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            try
            {
                string address = "http://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port + "/releases";
                var requests = Task.Run(() =>
                {
                    for (int i = 0; i < codes.Length; i++)
                    using (var socket = server.AcceptTcpClient())
                    using (var stream = socket.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.ASCII))
                    {
                        socket.ReceiveTimeout = 4000;
                        string request = reader.ReadLine();
                        Check(request.StartsWith(i == 0 ? "GET /releases/latest " : "GET /releases?per_page=20 ",
                            StringComparison.Ordinal), "Uses fallback only after a missing latest release.");
                        while (!String.IsNullOrEmpty(reader.ReadLine())) { }
                        byte[] body = Encoding.UTF8.GetBytes(codes[i] == 200 ? "[]" : "{}");
                        byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + codes[i] + " Fixture\r\n" +
                            "Content-Type: application/json\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
                        stream.Write(header, 0, header.Length);
                        stream.Write(body, 0, body.Length);
                    }
                });
                using (var log = ApplicationJournal.Start("update-fixture", root))
                using (var owner = new Form())
                using (var dismiss = new Timer { Interval = 30 })
                {
                    string message = null;
                    dismiss.Tick += delegate
                    {
                        var dialog = owner.OwnedForms.OfType<BrandMessageDialog>().FirstOrDefault();
                        if (dialog == null) return;
                        message = dialog.Controls.Cast<Control>().SelectMany(Children).OfType<JournalTextBox>()
                            .Select(text => text.Text).FirstOrDefault();
                        dialog.Close();
                    };
                    owner.Show();
                    if (manual) dismiss.Start();
                    ManagerUpdates.Check(owner, manual, address);
                    if (closeOwner) owner.Close();
                    var elapsed = Stopwatch.StartNew();
                    while (ManagerUpdates.CheckInProgress && elapsed.Elapsed < TimeSpan.FromSeconds(8))
                    {
                        Application.DoEvents();
                        System.Threading.Thread.Sleep(10);
                    }
                    Check(!ManagerUpdates.CheckInProgress, "The updater clears its busy state.");
                    Check(requests.Wait(1500), "All expected local HTTP requests were sent.");
                    log.Flush();
                    string debug = log.ReadFile(log.FileFor("Обновление программы", true, DateTime.Now));
                    int code = codes.Last();
                    Check(code == 200 ? debug.Contains("update.check.current") :
                        debug.Contains("update.check.network") && debug.Contains("HTTP=" + code),
                        "The updater handles the final HTTP status: " + code);
                    if (manual)
                        Check(message != null && message.Contains("Сервер обновлений не смог выполнить проверку."),
                            "Manual check shows a normal server error; no JIT dialog.");
                }
            }
            finally { server.Stop(); }
        }

        private static System.Collections.Generic.IEnumerable<Control> Children(Control parent)
        {
            yield return parent;
            foreach (Control child in parent.Controls)
                foreach (Control control in Children(child)) yield return control;
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr handle);

        private static void Check(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException(message);
        }
    }
}
