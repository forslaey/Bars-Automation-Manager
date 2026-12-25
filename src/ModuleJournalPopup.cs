using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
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
        private BrandButton close, fileButton, details;
        private Label heading;
        private Timer refresh;
        private bool technical;
        private DiskSnapshot snapshot;
        private bool reading;
        private int viewRevision;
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
            source.TextChanged += delegate
            {
                if (viewer != null && (owner is MonitorWindow || ApplicationJournal.Current == null)) CopyText();
            };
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

            technical = false; snapshot = null;
            window = new JournalWindow { Text = title, Icon = owner.Icon, Font = owner.Font,
                ClientSize = new Size(760, 500), MinimumSize = new Size(380, 260),
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.None,
                StartPosition = FormStartPosition.Manual };
            window.SuspendLayout();
            NativeWindowTheme.Bind(window, () => palette().Dark);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(20, 14, 20, 0) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, ModuleNavigation.FooterButtonHeight + 2 * ModuleNavigation.ActionGap));
            heading = ModuleHeadingStyle.Create(title, true);
            heading.Margin = new Padding(0, 0, 0, ModuleNavigation.ActionGap);
            heading.Disposed += (sender, args) => ((Control)sender).Font.Dispose();
            layout.Controls.Add(heading, 0, 0);
            card = new Card { Dock = DockStyle.Fill, Padding = new Padding(12), Margin = Padding.Empty };
            viewer = new JournalTextBox { FollowUpdates = true, Dock = DockStyle.Fill, Font = source.Font };
            scroll = new JournalScrollBar { Dock = DockStyle.Right, Width = 14 };
            scroll.Bind(viewer);
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, ModuleNavigation.FooterButtonHeight + ModuleNavigation.ActionGap));
            var viewport = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            viewport.Controls.Add(viewer);
            viewport.Controls.Add(scroll);
            body.Controls.Add(viewport, 0, 0);
            var controls = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, ModuleNavigation.ActionGap, 0, 0), Margin = Padding.Empty };
            details = new BrandButton { Text = "Технические детали", Font = owner.Font };
            details.Click += delegate
            {
                technical = !technical;
                snapshot = null;
                viewRevision++;
                viewer.Text = "Читаем журнал…";
                details.Text = technical ? "К журналу действий" : "Технические детали";
                heading.Text = technical ? "Технические детали" : title;
                CopyText();
            };
            ModuleNavigation.RightAlignedFooterWithWideFirst(controls, 45, details);
            body.Controls.Add(controls, 0, 1);
            card.Controls.Add(body);
            layout.Controls.Add(card, 0, 1);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, ModuleNavigation.ActionGap, 0, ModuleNavigation.ActionGap), Margin = Padding.Empty };
            close = new BrandButton { Text = "Закрыть", Font = owner.Font };
            close.Click += delegate { window.Close(); };
            fileButton = new BrandButton { Text = "Открыть журнал", Font = owner.Font };
            fileButton.Click += async delegate
            {
                if (ApplicationJournal.Current == null && openFolder != null) { openFolder(window); return; }
                var button = fileButton;
                button.Enabled = false;
                try
                {
                    await ApplicationJournal.OpenLogAsync(window, JournalUiEvents.Module(owner), technical,
                        ShowInlineSummary ? source.Text : null);
                }
                finally
                {
                    if (button.IsHandleCreated && !button.IsDisposed)
                        try { button.BeginInvoke((MethodInvoker)delegate { if (!button.IsDisposed) button.Enabled = true; }); }
                        catch (InvalidOperationException) { }
                }
            };
            ModuleNavigation.RightAlignedFooter(footer, fileButton, close);
            layout.Controls.Add(footer, 0, 2);
            window.Controls.Add(layout);
            refresh = new Timer { Interval = 950 };
            refresh.Tick += delegate { if (ApplicationJournal.Current != null) CopyText(); };
            window.Disposed += delegate
            {
                refresh.Dispose(); refresh = null;
                window = null; viewer = null; scroll = null; card = null; heading = null; details = fileButton = close = null;
            };
            window.AutoScaleMode = AutoScaleMode.Dpi;
            window.AutoScaleDimensions = new SizeF(96, 96);
            window.ResumeLayout(true);
            ApplyTheme();
            ModuleNavigation.CenterOwned(owner, window);
            window.Show(owner);
            refresh.Start();
            viewer.Text = "Читаем журнал…";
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
            viewer.ForeColor = heading.ForeColor = colors.Text;
            scroll.Palette = close.Palette = fileButton.Palette = details.Palette = colors;
            NativeWindowTheme.Apply(window, colors.Dark);
        }

        private bool ShowInlineSummary { get { return !technical && owner is MonitorWindow && source.TextLength > 0; } }

        private sealed class DiskSnapshot
        {
            internal string File, Warning, Text;
            internal long Length, Modified;
        }

        private static DiskSnapshot ReadWhenChanged(ApplicationJournal journal, string module, bool debug, DiskSnapshot previous)
        {
            try
            {
                string path = journal.FileFor(module, debug, DateTime.Now);
                var info = new FileInfo(path);
                long length = info.Exists ? info.Length : -1;
                long modified = length < 0 ? 0 : info.LastWriteTimeUtc.Ticks;
                string warning = journal.StorageMessage;
                if (previous != null && previous.File == path && previous.Length == length &&
                    previous.Modified == modified && previous.Warning == warning) return null;
                return new DiskSnapshot { File = path, Length = length, Modified = modified, Warning = warning, Text = journal.ReadFile(path) };
            }
            catch (IOException) { return new DiskSnapshot { Text = "Не удалось прочитать файл журнала." }; }
            catch (UnauthorizedAccessException) { return new DiskSnapshot { Text = "Windows отказала в доступе к файлу журнала." }; }
        }

        private void CopyText()
        {
            var target = viewer;
            if (target == null || target.IsDisposed) return;
            var journal = ApplicationJournal.Current;
            if (journal == null || ShowInlineSummary)
            {
                snapshot = null;
                SetText(target, source.Text);
                return;
            }
            if (reading) return;
            reading = true;
            int request = viewRevision;
            string module = JournalUiEvents.Module(owner);
            bool debug = technical;
            DiskSnapshot previous = snapshot;
            Task.Run(() => ReadWhenChanged(journal, module, debug, previous)).ContinueWith(read =>
            {
                DiskSnapshot result;
                if (read.IsFaulted)
                {
                    ApplicationJournal.Failure(module, "journal.tail.failure", read.Exception.GetBaseException());
                    result = new DiskSnapshot { Text = "Не удалось прочитать файл журнала." };
                }
                else result = read.Result;
                if (owner.IsDisposed || !owner.IsHandleCreated) return;
                try
                {
                    owner.BeginInvoke((MethodInvoker)delegate
                    {
                        reading = false;
                        if (target != viewer || request != viewRevision || journal != ApplicationJournal.Current || ShowInlineSummary)
                        {
                            if (viewer != null) CopyText();
                            return;
                        }
                        if (result != null)
                        {
                            snapshot = result;
                            SetText(target, result.Text);
                        }
                    });
                }
                catch (InvalidOperationException) { } // The owner closed before the read finished.
            }, TaskScheduler.Default);
        }

        private static void SetText(JournalTextBox target, string text)
        {
            string previous = target.Text;
            if (previous == text) return;
            int start = target.SelectionStart, length = target.SelectionLength;
            // A rotated file or a change of view may replace the entire prefix.
            if (previous.Length > 0 && text.Length > previous.Length && text.StartsWith(previous, StringComparison.Ordinal))
                target.AppendText(text.Substring(previous.Length));
            else
                target.Text = text;
            start = Math.Min(start, target.TextLength);
            target.Select(start, Math.Min(length, target.TextLength - start));
        }
    }
}
