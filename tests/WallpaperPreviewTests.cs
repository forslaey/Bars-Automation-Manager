using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class WallpaperPreviewTests
    {
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void WaitFor(Func<bool> condition, string stage)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < 5000)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            Check(condition(), "The wallpaper preview did not reach the expected state: " + stage);
        }

        [STAThread]
        private static int Main()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wallpaper-fixture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Application.EnableVisualStyles();
                var legacy = Directory.CreateDirectory(Path.Combine(root, "КАССА"));
                var kiosk = Directory.CreateDirectory(Path.Combine(root, WallpaperForm.Kiosk));
                MakeImage(Path.Combine(legacy.FullName,"01.png"), Color.Red);
                MakeImage(Path.Combine(legacy.FullName,"02.png"), Color.Blue);
                MakeImage(Path.Combine(kiosk.FullName,"00.png"), Color.Green);
                File.WriteAllText(Path.Combine(legacy.FullName,"00.jpg"), "damaged image");
                string[] files = WallpaperForm.Images(root, WallpaperForm.Computer);
                Check(files.Length == 3 && WallpaperForm.Images(root, WallpaperForm.Kiosk).Length == 1, "Device categories retain their own images.");
                var renamed = Directory.CreateDirectory(Path.Combine(root, WallpaperForm.Computer));
                MakeImage(Path.Combine(renamed.FullName,"00.png"), Color.Green);
                Check(WallpaperForm.Images(root, WallpaperForm.Computer).Single().StartsWith(renamed.FullName), "Updated folder takes priority over the legacy name.");

                foreach (bool dark in new[] { false, true })
                {
                    var colors = ThemePalette.Create(dark);
                    using (var picker = new WallpaperForm(colors))
                    {
                        var row = picker.Controls.OfType<TableLayoutPanel>().Single();
                        Check(row.GetControlFromPosition(0,0).Text == "КОМПЬЮТЕР" &&
                            row.GetControlFromPosition(2,0).Text == "КСО", "Device buttons have new names and reversed positions.");
                    }
                    Exercise(colors, files, root, false);
                    Exercise(colors, files, root, true);
                    ExerciseSingleKiosk(colors, WallpaperForm.Images(root, WallpaperForm.Kiosk), root);
                    CheckOwnerFocus(colors, files, root, true);
                    CheckOwnerFocus(colors, files, root, false);
                }
                using (var desktop = new DesktopWallpaperSession()) desktop.Restore();
                Console.WriteLine("PASS: device selection, image order and wrap, corrupt files, confirmation, cancellation, owner activation, BMP reuse, DPI window bounds and native desktop snapshot. No desktop or profile settings changed.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { Directory.Delete(root, true); }
        }

        private static void ExerciseSingleKiosk(ThemePalette colors, string[] files, string root)
        {
            bool shown = false;
            using (var form = new WallpaperPreviewForm(colors, new Rectangle(0, 0, 700, 530), files,
                image => shown = true, image => { }, stagingRoot: root))
            {
                form.Show();
                var row = form.Controls.OfType<TableLayoutPanel>().Single();
                WaitFor(() => shown && row.GetControlFromPosition(4, 0).Enabled, "KSO preview opened");
                Check(row.GetControlFromPosition(0, 0).Visible && !row.GetControlFromPosition(0, 0).Enabled &&
                    row.GetControlFromPosition(2, 0).Visible && !row.GetControlFromPosition(2, 0).Enabled &&
                    row.GetControlFromPosition(4, 0).Text == "ОСТАВЛЯЙ", "The KSO preview starts with three buttons even with one image.");
                form.Close();
            }
        }

        private static void Exercise(ThemePalette colors, string[] files, string root, bool confirm)
        {
            var displayed = new List<int>();
            var displayedPaths = new List<string>();
            int committed = 0;
            bool closed = false;
            var area = new Rectangle(0,0,700,530);
            using (var form = new WallpaperPreviewForm(colors, area, files,
                image =>
                {
                    displayedPaths.Add(image);
                    using (var bitmap = new Bitmap(image)) displayed.Add(bitmap.GetPixel(0,0).ToArgb());
                },
                image =>
                {
                    using (var bitmap = new Bitmap(image)) committed = bitmap.GetPixel(0,0).ToArgb();
                },
                image => image, root))
            {
                form.FormClosed += delegate { closed = true; };
                var buttons = form.Controls.OfType<TableLayoutPanel>().Single();
                var back = (BrandButton)buttons.GetControlFromPosition(0,0);
                var more = (BrandButton)buttons.GetControlFromPosition(2,0);
                var save = (BrandButton)buttons.GetControlFromPosition(4,0);
                Exception failure = null;
                using (var watchdog = new System.Windows.Forms.Timer { Interval = 20000 })
                {
                    watchdog.Tick += delegate
                    {
                        watchdog.Stop();
                        failure = failure ?? new TimeoutException("The wallpaper preview did not close.");
                        form.Close();
                    };
                    form.Shown += delegate
                    {
                        form.BeginInvoke((MethodInvoker)delegate
                        {
                            try
                            {
                                Check(more.Text == "ДАЛЬШЕ" && save.Text == "ОСТАВЛЯЙ" && buttons.Controls.Count == 3 && back.Visible && !back.Enabled && area.Contains(form.Bounds) &&
                                    Math.Abs(more.Width - save.Width) <= 2 && more.Height == save.Height &&
                                    save.Left - more.Right == (int)buttons.ColumnStyles[1].Width && more.Left - back.Right == save.Left - more.Right, "Preview buttons and window align.");
                                WaitFor(() => displayed.Count == 1 && more.Enabled, "first readable image");
                                more.PerformClick();
                                WaitFor(() => displayed.Count == 2 && more.Enabled, "next image");
                                more.PerformClick();
                                WaitFor(() => displayed.Count == 3 && more.Enabled, "wrap to the first image");
                                Check(displayed.SequenceEqual(new[] { Color.Red.ToArgb(), Color.Blue.ToArgb(), Color.Red.ToArgb() }) &&
                                    committed == 0 && !form.Saved, "Preview cycles without committing any wallpaper.");
                                Check(back.Text == "НАЗАД" && back.Right < more.Left && more.Right < save.Left &&
                                    Math.Abs(back.Width - save.Width) <= 2, "Back appears to the left of Next. " + back.Bounds + " / " + more.Bounds + " / " + save.Bounds);
                                back.PerformClick();
                                WaitFor(() => displayed.Count == 4 && save.Enabled, "return to previous wallpaper");
                                back.PerformClick();
                                WaitFor(() => displayed.Count == 5 && save.Enabled && !back.Enabled, "return to first wallpaper");
                                more.PerformClick();
                                WaitFor(() => displayed.Count == 6 && save.Enabled, "move forward through preview history");
                                Check(displayed.Skip(3).SequenceEqual(new[] { Color.Blue.ToArgb(), Color.Red.ToArgb(), Color.Blue.ToArgb() }),
                                    "Navigation displays the actual preview sequence.");
                                Check(displayedPaths.Distinct().Count() == 2 && displayedPaths[0] == displayedPaths[4] &&
                                    displayedPaths[1] == displayedPaths[5], "Revisited images reuse the same prepared BMP.");
                                if (confirm)
                                {
                                    Check(save.CanSelect && save.Enabled, "The confirmation button can receive a click.");
                                    save.PerformClick();
                                }
                                else form.Close();
                            }
                            catch (Exception error) { failure = error; form.Close(); }
                        });
                    };
                    watchdog.Start();
                    form.ShowDialog();
                }
                if (failure != null) throw failure;
                Check(closed, "The preview signals closure after confirmation or cancellation.");
                Check(confirm ? form.SavedPath == displayedPaths.Last() && committed == displayed.Last() :
                    !form.Saved && committed == 0, "Only confirmation commits the currently displayed image.");
            }
            Check(!Directory.EnumerateDirectories(root, "WallpaperPreview-*").Any(), "Temporary previews are deleted.");
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        private static void CheckOwnerFocus(ThemePalette colors, string[] files, string root, bool confirm)
        {
            using (var hub = new ManagerHub())
            using (var owner = new InitialSystemSettingsForm(previewMode: true))
            using (var preview = new WallpaperPreviewForm(colors, new Rectangle(0, 0, 700, 530), files,
                image => { }, image => { }, image => image, root))
            using (var alreadyMinimized = new Form())
            using (var context = new ManagerApplicationContext(() => hub, () => hub))
            {
                hub.SetTheme(colors.Dark, false);
                owner.SetTheme(colors.Dark, false);
                alreadyMinimized.Show();
                alreadyMinimized.WindowState = FormWindowState.Minimized;
                context.OpenModule(typeof(InitialSystemSettingsForm), () => owner);
                owner.WindowState = confirm ? FormWindowState.Normal : FormWindowState.Maximized;
                var originalOwnerState = owner.WindowState;
                owner.Activate();
                Application.DoEvents();
                var save = (BrandButton)preview.Controls.OfType<TableLayoutPanel>().Single().GetControlFromPosition(4, 0);
                bool restored = false;
                Exception failure = null;
                preview.Shown += delegate
                {
                    preview.BeginInvoke((MethodInvoker)delegate
                    {
                        try
                        {
                            Check(preview.Visible && GetActiveWindow() == preview.Handle &&
                                !IsWindowVisible(owner.Handle) && !IsWindowVisible(hub.Handle),
                                "Only the preview window is visible over the desktop.");
                            Check(alreadyMinimized.WindowState == FormWindowState.Minimized,
                                "Previously minimized windows stay minimized.");
                            WaitFor(() => save.Enabled, "the owner-focus fixture has a wallpaper");
                            if (confirm) save.PerformClick();
                            else preview.Close();
                        }
                        catch (Exception error) { failure = error; preview.Close(); }
                    });
                };
                WallpaperForm.ShowDesktopPreview(owner, preview, () =>
                {
                    Check(!IsWindowVisible(owner.Handle) && !IsWindowVisible(hub.Handle),
                        "Explorer starts with both manager windows hidden.");
                }, () =>
                {
                    restored = true;
                    Check(preview.Visible && GetActiveWindow() == preview.Handle &&
                        !IsWindowVisible(owner.Handle) && !IsWindowVisible(hub.Handle),
                        "Explorer restores its windows while the manager is still hidden.");
                }, () => { });
                if (failure != null) throw failure;
                Application.DoEvents();
                Check(restored && preview.Saved == confirm && IsWindowVisible(owner.Handle) && IsWindowVisible(hub.Handle) &&
                    owner.WindowState == originalOwnerState && alreadyMinimized.WindowState == FormWindowState.Minimized &&
                    GetActiveWindow() == owner.Handle && context.CurrentWindow == owner && owner.Enabled,
                    "Windows returns focus to settings with launcher restored.");
            }
        }

        private static void MakeImage(string path, Color color)
        {
            using (var image = new Bitmap(10,10))
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(color);
                image.Save(path, ImageFormat.Png);
            }
        }
    }
}
