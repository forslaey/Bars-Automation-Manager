using System;
using System.Drawing;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ServiceTool
{
    // Queue layout after the owning form is ready, including panels added to a visible form.
    internal abstract class DeferredContentPanel : Panel
    {
        private Form owner;
        private bool ready, pending, arranging;
        private int handleGeneration;

        private void ObserveOwner()
        {
            var next = FindForm();
            if (next == owner) return;
            if (owner != null) owner.Load -= OwnerLoaded;
            owner = next;
            ready = owner != null && owner.Visible;
            if (owner != null) owner.Load += OwnerLoaded;
        }

        private void OwnerLoaded(object sender, EventArgs e) { ready = true; PerformLayout(); }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (!Disposing && !IsDisposed) ObserveOwner();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            handleGeneration++;
            pending = false;
            base.OnHandleDestroyed(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && IsHandleCreated) PerformLayout();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Disposing || IsDisposed || !IsHandleCreated) return;
            ObserveOwner();
            if (owner != null && owner.Visible) ready = true;
            if (!ready || arranging || pending) return;
            int generation = handleGeneration;
            pending = true;
            BeginInvoke((MethodInvoker)delegate
            {
                if (generation != handleGeneration) return;
                pending = false;
                if (IsDisposed || Disposing || !IsHandleCreated || Parent == null) return;
                ObserveOwner();
                if (!ready) return;
                arranging = true;
                try { ArrangeContent(); }
                finally { arranging = false; }
            });
        }

        protected abstract void ArrangeContent();
        protected override void Dispose(bool disposing)
        {
            if (disposing && owner != null) { owner.Load -= OwnerLoaded; owner = null; ready = false; }
            base.Dispose(disposing);
        }
    }

    // DockStyle.Fill children do not contribute their overflowing MinimumSize
    // reliably to WinForms AutoScroll. Size the service content explicitly.
    internal sealed class FillContentPanel : DeferredContentPanel
    {
        internal DataGridView PreferredTable { get; set; }
        internal int PreferredVisibleRows { get; set; }
        private Size lastViewport;
        internal bool PreserveScrollOnFocus { get; set; }
        protected override Point ScrollToControl(Control activeControl)
        { return PreserveScrollOnFocus ? AutoScrollPosition : base.ScrollToControl(activeControl); }
        internal void RevealContent(Control control)
        {
            bool preserveFocus = PreserveScrollOnFocus;
            PreserveScrollOnFocus = false;
            try { ScrollControlIntoView(control); }
            finally { PreserveScrollOnFocus = preserveFocus; }
        }

        private readonly Control content;
        private readonly Dictionary<Control,TouchScrollSupport> touchHandlers=new Dictionary<Control,TouchScrollSupport>();
        private void AttachTouch(Control target)
        {
            if(touchHandlers.ContainsKey(target))return;
            if(target is ServiceGrid||target is TextBoxBase||target is ComboBox||target is GuideSectionListBox)return;
            touchHandlers[target]=new TouchScrollSupport(target,delta=>{
                if(!VerticalScroll.Visible)return;
                int position=-AutoScrollPosition.Y;
                AutoScrollPosition=new Point(-AutoScrollPosition.X,Math.Max(0,Math.Min(VerticalScroll.Maximum-VerticalScroll.LargeChange+1,position+delta)));
            }, true);
            target.ControlAdded += ChildAdded;
            target.ControlRemoved += ChildRemoved;
            foreach(Control child in target.Controls)AttachTouch(child);
        }
        private void ChildAdded(object sender, ControlEventArgs args) { AttachTouch(args.Control); }
        private void ChildRemoved(object sender, ControlEventArgs args) { DetachTouch(args.Control); }
        private void DetachTouch(Control target)
        {
            TouchScrollSupport handler;
            if (!touchHandlers.TryGetValue(target, out handler)) return;
            target.ControlAdded -= ChildAdded;
            target.ControlRemoved -= ChildRemoved;
            foreach (Control child in target.Controls) DetachTouch(child);
            handler.Dispose();
            touchHandlers.Remove(target);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) DetachTouch(this);
            base.Dispose(disposing);
        }
        [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr handle,string app,string identifiers);
        private void UpdateScrollTheme(){if(IsHandleCreated)SetWindowTheme(Handle,BackColor.GetBrightness()<0.5F?"DarkMode_Explorer":"Explorer",null);}
        protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);UpdateScrollTheme();}
        protected override void OnBackColorChanged(EventArgs e){base.OnBackColorChanged(e);UpdateScrollTheme();}
        internal FillContentPanel(Control content)
        {
            PreferredVisibleRows = 2;
            this.content=content;Dock=DockStyle.Fill;AutoScroll=true;DoubleBuffered=true;
            content.Dock=DockStyle.None;content.Anchor=AnchorStyles.Top|AnchorStyles.Left;Controls.Add(content);
            AttachTouch(this);
        }
        protected override void ArrangeContent()
        {
            AutoScrollMinSize = content.MinimumSize;
            for (int pass = 0; pass < 3; pass++)
            {
                Size before = ClientSize;
                var size = new Size(Math.Max(ClientSize.Width, content.MinimumSize.Width), Math.Max(ClientSize.Height, content.MinimumSize.Height));
                content.Bounds = new Rectangle(AutoScrollPosition, size);
                AdjustFormScrollbars(true);
                if (ClientSize == before) break;
            }
            if (PreferredTable != null && PreferredTable.IsHandleCreated && lastViewport != ClientSize && VerticalScroll.Visible)
            {
                int top = PointToClient(PreferredTable.PointToScreen(Point.Empty)).Y;
                int needed = PreferredTable.ColumnHeadersHeight + PreferredVisibleRows * PreferredTable.RowTemplate.Height;
                if (top >= 0 && top + needed > ClientSize.Height)
                    AutoScrollPosition = new Point(0, -AutoScrollPosition.Y + Math.Min(top, top + needed - ClientSize.Height));
            }
            lastViewport = ClientSize;
        }
    }
    // Limit the working area to the available screen bounds.
    // ScaleControl follows both WinForms DPI scaling and explicit Scale calls.
    internal sealed class BoundedContentPanel : DeferredContentPanel
    {
        private readonly Control content;
        private SizeF limit;

        internal BoundedContentPanel(Control content, Size maximum)
        {
            this.content = content;
            limit = maximum;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            AutoScroll = false;
            DoubleBuffered = true;
            content.Dock = DockStyle.None;
            content.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            Controls.Add(content);
        }

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            limit = new SizeF(limit.Width * factor.Width, limit.Height * factor.Height);
            base.ScaleControl(factor, specified);
        }

        protected override void ArrangeContent()
        {
            int width = Math.Max(content.MinimumSize.Width, Math.Min(ClientSize.Width, (int)Math.Round(limit.Width)));
            int height = Math.Max(content.MinimumSize.Height, Math.Min(ClientSize.Height, (int)Math.Round(limit.Height)));
            var bounds = new Rectangle(
                Math.Max(0, (ClientSize.Width - width) / 2),
                Math.Max(0, (ClientSize.Height - height) / 2), width, height);
            if (content.Bounds != bounds) content.Bounds = bounds;
        }
    }
}
