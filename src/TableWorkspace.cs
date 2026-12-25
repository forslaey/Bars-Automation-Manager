using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class TableWorkspace
    {
        // The footer belongs to the window, even when the content needs to scroll.
        internal static Control WithFooter(TableLayoutPanel body, DataGridView grid, Control footer, int visibleRows = 3)
        {
            int index = body.GetRow(footer);
            float height = body.RowStyles[index].Height;
            body.Controls.Remove(footer);
            body.RowStyles.RemoveAt(index);
            body.RowCount--;
            var layout = new BufferedLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.Controls.Add(Scroll(body, grid, visibleRows), 0, 0);
            layout.Controls.Add(footer, 0, 1);
            return layout;
        }

        internal static Control PinActions(Control workspace, Control footer, int height, int? contentHeight = null)
        {
            var surface = new BufferedPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            workspace.Dock = DockStyle.Fill;
            footer.Dock = DockStyle.Bottom;
            footer.Height = height;
            var table = footer as TableLayoutPanel;
            if (table != null)
            {
                footer.Layout += delegate {
                    if (!footer.IsHandleCreated) return;
                    float scale; using (var graphics = footer.CreateGraphics()) scale = graphics.DpiX / 96F;
                    int required = contentHeight.HasValue
                        ? (int)Math.Ceiling(table.RowStyles.Cast<RowStyle>().Where(row => row.SizeType == SizeType.Absolute).Sum(row => row.Height)) + footer.Padding.Vertical + (int)Math.Round(contentHeight.Value * scale)
                        : ModuleNavigation.PreferredFooterHeight(table);
                    if (footer.Height != required) footer.Height = required;
                };
            }
            surface.Controls.Add(workspace);
            surface.Controls.Add(footer);
            return surface;
        }

        internal static FillContentPanel Scroll(TableLayoutPanel body, DataGridView grid, int visibleRows = 3)
        {
            var frame = new FillContentPanel(body) { PreferredTable = grid, PreferredVisibleRows = visibleRows, Margin = Padding.Empty };
            bool pending = false;
            Action fit = delegate
            {
                if (pending || !frame.IsHandleCreated || frame.IsDisposed) return;
                pending = true;
                frame.BeginInvoke((MethodInvoker)delegate
                {
                    pending = false;
                    if (frame.IsDisposed || grid.IsDisposed) return;
                    int row = grid.RowCount == 0 ? grid.RowTemplate.Height : grid.Rows[0].Height;
                    int height = grid.ColumnHeadersHeight + visibleRows * Math.Max(row, grid.RowTemplate.Height) + 2;
                    Control child = grid;
                    while (child != body && child.Parent != null)
                    {
                        Control parent = child.Parent;
                        height += parent.Padding.Vertical + child.Margin.Vertical;
                        var table = parent as TableLayoutPanel;
                        if (table != null)
                        {
                            int ownRow = table.GetRow(child);
                            for (int i = 0; i < table.RowStyles.Count; i++)
                                if (i != ownRow && table.RowStyles[i].SizeType == SizeType.Absolute)
                                    height += (int)Math.Ceiling(table.RowStyles[i].Height);
                        }
                        else
                        {
                            foreach (Control sibling in parent.Controls)
                                if (sibling != child && sibling.Visible && (sibling.Dock == DockStyle.Bottom || sibling.Dock == DockStyle.Top))
                                    height += sibling.Height;
                        }
                        child = parent;
                    }
                    if (child == body && body.MinimumSize.Height != height)
                        body.MinimumSize = new Size(0, height);
                });
            };
            frame.Layout += delegate { fit(); };
            grid.SizeChanged += delegate { fit(); };
            grid.RowHeightChanged += delegate { fit(); };
            grid.ColumnHeadersHeightChanged += delegate { fit(); };
            return frame;
        }

        internal static void CompactColumns(DataGridView grid, BrandButton details, params int[] optionalColumns)
        {
            CompactColumns(grid, details, null, optionalColumns);
        }

        internal static void CompactColumns(DataGridView grid, BrandButton details, FillContentPanel viewport, params int[] optionalColumns)
        {
            var slot = grid.Parent;
            details.Text = "Сведения о строке";
            details.Visible = false;
            details.Dock = DockStyle.Bottom;
            details.Height = Math.Max(32, grid.Font.Height * 2);
            details.Margin = Padding.Empty;
            slot.Controls.Add(details);
            details.Click += delegate
            {
                if (grid.CurrentRow == null) return;
                string[] lines = grid.Columns.Cast<DataGridViewColumn>()
                    .Where(column => column.HeaderText.Length > 0)
                    .Select(column => column.HeaderText + ": " + Convert.ToString(grid.CurrentRow.Cells[column.Index].Value)).ToArray();
                BrandMessageBox.Show(grid.FindForm(), String.Join(Environment.NewLine, lines), details.Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            bool arranging = false;
            Action fit = delegate
            {
                if (arranging || !grid.IsHandleCreated || grid.ClientSize.Width <= 0 || grid.IsDisposed) return;
                arranging = true;
                try
                {
                    int width = grid.ClientSize.Width;
                    // Use the same column thresholds with and without the outer scrollbar.
                    // Otherwise wrapped rows can repeatedly create and remove that scrollbar.
                    if (viewport != null && !viewport.VerticalScroll.Visible)
                        width = Math.Max(0, width - SystemInformation.VerticalScrollBarWidth);
                    int needed = grid.Columns.Cast<DataGridViewColumn>().Sum(col => col.MinimumWidth) + grid.Font.Height * 5;
                    int hide = 0;
                    while (hide < optionalColumns.Length && width < needed)
                        needed -= grid.Columns[optionalColumns[hide++]].MinimumWidth;
                    for (int i = 0; i < optionalColumns.Length; i++)
                        grid.Columns[optionalColumns[i]].Visible = i >= hide;
                    details.Visible = hide > 0;
                    details.Enabled = grid.CurrentRow != null;
                }
                finally { arranging = false; }
            };
            bool pending = false;
            Action schedule = delegate
            {
                if (pending || !grid.IsHandleCreated || grid.IsDisposed) return;
                pending = true;
                grid.BeginInvoke((MethodInvoker)delegate { pending = false; if (!grid.IsDisposed) fit(); });
            };
            grid.SizeChanged += delegate { schedule(); };
            grid.HandleCreated += delegate { schedule(); };
            grid.CurrentCellChanged += delegate { details.Enabled = grid.CurrentRow != null; };
        }

        // Keep the wheel/gesture range in sync with the number of complete rows.
        internal static void FitWholeRows(ServiceGrid grid, LibraryGridScrollBar bar, Func<int> reservedHeight = null)
        {
            var slot = grid.Parent;
            grid.Dock = DockStyle.None;
            grid.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            bool adjusting = false;
            Action fit = delegate
            {
                if (adjusting || slot.IsDisposed || grid.IsDisposed) return;
                adjusting = true;
                try
                {
                    int height = GridViewportLayout.WholeRowsHeight(grid, Math.Max(0, slot.ClientSize.Height - (reservedHeight == null ? 0 : reservedHeight())));
                    grid.SetBounds(0, 0, Math.Max(1, slot.ClientSize.Width - (bar.Visible ? bar.Width : 0)), height);
                }
                finally { adjusting = false; }
            };
            bool pending = false;
            Action schedule = delegate
            {
                if (adjusting || pending || !slot.IsHandleCreated || slot.IsDisposed) return;
                pending = true;
                slot.BeginInvoke((MethodInvoker)delegate { pending = false; if (!slot.IsDisposed) fit(); });
            };
            slot.Layout += delegate { schedule(); };
            grid.RowsAdded += delegate { schedule(); };
            grid.RowsRemoved += delegate { schedule(); };
            grid.RowHeightChanged += delegate { schedule(); };
            bar.VisibleChanged += delegate { schedule(); };
            schedule();
        }
    }
}
