using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class SoftwareManagerForm : ManagerModuleForm, IModuleOperation
    {
        private readonly ServiceGrid grid=new ServiceGrid();
        private readonly LibraryGridScrollBar gridScroll=new LibraryGridScrollBar();
        private readonly HashSet<string> selection=new HashSet<string>(), selectable=new HashSet<string>();
        private readonly Font headerFont=new Font("Segoe UI",10.5F,FontStyle.Bold);
        private readonly Dictionary<string,SoftwarePackage> packages=new Dictionary<string,SoftwarePackage>(), offline=new Dictionary<string,SoftwarePackage>();
        private readonly Dictionary<string,SoftwarePackage> networkPackages = new Dictionary<string,SoftwarePackage>();
        private readonly Dictionary<string,SoftwareCheck> checks=new Dictionary<string,SoftwareCheck>();
        private readonly BrandCheckBox remote=new BrandCheckBox();
        private readonly BrandTextBox sourceLabel;
        private readonly Label activity;
        private readonly BrandButton refresh,install,cancel,folderButton,back,associations,remove,access;
        private readonly DownloadProgressView transfer=new DownloadProgressView{Dock=DockStyle.Fill,Margin=new Padding(0,4,0,8)};
        private readonly JournalTextBox journal=new JournalTextBox { FollowUpdates = true };
        private readonly bool preview;
        private readonly bool serviceInstaller;
        private readonly SoftwareDefinition[] apps;
        private readonly Func<string,SoftwarePackage> latestSource;
        private string source;
        private bool busy,checking,checkWaitingVisible,closeAfter,fittingRows,fitRowsPending;
        private volatile bool cancelled;
        private LibrarySession session;
        private CancellationTokenSource downloadCancellation;
        internal bool MenuRequested {get;private set;}
        internal override void ResumeSession() { MenuRequested=false; closeAfter=false; base.ResumeSession(); }
        internal SoftwareManagerForm(bool previewMode) : this(previewMode,SoftwareSources.Latest) {}
        internal SoftwareManagerForm(bool previewMode,Func<string,SoftwarePackage> versions) : this(previewMode,versions,false) {}
        internal SoftwareManagerForm(bool previewMode,Func<string,SoftwarePackage> versions,bool serviceInstaller)
            : base(serviceInstaller ? "Установка программ" : "Прикладные программы",new Size(1120,880))
        {
            if(versions==null)throw new ArgumentNullException("versions");latestSource=versions;
            this.serviceInstaller=serviceInstaller;
            apps=serviceInstaller ? SoftwareCatalog.ServiceApps : SoftwareCatalog.Apps;
            FormBorderStyle=FormBorderStyle.Sizable; preview=previewMode; MinimumSize=new Size(840,500); Root.AutoScroll=false; Root.RowStyles[0].Height=76;
            EnableCompactBanner(76);
            var body=new BufferedLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Margin=Padding.Empty,MinimumSize=Size.Empty}; body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute,96));
            body.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute,serviceInstaller ? 0 : 44));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute,
                2 * ModuleNavigation.FooterButtonHeight + 2 * ModuleNavigation.ActionGap));
            var heading=new BufferedLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=3,Margin=new Padding(0,0,0,12),Padding=new Padding(0,8,0,0)};
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,520));
            heading.RowStyles.Add(new RowStyle(SizeType.Absolute,8));heading.RowStyles.Add(new RowStyle(SizeType.Absolute,32));heading.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var title=ModuleHeading(serviceInstaller ? "Установка программ" : "Программы для рабочего места пользователя");((FlushLabel)title).WrapLines=true;title.AutoEllipsis=false;title.Margin=new Padding(0,0,12,0);heading.Controls.Add(title,0,1);
            var folderCaption=Caption("Папка установщиков:",true);heading.Controls.Add(folderCaption,1,1);
            sourceLabel=new BrandTextBox {Text="Папка не выбрана",ReadOnly=true,AutoSize=false,Palette=Colors};
            folderButton=Button("Выбрать папку",false);folderButton.Click+=async delegate {if(!busy&&ChooseSource())await RefreshPackages();};
            var sourceRow=new PathPickerRow(sourceLabel,folderButton,176){Dock=DockStyle.Fill};heading.Controls.Add(sourceRow,1,2);
            heading.Layout+=delegate
            {
                int width=Math.Min(heading.ClientSize.Width,sourceRow.PreferredRowWidth);
                if(heading.ColumnStyles[1].Width!=width)heading.ColumnStyles[1].Width=width;
                float scale=sourceRow.PreferredRowHeight/40F;
                int available=Math.Max(1,heading.ClientSize.Width-width-title.Margin.Horizontal);
                int measured=TextRenderer.MeasureText(title.Text,title.Font,new Size(available,Int32.MaxValue),TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak).Height;
                float shared=Math.Max(32*scale,measured),blank=Math.Max(0,40*scale-shared);
                if(Math.Abs(heading.RowStyles[0].Height-blank)>.1F)heading.RowStyles[0].Height=blank;
                if(Math.Abs(heading.RowStyles[1].Height-shared)>.1F)heading.RowStyles[1].Height=shared;
            };
            body.Controls.Add(heading,0,0);
            var tableCard=new Panel {Dock=DockStyle.Fill,Padding=Padding.Empty,Margin=Padding.Empty};
            ConfigureGrid();gridScroll.Dock=DockStyle.Right;gridScroll.Width=14;gridScroll.AlignToRows=true;gridScroll.AutoHideWhenUnused=false;gridScroll.Bind(grid);tableCard.Controls.Add(grid);tableCard.Controls.Add(gridScroll);
            // Measure against the narrow lane first, then reclaim it only when all rows fit.
            tableCard.SizeChanged+=delegate{QueueFitRows();};
            body.Controls.Add(tableCard,0,1);
            grid.ColumnWidthChanged+=delegate{QueueFitRows();};
            var options=new BufferedLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=1,Margin=Padding.Empty,Padding=new Padding(0,8,0,8)};
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));options.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            remote.Dock=DockStyle.Fill;remote.Margin=Padding.Empty;remote.Palette=Colors;
            remote.Text="Настроить неконтролируемый доступ AnyDesk / RuDesktop";remote.Checked=false;
            options.Controls.Add(remote,0,0);body.Controls.Add(options,0,2);
            options.Visible=!serviceInstaller;
            var actions = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Margin = new Padding(0, 0, 0, ModuleNavigation.ActionGap) };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.RowStyles.Add(new RowStyle(SizeType.Absolute, ModuleNavigation.FooterButtonHeight));
            actions.RowStyles.Add(new RowStyle(SizeType.Absolute, ModuleNavigation.ActionGap));
            actions.RowStyles.Add(new RowStyle(SizeType.Absolute, ModuleNavigation.FooterButtonHeight));
            install=Button("Установить",true);install.Click+=async delegate{await Install();};remove=Button("Удалить",false);remove.Destructive=false;remove.Click+=async delegate{await RemoveSelected();};
            refresh=Button(serviceInstaller ? "Проверить в сети" : "Проверить версии в сети",false);refresh.Click+=async delegate{await RefreshPackages(true);};
            if(!serviceInstaller)
            {
                access = Button("Настроить удалённый доступ", false);
                access.Click += async delegate { await ConfigureSelected(); };
                associations=Button("Приложения по умолчанию",false);
                associations.Click+=delegate{OpenDefaultApps();};
            }
            cancel=Button("Отменить",false);cancel.Margin=Padding.Empty;cancel.Enabled=false;cancel.Click+=delegate{if(busy&&(downloadCancellation!=null||BrandMessageBox.Show(this,LibraryManagerForm.CancelWarning,"Отмена",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes))RequestCancel(false);};
            var selectedActions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var generalActions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            ModuleNavigation.StandardFooter(selectedActions, serviceInstaller ? new Button[] { install, remove } : new Button[] { install, remove, access });
            ModuleNavigation.StandardFooter(generalActions, serviceInstaller ? new Button[] { refresh, cancel } : new Button[] { refresh, associations, cancel });
            actions.Controls.Add(selectedActions, 0, 0);
            actions.Controls.Add(generalActions, 0, 2);
            LayoutEventHandler fitActions = delegate
            {
                if (!actions.IsHandleCreated) return;
                int selected = ModuleNavigation.PreferredFooterHeight(selectedActions);
                int general = ModuleNavigation.PreferredFooterHeight(generalActions);
                if (actions.RowStyles[0].Height != selected) actions.RowStyles[0].Height = selected;
                if (actions.RowStyles[2].Height != general) actions.RowStyles[2].Height = general;
                int height = selected + general + (int)Math.Ceiling(actions.RowStyles[1].Height) + actions.Margin.Vertical;
                if (body.RowStyles[3].Height != height) body.RowStyles[3].Height = height;
            };
            actions.Layout += fitActions;
            selectedActions.Layout += fitActions;
            generalActions.Layout += fitActions;
            if (!serviceInstaller)
            {
                // Center the option between the table and the painted button, including footer rounding.
                EventHandler alignOptions = delegate
                {
                    if (!options.IsHandleCreated || !install.IsHandleCreated) return;
                    int halfPadding = options.Padding.Vertical / 2;
                    int extra = install.PointToScreen(Point.Empty).Y - options.PointToScreen(new Point(0, options.Height)).Y;
                    int offset = Math.Max(0, Math.Min(halfPadding, (extra + 1) / 2));
                    var padding = new Padding(0, halfPadding + offset, 0, halfPadding - offset);
                    if (options.Padding != padding) options.Padding = padding;
                };
                install.LocationChanged += alignOptions;
                selectedActions.Layout += delegate { alignOptions(null, EventArgs.Empty); };
                Shown += alignOptions;
            }
            body.Controls.Add(actions,0,3);
            var footer=new BufferedLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty,Padding=new Padding(0,10,0,0)};footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,140));footer.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            activity=Label("Установка начнётся только по кнопке",true);activity.Font=new Font("Segoe UI",9);footer.Controls.Add(activity,0,0);

            back=Button("В меню",false);ModuleNavigation.Configure(back);
            back.Click+=delegate
            {
                if(serviceInstaller&&!busy)Close();
                if(ModuleNavigation.ReturnToHub())return;
                if(!IsDisposed){MenuRequested=true;Close();}
            };
            footer.Controls.Add(back,1,0);
            var liveJournal = new ModuleJournalPopup(this,journal,()=>Colors);
            var showJournal = Button("Журнал", false); showJournal.Click += delegate { liveJournal.Show(); };
            var close = Button("Закрыть", false); close.Click += delegate { Close(); };
            ModuleNavigation.StandardFooter(footer,showJournal,back,close);
            var outer=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty};
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            outer.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            transfer.InlineDetails = true;
            transfer.PauseUpperButton = cancel;
            transfer.AlignToScrollingActions = true;
            cancel.SizeChanged += delegate { if (transfer.IsHandleCreated) transfer.PerformLayout(); };
            cancel.LocationChanged += delegate { if (transfer.IsHandleCreated) transfer.PerformLayout(); };
            transfer.Margin = new Padding(0, 0, 0, 8);
            outer.RowStyles.Add(new RowStyle(SizeType.Absolute,60));
            outer.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
            TableWorkspace.FitWholeRows(grid, gridScroll);
            var workspace = TableWorkspace.Scroll(body, grid);
            workspace.Scroll += delegate { transfer.RefreshPauseLayout(); };
            outer.Controls.Add(workspace,0,0); outer.Controls.Add(transfer,0,1); outer.Controls.Add(footer,0,2);
            Root.Controls.Add(outer,0,1);
            try
            {
                if(!preview)
                {
                    source=SoftwareCatalog.FindFolder();
                    if(serviceInstaller && source!=null)source=Path.Combine(source,"_Soft");
                }
            }
            catch(Exception ex){transfer.Stage("Не выполнено: "+ex.Message,failed:true);Log(ex.Message);}
            SetTheme(Colors.Dark,false);
            UpdateRows();
            Shown+=async delegate {grid.PerformLayout();FitRows();if(preview)FillPreview();else await RefreshPackages();if(!IsDisposed){grid.PerformLayout();body.PerformLayout();}};
            FormClosing+=delegate(object sender,FormClosingEventArgs e)
            {
                if(!busy)return;
                if(downloadCancellation!=null){RequestCancel(false);return;}
                if(checking){cancelled=true;if(session!=null)session.Cancel();return;}
                e.Cancel=true;
                if(cancelled){closeAfter=true;return;}
                if(ModuleNavigation.ExitConfirmed || BrandMessageBox.Show(this,LibraryManagerForm.CancelWarning+"\r\n\r\nЗакрыть окно после отмены?","Завершение работы",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)RequestCancel(true);else MenuRequested=false;
            };
        }
        string IModuleOperation.ActiveOperation { get { return busy && !checking ? "Установка программ: операция с программами" : null; } }

        private void ConfigureGrid()
        {
            grid.Dock=DockStyle.Fill;grid.Margin=Padding.Empty;grid.BorderStyle=BorderStyle.None;
            grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=grid.AllowUserToResizeColumns=grid.AllowUserToOrderColumns=false;
            grid.ReadOnly=true;grid.TouchScrollingEnabled=true;grid.RowHeadersVisible=false;grid.MultiSelect=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.None;
            grid.EnableHeadersVisualStyles=false;grid.ColumnHeadersHeight=40;grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersDefaultCellStyle.Font=headerFont;grid.ColumnHeadersDefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
            grid.DefaultCellStyle.Font=new Font("Segoe UI",9.5F);grid.DefaultCellStyle.Padding=new Padding(4);grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;grid.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleLeft;
            grid.CellBorderStyle=DataGridViewCellBorderStyle.Single;grid.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single;grid.ScrollBars=ScrollBars.None;
            grid.Columns.Add(new DataGridViewCheckBoxColumn {Name="Selected",HeaderText="",Width=46,MinimumWidth=46,AutoSizeMode=DataGridViewAutoSizeColumnMode.None});
            string[] names={"Программа","В системе","Доступно / Источник"};int[] weights={24,20,56};
            for(int i=0;i<names.Length;i++){int column=grid.Columns.Add("c"+i,names[i]);grid.Columns[column].FillWeight=weights[i];grid.Columns[column].MinimumWidth=130;}
            foreach(DataGridViewColumn column in grid.Columns)column.SortMode=DataGridViewColumnSortMode.NotSortable;
            grid.EditMode=DataGridViewEditMode.EditProgrammatically;
            TableIcons.Attach(grid, 1, row => TableIcons.Software(row.Tag as string));
            grid.CellMouseDown+=delegate(object sender,DataGridViewCellMouseEventArgs e){if(e.Button==MouseButtons.Left&&e.RowIndex>=0&&e.ColumnIndex>=0)ToggleSelection(e.RowIndex);};
            grid.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Space&&!e.Alt&&!e.Control&&grid.CurrentRow!=null){ToggleSelection(grid.CurrentRow.Index);e.Handled=e.SuppressKeyPress=true;}};
            grid.CellMouseEnter+=delegate(object sender,DataGridViewCellEventArgs e){grid.Cursor=e.RowIndex>=0?Cursors.Hand:Cursors.Default;};
            grid.CellPainting+=delegate(object sender,DataGridViewCellPaintingEventArgs e)
            {
                if(e.RowIndex<0||e.ColumnIndex!=0)return;
                e.Paint(e.CellBounds,DataGridViewPaintParts.Background|DataGridViewPaintParts.SelectionBackground);
                string id = Convert.ToString(grid.Rows[e.RowIndex].Tag);
                if (selectable.Contains(id))
                    ChoiceMark.DrawCell(e.Graphics, e.CellBounds, Colors, Convert.ToBoolean(e.Value));
                else if (checking || !checks.ContainsKey(id))
                    ChoiceMark.DrawCell(e.Graphics, e.CellBounds, Colors, false, false);
                else
                    ChoiceMark.DrawUnavailable(e.Graphics, e.CellBounds, Colors);
                e.Paint(e.CellBounds,DataGridViewPaintParts.Border);e.Handled=true;
            };
        }
        private void QueueFitRows()
        {
            if(fittingRows||fitRowsPending||!IsHandleCreated||IsDisposed)return;fitRowsPending=true;
            BeginInvoke((MethodInvoker)delegate{fitRowsPending=false;if(!IsDisposed)FitRows();});
        }
        private void FitRows()
        {
            if(fittingRows||grid.RowCount==0)return;fittingRows=true;
            try
            {
                // Measure the current width. Reflow once if the scrollbar lane changes.
                bool wasVisible=gridScroll.Visible;
                GridViewportLayout.UniformRows(grid);
                int total=grid.ColumnHeadersHeight;
                foreach(DataGridViewRow row in grid.Rows)total+=row.Height;
                gridScroll.Visible=total>grid.Parent.ClientSize.Height;
                if(wasVisible!=gridScroll.Visible)grid.Parent.PerformLayout();
            }
            finally{fittingRows=false;}
        }
        private void ToggleSelection(int index)
        {
            if(busy||index<0||index>=grid.Rows.Count)return;string id=Convert.ToString(grid.Rows[index].Tag);if(!selectable.Contains(id))return;
            if(!selection.Add(id))selection.Remove(id);grid.Rows[index].Cells[0].Value=selection.Contains(id);grid.InvalidateCell(0,index);UpdateActions();
        }
        protected override void OnThemeChanged()
        {
            transfer.Palette=Colors;transfer.Invalidate();remote.Palette=Colors;journal.BackColor=Colors.Surface;journal.ForeColor=Colors.Text;
            gridScroll.Palette=Colors;gridScroll.BackColor=Colors.Canvas;grid.BackgroundColor=Colors.Canvas;grid.GridColor=Colors.Border;
            grid.DefaultCellStyle.BackColor=Colors.Surface;grid.DefaultCellStyle.ForeColor=Colors.Text;grid.DefaultCellStyle.SelectionBackColor=Colors.RowSelection;grid.DefaultCellStyle.SelectionForeColor=Colors.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Colors.SurfaceAlt;grid.ColumnHeadersDefaultCellStyle.ForeColor=Colors.Text;grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=Colors.SurfaceAlt;grid.ColumnHeadersDefaultCellStyle.SelectionForeColor=Colors.Text;
            foreach(DataGridViewRow row in grid.Rows) StyleProgramStatus(row);
            grid.Invalidate();
        }
        private void Log(string text){if(IsDisposed)return;ApplicationJournal.Event(Text,"software.log",text);journal.AppendText(DateTime.Now.ToString("HH:mm:ss")+"  "+OperationMessage.FinishSentence(text)+Environment.NewLine);}
        private void Progress(string text){if(IsDisposed||cancelled)return;if(busy&&!checking&&!transfer.Snapshot.Complete&&!transfer.Snapshot.Failed)transfer.Stage(text);if(IsDisposed||!IsHandleCreated)return;try{BeginInvoke((MethodInvoker)delegate{if(!IsDisposed&&busy&&!transfer.Snapshot.Complete&&!transfer.Snapshot.Failed)activity.Text=text;});}catch(InvalidOperationException){}}
        private void LogProgress(string text){Progress(text);if(IsDisposed||!IsHandleCreated)return;try{BeginInvoke((MethodInvoker)delegate{Log(text);});}catch(InvalidOperationException){}}
        private bool ChooseSource()
        {
            using(var dialog=new FolderBrowserDialog{Description="Выбери папку комплекта Менеджер автоматизации Барс или папку _soft",SelectedPath=BundleFolders.PickerStart(source),ShowNewFolderButton=false})
            {

                if(ScopedDialogs.Show(this, dialog)!=DialogResult.OK)return false;
                string selected=dialog.SelectedPath;
                if(serviceInstaller)
                {
                    string underSoft=Path.Combine(selected,"_soft","_Soft"), directChild=Path.Combine(selected,"_Soft");
                    source=Directory.Exists(underSoft) ? underSoft : Directory.Exists(directChild) ? directChild : selected;
                }
                else source=SoftwarePackageStorage.Folder(selected);
                sourceLabel.Text=source;return true;
            }
        }
        private void RequestCancel(bool close)
        {
            closeAfter|=close;
            cancelled=true;
            cancel.Enabled=false;
            if(downloadCancellation!=null)downloadCancellation.Cancel();
            if(session!=null)session.Cancel();
            activity.Text="Отменяем операцию…";
        }
        private void Lock(bool value)
        {
            if(value && !checking)transfer.BeginOperation("Подготавливаем работу с выбранными программами…");
            busy=value;
            SetBusyButtons(value && (!checking || checkWaitingVisible));
            if(!value&&!IsDisposed){if(transfer.Snapshot.Active)transfer.FinishOperation(cancelled?"Операция отменена":"Операция остановлена. Результат — в журнале.",cancelled:cancelled);if(transfer.Snapshot.Complete||transfer.Snapshot.Failed)activity.Text=transfer.Snapshot.Stage;UpdateRows();if(closeAfter)BeginInvoke((MethodInvoker)delegate{Close();});}
        }
        private void SetBusyButtons(bool blocked)
        {
            folderButton.Enabled = refresh.Enabled = !blocked;
            cancel.Enabled = blocked && !cancelled;
            if (associations != null) associations.Enabled = !blocked;
            back.Enabled = !blocked || checking || ManagerApplicationContext.ActiveContext != null;
            UpdateActions();
        }

        private List<SoftwarePackage> ReadLocalPackages(bool resolveUnknownVersion)
        {
            LibraryCancellation.Current = () => cancelled;
            try
            {
                if(serviceInstaller)return SoftwareCatalog.Local(source, LogProgress, PackageSourceLabels.LocalBundle, false, true);
                var local = SoftwareCatalog.Local(source, Progress, PackageSourceLabels.LocalBundle, resolveUnknownVersion);
                if (Directory.Exists(SoftwareSources.CacheFolder))
                    foreach (string folder in Directory.GetDirectories(SoftwareSources.CacheFolder))
                        local.AddRange(SoftwareCatalog.Local(folder, Progress, "Кэш менеджера", resolveUnknownVersion));
                return local;
            }
            finally { LibraryCancellation.Current = null; }
        }

        private string checkedSource;

        private async Task<SoftwareCheck[]> ReadInstalledPackages(bool allowAny, bool resolveUnknownVersion)
        {
            var installed = await Task.Run(() => PerformanceTrace.Measure("software.installed.worker",
                () => SoftwareDetection.CheckAll(apps.Select(app => app.Id).ToArray(), allowAny, () => cancelled)));
            if (resolveUnknownVersion && !cancelled && !IsDisposed)
                foreach (var check in installed) transfer.CompleteStep();
            return installed;
        }

        private async Task RefreshPackages(bool resolveUnknownVersion=false)
        {
            if(serviceInstaller && apps.Length==0)
            {
                sourceLabel.Text=source??"Папка не выбрана";
                activity.Text="Список программ пока пуст.";
                if(resolveUnknownVersion)Log(activity.Text);
                return;
            }
            if(busy||preview)return;
            bool allowAny=true,scanSucceeded=false,cloudFailed=false,committed=false;
            string[] unavailable = new string[0];
            checking=true;cancelled=false;Lock(true);
            transfer.BeginOperation(resolveUnknownVersion ? "Проверяем программы и версии…" : "Проверяем список программ…",
                resolveUnknownVersion, resolveUnknownVersion ? (serviceInstaller ? apps.Length+2 : apps.Length*2+1) : 1);
            var waiting = new DelayedOperationFeedback(() =>
            {
                if (IsDisposed || cancelled) return;
                checkWaitingVisible = true;
                SetBusyButtons(true);
            });
            sourceLabel.Text=source??"Папка не выбрана";
            try
            {
                var localRead = Task.Run(() => PerformanceTrace.Measure("software.local-packages.worker", () => ReadLocalPackages(resolveUnknownVersion)));
                var installedRead = ReadInstalledPackages(allowAny, resolveUnknownVersion);
                await Task.WhenAll(installedRead, localRead);
                if (cancelled || IsDisposed) return;
                var installed = installedRead.Result.ToDictionary(item => item.Id);
                var local = localRead.Result;
                if (installed.Values.Any(c => c.Id != Win10Tweaker.Id && c.State == LibraryState.Unknown && c.Detail.Contains("доступ")))
                {
                    Progress("Уточняем регистрацию с правами администратора");
                    using (var elevated = await Task.Run(() => LibrarySession.Start(() => cancelled)))
                    {
                        session = elevated;
                        try
                        {
                            var snapshot = await Task.Run(() => elevated.ExecuteSystem("software-query",
                                serviceInstaller ? "service-local" : allowAny ? "allow-anydesk32" : "x64-only", "", Progress));
                            if (snapshot.ExitCode != 0) throw new InvalidOperationException(snapshot.Message);
                            if (cancelled || IsDisposed) return;
                            foreach (var item in SoftwareDetection.ParseQuery(snapshot.Message, serviceInstaller))
                                if (item.Id != Win10Tweaker.Id) installed[item.Id] = item;
                        }
                        finally { session = null; }
                    }
                }
                if (resolveUnknownVersion) transfer.CompleteStep();
                if (cancelled || IsDisposed) return;
                var updates=resolveUnknownVersion && !serviceInstaller ? await Task.WhenAll(apps.Select(app=>Task.Run(()=>
                {
                    LibraryCancellation.Current=()=>cancelled;
                    try { return PerformanceTrace.Measure("software.online."+app.Id,()=>latestSource(app.Id)); }
                    catch(OperationCanceledException) { if(cancelled) throw; return null; }
                    catch(Exception ex)
                    {
                        LogProgress(app.Name+": официальный источник недоступен. "+ex.Message);
                        return null;
                    }
                    finally
                    {
                        LibraryCancellation.Current=null;
                        if(!cancelled) transfer.CompleteStep();
                    }
                }))) : new SoftwarePackage[0];
                if(resolveUnknownVersion && !serviceInstaller && !cancelled)
                    unavailable = apps.Where((app,index)=>updates[index]==null).Select(app=>app.Name).ToArray();
                if(resolveUnknownVersion&&serviceInstaller)
                {
                    try
                    {
                        Progress("Проверяем установщики на Яндекс Диске…");
                        updates=await Task.Run(()=>ServiceSoftwareSource.Scan(LogProgress,()=>cancelled));
                        transfer.CompleteStep();
                        Log("Яндекс Диск: проверенных установщиков — "+updates.Length+" из "+apps.Length+".");
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception error)
                    {
                        if(cancelled)throw new OperationCanceledException();
                        cloudFailed=true;
                        Log("Яндекс Диск: "+error.Message);
                    }
                }
                if(cancelled||IsDisposed)return;
                offline.Clear(); networkPackages.Clear(); packages.Clear(); checks.Clear();
                foreach (var item in installed) checks[item.Key] = item.Value;
                foreach (var app in apps)
                {
                    var candidate = SoftwareSources.Best(local, app.Id);
                    if (candidate == null) continue;
                    offline[app.Id] = candidate;
                    packages[app.Id] = candidate;
                }
                checkedSource = source;
                committed = true;
                foreach(var candidate in updates.Where(p=>p!=null))
                {
                    networkPackages[candidate.Id] = candidate;
                    SoftwarePackage old;
                    if(packages.TryGetValue(candidate.Id,out old) && serviceInstaller &&
                        String.Equals(old.Sha256,candidate.Sha256,StringComparison.OrdinalIgnoreCase))
                    {
                        old.YandexFile=candidate.YandexFile;
                    }
                    else if(old==null||serviceInstaller&&candidate.Version=="0.0"||
                        SoftwareCatalog.Compare(candidate.Version,old.Version)>=0)
                        packages[candidate.Id]=candidate;
                }
                if(cancelled)throw new OperationCanceledException();
                selection.Clear();foreach(var app in apps){if(packages.ContainsKey(app.Id)&&(checks[app.Id].State==LibraryState.Missing || checks[app.Id].State==LibraryState.Installed && packages[app.Id].Version!="0.0" && SoftwareCatalog.Compare(packages[app.Id].Version,checks[app.Id].Version)>0))selection.Add(app.Id);}
                scanSucceeded=!cloudFailed;
                Log(cloudFailed?"Локальные пакеты проверены. Сетевая проверка не завершена.":unavailable.Length>0?
                    "Проверка завершена. Не удалось узнать версию в сети для "+String.Join(", ",unavailable)+".":"Проверка завершена.");
                activity.Text="Выбери программы и проверь источник установщиков.";
            }
            catch(OperationCanceledException){if(!IsDisposed)Log("Проверка отменена");}catch(Exception ex){if(!IsDisposed)Log("Проверка не завершена: "+ex.Message);}
            finally{
                if (!committed && !String.Equals(checkedSource, source, StringComparison.OrdinalIgnoreCase))
                {
                    offline.Clear(); networkPackages.Clear(); packages.Clear(); checks.Clear(); selection.Clear();
                }
                string result = cancelled ? "Проверка отменена" :
                    cloudFailed ? "Локальная проверка завершена. Яндекс Диск недоступен." :
                    !scanSucceeded ? "Проверка не завершена — прочитай журнал" :
                    unavailable.Length == 1 ? "Не удалось узнать версию "+unavailable[0]+" в сети." :
                    unavailable.Length > 1 ? "Не получены версии в сети для "+unavailable.Length+" программ. Подробности в журнале." :
                    "Проверка списка завершена. Выбери действие.";
                transfer.FinishOperation(result,success:!cancelled&&scanSucceeded&&(!resolveUnknownVersion||transfer.WorkFinished),
                    failed:!scanSucceeded&&!cancelled,cancelled:cancelled);
                waiting.Dispose();checkWaitingVisible=false;checking=false;if(!IsDisposed)Lock(false);}
        }
        private void UpdateRows()
        {
            using (grid.BatchUpdate())
            {
                if(grid.Rows.Count==0)foreach(var app in apps){int index=grid.Rows.Add(false,app.Name,"Не проверено","");grid.Rows[index].Tag=app.Id;grid.Rows[index].MinimumHeight=44;}
                selectable.Clear();
                foreach(DataGridViewRow row in grid.Rows)
                {
                    string id=Convert.ToString(row.Tag);SoftwareCheck check;SoftwarePackage package;checks.TryGetValue(id,out check);packages.TryGetValue(id,out package);
                    SoftwarePackage local, network;
                    offline.TryGetValue(id, out local);
                    networkPackages.TryGetValue(id, out network);
                    row.Cells[3].Value = package == null ? "Пакет не найден\r\nВыбери _soft или проверь доступ к сайту" :
                        FormatAvailability(package, local, network);
                    row.Cells[3].ToolTipText = (string)row.Cells[3].Value;
                    bool allowed=check!=null&&check.State==LibraryState.Installed||package!=null&&check!=null&&check.State==LibraryState.Missing&&(package.Architecture=="x64"||id=="anydesk"||id==Win10Tweaker.Id);
                    if(allowed)selectable.Add(id);else selection.Remove(id);row.Cells[0].Value=selection.Contains(id);
                    row.Cells[0].ToolTipText=allowed?"Щёлкни, чтобы выбрать или снять отметку":"Сначала проверь установленную программу и пакет";
                    StyleProgramStatus(row);
                }
                grid.InvalidateColumn(0);
            }
            FitRows();UpdateActions();
        }

        private void StyleProgramStatus(DataGridViewRow row)
        {
            string id = Convert.ToString(row.Tag);
            SoftwareCheck check;
            bool known = checks.TryGetValue(id, out check);
            SoftwarePackage package;
            bool newer = packages.TryGetValue(id, out package) && InstalledAheadOfPackage(check, package);
            string detail = known ? check.Detail ?? "" : "";
            row.Cells[2].Value = !known ? "Не проверено" : check.State == LibraryState.Installed
                ? (newer ? "В системе версия новее" : "Установлена") + ", " +
                    (detail.Contains("x86") ? "x86" : detail.Contains("x64") ? "x64" : "разрядность уточняется") +
                    "\r\nВерсия " + (String.IsNullOrEmpty(check.VersionLabel) ? check.Version : check.VersionLabel)
                : check.State == LibraryState.Missing ? "Не установлена" : "Требуется проверка";
            TableRowStatus.Apply(row, 2, Colors, newer ? RowStatusTone.Newer :
                known && check.State == LibraryState.Installed ? RowStatusTone.Ready :
                known && !checking && !selectable.Contains(id) ? RowStatusTone.Unavailable : RowStatusTone.Neutral);
        }

        internal static bool InstalledAheadOfPackage(SoftwareCheck check, SoftwarePackage package)
        {
            Version installed, available;
            return package != null && check != null && check.State == LibraryState.Installed && !check.UpdateAvailable &&
                Version.TryParse(check.Version, out installed) && Version.TryParse(package.Version, out available) &&
                installed > new Version(0, 0) && available > new Version(0, 0) &&
                SoftwareCatalog.Compare(check.Version, package.Version) > 0;
        }

        internal static string FormatAvailability(SoftwarePackage selected, SoftwarePackage local, SoftwarePackage network)
        {
            if (local == null)
                return WithSource(selected, selected.Source);

            string localSource = local.Source == "Кэш менеджера" ? local.Source : PackageSourceLabels.LocalBundle;
            if (network == null)
                return WithSource(local, localSource);

            bool sameDigest = !String.IsNullOrEmpty(local.Sha256) &&
                String.Equals(local.Sha256, network.Sha256, StringComparison.OrdinalIgnoreCase);
            bool sameVersion = local.Architecture == network.Architecture &&
                local.Version != "0.0" && network.Version != "0.0" &&
                SoftwareCatalog.Compare(local.Version, network.Version) == 0;
            if (sameDigest || sameVersion)
                return WithSource(selected, PackageSourceLabels.Combine(localSource, network.Source));

            string offlineDescription = WithSource(local, localSource);
            string networkDescription = WithSource(network, network.Source);
            return ReferenceEquals(selected, network)
                ? networkDescription + "\r\n" + offlineDescription
                : offlineDescription + "\r\n" + networkDescription;
        }

        private static string WithSource(SoftwarePackage package, string source)
        {
            string version = package.Version;
            if (version == "0.0")
                version = package.InstallerVersion == null ? "Версия после получения" :
                    "Установщик " + package.InstallerVersion + " (версия программы после установки)";
            return PackageSourceLabels.Combine(version + ", разрядность " + package.Architecture, source);
        }

        private string[] ChosenInstalled(bool remoteOnly=false)
        {return apps.Where(a=>selection.Contains(a.Id)&&(!remoteOnly||a.Remote)&&checks.ContainsKey(a.Id)&&checks[a.Id].State==LibraryState.Installed).Select(a=>a.Id).ToArray();}
        private string[] ChosenInstallable()
        {return apps.Where(a=>selection.Contains(a.Id)&&checks.ContainsKey(a.Id)&&packages.ContainsKey(a.Id)&&SoftwareMaintenance.CanInstall(checks[a.Id],packages[a.Id])).Select(a=>a.Id).ToArray();}
        private void UpdateActions()
        {
            if(install==null)return;
            bool remoteSelected=apps.Any(app=>app.Remote&&selection.Contains(app.Id));
            remote.Enabled=!serviceInstaller&&!busy&&remoteSelected;
            if(!remoteSelected)remote.Checked=false;
            bool available = !busy || checking && !checkWaitingVisible;
            install.Enabled=available&&ChosenInstallable().Length>0;remove.Enabled=available&&ChosenInstalled().Length>0;
            if (access != null) access.Enabled = available && ChosenInstalled(true).Length > 0;
        }
        private SoftwareRemoteDialog CreateRemoteDialog(string id)
        {
            bool installed = id == "anydesk" && ChosenInstalled(true).Contains(id);
            return new SoftwareRemoteDialog(Colors, Icon, id, installed);
        }

        private async Task ConfigureSelected()
        {
            if(serviceInstaller)return;
            if(busy||preview)return;string[] ids=ChosenInstalled(true);if(ids.Length==0)return;var secrets=new Dictionary<string,string>();
            foreach (string id in ids)
            using (var dialog = CreateRemoteDialog(id))
            {
                var response = await ModuleNavigation.ShowOwnedAsync(this, dialog);
                if (response == DialogResult.Retry)
                {
                    await ResetAnyDeskProfile();
                    return;
                }
                if (response != DialogResult.OK) return;
                secrets[id] = dialog.Password;
            }
            cancelled=false;Lock(true);int completed=0;transfer.SetWork(ids.Length);
            try
            {
                using (await WindowsOperationQueue.EnterAsync(() => Progress(WindowsOperationQueue.WaitingFor(WindowsOperationQueue.Resource.RemoteAccess)),
                    () => cancelled, WindowsOperationQueue.Resource.RemoteAccess, "настройка удалённого доступа"))
                using(var active=await Task.Run(()=>LibrarySession.Start(()=>cancelled)))
                {
                    session=active;foreach(string id in ids){if(cancelled)throw new OperationCanceledException();var request=new SoftwareInstallRequest {Id=id,Version=checks[id].Version,Sha256="",AllowAnyDesk32=true,ConfigureRemote=true,Password=secrets[id]};var result=await Task.Run(()=>active.ExecuteSystem("software-access",request.Serialize(),"",Progress));Log(SoftwareCatalog.Find(id).Name+": "+result.Message);if(result.ExitCode!=0){transfer.FinishOperation(result.Message,failed:true);break;}completed++;transfer.CompleteStep();}
                }
            }catch(OperationCanceledException){transfer.FinishOperation("Настройка отменена",cancelled:true);Log("Настройка отменена");}catch(Exception ex){transfer.FinishOperation("Настройка прервана: "+ex.Message,failed:true);Log("Настройка прервана: "+ex.Message);}finally{if(!cancelled&&!transfer.Snapshot.Failed&&completed==ids.Length)transfer.FinishOperation("Настройка доступа завершена.",success:true);session=null;secrets.Clear();Lock(false);}
        }
        private async Task ResetAnyDeskProfile()
        {
            if (busy || preview || serviceInstaller || !ChosenInstalled(true).Contains("anydesk")) return;
            if (BrandMessageBox.Show(this, AnyDeskProfileReset.Warning, AnyDeskProfileReset.Caption,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            cancelled = false;
            Lock(true);
            try
            {
                using (await WindowsOperationQueue.EnterAsync(
                    () => Progress(WindowsOperationQueue.WaitingFor(WindowsOperationQueue.Resource.RemoteAccess)),
                    () => cancelled, WindowsOperationQueue.Resource.RemoteAccess, "сброс профиля AnyDesk"))
                using (var active = await Task.Run(() => LibrarySession.Start(() => cancelled)))
                {
                    session = active;
                    string sid = AnyDeskProfileReset.CurrentUserSid();
                    var result = await Task.Run(() => active.ExecuteSystem("anydesk-reset-profile", sid, "", LogProgress));
                    Log("AnyDesk: " + result.Message);
                    transfer.FinishOperation(result.Message, success: result.ExitCode == 0,
                        failed: result.ExitCode != 0 && result.ExitCode != 1602, cancelled: result.ExitCode == 1602);
                }
            }
            catch (OperationCanceledException) { transfer.FinishOperation("Сброс профиля AnyDesk отменён.", cancelled: true); }
            catch (Exception ex)
            {
                Log("AnyDesk: " + ex.Message);
                transfer.FinishOperation("Сброс профиля не завершён: " + ex.Message, failed: true);
            }
            finally { session = null; Lock(false); }
        }

        private async Task RemoveSelected()
        {
            if(busy||preview)return;string[] ids=ChosenInstalled();if(ids.Length==0)return;
            string note=serviceInstaller ? "Для установленных программ используется зарегистрированный деинсталлятор. Переносимый Win 10 Tweaker удаляется из своей папки установки." :
                "Настройки текущего пользователя и общие настройки могут быть очищены. Параметры удалённого доступа и ID могут сброситься. Текущий удалённый сеанс может прерваться.";
            if(BrandMessageBox.Show(this,"Удалить выбранные программы?\r\n"+String.Join("\r\n",ids.Select(id=>SoftwareCatalog.Find(id).Name))+"\r\n\r\n"+note,"Удаление программ",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            cancelled=false;Lock(true);transfer.Report(new TransferProgress{Stage="Подготавливаем удаление выбранных программ…"});bool reboot=false;int completed=0;transfer.SetWork(ids.Length);
            LibrarySession active=null;
            try
            {
                using (await WindowsOperationQueue.EnterAsync(() => Progress(WindowsOperationQueue.WaitingMessage), () => cancelled))
                {
                    foreach(string id in ids)
                    {
                        if(cancelled)throw new OperationCanceledException();
                        string executable=checks[id].Executable;
                        var machine=id==Win10Tweaker.Id ? null : await Task.Run(()=>SoftwareDetection.Check(id,true,machineOnly:true));
                        bool useMachine=machine!=null&&machine.State==LibraryState.Installed&&
                            String.Equals(machine.Executable,executable,StringComparison.OrdinalIgnoreCase);
                        if(useMachine&&active==null)session=active=await Task.Run(()=>LibrarySession.Start(()=>cancelled));
                        SoftwareMaintenance.PreserveUserDocuments(id,Log);
                        var result=await Task.Run(()=>useMachine ? active.ExecuteSystem("software-remove",id,executable,Progress) :
                            RemoveForCurrentUser(id,executable));
                        Log(SoftwareCatalog.Find(id).Name+": "+result.Message);
                        if(result.Reboot){transfer.FinishOperation("Для продолжения нужна перезагрузка.");reboot=true;break;}if(result.ExitCode!=0||result.State!=LibraryState.Missing){transfer.FinishOperation(result.Message,failed:true);break;}
                        var remaining=await Task.Run(()=>SoftwareDetection.Check(id,true));
                        try
                        {
                            if(serviceInstaller)
                                ToolsDeployment.RemoveShortcuts(new[]{executable},Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                            else if(remaining.State!=LibraryState.Installed)SoftwareMaintenance.CleanupUser(id,Log);
                        }
                        finally{checks[id]=remaining;selection.Remove(id);UpdateRows();}
                        completed++;transfer.CompleteStep();
                    }
                }
            }catch(OperationCanceledException){transfer.FinishOperation("Удаление отменено. Проверь состояние программ.",cancelled:true);Log("Удаление отменено. Проверь состояние программ.");}catch(Exception ex){transfer.FinishOperation("Удаление не завершено: "+ex.Message,failed:true);Log("Удаление или очистка настроек не завершены: "+ex.Message);}finally{if(active!=null)active.Dispose();if(!cancelled&&completed==ids.Length)transfer.FinishOperation("Удаление подтверждено.",success:true);session=null;Lock(false);}
            if(reboot&&!closeAfter)await RestartOffer.Show(this);
        }

        private LibraryInstallResult RemoveForCurrentUser(string id,string executable)
        {
            LibraryCancellation.Current=()=>cancelled;
            try { return id==Win10Tweaker.Id ? Win10Tweaker.Remove(executable) :
                SoftwareMaintenance.Remove(id,Progress,executable,currentUser:true); }
            finally { LibraryCancellation.Current=null; }
        }
        internal string InstallConfirmation(string[] ids)
        {
            string text="Установить или обновить выбранные программы?";
            var remoteUpdates=ids.Where(id=>SoftwareCatalog.Find(id).Remote&&checks.ContainsKey(id)&&checks[id].State==LibraryState.Installed).Select(id=>SoftwareCatalog.Find(id).Name).ToArray();
            if(remoteUpdates.Length>0)text+="\r\n\r\nОбновление "+String.Join(" / ",remoteUpdates)+" может прервать текущий удалённый сеанс.";
            if(!serviceInstaller&&remote.Checked&&ids.Any(id=>SoftwareCatalog.Find(id).Remote))text+="\r\n\r\nДля выбранных AnyDesk и RuDesktop будет настроен постоянный пароль.";
            if(serviceInstaller && ids.Any(id=>id!="telegram"))
                text+="\r\n\r\nНекоторые выбранные пакеты могут быть без подписи издателя. Подтверди, что доверяешь им.";
            return text;
        }
        private async Task Install()
        {
            if(busy||preview)return;var ids=ChosenInstallable();if(ids.Length==0){activity.Text="Отметь программы для установки.";return;}
            if(String.IsNullOrWhiteSpace(source)&&ids.Any(id=>!Path.IsPathRooted(packages[id].File)||!File.Exists(packages[id].File))&&!ChooseSource())return;
            var secrets=new Dictionary<string,string>();
            if(!serviceInstaller && remote.Checked)
                foreach(string id in ids.Where(id=>SoftwareCatalog.Find(id).Remote))
                using(var dialog=CreateRemoteDialog(id))
                {
                    var response=await ModuleNavigation.ShowOwnedAsync(this,dialog);
                    if(response==DialogResult.Retry && id=="anydesk")
                    {
                        await ResetAnyDeskProfile();
                        return;
                    }
                    if(response!=DialogResult.OK)return;
                    secrets[id]=dialog.Password;
                }
            if(BrandMessageBox.Show(this,InstallConfirmation(ids),Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            cancelled=false;Lock(true);bool reboot=false;
            transfer.SetWork(ids.Length*2);var ready=new List<SoftwarePackage>();string preparationError=null;
            var installationFailures=new List<string>();
            try
            {
                foreach(string id in ids)
                {
                    if(cancelled)break;var package=packages[id];
                    var current=await Task.Run(()=>SoftwareDetection.Check(id,true));checks[id]=current;
                    if(!SoftwareMaintenance.CanInstall(current,package)){if(current.State!=LibraryState.Installed)throw new IOException(SoftwareCatalog.Find(id).Name+": состояние требует проверки");Log(SoftwareCatalog.Find(id).Name+": установка не требуется или состояние требует проверки");UpdateRows();transfer.CompleteStep();transfer.CompleteStep();continue;}
                    SoftwarePackage cached;
                    if((!Path.IsPathRooted(package.File)||!File.Exists(package.File))&&offline.TryGetValue(id,out cached)&&SoftwareCatalog.Compare(cached.Version,package.Version)==0&&(String.IsNullOrEmpty(package.Sha256)||String.Equals(cached.Sha256,package.Sha256,StringComparison.OrdinalIgnoreCase)))package=cached;
                    if(!Path.IsPathRooted(package.File)||!File.Exists(package.File))
                    {
                        try
                        {
                            Action<TransferProgress> report=p=>
                            {
                                if(IsDisposed||cancelled)return;
                                p.Stage=OperationMessage.FinishSentence(p.Stage)+" Файл "+(Array.IndexOf(ids,id)+1)+" из "+ids.Length+".";
                                transfer.Report(p);
                            };
                            package=await DownloadPackageAsync(package,report);
                            if(cancelled||IsDisposed)throw new OperationCanceledException();
                            packages[id]=package;offline[id]=package;
                        }
                        catch(OperationCanceledException){throw;}
                        catch(Exception ex)
                        {
                            if(cancelled||IsDisposed)throw new OperationCanceledException();
                            Log(SoftwareCatalog.Find(id).Name+": загрузка не удалась. "+ex.Message);
                            if(preparationError==null)preparationError=ex.Message;
                            transfer.CompleteStep();transfer.CompleteStep();continue;
                        }
                    }
                    SoftwareCatalog.Validate(package,true);
                    if(!SoftwareMaintenance.CanInstall(current,package))
                    {
                        Log(SoftwareCatalog.Find(id).Name+": получен установщик "+package.Version+", в системе "+current.Version+". Обновление не требуется.");
                        UpdateRows();transfer.CompleteStep();transfer.CompleteStep();continue;
                    }
                    ready.Add(package);transfer.CompleteStep();
                }
                if(cancelled)throw new OperationCanceledException();
                bool stopAnyDesk=false;
                var anyDeskUpdate=ready.FirstOrDefault(package=>package.Id=="anydesk" && checks[package.Id].State==LibraryState.Installed);
                if(anyDeskUpdate!=null)
                {
                    stopAnyDesk=BrandMessageBox.Show(this,
                        "Установщик обновит AnyDesk. Текущий удалённый сеанс может прерваться. Продолжить с локальной консоли?",
                        "Обновление AnyDesk",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
                    if(!stopAnyDesk)
                    {
                        ready.Remove(anyDeskUpdate);
                        preparationError="Обновление AnyDesk пропущено.";
                        Log(preparationError);
                        transfer.CompleteStep();
                    }
                }
                if(ready.Count==0)
                {
                    if(preparationError!=null)
                        transfer.FinishOperation(ids.Length==1?preparationError:"Не удалось подготовить установщики. Подробности в журнале.",failed:true);
                    return;
                }
                using (await WindowsOperationQueue.EnterAsync(() => Progress(WindowsOperationQueue.WaitingMessage), () => cancelled))
                using(var active=ready.All(package=>package.Id=="telegram"||package.Id==Win10Tweaker.Id) ? null :
                    await Task.Run(()=>LibrarySession.Start(()=>cancelled)))
                {
                    session=active;
                    foreach(var package in ready)
                    {
                        if(cancelled){break;}string id=package.Id;
                        var request=new SoftwareInstallRequest {Id=id,Version=package.Version,Sha256=package.Sha256,AllowAnyDesk32=true,
                            StopAnyDesk=id=="anydesk"&&stopAnyDesk,ConfigureRemote=secrets.ContainsKey(id),Password=secrets.ContainsKey(id)?secrets[id]:""};
                        string stage = id == Win10Tweaker.Id ? "Распаковываем " : "Устанавливаем ";
                        transfer.Report(new TransferProgress{Stage=stage+SoftwareCatalog.Find(id).Name+"…",File=Path.GetFileName(package.File)});
                        var result=await Task.Run(()=>id=="telegram"||id==Win10Tweaker.Id ? InstallForCurrentUser(request,package) :
                            active.ExecuteSystem("software-install",request.Serialize(),package.File,Progress));
                        transfer.CompleteStep();
                        Log(SoftwareCatalog.Find(id).Name+": "+result.Message);
                        if(!String.IsNullOrEmpty(result.LogPath))Log("Журнал установщика: "+result.LogPath);
                        checks[id]=await Task.Run(()=>SoftwareDetection.Check(id,true));UpdateRows();
                        if(result.Reboot){reboot=true;break;}
                        if(!LibraryPlan.Success(result.ExitCode)||result.State!=LibraryState.Installed)installationFailures.Add(SoftwareCatalog.Find(id).Name);
                        else if(serviceInstaller && (id=="bandicam" || id=="telegram" || id==Win10Tweaker.Id))
                        {
                            if(!await PublishServiceDesktopItems(checks[id],package)) installationFailures.Add(SoftwareCatalog.Find(id).Name);
                        }
                    }
                }
                if(!cancelled&&(preparationError!=null||installationFailures.Count!=0||reboot))
                    transfer.FinishOperation(reboot?"Нужна перезагрузка. Подробности в журнале.":
                        preparationError==null && installationFailures.Count==1 ? installationFailures[0]+". Ошибка установки. Подробности в журнале." :
                        "Часть программ пропущена или не установилась. Подробности в журнале.",failed:true, showProcessedTotal:true);
            }
            catch(OperationCanceledException)
            {
                if(!IsDisposed){transfer.Stage("Операция отменена.",cancelled:true);Log("Операция отменена. Проверь программы перед повтором.");}
            }
            catch(Exception ex)
            {
                if(!IsDisposed){transfer.Stage("Очередь остановлена: "+ex.Message,failed:true);Log("Очередь остановлена: "+ex.Message);}
            }
            finally
            {
                session=null;
                secrets.Clear();
                if(!IsDisposed)
                {
                    if(!cancelled&&transfer.WorkFinished&&!transfer.Snapshot.Failed)
                        transfer.FinishOperation("Установка выбранных программ завершена.",success:true);
                    var state=transfer.Snapshot;
                    if(state.Active&&!state.Complete&&!state.Failed)
                        transfer.FinishOperation(cancelled?"Операция отменена.":"Обработка выбранных программ завершена. Подробности в журнале.",cancelled:cancelled);
                    Lock(false);
                }
            }
            if(reboot&&!closeAfter&&!IsDisposed)await RestartOffer.Show(this);
        }
        internal async Task<SoftwarePackage> DownloadPackageAsync(SoftwarePackage package, Action<TransferProgress> report)
        {
            using(var download=new CancellationTokenSource())
            using(var pause=new DownloadPause(transfer,download.Token))
            {
                bool backWasEnabled=back.Enabled;
                downloadCancellation=download;
                back.Enabled=true;
                try
                {
                    return await Task.Run(()=>serviceInstaller
                        ? ServiceSoftwareSource.Download(package,source,LogProgress,()=>cancelled,report,download.Token)
                        : SoftwarePackageStorage.Download(package,source,LogProgress,()=>cancelled,report,download.Token));
                }
                finally
                {
                    downloadCancellation=null;
                    if(!IsDisposed)back.Enabled=backWasEnabled;
                }
            }
        }

        private LibraryInstallResult InstallForCurrentUser(SoftwareInstallRequest request, SoftwarePackage package)
        {
            LibraryCancellation.Current=()=>cancelled;
            try { return package.Id==Win10Tweaker.Id ? Win10Tweaker.Deploy(package, () => cancelled) :
                SoftwareInstaller.Install(request.Serialize(),package.File,Progress); }
            finally { LibraryCancellation.Current=null; }
        }

        private async Task<bool> PublishServiceDesktopItems(SoftwareCheck check, SoftwarePackage package)
        {
            string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string app=SoftwareCatalog.Find(package.Id).Name;
            bool complete=true;
            try
            {
                if(CreateServiceShortcut(check,desktop)) Log("Ярлык "+app+" создан на рабочем столе.");
            }
            catch(Exception error)
            {
                complete=false;
                Log(app+" установлен. Не удалось создать ярлык: "+error.GetBaseException().Message);
            }
            if(package.Id=="telegram")
            {
                try
                {
                    string name=await Task.Run(()=>ServiceSoftwareArchive.CopyDesktopFile(package,desktop));
                    Log("На рабочем столе сохранён файл «"+name+"».");
                }
                catch(Exception error)
                {
                    complete=false;
                    Log("Telegram установлен. Не удалось скопировать файл на рабочий стол: "+error.GetBaseException().Message);
                }
            }
            return complete;
        }

        internal static bool CreateServiceShortcut(SoftwareCheck check,string desktop)
        {
            if(check==null || (check.Id!="bandicam" && check.Id!="telegram" && check.Id!=Win10Tweaker.Id) || check.State!=LibraryState.Installed)return false;
            var app=SoftwareCatalog.Find(check.Id);
            if(!String.Equals(Path.GetFileName(check.Executable),app.Exe,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Проверка "+app.Name+" вернула неожиданный исполняемый файл.");
            ToolsDeployment.ProgramShortcutAt(app.Name,check.Executable,desktop);
            return true;
        }
        private void OpenDefaultApps()
        {
            if(busy||preview)return;
            try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps"){UseShellExecute=true});Log("Открыты настройки Windows. Выбери приложения по умолчанию самостоятельно; менеджер ассоциации не меняет.");}
            catch(Exception ex){Log("Не удалось открыть настройки Windows: "+ex.Message);}
        }
        private void FillPreview()
        {
            foreach(var app in apps){checks[app.Id]=new SoftwareCheck {Id=app.Id,Version=app.Id=="chrome"?"156.0.8078.48":app.Id=="notepad"?"8.9.8.1":"26.04",State=app.Id=="notepad"?LibraryState.Installed:LibraryState.Missing,Detail=app.Id=="notepad"?"Установлена, x64":"Не установлено"};packages[app.Id]=new SoftwarePackage {Id=app.Id,Version=app.Id=="chrome"?"156.0.8078.48":app.Id=="notepad"?"8.9.8.1":app.Id=="7zip"?"26.04":app.Id=="rudesktop"?"3.0.1563":"9.8",Architecture=app.Id=="anydesk"?"x86":"x64",Source=app.Id=="notepad"?"Официальный релиз на GitHub":PackageSourceLabels.LocalBundle};}
            UpdateRows();Log("Проверка завершена. Для отсутствующих программ доступны установщики");
        }
    }
    internal sealed class SoftwareRemoteDialog : BrandWindow
    {
        private readonly BrandTextBox input=new BrandTextBox(),confirmation=new BrandTextBox();
        private readonly string id;
        private readonly BrandCheckBox standard = new BrandCheckBox();
        private readonly string standardPassword;
        private readonly System.Windows.Forms.Timer keyboardTimer=new System.Windows.Forms.Timer();
        private readonly ToolTip keyboardTips=new DisabledHoverToolTip();
        private readonly BrandButton ok;private readonly Label validation;private readonly Image logo;
        internal string Password { get; private set; }
        internal static bool PasswordsMatch(string password,string repeated){return password!=null&&password.Length>=8&&password.Length<=128&&!password.Any(Char.IsControl)&&String.Equals(password,repeated,StringComparison.Ordinal);}
        internal SoftwareRemoteDialog(ThemePalette colors,Icon icon,string appId,bool allowProfileReset = false,Func<string> initialPassword = null)
        {
            NativeWindowTheme.Bind(this,()=>colors.Dark);
            SuspendLayout();id=appId;Text="Неконтролируемый доступ к "+SoftwareCatalog.Find(id).Name;Icon=icon==null?BrandAssets.LoadIcon():(Icon)icon.Clone();AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.None;ClientSize=new Size(660,450);Font=new Font("Segoe UI",10);BackColor=colors.Canvas;ForeColor=colors.Text;StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;
            var layout=new BufferedLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(24,18,24,30),ColumnCount=1,RowCount=11};layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));foreach(int h in new[]{70,24,38,24,38,24,26,34,0,76,44})layout.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            var heading=new BufferedLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,64));heading.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            heading.Controls.Add(new FlushLabel {WrapLines=true,InkLeft=g=>0,Text="Постоянный пароль для "+SoftwareCatalog.Find(id).Name+".\r\nПодключение без подтверждения на этом компьютере.",Dock=DockStyle.Fill,ForeColor=colors.Text,TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty},0,0);
            logo=BrandAssets.LoadSoftwareIcon(id);PictureBox appIcon = id == "rudesktop" ? new SmoothSoftwareIcon() : new PictureBox();
            appIcon.Image = logo;
            appIcon.SizeMode = PictureBoxSizeMode.Zoom;
            appIcon.Dock = DockStyle.Fill;
            appIcon.Margin = new Padding(8,8,0,8);
            heading.Controls.Add(appIcon, 1, 0);layout.Controls.Add(heading,0,0);
            layout.Controls.Add(new InputCaptionLabel {Text="Пароль:",Dock=DockStyle.Fill,ForeColor=colors.Text,Margin=Padding.Empty,TextAlign=ContentAlignment.BottomLeft,Padding=new Padding(0,0,0,2)},0,1);layout.Controls.Add(new InputCaptionLabel {Text="Подтверди пароль:",Dock=DockStyle.Fill,ForeColor=colors.Text,Margin=Padding.Empty,TextAlign=ContentAlignment.BottomLeft,Padding=new Padding(0,0,0,2)},0,3);
            foreach(var box in new[]{input,confirmation}){box.Dock=DockStyle.Fill;box.UseSystemPasswordChar=true;box.MaxLength=128;box.Palette=colors;box.BackColor=colors.SurfaceAlt;box.ForeColor=colors.Text;box.Margin=new Padding(0,0,0,4);}
            layout.Controls.Add(PasswordRow(input,colors),0,2);layout.Controls.Add(PasswordRow(confirmation,colors),0,4);
            var languageRow=new BufferedLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=Padding.Empty};
            languageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));foreach(int width in new[]{10,40,28})languageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,width));languageRow.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var language=new KeyboardLanguageLabel{Name="keyboardLanguage",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleRight,Padding=new Padding(0,0,1,0),ForeColor=colors.Dark?colors.Warning:Color.FromArgb(190,35,35),Font=new Font("Segoe UI",10F,FontStyle.Bold),Margin=Padding.Empty};languages.Add(language);languageRow.Controls.Add(language,0,0);layout.Controls.Add(languageRow,0,5);
            standardPassword = initialPassword == null ? BarsWorkstationSettings.Read(BarsWorkstationSettings.RemotePassword) : initialPassword();
            standard.Text = "Стандартный пароль Барса";
            standard.Palette = colors;
            standard.Dock = DockStyle.Fill;
            standard.Margin = new Padding(0, 2, 0, 2);
            layout.Controls.Add(standard, 0, 7);
            validation=new FlushLabel {InkLeft=g=>0,Text="От 8 до 128 символов",TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.None,ForeColor=colors.Muted,Margin=Padding.Empty,Font=new Font("Segoe UI",9)};
            layout.Controls.Add(new HoverFreeLabel {Text=id=="rudesktop"?"Во время настройки администратор этого компьютера может увидеть пароль в параметрах запуска RuDesktop.":"Пароль передаётся напрямую в AnyDesk. В журнале менеджера он не сохраняется.",Dock=DockStyle.Fill,Name="passwordNotice",TextAlign=ContentAlignment.MiddleLeft,ForeColor=colors.Dark?colors.Warning:Color.FromArgb(190,35,35),Font=new Font("Segoe UI",9),Margin=new Padding(0,12,0,16)},0,9);
            var actions=new BufferedLayoutPanel {Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=Padding.Empty};actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,12));actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var cancel=new BrandButton {Text="Отмена",Palette=colors,Dock=DockStyle.Fill,DialogResult=DialogResult.Cancel,Margin=Padding.Empty};actions.Controls.Add(cancel,2,0);
            ok=new BrandButton {Text="Продолжить",Palette=colors,Primary=true,Dock=DockStyle.Fill,Margin=Padding.Empty,Enabled=false};
            if (id == "anydesk")
            {
                for (int column = 0; column < 3; column++)
                {
                    actions.ColumnStyles[column].SizeType = SizeType.Percent;
                    actions.ColumnStyles[column].Width = 100F / 3F;
                }
                ok.Margin = new Padding(0, 0, 4, 0);
                cancel.Margin = new Padding(4, 0, 0, 0);
                var reset = new BrandButton { Text = AnyDeskProfileReset.Caption, Palette = colors, Enabled = allowProfileReset,
                    Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0), DialogResult = DialogResult.Retry };
                actions.Controls.Add(reset, 1, 0);
            }
            Action validate = delegate
            {
                if (standard.Checked)
                {
                    ok.Enabled = PasswordsMatch(standardPassword, standardPassword);
                    validation.Text = ok.Enabled ? "Выбран стандартный пароль Барса" : "Стандартный пароль не настроен";
                    return;
                }
                ok.Enabled = PasswordsMatch(input.Text, confirmation.Text);
                validation.Text = input.Text.Length < 8 ? "Введи не менее 8 символов" :
                    !String.Equals(input.Text, confirmation.Text, StringComparison.Ordinal) ? "Пароли не совпадают" : "Пароли совпадают";
            };
            input.TextChanged += delegate { validate(); };
            confirmation.TextChanged += delegate { validate(); };
            standard.CheckedChanged += delegate
            {
                bool manual = !standard.Checked;
                input.Enabled = confirmation.Enabled = manual;
                foreach (var box in new[] { input, confirmation })
                {
                    box.UseSystemPasswordChar = true;
                    box.BackColor = manual ? colors.SurfaceAlt : colors.DisabledSurface;
                    box.Parent.Invalidate();
                }
                foreach (var eye in eyes)
                {
                    eye.Enabled = manual;
                    eye.Revealed = false;
                    eye.AccessibleName = "Показать пароль";
                    eye.Invalidate();
                }
                UpdateKeyboard();
                validate();
            };
            ok.Click += delegate
            {
                string value = standard.Checked ? standardPassword : input.Text;
                if (!PasswordsMatch(value, standard.Checked ? value : confirmation.Text)) return;
                Password = value;
                DialogResult = DialogResult.OK;
            };
            actions.Controls.Add(ok,0,0);layout.Controls.Add(actions,0,10);Controls.Add(layout);var validationHost=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};layout.Controls.Remove(languageRow);languageRow.Controls.Remove(language);validationHost.Controls.Add(language);language.Dock=DockStyle.None;language.Anchor=AnchorStyles.Top|AnchorStyles.Right;language.Padding=Padding.Empty;languageRow.Dispose();layout.Controls.Add(validationHost,0,5);layout.SetRowSpan(validationHost,2);validationHost.Controls.Add(validation);validation.BringToFront();bool validationQueued=false;Action placeValidation=()=>{if(!confirmation.IsHandleCreated||!validationHost.IsHandleCreated||IsDisposed)return;var confirmationFrame=confirmation.Parent;int upper=PointToClient(confirmationFrame.PointToScreen(new Point(0,confirmationFrame.Height))).Y;int lower=PointToClient(validationHost.PointToScreen(new Point(0,validationHost.Height))).Y;int height=validation.Font.Height;int left=PointToClient(confirmationFrame.PointToScreen(Point.Empty)).X;validation.Bounds=new Rectangle(validationHost.PointToClient(PointToScreen(new Point(left,upper+(lower-upper-height)/2))).X,validationHost.PointToClient(PointToScreen(new Point(left,upper+(lower-upper-height)/2))).Y,confirmationFrame.Width,height);using(var graphics=language.CreateGraphics()){int languageWidth=TextRenderer.MeasureText(graphics,"ENG",language.Font,Size.Empty,TextFormatFlags.SingleLine).Width+12;int languageHeight=language.Font.Height+6;var fieldBottom=validationHost.PointToClient(confirmationFrame.PointToScreen(new Point(confirmationFrame.Width,confirmationFrame.Height)));language.Bounds=new Rectangle(fieldBottom.X-languageWidth,Math.Max(0,fieldBottom.Y+2),languageWidth,languageHeight);validation.Width=Math.Max(1,language.Left-validation.Left-8);}language.BringToFront();};Action queueValidation=()=>{if(validationQueued||!IsHandleCreated||IsDisposed)return;validationQueued=true;BeginInvoke((MethodInvoker)delegate{validationQueued=false;placeValidation();});};layout.Layout+=delegate{queueValidation();};Shown+=delegate{queueValidation();};CancelButton=cancel;AcceptButton=ok;
            keyboardTips.IsBalloon=true;keyboardTips.ToolTipIcon=ToolTipIcon.Warning;keyboardTips.ToolTipTitle="Caps Lock включён";keyboardTimer.Interval=200;keyboardTimer.Tick+=delegate{UpdateKeyboard();};Shown+=delegate{keyboardTimer.Start();};InputLanguageChanged+=delegate{UpdateKeyboard();};
            AutoScaleMode=AutoScaleMode.Dpi;ResumeLayout(true);
        }
        private sealed class KeyboardLanguageLabel : HoverFreeLabel
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class SmoothSoftwareIcon : PictureBox
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Image == null || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
                float scale = Math.Min((float)ClientSize.Width / Image.Width, (float)ClientSize.Height / Image.Height);
                int width = (int)Math.Round(Image.Width * scale), height = (int)Math.Round(Image.Height * scale);
                var bounds = new Rectangle((ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);
                e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                using (var options = new System.Drawing.Imaging.ImageAttributes())
                {
                    options.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                    e.Graphics.DrawImage(Image, bounds, 0, 0, Image.Width, Image.Height, GraphicsUnit.Pixel, options);
                }
            }
        }

        private readonly List<PasswordEyeButton> eyes=new List<PasswordEyeButton>();
        private readonly List<Label> languages=new List<Label>(),caps=new List<Label>();
        private bool capsWasOn;
        private Control PasswordRow(BrandTextBox box,ThemePalette colors)
        {
            var row=new BufferedLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=Padding.Empty};
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,10));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,40));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,36));row.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var frame = new PathFieldFrame(box) { Dock = DockStyle.Fill };
            row.Controls.Add(frame, 0, 0);
            var eye=new PasswordEyeButton{Dock=DockStyle.Fill,Margin=new Padding(0,0,0,4),Palette=colors};eyes.Add(eye);eye.Click+=delegate{eye.Revealed=!eye.Revealed;box.UseSystemPasswordChar=!eye.Revealed;eye.AccessibleName=eye.Revealed?"Скрыть пароль":"Показать пароль";eye.Invalidate();box.Focus();};row.Controls.Add(eye,2,0);
            var warning=new HoverFreeLabel{Dock=DockStyle.Fill,Text="⚠",Font=new Font("Segoe UI Symbol",13),ForeColor=Color.Goldenrod,TextAlign=ContentAlignment.MiddleCenter,Margin=Padding.Empty,Visible=false};caps.Add(warning);keyboardTips.SetToolTip(warning,"Caps Lock включён. Проверь регистр букв пароля.");row.Controls.Add(warning,3,0);
            return row;
        }
        internal static string LanguageLabel(string code){return code=="ru"?"РУС":code=="en"?"ENG":(code??"").ToUpperInvariant();}
        private void UpdateKeyboard() {UpdateKeyboardState(InputLanguage.CurrentInputLanguage.Culture.TwoLetterISOLanguageName,Control.IsKeyLocked(Keys.CapsLock));}
        internal void UpdateKeyboardState(string code,bool capsLocked)
        {
            string text=LanguageLabel(code);foreach(var label in languages)label.Text=text;
            bool on=capsLocked&&!standard.Checked;foreach(var label in caps){if(label.Visible!=on)label.Visible=on;if(!on&&capsWasOn)keyboardTips.Hide(label);}
            bool showWarning = on && !capsWasOn && (input.Focused || confirmation.Focused);
            capsWasOn = on;
            if (showWarning && Visible)
            {
                var label = caps[input.Focused ? 0 : 1];
                keyboardTips.Show("Caps Lock включён: проверь регистр букв", label, 0, label.Height, 3000);
            }
        }
        protected override void Dispose(bool disposing){if(disposing){keyboardTimer.Dispose();keyboardTips.Dispose();}base.Dispose(disposing);if(disposing&&logo!=null)logo.Dispose();}
    }
}
