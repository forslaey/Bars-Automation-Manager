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
        internal static Task<DialogResult> ShowOwnedAsync(Form owner, Form dialog, bool lockOwner = true,
            bool centerOnDisplay = false, bool reactivateOwner = true)
        {
            if (owner.IsDisposed || ExitConfirmed) return Task.FromResult(DialogResult.Cancel);
            var completion = new TaskCompletionSource<DialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.DialogResult = DialogResult.None;
            CloseOnDialogResult(dialog, dialog);
            bool wasEnabled = owner.Enabled;
            dialog.FormClosed += delegate
            {
                if (!owner.IsDisposed)
                {
                    if (lockOwner) owner.Enabled = wasEnabled;
                    if (reactivateOwner && !ExitConfirmed && owner.Visible && wasEnabled) owner.Activate();
                }
                completion.TrySetResult(dialog.DialogResult);
            };
            dialog.Disposed += delegate { completion.TrySetResult(DialogResult.Cancel); };
            if (lockOwner) owner.Enabled = false;
            if (centerOnDisplay) dialog.Load += delegate { WindowPlacement.Center(dialog, Screen.FromControl(owner).WorkingArea); };
            else CenterOwned(owner, dialog);
            try { dialog.Show(owner); }
            catch { if (lockOwner && !owner.IsDisposed) owner.Enabled = wasEnabled; throw; }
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
        internal static void RightAlignedFooter(TableLayoutPanel row, params Button[] buttons)
        { LayoutFooter(row, true, buttons); }
        internal static void RightAlignedFooterWithWideFirst(TableLayoutPanel row, int extraWidth, params Button[] buttons)
        { LayoutFooter(row, true, buttons, extraWidth); }

        internal static void FooterWithHeight(TableLayoutPanel row, bool rightAligned, int height, params Button[] buttons)
        { LayoutFooter(row, rightAligned, buttons, height: height); }

        private static void LayoutFooter(TableLayoutPanel row, bool rightAligned, Button[] buttons, int firstExtra = 0, int height = FooterButtonHeight)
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
            var footer = new FooterPanel(labels, ordered, rightAligned, firstExtra, height) { Padding = row.Padding, Dock = DockStyle.Fill, Margin = Padding.Empty };
            row.Padding = Padding.Empty;
            row.Controls.Add(footer, 0, 0);
            row.ResumeLayout(true);
        }

        private sealed class FooterPanel : Panel
        {
            private readonly Control[] labels;
            private readonly Button[] buttons;
            private bool arranging;
            private readonly bool rightAligned;

            private float layoutScale = 1F;
            private readonly int firstExtra, logicalHeight;
            internal FooterPanel(Control[] labels, Button[] buttons, bool rightAligned, int firstExtra, int height)
            {
                this.rightAligned=rightAligned;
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

            protected override void ScaleControl(SizeF factor,BoundsSpecified specified)
            {
                layoutScale *= factor.Width;
                base.ScaleControl(factor,specified);
            }
            protected override void OnLayout(LayoutEventArgs e)
            {
                if (arranging) return;
                arranging = true;
                try
                {
                    base.OnLayout(e);
                    if (buttons == null || buttons.Length == 0) return;
                    var area = DisplayRectangle;
                    if (area.Width <= 0 || area.Height <= 0) return;
                    float scale = 1F;
                    if (IsHandleCreated) using (var graphics = CreateGraphics()) scale = graphics.DpiX / 96F;
                    int gap = ScaleGap(layoutScale);
                    bool fill = !rightAligned && labels.Length == 0;
                    int available = Math.Max(0, area.Width - gap * (buttons.Length - 1));
                    int extraFirst = Math.Min((int)Math.Round(firstExtra * scale), available / (buttons.Length + 1));
                    int equalWidth = Math.Max(1, (available - extraFirst) / buttons.Length);
                    int width = fill ? equalWidth : Math.Min((int)Math.Round(FooterButtonWidth * scale), equalWidth);
                    int height = Math.Min(area.Height, (int)Math.Round(logicalHeight * scale));
                    int x = fill ? area.Left : area.Right - width * buttons.Length - gap * (buttons.Length - 1) - extraFirst;
                    int y = area.Top + (area.Height - height) / 2;
                    var labelBounds = new Rectangle(area.Left, area.Top, Math.Max(0, x - area.Left - gap), area.Height);
                    foreach (var label in labels)
                        if (label.Bounds != labelBounds) label.Bounds = labelBounds;
                    int extra = fill ? area.Width - width * buttons.Length - gap * (buttons.Length - 1) : 0;
                    int buttonIndex = 0;
                    foreach (var button in buttons)
                    {
                        int buttonWidth = width + (buttonIndex == 0 ? extraFirst : 0) + (buttonIndex < extra ? 1 : 0);
                        var bounds = new Rectangle(x, y, buttonWidth, height);
                        if (button.Bounds != bounds) button.Bounds = bounds;
                        x += buttonWidth + gap;
                        buttonIndex++;
                    }
                }
                finally { arranging = false; }
            }
        }

        internal static void Configure(Button button)
        {button.Dock=DockStyle.None;button.Anchor=AnchorStyles.Right|AnchorStyles.Bottom;button.Margin=Padding.Empty;button.Size=new Size(140,40);}
    }
}
