using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class ToolsWorkspaceGrid : Panel
    {
        private readonly ServiceGrid grid=new ServiceGrid();
        internal ServiceGrid Grid { get { return grid; } }
        private readonly LibraryGridScrollBar scroll=new LibraryGridScrollBar {Width=14,AlignToRows=true,UseCardBackground=true,LimitTrackToWholeRows=true};
        private readonly Dictionary<string,Row> packages=new Dictionary<string,Row>(StringComparer.OrdinalIgnoreCase);
        internal event EventHandler SelectionChanged;
        private sealed class Row
        {
            internal string Package, Path, SingleExecutable;
            internal TableIcon Icon;
            internal Bitmap Artwork;
            internal bool Ready, Damaged, CanDownload, Selected, Expanded, HasVariants, Shortcut, Unavailable;
        }
        internal ToolsWorkspaceGrid()
        {
            Margin=new Padding(0,8,0,4);
            grid.Dock=DockStyle.None;
            grid.Anchor=AnchorStyles.Top|AnchorStyles.Left;
            grid.BorderStyle=BorderStyle.None;
            grid.RowHeadersVisible=false;
            grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=false;
            grid.ReadOnly=true;
            grid.MultiSelect=false;
            grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            grid.ScrollBars=ScrollBars.None;
            grid.TouchScrollingEnabled=true;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            grid.ColumnHeadersHeight=38;
            grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.RowTemplate.Height=34;
            grid.ColumnHeadersDefaultCellStyle.Font=new Font("Segoe UI",10,FontStyle.Bold);
            grid.DefaultCellStyle.Padding=new Padding(6,0,6,0);
            grid.CellBorderStyle=DataGridViewCellBorderStyle.Single;
            grid.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single;
            grid.Columns.Add(new DataGridViewCheckBoxColumn{Name="download",HeaderText="",ToolTipText="Выбор набора для скачивания или распаковки",Width=34,AutoSizeMode=DataGridViewAutoSizeColumnMode.None});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Утилита",FillWeight=60});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Источник",FillWeight=28});
            grid.Columns.Add(new DataGridViewCheckBoxColumn{HeaderText="Ярлык",FillWeight=12,MinimumWidth=65});
            foreach(DataGridViewColumn column in grid.Columns)column.SortMode=DataGridViewColumnSortMode.NotSortable;
            grid.CellMouseDown+=delegate(object sender,DataGridViewCellMouseEventArgs e){if(e.Button==MouseButtons.Left)Toggle(e.RowIndex,e.ColumnIndex);};
            grid.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Space&&grid.CurrentCell!=null){Toggle(grid.CurrentCell.RowIndex,grid.CurrentCell.ColumnIndex);e.Handled=e.SuppressKeyPress=true;}};
            grid.CellPainting+=PaintCheck;
            TableIcons.Attach(grid, 1, rendered => rendered.Tag is Row ? ((Row)rendered.Tag).Icon : TableIcon.None,
                rendered => rendered.Tag is Row ? ((Row)rendered.Tag).Artwork : null);
            Controls.Add(grid);
            Controls.Add(scroll);
            scroll.Bind(grid);
            scroll.VisibleChanged+=delegate{Fit();};
        }
        private ThemePalette colors=ThemePalette.Create(false);
        internal void SetPalette(ThemePalette palette)
        {
            colors=palette;
            BackColor=grid.BackgroundColor=colors.Surface;
            grid.GridColor=colors.Border;
            grid.DefaultCellStyle.BackColor=colors.Surface;
            grid.DefaultCellStyle.ForeColor=colors.Text;
            grid.DefaultCellStyle.SelectionBackColor=colors.RowSelection;
            grid.DefaultCellStyle.SelectionForeColor=colors.Text;
            grid.EnableHeadersVisualStyles=false;
            grid.ColumnHeadersDefaultCellStyle.BackColor=colors.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.ForeColor=colors.Text;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=colors.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor=colors.Text;
            grid.ColumnHeadersDefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
            scroll.Palette=colors;scroll.BackColor=colors.Surface;
            foreach (DataGridViewRow rendered in grid.Rows)
                if (rendered.Tag is Row) StyleStatus(rendered, (Row)rendered.Tag);
            Invalidate(true);
        }
        protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Fit();}
        private bool fitting;
        private void Fit()
        {
            if(fitting||grid==null||scroll==null||IsDisposed)return;
            fitting=true;
            try
            {
                grid.Width=Math.Max(1,ClientSize.Width-(scroll.Visible?scroll.Width:0));
                grid.Height=GridViewportLayout.WholeRowsHeight(grid,Math.Max(1,ClientSize.Height));
                scroll.Bounds=new Rectangle(grid.Right,0,scroll.Width,grid.Height);
                scroll.UpdateViewport();
                grid.Width=Math.Max(1,ClientSize.Width-(scroll.Visible?scroll.Width:0));
                scroll.Left=grid.Right;
            }
            finally{fitting=false;}
        }
        internal sealed class LocalPackage
        {
            internal string Name;
            internal bool Exists;
            internal ToolArchives.ReadState State;
            internal string[] Executables;
            internal Dictionary<string, byte[]> Artwork;
            internal byte[] PackageIcon;
        }

        internal static LocalPackage[] ReadPackages(string local,IEnumerable<string> online,System.Threading.CancellationToken token,
            ZipInspectionBatch inspected = null)
        {
            token.ThrowIfCancellationRequested();
            string[] localNames;
            try
            {
                if(File.Exists(local))throw new IOException("Путь к папке _tools занят файлом.");
                localNames=ToolsDeploymentForm.LocalPackages(local);
            }
            catch(DirectoryNotFoundException){localNames=new string[0];}
            var names=localNames.Concat(online).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name=>name,StringComparer.CurrentCultureIgnoreCase);
            return ZipCheckBatch.Run(names.ToArray(),ToolArchives.IsZip,(name,checkToken)=>
            {
                checkToken.ThrowIfCancellationRequested();
                string path=Path.Combine(local,name);
                string expected=ToolsDeployment.ShortcutExecutable(name);
                var result=new LocalPackage{Name=name,Exists=Directory.Exists(path)||File.Exists(path),Executables=new string[0]};
                if(!result.Exists)return result;
                try
                {
                    if(File.Exists(path)&&ToolArchives.Supports(path))
                    {
                        string[] contents;
                        result.State=inspected!=null&&inspected.TryGet(path,out contents)
                            ?ToolArchives.ReadState.Ready:ToolArchives.Inspect(path,checkToken,out contents);
                        if(result.State==ToolArchives.ReadState.Ready)
                        {
                            var matching = contents.Where(entry => expected == null
                                ? entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                : ToolsDeployment.MatchesShortcutExecutable(entry,expected))
                                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                            if(expected != null || matching.Length == 1)
                            {
                                var artwork = ToolExecutableIcons.Read(path, matching, checkToken);
                                string preferred = ToolExecutableIcons.Preferred(matching);
                                if (preferred != null) artwork.TryGetValue(preferred, out result.PackageIcon);
                                string wrapper = ToolArchives.WrapperPrefix(path, contents);
                                result.Artwork = wrapper == null ? artwork : artwork.ToDictionary(
                                    item => item.Key.Substring(wrapper.Length), item => item.Value, StringComparer.OrdinalIgnoreCase);
                            }
                            if(expected != null)
                                result.Executables = ToolArchives.NormalizeEntries(path, contents)
                                    .Where(entry => ToolsDeployment.MatchesShortcutExecutable(entry, expected))
                                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(entry => entry, StringComparer.CurrentCultureIgnoreCase).ToArray();
                        }
                    }
                    else if(expected!=null)
                    {
                        result.Executables=ToolsDeployment.ShortcutCandidates(path,expected).Select(entry=>entry.Replace('\\','/')).ToArray();
                        result.Artwork=ToolExecutableIcons.Read(path,result.Executables,checkToken);
                        string preferred=ToolExecutableIcons.Preferred(result.Executables);
                        if(preferred!=null)result.Artwork.TryGetValue(preferred,out result.PackageIcon);
                    }
                }
                catch(InvalidDataException){result.State=ToolArchives.ReadState.Damaged;}
                catch(IOException){result.State=ToolArchives.ReadState.Unavailable;}
                catch(UnauthorizedAccessException){result.State=ToolArchives.ReadState.Unavailable;}
                return result;
            },token);
        }

        internal void LoadRows(LocalPackage[] local,Dictionary<string,Tuple<string,bool,bool>> catalog)
        {
            var old=grid.Rows.Cast<DataGridViewRow>().Select(row=>(Row)row.Tag)
                .Where(row=>row!=null).ToDictionary(row=>row.Package+"|"+row.Path,StringComparer.OrdinalIgnoreCase);
            var current = grid.CurrentRow == null ? null : grid.CurrentRow.Tag as Row;
            int first = grid.FirstDisplayedScrollingRowIndex;
            int column = grid.CurrentCell == null ? 0 : grid.CurrentCell.ColumnIndex;
            using (grid.BatchUpdate())
            {
                DisposeArtwork();
                grid.Rows.Clear();
                packages.Clear();
                foreach(var package in local)
                {
                    string name=package.Name;
                    Tuple<string,bool,bool> item;
                    bool online=catalog.TryGetValue(name,out item);
                    bool damaged=package.State==ToolArchives.ReadState.Damaged;
                    bool ready=package.Exists&&package.State==ToolArchives.ReadState.Ready;
                    var row=new Row{Package=name,Icon=TableIcons.ToolPackage(name),Artwork=ToolExecutableIcons.Decode(package.PackageIcon),Ready=ready,Damaged=damaged,
                        Unavailable=package.State==ToolArchives.ReadState.Unavailable,
                        CanDownload=online&&item.Item3,Selected=online&&item.Item3};
                    Row saved;
                    if(old.TryGetValue(name+"|",out saved)){row.Selected=(row.CanDownload||row.Ready)&&saved.Selected;row.Expanded=saved.Expanded;}
                    var executables=ready?package.Executables:new string[0];
                    if(executables.Length==1)
                    {
                        row.SingleExecutable=executables[0];
                        row.Shortcut = old.TryGetValue(name+"|",out saved) && saved.SingleExecutable==row.SingleExecutable
                            ? saved.Shortcut : row.Selected;
                    }
                    packages.Add(name,row);
                    row.HasVariants=executables.Length>1;
                    string localSource=ready ? PackageSourceLabels.LocalBundle : ToolArchives.ReadStatus(package.State);
                    if (!row.Ready && !row.CanDownload && String.IsNullOrEmpty(localSource))
                        localSource = "Файл недоступен для скачивания";
                    string source=PackageSourceLabels.Combine(localSource, online ? item.Item1 : null);
                    var rendered=Add(row,row.HasVariants?(row.Expanded?"▾  ":"▸  ")+name:name,source);
                    if(online && ready)
                        rendered.Cells[2].ToolTipText=source+"\r\n"+(item.Item2 ?
                            "Локальная копия совпадает с проверенным источником." :
                            "Совпадение локальной копии с облаком не подтверждено.");
                    if(ToolsDeployment.IsDesktopPackage(name))
                        rendered.Cells[1].ToolTipText=name+"\r\nРаспаковывается на рабочий стол.";
                    if(executables.Length<2)continue;
                    foreach(string executable in executables)
                    {
                        byte[] image=null;
                        if(package.Artwork!=null)package.Artwork.TryGetValue(executable,out image);
                        var child=new Row{Package=name,Path=executable,Icon=row.Icon,Artwork=ToolExecutableIcons.Decode(image),Ready=true};
                        if(old.TryGetValue(name+"|"+executable,out saved)){child.Shortcut=saved.Shortcut;child.Selected=saved.Selected;}else child.Selected=child.Shortcut=row.Selected;
                        Add(child,executable,"").Visible=row.Expanded;
                    }
                }
                Fit();
                if (current != null)
                {
                    var match = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(candidate =>
                    {
                        var item = candidate.Tag as Row;
                        return candidate.Visible && item != null &&
                            String.Equals(item.Package, current.Package, StringComparison.OrdinalIgnoreCase) &&
                            String.Equals(item.Path, current.Path, StringComparison.OrdinalIgnoreCase);
                    });
                    if (match != null) grid.CurrentCell = match.Cells[column];
                }
                if (first >= 0 && first < grid.Rows.Count && grid.Rows[first].Visible)
                    grid.FirstDisplayedScrollingRowIndex = first;
            }
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)DisposeArtwork();
            base.Dispose(disposing);
        }
        private void DisposeArtwork()
        {
            foreach(DataGridViewRow rendered in grid.Rows)
            {
                var row=rendered.Tag as Row;
                if(row==null||row.Artwork==null)continue;
                row.Artwork.Dispose();
                row.Artwork=null;
            }
        }
        private DataGridViewRow Add(Row row,string name,string state)
        {
            var rendered=grid.Rows[grid.Rows.Add(row.Selected,name,state,row.Shortcut)];
            rendered.Tag=row;
            StyleStatus(rendered, row);
            rendered.Cells[1].ToolTipText=name.Trim();
            return rendered;
        }
        internal bool WantsDownload(string package){Row row;return package!=null&&packages.TryGetValue(package,out row)&&row.Selected;}
        internal string[] DamagedPackages { get { return packages.Values.Where(row=>row.Damaged).Select(row=>row.Package).ToArray(); } }
        internal bool HasLocal {get{return packages.Values.Any(row=>row.Ready);}}
        internal string[] Deployment {get{return packages.Values.Where(row=>row.Ready&&row.Selected&&(!row.HasVariants||VariantRows(row.Package).Any(child=>child.Selected))).Select(row=>row.Package).ToArray();}}
        private IEnumerable<Row> VariantRows(string package)
        {
            return grid.Rows.Cast<DataGridViewRow>().Select(row=>(Row)row.Tag)
                .Where(row=>row.Path!=null&&String.Equals(row.Package,package,StringComparison.OrdinalIgnoreCase));
        }
        internal Dictionary<string,HashSet<string>> Variants
        {
            get
            {
                return packages.Values.Where(row=>row.Selected&&row.HasVariants)
                    .ToDictionary(row=>row.Package,row=>new HashSet<string>(VariantRows(row.Package)
                        .Where(child=>child.Selected).Select(child=>child.Path),StringComparer.OrdinalIgnoreCase),StringComparer.OrdinalIgnoreCase);
            }
        }
        internal Dictionary<string,HashSet<string>> Shortcuts
        {
            get
            {
                return grid.Rows.Cast<DataGridViewRow>().Select(row=>(Row)row.Tag)
                    .Where(row=>(row.Path!=null||row.SingleExecutable!=null)&&row.Shortcut&&row.Selected&&packages[row.Package].Selected)
                    .GroupBy(row=>row.Package,StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group=>group.Key,group=>new HashSet<string>(group.Select(row=>row.Path??row.SingleExecutable),StringComparer.OrdinalIgnoreCase),StringComparer.OrdinalIgnoreCase);
            }
        }
        private static void SetSelected(DataGridViewRow rendered, bool selected)
        {
            var row = (Row)rendered.Tag;
            row.Selected = selected;
            row.Shortcut = selected && (row.Path != null || row.SingleExecutable != null);
            rendered.Cells[0].Value = selected;
            rendered.Cells[3].Value = row.Shortcut;
        }

        private void Toggle(int index,int column)
        {
            if(index<0||column<0||!Enabled)return;
            var row=(Row)grid.Rows[index].Tag;
            if(row==null)return;
            if(row.Path==null&&column==1&&row.HasVariants)
            {
                row.Expanded=!row.Expanded;
                grid.CurrentCell=grid.Rows[index].Cells[1];
                grid.Rows[index].Cells[1].Value=(row.Expanded?"▾  ":"▸  ")+row.Package;
                foreach(DataGridViewRow variant in grid.Rows)
                {
                    var child=(Row)variant.Tag;
                    if(child.Path!=null&&child.Package==row.Package)variant.Visible=row.Expanded;
                }
                Fit();
            }
            else if(row.Path==null&&(column==0||column==1)&&(row.Ready||row.CanDownload))
            {
                SetSelected(grid.Rows[index], !row.Selected);
                if (row.HasVariants)
                    foreach (DataGridViewRow rendered in grid.Rows)
                    {
                        var child = (Row)rendered.Tag;
                        if (child.Path != null && child.Package == row.Package) SetSelected(rendered, row.Selected);
                    }
            }
            else if((column==0||column==1)&&row.Path!=null)
            {
                SetSelected(grid.Rows[index], !row.Selected);
                var parent = packages[row.Package];
                parent.Selected = VariantRows(row.Package).Any(child=>child.Selected);
                foreach (DataGridViewRow rendered in grid.Rows)
                    if (ReferenceEquals(rendered.Tag, parent)) rendered.Cells[0].Value = parent.Selected;
            }
            else if(column==3&&(row.Path!=null||row.SingleExecutable!=null)&&row.Selected&&packages[row.Package].Selected)
            {
                row.Shortcut=!row.Shortcut;
                grid.Rows[index].Cells[3].Value=row.Shortcut;
            }
            else return;
            grid.Invalidate();
            var changed=SelectionChanged;if(changed!=null)changed(this,EventArgs.Empty);
        }
        private void StyleStatus(DataGridViewRow rendered, Row row)
        {
            TableRowStatus.Apply(rendered, 2, colors, row.Damaged || row.Unavailable || (!row.Ready && !row.CanDownload) ? RowStatusTone.Unavailable :
                row.Ready && !row.CanDownload ? RowStatusTone.Ready : RowStatusTone.Neutral);
        }

        private void PaintCheck(object sender,DataGridViewCellPaintingEventArgs e)
        {
            if(e.RowIndex<0||e.ColumnIndex!=0&&e.ColumnIndex!=3)return;
            var row=(Row)grid.Rows[e.RowIndex].Tag;
            if(row==null)return;
            e.Paint(e.CellBounds,DataGridViewPaintParts.Background|DataGridViewPaintParts.SelectionBackground);
            bool shown=e.ColumnIndex==0?(row.CanDownload||row.Ready):row.Path!=null||row.SingleExecutable!=null;
            if(shown)
            {
                bool enabled=e.ColumnIndex!=3||row.Selected&&packages[row.Package].Selected;
                bool chosen=e.ColumnIndex==0?row.Selected:row.Shortcut&&enabled;
                if (enabled)
                    ChoiceMark.DrawCell(e.Graphics, e.CellBounds, colors, chosen);
                else
                    ChoiceMark.DrawDash(e.Graphics, e.CellBounds, grid.Font, colors.Muted);
            }
            else if (e.ColumnIndex == 0)
                ChoiceMark.DrawUnavailable(e.Graphics, e.CellBounds, colors);
            e.Paint(e.CellBounds,DataGridViewPaintParts.Border);
            e.Handled=true;
        }
    }
}
