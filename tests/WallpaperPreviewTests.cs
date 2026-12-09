using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
                }
                using (var desktop = new DesktopWallpaperSession()) desktop.Restore();
                Console.WriteLine("PASS: device selection, image order and wrap, corrupt files, confirmation, cancellation, DPI window bounds and native desktop snapshot. No desktop or profile settings changed.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { Directory.Delete(root, true); }
        }

        private static void Exercise(ThemePalette colors, string[] files, string root, bool confirm)
        {
            var displayed = new List<int>();
            int committed = 0, applied = 0;
            bool closed = false;
            var area = new Rectangle(0,0,700,530);
            using (var form = new WallpaperPreviewForm(colors, area, files,
                image =>
                {
                    using (var bitmap = new Bitmap(image)) displayed.Add(bitmap.GetPixel(0,0).ToArgb());
                },
                image =>
                {
                    using (var bitmap = new Bitmap(image)) committed = bitmap.GetPixel(0,0).ToArgb();
                },
                path => { applied++; return Task.FromResult("Тестовое предупреждение"); }, image => image, root))
            {
                form.FormClosed += delegate { closed = true; };
                var buttons = form.Controls.OfType<TableLayoutPanel>().Single();
                var more = (BrandButton)buttons.GetControlFromPosition(0,0);
                var save = (BrandButton)buttons.GetControlFromPosition(2,0);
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
                                Check(more.Text == "ЕЩЁ" && save.Text == "КРУТО" && area.Contains(form.Bounds) &&
                                    Math.Abs(more.Width - save.Width) <= 1 && more.Height == save.Height &&
                                    save.Left - more.Right == (int)buttons.ColumnStyles[1].Width, "Preview buttons and window align.");
                                WaitFor(() => displayed.Count == 1 && more.Enabled, "first readable image");
                                more.PerformClick();
                                WaitFor(() => displayed.Count == 2 && more.Enabled, "next image");
                                more.PerformClick();
                                WaitFor(() => displayed.Count == 3 && more.Enabled, "wrap to the first image");
                                Check(displayed.SequenceEqual(new[] { Color.Red.ToArgb(), Color.Blue.ToArgb(), Color.Red.ToArgb() }) &&
                                    committed == 0 && applied == 0, "Preview cycles and neither preview applies to user profiles.");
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
                Check(confirm ? form.Saved && committed == displayed.Last() && applied == 1 && form.Warning != null :
                    !form.Saved && committed == 0 && applied == 0, "Only confirmation commits the currently displayed image.");
            }
            Check(!Directory.EnumerateDirectories(root, "WallpaperPreview-*").Any(), "Temporary previews are deleted.");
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
