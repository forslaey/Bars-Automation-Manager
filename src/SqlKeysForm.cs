using System;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class SqlKeysForm : BrandWindow
    {
        internal SqlKeysForm(ThemePalette palette, string bundle, string keys, Action<string> writeClipboard = null)
        {
            Text = "Ключи установки SQL Server";
            Icon = BrandAssets.LoadIcon();
            ClientSize = new Size(520, 285);
            MinimumSize = new Size(405, 240);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10F);
            BackColor = palette.Canvas;
            ForeColor = palette.Text;
            NativeWindowTheme.Bind(this, () => palette.Dark);

            var content = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 4 };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            content.Controls.Add(new HoverFreeLabel { Text = bundle, Dock = DockStyle.Fill, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty }, 0, 0);
            var lines = new ServiceGrid
            {
                AccessibleName = "Ключи установки", Dock = DockStyle.Fill, ReadOnly = true,
                BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.None,
                ColumnHeadersVisible = false, RowHeadersVisible = false, ScrollBars = ScrollBars.None,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
                TouchScrollingEnabled = true, ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable,
                BackgroundColor = palette.Surface
            };
            lines.DefaultCellStyle.BackColor = palette.Surface;
            lines.DefaultCellStyle.ForeColor = palette.Text;
            lines.DefaultCellStyle.SelectionBackColor = palette.RowSelection;
            lines.DefaultCellStyle.SelectionForeColor = palette.Text;
            lines.DefaultCellStyle.Padding = new Padding(6, 3, 6, 3);
            lines.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            lines.Columns.Add(new DataGridViewTextBoxColumn { SortMode = DataGridViewColumnSortMode.NotSortable });
            foreach (string line in keys.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if (String.IsNullOrWhiteSpace(line)) continue;
                int separator = line.IndexOf(':');
                var row = lines.Rows[lines.Rows.Add(line.Trim())];
                if (separator > 0) row.Tag = line.Substring(separator + 1).Trim();
            }
            var card = new Card { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(8),
                BackColor = palette.Surface, BorderColor = palette.Border };
            var scroll = new LibraryGridScrollBar { Dock = DockStyle.Right, Width = 14, Palette = palette,
                UseCardBackground = true, AutoHideWhenUnused = true, AccessibleName = "Прокрутка ключей установки" };
            scroll.Bind(lines);
            card.Controls.Add(lines);
            card.Controls.Add(scroll);
            content.Controls.Add(card, 0, 1);
            var copy = new BrandButton { Text = "Скопировать ключ", Palette = palette, Primary = true, Enabled = false };
            var close = new BrandButton { Text = "Закрыть", Palette = palette };
            Func<string> selectedKey = () => lines.SelectedRows.Count == 1 ? lines.SelectedRows[0].Tag as string : null;
            var feedback = new HoverFreeLabel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                TextAlign = ContentAlignment.BottomLeft, ForeColor = palette.Text, AutoEllipsis = true };
            content.Controls.Add(feedback, 0, 2);
            Action<string> copyKey = key =>
            {
                if (Copy(key, writeClipboard ?? SqlKeyClipboard.Copy)) feedback.Text = "Ключ скопирован";
            };
            copy.Click += delegate { copyKey(selectedKey()); };
            lines.SelectionChanged += delegate
            {
                feedback.Text = "";
                copy.Enabled = !String.IsNullOrEmpty(selectedKey());
            };
            lines.CellMouseDoubleClick += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left && args.RowIndex >= 0)
                    copyKey(lines.Rows[args.RowIndex].Tag as string);
            };
            int lastTapRow = -1;
            var touchInterval = new Stopwatch();
            lines.TouchTapInterrupted += delegate { lastTapRow = -1; };
            lines.TouchCellTapped += (sender, args) =>
            {
                var row = lines.Rows[args.RowIndex];
                lines.CurrentCell = row.Cells[0];
                row.Selected = true;
                if (lastTapRow == args.RowIndex && touchInterval.ElapsedMilliseconds <= SystemInformation.DoubleClickTime)
                {
                    lastTapRow = -1;
                    copyKey(row.Tag as string);
                    return;
                }
                lastTapRow = args.RowIndex;
                touchInterval.Restart();
            };
            lines.KeyDown += (sender, args) =>
            {
                if (!args.Control || args.KeyCode != Keys.C) return;
                args.SuppressKeyPress = true;
                copyKey(selectedKey());
            };
            close.Click += delegate { Close(); };
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
            ModuleNavigation.StandardFooter(footer, copy, close);
            content.Controls.Add(footer, 0, 3);
            Controls.Add(content);
            Shown += delegate { lines.ClearSelection(); };
            FormClosed += delegate { lines.Rows.Clear(); };
        }

        private bool Copy(string value, Action<string> writeClipboard)
        {
            if (String.IsNullOrEmpty(value)) return false;
            try
            {
                writeClipboard(value);
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                BrandMessageBox.Show(this, "Буфер обмена занят. Повтори попытку.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
        }
    }

    internal static class SqlKeyClipboard
    {
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] private static extern bool EmptyClipboard();
        [DllImport("user32.dll")] private static extern bool CloseClipboard();

        private static Timer expiry;
        private static uint sequence;
        private static int attempts;

        internal static void Copy(string value)
        {
            var data = new DataObject(DataFormats.UnicodeText, value);
            data.SetData("CanIncludeInClipboardHistory", false, new System.IO.MemoryStream(new byte[4]));
            data.SetData("CanUploadToCloudClipboard", false, new System.IO.MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, true);
            sequence = GetClipboardSequenceNumber();
            attempts = 0;
            if (expiry == null)
            {
                expiry = new Timer();
                expiry.Tick += Expire;
                Application.ApplicationExit += Expire;
            }
            expiry.Stop();
            expiry.Interval = 90000;
            expiry.Start();
        }

        private static void Expire(object sender, EventArgs args)
        {
            if (sequence == 0 || GetClipboardSequenceNumber() != sequence) { expiry.Stop(); return; }
            if (!OpenClipboard(IntPtr.Zero))
            {
                if (++attempts >= 5) expiry.Stop();
                else expiry.Interval = 1000;
                return;
            }
            try { if (GetClipboardSequenceNumber() == sequence) EmptyClipboard(); }
            finally { CloseClipboard(); expiry.Stop(); }
        }
    }
}
