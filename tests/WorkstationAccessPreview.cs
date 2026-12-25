using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace ServiceTool
{
    // Interactive UI review only. The existing profile is never replaced.
    internal static class WorkstationAccessPreview
    {
        private static void Mark(string value)
        { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "live-ui-state.txt"), DateTime.Now.ToString("HH:mm:ss") + " " + value + Environment.NewLine); }
        [STAThread] private static int Main(string[] args)
        {
            string request = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "live.request");
            bool live = (args.Length == 1 && args[0] == "--live") || File.Exists(request);
            if (!live)
            { Console.WriteLine("SKIP interactive preview; launch with --live"); return 0; }
            if (File.Exists(request)) File.Delete(request);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "live-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Mark("live started");
                var control = WorkstationAuthorization.Find(WorkstationMasterPassword.SavedControlPath());
                Mark(control == null ? "control file selection required" : "signed control available");
                using (var activation = new EventWaitHandle(false, EventResetMode.AutoReset))
                using (var keys = new WindowActionKeyFilter())
                using (var prompt = new WorkstationPasswordDialog(ThemePalette.Create(ThemePreference.LoadDark()),
                    requireAccess: true, storage: Path.Combine(root, "preview-profile.bin"), control: control))
                {
                    WindowPlacement.Center(prompt, Screen.FromPoint(Cursor.Position).WorkingArea);
                    prompt.Shown += delegate { Mark("access window shown"); };
                    var result = StartupPasswordPrompt.Show(prompt, activation);
                    Mark("access window result " + result);
                    if (result != DialogResult.OK) return 0;
                }
                using (var context = new ManagerApplicationContext(() => { var hub = new ManagerHub(); hub.Shown += delegate { Mark("launcher shown"); }; return hub; }))
                using (var keys = new WindowActionKeyFilter()) Application.Run(context);
                return 0;
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
