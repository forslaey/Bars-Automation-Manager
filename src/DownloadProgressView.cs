using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ServiceTool
{
    // Transport callbacks only replace a snapshot. Painting and animation stay on the UI thread.
    internal sealed class TransferProgress
    {
        internal string Stage, File, Key;
        internal long NetworkBytes = -1;
        internal long Bytes, Total;
        internal double Overall=-1;
        internal double StartedAt = -1;
        internal string WorkText;
        internal bool Complete, Paused, Failed, Cancelled, CleanupWarning;
        internal bool Active = true;
    }

    internal class DownloadProgressView : Control
    {
        readonly object sync = new object();
        readonly Timer animation = new Timer { Interval = 16 };
        readonly ToolTip tip = new DisabledHoverToolTip();
        private BrandButton pauseButton, progressCancelButton;
        private Action pauseAction;
        private bool downloadPaused;
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        TransferProgress snapshot = new TransferProgress { Stage = "Ожидание действия", Active=false };
        long operationId; bool operationRunning, operationAnimated;
        double operationStart = -1;
        long lastPaintSecond = -1;
        int workTotal,workDone;double workFraction;
        internal long OperationRevision {get{lock(sync)return operationId;}}
        internal void BeginOperation(string text,bool animated=true,int tasks=1,bool showElapsed=false)
        {
            if (ApplicationJournal.Current != null)
                ApplicationJournal.Event(JournalUiEvents.Module(FindForm()), "operation.begin", text, "tasks=" + tasks);
            lock(sync){operationId++;operationRunning=true;operationAnimated=animated;operationStart=showElapsed?clock.Elapsed.TotalSeconds:-1;workTotal=animated?Math.Max(0,tasks):0;workDone=0;workFraction=0;snapshot=WorkSnapshot(text);}
        }
        internal Action<string> OperationReporter {
            get { long id;lock(sync)id=operationId;return text=>{lock(sync){if(!operationRunning||id!=operationId)return;UpdateWorkMessage(text);}}; }
        }
        internal void FinishOperation(string text,bool success=false,bool failed=false,bool cancelled=false,bool showProcessedTotal=false)
        {
            if (ApplicationJournal.Current != null)
                ApplicationJournal.Event(JournalUiEvents.Module(FindForm()), "operation.finish", text,
                    "success=" + success + " | failed=" + failed + " | cancelled=" + cancelled);
            bool notify;
            lock (sync)
            {
                notify = operationRunning && operationAnimated && !cancelled;
                if(success)workDone=workTotal;
                var final=WorkSnapshot(OperationMessage.FinishSentence(text));
                if(success || (showProcessedTotal && !cancelled && workTotal>0 && workDone==workTotal)) final.Overall=1;
                operationRunning=false;operationId++;final.Complete=success;final.Failed=failed;final.Cancelled=cancelled;final.Active=false;final.StartedAt=-1;snapshot=final;
            }
            if (notify && (failed || success))
                NotificationSounds.Request(failed ? NotificationSound.Error : NotificationSound.Completed);
        }
        TransferProgress WorkSnapshot(string text){return new TransferProgress{Stage=text,Active=operationAnimated,StartedAt=operationStart,Key="operation-"+operationId,Overall=workTotal>0?Math.Min(.999,(workDone+workFraction)/workTotal):-1,WorkText=workTotal>0?"Выполнено задач: "+workDone+" из "+workTotal:""};}
        void UpdateWorkMessage(string text){
            if(text.StartsWith("BARS_FRACTION|")){var parts=text.Split(new[]{'|'},4);long done,total;if(parts.Length==4&&Int64.TryParse(parts[1],out done)&&Int64.TryParse(parts[2],out total)&&total>0){workFraction=Math.Max(workFraction,Math.Min(.999,done/(double)total));snapshot=WorkSnapshot(parts[3]);return;}}
            snapshot=WorkSnapshot(text);
        }
        internal void SetWork(int total){lock(sync){if(!operationRunning)return;workTotal=Math.Max(1,total);snapshot=WorkSnapshot(snapshot.Stage);}}
        internal void CompleteStep(){lock(sync){if(!operationRunning)return;workDone=Math.Min(workTotal,workDone+1);workFraction=0;snapshot=WorkSnapshot(snapshot.Stage);}}
        internal bool WorkFinished {get{lock(sync)return workTotal>0&&workDone==workTotal;}}
        internal Control WithJournal(Control journal)
        {
            var area=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=Padding.Empty};
            area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));area.RowStyles.Add(new RowStyle(SizeType.Absolute,112));area.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            Dock=DockStyle.Fill;Margin=new Padding(0,8,0,8);area.Controls.Add(this,0,0);area.Controls.Add(journal,0,1);return area;
        }
        double displayed, speed, sampleTime, lastTime, sheenPhase = .5;
        long sampleBytes;
        string sampleFile; bool wasPaused;
        TransferProgress lastPaint;
        internal ThemePalette Palette;
        internal BrandButton PauseButton { get { return pauseButton; } }
        internal bool SmoothFill = false;
        internal bool InlineDetails { get; set; }
        internal bool CompactEmptyDetails { get; set; }
        private bool hadDetailRows;

        private bool ShowDetailRows(TransferProgress progress)
        {
            return !InlineDetails && (!CompactEmptyDetails || progress.Bytes > 0 || progress.Total > 0 ||
                !string.IsNullOrEmpty(progress.File) || !string.IsNullOrEmpty(progress.WorkText));
        }
        internal Control PauseUpperButton { get; set; }
        internal bool AlignToScrollingActions { get; set; }
        internal Control PauseLowerButton { get; set; }
        internal bool AutoFitParentRow = true;
        internal double DisplayedFraction { get { return displayed; } }
        internal double SheenPhase { get { return sheenPhase; } }
        internal TransferProgress Snapshot { get { lock(sync) return snapshot; } }
        internal DownloadProgressView()
        {
            DoubleBuffered = true; Height = 96; Margin = Padding.Empty;
            AccessibleName = "Ход загрузки";
            animation.Tick += delegate { Advance(); };
        }
        internal void BindPause(Action toggle)
        {
            pauseAction=toggle;
            if(toggle!=null&&pauseButton==null)
            {
                pauseButton=new BrandButton {Margin=Padding.Empty,TabStop=true};
                pauseButton.Click+=delegate { if(pauseAction!=null)pauseAction(); };
                Controls.Add(pauseButton);
            }
            if(pauseButton!=null)pauseButton.Visible=toggle!=null;
            SetPaused(false);
            PerformLayout();
            if (Parent != null) Parent.PerformLayout();
        }

        internal void SetPaused(bool value)
        {
            downloadPaused=value;
            if(pauseButton!=null)
            {
                pauseButton.Palette=Palette??ThemePalette.Create(true);
                pauseButton.Text=value?"Продолжить":"Пауза";
            }
            Invalidate();
        }

        internal void PlacePauseButton(BrandButton button)
        {
            pauseButton = button;
            Controls.Add(button);
        }

        internal void PlaceCancelButton(BrandButton button)
        {
            progressCancelButton = button;
            Controls.Add(button);
        }

        private bool HasProgressActions
        {
            get { return HasInlinePause || progressCancelButton != null && progressCancelButton.Visible; }
        }

        private bool HasInlinePause
        {
            get { return pauseButton != null && pauseButton.Parent == this && pauseButton.Visible; }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (!HasProgressActions) return;
            using (var graphics = CreateGraphics())
            {
                float scale = graphics.DpiY / 96F;
                int width = (int)Math.Round(115 * graphics.DpiX / 96);
                int height = PauseHeight(scale);
                int y;
                int trackTop = ProgressTop(scale, out y);
                int right = ClientSize.Width;
                Point anchor;
                if (TryPauseAnchor(PauseUpperButton, out anchor) && (AlignToScrollingActions || anchor.Y <= 0) ||
                    TryPauseAnchor(PauseLowerButton, out anchor) && anchor.Y >= trackTop)
                    right = Math.Min(right, anchor.X);
                if (progressCancelButton != null && progressCancelButton.Visible)
                {
                    int left = Math.Max(0, right - width);
                    progressCancelButton.SetBounds(left, y, Math.Max(1, right - left), height);
                    right = Math.Max(0, left - ModuleNavigation.ScaleGap(scale));
                }
                if (HasInlinePause)
                {
                    int left = Math.Max(0, right - width);
                    pauseButton.SetBounds(left, y, Math.Max(1, right - left), height);
                }
            }
        }

        internal void RefreshPauseLayout()
        {
            if (!HasProgressActions) { Invalidate(); return; }
            PerformLayout();
            if (Parent != null) Parent.PerformLayout();
            Invalidate();
        }

        // Reserve the same line, track and detail heights used by OnPaint.
        private int LineHeight(float scale) { return Math.Max(Font.Height, (int)Math.Round(18 * scale)); }
        private int PauseHeight(float scale) { return LineHeight(scale) + (int)Math.Round(8 * scale); }

        private int ProgressTop(float scale, out int pauseTop)
        {
            pauseTop = 0;
            int trackTop = LineHeight(scale) + (int)Math.Round(10 * scale);
            Point anchor;
            int height = PauseHeight(scale);
            int gap = Math.Max(1, (int)Math.Round(3 * scale));
            if (TryPauseAnchor(PauseUpperButton, out anchor) && anchor.Y <= 0 && anchor.Y >= -(int)Math.Round(48 * scale))
            {
                trackTop = Math.Max(trackTop, height + Math.Max(2 * gap + anchor.Y, -anchor.Y));
                pauseTop = (anchor.Y + trackTop - height) / 2;
            }
            else if (PauseLowerButton != null && HasProgressActions)
            {
                int trackBottom = trackTop + (int)Math.Round(22 * scale);
                int lowerTop = TryPauseAnchor(PauseLowerButton, out anchor) ? anchor.Y : Height;
                pauseTop = Math.Max(trackBottom + gap, (trackBottom + lowerTop - height) / 2);
                pauseTop = Math.Min(pauseTop, Math.Max(trackBottom + gap, Height - height));
            }
            return trackTop;
        }

        private bool TryPauseAnchor(Control control, out Point anchor)
        {
            anchor = Point.Empty;
            if (!HasProgressActions || control == null || !control.Visible ||
                !IsHandleCreated || !control.IsHandleCreated) return false;
            var corner = new Point(control.Width, control == PauseUpperButton ? control.Height : 0);
            anchor = PointToClient(control.PointToScreen(corner));
            return anchor.X > 0;
        }

        private void FitProgressRow(object sender, EventArgs args)
        {
            if (!AutoFitParentRow) return;
            var parent = Parent as TableLayoutPanel;
            if (parent == null || !IsHandleCreated || IsDisposed) return;
            int index = parent.GetRow(this);
            if (index < 0 || index >= parent.RowStyles.Count) return;
            var row = parent.RowStyles[index];
            if (row.SizeType != SizeType.Absolute) return;
            int required = RequiredHeight;
            if (row.Height < required) row.Height = required;
        }
        internal int RequiredHeight
        {
            get { using (var graphics = CreateGraphics())
            {
                float scale = graphics.DpiY / 96F;
                int line = LineHeight(scale);
                int gap = (int)Math.Round(10 * scale);
                int pauseTop;
                int required = ProgressTop(scale, out pauseTop) + (int)Math.Round(22 * scale) + Margin.Vertical;
                int detailsHeight = ShowDetailRows(Snapshot) ? gap + line * 2 : 0;
                if (PauseLowerButton != null && HasProgressActions)
                {
                    if (CompactEmptyDetails)
                        return required + Math.Max(detailsHeight, Math.Max(1, (int)Math.Round(3 * scale)) + PauseHeight(scale));
                    return Math.Max(required + detailsHeight, pauseTop + PauseHeight(scale) + Margin.Vertical);
                }
                return required + detailsHeight;
            } }
        }
        private TableLayoutPanel progressHost;
        protected override void OnParentChanged(EventArgs e)
        {
            if (progressHost != null) progressHost.Layout -= FitProgressRow;
            base.OnParentChanged(e);
            progressHost = Parent as TableLayoutPanel;
            if (progressHost != null) progressHost.Layout += FitProgressRow;
        }
        internal void Report(TransferProgress progress)
        {
            if (progress == null) return;
            lock(sync){
                if(operationRunning&&workTotal>0){if(progress.Total>0)workFraction=Math.Max(workFraction,Math.Min(.999,progress.Bytes/(double)progress.Total));var overall=WorkSnapshot(progress.Stage);overall.File=progress.File;overall.Bytes=progress.Bytes;overall.NetworkBytes=progress.NetworkBytes;overall.Total=progress.Total;overall.Paused=progress.Paused;snapshot=overall;}
                else snapshot=progress;
            }
        }
        internal void Stage(string stage, string file = null, bool complete = false, bool failed = false, bool cancelled = false)
        {
            if(operationRunning){if(failed)FinishOperation(stage,failed:true);else if(cancelled)FinishOperation(stage,cancelled:true);else if(complete)FinishOperation(stage,success:true);else OperationReporter(stage);return;}
            var previous = Snapshot;
            Report(new TransferProgress { Stage = complete || failed || cancelled ? OperationMessage.FinishSentence(stage) : stage, File = file ?? previous.File, Bytes = 0, Total = 0, Complete = complete, Failed = failed, Cancelled = cancelled, Active=!complete&&!failed&&!cancelled&&stage.IndexOf("заверш",StringComparison.OrdinalIgnoreCase)<0 });
        }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); animation.Enabled = Visible && IsHandleCreated; }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); animation.Enabled = Visible; }
        void Advance()
        {
            var p = Snapshot; double now = clock.Elapsed.TotalSeconds;
            if (CompactEmptyDetails && hadDetailRows != ShowDetailRows(p))
            {
                hadDetailRows = ShowDetailRows(p);
                if (Parent != null) Parent.PerformLayout();
                Invalidate();
            }
            long measured=p.NetworkBytes>=0?p.NetworkBytes:p.Bytes;
            string key=p.Key??p.File;bool reset = sampleFile != key || (p.Overall<0&&measured < sampleBytes);
            if (reset) { sampleFile = key; sampleBytes = measured; sampleTime = now; speed = 0; displayed = 0; sheenPhase = .5; }
            bool paused=p.Paused||downloadPaused;
            if(paused||wasPaused!=paused){speed=0;sampleBytes=measured;sampleTime=now;}wasPaused=paused;
            if (now - sampleTime >= 1) { speed = Math.Max(0, measured - sampleBytes) / (now - sampleTime); sampleBytes = measured; sampleTime = now; }
            double target = TargetFraction(p);
            double elapsed = Math.Max(0, now - lastTime); lastTime = now;
            // Completion must be atomic: the same snapshot supplies 100% AND a full bar,
            // even when painting precedes the next timer tick or the UI thread is busy.
            if (p.Complete) displayed = 1;
            else if (!paused) displayed = !SmoothFill || !SystemInformation.IsMenuAnimationEnabled ? target : displayed + (target - displayed) * (1-Math.Exp(-elapsed/.45));
            long second = p.StartedAt < 0 ? -1 : (long)Math.Max(0, now - p.StartedAt);
            if (lastPaint != p || lastPaintSecond != second)
                AccessibleDescription = StatusText(p, second) + (p.Overall>=0||p.Total > 0 ? " " + Math.Floor(target * 100) + "%" : "");
            bool interpolating = !paused && Math.Abs(target-displayed) > .0005;
            if (!interpolating && !paused) displayed = target;
            bool movingSheen = HasProgressSheen(p) && !paused && SystemInformation.IsMenuAnimationEnabled;
            if (movingSheen) sheenPhase = (sheenPhase + Math.Min(elapsed, .1) / 1.5) % 1;
            if(lastPaint==null||lastPaint.File!=p.File)tip.SetToolTip(this,p.File??"");animation.Interval=interpolating?16:movingSheen?33:100;
            if(interpolating||movingSheen||lastPaint!=p||lastPaintSecond!=second){lastPaint=p;lastPaintSecond=second;Invalidate();}
        }

        private static double TargetFraction(TransferProgress progress)
        {
            if (progress.Complete) return 1;
            if (progress.Overall >= 0) return progress.Overall;
            return progress.Total > 0 ? Math.Min(.999, Math.Max(0, progress.Bytes / (double)progress.Total)) : 0;
        }

        internal static bool HasProgressSheen(TransferProgress progress)
        {
            return progress.Active && !progress.Complete && !progress.Failed && !progress.Cancelled;
        }

        private static void DrawProgressSheen(Graphics graphics, GraphicsPath filled, RectangleF bounds, Color highlight, double phase)
        {
            if (bounds.Width < 2) return;
            float half = Math.Min(.5F, Math.Max(.12F, 80F * graphics.DpiX / (96F * bounds.Width)));
            float center = (float)phase * (1 + half * 2) - half;
            var stops = new List<float> { 0F };
            foreach (float position in new[] { center - half, center, center + half })
                if (position > 0F && position < 1F) stops.Add(position);
            stops.Add(1F);
            var blend = new ColorBlend(stops.Count);
            blend.Positions = stops.ToArray();
            var shades = new Color[stops.Count];
            for (int i = 0; i < shades.Length; i++)
            {
                float strength = Math.Max(0F, 1F - Math.Abs(stops[i] - center) / half);
                shades[i] = Color.FromArgb((int)Math.Round(180F * strength * strength), highlight);
            }
            blend.Colors = shades;
            using (var sheen = new LinearGradientBrush(bounds, shades[0], shades[shades.Length - 1], 0F))
            {
                sheen.InterpolationColors = blend;
                graphics.FillPath(sheen, filled);
            }
        }
        internal static string StatusText(TransferProgress snapshot, long elapsedSeconds, bool inlineDetails = false)
        {
            string text = OperationMessage.FinishSentence(snapshot.Stage);
            if (inlineDetails && !String.IsNullOrEmpty(snapshot.WorkText))
                text = (text + " " + OperationMessage.FinishSentence(snapshot.WorkText)).TrimStart();
            if (elapsedSeconds < 0) return text;
            var elapsed = TimeSpan.FromSeconds(elapsedSeconds);
            text += " Прошло " + ((long)elapsed.TotalHours).ToString("00") + elapsed.ToString(@"\:mm\:ss") + ".";
            if (!String.IsNullOrWhiteSpace(snapshot.File)) text += " Файл: " + snapshot.File;
            return text.TrimStart();
        }

        internal static string SizeText(long value) { return (value / 1048576D).ToString("0.0") + " МБ"; }
        static GraphicsPath Capsule(RectangleF rect)
        {
            var path=new GraphicsPath();float diameter=Math.Min(rect.Width,rect.Height);
            if(diameter<=0)return path;
            path.AddArc(rect.Left,rect.Top,diameter,rect.Height,90,180);
            path.AddArc(rect.Right-diameter,rect.Top,diameter,rect.Height,270,180);
            path.CloseFigure();return path;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); var p = Snapshot; var colors = Palette ?? ThemePalette.Create(true);
            float scale = e.Graphics.DpiX / 96F;
            Func<int,int> px = n => (int)Math.Round(n * scale);
            e.Graphics.Clear(Parent == null ? colors.Canvas : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            int line = LineHeight(scale), gap = px(10), pauseTop;
            int barTop = ProgressTop(scale, out pauseTop);
            var bar = new Rectangle(1, barTop, Math.Max(1, Width - 2), px(22));
            double target = TargetFraction(p);
            string percent = p.Complete || p.Overall >= 0 || p.Total > 0 ? Math.Floor(target * 100) + "%" : "";
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            int percentWidth = percent.Length == 0 ? 0 : TextRenderer.MeasureText(e.Graphics, "100%", Font, Size.Empty, flags).Width + px(12);
            long second = p.StartedAt < 0 ? -1 : (long)Math.Max(0, clock.Elapsed.TotalSeconds - p.StartedAt);
            int pauseWidth=HasInlinePause?Width-pauseButton.Left+px(8):0;
            int headerPauseWidth = PauseLowerButton == null ? pauseWidth : 0;
            string stage = downloadPaused?"Пауза. Полученные данные сохранены.":StatusText(p, second, InlineDetails);
            int statusTop = PauseUpperButton != null && pauseWidth > 0 ? pauseTop + (PauseHeight(scale) - line) / 2 : 0;
            TextRenderer.DrawText(e.Graphics, stage, Font, new Rectangle(1,statusTop,Math.Max(1,Width-percentWidth-headerPauseWidth-2),line), colors.Text, flags | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, percent, Font, new Rectangle(Width-percentWidth-headerPauseWidth,statusTop,percentWidth,line), colors.Text, flags | TextFormatFlags.Right);
            bool interrupted = p.Failed || p.Cancelled;
            bool active = HasProgressSheen(p);
            double phase = SystemInformation.IsMenuAnimationEnabled ? sheenPhase : .5;
            Color interruptionColor = colors.Dark ? Color.FromArgb(255,116,109) : Color.FromArgb(179,41,54);
            using(var shape = Capsule(bar))
            using(var track = new SolidBrush(colors.Dark ? colors.SurfaceAlt : Color.FromArgb(211,223,216)))
            {
                // Do not clip to a rounded region: GDI+ region clipping has aliased edges.
                e.Graphics.FillPath(track, shape);
                Color accent = interrupted ? interruptionColor : active || p.Complete ? colors.ActiveProgressFill :
                    p.Paused ? colors.Muted : colors.Accent;
                Color end = p.Complete ? colors.CompletedProgressEnd : ControlPaint.Light(accent);
                float width = p.Overall >= 0 || p.Total > 0 || p.Complete ? bar.Width * (float)(p.Complete || !SmoothFill ? target : displayed) : 0;
                if (width > 0)
                {
                    var bounds = new RectangleF(bar.Left, bar.Top, width, bar.Height);
                    using (var filled = Capsule(bounds))
                    using (Brush fill = interrupted || active ? (Brush)new SolidBrush(accent) : new LinearGradientBrush(bar, accent, end, 0F))
                    {
                        e.Graphics.FillPath(fill, filled);
                        if (active) DrawProgressSheen(e.Graphics, filled, bounds, colors.ProgressSheen, phase);
                    }
                }
                else if (active)
                    DrawProgressSheen(e.Graphics, shape, bar, colors.Dark ? colors.ProgressSheen : colors.SeaWave, phase);
                using(var outline=new Pen(interrupted ? interruptionColor : colors.Border,Math.Max(1F,scale)))e.Graphics.DrawPath(outline,shape);
            }
            if (!ShowDetailRows(p)) return;
            string details = p.Total > 0 ? SizeText(p.Bytes) + " из " + SizeText(p.Total) : p.Bytes > 0 ? SizeText(p.Bytes) : "";
            if(!String.IsNullOrEmpty(p.WorkText)) details=OperationMessage.FinishSentence(p.WorkText)+(details.Length>0?" Объём: "+details:"");
            bool receiving = p.Stage != null && p.Stage.StartsWith("Скачивание") && !p.Paused && !interrupted && !p.Complete;
            if(receiving && speed > 0)
            {
                details = (OperationMessage.FinishSentence(details) + " Скорость: " + SizeText((long)speed) + "/с.").TrimStart();
                if(p.Total > p.Bytes) details += " Осталось около " + Math.Ceiling((p.Total-p.Bytes)/speed).ToString("0") + " с.";
            }
            int detailWidth = Math.Max(1, Width - 2 - (PauseLowerButton == null ? 0 : pauseWidth));
            TextRenderer.DrawText(e.Graphics, details, Font, new Rectangle(1,bar.Bottom+gap,detailWidth,line), colors.Text, flags | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, p.File ?? "", Font, new Rectangle(1,bar.Bottom+gap+line,detailWidth,line), colors.Muted, flags | TextFormatFlags.PathEllipsis);
        }
        protected override void Dispose(bool disposing) { if(disposing) {animation.Dispose();tip.Dispose();} base.Dispose(disposing); }
    }
}
