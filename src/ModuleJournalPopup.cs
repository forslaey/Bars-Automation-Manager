using System;
using System.Drawing;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class ModuleJournalPopup
    {
        private sealed class JournalWindow : BrandWindow { }
        private readonly Form owner;
        private readonly TextBox source;
        private readonly Func<ThemePalette> palette;
        private JournalWindow window;
        private JournalTextBox viewer;
        private JournalScrollBar scroll;
        private Card card;
        private BrandButton close, folder;
        private readonly string title;
        private readonly Action<Form> openFolder;

        internal ModuleJournalPopup(Form owner, TextBox source, Func<ThemePalette> palette, string title = "Журнал текущего сеанса", Action<Form> openFolder = null)
        {
            this.title = title;
            this.openFolder = openFolder;
            this.owner = owner; this.source = source; this.palette = palette;
            // AppendText creates a native edit window. Give its hidden buffer an actual
            // owner so that closing the module also releases the Windows drawing resources.
            if (source.Parent == null)
            {
                source.Visible = false;
                source.TabStop = false;
                source.Dock = DockStyle.None;
                owner.Controls.Add(source);
            }
            source.TextChanged += delegate { if (viewer != null) CopyText(); };
            owner.BackColorChanged += delegate { ApplyTheme(); };
            owner.Disposed += delegate
            {
                if (window != null) window.Dispose();
                if (!source.IsDisposed) source.Dispose();
            };
        }

        internal bool IsOpen { get { return window != null && !window.IsDisposed; } }

        internal void Show()
        {
            if (window != null)
            {
                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                window.Activate();
                return;
            }

            window = new JournalWindow { Text = title, Icon = owner.Icon, Font = owner.Font,
                ClientSize = new Size(720, 420), MinimumSize = new Size(380, 230),
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                StartPosition = FormStartPosition.Manual };
            NativeWindowTheme.Bind(window, () => palette().Dark);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(20) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, ModuleNavigation.FooterButtonHeight + ModuleNavigation.ActionGap));
            card = new Card { Dock = DockStyle.Fill, Padding = new Padding(12), Margin = Padding.Empty };
            viewer = new JournalTextBox { Dock = DockStyle.Fill, Font = source.Font };
            scroll = new JournalScrollBar { Dock = DockStyle.Right, Width = 14 };
            scroll.Bind(viewer);
            card.Controls.Add(viewer);
            card.Controls.Add(scroll);
            layout.Controls.Add(card, 0, 0);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, ModuleNavigation.ActionGap, 0, 0), Margin = Padding.Empty };
            close = new BrandButton { Text = "Закрыть", Font = owner.Font };
            close.Click += delegate { window.Close(); };
            if (openFolder == null) ModuleNavigation.RightAlignedFooter(footer, close);
            else
            {
                folder = new BrandButton { Text = "Открыть папку журналов", Font = owner.Font };
                folder.Click += delegate { openFolder(window); };
                ModuleNavigation.RightAlignedFooterWithWideFirst(footer, 58, folder, close);
            }
            layout.Controls.Add(footer, 0, 1);
            window.Controls.Add(layout);
            window.FormClosed += delegate { window = null; viewer = null; scroll = null; card = null; folder = close = null; };
            ApplyTheme();
            ModuleNavigation.CenterOwned(owner, window);
            window.Show(owner);
            CopyText();
        }

        internal void ApplyTheme()
        {
            if (window == null || window.IsDisposed) return;
            var colors = palette();
            window.BackColor = colors.Canvas;
            window.ForeColor = colors.Text;
            card.BackColor = viewer.BackColor = scroll.BackColor = colors.Surface;
            card.BorderColor = colors.Border;
            viewer.ForeColor = colors.Text;
            scroll.Palette = close.Palette = colors;
            if (folder != null) folder.Palette = colors;
            NativeWindowTheme.Apply(window, colors.Dark);
        }

        private void CopyText()
        {
            int start = viewer.SelectionStart, length = viewer.SelectionLength;
            bool follow = start + length >= viewer.TextLength;
            viewer.Text = source.Text;
            if (follow) { viewer.Select(viewer.TextLength, 0); viewer.ScrollToCaret(); }
            else viewer.Select(Math.Min(start, viewer.TextLength), length);
        }
    }
}
