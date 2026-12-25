using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace ServiceTool
{
    internal static class ModuleHeadingStyle
    {
        internal const int Left=12, Top=8;
        internal static Label Create(string text,bool alignToEdge=false)
        { return new FlushLabel {InkLeft=alignToEdge?(System.Func<Graphics,int>)(g=>0):null,Text=text,Font=new Font("Segoe UI",15F,FontStyle.Bold),Dock=DockStyle.Fill,Margin=Padding.Empty,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true}; }
    }
    internal interface IModuleOperation
    {
        string ActiveOperation { get; }
    }
    internal static class ModuleNavigation
    {
        internal const int FooterButtonWidth = 164, FooterButtonHeight = 40, ActionGap = 10;
        internal static bool ReturnToHub()
        {
            var context = ManagerApplicationContext.ActiveContext;
            return context != null && context.ShowHub();
        }
        internal static T ShowDialog<T>(Form owner, System.Func<T> factory) where T : Form
        {
            var context=ManagerApplicationContext.ActiveContext;
            T form=context==null?factory():context.Dialog(factory);
            if(form.IsHandleCreated)form.StartPosition=FormStartPosition.Manual;
            var module=form as ManagerModuleForm; if(module!=null)module.SetTheme(ThemePreference.LoadDark(),false);
            try { ScopedDialogs.Show(owner, form); return form; }
            finally { if(context==null)form.Dispose(); }
        }
        private sealed class OwnerLock
        {
            internal bool WasEnabled;
            internal int Count;
            internal BrandButton[] ActiveButtons;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form, OwnerLock> ownerLocks =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Form, OwnerLock>();

        internal static System.Action LockOwner(Form owner)
        {
            var state = ownerLocks.GetValue(owner, form => new OwnerLock { WasEnabled = form.Enabled });
            if (state.Count++ == 0)
            {
                state.ActiveButtons = EnabledButtons(owner).ToArray();
                foreach (var button in state.ActiveButtons) button.KeepAppearanceWhileModal = true;
                owner.Enabled = false;
            }
            bool released = false;
            return () =>
            {
                if (released) return;
                released = true;
                if (--state.Count != 0) return;
                ownerLocks.Remove(owner);
                foreach (var button in state.ActiveButtons)
                {
                    if (button.IsDisposed) continue;
                    button.KeepAppearanceWhileModal = false;
                    button.Invalidate();
                }
                if (!owner.IsDisposed && !owner.Disposing) owner.Enabled = state.WasEnabled;
            };
        }

        private static System.Collections.Generic.IEnumerable<BrandButton> EnabledButtons(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (!child.Enabled) continue;
                var button = child as BrandButton;
                if (button != null) yield return button;
                foreach (var nested in EnabledButtons(child)) yield return nested;
            }
        }

        internal static Task<DialogResult> ShowOwnedAsync(Form owner, Form dialog, bool lockOwner = true,
            bool centerOnDisplay = false, bool reactivateOwner = true)
        {
            if (owner.IsDisposed || ExitConfirmed) return Task.FromResult(DialogResult.Cancel);
            var completion = new TaskCompletionSource<DialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.DialogResult = DialogResult.None;
            CloseOnDialogResult(dialog, dialog);
            System.Action release = lockOwner ? LockOwner(owner) : (System.Action)(() => { });
            dialog.FormClosed += delegate
            {
                release();
                if (reactivateOwner && !owner.IsDisposed && !owner.Disposing && !ExitConfirmed && owner.Visible && owner.Enabled)
                    owner.Activate();
                completion.TrySetResult(dialog.DialogResult);
            };
            dialog.Disposed += delegate
            {
                release();
                completion.TrySetResult(DialogResult.Cancel);
            };
            try
            {
                if (centerOnDisplay) dialog.Load += delegate { WindowPlacement.Center(dialog, Screen.FromControl(owner).WorkingArea); };
                else CenterOwned(owner, dialog);
                dialog.Show(owner);
            }
            catch { release(); throw; }
            return completion.Task;
        }

        internal static void CenterOwned(Form owner, Form dialog)
        {
            var area = Screen.FromControl(owner).WorkingArea;
            var bounds = owner.WindowState == FormWindowState.Minimized ? owner.RestoreBounds : owner.Bounds;
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Load += delegate
            {
                var centered = new Rectangle(bounds.Left + (bounds.Width - dialog.Width) / 2,
                    bounds.Top + (bounds.Height - dialog.Height) / 2, dialog.Width, dialog.Height);
                dialog.Bounds = WindowPlacement.Fit(centered, area);
            };
        }

        private static void CloseOnDialogResult(Control container, Form dialog)
        {
            foreach (Control child in container.Controls)
            {
                if (child is IButtonControl)
                    child.Click += delegate
                    {
                        if (!dialog.IsDisposed && dialog.DialogResult != DialogResult.None) dialog.Close();
                    };
                CloseOnDialogResult(child, dialog);
            }
        }

        internal static void EqualButtons(TableLayoutPanel row, Control scroll)
        {
            bool arranging = false;
            row.Layout += delegate
            {
                if (arranging || row.Width < 1) return;
                arranging = true;
                try
                {
                    int columns = row.ColumnCount;
                    int gap = ScaleGap(row);
                    int inset = scroll.Visible ? scroll.Width : 0;
                    int widthForButtons = Math.Max(columns, row.ClientSize.Width - inset - gap * (columns - 1));
                    int buttonWidth = widthForButtons / columns;
                    int remainder = widthForButtons % columns;
                    row.Padding = new Padding(0, 0, inset, 0);
                    for (int i = 0; i < columns; i++)
                    {
                        int spacing = i < columns - 1 ? gap : 0;
                        var control = row.GetControlFromPosition(i, 0);
                        if (control != null) control.Margin = new Padding(0, 0, spacing, 0);
                        int columnWidth = buttonWidth + spacing + (i < remainder ? 1 : 0);
                        var column = row.ColumnStyles[i];
                        if (column.SizeType == SizeType.Absolute && column.Width == columnWidth) continue;
                        column.SizeType = SizeType.Absolute;
                        column.Width = columnWidth;
                    }
                }
                finally { arranging = false; }
            };
        }
        internal static bool ExitConfirmed
        { get { var context = ManagerApplicationContext.ActiveContext; return context != null && context.ExitConfirmed; } }

        internal static void AddCloseButton(TableLayoutPanel footer, Button back, Button close, int row)
        {
            int column = footer.ColumnCount++;
            footer.ColumnStyles[column - 1].Width += ActionGap;
            back.Margin = new Padding(0, 0, ActionGap, 0);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            Configure(close);
            close.Click += delegate { close.FindForm().Close(); };
            footer.Controls.Add(close, column, row);
            StandardFooter(footer, footer.Controls.OfType<Button>().OrderBy(button => footer.GetColumn(button)).ToArray());
        }
        internal static int ScaleGap(Control control)
        {
            if (!control.IsHandleCreated) return ActionGap;
            using (var graphics = control.CreateGraphics())
                return ScaleGap(graphics.DpiX / 96F);
        }

        internal static int ScaleGap(float scale)
        {
            return Math.Max(1, (int)Math.Round(ActionGap * scale));
        }

        internal static void StandardFooter(TableLayoutPanel row, params Button[] buttons)
        { LayoutFooter(row, false, buttons); }
        internal static void StandardFooterWithLastPair(TableLayoutPanel row, params Button[] buttons)
        { LayoutFooter(row, false, buttons, keepLastPair: true); }
        internal static void RightAlignedFooter(TableLayoutPanel row, params Button[] buttons)
        { LayoutFooter(row, true, buttons); }
        internal static void RightAlignedFooterWithWideFirst(TableLayoutPanel row, int extraWidth, params Button[] buttons)
        { LayoutFooter(row, true, buttons, extraWidth); }

        internal static void FooterWithHeight(TableLayoutPanel row, bool rightAligned, int height, params Button[] buttons)
        { LayoutFooter(row, rightAligned, buttons, height: height); }

        // Only the settings shortcut group opts in. Keep standard heights and gaps.
        internal static void FitSingleLineCaptions(TableLayoutPanel row)
        {
            var panel = row.Controls.OfType<FooterPanel>().Single();
            panel.FitCaptions = true;
            panel.PerformLayout();
        }

        internal static int PreferredFooterHeight(Control row)
        {
            var panel = row.Controls.OfType<FooterPanel>().FirstOrDefault();
            return panel == null ? row.Height : panel.RequiredHeight(Math.Max(1, row.ClientSize.Width - row.Padding.Horizontal)) + row.Padding.Vertical;
        }

        internal static int[] FooterRows(int width, int count, int exits, float scale)
        {
            int gap = ScaleGap(scale), minimum = (int)Math.Round(FooterButtonWidth * scale);
            int capacity = Math.Max(1, Math.Min(count, (Math.Max(1, width) + gap) / (minimum + gap)));
            int rows = (count + capacity - 1) / capacity;
            var counts = Enumerable.Repeat(capacity, rows).ToArray();
            counts[rows - 1] = count - capacity * (rows - 1);
            int last = Math.Min(capacity, exits);
            for (int i = rows - 2; i >= 0 && counts[rows - 1] < last; i--)
            {
                int move = Math.Min(counts[i] - 1, last - counts[rows - 1]);
                counts[i] -= move; counts[rows - 1] += move;
            }
            return counts;
        }

        private static void LayoutFooter(TableLayoutPanel row, bool rightAligned, Button[] buttons, int firstExtra = 0, int height = FooterButtonHeight, bool keepLastPair = false)
        {
            var labels = row.Controls.Cast<Control>().Where(control => !(control is Button)).ToArray();
            row.SuspendLayout();
            row.Controls.Clear();
            row.ColumnStyles.Clear();
            row.RowStyles.Clear();
            row.ColumnCount = row.RowCount = 1;
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            // Keep the order within each group, including “В меню” before “Закрыть”.
            var ordered = buttons.OrderBy(button =>
            {
                var branded = button as BrandButton;
                return branded != null ? branded.IsExitAction
                    : button.DialogResult == DialogResult.Cancel || button.DialogResult == DialogResult.No;
            }).ToArray();
            var footer = new FooterPanel(labels, ordered, rightAligned, firstExtra, height, keepLastPair) { Padding = row.Padding, Dock = DockStyle.Fill, Margin = Padding.Empty };
            row.Padding = Padding.Empty;
            row.Controls.Add(footer, 0, 0);
            row.ResumeLayout(true);
        }

        private sealed class FooterPanel : Panel
        {
            private readonly Control[] labels;
            private readonly Button[] buttons;
            private bool arranging;
            private bool pendingLayout;
            private readonly bool rightAligned;
            private readonly bool keepLastPair;

            private readonly int firstExtra, logicalHeight;
            internal FooterPanel(Control[] labels, Button[] buttons, bool rightAligned, int firstExtra, int height, bool keepLastPair)
            {
                this.rightAligned=rightAligned;
                this.keepLastPair = keepLastPair;
                this.firstExtra=firstExtra;
                logicalHeight=height;
                this.labels = labels;
                this.buttons = buttons;
                int tabIndex = 0;
                foreach (var control in labels.Concat(buttons))
                {
                    control.Dock = DockStyle.None;
                    control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                    control.Margin = Padding.Empty;
                    control.TabIndex = tabIndex++;
                    Controls.Add(control);
                }
            }

            private float EffectiveScale
            {
                get
                {
                    if (!IsHandleCreated) return 1F;
                    using (var graphics = CreateGraphics()) return graphics.DpiX / 96F;
                }
            }

            internal bool FitCaptions;
            private int[] Rows(int width)
            {
                int exits = buttons.Reverse().TakeWhile(button =>
                {
                    var brand = button as BrandButton;
                    return brand != null && brand.IsExitAction;
                }).Count();
                if (FitCaptions && buttons.Length > 0)
                {
                    int gap = ScaleGap(EffectiveScale);
                    int widest = buttons.Max(b => TextRenderer.MeasureText(b.Text, b.Font, Size.Empty,
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width) + (int)Math.Ceiling(16 * EffectiveScale);
                    int available = Math.Max(0, width - Padding.Horizontal);
                    int capacity = Math.Max(1, (available + gap) / (Math.Max(widest, (int)Math.Round(FooterButtonWidth * EffectiveScale)) + gap));
                    if (capacity < buttons.Length)
                    {
                        int rows = (buttons.Length + capacity - 1) / capacity;
                        return Enumerable.Range(0, rows).Select(i => buttons.Length / rows + (i < buttons.Length % rows ? 1 : 0)).ToArray();
                    }
                }
                return FooterRows(width - Padding.Horizontal, buttons.Length, keepLastPair ? Math.Max(2, exits) : exits, EffectiveScale);
            }

            internal int RequiredHeight(int width)
            {
                int count = Rows(width).Length;
                return Padding.Vertical + count * (int)Math.Round(logicalHeight * EffectiveScale) +
                    (count - 1) * ScaleGap(EffectiveScale);
            }

            private void ReserveHeight(int required)
            {
                var host = Parent as TableLayoutPanel;
                if (host == null || FindForm() == null || !FindForm().Visible) return;
                var parent = host.Parent as TableLayoutPanel;
                if (parent != null && parent.GetRowSpan(host) == 1)
                {
                    var style = parent.RowStyles[parent.GetRow(host)];
                    int height = required + host.Padding.Vertical + host.Margin.Vertical;
                    if (style.SizeType == SizeType.Absolute && style.Height != height)
                    {
                        style.Height = height;
                        if (!pendingLayout && IsHandleCreated)
                        {
                            pendingLayout = true;
                            BeginInvoke((MethodInvoker)delegate {
                                pendingLayout = false;
                                if (IsDisposed || Parent == null) return;
                                if (Parent.Parent != null) Parent.Parent.PerformLayout(Parent, "PreferredSize");
                                Parent.PerformLayout(); PerformLayout();
                            });
                        }
                    }
                }
            }
            protected override void OnLayout(LayoutEventArgs e)
            {
                if (arranging) return;
                arranging = true;
                try
                {
                    // This panel is the only cell in its host. A nested layout
                    // can resize that host during our own layout notification.
                    if (Parent != null && Dock == DockStyle.Fill && Bounds != Parent.DisplayRectangle)
                        Bounds = Parent.DisplayRectangle;
                    base.OnLayout(e);
                    if (buttons == null || buttons.Length == 0) return;
                    float scale = EffectiveScale;
                    ReserveHeight(RequiredHeight(Width));
                    if (Parent != null && Dock == DockStyle.Fill && Bounds != Parent.DisplayRectangle)
                        Bounds = Parent.DisplayRectangle;
                    var area = DisplayRectangle;
                    if (area.Width <= 0 || area.Height <= 0) return;
                    int gap = ScaleGap(scale);
                    bool fill = !rightAligned && labels.Length == 0;
                    var rows = Rows(Width);
                    int columns = rows.Max();
                    int available = Math.Max(0, area.Width - gap * (columns - 1));
                    int extraFirst = Math.Min((int)Math.Round(firstExtra * scale),
                        Math.Max(0, available - columns * (int)Math.Round(FooterButtonWidth * scale)));
                    int equalWidth = Math.Max(1, (available - extraFirst) / columns);
                    int width = fill ? equalWidth : Math.Min((int)Math.Round(FooterButtonWidth * scale), equalWidth);
                    width = Math.Max((int)Math.Round(FooterButtonWidth * scale), width);
                    int height = (int)Math.Round(logicalHeight * scale);
                    int blockHeight = rows.Length * height + (rows.Length - 1) * gap;
                    int y = area.Top + Math.Max(0, (area.Height - blockHeight) / 2);
                    int x = fill ? area.Left : area.Right - width * rows[0] - gap * (rows[0] - 1) - extraFirst;
                    // On a wrapped footer, buttons in lower rows can extend under the
                    // space left beside the first row. Keep its status above those buttons.
                    var labelBounds = new Rectangle(area.Left, rows.Length > 1 ? y : area.Top,
                        Math.Max(0, x - area.Left - gap), rows.Length > 1 ? height : area.Height);
                    foreach (var label in labels)
                        if (label.Bounds != labelBounds) label.Bounds = labelBounds;
                    int buttonIndex = 0;
                    for (int row = 0; row < rows.Length; row++)
                    {
                        int extra = fill && rows[row] == columns ? area.Width - width * columns - gap * (columns - 1) : 0;
                        x = fill && rows[row] == columns ? area.Left : area.Right - width * rows[row] - gap * (rows[row] - 1) - (row == 0 ? extraFirst : 0);
                        for (int column = 0; column < rows[row]; column++)
                        {
                            var button = buttons[buttonIndex];
                            int buttonWidth = width + (buttonIndex == 0 ? extraFirst : 0) + (column < extra ? 1 : 0);
                            var bounds = new Rectangle(x, y + row * (height + gap), buttonWidth, height);
                            if (button.Bounds != bounds) button.Bounds = bounds;
                            x += buttonWidth + gap; buttonIndex++;
                        }
                    }
                }
                finally { arranging = false; }
            }
        }

        internal static void Configure(Button button)
        {button.Dock=DockStyle.None;button.Anchor=AnchorStyles.Right|AnchorStyles.Bottom;button.Margin=Padding.Empty;button.Size=new Size(140,40);}
    }
}
