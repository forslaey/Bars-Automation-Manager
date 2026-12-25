using System;
using System.Drawing;
using System.Windows.Forms;

namespace ServiceTool
{
    // Label.AutoEllipsis owns a separate WinForms tooltip. Preserve its painting,
    // layout and MouseEnter event while suppressing that built-in popup too.
    internal class HoverFreeLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }

            Rectangle bounds = Rectangle.FromLTRB(Padding.Left, Padding.Top,
                ClientSize.Width - Padding.Right, ClientSize.Height - Padding.Bottom);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;
            if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
            if (AutoEllipsis) flags |= TextFormatFlags.EndEllipsis;
            if (RightToLeft == RightToLeft.Yes) flags |= TextFormatFlags.RightToLeft;
            if (TextAlign == ContentAlignment.TopCenter || TextAlign == ContentAlignment.MiddleCenter ||
                TextAlign == ContentAlignment.BottomCenter) flags |= TextFormatFlags.HorizontalCenter;
            bool right = TextAlign == ContentAlignment.TopRight || TextAlign == ContentAlignment.MiddleRight ||
                TextAlign == ContentAlignment.BottomRight;
            if (right != (RightToLeft == RightToLeft.Yes)) flags |= TextFormatFlags.Right;
            if (TextAlign != ContentAlignment.TopLeft && TextAlign != ContentAlignment.TopCenter && TextAlign != ContentAlignment.TopRight)
            {
                int spare = Math.Max(0, bounds.Height - TextRenderer.MeasureText(e.Graphics, Text, Font,
                    new Size(bounds.Width, Int32.MaxValue), flags).Height);
                int offset = TextAlign == ContentAlignment.BottomLeft || TextAlign == ContentAlignment.BottomCenter ||
                    TextAlign == ContentAlignment.BottomRight ? spare : spare / 2;
                bounds.Y += offset;
                bounds.Height -= offset;
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, bounds, ForeColor, flags);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            bool ellipsis = AutoEllipsis;
            try { AutoEllipsis = false; base.OnMouseEnter(e); }
            finally { AutoEllipsis = ellipsis; }
        }
    }
    // Keep accessible descriptions and existing metadata, but never display hover popups.
    internal sealed class DisabledHoverToolTip : ToolTip
    {
        internal DisabledHoverToolTip()
        {
            Active = false;
            Popup += delegate(object sender, PopupEventArgs args) { args.Cancel = true; };
        }
    }
}
