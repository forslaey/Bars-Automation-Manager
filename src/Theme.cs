using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Security;
using System.Windows.Forms;

namespace ServiceTool
{
    internal abstract class BrandWindow : Form
    {
        private const int ThickFrame = 0x00040000, MaximizeButton = 0x00010000;
        private const int DialogFrame = 0x00000001;
        private const int SystemCommand = 0x0112, SizeCommand = 0xF000, MaximizeCommand = 0xF030;
        private const int NonClientHitTest = 0x0084, CaptionDoubleClick = 0x00A3, CaptionHit = 2, BorderHit = 18;

        protected BrandWindow() { MaximizeBox = false; }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.Style &= ~(ThickFrame | MaximizeButton);
                if (FormBorderStyle != FormBorderStyle.None) parameters.ExStyle &= ~DialogFrame;
                return parameters;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == SystemCommand)
            {
                long command = message.WParam.ToInt64() & 0xfff0;
                if (command == SizeCommand || command == MaximizeCommand) return;
            }
            if (message.Msg == CaptionDoubleClick && message.WParam.ToInt64() == CaptionHit) return;
            base.WndProc(ref message);
            if (message.Msg == NonClientHitTest && message.Result.ToInt64() >= 10 && message.Result.ToInt64() <= 17)
                message.Result = (IntPtr)BorderHit;
        }
    }

    internal sealed class WindowActionKeyFilter : IMessageFilter, IDisposable
    {
        private const int KeyDown = 0x0100, KeyUp = 0x0101;
        private readonly System.Collections.Generic.Dictionary<Keys, Form> held = new System.Collections.Generic.Dictionary<Keys, Form>();

        internal WindowActionKeyFilter() { Application.AddMessageFilter(this); }

        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg != KeyDown && message.Msg != KeyUp) return false;
            Keys key = (Keys)message.WParam.ToInt32();
            if (key != Keys.Enter && key != Keys.Space) return false;
            if (message.Msg == KeyUp) { held.Remove(key); return false; }

            var target = Control.FromChildHandle(message.HWnd);
            if (target == null) return false;
            var popup = target.TopLevelControl as ToolStripDropDown;
            var owner = popup == null ? target : popup.Tag as BrandComboBox;
            var form = owner == null ? null : owner.FindForm();
            if (!(form is BrandWindow)) return false;
            bool repeat = (message.LParam.ToInt64() & (1L << 30)) != 0;
            Form origin;
            if (!repeat) { held[key] = form; return false; }
            // A held confirmation key must not activate a newly opened window.
            if (!held.TryGetValue(key, out origin) || origin == form) return false;
            held[key] = null; // Also keep the original window blocked after return.
            return true;
        }

        public void Dispose() { Application.RemoveMessageFilter(this); held.Clear(); }
    }

    internal static class NativeWindowTheme
    {
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        internal static void Bind(Form form, Func<bool> dark)
        {
            form.HandleCreated += delegate { Apply(form, dark()); };
            Apply(form, dark());
        }
        internal static void Apply(Form form, bool dark)
        {
            if (!form.IsHandleCreated) return;
            try
            {
                int value = dark ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, 20, ref value, sizeof(int)) < 0)
                    DwmSetWindowAttribute(form.Handle, 19, ref value, sizeof(int));
                int caption=dark?0x001e241b:0x00f8f9f7;
                int text=dark?0x00f4f7f3:0x002f3537;
                int rounded = 2;
                DwmSetWindowAttribute(form.Handle, 33, ref rounded, sizeof(int));
                DwmSetWindowAttribute(form.Handle,35,ref caption,sizeof(int));
                DwmSetWindowAttribute(form.Handle,36,ref text,sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }

    internal sealed class ThemePalette
    {
        public bool Dark;
        public Color Canvas, Surface, SurfaceAlt, Text, Muted, Border;
        public Color InputBorder { get { return Dark ? Border : Accent; } }
        public Color SeaWave { get { return SeaWaveColor(Dark); } }
        public Color RowSelection { get { return Dark ? Color.FromArgb(45, 65, 73) : Color.FromArgb(223, 232, 237); } }

        public Color ActiveProgressFill { get { return Dark ? Color.FromArgb(0, 131, 118) : Color.FromArgb(0, 108, 108); } }
        public Color CompletedProgressEnd { get { return Dark ? Color.FromArgb(24, 192, 185) : Color.FromArgb(13, 145, 145); } }
        public Color ProgressSheen { get { return Dark ? Color.FromArgb(113, 235, 213) : Color.FromArgb(92, 224, 207); } }
        public Color Accent, AccentText, Good, Warning, Danger;
        public Color Selection, SelectionText, DisabledSurface, DisabledText, ChoiceBorder;
        public Color UnavailableChoiceSurface, UnavailableChoiceBorder;

        public static ThemePalette Create(bool dark)
        {
            return dark ? new ThemePalette
            {
                Dark = true,
                Canvas = Hex("121714"), Surface = Hex("1B241E"), SurfaceAlt = Hex("25362C"),
                Text = Hex("F3F7F4"), Muted = Hex("B7C7BC"), Border = Hex("4B6153"),
                Accent = Hex("00824C"), AccentText = Color.White, Good = Hex("65DEA6"),
                Warning = Hex("F4CC73"), Danger = Hex("FFB1AE"),
                Selection = Hex("245B40"), SelectionText = Hex("F5FFF4"), ChoiceBorder = Hex("91A99A"),
                DisabledSurface = Hex("243029"), DisabledText = Hex("9CAFA2"),
                UnavailableChoiceSurface = Hex("523137"), UnavailableChoiceBorder = Hex("98676D")
            } : new ThemePalette
            {
                Dark = false,
                Canvas = Hex("F7F9F8"), Surface = Color.White, SurfaceAlt = Hex("E9F2EC"),
                Text = Hex("37352F"), Muted = Hex("506359"), Border = Hex("83958E"),
                Accent = Hex("00824C"), AccentText = Color.White, Good = Hex("006B3F"),
                Warning = Hex("775011"), Danger = Hex("A52B2B"),
                Selection = Hex("CEE9D9"), SelectionText = Hex("243B2D"), ChoiceBorder = Hex("657970"),
                DisabledSurface = Hex("E4EBE1"), DisabledText = Hex("556451"),
                UnavailableChoiceSurface = Hex("F7E4E4"), UnavailableChoiceBorder = Hex("B86B70")
            };
        }

        internal static void DrawFocusOutline(Graphics graphics, Rectangle bounds, bool dark)
        {
            bounds.Inflate(-1, -1);
            if (bounds.Width < 2 || bounds.Height < 2) return;
            var state = graphics.Save();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var outline = BrandButton.RoundRect(bounds, 3F * graphics.DpiX / 96F))
            using (var pen = new Pen(SeaWaveColor(dark)))
                graphics.DrawPath(pen, outline);
            graphics.Restore(state);
        }

        internal static Color SeaWaveColor(bool dark)
        {
            return dark ? Color.FromArgb(80, 219, 197) : Color.FromArgb(0, 104, 116);
        }

        internal static void DrawRowSelectionMark(Graphics graphics, Rectangle bounds, bool dark, Color accent = default(Color))
        {
            float scale = graphics.DpiX / 96F;
            int inset = Math.Max(1, (int)Math.Round(scale));
            int width = Math.Max(2, (int)Math.Round(2 * scale));
            int height = bounds.Height - 2 * inset;
            if (height <= 0) return;
            using (var fill = new SolidBrush(accent.IsEmpty ? SeaWaveColor(dark) : accent))
                graphics.FillRectangle(fill, bounds.Left + inset, bounds.Top + inset, width, height);
        }

        internal static void DrawInputFrame(Graphics graphics, Size size, Color edge)
        {
            const int width = 1;
            if (size.Width <= width || size.Height <= width) return;
            using (var brush = new SolidBrush(edge))
            {
                graphics.FillRectangle(brush, 0, 0, size.Width, width);
                graphics.FillRectangle(brush, 0, size.Height - width, size.Width, width);
                graphics.FillRectangle(brush, 0, 0, width, size.Height);
                graphics.FillRectangle(brush, size.Width - width, 0, width, size.Height);
            }
        }

        private static Color Hex(string value) { return ColorTranslator.FromHtml("#" + value); }
    }

    internal static class ThemePreference
    {
        private static string PreferencePath
        {
            get { return ApplicationStorage.FilePath("theme.txt"); }
        }

        public static bool LoadDark()
        {
            return LoadDark(PreferencePath);
        }

        internal static bool LoadDark(string path)
        {
            try { return !File.Exists(path) || File.ReadAllText(path).Trim() != "light"; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
            catch (SecurityException) { return true; }
        }

        public static bool TrySave(bool dark)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PreferencePath));
                File.WriteAllText(PreferencePath, dark ? "dark" : "light");
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
        }
    }

    internal sealed class BufferedPanel : Panel
    {
        public BufferedPanel() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true); }
    }

    internal sealed class BufferedLayoutPanel : TableLayoutPanel
    {
        public BufferedLayoutPanel() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true); }
    }

    internal enum RowStatusTone { Neutral, Ready, Unavailable, Newer, Warning }

    internal static class TableRowStatus
    {
        internal static Color Foreground(ThemePalette palette, RowStatusTone tone)
        {
            if (tone == RowStatusTone.Ready) return palette.Good;
            if (tone == RowStatusTone.Warning) return palette.Warning;
            if (tone == RowStatusTone.Newer) return Color.FromArgb(palette.Dark ? 0xDD : 0x58, palette.Dark ? 0xC8 : 0x3B, palette.Dark ? 0xFF : 0x78);
            if (tone == RowStatusTone.Unavailable)
                return palette.Dark ? Color.FromArgb(255, 157, 154) : Color.FromArgb(153, 35, 35);
            return Color.Empty;
        }

        internal static Color Background(ThemePalette palette, RowStatusTone tone)
        {
            if (tone == RowStatusTone.Neutral) return Color.Empty;
            if (tone == RowStatusTone.Newer) return NewerBackground(palette.Dark);
            float opacity = tone == RowStatusTone.Ready ? (palette.Dark ? .06F : .045F) :
                (palette.Dark ? .09F : .065F);
            return BrandMotion.Mix(palette.Surface, Foreground(palette, tone), opacity);
        }

        internal static void Apply(DataGridViewRow row, int statusColumn, ThemePalette palette, RowStatusTone tone)
        {
            row.DefaultCellStyle.BackColor = Background(palette, tone);
            row.DefaultCellStyle.SelectionBackColor = tone == RowStatusTone.Unavailable
                ? BrandMotion.Mix(palette.RowSelection,
                    palette.Dark ? Color.FromArgb(190, 55, 61) : Color.FromArgb(180, 45, 51), palette.Dark ? .36F : .17F)
                : tone == RowStatusTone.Newer
                    ? BrandMotion.Mix(NewerBackground(palette.Dark), Foreground(palette, tone), .12F)
                    : Color.Empty;
            var status = row.Cells[statusColumn].Style;
            status.ForeColor = status.SelectionForeColor = Foreground(palette, tone);
        }

        internal static Color NewerBackground(bool dark)
        {
            return dark ? Color.FromArgb(43, 38, 56) : Color.FromArgb(241, 234, 248);
        }
    }

    internal sealed partial class ServiceGrid : DataGridView
    {
        private int markedRow = -1;
        internal Color SelectionMark;
        public ServiceGrid() { DoubleBuffered = true; ShowCellToolTips = false; SetStyle(ControlStyles.ResizeRedraw, true); }

        private int batchDepth;
        private bool currentCellChanged, selectionChanged;

        internal IDisposable BatchUpdate()
        {
            if (batchDepth++ == 0) SuspendLayout();
            return new GridUpdate(this);
        }

        private sealed class GridUpdate : IDisposable
        {
            private ServiceGrid grid;
            internal GridUpdate(ServiceGrid grid) { this.grid = grid; }
            public void Dispose()
            {
                var target = grid;
                grid = null;
                if (target == null || target.batchDepth > 1)
                {
                    if (target != null) target.batchDepth--;
                    return;
                }
                try { target.ResumeLayout(true); }
                finally
                {
                    target.batchDepth--;
                    bool current = target.currentCellChanged, selection = target.selectionChanged;
                    target.currentCellChanged = target.selectionChanged = false;
                    if (!target.IsDisposed)
                    {
                        if (current) target.OnCurrentCellChanged(EventArgs.Empty);
                        if (selection) target.OnSelectionChanged(EventArgs.Empty);
                        target.Invalidate();
                    }
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ValidateRect(IntPtr window, IntPtr rectangle);

        protected override void OnSelectionChanged(EventArgs e)
        {
            if (batchDepth != 0) { selectionChanged = true; return; }
            base.OnSelectionChanged(e);
        }

        protected override void OnCurrentCellChanged(EventArgs e)
        {
            if (batchDepth != 0) { currentCellChanged = true; return; }
            base.OnCurrentCellChanged(e);
            int current = CurrentCellAddress.Y;
            if (markedRow == current) return;
            int previous = markedRow;
            markedRow = current;
            if (SelectionMode != DataGridViewSelectionMode.FullRowSelect || !IsHandleCreated) return;
            if (previous >= 0 && previous < RowCount) InvalidateRow(previous);
            if (current >= 0 && current < RowCount) InvalidateRow(current);
        }

        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
        {
            base.OnCellPainting(e);
            if ((e.PaintParts & DataGridViewPaintParts.Focus) == 0 || e.RowIndex < 0 ||
                e.ColumnIndex < 0 || !Focused || e.RowIndex != CurrentCellAddress.Y ||
                e.ColumnIndex != CurrentCellAddress.X) return;
            if (!e.Handled)
            {
                e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.Focus);
                e.Handled = true;
            }
            if (SelectionMode != DataGridViewSelectionMode.FullRowSelect && ShowFocusCues)
                ThemePalette.DrawFocusOutline(e.Graphics, e.CellBounds, DefaultCellStyle.BackColor.GetBrightness() < .5F);
        }

        protected override void OnRowPostPaint(DataGridViewRowPostPaintEventArgs e)
        {
            base.OnRowPostPaint(e);
            Rectangle bounds = e.RowBounds;
            if (RowHeadersVisible) bounds.X += RowHeadersWidth;
            bool dark = DefaultCellStyle.BackColor.GetBrightness() < .5F;
            if (e.InheritedRowStyle.BackColor == TableRowStatus.NewerBackground(dark))
            {
                int width = Math.Max(2, (int)Math.Round(e.Graphics.DpiX / 48F));
                using (var accent = new SolidBrush(dark ? Color.FromArgb(183, 155, 228) : Color.FromArgb(128, 91, 164)))
                    e.Graphics.FillRectangle(accent, bounds.X + 1, bounds.Y + 1, width, Math.Max(0, bounds.Height - 2));
            }
            else if (SelectionMode == DataGridViewSelectionMode.FullRowSelect && CurrentCellAddress.Y == e.RowIndex &&
                (e.State & DataGridViewElementStates.Selected) != 0)
                ThemePalette.DrawRowSelectionMark(e.Graphics, bounds, dark, SelectionMark);
        }
    }

    internal sealed class InputCaptionLabel : HoverFreeLabel
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            var bounds=new Rectangle(Padding.Left,Padding.Top,Math.Max(1,ClientSize.Width-Padding.Horizontal),Math.Max(1,ClientSize.Height-Padding.Vertical));
            TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine;
            flags|=TextAlign==ContentAlignment.BottomLeft?TextFormatFlags.Bottom:TextFormatFlags.VerticalCenter;
            if(AutoEllipsis)flags|=TextFormatFlags.EndEllipsis;
            int ink = TextInkMetrics.Left(Text, Font, e.Graphics, true, ForeColor, BackColor);
            bounds.X -= ink;
            bounds.Width = Math.Max(1, bounds.Width + ink);
            TextRenderer.DrawText(e.Graphics,Text,Font,bounds,ForeColor,flags);
        }
    }

    // Measure the visible glyph edge, not a Label's logical box or GDI overhang.
    // Cached by text prefix, font and DPI; no per-paint bitmap allocation after warm-up.
    internal static class TextInkMetrics
    {
        private static readonly System.Collections.Generic.Dictionary<string,int> cache=new System.Collections.Generic.Dictionary<string,int>();
        internal static int Left(string text, Font font, Graphics target, bool noPadding, Color? foreground = null, Color? background = null)
        {
            Color ink = foreground ?? Color.Black, paper = background ?? Color.White;
            if(String.IsNullOrEmpty(text))return 0;
            string sample=text.Substring(0,Math.Min(12,text.Length));
            string key=sample+"|"+font.Name+"|"+font.SizeInPoints.ToString(System.Globalization.CultureInfo.InvariantCulture)+"|"+font.Style+"|"+target.DpiX+"|"+target.DpiY+"|"+noPadding+"|"+ink.ToArgb()+"|"+paper.ToArgb();
            int result;if(cache.TryGetValue(key,out result))return result;
            int height=Math.Max(32,(int)Math.Ceiling(font.GetHeight(target))*3);
            using(var bitmap=new Bitmap(Math.Max(256,height*8),height))
            {
                bitmap.SetResolution(target.DpiX,target.DpiY);
                using(var graphics=Graphics.FromImage(bitmap))
                {
                    graphics.Clear(paper);
                    TextFormatFlags flags=TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
                    if(noPadding)flags|=TextFormatFlags.NoPadding;
                    TextRenderer.DrawText(graphics,sample,font,new Rectangle(8,0,bitmap.Width-16,height),ink,flags);
                }
                result=0;bool found=false;
                for(int x=0;x<bitmap.Width&&!found;x++)for(int y=0;y<height;y++)
                {Color c=bitmap.GetPixel(x,y);if(Math.Abs(c.R-paper.R)>32||Math.Abs(c.G-paper.G)>32||Math.Abs(c.B-paper.B)>32){result=x-8;found=true;break;}}
            }
            cache[key]=result;return result;
        }
    }

    internal sealed class FlushLabel : HoverFreeLabel
    {
        public bool SingleLine { get; set; }
        internal Func<Graphics,int> InkLeft { get; set; }
        internal bool WrapLines { get; set; }
        internal bool WrapLongWords { get; set; }

        internal string VisibleText(Graphics graphics, int width)
        {
            if (!WrapLongWords || String.IsNullOrEmpty(Text) || width < 1) return Text;
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            var result = new System.Text.StringBuilder(Text.Length);
            int position = 0;
            while (position < Text.Length)
            {
                if (Char.IsWhiteSpace(Text[position])) { result.Append(Text[position++]); continue; }
                int start = position;
                while (position < Text.Length && !Char.IsWhiteSpace(Text[position])) position++;
                string word = Text.Substring(start, position - start);
                if (word.Length < 2 || TextRenderer.MeasureText(graphics, word, Font, Size.Empty, flags).Width <= width)
                {
                    result.Append(word);
                    continue;
                }
                int[] boundaries = System.Globalization.StringInfo.ParseCombiningCharacters(word);
                for (int offset = 0; offset < boundaries.Length;)
                {
                    int end = offset + 1;
                    while (end < boundaries.Length && TextRenderer.MeasureText(graphics,
                        word.Substring(boundaries[offset], (end + 1 == boundaries.Length ? word.Length : boundaries[end + 1]) - boundaries[offset]),
                        Font, Size.Empty, flags).Width <= width) end++;
                    if (offset > 0) result.AppendLine();
                    int last = end == boundaries.Length ? word.Length : boundaries[end];
                    result.Append(word, boundaries[offset], last - boundaries[offset]);
                    offset = end;
                }
            }
            return result.ToString();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            TextFormatFlags flags = TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                (SingleLine ? TextFormatFlags.SingleLine : TextFormatFlags.WordBreak);
            if (TextAlign == ContentAlignment.MiddleLeft && !WrapLines) flags |= TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            if (AutoEllipsis) flags |= TextFormatFlags.EndEllipsis;
            Rectangle bounds=ClientRectangle;
            if(InkLeft!=null&&!String.IsNullOrEmpty(Text))
            {
                int shift=InkLeft(e.Graphics)-TextInkMetrics.Left(Text,Font,e.Graphics,true,ForeColor,BackColor);
                bounds.X+=shift;bounds.Width-=shift;
            }
            string text = VisibleText(e.Graphics, bounds.Width);
            if(WrapLines)
            {
                int height=TextRenderer.MeasureText(e.Graphics,text,Font,new Size(Math.Max(1,bounds.Width),Int32.MaxValue),flags).Height;
                bounds.Y+=Math.Max(0,(bounds.Height-height)/2);
            }
            TextRenderer.DrawText(e.Graphics, text, Font, bounds, ForeColor, flags);
        }
    }

    internal sealed class BrandMotion : IDisposable
    {
        private readonly Control owner;
        private readonly Timer timer = new Timer { Interval = 15 };
        private float target;
        public float Value { get; private set; }
        public BrandMotion(Control control)
        {
            owner = control;
            timer.Tick += delegate {
                float delta = target - Value;
                Value = Math.Abs(delta) < .015F ? target : Value + delta * .28F;
                owner.Invalidate();
                if (Value == target) timer.Stop();
            };
        }
        public void Move(float value)
        {
            target = value;
            if (!owner.Visible || !owner.IsHandleCreated || !SystemInformation.IsMenuAnimationEnabled)
            { Value = target; timer.Stop(); owner.Invalidate(); }
            else timer.Start();
        }
        public void Dispose() { timer.Dispose(); }
        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R+(b.R-a.R)*t), (int)(a.G+(b.G-a.G)*t), (int)(a.B+(b.B-a.B)*t));
        }
    }

    internal static class ChoiceMark
    {
        internal static void DrawCell(Graphics graphics, Rectangle cell, ThemePalette palette, bool selected,
            bool enabled = true, bool radio = false)
        {
            var bounds = CellBounds(graphics, cell);
            if (!bounds.IsEmpty)
                Draw(graphics, bounds, palette, selected ? CheckState.Checked : CheckState.Unchecked, enabled, radio, false);
        }

        internal static void DrawDash(Graphics graphics, Rectangle cell, Font font, Color ink)
        {
            TextRenderer.DrawText(graphics, "—", font, cell, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform);
        }

        internal static void DrawUnavailable(Graphics graphics, Rectangle cell, ThemePalette palette)
        {
            var bounds = CellBounds(graphics, cell);
            if (!bounds.IsEmpty)
                Draw(graphics, bounds, palette, CheckState.Unchecked, false, false, false, unavailable: true);
        }

        private static Rectangle CellBounds(Graphics graphics, Rectangle cell)
        {
            int target = (int)Math.Round(18 * graphics.DpiX / 96F);
            int size = Math.Min(target, Math.Min(cell.Width, cell.Height) - 4);
            if (size < 4) return Rectangle.Empty;
            return new Rectangle(cell.Left + (cell.Width - size) / 2, cell.Top + (cell.Height - size) / 2, size, size);
        }

        private const TextFormatFlags WrappedCaptionFlags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl |
            TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsTranslateTransform;

        internal static int MeasureWrappedCaption(Graphics graphics, ButtonBase control)
        {
            float scale = graphics.DpiX / 96F;
            int labelLeft = 1 + (int)Math.Round(20 * scale) + (int)Math.Round(9 * scale);
            return TextRenderer.MeasureText(graphics, control.Text, control.Font,
                new Size(Math.Max(1, control.Width - labelLeft), Int32.MaxValue), WrappedCaptionFlags).Height;
        }

        internal static Rectangle DrawLabeled(PaintEventArgs e, ButtonBase control, ThemePalette palette,
            CheckState value, bool radio, bool highlighted, bool wrapCaption = false, HorizontalAlignment captionAlignment = HorizontalAlignment.Left)
        {
            var p = palette ?? ThemePalette.Create(true);
            e.Graphics.Clear(control.BackColor);
            float scale = e.Graphics.DpiX / 96F;
            int size = Math.Min((int)Math.Round(20 * scale), Math.Min(control.Width - 2, control.Height - 4));
            if (size < 4) return Rectangle.Empty;
            int offset = 0;
            if (wrapCaption && captionAlignment != HorizontalAlignment.Left)
            {
                int leftInset = 1 + size + (int)Math.Round(9 * scale);
                int available = Math.Max(1, control.Width - leftInset);
                int measured = TextRenderer.MeasureText(e.Graphics, control.Text, control.Font,
                    new Size(available, Int32.MaxValue), WrappedCaptionFlags).Width;
                offset = Math.Max(0, available - measured);
                if (captionAlignment == HorizontalAlignment.Center) offset /= 2;
            }
            var box = new Rectangle(1 + offset, (control.Height - size) / 2, size, size);
            Draw(e.Graphics, box, p, value, control.Enabled, radio, highlighted);
            int labelLeft = box.Right + (int)Math.Round(9 * scale);
            var label = new Rectangle(labelLeft, 0, Math.Max(0, control.Width - labelLeft), control.Height);
            var ink = control.Enabled ? p.Text : p.Muted;
            if (wrapCaption && label.Width > 0)
            {
                int height = MeasureWrappedCaption(e.Graphics, control);
                var textBounds = new Rectangle(label.Left, Math.Max(0, (label.Height - height) / 2), label.Width, height);
                TextRenderer.DrawText(e.Graphics, control.Text, control.Font, textBounds, ink, WrappedCaptionFlags);
            }
            else
            {
                TextRenderer.DrawText(e.Graphics, control.Text, control.Font, label, ink, TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                    TextFormatFlags.PreserveGraphicsTranslateTransform);
            }
            return label;
        }

        private static void Draw(Graphics graphics, Rectangle bounds, ThemePalette palette, CheckState value,
            bool enabled, bool radio, bool highlighted, bool unavailable = false)
        {
            bool marked = unavailable || value != CheckState.Unchecked;
            Color fill = unavailable ? palette.UnavailableChoiceSurface :
                !enabled ? palette.DisabledSurface : marked ? palette.Accent : palette.Surface;
            Color edge = unavailable ? palette.UnavailableChoiceBorder :
                !enabled ? palette.Border : marked ? palette.Accent : highlighted ? palette.Good : palette.ChoiceBorder;
            Color ink = unavailable ? palette.Danger : enabled ? palette.AccentText : palette.DisabledText;
            var state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = graphics.DpiX / 96F;
                using (var outline = new Pen(edge, Math.Max(1F, scale)))
                using (var background = new SolidBrush(fill))
                {
                    if (radio)
                    {
                        graphics.FillEllipse(background, bounds);
                        graphics.DrawEllipse(outline, bounds);
                    }
                    else
                    {
                        using (var shape = BrandButton.RoundRect(bounds, Math.Min(3F * scale, bounds.Width / 4F)))
                        {
                            graphics.FillPath(background, shape);
                            graphics.DrawPath(outline, shape);
                        }
                    }
                }
                if (!marked) return;
                float size = bounds.Width;
                float x = bounds.Left, y = bounds.Top;
                if (radio)
                {
                    using (var dot = new SolidBrush(ink))
                        graphics.FillEllipse(dot, x + .32F * size, y + .32F * size, .36F * size, .36F * size);
                }
                else
                {
                    using (var pen = new Pen(ink, Math.Max(1F, .115F * size))
                    { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        if (unavailable)
                        {
                            graphics.DrawLine(pen, x + .32F * size, y + .32F * size, x + .68F * size, y + .68F * size);
                            graphics.DrawLine(pen, x + .32F * size, y + .68F * size, x + .68F * size, y + .32F * size);
                        }
                        else if (value == CheckState.Indeterminate)
                            graphics.DrawLine(pen, x + .27F * size, y + .5F * size, x + .73F * size, y + .5F * size);
                        else
                            graphics.DrawLines(pen, new[] {
                                new PointF(x + .24F * size, y + .51F * size),
                                new PointF(x + .43F * size, y + .69F * size),
                                new PointF(x + .76F * size, y + .32F * size)
                            });
                    }
                }
            }
            finally { graphics.Restore(state); }
        }
    }

    internal class BrandCheckBox : CheckBox
    {
        public ThemePalette Palette;
        internal bool WrapCaption { get; set; }
        internal HorizontalAlignment CaptionAlignment { get; set; }
        private bool hovered;

        public BrandCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnCheckStateChanged(EventArgs e) { base.OnCheckStateChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var label = ChoiceMark.DrawLabeled(e, this, Palette, CheckState, false, Focused || hovered, WrapCaption, CaptionAlignment);
            if (Enabled && Focused && ShowFocusCues && !label.IsEmpty)
                ThemePalette.DrawFocusOutline(e.Graphics, label, Palette == null || Palette.Dark);
        }
    }

    internal sealed class BrandRadioButton : RadioButton
    {
        public ThemePalette Palette;
        private bool hovered;

        public BrandRadioButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var value = Checked ? CheckState.Checked : CheckState.Unchecked;
            var label = ChoiceMark.DrawLabeled(e, this, Palette, value, true, Focused || hovered);
            if (Enabled && Focused && ShowFocusCues && !label.IsEmpty)
                ThemePalette.DrawFocusOutline(e.Graphics, label, Palette == null || Palette.Dark);
        }
    }

    internal sealed class RefreshToggle : CheckBox
    {
        public ThemePalette Palette;
        private readonly BrandMotion motion;
        public RefreshToggle()
        {
            motion = new BrandMotion(this);
            AutoSize = false;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.CheckButton;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); if (motion != null) motion.Move(Checked ? 1 : 0); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) motion.Dispose(); base.Dispose(disposing); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            ThemePalette p = Palette ?? ThemePalette.Create(true);
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = e.Graphics.DpiX / 96F;
            int width = (int)Math.Round(42 * scale), height = (int)Math.Round(22 * scale);
            Rectangle track = new Rectangle(1, (Height - height) / 2, width, height);
            Color top = Enabled ? BrandMotion.Mix(BrandButton.SecondaryFill, BrandButton.PrimaryFill, motion.Value) : p.DisabledSurface;
            Color bottom = Enabled ? BrandMotion.Mix(BrandButton.SecondaryEnd, BrandButton.PrimaryEnd, motion.Value) : top;
            using (var shape = BrandButton.RoundRect(track, height / 2F))
            using (var fill = new LinearGradientBrush(track, top, bottom, LinearGradientMode.Vertical))
            using (var edge = new Pen(Enabled ? (Focused && ShowFocusCues ? ThemePalette.SeaWaveColor(true) : Checked ? BrandButton.PrimaryBorder : BrandButton.SecondaryBorder) : p.Border))
            { e.Graphics.FillPath(fill, shape); e.Graphics.DrawPath(edge, shape); }
            int inset = Math.Max(2, (int)(3 * scale)), diameter = height - 2 * inset;
            using (var thumb = new SolidBrush(!Enabled ? p.DisabledText : BrandMotion.Mix(BrandButton.SecondaryInk, Color.White, motion.Value)))
                e.Graphics.FillEllipse(thumb, track.Left + inset + (track.Width - inset * 2 - diameter) * motion.Value,
                    track.Top + inset, diameter, diameter);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(track.Right + (int)(8 * scale), 0,
                Math.Max(1, Width - track.Right - (int)(8 * scale)), Height), Enabled ? p.Text : p.DisabledText,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        }
    }

    internal sealed class ThemeToggleButton : Button
    {
        internal static Size StandardSize(float scale)
        {
            return new Size((int)Math.Round(86 * scale), (int)Math.Round(30 * scale));
        }

        public ThemePalette Palette;
        public bool Dark;
        private readonly BrandMotion hoverMotion, pressMotion;

        public ThemeToggleButton()
        {
            hoverMotion = new BrandMotion(this); pressMotion = new BrandMotion(this);
            Size = StandardSize(1F);
            Text = String.Empty;
            AccessibleRole = AccessibleRole.PushButton;
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hoverMotion.Move(1); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hoverMotion.Move(0); pressMotion.Move(0); Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void Dispose(bool disposing) { if (disposing) { hoverMotion.Dispose(); pressMotion.Dispose(); } base.Dispose(disposing); }
        protected override void OnMouseDown(MouseEventArgs e) { if (Enabled && e.Button == MouseButtons.Left) pressMotion.Move(1); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressMotion.Move(0); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) pressMotion.Move(0); base.OnMouseCaptureChanged(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (Enabled && e.KeyCode == Keys.Space) pressMotion.Move(1); base.OnKeyDown(e); }
        protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Space) pressMotion.Move(0); base.OnKeyUp(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            ThemePalette p = Palette ?? ThemePalette.Create(true);
            e.Graphics.Clear(Parent == null ? p.Canvas : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = e.Graphics.DpiX / 96F;
            Rectangle bounds = new Rectangle(1, 1, Math.Max(2, Width - 3), Math.Max(2, Height - 3));
            bool focus = Enabled && Focused && ShowFocusCues;
            Color top = BrandMotion.Mix(BrandButton.SecondaryFill, Color.White, .05F * hoverMotion.Value);
            Color bottom = BrandMotion.Mix(BrandButton.SecondaryEnd, Color.White, .05F * hoverMotion.Value);
            if (Enabled)
            {
                top = BrandMotion.Mix(top, Color.Black, .12F * pressMotion.Value);
                bottom = BrandMotion.Mix(bottom, Color.Black, .12F * pressMotion.Value);
            }
            using (GraphicsPath path = BrandButton.RoundRect(bounds, bounds.Height / 2F))
            using (Brush fill = new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical))
            using (Pen edge = new Pen(focus ? ThemePalette.SeaWaveColor(true) : BrandButton.SecondaryBorder))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(edge, path);
            }
            float radius = Math.Min(bounds.Height - 6F * scale, bounds.Width / 2F - 4F * scale) / 2F;
            float left = bounds.Left + bounds.Width * 0.25F;
            float right = bounds.Left + bounds.Width * 0.75F;
            float centerY = bounds.Top + bounds.Height / 2F;
            float active = Dark ? right : left;
            using (Brush fill = new SolidBrush(BrandButton.PrimaryFill))
                e.Graphics.FillEllipse(fill, active - radius, centerY - radius, radius * 2, radius * 2);

            Color sunColor = Dark ? BrandButton.SecondaryInk : Color.White;
            using (Pen pen = new Pen(sunColor, Math.Max(1.3F, 1.5F * scale)))
            {
                e.Graphics.DrawEllipse(pen, left - 3.8F * scale, centerY - 3.8F * scale, 7.6F * scale, 7.6F * scale);
                for (int i = 0; i < 8; i++)
                {
                    double angle = i * Math.PI / 4F;
                    e.Graphics.DrawLine(pen,
                        left + (float)Math.Cos(angle) * 6F * scale, centerY + (float)Math.Sin(angle) * 6F * scale,
                        left + (float)Math.Cos(angle) * 8.1F * scale, centerY + (float)Math.Sin(angle) * 8.1F * scale);
                }
            }
            Color moonColor = Dark ? Color.White : BrandButton.SecondaryInk;
            using (Brush moon = new SolidBrush(moonColor))
            using (Brush cutout = Dark ? (Brush)new SolidBrush(BrandButton.PrimaryFill) : new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical))
            {
                e.Graphics.FillEllipse(moon, right - 7F * scale, centerY - 7F * scale, 14F * scale, 14F * scale);
                e.Graphics.FillEllipse(cutout, right - 2F * scale, centerY - 9F * scale, 12F * scale, 12F * scale);
            }
        }
    }

    internal sealed class BrandButton : Button
    {
        public ThemePalette Palette;
        public bool Primary, Destructive;
        internal bool LauncherAccent { get; set; }
        public bool Selected { get; set; }
        public bool HideFocusOutline { get; set; }
        public bool KeepCustomColorsWhenDisabled { get; set; }
        internal bool KeepAppearanceWhileModal { get; set; }
        public Color? FillOverride { get; set; }
        public Color? GradientEndOverride { get; set; }
        public Color? TextOverride { get; set; }
        public Color? BorderOverride { get; set; }
        public Color? LeadingAccentColor { get; set; }
        private readonly BrandMotion hoverMotion, pressMotion;
        private static readonly Font CaptionFont = new Font("Segoe UI", 10F, FontStyle.Bold);
        internal static readonly Color PrimaryFill = Color.FromArgb(8, 125, 115);
        internal static readonly Color PrimaryEnd = Color.FromArgb(4, 91, 84);
        internal static readonly Color PrimaryBorder = Color.FromArgb(44, 180, 161);
        internal static readonly Color SecondaryFill = Color.FromArgb(21, 92, 85);
        internal static readonly Color SecondaryEnd = Color.FromArgb(8, 46, 48);
        internal static readonly Color SecondaryBorder = Color.FromArgb(53, 140, 129);
        internal static readonly Color SecondaryInk = Color.FromArgb(255, 195, 134);
        private Bitmap surface;
        private Color surfaceFill, surfaceEdge, surfaceBackground;
        private Color? surfaceGradientEnd;
        private float surfaceDpi;
        private Rectangle surfaceBackdrop;

        public BrandButton()
        {
            hoverMotion = new BrandMotion(this); pressMotion = new BrandMotion(this);
            Font = CaptionFont;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
        }

        protected override void OnClick(EventArgs e)
        {
            using (ApplicationJournal.BeginClick(this)) base.OnClick(e);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            if (!Font.Equals(CaptionFont))
            {
                Font = CaptionFont;
                return;
            }
            base.OnFontChanged(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { hoverMotion.Dispose(); pressMotion.Dispose(); }
            base.Dispose(disposing);
            if (disposing && surface != null) { surface.Dispose(); surface = null; }
        }

        protected override void OnMouseEnter(EventArgs e) { hoverMotion.Move(1); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hoverMotion.Move(0); pressMotion.Move(0); Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) { hoverMotion.Move(0); pressMotion.Move(0); } Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { pressMotion.Move(0); Invalidate(); base.OnLostFocus(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left && Enabled) pressMotion.Move(1); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressMotion.Move(0); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) pressMotion.Move(0); base.OnMouseCaptureChanged(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space && Enabled) pressMotion.Move(1); base.OnKeyDown(e); }
        protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Space) pressMotion.Move(0); base.OnKeyUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            ThemePalette p = Palette ?? ThemePalette.Create(true);
            Color fill, text, edge;
            Color? gradientEnd;
            ResolveColors(out fill, out text, out edge, out gradientEnd);
            if (Enabled)
            {
                fill = Blend(fill, Color.White, .05F * hoverMotion.Value);
                fill = Blend(fill, Color.Black, .20F * pressMotion.Value);
                if (gradientEnd.HasValue)
                    gradientEnd = Blend(Blend(gradientEnd.Value, Color.White, .05F * hoverMotion.Value),
                        Color.Black, .20F * pressMotion.Value);
            }
            bool focus = Enabled && Focused && ShowFocusCues && !HideFocusOutline;
            if (focus) edge = ThemePalette.SeaWaveColor(true);
            Color background = Parent == null ? p.Canvas : Parent.BackColor;
            EnsureSurface(fill, edge, PaintParentBackground && Parent != null ? Color.Transparent : background, e.Graphics.DpiX, gradientEnd);
            e.Graphics.DrawImageUnscaled(surface, 0, 0);
            int offset = (int)Math.Round(pressMotion.Value * 2 * e.Graphics.DpiX / 96F);
            Rectangle textBounds = new Rectangle(CaptionInsetX, CaptionInsetY + offset,
                Math.Max(1, Width - 2 * CaptionInsetX), Math.Max(1, Height - 2 * CaptionInsetY));
            if (Text == "ⓘ")
            {
                float scale = e.Graphics.DpiX / 96F;
                float x = Width / 2F, y = Height / 2F + offset;
                float radius = 8F * scale;
                var saved = e.Graphics.Save();
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var pen = new Pen(text, 1.35F * scale))
                using (var dot = new SolidBrush(text))
                {
                    e.Graphics.DrawEllipse(pen, x - radius, y - radius, radius * 2, radius * 2);
                    e.Graphics.DrawLine(pen, x, y - .25F * scale, x, y + 4F * scale);
                    e.Graphics.FillEllipse(dot, x - scale, y - 4.25F * scale, 2 * scale, 2 * scale);
                }
                e.Graphics.Restore(saved);
            }
            else
            {
                int captionHeight = TextRenderer.MeasureText(e.Graphics, Text, Font,
                    new Size(textBounds.Width, Int32.MaxValue), CaptionFlags).Height;
                if (captionHeight > Font.Height + 4)
                {
                    textBounds.Y += Math.Max(0, (textBounds.Height - captionHeight) / 2);
                    textBounds.Height = Math.Min(textBounds.Height, captionHeight);
                    TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, text,
                        TextFormatFlags.HorizontalCenter | CaptionFlags);
                }
                else TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | CaptionFlags);
            }
            if (LeadingAccentColor.HasValue)
            {
                int inset = (int)Math.Round(12 * e.Graphics.DpiX / 96F);
                int width = (int)Math.Round(16 * e.Graphics.DpiX / 96F);
                TextRenderer.DrawText(e.Graphics, "!", Font,
                    new Rectangle(inset, offset, width, Height), Enabled || KeepAppearanceWhileModal ? LeadingAccentColor.Value : p.DisabledText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            if (Adornment != null) Adornment(e);
        }

        internal bool PaintParentBackground { get; set; }

        internal Action<PaintEventArgs> Adornment { get; set; }

        internal bool IsExitAction
        {
            get
            {
                string caption = Text.TrimEnd('…', '.');
                return DialogResult == DialogResult.Cancel || caption == "Нет" || caption == "Отмена" ||
                    caption == "Назад" || caption == "В меню" || caption == "Позже" ||
                    caption == "Закрыть" || caption.StartsWith("Закрыть ", StringComparison.Ordinal) ||
                    caption == "Отменить" || caption.StartsWith("Отменить ", StringComparison.Ordinal);
            }
        }

        internal void ResolveColors(out Color fill, out Color text, out Color edge, out Color? gradientEnd)
        {
            if (!Enabled && !KeepAppearanceWhileModal)
            {
                fill = Color.FromArgb(50, 74, 66);
                gradientEnd = Color.FromArgb(32, 47, 44);
                edge = Color.FromArgb(70, 93, 83);
                text = Color.FromArgb(196, 179, 155);
            }
            else if (IsExitAction)
            {
                fill = Color.FromArgb(211, 69, 22);
                gradientEnd = Color.FromArgb(184, 34, 0);
                edge = Color.FromArgb(202, 85, 46);
                text = Color.White;
            }
            else if (Primary && LauncherAccent)
            {
                fill = PrimaryFill;
                gradientEnd = PrimaryEnd;
                edge = PrimaryBorder;
                text = Color.White;
            }
            else if (Destructive)
            {
                fill = Color.FromArgb(54, 38, 40);
                gradientEnd = null;
                edge = Color.FromArgb(181, 103, 101);
                text = Color.FromArgb(255, 177, 174);
            }
            else
            {
                fill = SecondaryFill;
                gradientEnd = SecondaryEnd;
                edge = Selected ? PrimaryBorder : SecondaryBorder;
                text = SecondaryInk;
            }

            if (Enabled || KeepCustomColorsWhenDisabled)
            {
                if (FillOverride.HasValue)
                {
                    fill = FillOverride.Value;
                    gradientEnd = null;
                }
                if (GradientEndOverride.HasValue) gradientEnd = GradientEndOverride.Value;
                if (TextOverride.HasValue) text = TextOverride.Value;
                if (BorderOverride.HasValue) edge = BorderOverride.Value;
            }
        }

        private const int CaptionInsetX = 8, CaptionInsetY = 3;
        private const TextFormatFlags CaptionFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        internal int MeasureCaptionHeight(IDeviceContext context)
        {
            var available = new Size(Math.Max(1, Width - 2 * CaptionInsetX), Int32.MaxValue);
            return 2 * CaptionInsetY + TextRenderer.MeasureText(context, Text, Font, available, CaptionFlags).Height;
        }

        private void EnsureSurface(Color fill, Color edge, Color background, float dpi, Color? gradientEnd)
        {
            bool useBackdrop = background.A == 0 && Parent != null;
            Rectangle backdrop = useBackdrop ? new Rectangle(Location, Parent.ClientSize) : Rectangle.Empty;
            if (surface != null && surface.Size == ClientSize && surfaceFill == fill &&
                surfaceEdge == edge && surfaceBackground == background && surfaceDpi == dpi && surfaceGradientEnd == gradientEnd &&
                surfaceBackdrop == backdrop) return;
            if (surface != null) { surface.Dispose(); surface = null; }
            int width = Math.Max(1, Width), height = Math.Max(1, Height);
            var outer = new Rectangle(1, 1, Math.Max(0, width - 2), Math.Max(0, height - 2));
            var inner = Rectangle.Inflate(outer, -1, -1);
            float radius = Math.Min(6F * dpi / 96F, Math.Min(outer.Width, outer.Height) / 2F);
            int[] pixels = new int[width * height];
            for (int y = 0; y < height; y++)
            {
                Color rowFill = gradientEnd.HasValue
                    ? Blend(fill, gradientEnd.Value, Math.Min(1F, Math.Max(0F, (y - outer.Top) / (float)Math.Max(1, outer.Height - 1))))
                    : fill;
                for (int x = 0; x < width; x++)
                {
                    // Area coverage at 8x8 subpixel precision, without a blur/resampling filter.
                    // Only corner pixels need sampling; straight edges remain exact whole pixels.
                    float outside = Coverage(x, y, outer, radius);
                    float inside = edge == fill ? outside : Coverage(x, y, inner, Math.Max(0, radius - 1));
                    float border = outside - inside, canvas = 1F - outside;
                    if (background.A == 0)
                    {
                        pixels[y * width + x] = Color.FromArgb((int)Math.Round(outside * 255),
                            Blend(edge, rowFill, outside == 0 ? 0 : inside / outside)).ToArgb();
                        continue;
                    }
                    pixels[y * width + x] = Color.FromArgb(
                        (int)Math.Round(rowFill.R * inside + edge.R * border + background.R * canvas),
                        (int)Math.Round(rowFill.G * inside + edge.G * border + background.G * canvas),
                        (int)Math.Round(rowFill.B * inside + edge.B * border + background.B * canvas)).ToArgb();
                }
            }
            surface = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var data = surface.LockBits(new Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try { System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
            finally { surface.UnlockBits(data); }
            if (useBackdrop)
            {
                using (var foreground = surface)
                {
                    surface = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    surface.SetResolution(dpi, dpi);
                    using (var graphics = Graphics.FromImage(surface))
                    {
                        graphics.TranslateTransform(-Left, -Top);
                        using (var args = new PaintEventArgs(graphics, Bounds)) InvokePaintBackground(Parent, args);
                        graphics.ResetTransform();
                        graphics.DrawImageUnscaled(foreground, 0, 0);
                    }
                }
            }
            surfaceFill = fill; surfaceEdge = edge; surfaceBackground = background; surfaceDpi = dpi;
            surfaceGradientEnd = gradientEnd;
            surfaceBackdrop = backdrop;
        }

        private static float Coverage(int x, int y, Rectangle box, float radius)
        {
            if (box.Width <= 0 || box.Height <= 0 || x < box.Left || x >= box.Right || y < box.Top || y >= box.Bottom) return 0;
            if (radius <= 0 || (x >= box.Left + radius && x + 1 <= box.Right - radius) ||
                (y >= box.Top + radius && y + 1 <= box.Bottom - radius)) return 1;
            int count = 0;
            for (int sy = 0; sy < 8; sy++)
                for (int sx = 0; sx < 8; sx++)
                {
                    float px = x + (sx + 0.5F) / 8F, py = y + (sy + 0.5F) / 8F;
                    float cx = Math.Max(box.Left + radius, Math.Min(px, box.Right - radius));
                    float cy = Math.Max(box.Top + radius, Math.Min(py, box.Bottom - radius));
                    if ((px - cx) * (px - cx) + (py - cy) * (py - cy) <= radius * radius) count++;
                }
            return count / 64F;
        }

        internal static GraphicsPath RoundRect(Rectangle bounds, float radius)
        {
            float diameter = Math.Min(radius * 2F, Math.Min(bounds.Width, bounds.Height));
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Color Blend(Color a, Color b, float weight)
        {
            return Color.FromArgb((int)(a.R * (1 - weight) + b.R * weight), (int)(a.G * (1 - weight) + b.G * weight), (int)(a.B * (1 - weight) + b.B * weight));
        }
    }
}

namespace ServiceTool
{
    // Win32 forces gray text on a disabled EDIT. Preserve the themed text when
    // a modal window locks its owner, while keeping the original edit disabled.
    internal class ThemeTextBox : TextBox
    {
        private const int PaintMessage = 0x000F, EraseBackground = 0x0014, Print = 0x0317, PrintClient = 0x0318;
        private const int FirstVisibleLine = 0x00CE;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct EditPaint
        {
            internal IntPtr Dc;
            internal int Erase;
            internal Rectangle Area;
            internal int Restore, Update;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValArray, SizeConst = 32)]
            internal byte[] Reserved;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out EditPaint paint);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref EditPaint paint);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void WndProc(ref Message message)
        {
            if (!Enabled && Parent != null && !Parent.Enabled)
            {
                if (message.Msg == EraseBackground) { message.Result = (IntPtr)1; return; }
                if (message.Msg == PaintMessage && message.WParam == IntPtr.Zero)
                {
                    EditPaint paint;
                    IntPtr dc = BeginPaint(Handle, out paint);
                    try { if (dc != IntPtr.Zero) using (var graphics = Graphics.FromHdc(dc)) PaintLockedText(graphics); }
                    finally { EndPaint(Handle, ref paint); }
                    return;
                }
                if ((message.Msg == PrintClient || message.Msg == Print || message.Msg == PaintMessage) && message.WParam != IntPtr.Zero)
                {
                    using (var graphics = Graphics.FromHdc(message.WParam)) PaintLockedText(graphics);
                    return;
                }
            }
            base.WndProc(ref message);
        }

        private void PaintLockedText(Graphics graphics)
        {
            using (var brush = new SolidBrush(BackColor)) graphics.FillRectangle(brush, ClientRectangle);
            string value = UseSystemPasswordChar || PasswordChar != '\0' ? new string('●', TextLength) : Text;
            if (value.Length == 0) return;
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping;
            int first = Math.Max(0, SendMessage(Handle, FirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32());
            if (!Multiline)
            {
                int start = Math.Min(first, value.Length - 1);
                var position = GetPositionFromCharIndex(start);
                var alignment = TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right :
                    TextAlign == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left;
                int left = Math.Max(0, Math.Min(position.X, ClientSize.Width));
                if (TextAlign != HorizontalAlignment.Left) left = 0;
                TextRenderer.DrawText(graphics, value.Substring(start), Font,
                    new Rectangle(left, 0, ClientSize.Width - left, ClientSize.Height), ForeColor,
                    flags | alignment | TextFormatFlags.VerticalCenter);
                return;
            }
            for (int line = first; ; line++)
            {
                int start = GetFirstCharIndexFromLine(line);
                if (start < 0 || start >= value.Length) break;
                Point position = GetPositionFromCharIndex(start);
                if (position.Y >= ClientSize.Height) break;
                int next = GetFirstCharIndexFromLine(line + 1);
                int end = next < 0 ? value.Length : Math.Min(next, value.Length);
                if (end <= start) break;
                TextRenderer.DrawText(graphics, value.Substring(start, end - start).TrimEnd('\r', '\n'), Font,
                    position, ForeColor, flags);
            }
        }
    }

    // Retain the native edit behavior, selection and password masking; paint only its border.
    internal sealed class BrandTextBox : ThemeTextBox
    {
        private ThemePalette palette;
        internal bool KeepCaretOnFocus;
        internal event EventHandler PaletteChanged;
        public ThemePalette Palette
        {
            get { return palette; }
            set
            {
                palette=value;
                var changed=PaletteChanged;
                if(changed!=null)changed(this,EventArgs.Empty);
            }
        }
        public BrandTextBox() { BorderStyle=BorderStyle.None; }

        protected override void OnGotFocus(EventArgs e)
        {
            int caret = SelectionStart;
            base.OnGotFocus(e);
            if (KeepCaretOnFocus) Select(caret, 0);
        }
    }
    // Keep the native popup and keyboard behavior with a palette-aware border.
    internal sealed class BrandComboBox : ComboBox
    {
        private readonly PopupFrame popupFrame;
        internal bool UseManagedPopup;
        internal bool SelectOnlyFromPopup;
        internal bool HideSelectedText;
        internal bool LiveManagedItems;
        internal event EventHandler EmptyManagedPopupRequested;
        private ToolStripDropDown managedPopup;
        private Action<object> appendManagedPopupItem;
        private Action refreshManagedPopupItems;
        private int? ownerDismissMessageTime;
        public ThemePalette Palette;
        public bool HoverHighlight = false;
        private bool hovered;
        private const int WM_PAINT = 0x000F;
        private const int WM_PRINT = 0x0317;
        private const int WM_PRINTCLIENT = 0x0318;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct NativeRectangle
        {
            public int Left, Top, Right, Bottom;
            public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct ComboBoxInformation
        {
            public int Size;
            public NativeRectangle Item, Button;
            public int ButtonState;
            public IntPtr ComboHandle, ItemHandle, ListHandle;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool GetComboBoxInfo(IntPtr comboHandle, ref ComboBoxInformation information);
        [System.Runtime.InteropServices.DllImport("uxtheme.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr window,string application,string identifiers);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetMessageTime();

        public BrandComboBox()
        {
            popupFrame=new PopupFrame(this);
            SetStyle(ControlStyles.ResizeRedraw|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer, true);FlatStyle=FlatStyle.Flat;
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e);SetWindowTheme(Handle,String.Empty,String.Empty);BindPopup(); }
        protected override void OnMouseEnter(EventArgs e) { hovered = true;if(HoverHighlight)Invalidate();base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false;if(HoverHighlight)Invalidate();base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        private void BindPopup() {
            if (popupFrame == null) return;
            var info=new ComboBoxInformation();info.Size=System.Runtime.InteropServices.Marshal.SizeOf(typeof(ComboBoxInformation));
            if(GetComboBoxInfo(Handle,ref info)&&info.ListHandle!=IntPtr.Zero){popupFrame.Bind(info.ListHandle);}
        }
        protected override void OnDropDown(EventArgs e) {
            if (!UseManagedPopup) { BindPopup(); popupFrame.ApplyTheme(); }
            base.OnDropDown(e);
            Invalidate();
        }
        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (managedPopup != null) managedPopup.Close();
            if (popupFrame != null) popupFrame.Detach();
            base.OnHandleDestroyed(e);
        }

        private sealed class FlatPopupRenderer : ToolStripRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                using (var fill = new SolidBrush(e.ToolStrip.BackColor))
                    e.Graphics.FillRectangle(fill, e.AffectedBounds);
            }
        }

        internal void AddManagedItem(object item)
        {
            Items.Add(item);
            if (appendManagedPopupItem != null) appendManagedPopupItem(item);
        }

        internal void ReplaceChoices(string[] values, string selected)
        {
            int target = Array.IndexOf(values, selected);
            if (target < 0 && selected != null)
                target = Array.FindIndex(values, value => String.Equals(value, selected, StringComparison.OrdinalIgnoreCase));
            bool same = Items.Count == values.Length;
            for (int i = 0; same && i < values.Length; i++) same = String.Equals(GetItemText(Items[i]), values[i], StringComparison.Ordinal);
            if (same)
            {
                if (SelectedIndex != target) SelectedIndex = target;
                return;
            }

            BeginUpdate();
            try
            {
                Items.Clear();
                Items.AddRange(values);
                SelectedIndex = target;
                if (refreshManagedPopupItems != null) refreshManagedPopupItems();
            }
            finally { EndUpdate(); }
        }

        private void ShowManagedPopup()
        {
            if (!Enabled || managedPopup != null || Palette == null) return;
            if (Items.Count == 0)
            {
                var request = EmptyManagedPopupRequested;
                if (request != null) request(this, EventArgs.Empty);
                return;
            }
            OnDropDown(EventArgs.Empty);
            int rowHeight = Math.Max(ItemHeight, Font.Height + 8);
            int width = Math.Max(Width, DropDownWidth);
            int maxRows = Math.Max(1, MaxDropDownItems);
            Point below = PointToScreen(new Point(0, Height));
            Point above = PointToScreen(Point.Empty);
            Rectangle work = Screen.FromControl(this).WorkingArea;
            int belowSpace = work.Bottom - below.Y, aboveSpace = above.Y - work.Top;
            bool openAbove = LiveManagedItems ? maxRows * rowHeight + 2 > belowSpace && aboveSpace > belowSpace
                : Math.Min(Items.Count, maxRows) * rowHeight + 2 > belowSpace;
            if (LiveManagedItems)
                maxRows = Math.Max(1, Math.Min(maxRows, ((openAbove ? aboveSpace : belowSpace) - 2) / rowHeight));
            int visibleRows = Math.Min(Items.Count, maxRows);
            var list = new ServiceGrid
            {
                Dock = DockStyle.Fill, Font = Font, BackgroundColor = Palette.SurfaceAlt,
                BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.None, ColumnHeadersVisible = false,
                RowHeadersVisible = false, ReadOnly = true, MultiSelect = false,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                AllowUserToResizeColumns = false, CellBorderStyle = DataGridViewCellBorderStyle.None,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, TouchScrollingEnabled = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            list.RowTemplate.Height = rowHeight;
            list.DefaultCellStyle.BackColor = Palette.SurfaceAlt;
            list.DefaultCellStyle.ForeColor = Palette.Text;
            list.DefaultCellStyle.SelectionBackColor = Palette.RowSelection;
            list.DefaultCellStyle.SelectionForeColor = Palette.Text;
            list.DefaultCellStyle.Padding = new Padding(5, 0, 5, 0);
            list.Columns.Add("item", "");
            foreach (object item in Items) list.Rows.Add(GetItemText(item));
            var viewport = new Panel { BackColor = Palette.SurfaceAlt };
            viewport.Controls.Add(list);
            if (LiveManagedItems || Items.Count > visibleRows)
            {
                var scroll = new LibraryGridScrollBar { Palette = Palette, Dock = DockStyle.Right, Width = 14, UseCardBackground = true };
                viewport.Controls.Add(scroll);
                scroll.Bind(list);
            }

            var popup = new ToolStripDropDown
            {
                ShowItemToolTips = false,
                AutoSize = false, Padding = new Padding(1), BackColor = Palette.Border,
                Tag = this,
                DropShadowEnabled = false, Renderer = new FlatPopupRenderer(),
                LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow
            };
            int height = visibleRows * rowHeight;
            var host = new ToolStripControlHost(viewport)
            {
                AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty, Size = new Size(width - 2, height)
            };
            popup.Items.Add(host);
            popup.Size = new Size(width, height + 2);
            managedPopup = popup;
            Action fitPopup = () =>
            {
                int grown = Math.Min(Items.Count, maxRows) * rowHeight;
                if (grown == host.Height) return;
                host.Size = new Size(width - 2, grown);
                popup.Size = new Size(width, grown + 2);
                if (openAbove) popup.Top = above.Y - popup.Height;
            };
            if (LiveManagedItems)
                appendManagedPopupItem = item =>
                {
                    using (list.BatchUpdate())
                    {
                        list.Rows.Add(GetItemText(item));
                        fitPopup();
                    }
                };
            refreshManagedPopupItems = () =>
            {
                if (Items.Count == 0) { popup.Close(); return; }
                int scrollRow = list.FirstDisplayedScrollingRowIndex;
                string focused = list.CurrentRow == null ? null : Convert.ToString(list.CurrentRow.Cells[0].Value);
                using (list.BatchUpdate())
                {
                    list.Rows.Clear();
                    int focus = -1;
                    foreach (var item in Items)
                    {
                        string text = GetItemText(item);
                        int idx = list.Rows.Add(text);
                        if (text == focused) focus = idx;
                    }
                    fitPopup();
                    if (focus >= 0) list.CurrentCell = list.Rows[focus].Cells[0];
                    else if (SelectedIndex >= 0) list.CurrentCell = list.Rows[SelectedIndex].Cells[0];
                    else { list.CurrentCell = null; list.ClearSelection(); }
                    if (scrollRow >= 0) list.FirstDisplayedScrollingRowIndex = Math.Min(scrollRow, Items.Count - 1);
                }
            };

            bool committing = false;
            Action<int> commit = row =>
            {
                if (committing || managedPopup != popup || row < 0 || row >= Items.Count) return;
                committing = true;
                object chosen = Items[row];
                popup.Close(ToolStripDropDownCloseReason.ItemClicked);
                int index = IsDisposed || !Enabled ? -1 : Items.IndexOf(chosen);
                if (index < 0) return;
                if (CanFocus) Focus();
                SelectedIndex = index;
                OnSelectionChangeCommitted(EventArgs.Empty);
            };
            list.CellClick += (sender, args) => commit(args.RowIndex);
            list.TouchCellTapped += (sender, args) => commit(args.RowIndex);
            list.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    if (list.CurrentCell != null) commit(list.CurrentCell.RowIndex);
                }
                else if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Up))
                {
                    e.SuppressKeyPress = true;
                    popup.Close();
                    if (CanFocus) Focus();
                }
            };
            popup.Closed += delegate(object sender, ToolStripDropDownClosedEventArgs e)
            {
                managedPopup = null;
                appendManagedPopupItem = null;
                refreshManagedPopupItems = null;
                // ToolStrip can close before the owner processes the same press.
                // Suppress that press only, even when the next press is already queued.
                ownerDismissMessageTime = e.CloseReason == ToolStripDropDownCloseReason.AppClicked &&
                    RectangleToScreen(ClientRectangle).Contains(Cursor.Position) ? (int?)GetMessageTime() : null;
                OnDropDownClosed(EventArgs.Empty);
                if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { popup.Dispose(); });
                else popup.Dispose();
            };
            popup.Show(this, new Point(0, openAbove ? -popup.Height : Height));
            if (SelectedIndex >= 0)
            {
                list.CurrentCell = list.Rows[SelectedIndex].Cells[0];
                list.FirstDisplayedScrollingRowIndex = Math.Min(SelectedIndex, Items.Count - visibleRows);
            }
            else list.ClearSelection();
            list.Focus();
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (UseManagedPopup && (keyData == Keys.F4 || keyData == (Keys.Alt | Keys.Down) ||
                (DropDownStyle == ComboBoxStyle.DropDownList && keyData == Keys.Space) ||
                (SelectOnlyFromPopup && (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Enter))))
            {
                if (managedPopup == null) ShowManagedPopup();
                else managedPopup.Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        protected override void OnDropDownClosed(EventArgs e) { Invalidate(); base.OnDropDownClosed(e); }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct PaintInfo {public IntPtr Dc;public int Erase;public Rectangle Bounds;public int Restore,Update;[System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValArray,SizeConst=32)]public byte[] Reserved;}
        [System.Runtime.InteropServices.DllImport("user32.dll")]private static extern IntPtr BeginPaint(IntPtr handle,out PaintInfo info);
        [System.Runtime.InteropServices.DllImport("user32.dll")]private static extern bool EndPaint(IntPtr handle,ref PaintInfo info);
        protected override void WndProc(ref Message message)
        {
            if (UseManagedPopup)
            {
                switch (message.Msg)
                {
                    case 0x020A: // WM_MOUSEWHEEL
                    case 0x0102: // WM_CHAR
                        if (SelectOnlyFromPopup) return;
                        break;
                    case 0x0100: // WM_KEYDOWN for native ComboBox input keys
                        if (SelectOnlyFromPopup)
                        {
                            Keys key = (Keys)message.WParam.ToInt32();
                            if (key == Keys.Up || key == Keys.Down || key == Keys.Home || key == Keys.End ||
                                key == Keys.PageUp || key == Keys.PageDown)
                            {
                                ShowManagedPopup();
                                return;
                            }
                        }
                        break;
                    case 0x014F: // CB_SHOWDROPDOWN
                        if (message.WParam == IntPtr.Zero) { if (managedPopup != null) managedPopup.Close(); }
                        else ShowManagedPopup();
                        message.Result = (IntPtr)1;
                        return;
                    case 0x0157: // CB_GETDROPPEDSTATE
                        message.Result = managedPopup != null ? (IntPtr)1 : IntPtr.Zero;
                        return;
                    case 0x0201: // WM_LBUTTONDOWN
                    case 0x0203: // WM_LBUTTONDBLCLK replaces the second WM_LBUTTONDOWN
                        int point = unchecked((int)message.LParam.ToInt64());
                        if (DropDownStyle == ComboBoxStyle.DropDown &&
                            !DropDownButtonRectangle().Contains((short)(point & 0xffff), (short)(point >> 16))) break;
                        bool alreadyDismissed = ownerDismissMessageTime == GetMessageTime();
                        ownerDismissMessageTime = null;
                        if (alreadyDismissed) return;
                        if (managedPopup != null) managedPopup.Close();
                        else
                        {
                            if (CanFocus) Focus();
                            ShowManagedPopup();
                        }
                        return;
                    case 0x0202: // WM_LBUTTONUP
                        if (DropDownStyle == ComboBoxStyle.DropDownList) return;
                        break;
                }
            }
            if(Palette!=null&&DropDownStyle==ComboBoxStyle.DropDownList&&message.Msg==WM_PAINT){PaintInfo paint;IntPtr dc=BeginPaint(Handle,out paint);try{using(var graphics=Graphics.FromHdc(dc))PaintChrome(graphics);}finally{EndPaint(Handle,ref paint);}return;}
            if(Palette!=null&&DropDownStyle==ComboBoxStyle.DropDownList&&message.Msg==0x14){message.Result=(IntPtr)1;return;}
            if (Palette != null && popupFrame != null && message.Msg == 0x0134)
            {
                IntPtr brush = popupFrame.BackgroundBrush();
                if (brush != IntPtr.Zero) { message.Result = brush; return; }
            }
            if (Palette != null && DropDownStyle == ComboBoxStyle.DropDownList &&
                (message.Msg == WM_PRINT || message.Msg == WM_PRINTCLIENT) && message.WParam != IntPtr.Zero)
            {
                using (Graphics graphics = Graphics.FromHdc(message.WParam)) PaintChrome(graphics);
                return;
            }
            base.WndProc(ref message);
            if (Palette == null || DropDownStyle == ComboBoxStyle.Simple || IsDisposed) return;
            if ((message.Msg == WM_PRINT || message.Msg == WM_PRINTCLIENT) && message.WParam != IntPtr.Zero)
            {
                using (Graphics graphics = Graphics.FromHdc(message.WParam)) PaintChrome(graphics);
            }
            else if (message.Msg == WM_PAINT && IsHandleCreated)
            {
                using (Graphics graphics = Graphics.FromHwnd(Handle)) PaintChrome(graphics);
            }
        }

        private void PaintChrome(Graphics graphics)
        {
            if (ClientSize.Width < 4 || ClientSize.Height < 4) return;
            ThemePalette p = Palette;
            Rectangle button = DropDownButtonRectangle();
              if(DropDownStyle==ComboBoxStyle.DropDownList)
              {
                  Color surface=Enabled?p.SurfaceAlt:p.DisabledSurface;
                  using(Brush brush=new SolidBrush(surface))graphics.FillRectangle(brush,ClientRectangle);
                  if (!HideSelectedText)
                      TextRenderer.DrawText(graphics,Text,Font,new Rectangle(7,1,Math.Max(1,button.Left-12),ClientSize.Height-2),Enabled?p.Text:p.DisabledText,
                          TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.PreserveGraphicsTranslateTransform);
              }
            Rectangle inner = new Rectangle(1, 1, ClientSize.Width - 2, ClientSize.Height - 2);
            Rectangle fill = Rectangle.Intersect(inner, Rectangle.FromLTRB(button.Left - 1, 1, button.Right + 1, ClientSize.Height - 1));
            bool highlighted=HoverHighlight&&hovered;
            Color background = !Enabled ? p.DisabledSurface : (highlighted ? p.Selection : p.SurfaceAlt);
            bool focused = Enabled && (ContainsFocus || managedPopup != null || DroppedDown);
            Color foreground = !Enabled ? p.DisabledText : focused ? p.SeaWave : highlighted ? p.SelectionText : p.Text;
            using (Brush brush = new SolidBrush(background)) graphics.FillRectangle(brush, fill);
            float scale = graphics.DpiX / 96F;
            float centerX = button.Left + button.Width / 2F;
            float centerY = ClientSize.Height / 2F + scale;
            float halfWidth = Math.Max(3F, 3.5F * scale);
            PointF[] arrow =
            {
                new PointF(centerX - halfWidth, centerY - 1.5F * scale),
                new PointF(centerX + halfWidth, centerY - 1.5F * scale),
                new PointF(centerX, centerY + 2F * scale)
            };
            System.Drawing.Drawing2D.SmoothingMode previous = graphics.SmoothingMode;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (Brush brush = new SolidBrush(foreground)) graphics.FillPolygon(brush, arrow);
            graphics.SmoothingMode = previous;
            ThemePalette.DrawInputFrame(graphics, ClientSize, Enabled ? p.SeaWave : p.Border);
        }

        // The list is a separate native window. Handle erase and frame before
        // Windows can draw the default light background or border.
        private sealed class PopupFrame : NativeWindow
        {
            private readonly BrandComboBox owner;
            private IntPtr brush;
            private Color brushColor;
            private bool? darkTheme;

            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr window);
            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRectangle rect);
            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRectangle rect);
            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref NativeRectangle rect, IntPtr brush);
            [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(int color);
            [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
            [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

            internal PopupFrame(BrandComboBox owner) { this.owner = owner; }

            internal void Bind(IntPtr handle)
            {
                if (Handle == handle) return;
                Detach();
                AssignHandle(handle);
            }

            internal void ApplyTheme()
            {
                if (Handle == IntPtr.Zero || owner.Palette == null || darkTheme == owner.Palette.Dark) return;
                darkTheme = owner.Palette.Dark;
                SetWindowTheme(Handle, darkTheme.Value ? "DarkMode_Explorer" : "Explorer", null);
            }

            internal IntPtr BackgroundBrush()
            {
                if (owner.Palette == null) return IntPtr.Zero;
                Color color = owner.Palette.SurfaceAlt;
                if (brush != IntPtr.Zero && color == brushColor) return brush;
                if (brush != IntPtr.Zero) DeleteObject(brush);
                brushColor = color;
                brush = CreateSolidBrush(ColorTranslator.ToWin32(color));
                return brush;
            }

            internal void Detach()
            {
                if (Handle != IntPtr.Zero) ReleaseHandle();
                if (brush != IntPtr.Zero) { DeleteObject(brush); brush = IntPtr.Zero; }
                darkTheme = null;
            }

            protected override void WndProc(ref Message message)
            {
                if (owner.Palette != null)
                {
                    if (message.Msg == 0x0014 && message.WParam != IntPtr.Zero)
                    {
                        NativeRectangle client;
                        IntPtr fill = BackgroundBrush();
                        if (fill != IntPtr.Zero && GetClientRect(Handle, out client))
                        {
                            FillRect(message.WParam, ref client, fill);
                            message.Result = (IntPtr)1;
                            return;
                        }
                    }
                    if (message.Msg == 0x0086) { message.Result = (IntPtr)1; return; }
                    if (message.Msg == 0x0085 && PaintFrame(ref message)) return;
                }
                base.WndProc(ref message);
            }

            private bool PaintFrame(ref Message message)
            {
                NativeRectangle bounds;
                if (!GetWindowRect(Handle, out bounds)) return false;
                int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
                if (width < 6 || height < 6) return false;
                if ((GetWindowLong(Handle, -16) & 0x00200000) != 0)
                {
                    // Preserve the native scrollbar while excluding the outer border.
                    IntPtr region = CreateRectRgn(bounds.Left + 2, bounds.Top + 2, bounds.Right - 2, bounds.Bottom - 2);
                    if (region == IntPtr.Zero) return false;
                    try
                    {
                        var scrollbarPaint = Message.Create(Handle, message.Msg, region, message.LParam);
                        base.WndProc(ref scrollbarPaint);
                    }
                    finally { DeleteObject(region); }
                }
                IntPtr dc = GetWindowDC(Handle);
                if (dc == IntPtr.Zero) return false;
                try
                {
                    using (var graphics = Graphics.FromHdc(dc))
                    using (var fill = new SolidBrush(owner.Palette.SurfaceAlt))
                    using (var pen = new Pen(owner.Palette.Border))
                    {
                        graphics.FillRectangle(fill, 0, 0, width, 2);
                        graphics.FillRectangle(fill, 0, height - 2, width, 2);
                        graphics.FillRectangle(fill, 0, 0, 2, height);
                        graphics.FillRectangle(fill, width - 2, 0, 2, height);
                        graphics.DrawRectangle(pen, 0, 0, width - 1, height - 1);
                    }
                    message.Result = IntPtr.Zero;
                    return true;
                }
                finally { ReleaseDC(Handle, dc); }
            }
        }

        private Rectangle DropDownButtonRectangle()
        {
            ComboBoxInformation information = new ComboBoxInformation();
            information.Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ComboBoxInformation));
            if (GetComboBoxInfo(Handle, ref information))
            {
                Rectangle candidate = information.Button.ToRectangle();
                if (ClientRectangle.Contains(candidate) && candidate.Width > 0 && candidate.Height > 0) return candidate;
                candidate.Location = PointToClient(candidate.Location);
                if (ClientRectangle.Contains(candidate) && candidate.Width > 0 && candidate.Height > 0) return candidate;
            }
            int width = Math.Min(ClientSize.Width - 2, Math.Max(16, SystemInformation.VerticalScrollBarWidth));
            return new Rectangle(RightToLeft == RightToLeft.Yes ? 1 : ClientSize.Width - width - 1,
                1, width, ClientSize.Height - 2);
        }
    }
}

