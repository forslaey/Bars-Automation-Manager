using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class JustifiedText : HoverFreeLabel
    {
        internal float MaximumSpaceMultiplier = Single.PositiveInfinity;

        protected override void OnPaint(PaintEventArgs e)
        {
            LayoutText(e.Graphics, ClientSize.Width, true);
        }
        internal int LayoutText(Graphics graphics, int widthLimit, bool paint)
        {
            if (Text.Length == 0 || widthLimit < 1) return 0;
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            using (var brush = new SolidBrush(ForeColor))
            {
                format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                float space = graphics.MeasureString(" ", Font, PointF.Empty, format).Width;
                float lineHeight = (float)Math.Ceiling(Font.GetHeight(graphics)) + 2 * graphics.DpiY / 96F;
                float y = 0;
                foreach (string paragraph in Text.Replace("\r\n", "\n").Split('\n'))
                {
                    var words = new List<string>();
                    var widths = new List<float>();
                    float contentWidth = 0;
                    foreach (string word in paragraph.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        float width = graphics.MeasureString(word, Font, PointF.Empty, format).Width;
                        if (words.Count != 0 && contentWidth + space * words.Count + width > widthLimit)
                        {
                            if (paint) DrawLine(graphics, format, brush, words, widths, contentWidth, y, space, true);
                            words.Clear();
                            widths.Clear();
                            contentWidth = 0;
                            y += lineHeight;
                        }
                        words.Add(word);
                        widths.Add(width);
                        contentWidth += width;
                    }
                    if (paint) DrawLine(graphics, format, brush, words, widths, contentWidth, y, space, false);
                    y += lineHeight;
                }
                return (int)Math.Ceiling(y);
            }
        }

        private void DrawLine(Graphics graphics, StringFormat format, Brush brush, List<string> words,
            List<float> widths, float textWidth, float y, float space, bool justify)
        {
            float gap = justify && words.Count > 1 ? (ClientSize.Width - textWidth) / (words.Count - 1) : space;
            if (gap > space * MaximumSpaceMultiplier) gap = space;
            float x = 0;
            for (int i = 0; i < words.Count; i++)
            {
                graphics.DrawString(words[i], Font, brush, x, y, format);
                x += widths[i] + gap;
            }
        }
    }

}
