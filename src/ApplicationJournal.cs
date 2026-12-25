using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Data.SqlClient;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class ApplicationJournal : IDisposable
    {
        private sealed class Entry
        {
            internal string Path, Line;
        }

        private static ApplicationJournal current;
        private static readonly AsyncLocal<string> Operation = new AsyncLocal<string>();
        private readonly ConcurrentQueue<Entry> entries = new ConcurrentQueue<Entry>();
        private readonly object disk = new object(), capture = new object();
        private readonly JournalRecovery recovery;
        private readonly System.Collections.Generic.List<Entry> retry = new System.Collections.Generic.List<Entry>();
        private bool closing;
        private readonly System.Threading.Timer writer;
        private readonly int pid;
        private readonly string session;
        private int sequence;
        private volatile string storageError;
        private bool disposed;

        internal static string Root { get { return Path.Combine(ApplicationStorage.DirectoryPath, "logs"); } }
        internal static string InstallerFolder(string category)
        { return Path.Combine(Root, "Installers", category, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); }
        internal string DirectoryPath { get; private set; }
        internal static ApplicationJournal Current { get { return current; } }

        private static readonly Regex Credentials = new Regex(@"(?i)(?:\b(?:password|passwd|pwd|token|secret|authorization|connectionstring|api[_-]?key|product[_-]?key)\b\s*[:=]|(?:пароль|токен|секрет|строка подключения)\s*[:=]|\bBearer\s+|\b[A-Z0-9]{5}(?:-[A-Z0-9]{5}){4}\b)", RegexOptions.CultureInvariant);
        private static readonly Regex Url = new Regex(@"(?i)\b(?:https?|ftp)://[^\s<>""']+", RegexOptions.CultureInvariant);
        private static readonly char[] InvalidFileNameCharacters = Path.GetInvalidFileNameChars();

        internal static string SafeText(string text)
        {
            if (String.IsNullOrEmpty(text)) return String.Empty;
            if (Credentials.IsMatch(text)) return "Строка скрыта: содержит данные доступа.";
            return Url.Replace(text, match =>
            {
                Uri uri;
                return Uri.TryCreate(match.Value, UriKind.Absolute, out uri) ? uri.Scheme + "://" + uri.Host + "/…" : "[URL]";
            }).Replace('\r', ' ').Replace('\n', ' ').Replace('\0', ' ');
        }

        internal static ApplicationJournal Start(string role, string directory = null)
        {
            var journal = new ApplicationJournal(role, directory ?? Root);
            current = journal;
            return journal;
        }

        private ApplicationJournal(string role, string directory)
        {
            DirectoryPath = directory;
            using (var process = Process.GetCurrentProcess()) pid = process.Id;
            session = DateTime.Now.ToString("HH-mm-ss-fff", CultureInfo.InvariantCulture) + "-" + pid + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            recovery = new JournalRecovery(directory,session);
            writer = new System.Threading.Timer(delegate { Flush(); }, null, 250, 500);
            Record("Программа", "app.start", "Запуск Менеджера Барс. Режим: " + role + ".",
                "version=" + typeof(ApplicationJournal).Assembly.GetName().Version + " | os=" + Environment.OSVersion.Version + " | bits=" + (IntPtr.Size * 8));
        }

        internal string FileFor(string module, bool debug, DateTime day)
        {
            string date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (String.IsNullOrEmpty(module))
                return Path.Combine(DirectoryPath, debug ? "Debug" : "Общий", date, (debug ? "Debug-" : "Барс-") + session + (debug ? ".log" : ".txt"));
            string safe = String.Concat(module.Take(96).Select(character => InvalidFileNameCharacters.Contains(character) ? '_' : character)).Trim(' ', '.');
            if (safe.Length == 0) safe = "Программа";
            return Path.Combine(DirectoryPath, "Журналы", safe, date, session + (debug ? "-debug.log" : ".txt"));
        }

        internal static void Event(string module, string code, string message, string detail = null)
        {
            var journal = current;
            if (journal != null) journal.Record(module, code, message, detail);
        }

        internal static IDisposable BeginClick(ButtonBase button)
        {
            if (current == null) return null;
            var scope = new ClickScope();
            JournalUiEvents.ButtonClicked(button);
            return scope;
        }

        private sealed class ClickScope : IDisposable
        {
            private readonly string previous = Operation.Value;
            internal ClickScope() { Operation.Value = Guid.NewGuid().ToString("N").Substring(0, 12); }
            public void Dispose() { Operation.Value = previous; }
        }

        internal static void Failure(string module, string code, Exception error, string action = null)
        {
            if (current == null || error == null) return;
            var native = error.GetBaseException() as Win32Exception;
            string details = "type=" + error.GetType().FullName + " | HRESULT=0x" + error.HResult.ToString("X8");
            if (native != null) details += " | Win32=" + native.NativeErrorCode + " | " + new Win32Exception(native.NativeErrorCode).Message;
            Exception inner = error;
            while (inner.InnerException != null)
            {
                inner=inner.InnerException;
                details += " | cause=" + inner.GetType().FullName + " | HRESULT=0x" + inner.HResult.ToString("X8");
                if (inner is Win32Exception && inner!=native) details += " | Win32=" + ((Win32Exception)inner).NativeErrorCode;
                if (inner is SqlException) details += " | SQL Server=" + ((SqlException)inner).Number;
            }
            var sql = error as SqlException;
            if (sql != null) details += " | SQL Server=" + sql.Number + " | state=" + sql.State + " | severity=" + sql.Class;
            details += " | message=" + SafeText(error.Message) + " | stack=" + new StackTrace(error, false);
            string outcome = error is OperationCanceledException ? "Операция отменена." : "Операция завершилась ошибкой.";
            Event(module, code, action == null ? outcome : "«" + action + "». " + outcome, details);
        }

        internal static void Result(string module, string code, int exitCode, string operation)
        {
            Event(module, code, operation + (exitCode == 0 ? " · Завершено." : exitCode == 1602 || exitCode == 1223 ? " · Отменено." : exitCode == 3010 || exitCode == 1641 ? " · Требуется перезагрузка." : " · Получен ненулевой код завершения. Подробности в техническом журнале."),
                "exit=" + exitCode + " | hex=0x" + exitCode.ToString("X8") +
                (exitCode == 0 ? " | Успешное завершение" : exitCode == 1602 || exitCode == 1223 ? " | Отменено" :
                 exitCode == 3010 ? " | Требуется перезагрузка" : exitCode == 1641 ? " | Запрошена перезагрузка" : ""));
        }

        private void Record(string module, string code, string message, string detail)
        {
            lock (capture)
            {
                if (closing) return;
                DateTimeOffset now = DateTimeOffset.Now;
                int id = Interlocked.Increment(ref sequence);
                string text = SafeText(message);
                string operation = Operation.Value;
                string reference = "#" + id + (operation == null ? "" : " [" + operation + "]");
                string time = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                string line = time + "  " + text;
                string debug = now.ToString("O", CultureInfo.InvariantCulture) + " | pid=" + pid + " | thread=" +
                    Thread.CurrentThread.ManagedThreadId + " | " + reference + " | " + module + " | " + code + " | " + text;
                if (!String.IsNullOrEmpty(detail)) debug += " | " + SafeText(detail);
                if (!String.IsNullOrEmpty(text)) Enqueue(FileFor(null, false, now.Date), time + "  " + module + " — " + text);
                Enqueue(FileFor(null, true, now.Date), debug);
                if (module != "Программа" && !String.IsNullOrEmpty(module))
                {
                    if (!String.IsNullOrEmpty(text)) Enqueue(FileFor(module, false, now.Date), line);
                    Enqueue(FileFor(module, true, now.Date), debug);
                }
            }
        }

        private void Enqueue(string path, string line) { entries.Enqueue(new Entry { Path = path, Line = line }); }

        internal void Flush()
        {
            lock (disk)
            {
                if (disposed || (entries.IsEmpty && retry.Count==0 && !recovery.HasWork)) return;
                using(var mutex = recovery.CreateMutex())
                {
                    bool owns;
                    try { owns = mutex.WaitOne(closing ? 5000 : 0); }
                    catch(AbandonedMutexException) { owns = true; }
                    if (!owns) { storageError="Журнал ожидает записи."; return; }
                    try
                    {
                        var blocked = recovery.Replay();
                        var batch = new System.Collections.Generic.List<Entry>(retry);
                        retry.Clear();
                        Entry item;
                        while (batch.Count < 4096 && entries.TryDequeue(out item)) batch.Add(item);
                        storageError = blocked.Count==0 ? null : "Часть записей ожидает освобождения файла журнала.";
                        foreach (var group in batch.GroupBy(entry=>entry.Path))
                        {
                            byte[] bytes = Encoding.UTF8.GetBytes(String.Join(Environment.NewLine,group.Select(entry=>entry.Line))+Environment.NewLine);
                            try
                            {
                                if (blocked.Contains(group.Key) || blocked.Contains("*")) { recovery.Save(group.Key,bytes); continue; }
                                try
                                {
                                    Directory.CreateDirectory(Path.GetDirectoryName(group.Key));
                                    using(var stream=new FileStream(group.Key,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read))
                                    {
                                        long end = stream.Seek(0,SeekOrigin.End);
                                        try
                                        {
                                            if(end==0) stream.Write(new byte[]{0xef,0xbb,0xbf},0,3);
                                            stream.Write(bytes,0,bytes.Length);
                                            stream.Flush();
                                        }
                                        catch(IOException) { stream.SetLength(end); throw; }
                                    }
                                }
                                catch(Exception error)
                                {
                                    if(!JournalRecovery.StorageFailure(error)) throw;
                                    recovery.Save(group.Key,bytes);
                                    storageError="Записи сохранены во временной очереди журнала.";
                                }
                            }
                            catch(Exception error)
                            {
                                if(!JournalRecovery.StorageFailure(error)) throw;
                                retry.AddRange(group);
                                storageError="Не удалось записать журнал: "+SafeText(error.Message);
                            }
                        }
                    }
                    catch(Exception error)
                    {
                        if(!JournalRecovery.StorageFailure(error)) throw;
                        storageError="Не удалось записать журнал: "+SafeText(error.Message);
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
        }

        internal string StorageMessage { get { return storageError; } }

        internal void DiagnosticLine(DateTime now, string line)
        {
            lock(capture)
            {
                if(closing) return;
                string path=Path.Combine(DirectoryPath,"Debug","Диагностика служб",now.ToString("yyyy-MM-dd"),session+".log");
                Enqueue(path,line);
            }
        }

        internal string Read(string module, bool debug, out string file, bool writePending = true)
        {
            if (writePending) Flush();
            file = FileFor(module, debug, DateTime.Now);
            return ReadFile(file);
        }

        internal string ReadFile(string file)
        {
            string warning = storageError;
            if (!File.Exists(file)) return warning ?? "Событий пока нет.";
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length > 256 * 1024)
                {
                    stream.Seek(-256 * 1024, SeekOrigin.End);
                    int value;
                    long tail = stream.Position;
                    while ((value = stream.ReadByte()) != -1 && value != '\n') { }
                    if (stream.Position == stream.Length)
                    {
                        stream.Position = tail;
                        while ((value = stream.ReadByte()) >= 0 && (value & 0xC0) == 0x80) { }
                        if (value >= 0) stream.Position--;
                    }
                }
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    return warning == null ? reader.ReadToEnd() : warning + Environment.NewLine + reader.ReadToEnd();
            }
        }

        internal static async Task OpenLogAsync(Form owner, string module, bool debug, string visibleSnapshot = null)
        {
            var journal = current;
            if (journal == null) return;
            try
            {
                string path = await Task.Run(() => journal.PrepareOpenFile(module, debug, visibleSnapshot)).ConfigureAwait(false);
                if (owner.IsDisposed) return;
                using (Process.Start(new ProcessStartInfo("notepad.exe", LibraryPlan.Quote(path)) { UseShellExecute = false })) { }
            }
            catch (Exception error)
            {
                Failure(module, "journal.open.failure", error);
                if (owner.IsDisposed || !owner.IsHandleCreated) return;
                try
                {
                    owner.BeginInvoke((MethodInvoker)delegate
                    {
                        if (!owner.IsDisposed)
                            BrandMessageBox.Show(owner, "Не удалось открыть журнал. " + SafeText(error.Message), "Журнал Барса");
                    });
                }
                catch (InvalidOperationException) { }
            }
        }

        private string PrepareOpenFile(string module, bool debug, string visibleSnapshot)
        {
            lock (disk)
            {
                Flush();
                string path = FileFor(module, debug, DateTime.Now);
                if (visibleSnapshot != null)
                {
                    path = Path.Combine(Path.GetDirectoryName(path), session + "-сводка.txt");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temporary, visibleSnapshot, new UTF8Encoding(true));
                        if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
                if (!File.Exists(path))
                {
                    if (storageError != null) throw new IOException(storageError);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
                        if (stream.Length == 0)
                            using (var writer = new StreamWriter(stream, new UTF8Encoding(true))) writer.WriteLine("Событий пока нет.");
                }
                return path;
            }
        }

        public void Dispose()
        {
            writer.Dispose();
            lock (disk)
            {
                if (disposed) return;
                lock (capture) closing=true;
                int previous;
                do
                {
                    previous=entries.Count+retry.Count;
                    Flush();
                } while ((!entries.IsEmpty || retry.Count>0) && entries.Count+retry.Count<previous);
                if (!entries.IsEmpty || retry.Count>0) throw new IOException(storageError ?? "Не удалось сохранить очередь журнала.");
                disposed = true;
            }
            if (current == this) current = null;
        }
    }

    internal sealed class JournalUiEvents : IMessageFilter, IDisposable
    {
        private readonly ConditionalWeakTable<Control, object> attached = new ConditionalWeakTable<Control, object>();
        private readonly object marker = new object();

        internal JournalUiEvents()
        {
            Application.Idle += OnIdle;
            Application.AddMessageFilter(this);
        }

        internal static string Module(Form form)
        {
            if (form == null) return "Программа";
            if (form is ManagerHub) return "Лаунчер";
            if (form is MonitorWindow) return "Мониторинг служб";
            if (form is MainForm) return "Менеджер служб";
            if (form is ServiceProbeForm) return "Проверка отклика службы";
            if (form is SqlModuleForm) return "SQL Server и SSMS";
            if (form is LibraryManagerForm) return "Менеджер библиотек";
            if (form is BarsProgramsForm) return "Программы Барс";
            if (form is BarsServicesForm) return "Службы и агенты Барс";
            if (form is SqlBackupEditor) return "Бэкап базы данных";
            if (form is ManagerModuleForm) return ApplicationJournal.SafeText(form.Text);
            return form.Owner == null ? "Диалоги" : Module(form.Owner);
        }

        private void OnIdle(object sender, EventArgs args)
        { foreach (Form form in Application.OpenForms) Attach(form); }

        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg == 0x0201 || message.Msg == 0x0100 || message.Msg == 0x0246)
            {
                var control = Control.FromChildHandle(message.HWnd);
                if (control != null) Attach(control.FindForm());
            }
            return false;
        }

        internal void Attach(Control control)
        {
            object ignored;
            if (control == null || control.IsDisposed || attached.TryGetValue(control, out ignored)) return;
            attached.Add(control, marker);
            var form = control as Form;
            if (form != null)
            {
                ApplicationJournal.Event(Module(form), "ui.window.open", "Открыто окно.", "form=" + form.GetType().Name);
                form.FormClosed += (sender, args) => ApplicationJournal.Event(Module(form), "ui.window.close", "Окно закрыто.", "form=" + form.GetType().Name + " | reason=" + args.CloseReason);
            }
            var button = control as ButtonBase;
            if (button != null && !(button is BrandButton)) button.Click += delegate { ButtonClicked(button); };
            var choices = control as ComboBox;
            if (choices != null)
                choices.SelectionChangeCommitted += delegate { ApplicationJournal.Event(Module(choices.FindForm()), "ui.selection", "Изменён выбор в списке.", "control=" + choices.Name + " | index=" + choices.SelectedIndex); };
            var grid = control as DataGridView;
            if (grid != null)
                grid.CellClick += (sender, args) => ApplicationJournal.Event(Module(grid.FindForm()), "ui.table.click", "Нажата строка или заголовок таблицы.", "row=" + args.RowIndex + " | column=" + args.ColumnIndex);
            control.ControlAdded += (sender, args) => Attach(args.Control);
            control.ContextMenuStripChanged += delegate { Attach(control.ContextMenuStrip); };
            if (control.ContextMenuStrip != null) Attach(control.ContextMenuStrip);
            var menu = control as ToolStrip;
            if (menu != null)
                menu.ItemClicked += (sender, args) => ApplicationJournal.Event(Module(menu.FindForm()), "ui.menu", "Выбрана команда «" + args.ClickedItem.Text + "».");
            foreach (Control child in control.Controls) Attach(child);
        }

        internal static void ButtonClicked(ButtonBase button)
        {
            string caption = String.IsNullOrWhiteSpace(button.Text) ? button.AccessibleName : button.Text;
            var owner = button.FindForm();
            var check = button as CheckBox;
            ApplicationJournal.Event(Module(owner), "ui.button", check == null
                ? "Нажата кнопка «" + (caption ?? "Без подписи") + "»."
                : "Флажок «" + (caption ?? "Без подписи") + "»: " + (check.CheckState == CheckState.Checked ? "включён." :
                    check.CheckState == CheckState.Unchecked ? "выключен." : "частично выбран."),
                "form=" + (owner == null ? "" : owner.GetType().Name) + " | control=" + button.GetType().Name + " | name=" + button.Name +
                (check == null ? "" : " | state=" + check.CheckState));
        }

        public void Dispose()
        {
            Application.Idle -= OnIdle;
            Application.RemoveMessageFilter(this);
        }
    }
}