namespace ServiceTool
{
    // Keep the picker slightly below the path frame in both modules.
    internal sealed class PathPickerRow : System.Windows.Forms.Panel
    {
        private readonly BrandTextBox field;
        private readonly PathFieldFrame fieldFrame;
        private readonly BrandButton picker;
        private readonly int buttonWidth;
        private System.Drawing.Size pickerSize;
        private int pickerDrop=4;
        private bool arranging;
        internal bool FillAvailableWidth {get;set;}
        internal int PreferredRowHeight {get{return pickerSize.Height;}}
        internal int PreferredRowWidth {get{return PathFieldMetrics.Measure(this.field).Width+pickerSize.Width+(int)System.Math.Round(12F*pickerSize.Width/buttonWidth);}}
        internal PathPickerRow(BrandTextBox path,BrandButton button,int width)
        {
            field=path;picker=button;buttonWidth=width;
            SetStyle(System.Windows.Forms.ControlStyles.AllPaintingInWmPaint|System.Windows.Forms.ControlStyles.OptimizedDoubleBuffer|System.Windows.Forms.ControlStyles.ResizeRedraw,true);
            Margin=System.Windows.Forms.Padding.Empty;
            field.Dock=picker.Dock=System.Windows.Forms.DockStyle.None;
            field.Anchor=picker.Anchor=System.Windows.Forms.AnchorStyles.Top|System.Windows.Forms.AnchorStyles.Left;
            field.Margin=picker.Margin=System.Windows.Forms.Padding.Empty;
            pickerSize=new System.Drawing.Size(buttonWidth,40);picker.Size=pickerSize;
            field.KeepCaretOnFocus=true;
            fieldFrame=new PathFieldFrame(field);
            Controls.Add(fieldFrame);Controls.Add(picker);
        }
        protected override void OnLayout(System.Windows.Forms.LayoutEventArgs e)
        {
            base.OnLayout(e);if(arranging||field==null||ClientSize.Width<1||ClientSize.Height<1)return;
            arranging=true;
            try
            {
                var measure=PathFieldMetrics.Measure(field);
                int width=pickerSize.Width,gap=(int)System.Math.Round(12F*width/buttonWidth);
                int height=System.Math.Min(ClientSize.Height,pickerSize.Height);
                int pathWidth=System.Math.Max(1,FillAvailableWidth?ClientSize.Width-gap-width:System.Math.Min(measure.Width,ClientSize.Width-gap-width));
                picker.SetBounds(pathWidth+gap,ClientSize.Height-height,width,height);
                fieldFrame.SetBounds(0,ClientSize.Height-1-pickerDrop-measure.Height,pathWidth,measure.Height);
            }
            finally{arranging=false;}
        }
        protected override void ScaleControl(System.Drawing.SizeF factor,System.Windows.Forms.BoundsSpecified specified)
        {
            pickerSize=new System.Drawing.Size((int)System.Math.Round(pickerSize.Width*factor.Width),(int)System.Math.Round(pickerSize.Height*factor.Height));
            pickerDrop=(int)System.Math.Round(pickerDrop*factor.Height);
            base.ScaleControl(factor,specified);
        }
    }
    internal static class PathFieldMetrics
    {
        internal const int CaptionHeight=24, PickerHeight=36;
        internal const string ShortcutCaption="Создать ярлыки на рабочем столе";
        internal static System.Drawing.Size Measure(System.Windows.Forms.Control control)
        {
            using(var graphics=control.CreateGraphics())
            {
                var text=System.Windows.Forms.TextRenderer.MeasureText(graphics,ShortcutCaption,control.Font,new System.Drawing.Size(int.MaxValue,int.MaxValue),System.Windows.Forms.TextFormatFlags.SingleLine|System.Windows.Forms.TextFormatFlags.NoPrefix);
                int prefix=1+(int)System.Math.Round(29*graphics.DpiX/96F);
                int overhang=(int)System.Math.Ceiling(control.Font.SizeInPoints*graphics.DpiX/72F/6F);
                int height=System.Windows.Forms.TextRenderer.MeasureText(graphics,"Ag",control.Font).Height+(int)System.Math.Round(6*graphics.DpiX/96F);
                return new System.Drawing.Size(prefix+text.Width-overhang,height);
            }
        }
    }
}
