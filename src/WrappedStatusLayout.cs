using System;
using System.Drawing;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class WrappedStatusLayout
    {
        internal static void Bind(TableLayoutPanel layout, int row, FlushLabel label, int minimumHeight)
        {
            bool pending = false;
            Action fit = delegate
            {
                if (pending || !label.IsHandleCreated || label.IsDisposed) return;
                pending = true;
                label.BeginInvoke((MethodInvoker)delegate
                {
                    try
                    {
                        if (label.IsDisposed || layout.IsDisposed || label.Width < 1) return;
                        using (var graphics = label.CreateGraphics())
                        {
                            int text = TextRenderer.MeasureText(graphics, label.VisibleText(graphics, label.ClientSize.Width), label.Font,
                                new Size(label.ClientSize.Width, Int32.MaxValue),
                                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Height;
                            int required = Math.Max((int)Math.Round(minimumHeight * graphics.DpiY / 96F), text + label.Margin.Vertical + 2);
                            layout.RowStyles[row].SizeType = SizeType.Absolute;
                            if (layout.RowStyles[row].Height != required) layout.RowStyles[row].Height = required;
                            layout.PerformLayout(label, "PreferredSize");
                        }
                    }
                    finally { pending = false; }
                });
            };
            label.SizeChanged += delegate { fit(); };
            label.TextChanged += delegate { fit(); };
            label.FontChanged += delegate { fit(); };
            label.HandleCreated += delegate { fit(); };
            layout.VisibleChanged += delegate { if (layout.Visible) fit(); };
        }
    }
}
