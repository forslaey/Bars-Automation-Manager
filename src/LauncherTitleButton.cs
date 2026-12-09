using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class LauncherTitleButton : Button
    {
        private bool hovered;
        private bool pressed;
        internal bool SideLines { get; set; }
        internal Color RestingInk { get; set; }

        internal LauncherTitleButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var background = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(background, e.ClipRectangle);

            if (Width < 4 || Height < 7 || String.IsNullOrEmpty(Text)) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            bool dark = BackColor.GetBrightness() < .5f;

            using (var glyphs = new GraphicsPath())
            {
                glyphs.AddString(Text, Font.FontFamily, (int)Font.Style, Font.SizeInPoints * e.Graphics.DpiY / 72f,
                    PointF.Empty, StringFormat.GenericTypographic);
                var ink = glyphs.GetBounds();
                if (ink.Width <= 0 || ink.Height <= 0) return;
                float scale = e.Graphics.DpiX / 96f;
                float inset = SideLines ? 42 * scale : Math.Min(Height * .45f, Width * .12f);
                float factor = Math.Min(1, Math.Min((Width - 2 * inset) / ink.Width, (Height - 6f) / ink.Height));
                if (factor <= 0) return;

                float x = (Width - ink.Width * factor) / 2 - ink.X * factor;
                float y = (Height - ink.Height * factor) / 2 - ink.Y * factor + (pressed ? 1 : 0);
                using (var transform = new Matrix(factor, 0, 0, factor, x, y))
                    glyphs.Transform(transform);

                Color highlight = dark ? Color.FromArgb(248, 255, 251) : Color.FromArgb(35, 92, 68);
                Color shade = dark ? Color.FromArgb(183, 218, 201) : Color.FromArgb(24, 56, 43);
                if (!RestingInk.IsEmpty) highlight = shade = RestingInk;
                if (hovered)
                {
                    highlight = dark ? Color.FromArgb(132, 255, 202) : Color.FromArgb(0, 138, 88);
                    shade = dark ? Color.FromArgb(51, 229, 157) : Color.FromArgb(0, 108, 59);
                }
                else if (Focused)
                {
                    highlight = dark ? Color.FromArgb(220, 255, 236) : Color.FromArgb(20, 109, 67);
                    shade = dark ? Color.FromArgb(123, 222, 174) : Color.FromArgb(9, 65, 41);
                }
                RectangleF bounds = glyphs.GetBounds();
                if (SideLines)
                {
                    float gap = 12 * scale, length = 29 * scale;
                    float center = Height / 2f;
                    Color lineColor = dark ? Color.FromArgb(71, 98, 88) : Color.FromArgb(158, 183, 170);
                    using (var line = new Pen(lineColor))
                    {
                        e.Graphics.DrawLine(line, bounds.Left - gap - length, center, bounds.Left - gap, center);
                        e.Graphics.DrawLine(line, bounds.Right + gap, center, bounds.Right + gap + length, center);
                    }
                }
                using (var shine = new LinearGradientBrush(bounds, highlight, shade, LinearGradientMode.Vertical))
                    e.Graphics.FillPath(shine, glyphs);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); pressed = false; Invalidate(); }
    }
}
