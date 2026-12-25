using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class BrandPathDialog : ManagerModuleForm, IMessageFilter
    {
        private const string ReadingFolderStatus = "Читаем папку…";
        private readonly BrandTextBox path=new BrandTextBox{Dock=DockStyle.Fill,KeepCaretOnFocus=true};
        private readonly BrandTextBox name=new BrandTextBox{Dock=DockStyle.Fill};
        private readonly ServiceGrid grid=new ServiceGrid();
        private readonly Label status;
        private readonly bool folders, save, create;
        private readonly string[] patterns;
        private readonly string extension;
        private string directory;
        private readonly string suggestedFolder;
        private readonly string historyFile;
        private int addressRevision, readingRevision;

        internal static string HistoryFile(string title, bool folders, bool save)
        {
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                string key = (folders ? "folder:" : save ? "save:" : "open:") + title;
                string id = BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).Replace("-", "");
                return Path.Combine(ApplicationStorage.DirectoryPath, "picker-history", id + ".txt");
            }
        }

        internal static string RememberedDirectory(string history)
        {
            try
            {
                if (!File.Exists(history)) return null;
                string saved = File.ReadAllText(history);
                if (Path.IsPathRooted(saved) && Directory.Exists(WindowsFilePath.ForIo(saved))) return saved;
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException ||
                      e is NotSupportedException || e is System.Security.SecurityException)) throw;
            }
            return null;
        }

        internal static void RememberDirectory(string history, string folder)
        {
            if (String.IsNullOrEmpty(folder)) return;
            try
            {
                if (!Directory.Exists(WindowsFilePath.ForIo(folder))) return;
                Directory.CreateDirectory(Path.GetDirectoryName(history));
                File.WriteAllText(history, folder);
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException ||
                      e is NotSupportedException || e is System.Security.SecurityException)) throw;
                ApplicationJournal.Event("Выбор папки", "picker.history.error", "Не удалось запомнить папку.", e.GetType().Name);
            }
        }
        private bool folderSelectionExplicit;
        private readonly List<string> history=new List<string>();
        private int historyIndex=-1;
        private int navigationRequest;
        private bool readingFolder;
        private string addressBeingReplaced;
        private HashSet<string> folderPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Button acceptPath, makeFolder;

        private void SetReading(bool reading)
        {
            if (reading) readingRevision = addressRevision;
            readingFolder = reading;
            UpdateAcceptButton();
            if (!makeFolder.IsDisposed) makeFolder.Enabled = !reading;
        }

        private void UpdateAcceptButton()
        {
            acceptPath.Enabled = !readingFolder || CanAcceptTypedFolder();
        }

        private bool CanAcceptTypedFolder()
        {
            if (!folders) return false;
            string address = path.Text.Trim();
            bool absolute = address.StartsWith(@"\\", StringComparison.Ordinal) ||
                (address.Length >= 3 && address[1] == ':' && (address[2] == '\\' || address[2] == '/'));
            return absolute && (addressRevision != readingRevision || !String.Equals(address, directory, StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(address, addressBeingReplaced, StringComparison.OrdinalIgnoreCase));
        }
        private string lastTapPath;
        private long lastTapTime;
        internal string SelectedPath {get;private set;}
        internal BrandPathDialog(string title,string start,string file,string filter,string defaultExtension,bool folders,bool save,bool create,bool suggestNewFolder=false,string historyScope=null)
            :base(title,new Size(670,500))
        {
            this.folders=folders;this.save=save;this.create=create;
            extension=defaultExtension;
            string[] filters=(filter??"").Split('|');
            patterns=filters.Length>1?filters.Where((value,index)=>index%2==1).SelectMany(value=>value.Split(';')).ToArray():new[]{"*"};
            historyFile = HistoryFile((historyScope ?? "direct") + "|" + title, folders, save);
            directory = suggestNewFolder ? BundleFolders.PickerStart(start) : BundleFolders.ExecutableDirectory;
            string previousHistory = HistoryFile(title, folders, save);
            FormClosed += delegate
            {
                if (DialogResult == DialogResult.OK && !String.IsNullOrEmpty(SelectedPath))
                    RememberDirectory(historyFile, folders ? SelectedPath : Path.GetDirectoryName(SelectedPath));

            };
            if (folders && suggestNewFolder && !String.IsNullOrWhiteSpace(start))
            {
                string proposed = Path.GetFullPath(start);
                string proposedIo = WindowsFilePath.ForIo(proposed);
                if (!Directory.Exists(proposedIo) && !File.Exists(proposedIo)) suggestedFolder = proposed;
            }
            ClientSize=new Size(670,500);MinimumSize=new Size(450,360);
            Root.RowStyles[0].Height=58;HideThemeSelector();
            var body=new BufferedLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Margin=Padding.Empty};
            foreach(int height in new[]{44,0,folders?0:38,28,50})
                body.RowStyles.Add(height==0?new RowStyle(folders&&body.RowStyles.Count==2?SizeType.Absolute:SizeType.Percent,folders&&body.RowStyles.Count==2?0:100):new RowStyle(SizeType.Absolute,height));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            var nav=new BufferedLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=new Padding(0,0,0,8)};
            nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,96));
            nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,96));
            nav.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            path.AccessibleName="Путь к папке";path.Margin=new Padding(0,0,10,0);
            path.Dock=DockStyle.None;path.Anchor=AnchorStyles.Left|AnchorStyles.Right;
            var pathFrame=new PathFieldFrame(path);nav.Controls.Add(pathFrame,0,0);
            nav.Layout+=delegate{int height=PathFieldMetrics.Measure(path).Height;if(pathFrame.Height!=height)pathFrame.Height=height;};
            var up=Button("Выше",false);up.Click+=delegate{if(String.IsNullOrEmpty(directory))return;if (IsSuggestedFolder(path.Text)) { Navigate(directory); return; } var parent=Directory.GetParent(directory);if(parent==null)ShowDrives();else Navigate(parent.FullName);};
            var go=Button("Перейти",false);go.Click+=delegate{NavigateFromControls();};
            nav.Controls.Add(up,1,0);nav.Controls.Add(go,2,0);
            path.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Navigate(path.Text.Trim());}};
            body.Controls.Add(nav,0,0);
            grid.BorderStyle=BorderStyle.None;grid.ScrollBars=ScrollBars.None;grid.RowHeadersVisible=false;
            grid.CellBorderStyle=DataGridViewCellBorderStyle.Single;grid.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single;grid.ReadOnly=true;grid.MultiSelect=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=false;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;grid.RowTemplate.Height=30;grid.TouchScrollingEnabled=true;
            grid.Columns.Add("name","Имя");
            grid.Columns[0].SortMode=DataGridViewColumnSortMode.NotSortable;
            var scroll=new LibraryGridScrollBar{Dock=DockStyle.Right,Width=14,AlignToRows=true,UseCardBackground=true,LimitTrackToWholeRows=true};
            var card=new Card{Dock=DockStyle.Fill,Padding=new Padding(10),Margin=new Padding(0,0,0,8)};
            grid.Dock=DockStyle.Fill;card.Controls.Add(grid);card.Controls.Add(scroll);scroll.Bind(grid);
            body.Controls.Add(card,0,1);
            grid.SelectionChanged+=delegate
            {
                if(folders || readingFolder)return;
                string item=SelectedRowPath;
                if(item!=null&&!IsFolderRow(item))name.Text=Path.GetFileName(item);
                else if(!save&&IsFolderRow(item))name.Clear();
            };
            grid.CellMouseDown += delegate(object sender, DataGridViewCellMouseEventArgs e)
            {
                if (e.RowIndex >= 0 && e.Button == MouseButtons.Left) folderSelectionExplicit = true;
            };
            grid.TouchCellTapped+=OnTouchCellTapped;
            grid.TouchTapInterrupted+=delegate{lastTapPath=null;};
            grid.CellDoubleClick+=delegate(object sender,DataGridViewCellEventArgs e){if(e.RowIndex>=0)OpenRow(grid.Rows[e.RowIndex].Tag as string);};
            grid.KeyDown+=delegate(object sender,KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down || e.KeyCode == Keys.Home ||
                    e.KeyCode == Keys.End || e.KeyCode == Keys.PageUp || e.KeyCode == Keys.PageDown)
                    folderSelectionExplicit = true;
                if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;OpenRow(SelectedRowPath);}
            };
            if(!folders)
            {
                name.Text=file??"";name.AccessibleName="Имя файла";name.Margin=new Padding(0,0,0,4);
                body.Controls.Add(new PathFieldFrame(name),0,2);
            }
            status=Label("",true);body.Controls.Add(status,0,3);
            var footer=new BufferedLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty};
            var cancel=Button("Отмена",false);cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;
            var accept=Button(save?"Сохранить":folders?"Выбрать папку":"Открыть",true);accept.Click+=delegate{AcceptPath();};AcceptButton=accept;
            var make=Button("Новая папка",false);make.Click+=delegate{CreateFolder();};
            ModuleNavigation.StandardFooter(footer,create ? new[] { make, accept, cancel } : new[] { accept, cancel });
            acceptPath=accept;makeFolder=make;
            if(!create)make.Dispose();
            body.Controls.Add(footer,0,4);Root.Controls.Add(body,0,1);
            path.Text = suggestedFolder ?? directory;
            path.TextChanged += delegate { addressRevision++; UpdateAcceptButton(); };
            Shown+=async delegate
            {
                Application.AddMessageFilter(this);
                if (!suggestNewFolder)
                {
                    int request = navigationRequest, edit = addressRevision;
                    SetReading(true);
                    string remembered = await System.Threading.Tasks.Task.Run(() =>
                        RememberedDirectory(File.Exists(historyFile) ? historyFile : previousHistory) ?? BundleFolders.PickerStart(start));
                    if (IsDisposed || !Visible || navigationRequest != request) return;
                    if (edit == addressRevision && remembered != null) path.Text = directory = remembered;
                    else if (edit != addressRevision) { SetReading(false); return; }
                }
                Navigate(directory, initialFile: file, shownPath: suggestedFolder);
            };
            SetTheme(Colors.Dark,false);
            {scroll.Palette=Colors;scroll.BackColor=Colors.Surface;}
        }
        protected override void OnThemeChanged()
        {
            base.OnThemeChanged();
            if(grid==null)return;
            grid.EnableHeadersVisualStyles=false;
            grid.BackgroundColor=grid.DefaultCellStyle.BackColor=Colors.Surface;
            grid.DefaultCellStyle.ForeColor=Colors.Text;grid.DefaultCellStyle.SelectionBackColor=Colors.RowSelection;
            grid.DefaultCellStyle.SelectionForeColor=Colors.Text;grid.GridColor=Colors.Border;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Colors.SurfaceAlt;grid.ColumnHeadersDefaultCellStyle.ForeColor=Colors.Text;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=Colors.SurfaceAlt;grid.ColumnHeadersDefaultCellStyle.SelectionForeColor=Colors.Text;
            if(grid.Parent!=null)foreach(var scroll in grid.Parent.Controls.OfType<LibraryGridScrollBar>()){scroll.Palette=Colors;scroll.BackColor=Colors.Surface;}
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)Application.RemoveMessageFilter(this);
            base.Dispose(disposing);
        }

        bool IMessageFilter.PreFilterMessage(ref Message message)
        {
            const int xButtonUp=0x020C;
            if(message.Msg!=xButtonUp||!Visible||!Enabled)return false;
            var control=Control.FromChildHandle(message.HWnd);
            if(control==null||control.FindForm()!=this)return false;
            int button=(int)((message.WParam.ToInt64()>>16)&0xFFFF);
            if(button!=1&&button!=2)return false;
            MoveHistory(button==1?-1:1);
            return true;
        }

        private void MoveHistory(int offset)
        {
            int target=historyIndex+offset;
            if(target<0||target>=history.Count)return;
            string address=history[target];
            if(address==null) { ShowDrives(false); historyIndex=target; }
            else Navigate(address, historyTarget: target);
        }

        private void Remember(string address)
        {
            if(historyIndex>=0&&String.Equals(history[historyIndex],address,StringComparison.OrdinalIgnoreCase))return;
            history.RemoveRange(historyIndex+1,history.Count-historyIndex-1);
            history.Add(address);
            historyIndex=history.Count-1;
        }

        private void OnTouchCellTapped(object sender,DataGridViewCellEventArgs e)
        {
            string item=grid.Rows[e.RowIndex].Tag as string;
            folderSelectionExplicit = true;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            double elapsed=(now-lastTapTime)*1000.0/System.Diagnostics.Stopwatch.Frequency;
            if(item!=null&&String.Equals(item,lastTapPath,StringComparison.OrdinalIgnoreCase)&&elapsed<=SystemInformation.DoubleClickTime)
            {
                lastTapPath=null;
                OpenRow(item);
                return;
            }
            lastTapPath=item;
            lastTapTime=now;
        }

        private void ShowDrives(bool remember=true)
        {
            navigationRequest++;
            SetReading(false);
            using (grid.BatchUpdate())
            {
                grid.Rows.Clear();
                foreach(string root in Directory.GetLogicalDrives())grid.Rows[grid.Rows.Add(root)].Tag=root;
                grid.ClearSelection();
                folderPaths.Clear();
                directory=null;path.Clear();lastTapPath=null;
            }
            if(remember)Remember(null);
            status.Text="Выбери диск.";
        }
        private void Navigate(string value, int historyTarget = -1, string initialFile = null, string shownPath = null)
        {
            int request = ++navigationRequest;
            if (!Path.IsPathRooted(value))
            {
                SetReading(false);
                status.Text = "Укажи полный путь к папке.";
                return;
            }
            int revision = addressRevision;
            string addressBeforeRead = path.Text;
            string nameBeforeRead = name.Text;
            string currentAddress = addressBeforeRead.Trim();
            addressBeingReplaced = String.Equals(value, currentAddress, StringComparison.OrdinalIgnoreCase) ? null : currentAddress;
            SetReading(true);
            status.Text = ReadingFolderStatus;
            System.Threading.Tasks.Task.Run(() =>
            {
                string next = null, failure = null;
                string[] dirs = null, files = null;
                try
                {
                    next = Path.GetFullPath(value);
                    dirs = WindowsFilePath.Directories(next).OrderBy(item => item, StringComparer.CurrentCultureIgnoreCase).ToArray();
                    files = folders ? new string[0] : patterns.SelectMany(pattern => WindowsFilePath.Files(next, pattern))
                        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(item => item, StringComparer.CurrentCultureIgnoreCase).ToArray();
                }
                catch (Exception error) { failure = OperationMessage.FinishSentence(error.Message); }

                if (!IsHandleCreated || IsDisposed) return;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (request != navigationRequest || IsDisposed || !Visible) return;
                        if (failure != null)
                        {
                            if (status.Text == ReadingFolderStatus) status.Text = failure;
                            SetReading(false);
                            return;
                        }
                        bool addressUnchanged = addressRevision == revision && path.Text == addressBeforeRead;
                        directory = next;
                        if (addressUnchanged) path.Text = shownPath ?? next;
                        if (historyTarget >= 0) historyIndex = historyTarget;
                        else Remember(next);
                        folderPaths = new HashSet<string>(dirs, StringComparer.OrdinalIgnoreCase);
                        var rows = new List<DataGridViewRow>(dirs.Length + files.Length);
                        foreach (string item in dirs) rows.Add(PathRow(item, true));
                        foreach (string item in files) rows.Add(PathRow(item, false));
                        using (grid.BatchUpdate())
                        {
                            grid.Rows.Clear();
                            if (rows.Count > 0) grid.Rows.AddRange(rows.ToArray());
                            grid.ClearSelection();
                            folderSelectionExplicit = false;
                            if (!folders && name.Text == nameBeforeRead && (!save || initialFile != null))
                                name.Text = initialFile ?? "";
                            lastTapPath = null;
                        }
                        if (status.Text == ReadingFolderStatus)
                            status.Text = shownPath != null && addressUnchanged ? "Папка будет создана при установке." : "";
                        SetReading(false);
                    });
                }
                catch (InvalidOperationException) { } // The dialog closed before dispatch.
            });
        }

        private string SelectedRowPath
        {
            get { return grid.SelectedRows.Count==1?grid.SelectedRows[0].Tag as string:null; }
        }

        private DataGridViewRow PathRow(string item, bool isFolder)
        {
            var row = (DataGridViewRow)grid.RowTemplate.Clone();
            row.CreateCells(grid, (isFolder ? "▸  " : "") + Path.GetFileName(item));
            row.Tag = item;
            return row;
        }

        private bool IsFolderRow(string item)
        {
            return item != null && (directory == null || folders || folderPaths.Contains(item));
        }

        private bool IsSuggestedFolder(string value)
        {
            return suggestedFolder != null && String.Equals(suggestedFolder, value, StringComparison.OrdinalIgnoreCase);
        }

        private void NavigateFromControls()
        {
            string address=path.Text.Trim();
            string selected=SelectedRowPath;
            if((String.Equals(address,directory??"",StringComparison.OrdinalIgnoreCase)||IsSuggestedFolder(address))&&IsFolderRow(selected))
                address=selected;
            Navigate(address);
        }

        private void OpenRow(string item)
        {
            if(IsFolderRow(item))Navigate(item);
            else if(!folders&&item!=null)
            {
                name.Text=Path.GetFileName(item);
                AcceptPath();
            }
        }
        private void AcceptPath()
        {
            if (readingFolder && !CanAcceptTypedFolder()) return;
            try
            {
                if(!folders&&!save&&String.IsNullOrWhiteSpace(name.Text)&&IsFolderRow(SelectedRowPath))
                {
                    NavigateFromControls();
                    return;
                }
                string address = path.Text.Trim();
                bool useSelectedFolder = !readingFolder && (String.Equals(address, directory, StringComparison.OrdinalIgnoreCase) ||
                    IsSuggestedFolder(address) && folderSelectionExplicit) && grid.SelectedRows.Count == 1;
                string value=folders?(useSelectedFolder?grid.SelectedRows[0].Tag as string:address):name.Text.Trim();
                if(String.IsNullOrWhiteSpace(value))throw new IOException("Укажи имя файла или папку.");
                string result=Path.GetFullPath(Path.IsPathRooted(value)?value:Path.Combine(directory??"",value));
                string ioPath=WindowsFilePath.ForIo(result);
                if(folders&&!Directory.Exists(ioPath)&&(!IsSuggestedFolder(result)||File.Exists(ioPath))||!folders&&!save&&!File.Exists(ioPath))throw new IOException("Выбранный путь не найден.");
                if(save)
                {
                    if(!Path.HasExtension(result)&&!String.IsNullOrEmpty(extension))result+="."+extension.TrimStart('.');
                    ioPath=WindowsFilePath.ForIo(result);
                    if(Directory.Exists(ioPath))throw new IOException("Выбранный путь занят папкой. Укажи имя файла.");
                    if(!Directory.Exists(WindowsFilePath.ForIo(Path.GetDirectoryName(result))))throw new IOException("Папка назначения не найдена.");
                    if(File.Exists(ioPath)&&BrandMessageBox.Show(this,"Файл уже существует. Заменить его?",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
                }
                SelectedPath=result;DialogResult=DialogResult.OK;Close();
            }
            catch(Exception ex){status.Text=OperationMessage.FinishSentence(ex.Message);}
        }
        private void CreateFolder()
        {
            if (readingFolder) return;
            try
            {
                if (String.IsNullOrEmpty(directory) || !Directory.Exists(WindowsFilePath.ForIo(directory)))
                    throw new IOException("Сначала открой папку, в которой нужно создать новую.");
                using (var prompt = new NewFolderNameDialog(Colors, Icon, directory))
                {
                    if (ScopedDialogs.Show(this, prompt) == DialogResult.OK)
                        Navigate(prompt.CreatedPath);
                }
            }
            catch(Exception ex){status.Text=OperationMessage.FinishSentence(ex.Message);}
        }
    }

    internal sealed class NewFolderNameDialog : BrandWindow
    {
        internal string CreatedPath { get; private set; }

        internal static string CreateAt(string parent, string name)
        {
            if (String.IsNullOrEmpty(name) || name != name.Trim() || name.EndsWith(".", StringComparison.Ordinal) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\s*\.|$)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new IOException("Введи допустимое имя одной папки.");
            if (!Directory.Exists(WindowsFilePath.ForIo(parent))) throw new DirectoryNotFoundException("Родительская папка больше не доступна.");
            string path = Path.Combine(parent, name);
            string ioPath = WindowsFilePath.ForIo(path);
            if (Directory.Exists(ioPath) || File.Exists(ioPath)) throw new IOException("Такое имя уже занято.");
            Directory.CreateDirectory(ioPath);
            return path;
        }

        internal static string DestinationText(string parent)
        {
            string root = Path.GetPathRoot(parent);
            if (String.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':')
                return "Папка будет создана по пути " + parent + ".";
            string drive = root.Substring(0, 2);
            return String.Equals(root.TrimEnd('\\'), parent.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                ? "Папка будет создана на диске " + root
                : "Папка будет создана на диске " + drive + " в папке " + parent + ".";
        }

        internal NewFolderNameDialog(ThemePalette colors, Icon icon, string parent)
        {
            Text = "Новая папка";
            Icon = icon;
            ClientSize = new Size(470, 168);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            BackColor = colors.Canvas;
            ForeColor = colors.Text;
            NativeWindowTheme.Bind(this, () => colors.Dark);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(22, 12, 22, 14) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            var name = new BrandTextBox { Dock = DockStyle.Fill, Palette = colors, BackColor = colors.SurfaceAlt,
                ForeColor = colors.Text, AccessibleName = "Имя новой папки", MaxLength = 255, Margin = Padding.Empty };
            var caption = new InputCaptionLabel { Text = "Имя новой папки:", Dock = DockStyle.Fill,
                Margin = Padding.Empty, TextAlign = ContentAlignment.TopLeft };
            var status = new FlushLabel { Text = DestinationText(parent), ForeColor = colors.Muted,
                Dock = DockStyle.Fill, Margin = Padding.Empty, SingleLine = true, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(caption, 0, 0);
            layout.Controls.Add(new PathFieldFrame(name), 0, 1);
            layout.Controls.Add(status, 0, 2);
            status.AccessibleDescription = status.Text;
            var destinationTip = new DisabledHoverToolTip { ShowAlways = true };
            destinationTip.SetToolTip(status, status.Text);
            Disposed += delegate { destinationTip.Dispose(); };
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var cancel = new BrandButton { Text = "Отмена", Palette = colors, DialogResult = DialogResult.Cancel };
            var create = new BrandButton { Text = "Создать", Primary = true, Palette = colors, Enabled = false };
            name.TextChanged += delegate { create.Enabled = !String.IsNullOrWhiteSpace(name.Text); };
            create.Click += delegate
            {
                try { CreatedPath = CreateAt(parent, name.Text); DialogResult = DialogResult.OK; Close(); }
                catch (Exception error)
                {
                    if (!(error is IOException) && !(error is UnauthorizedAccessException) && !(error is ArgumentException)) throw;
                    status.Text = error.Message;
                    name.Focus();
                }
            };
            ModuleNavigation.StandardFooter(footer, create, cancel);
            layout.Controls.Add(footer, 0, 3);
            Controls.Add(layout);
            AcceptButton = create;
            CancelButton = cancel;
            Shown += delegate { name.Focus(); };
        }
    }
}
