using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace ServiceTool
{
 internal sealed class DotNetUpdatesForm:ManagerModuleForm, IModuleOperation
 {
  readonly DownloadProgressView transfer=new DownloadProgressView{Dock=DockStyle.Fill};
  readonly ServiceGrid grid=new ServiceGrid();readonly Label status;readonly BrandButton check,download,back,all;
  readonly HashSet<string> missing=new HashSet<string>();
  readonly HashSet<string> saved=new HashSet<string>();
  readonly List<DotNetUpdate> updates=new List<DotNetUpdate>();readonly Func<string> source;
  private bool downloading, versionsChecked;
  private readonly HashSet<string> failedDownloads = new HashSet<string>();
  private DataGridViewRow activeDownload;
  string IModuleOperation.ActiveOperation { get { return downloading ? "Обновления .NET: загрузка установщиков" : null; } }
  CancellationTokenSource cancellation;bool busy,closing;
  internal bool FilesChanged {get;private set;}
  internal event EventHandler DownloadsSaved;
  internal DotNetUpdatesForm(Func<string> chooseSource,string libraryRoot=null,bool preservePreviousInstaller=false,
   Action<CancellationToken> waitForLibraryPlan=null):base("Обновление установщиков Microsoft .NET",new Size(1060,700))
  {
   source=chooseSource;MinimumSize=new Size(900,600);
   var body=new BufferedLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Margin=Padding.Empty};body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
   body.RowStyles.Add(new RowStyle(SizeType.Absolute,48));body.RowStyles.Add(new RowStyle(SizeType.Percent,100));body.RowStyles.Add(new RowStyle(SizeType.Absolute,120));body.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
   var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
   heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
   heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
   heading.Controls.Add(ModuleHeading("Установщики Microsoft .NET"),0,0);
   body.Controls.Add(heading,0,0);
   grid.Dock=DockStyle.Fill;grid.BorderStyle=BorderStyle.None;grid.CellBorderStyle=DataGridViewCellBorderStyle.Single;grid.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single;grid.ColumnHeadersDefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;grid.ColumnHeadersDefaultCellStyle.Font=new Font("Segoe UI",10.5F,FontStyle.Bold);grid.ReadOnly=true;grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=false;grid.RowHeadersVisible=false;grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.EnableHeadersVisualStyles=false;grid.TouchScrollingEnabled=true;grid.ColumnHeadersHeight=44;
   grid.Columns.Add(new DataGridViewCheckBoxColumn {Name="choose",HeaderText="",Width=40,AutoSizeMode=DataGridViewAutoSizeColumnMode.None});
   foreach(string text in new[]{"Компонент","В библиотеке","В сети","Действие"})grid.Columns.Add(text,text);
   grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
   grid.Columns[1].FillWeight=220;grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;grid.DefaultCellStyle.Padding=new Padding(6);grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells;
   TableIcons.Attach(grid, 1, row =>
   {
    var update = row.Tag as DotNetUpdate;
    return update == null ? TableIcon.None : TableIcons.Library(update.Local);
   });
   grid.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Space&&!busy&&grid.CurrentRow!=null&&CanSelectUpdate(grid.CurrentRow)){var cell=grid.CurrentRow.Cells[0];cell.Value=!Convert.ToBoolean(cell.Value);e.Handled=e.SuppressKeyPress=true;}};
   grid.CellPainting += delegate(object sender, DataGridViewCellPaintingEventArgs e)
   {
    if (e.RowIndex < 0 || e.ColumnIndex != 0) return;
    var row = grid.Rows[e.RowIndex];
    e.Paint(e.CellBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground);
    if (CanSelectUpdate(row))
     ChoiceMark.DrawCell(e.Graphics, e.CellBounds, Colors, Convert.ToBoolean(e.Value), !busy);
    else if (!versionsChecked)
     ChoiceMark.DrawCell(e.Graphics, e.CellBounds, Colors, false, false);
    else
     ChoiceMark.DrawUnavailable(e.Graphics, e.CellBounds, Colors);
    e.Paint(e.CellBounds, DataGridViewPaintParts.Border);
    e.Handled = true;
   };
   grid.CellClick += delegate(object sender, DataGridViewCellEventArgs args)
   {
    if (!busy && args.RowIndex >= 0 && args.ColumnIndex >= 0 && CanSelectUpdate(grid.Rows[args.RowIndex]))
     grid.Rows[args.RowIndex].Cells[0].Value = !Convert.ToBoolean(grid.Rows[args.RowIndex].Cells[0].Value);
   };
   var slot = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
   var scroll = new LibraryGridScrollBar { Dock = DockStyle.Right, Width = 14, Palette = Colors };
   Controls.Remove(Root);
   var viewport = new FillContentPanel(Root) { PreferredTable = grid, PreserveScrollOnFocus = true, BackColor = Colors.Canvas };
   Root.BackColorChanged += delegate { viewport.BackColor = Root.BackColor; };
   Controls.Add(viewport);
   grid.ScrollBars = ScrollBars.None;
   scroll.Bind(grid);
   grid.Dock = DockStyle.None;
   grid.Anchor = AnchorStyles.Top | AnchorStyles.Left;
   bool fitting = false, queued = false;
   int measuredWidth = -1, measuredRows = -1;
   Action queue = delegate
   {
    if (fitting || queued || !slot.IsHandleCreated || slot.IsDisposed) return;
    queued = true;
    slot.BeginInvoke((MethodInvoker)delegate
    {
     queued = false;
     if (slot.IsDisposed) return;
     fitting = true;
     try
     {
      GridViewportLayout.FitViewport(grid, slot, scroll, delegate
      {
       const string libraryHeader = "В библиотеке";
       var headerFont = grid.ColumnHeadersDefaultCellStyle.Font ?? grid.Font;
       int headingWidth = TextRenderer.MeasureText(libraryHeader, headerFont, Size.Empty,
           TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
       string headerText = grid.Columns[2].Width >= headingWidth + 18 ? libraryHeader : "В папке";
       if (grid.Columns[2].HeaderText != headerText) grid.Columns[2].HeaderText = headerText;
       if (grid.Width == measuredWidth && grid.Rows.Count == measuredRows) return;
       FitUpdateRows();
       measuredWidth = grid.Width;
       measuredRows = grid.Rows.Count;
      });
      if (grid.Rows.Count > 0)
      {
       int tableMinimum = grid.ColumnHeadersHeight + grid.Rows[0].Height;
       int chromeHeight = Math.Max(0, Root.Height - slot.Height);
       int minimum = chromeHeight + tableMinimum;
       if (slot.MinimumSize.Height != tableMinimum) slot.MinimumSize = new Size(0, tableMinimum);
       if (Root.MinimumSize.Height != minimum)
       {
        Root.MinimumSize = new Size(0, minimum);
        viewport.PerformLayout();
       }
      }
     }
     finally { fitting = false; }
    });
   };
   slot.SizeChanged += delegate { queue(); };
   grid.RowsAdded += delegate { measuredRows = -1; queue(); };
   grid.RowsRemoved += delegate { measuredRows = -1; queue(); };
   grid.ColumnWidthChanged += delegate { if (!fitting) measuredWidth = -1; queue(); };
   grid.FontChanged += delegate { measuredWidth = -1; queue(); };
   scroll.VisibleChanged += delegate { queue(); };
   slot.Controls.Add(grid);
   slot.Controls.Add(scroll);
   body.Controls.Add(slot,0,1);
   status=Label("Проверка получает только версии. Установка в Windows здесь не выполняется.",true);var progressSlot=new Panel{Dock=DockStyle.Fill,Margin=new Padding(0,8,14,8)};progressSlot.Controls.Add(transfer);body.Controls.Add(progressSlot,0,2);transfer.Report(new TransferProgress{Stage=status.Text,Active=false});
   var actions=new BufferedLayoutPanel {Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=Padding.Empty};actions.RowStyles.Add(new RowStyle(SizeType.Percent,100));foreach(int value in new[]{25,25,25,25})actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,value));
   check=Button("Проверить версии в сети",false);download=Button("Обновить выбранные",true);back=Button("Назад",false);all=Button("Выбрать всё",false);all.Click+=delegate{if(busy)return;var rows=grid.Rows.Cast<DataGridViewRow>().Where(row=>CanSelectUpdate(row)).ToList();bool clear=rows.Count>0&&rows.All(row=>Convert.ToBoolean(row.Cells[0].Value));foreach(var row in rows)row.Cells[0].Value=!clear;UpdateButtons();};download.Enabled=false;
   check.Click+=async delegate{await Run(async()=>{transfer.SetWork(updates.Where(u=>DotNetUpdates.Supported(u.Local)).Select(u=>new Version(u.Local.Version.Split('-')[0]).Major+"."+new Version(u.Local.Version.Split('-')[0]).Minor).Distinct().Count());var found=await Task.Run(()=>DotNetUpdates.Check(updates.Select(u=>u.Local).ToList(),cancellation.Token,transfer.CompleteStep));ApplyVersionResults(found);status.Text=updates.Any(u=>u.Newer)?"Проверка завершена. Отметь установщики для обновления.":"Проверка завершена. Доступных обновлений нет.";transfer.FinishOperation(status.Text,success:true);});};
   transfer.PauseLowerButton = back;
   download.Click+=async delegate{
    var chosen=grid.Rows.Cast<DataGridViewRow>().Where(r=>Convert.ToBoolean(r.Cells[0].Value)).Select(r=>(DotNetUpdate)r.Tag).Where(u=>u.Newer&&!saved.Contains(u.Local.Id)).ToList();if(chosen.Count==0){status.Text="Отметь нужные установщики в первом столбце.";return;}
    string root;
    try { root=source(); }
    catch (Exception ex) { transfer.Stage("Не удалось выбрать папку библиотек. "+ex.Message, failed:true); return; }
    if(String.IsNullOrEmpty(root))return;
    await Run(async()=>{transfer.SetWork(chosen.Count);foreach(var u in chosen){cancellation.Token.ThrowIfCancellationRequested();ShowCurrent(u);status.Text="Загружаем "+u.Local.Name+" → "+u.Version+"…";transfer.Report(new TransferProgress{Stage="Соединяемся…",File=u.FileName});bool removed=await Task.Run(()=>DotNetUpdates.Download(u,root,cancellation.Token,null,p=>{p.Stage=OperationMessage.FinishSentence(p.Stage)+" Файл "+(chosen.IndexOf(u)+1)+" из "+chosen.Count+".";transfer.Report(p);},preservePreviousInstaller,waitForLibraryPlan));transfer.CompleteStep();FilesChanged=true;saved.Add(u.Local.Id);missing.Remove(u.Local.Id);var row=FindRow(u);row.Cells[1].Value=u.Version;row.Cells[2].Value=u.Version;row.Cells[0].Value=false;activeDownload=null;row.Cells[4].Value=removed?"Сохранено в библиотеки":"Прежний файл оставлен";row.Cells[4].ToolTipText=removed?"":preservePreviousInstaller?"Новый установщик сохранён. Прежний оставлен для очереди.":"Новый установщик сохранён. Прежний занят или изменён." ;UpdateButtons();}Decorate();status.Text="Установщики скачаны. Запусти установку из менеджера библиотек после завершения текущей очереди.";transfer.Stage(status.Text,complete:true);}, true);
   };
   back.Click+=delegate{Close();};actions.Controls.Add(check,0,0);actions.Controls.Add(all,1,0);actions.Controls.Add(download,2,0);actions.Controls.Add(back,3,0);ModuleNavigation.StandardFooter(actions,check,all,download,back);body.Controls.Add(actions,0,3);Root.Controls.Add(body,0,1);SetTheme(Colors.Dark,false);
   bool compactPending = false;
   Action fitCompact = delegate
   {
    if (compactPending || !IsHandleCreated || IsDisposed || WindowState == FormWindowState.Minimized) return;
    compactPending = true;
    BeginInvoke((MethodInvoker)delegate
    {
     try
     {
      if (IsDisposed) return;
      float layoutScale = body.RowStyles[0].Height / 48F;
      bool compact = ClientSize.Height < 670 * layoutScale;
      float paintScale;
      using (var graphics = CreateGraphics()) paintScale = graphics.DpiY / 96F;
      SetResponsiveBanner(heading, compact, paintScale);
      int progressHeight = compact
          ? (int)Math.Ceiling(120 * paintScale) + progressSlot.Margin.Vertical
          : (int)Math.Ceiling(120 * layoutScale);
      if (body.RowStyles[2].Height != progressHeight) body.RowStyles[2].Height = progressHeight;
      Root.PerformLayout();
      queue();
     }
     finally { compactPending = false; }
    });
   };
   Shown += delegate { fitCompact(); };
   ClientSizeChanged += delegate { fitCompact(); };
   var initial=LibraryCatalog.All().Where(DotNetUpdates.Supported).ToList();
   foreach(string arch in new[]{"x86","x64"})foreach(string family in new[]{"Microsoft.NETCore.App","Microsoft.AspNetCore.App"})if(!initial.Any(p=>p.Version.StartsWith("7.0.")&&p.Architecture==arch&&p.RuntimeFamily==family))initial.Add(new LibraryPackage {Id="net7-"+arch+family,Kind=LibraryKind.DotNet,Version="7.0.0",Architecture=arch,RuntimeFamily=family,Name=".NET 7 "+arch,RelativePath="Microsoft .NET\\.NET 7\\"+(family=="Microsoft.NETCore.App"?"dotnet":"aspnetcore")+"-missing-"+arch+".exe"});
   foreach(var entry in initial.OrderBy(p=>new Version(p.Version.Split('-')[0])).ThenBy(p=>p.RuntimeFamily).ThenBy(p=>p.Architecture)){var p=entry;bool present=!String.IsNullOrEmpty(libraryRoot)&&System.IO.File.Exists(System.IO.Path.Combine(libraryRoot,p.RelativePath));string shown=p.Version;if(!present){var copy=new LibraryPackage();foreach(var field in typeof(LibraryPackage).GetFields())field.SetValue(copy,field.GetValue(p));p=copy;p.Version=DotNetUpdates.MissingVersion(p);missing.Add(p.Id);}var update=new DotNetUpdate {Local=p,Version=p.Version};updates.Add(update);AddUpdateRow(update,UpdateTitle(p),present?shown:"Нет в папке","Не проверено","Проверь версии в сети");}
   grid.CellValueChanged+=delegate{UpdateButtons();};UpdateButtons();Decorate();FormClosing+=delegate(object s,FormClosingEventArgs e){if(busy){closing=true;cancellation.Cancel();e.Cancel=true;status.Text="Отменяем загрузку… Прежние установщики сохранятся.";}};
  }
  int AddUpdateRow(DotNetUpdate update,string name,string local,string remote,string action)
  {
   int index=grid.Rows.Add(false,name,local,remote,action);
   grid.Rows[index].Tag=update;
   return index;
  }
  private static string UpdateTitle(LibraryPackage package)
  {
   var version = new Version(package.Version.Split('-')[0]);
   string family = package.RuntimeFamily == "Microsoft.NETCore.App" ? ".NET Runtime" : "ASP.NET Core";
   return family + " " + version.Major + "." + version.Minor +
       (package.Preview ? " Preview" : "") + " (" + package.Architecture + ")";
  }
  private void FitUpdateRows()
  {
   string[] actions = { "Проверь версии в сети", "Доступно обновление", "Обновление не требуется",
       "Файл недоступен для скачивания", "Сохранено в библиотеки", "Прежний файл оставлен" };
   var style = grid.DefaultCellStyle;
   int width = Math.Max(1, grid.Columns[4].Width - style.Padding.Horizontal - 4);
   int height = actions.Max(action => TextRenderer.MeasureText(action, grid.Font, new Size(width, Int32.MaxValue),
       TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height) + style.Padding.Vertical + 4;
   foreach (DataGridViewRow row in grid.Rows)
       height = Math.Max(height, row.GetPreferredHeight(row.Index, DataGridViewAutoSizeRowMode.AllCells, true));
   foreach (DataGridViewRow row in grid.Rows)
       if (row.Height != height) row.Height = height;
  }
  private void ApplyVersionResults(IEnumerable<DotNetUpdate> found)
  {
   var byId = found.ToDictionary(update => update.Local.Id);
   saved.Clear();
   failedDownloads.Clear();
   versionsChecked = true;
   updates.Clear();
   foreach (DataGridViewRow row in grid.Rows)
   {
    var package = ((DotNetUpdate)row.Tag).Local;
    DotNetUpdate update;
    bool available = byId.TryGetValue(package.Id, out update);
    if (!available) update = new DotNetUpdate { Local = package, Version = package.Version };
    updates.Add(update);
    row.Tag = update;
    row.Cells[0].Value = false;
    row.Cells[3].Value = available ? update.Version : "Нет версии";
    row.Cells[4].Value = update.Newer ? "Доступно обновление" :
        missing.Contains(package.Id) || !available ? "Файл недоступен для скачивания" : "Обновление не требуется";
   }
   Decorate();
   UpdateButtons();
  }
  DataGridViewRow FindRow(DotNetUpdate update)
  {
   return grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>ReferenceEquals(row.Tag,update));
  }
  bool CanSelectUpdate(DataGridViewRow row)
  {
   var update=row.Tag as DotNetUpdate;
   return update!=null&&update.Newer&&!saved.Contains(update.Local.Id);
  }
  void UpdateButtons()
  {
   if(all==null||download==null||check==null)return;
   var rows=grid.Rows.Cast<DataGridViewRow>().Where(r=>CanSelectUpdate(r)).ToList();
   int selected=rows.Count(r=>Convert.ToBoolean(r.Cells[0].Value));
   all.Text=rows.Count>0&&selected==rows.Count?"Снять выбор":"Выбрать всё";
   all.Enabled=!busy&&rows.Count>0;download.Enabled=!busy&&selected>0;check.Enabled=!busy&&!FilesChanged;
  }
  void ShowCurrent(DotNetUpdate update)
  {
   var row=FindRow(update);if(row==null)return;
   int index=row.Index;
   grid.CurrentCell=grid.Rows[index].Cells[1];
   var bounds=grid.GetRowDisplayRectangle(index,false);
   if(bounds.Top<grid.ColumnHeadersHeight||bounds.Bottom>grid.ClientSize.Height)grid.FirstDisplayedScrollingRowIndex=index;
   activeDownload=row;
   failedDownloads.Remove(update.Local.Id);
   row.Cells[4].Value="Скачивание…";
   row.Cells[4].ToolTipText=String.Empty;
   Decorate();
  }
  void Decorate()
  {
   foreach (DataGridViewRow row in grid.Rows)
   {
    var update = (DotNetUpdate)row.Tag;
    bool unavailable = versionsChecked && !CanSelectUpdate(row);
    bool failed = failedDownloads.Contains(update.Local.Id);
    row.DefaultCellStyle.ForeColor = unavailable && !failed ? Colors.Muted : Color.Empty;
    row.DefaultCellStyle.SelectionForeColor = row.DefaultCellStyle.ForeColor;
    TableRowStatus.Apply(row, 4, Colors, failed || unavailable ? RowStatusTone.Unavailable : RowStatusTone.Neutral);
    row.Cells[2].ToolTipText = update.SupportInfo ?? "Сведения о поддержке появятся после проверки в сети";
   }
  }
    async Task Run(Func<Task> action,bool downloadOperation=false){if(busy)return;int savedBefore=saved.Count;busy=true;downloading=downloadOperation;closing=false;cancellation=new CancellationTokenSource();check.Enabled=download.Enabled=all.Enabled=false;try{transfer.BeginOperation("Получаем сведения…");using(var pause=downloadOperation?new DownloadPause(transfer,cancellation.Token):null)await action();}catch(Exception ex){if(activeDownload!=null){if(!cancellation.IsCancellationRequested){failedDownloads.Add(((DotNetUpdate)activeDownload.Tag).Local.Id);activeDownload.Cells[4].Value="Ошибка скачивания";activeDownload.Cells[4].ToolTipText=ex.Message;}else activeDownload.Cells[4].Value="Доступно обновление";activeDownload=null;Decorate();}status.Text=cancellation.IsCancellationRequested?"Операция отменена.":ex is System.Net.WebException?"Невозможно установить удалённое соединение с серверами Microsoft.":OperationMessage.FinishSentence("Не выполнено: "+ex.Message);}finally{if(cancellation.IsCancellationRequested)transfer.Stage("Операция отменена.",cancelled:true);else if(status.Text.StartsWith("Не выполнено")||status.Text.StartsWith("Невозможно"))transfer.Stage(status.Text,failed:true);busy=false;downloading=false;cancellation.Dispose();cancellation=null;if(!IsDisposed){UpdateButtons();if(downloadOperation&&saved.Count>savedBefore){var notify=DownloadsSaved;if(notify!=null)notify(this,EventArgs.Empty);}if(closing)Close();}}}
  protected override void OnThemeChanged(){if(transfer!=null){transfer.Palette=Colors;transfer.Invalidate();}if(grid==null)return;foreach(var scroll in grid.Parent==null?new Control[0]:grid.Parent.Controls.Cast<Control>().ToArray()){var bar=scroll as LibraryGridScrollBar;if(bar!=null){bar.Palette=Colors;bar.BackColor=Colors.Surface;}}grid.BackgroundColor=Colors.Canvas;grid.GridColor=Colors.Border;grid.DefaultCellStyle.BackColor=Colors.Surface;grid.DefaultCellStyle.ForeColor=Colors.Text;grid.DefaultCellStyle.SelectionBackColor=Colors.RowSelection;grid.DefaultCellStyle.SelectionForeColor=Colors.Text;grid.ColumnHeadersDefaultCellStyle.BackColor=Colors.SurfaceAlt;grid.ColumnHeadersDefaultCellStyle.ForeColor=Colors.Text;grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=Colors.SurfaceAlt;grid.ColumnHeadersDefaultCellStyle.SelectionForeColor=Colors.Text;Decorate();}
 }
}
