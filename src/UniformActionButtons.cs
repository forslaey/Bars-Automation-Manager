using System;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class UniformActionButtons
    {
        internal static void Bind(TableLayoutPanel panel)
        {
            bool arranging = false;
            panel.Layout += delegate
            {
                if (arranging || panel.ClientSize.Width < 1 || panel.ClientSize.Height < 1) return;
                arranging = true;
                try
                {
                    int gap = ModuleNavigation.ScaleGap(panel);
                    int width = Math.Max(3, panel.ClientSize.Width - 2 * gap);
                    int height = Math.Max(2, panel.ClientSize.Height - gap);
                    int x = 0;
                    for (int column = 0; column < 3; column++)
                    {
                        int buttonWidth = width / 3 + (column < width % 3 ? 1 : 0);
                        var columnStyle = panel.ColumnStyles[column];
                        columnStyle.SizeType = SizeType.Absolute;
                        columnStyle.Width = buttonWidth + (column < 2 ? gap : 0);
                        int y = 0;
                        for (int row = 0; row < 2; row++)
                        {
                            int buttonHeight = height / 2 + (row < height % 2 ? 1 : 0);
                            var rowStyle = panel.RowStyles[row];
                            rowStyle.SizeType = SizeType.Absolute;
                            rowStyle.Height = buttonHeight + (row == 0 ? gap : 0);
                            var button = panel.GetControlFromPosition(column, row);
                            if (button != null)
                            {
                                button.Dock = DockStyle.None;
                                button.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                                button.Margin = Padding.Empty;
                                button.SetBounds(x, y, buttonWidth, buttonHeight);
                            }
                            y += buttonHeight + gap;
                        }
                        x += buttonWidth + gap;
                    }
                }
                finally { arranging = false; }
            };
        }
    }
}