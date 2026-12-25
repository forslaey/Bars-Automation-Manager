using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ServiceTool
{
    internal sealed class StartupSplash : IDisposable
    {
        internal const string WindowCaption = "Барс — запуск";
        internal const string ScanCaption = "СКАНИРОВАНИЕ СИСТЕМЫ";
        internal const int MinimumDisplayMilliseconds = 1500;
        internal const int LapMilliseconds = 1050;
        private const int FadeMilliseconds = 130;
        internal const int LogicalWidth = 560, LogicalHeight = 182;
        private int closing; // 0: running, 1: finish the intro, 2: main window is ready
        private readonly Thread thread;

        internal StartupSplash(Rectangle workingArea, bool dark, bool scanSettings = false)
        {
            thread = new Thread(() => Run(workingArea, dark, scanSettings)) { IsBackground = true, Name = "Bars startup splash" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        internal void DismissForWindow()
        {
            // The main window is ready to show. The splash owns a separate UI thread.
            Interlocked.Exchange(ref closing, 2);
        }

        public void Dispose()
        {
            if (Interlocked.CompareExchange(ref closing, 1, 0) != 2)
                thread.Join(3000);
        }

        private void Run(Rectangle workingArea, bool dark, bool scanSettings)
        {
            try
            {
                if (Volatile.Read(ref closing) == 2) return;
                using (var desktop = Graphics.FromHwnd(IntPtr.Zero))
                using (var artwork = RenderBase(ArtworkSize(desktop.DpiX, workingArea), dark, scanSettings))
                using (var surface = new LayeredSurface(artwork.Size))
                using (var graphics = Graphics.FromImage(surface.Frame))
                using (var frame = CreateOutline())
                using (var track = new OutlineTrack(frame, dark))
                using (var window = new SplashWindow())
                using (var timer = new Timer { Interval = 16 })
                {
                    if (Volatile.Read(ref closing) == 2) return;
                    Rectangle bounds = WindowPlacement.CenterBounds(new Rectangle(Point.Empty, artwork.Size), workingArea);
                    window.Bounds = bounds;
                    PaintFrame(graphics, artwork, frame, track, dark, 0);
                    graphics.Flush(FlushIntention.Sync);
                    if (!surface.Present(window.Handle, bounds, 0)) return;

                    var visible = new Stopwatch();
                    window.Shown += delegate { visible.Start(); timer.Start(); };
                    timer.Tick += delegate
                    {
                        double elapsed = visible.Elapsed.TotalMilliseconds;
                        int mode = Volatile.Read(ref closing);
                        if (mode == 2 || mode == 1 && elapsed >= MinimumDisplayMilliseconds)
                        {
                            timer.Stop();
                            window.Close();
                            return;
                        }
                        try
                        {
                            PaintFrame(graphics, artwork, frame, track, dark, (float)(elapsed % LapMilliseconds / LapMilliseconds));
                            graphics.Flush(FlushIntention.Sync);
                            if (!surface.Present(window.Handle, bounds, (byte)Math.Min(255, 255 * elapsed / FadeMilliseconds)))
                                window.Close();
                        }
                        catch (Exception error)
                        {
                            Debug.WriteLine(error);
                            window.Close();
                        }
                    };
                    Application.Run(window);
                }
            }
            catch (Exception error)
            {
                // A failed decorative window must not interrupt the main UI.
                Debug.WriteLine(error);
            }
        }

        internal static Size ArtworkSize(float dpi, Rectangle workingArea)
        {
            float scale = Math.Min(dpi / 96F, Math.Min(workingArea.Width / (float)LogicalWidth, workingArea.Height / (float)LogicalHeight));
            return new Size(Math.Max(1, (int)Math.Round(LogicalWidth * scale)), Math.Max(1, (int)Math.Round(LogicalHeight * scale)));
        }

        private static GraphicsPath CreateOutline()
        {
            return BrandButton.RoundRect(new Rectangle(4, 4, LogicalWidth - 8, LogicalHeight - 8), 18);
        }

        internal static Bitmap Render(Size size, bool dark, float phase, bool scanSettings = false)
        {
            using (var artwork = RenderBase(size, dark, scanSettings))
            using (var frame = CreateOutline())
            using (var track = new OutlineTrack(frame, dark))
            {
                var result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                using (var graphics = Graphics.FromImage(result))
                    PaintFrame(graphics, artwork, frame, track, dark, phase);
                return result;
            }
        }

        private static Bitmap RenderBase(Size size, bool dark, bool scanSettings)
        {
            using (var logo = BrandAssets.LoadLogoResource(dark ? "BARS.Logo.Dark.png" : "BARS.Logo.png"))
            {
                var artwork = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                using (var graphics = Graphics.FromImage(artwork))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.ScaleTransform(size.Width / (float)LogicalWidth, size.Height / (float)LogicalHeight);
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    using (var frame = CreateOutline())
                    using (var background = new SolidBrush(dark ? Color.FromArgb(246, 17, 26, 24) : Color.White))
                    using (var outline = new Pen(dark ? Color.FromArgb(51, 142, 131) : Color.FromArgb(108, 182, 174), 1.2F))
                    {
                        graphics.FillPath(background, frame);
                        graphics.DrawPath(outline, frame);
                    }
                    if (logo != null)
                    {
                        float scale = Math.Min(426F / logo.Width, (scanSettings ? 87F : 110F) / logo.Height);
                        float width = logo.Width * scale, height = logo.Height * scale;
                        float centerY = scanSettings ? 71 : LogicalHeight / 2F;
                        graphics.DrawImage(logo, new RectangleF((LogicalWidth - width) / 2, centerY - height / 2, width, height));
                    }
                    if (scanSettings)
                    {
                        const float centerY = 151F;
                        const float lineInset = 26F;
                        const float gap = 12F;
                        Color caption = dark ? Color.FromArgb(125, 215, 196) : Color.FromArgb(0, 125, 98);
                        using (var family = new FontFamily("Segoe UI Semibold"))
                        using (var text = new GraphicsPath())
                        using (var offset = new Matrix())
                        using (var ink = new SolidBrush(caption))
                        using (var line = new Pen(Color.FromArgb(118, caption), 1.2F))
                        {
                            text.AddString(ScanCaption, family, (int)FontStyle.Regular, 17F, PointF.Empty,
                                StringFormat.GenericTypographic);
                            RectangleF bounds = text.GetBounds();
                            float left = (LogicalWidth - bounds.Width) / 2F;
                            float right = LogicalWidth - left;
                            offset.Translate(left - bounds.Left, centerY - (bounds.Top + bounds.Height / 2F));
                            text.Transform(offset);
                            graphics.DrawLine(line, lineInset, centerY, left - gap, centerY);
                            graphics.DrawLine(line, right + gap, centerY, LogicalWidth - lineInset, centerY);
                            graphics.FillPath(ink, text);
                        }
                    }
                }
                return artwork;
            }
        }

        private static void PaintFrame(Graphics graphics, Bitmap artwork, GraphicsPath frame, OutlineTrack track, bool dark, float phase)
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImageUnscaled(artwork, 0, 0);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var transform = graphics.Save();
            try
            {
                graphics.ScaleTransform(artwork.Width / (float)LogicalWidth, artwork.Height / (float)LogicalHeight);
                PointF center = track.At(phase);
                if (!dark)
                {
                    var ruby = Color.FromArgb(242, 22, 51);
                    using (var halo = Highlight(center, 75, new[] { 0F, .55F, 1F },
                        new[] { Color.FromArgb(0, ruby), Color.FromArgb(18, ruby), Color.FromArgb(58, ruby) }))
                        graphics.FillPath(halo, track.Halo);
                    using (var stroke = Highlight(center, 67, new[] { 0F, .55F, 1F },
                        new[] { Color.FromArgb(0, ruby), Color.FromArgb(226, ruby), Color.FromArgb(246, 30, 58) }))
                        graphics.FillPath(stroke, track.Stroke);
                    return;
                }
                using (var highlight = Highlight(center, 72, new[] { 0F, .22F, .55F, 1F },
                    new[] { Color.FromArgb(0, 33, 225, 203), Color.FromArgb(90, 33, 225, 203),
                        Color.FromArgb(215, 54, 247, 224), Color.FromArgb(255, 164, 255, 244) }))
                using (var pen = new Pen(highlight, 2.45F))
                    graphics.DrawPath(pen, frame);
            }
            finally { graphics.Restore(transform); }
        }

        private static PathGradientBrush Highlight(PointF center, float radius, float[] positions, Color[] colors)
        {
            using (var circle = new GraphicsPath())
            {
                circle.AddEllipse(center.X - radius, center.Y - radius, radius * 2, radius * 2);
                var brush = new PathGradientBrush(circle);
                try
                {
                    brush.CenterPoint = center;
                    brush.InterpolationColors = new ColorBlend { Positions = positions, Colors = colors };
                    return brush;
                }
                catch { brush.Dispose(); throw; }
            }
        }

        private sealed class OutlineTrack : IDisposable
        {
            private readonly PointF[] points;
            private readonly float[] distances;
            internal readonly GraphicsPath Halo, Stroke;

            internal OutlineTrack(GraphicsPath frame, bool dark)
            {
                using (var flat = (GraphicsPath)frame.Clone())
                {
                    flat.Flatten(null, .15F);
                    points = flat.PathPoints;
                }
                distances = new float[points.Length + 1];
                for (int i = 1; i < distances.Length; i++)
                {
                    PointF from = points[i - 1], to = points[i % points.Length];
                    float x = to.X - from.X, y = to.Y - from.Y;
                    distances[i] = distances[i - 1] + (float)Math.Sqrt(x * x + y * y);
                }
                if (!dark)
                {
                    Halo = Widen(frame, 6.4F);
                    try { Stroke = Widen(frame, 4F); }
                    catch { Halo.Dispose(); throw; }
                }
            }

            private static GraphicsPath Widen(GraphicsPath frame, float width)
            {
                var path = (GraphicsPath)frame.Clone();
                try
                {
                    using (var pen = new Pen(Color.Black, width) { LineJoin = LineJoin.Round })
                        path.Widen(pen);
                    return path;
                }
                catch { path.Dispose(); throw; }
            }

            public void Dispose()
            {
                if (Halo != null) Halo.Dispose();
                if (Stroke != null) Stroke.Dispose();
            }

            internal PointF At(float phase)
            {
                float distance = (phase - (float)Math.Floor(phase)) * distances[points.Length];
                int index = Array.BinarySearch(distances, distance);
                if (index >= 0) return points[index % points.Length];
                index = ~index - 1;
                float progress = (distance - distances[index]) / (distances[index + 1] - distances[index]);
                PointF start = points[index], end = points[(index + 1) % points.Length];
                return new PointF(start.X + (end.X - start.X) * progress, start.Y + (end.Y - start.Y) * progress);
            }
        }

        private sealed class SplashWindow : BrandWindow
        {
            internal SplashWindow()
            {
                Text = WindowCaption;
                ShowInTaskbar = false;
                TopMost = true;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.None;
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    const int toolWindow = 0x80, transparent = 0x20, layered = 0x80000, noActivate = 0x08000000;
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= toolWindow | transparent | layered | noActivate;
                    return parameters;
                }
            }
        }

        private sealed class LayeredSurface : IDisposable
        {
            private IntPtr dc, bitmap, original;
            internal Bitmap Frame { get; private set; }

            internal LayeredSurface(Size size)
            {
                dc = CreateCompatibleDC(IntPtr.Zero);
                try
                {
                    var header = new BitmapHeader
                    {
                        HeaderSize = Marshal.SizeOf(typeof(BitmapHeader)), Width = size.Width,
                        Height = -size.Height, Planes = 1, BitsPerPixel = 32
                    };
                    IntPtr pixels;
                    bitmap = CreateDIBSection(dc, ref header, 0, out pixels, IntPtr.Zero, 0);
                    if (dc == IntPtr.Zero || bitmap == IntPtr.Zero) throw new Win32Exception();
                    original = SelectObject(dc, bitmap);
                    if (original == IntPtr.Zero || original == new IntPtr(-1)) throw new Win32Exception();

                    Frame = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, pixels);
                }
                catch { Dispose(); throw; }
            }

            internal bool Present(IntPtr handle, Rectangle bounds, byte opacity)
            {
                Point location = bounds.Location, origin = Point.Empty;
                Size size = bounds.Size;
                var blend = new BlendFunction { Opacity = opacity, PerPixelAlpha = 1 };
                return UpdateLayeredWindow(handle, IntPtr.Zero, ref location, ref size, dc, ref origin, 0, ref blend, 2);
            }

            public void Dispose()
            {
                if (Frame != null) { Frame.Dispose(); Frame = null; }
                if (original != IntPtr.Zero && original != new IntPtr(-1)) SelectObject(dc, original);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (dc != IntPtr.Zero) DeleteDC(dc);
                dc = bitmap = original = IntPtr.Zero;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct BitmapHeader
            {
                public int HeaderSize, Width, Height;
                public short Planes, BitsPerPixel;
                public int Compression, ImageSize, HorizontalResolution, VerticalResolution, ColorsUsed, ImportantColors;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct BlendFunction
            {
                public byte Operation, Flags, Opacity, PerPixelAlpha;
            }

            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader header, uint usage,
                out IntPtr bits, IntPtr section, uint offset);
            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
            [DllImport("gdi32.dll")]
            private static extern bool DeleteObject(IntPtr item);
            [DllImport("gdi32.dll")]
            private static extern bool DeleteDC(IntPtr dc);
            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destination, ref Point location,
                ref Size size, IntPtr source, ref Point origin, uint colorKey, ref BlendFunction blend, uint flags);
        }
    }
}

