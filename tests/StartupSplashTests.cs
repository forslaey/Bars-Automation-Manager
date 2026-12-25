using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class StartupSplashTests
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string caption);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect bounds);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var workingArea = Screen.FromPoint(Cursor.Position).WorkingArea;
                CheckThemePreference();
                foreach (bool dark in new[] { false, true }) CheckSlowScanDoesNotHoldLauncher(workingArea, dark);
                CheckArtwork();
                foreach (bool dark in new[] { false, true }) CheckLifecycle(workingArea, dark);
                VerifyScanAtStartup(workingArea);
                Console.WriteLine("PASS: theme persistence, clockwise splash at 100/125/150/200%, continuity, scan caption and startup handoff.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static void VerifyScanAtStartup(Rectangle workingArea)
        {
            var original = new[] { "--services", @"C:\Папка Барса\касса.exe", "" };
            string relaunch = null;
            Check(Program.TryStartElevated(original, value => relaunch = value) &&
                Program.DecodeStartupArguments(relaunch.Split(' ').Skip(1)).SequenceEqual(original),
                "Startup elevation preserves arguments including spaces, Unicode and empty values");
            int requests = 0;
            Check(!Program.TryStartElevated(original, _ => { requests++; throw new System.ComponentModel.Win32Exception(1223); }) &&
                requests == 1, "UAC cancellation falls back without a second request");
            Check(StartupSplash.ScanCaption == "СКАНИРОВАНИЕ СИСТЕМЫ", "The splash uses the approved one-line caption");
            foreach (bool dark in new[] { false, true })
            foreach (int dpi in new[] { 96, 120, 144, 192 })
            using (var artwork = StartupSplash.Render(StartupSplash.ArtworkSize(dpi, workingArea), dark, .2F, scanSettings: true))
            {
                int ink = 0, softened = 0;
                int leftmost = StartupSplash.LogicalWidth, rightmost = 0;
                int firstLine = StartupSplash.LogicalHeight, lastLine = 0;
                for (int x = 16; x < 550; x++)
                    for (int y = 135; y < 166; y++)
                    {
                        var pixel = Sample(artwork, x, y);
                        if (x > 145 && x < 415 && (dark ? pixel.G > 130 && pixel.G < 200 : pixel.R >= 80 && pixel.R < 190))
                            softened++;
                        if (dark ? pixel.G > 164 : pixel.R < 100)
                        {
                            ink++;
                            leftmost = Math.Min(leftmost, x);
                            rightmost = Math.Max(rightmost, x);
                            firstLine = Math.Min(firstLine, y);
                            lastLine = Math.Max(lastLine, y);
                        }
                    }
                Check(ink > 300 && Math.Abs(leftmost + rightmost - StartupSplash.LogicalWidth) <= 3,
                    "Scan caption is horizontally centered at " + dpi + ": " + leftmost + "–" + rightmost);
                Check(lastLine - firstLine >= 10 && Math.Abs((firstLine + lastLine) / 2F - 151F) <= 1.5F &&
                    softened > 40, "Scan caption has antialiased glyphs centered at the intended height at " +
                    dpi + ": " + firstLine + "–" + lastLine + ", softened pixels " + softened);
                var leftRule = Sample(artwork, 80, 151);
                var rightRule = Sample(artwork, StartupSplash.LogicalWidth - 80, 151);
                var field = Sample(artwork, 80, 146);
                Check(leftRule.ToArgb() == rightRule.ToArgb() && Math.Abs(leftRule.G - field.G) >= 18 &&
                    Sample(artwork, leftmost - 6, 151).ToArgb() == field.ToArgb(),
                    "The matching rules share the caption midpoint and stop before the lettering at " + dpi);
                var lowerBackground = Sample(artwork, 535, 169);
                Check(dark ? lowerBackground.GetBrightness() < .25F : lowerBackground.ToArgb() == Color.White.ToArgb(),
                    "The larger lower margin stays clear beneath the scan caption");
                if (dpi == 96)
                    artwork.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "scan-splash-dark.png" : "scan-splash-light.png"));
            }
        }

        private static void CheckSlowScanDoesNotHoldLauncher(Rectangle workingArea, bool dark)
        {
            using (var gate = new ManualResetEventSlim())
            using (var splash = new StartupSplash(workingArea, dark, scanSettings: true))
            {
                WaitFor(IsVisible, 3500, "Startup scan splash is visible");
                var scan = StartupSettingsSnapshot.Start(group =>
                {
                    if (group == "folders") gate.Wait();
                    return new LibraryInstallResult { ExitCode = 0, Message = group };
                });
                try
                {
                    using (var context = new ManagerApplicationContext(() => new Form(), beforeShow: splash.DismissForWindow))
                    {
                        Check(context.CurrentWindow.Visible && !scan.IsCompleted,
                            "Launcher is visible before a blocked scan completes");
                        WaitFor(() => !IsVisible(), 1500, "Splash is dismissed during the pending scan");
                        string detail;
                        WaitFor(() => StartupSettingsSnapshot.Partial(scan, out detail) != null, 3000,
                            "Completed startup group is available while folder scanning is pending");
                        gate.Set();
                        Check(scan.GetAwaiter().GetResult().Folders.Message == "folders",
                            "The same task delivers the second result after the launcher is shown");
                        context.CurrentWindow.Close();
                    }
                }
                finally
                {
                    gate.Set();
                    scan.GetAwaiter().GetResult();
                }
            }
        }

        private static void CheckThemePreference()
        {
            string path = Path.Combine(Path.GetTempPath(), "bars-theme-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                Check(ThemePreference.LoadDark(path), "A new profile starts with the dark theme");
                File.WriteAllText(path, "dark");
                Check(ThemePreference.LoadDark(path), "A subsequent launch reads the saved dark theme");
                File.WriteAllText(path, "light");
                Check(!ThemePreference.LoadDark(path), "Switching back to light is picked up on the next launch");
            }
            finally { File.Delete(path); }
        }

        private static void CheckArtwork()
        {
            var area = new Rectangle(-1024, 36, 1024, 732);
            foreach (int dpi in new[] { 96, 120, 144, 192 })
            foreach (bool dark in new[] { false, true })
            {
                Size size = StartupSplash.ArtworkSize(dpi, area);
                var bounds = WindowPlacement.CenterBounds(new Rectangle(Point.Empty, size), area);
                float scale = Math.Min(dpi / 96F, area.Width / (float)StartupSplash.LogicalWidth);
                Check(size.Width == (int)Math.Round(560 * scale) && size.Height == (int)Math.Round(182 * scale) && area.Contains(bounds),
                    "Wide artwork, DPI and work-area sizing");
                Check(Math.Abs(2 * bounds.Left + size.Width - (area.Left + area.Right)) <= 1, "Negative-coordinate monitor center");
                using (var logo = StartupSplash.Render(size, dark, .2F))
                {
                    Check(logo.GetPixel(0, 0).A == 0 && logo.GetPixel(size.Width - 1, size.Height - 1).A == 0, "Transparent corners");
                    Check(logo.GetPixel(size.Width / 2, size.Height / 2).A > 220, "Visible artwork");
                    var background = Sample(logo, 280, 13);
                    Check(dark ? background.GetBrightness() < .25F : background == Color.FromArgb(255, 255, 255, 255),
                        "Background follows the selected theme");
                    var edge = Sample(logo, 280, 4);
                    Check(edge.A > 160 && (dark ? edge.G > edge.R && edge.B > edge.R : edge.R > edge.G + 50 && edge.R > edge.B + 50),
                        "Visible turquoise highlight in dark theme, red highlight in light theme");
                    if (dpi == 144 && Environment.GetEnvironmentVariable("BARS_CAPTURE_SPLASH_PREVIEW") == "1")
                        logo.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "splash-dark.png" : "splash-light.png"), ImageFormat.Png);
                }
                CheckMotion(size, dark);
                if (!dark) CheckRubyCorner(size, dpi);
            }
            Check(StartupSplash.ArtworkSize(192, new Rectangle(0, 0, 160, 100)) == new Size(160, 52), "Constrained viewport");
        }

        private static void CheckRubyCorner(Size size, int dpi)
        {
            using (var frame = StartupSplash.Render(size, false, .393F))
            {
                foreach (var point in new[] { new Point(530, 4), new Point(542, 4), new Point(551, 9),
                    new Point(555, 16), new Point(556, 24), new Point(556, 35) })
                {
                    var pixel = Sample(frame, point.X, point.Y);
                    Check(pixel.A > 190 && pixel.R > pixel.G + 65 && pixel.R > pixel.B + 55,
                        "A continuous ruby stroke crosses the upper-right corner at " + dpi + "%-scaled display");
                }
                if (dpi == 144 && Environment.GetEnvironmentVariable("BARS_CAPTURE_SPLASH_PREVIEW") == "1")
                    frame.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "splash-ruby-corner.png"), ImageFormat.Png);
            }
        }

        private static void CheckMotion(Size size, bool dark)
        {
            var phases = new[] { .2F, .45F, .7F, .95F };
            var edges = new[] { new Point(280, 4), new Point(556, 90), new Point(282, 178), new Point(4, 94) };
            for (int i = 0; i < phases.Length; i++)
            using (var active = StartupSplash.Render(size, dark, phases[i]))
            using (var opposite = StartupSplash.Render(size, dark, phases[(i + 2) % phases.Length]))
            {
                var location = edges[i];
                var bright = Sample(active, location.X, location.Y);
                var inactive = Sample(opposite, location.X, location.Y);
                Check(inactive.G > inactive.R && inactive.B > inactive.R, "The underlying outline remains turquoise");
                Check(Math.Abs(bright.G - inactive.G) > 24 && Math.Abs(bright.B - inactive.B) > 22,
                    "Highlight advances clockwise along edge " + i);
            }
            using (var before = StartupSplash.Render(size, dark, .999F))
            using (var after = StartupSplash.Render(size, dark, .001F))
            {
                var a = Sample(before, 4, 22);
                var b = Sample(after, 4, 22);
                Check(Math.Abs(a.G - b.G) < 12 && Math.Abs(a.B - b.B) < 12, "Lap boundary blends continuously");
            }
        }

        private static Color Sample(Bitmap image, int x, int y)
        {
            return image.GetPixel((int)Math.Round(x * image.Width / (double)StartupSplash.LogicalWidth),
                (int)Math.Round(y * image.Height / (double)StartupSplash.LogicalHeight));
        }

        private static void CheckLifecycle(Rectangle workingArea, bool dark)
        {
            using (var splash = new StartupSplash(workingArea, dark))
            {
                WaitFor(IsVisible, 3500, "Quick startup still displays a splash");
                var visible = Stopwatch.StartNew();
                using (var context = new ManagerApplicationContext(() => new Form(),
                    beforeShow: splash.Dispose))
                {
                    Check(context.CurrentWindow.Visible && !IsVisible() && visible.ElapsedMilliseconds >= 1475,
                        "Ordinary disposal preserves the splash duration for a blocking startup prompt");
                    context.CurrentWindow.Close();
                }
            }

            IntPtr foreground = GetForegroundWindow();
            using (new StartupSplash(workingArea, dark))
            {
                WaitFor(IsVisible, 3500, "Slow startup displays the layered splash");
                IntPtr hwnd = FindWindow(null, StartupSplash.WindowCaption);
                const int extendedStyle = -20, styles = 0x080800A0;
                Check((GetWindowLong(hwnd, extendedStyle) & styles) == styles, "Layered, click-through, no activation or taskbar window");
                Check(GetForegroundWindow() == foreground, "Opening the splash preserves focus");
                NativeRect bounds;
                Check(GetWindowRect(hwnd, out bounds) &&
                    Math.Abs(bounds.Left + bounds.Right - workingArea.Left - workingArea.Right) <= 1 &&
                    Math.Abs(bounds.Top + bounds.Bottom - workingArea.Top - workingArea.Bottom) <= 1, "Centered on the target monitor");
                Thread.Sleep(StartupSplash.MinimumDisplayMilliseconds + 100);
                Check(IsVisible(), "Splash remains available during a slow launch");
            }
            WaitFor(() => !IsVisible(), 350, "The ready signal dismisses the splash without an extra display period");
        }

        private static bool IsVisible()
        {
            IntPtr window = FindWindow(null, StartupSplash.WindowCaption);
            return window != IntPtr.Zero && IsWindowVisible(window);
        }

        private static void WaitFor(Func<bool> condition, int timeout, string description)
        {
            var wait = Stopwatch.StartNew();
            while (!condition() && wait.ElapsedMilliseconds < timeout) Thread.Sleep(10);
            Check(condition(), description);
        }

        private static void Check(bool state, string description)
        {
            if (!state) throw new InvalidOperationException(description);
        }
    }
}

