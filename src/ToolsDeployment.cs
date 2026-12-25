using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ServiceTool
{
    internal sealed class BarsTool
    {
        public string Name, Directory, Executable;
        internal string[] Executables;
    }
    internal sealed class ToolCopyRequest
    {
        public string Source {get;set;}
        public string[] Packages {get;set;}
        public string[] ExcludedDirectories {get;set;}
    }
    internal static class ToolsDeployment
    {
        internal static bool IsDesktopPackage(string package)
        {
            return String.Equals(Path.GetFileName(package), "Резервное копирование БД Барса.zip", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool DeployDesktopPackage(string archive, string desktop, System.Threading.CancellationToken token,
            Action<TransferProgress> report)
        {
            if (!IsDesktopPackage(archive)) throw new InvalidDataException("Пакет не предназначен для распаковки на рабочий стол.");
            token.ThrowIfCancellationRequested();
            SafePath(archive);
            SafePath(desktop);
            string destination = YandexBundleSource.LocalPath(desktop, "/" + Path.GetFileNameWithoutExtension(archive));
            SafePath(destination);
            if (Directory.Exists(destination)) return false;
            Directory.CreateDirectory(desktop);
            PackageZipExtraction.Extract(archive, token, report, destinationParent:desktop, entryEncoding:Encoding.GetEncoding(866));
            return true;
        }

        internal static string ShortcutExecutable(string package)
        {
            if(package.StartsWith("STU-430",StringComparison.OrdinalIgnoreCase))return null;
            var entries=new[]{
                new[]{"TurboWriter","TurboWriter.exe"}, new[]{"WinSCP","WinSCP.exe"},
                new[]{"Termite","Termite.exe"}, new[]{"Fiddler","Fiddler.exe"}, new[]{"R-Tool","R-Tool.exe"}, new[]{"R_Tool","R-Tool.exe"},
                new[]{"mfgtools","MfgTool2.exe"}, new[]{"Piglet","DK-QStart.exe"}, new[]{"fiLinn","cspPanel.exe"}
            };
            return entries.Where(entry=>package.StartsWith(entry[0],StringComparison.OrdinalIgnoreCase))
                .Select(entry=>entry[1]).FirstOrDefault();
        }

        internal static bool MatchesShortcutExecutable(string path, string executable)
        {
            string name = Path.GetFileName(path);
            return String.Equals(name, executable, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(executable, "Termite.exe", StringComparison.OrdinalIgnoreCase) &&
                System.Text.RegularExpressions.Regex.IsMatch(name, @"^Termite[ ._-]+v?\d+(?:\.\d+)*\.exe$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }

        internal static string[] ShortcutCandidates(string root,string executable)
        {
            SafePath(root);
            var pending=new Stack<string>();
            var paths=new List<string>();
            pending.Push(root);
            while(pending.Count!=0)
            {
                string directory=pending.Pop();
                foreach(string child in Directory.EnumerateDirectories(directory))
                    if((File.GetAttributes(child)&FileAttributes.ReparsePoint)==0)pending.Push(child);
                foreach(string file in Directory.EnumerateFiles(directory))
                    if(MatchesShortcutExecutable(file,executable)&&
                        (File.GetAttributes(file)&FileAttributes.ReparsePoint)==0)
                        paths.Add(file.Substring(root.Length+1));
            }
            return paths.OrderBy(path=>path,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        internal static List<BarsTool> Discover(string source,ISet<string> selected=null)
        {
            source = Path.GetFullPath(source); SafePath(source);
            if (!String.Equals(Path.GetFileName(source.TrimEnd('\\')), "_tools", StringComparison.OrdinalIgnoreCase)) throw new IOException("Выбери папку _tools внутри комплекта Менеджер автоматизации Барс");
            var result = new List<BarsTool>();
            string[] prefixes = { "fiLinn", "Piglet", "WinSCP" }, executables = { "cspPanel.exe", "DK-QStart.exe", "WinSCP.exe" };
            for (int i = 0; i < prefixes.Length; i++)
            {
                string prefix = prefixes[i], exe = executables[i];
                string[] matches = System.IO.Directory.GetDirectories(source).Where(d => (selected==null||selected.Contains(Path.GetFileName(d)))&& Path.GetFileName(d).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(d, exe))).ToArray();
                if (selected==null&&matches.Length!=1) throw new IOException("Для " + prefix + " нужна ровно одна папка с " + exe + ". Найдено: " + matches.Length);
                foreach(string match in matches)
                {
                    SafePath(match);SafePath(Path.Combine(match,exe));
                    if(i==0&&!File.Exists(Path.Combine(match,"tftpd32.exe")))throw new FileNotFoundException("В папке fiLinn отсутствует tftpd32.exe");
                    string name=Path.GetFileName(match);
                    result.Add(new BarsTool { Name=matches.Length>1?name:prefix,Directory=name,Executable=exe });
                }
            }
                        if(selected!=null)
            {
                foreach(string name in selected.Where(name=>!result.Any(tool=>String.Equals(tool.Directory,name,StringComparison.OrdinalIgnoreCase))))
                {
                    string folder=YandexBundleSource.LocalPath(source,"/"+name);
                    if(!String.Equals(Path.GetDirectoryName(folder),source.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)||!Directory.Exists(folder))
                        throw new DirectoryNotFoundException("Папка набора не найдена: "+name);
                    SafePath(folder);
                    result.Add(new BarsTool { Name=name,Directory=name });
                }
            }
            return result;
        }
        internal static List<BarsTool> Launchers(string source,ISet<string> selected=null,bool includeDeclared=true)
        {
            var tools=Discover(source,selected);
            var result = tools.Where(tool=>!String.IsNullOrEmpty(tool.Executable)).ToList();
            if(includeDeclared)
            {
                foreach(var tool in tools.Where(tool=>String.IsNullOrEmpty(tool.Executable)))
                {
                    string folder=Path.Combine(source,tool.Directory);
                    string descriptor=Path.Combine(folder,"_shortcut.txt");
                    if(!File.Exists(descriptor))continue;
                    SafePath(descriptor);
                    if(new FileInfo(descriptor).Length>4096)throw new IOException("Слишком длинное описание ярлыка: "+tool.Directory);
                    string relative=File.ReadAllText(descriptor).Trim().Replace('\\','/');
                    string exe=YandexBundleSource.LocalPath(folder,"/"+relative);
                    if(!Path.GetExtension(exe).Equals(".exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(exe))
                        throw new IOException("Файл ярлыка не найден в наборе: "+tool.Directory);
                    SafePath(exe);
                    result.Add(new BarsTool{Name=tool.Name,Directory=tool.Directory,Executable=relative});
                }
            }
            var filinn=result.Where(tool=>tool.Executable.Equals("cspPanel.exe",StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach(var tool in filinn)
                result.Add(new BarsTool {Name=filinn.Length==1?"tftpd32":tool.Directory+" - tftpd32",Directory=tool.Directory,Executable="tftpd32.exe"});
            return result;
        }
        internal static void SafePath(string path)
        {
            for (string current = Path.GetFullPath(path); !String.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
                if (WindowsFilePath.IsReparsePoint(current))
                    throw new IOException("Ссылки и точки подключения не поддерживаются: " + current);
        }
        // Default location shown to the operator; the full path stays editable.
        internal const string DefaultTarget = @"C:\DataKrat\_tools";
        internal static string Target(string drive)
        {
            string full = Path.GetFullPath(drive);
            if (!String.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase) || full.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException("Выбери локальный диск");
            return Path.Combine(full, @"DataKrat\_tools");
        }
        // Validates an operator-chosen absolute path. UNC shares, relative paths and reparse points
        // are refused; the folder name itself is forced to _tools.
        internal static string TargetFolder(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new IOException("Укажи полный путь для распаковки");
            string value = path.Trim().Trim('"');
            // GetFullPath would silently resolve a relative value against the process directory,
            // so the operator's input is rejected unless it already names a drive.
            if (!Path.IsPathRooted(value)) throw new IOException("Укажи полный путь с буквой диска, например C:\\DataKrat\\_tools");
            if(value.Length<3 || value[1]!=':' || (value[2]!='\\'&&value[2]!='/')) throw new IOException("Укажи полный локальный путь с буквой диска");
            string full; try { full = Path.GetFullPath(value); } catch (ArgumentException) { throw new IOException("Некорректный путь"); } catch (NotSupportedException) { throw new IOException("Некорректный путь"); }
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException("Сетевые пути не поддерживаются: выбери локальный диск");
            string root = Path.GetPathRoot(full);
            if (String.IsNullOrEmpty(root) || !String.Equals(Path.GetPathRoot(root), root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Укажи полный путь с буквой диска, например C:\\DataKrat\\_tools");
            if (!Directory.Exists(root)) throw new IOException("Диск " + root + " недоступен");
            full = Path.GetFullPath(full);
            if (!Path.GetFileName(full.TrimEnd('\\')).Equals("_tools", StringComparison.OrdinalIgnoreCase)) full = Path.Combine(full, "_tools");
            return full;
        }
        internal const string ArchiveOriginFile = ".bars-archive-origin";
        internal static string ArchiveOrigin(string directory)
        {
            var marker=new FileInfo(Path.Combine(directory,ArchiveOriginFile));
            if(!marker.Exists||marker.Length>1024||(marker.Attributes&FileAttributes.ReparsePoint)!=0||
                (File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)return null;
            return File.ReadAllText(marker.FullName);
        }

        internal static void Copy(string source, string drive, Action<string> progress, Func<bool> cancelled)
        {
            CopyToTarget(source, Target(drive), progress, cancelled);
        }
        internal static void CopyToTarget(string source, string target, Action<string> progress, Func<bool> cancelled,ISet<string> selected=null,IEnumerable<string> excludedDirectories=null)
        {
            target = Path.GetFullPath(target);
            if (Path.GetFileName(target) != "_tools") throw new IOException("Некорректная целевая папка");
            var tools = Discover(source,selected);
            var excluded=new HashSet<string>((excludedDirectories??Enumerable.Empty<string>()).Select(relative=>YandexBundleSource.LocalPath(source,"/"+relative.Replace((char)92,(char)47))),StringComparer.OrdinalIgnoreCase);
            string sourceRoot=Path.GetFullPath(source);
            foreach(string skip in excluded)
                if(!tools.Any(tool=>skip.StartsWith(Path.Combine(sourceRoot,tool.Directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Исключённая версия находится вне выбранного набора.");
            if (Path.GetFullPath(source).TrimEnd('\\').Equals(target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new IOException("Исходная папка уже находится в выбранном месте");
            string sourceFull=Path.GetFullPath(source).TrimEnd('\\'),targetFull=target.TrimEnd('\\');
            if(sourceFull.StartsWith(targetFull+"\\",StringComparison.OrdinalIgnoreCase)||targetFull.StartsWith(sourceFull+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("Исходная папка и место установки не должны находиться друг внутри друга");
            SafePath(target);
            string parent = Path.GetDirectoryName(target); Directory.CreateDirectory(parent);
            string stage = Path.Combine(parent, ".t" + Guid.NewGuid().ToString("N").Substring(0,8));
            string backup = stage + "-old";
            bool moved = false, published = false;
            try
            {
                Directory.CreateDirectory(stage);
                var replaced = new HashSet<string>(tools.Select(tool=>Path.Combine(target,tool.Directory)),StringComparer.OrdinalIgnoreCase);
                var settings = new List<string[]>();
                foreach (var tool in tools)
                {
                    string incoming=Path.Combine(source,tool.Directory),installed=Path.Combine(target,tool.Directory);
                    string origin=ArchiveOrigin(incoming);
                    if(origin!=null&&Directory.Exists(installed)&&!String.Equals(origin,ArchiveOrigin(installed),StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Папка "+installed+" уже занята другим набором. Выбери другой путь распаковки.");
                    CollectSettings(incoming,installed,Path.Combine(stage,tool.Directory),excluded,settings,cancelled);
                }
                progress("Подготавливаем список файлов…");
                var existing = Directory.Exists(target) ? new CopyPlan(target, stage, replaced, cancelled) : null;
                var incomingPlans = tools.Select(tool => new CopyPlan(Path.Combine(source, tool.Directory),
                    Path.Combine(stage, tool.Directory), excluded, cancelled)).ToArray();
                long[] work = { 0, 1 + (existing == null ? 0 : existing.Count) + incomingPlans.Sum(plan => plan.Count) + settings.Count };
                var buffer = new byte[1024 * 1024];
                if (existing != null) existing.Copy(progress, cancelled, work, buffer);
                for (int i = 0; i < tools.Count; i++)
                {
                    BarsTool tool = tools[i];
                    incomingPlans[i].Copy(progress, cancelled, work, buffer);
                    string stagedTool=Path.Combine(stage,tool.Directory);
                    string marker=Path.Combine(stagedTool,".bars-utility");
                    if(File.Exists(marker))File.SetAttributes(marker,FileAttributes.Normal);
                    File.WriteAllText(marker,"Менеджер автоматизации Барс");
                    string executable=tool.Executable;
                    string expected=ShortcutExecutable(tool.Directory);
                    if(String.IsNullOrEmpty(executable)&&expected!=null)
                        executable=ShortcutCandidates(stagedTool,expected).LastOrDefault();
                    if(String.IsNullOrEmpty(executable))continue;
                    string ini = Path.Combine(stagedTool,"desktop.ini");
                    if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
                    File.WriteAllText(ini, "[.ShellClassInfo]\r\nIconResource=" + Path.Combine(target, tool.Directory, executable) + ",0\r\n", Encoding.Unicode);
                    File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
                    File.SetAttributes(stagedTool, File.GetAttributes(stagedTool) | FileAttributes.ReadOnly);
                }
                foreach (var setting in settings)
                    CopyFile(setting[0], setting[1], progress, cancelled, work, buffer);
                LibraryCancellation.Check(cancelled);
                if (existing != null) existing.CheckDirectories(cancelled);
                else if (Directory.Exists(target)) throw new IOException("Целевая папка появилась во время копирования. Повтори операцию.");
                SafePath(target);
                if (Directory.Exists(target)) { Directory.Move(target, backup); moved = true; }
                try { Directory.Move(stage, target); published = true; }
                catch { if (moved && !Directory.Exists(target)) Directory.Move(backup, target); throw; }
                progress("BARS_FRACTION|"+work[1]+"|"+work[1]+"|Файлы скопированы и сохранены");
                if(moved)
                {
                    try { DeleteStage(backup); }
                    catch(IOException ex){progress("Не удалось удалить временную копию: "+backup+". "+ex.Message);}
                    catch(UnauthorizedAccessException ex){progress("Не удалось удалить временную копию: "+backup+". "+ex.Message);}
                }
                progress("Скопировано: " + target);
            }
            finally
            {
                // Only our own fresh staging tree may be removed. Never delete the user's backup.
                if (!published && Directory.Exists(stage)) DeleteStage(stage);
            }
        }
        private static bool IsSetting(string file)
        {
            string name=Path.GetFileName(file);
            return new[] { ".ini", ".config", ".json", ".xml", ".settings", ".cst" }.Contains(Path.GetExtension(name).ToLowerInvariant()) &&
                !name.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase) &&
                !name.EndsWith(".deps.json",StringComparison.OrdinalIgnoreCase) &&
                !name.EndsWith(".runtimeconfig.json",StringComparison.OrdinalIgnoreCase) &&
                !name.EndsWith(".runtimeconfig.dev.json",StringComparison.OrdinalIgnoreCase);
        }
        private static void CollectSettings(string source,string old,string stage,ISet<string> excluded,
            List<string[]> settings,Func<bool> cancelled)
        {
            LibraryCancellation.Check(cancelled);
            if(excluded.Contains(source)||!Directory.Exists(old))return;
            SafePath(source);
            SafePath(old);
            foreach(string file in Directory.EnumerateFiles(old))
            {
                string name=Path.GetFileName(file);
                if(IsSetting(file)&&!excluded.Contains(Path.Combine(source,name))&&!Directory.Exists(Path.Combine(source,name)))
                    settings.Add(new[]{file,Path.Combine(stage,name)});
            }
            foreach(string child in Directory.EnumerateDirectories(source))
            {
                string name=Path.GetFileName(child);
                CollectSettings(child,Path.Combine(old,name),Path.Combine(stage,name),excluded,settings,cancelled);
            }
        }
        private sealed class CopyPlan
        {
            private readonly string origin, destination;
            private readonly List<KeyValuePair<string, DateTime>> directories = new List<KeyValuePair<string, DateTime>>();
            private readonly List<string> files = new List<string>();
            internal long Count { get { return files.Count; } }

            internal CopyPlan(string source, string destination, ISet<string> excluded, Func<bool> cancelled)
            {
                origin = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
                this.destination = destination;
                Collect(origin, excluded, cancelled);
            }

            private void Collect(string directory, ISet<string> excluded, Func<bool> cancelled)
            {
                LibraryCancellation.Check(cancelled);
                if (excluded.Contains(directory)) return;
                SafePath(directory);
                directories.Add(new KeyValuePair<string, DateTime>(directory, Directory.GetLastWriteTimeUtc(directory)));
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    LibraryCancellation.Check(cancelled);
                    if (!excluded.Contains(file)) files.Add(file);
                }
                foreach (string child in Directory.EnumerateDirectories(directory)) Collect(child, excluded, cancelled);
            }

            internal void CheckDirectories(Func<bool> cancelled)
            {
                foreach (var directory in directories)
                {
                    LibraryCancellation.Check(cancelled);
                    SafePath(directory.Key);
                    if (!Directory.Exists(directory.Key) || Directory.GetLastWriteTimeUtc(directory.Key) != directory.Value)
                        throw new IOException("Содержимое папки изменилось при копировании. Повтори операцию: " + directory.Key);
                }
            }

            internal void Copy(Action<string> progress, Func<bool> cancelled, long[] work, byte[] buffer)
            {
                foreach (var directory in directories)
                {
                    LibraryCancellation.Check(cancelled);
                    SafePath(directory.Key);
                    Directory.CreateDirectory(destination + directory.Key.Substring(origin.Length));
                }
                foreach (string file in files)
                    CopyFile(file, destination + file.Substring(origin.Length), progress, cancelled, work, buffer);
            }
        }

        private static void CopyFile(string file, string destination, Action<string> progress, Func<bool> cancelled, long[] work, byte[] buffer)
        {
            LibraryCancellation.Check(cancelled);
            SafePath(file);
            progress("Копируем: " + Path.GetFileName(file));
            if (File.Exists(destination)) File.SetAttributes(destination, FileAttributes.Normal);
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    LibraryCancellation.Check(cancelled);
                    output.Write(buffer, 0, count);
                }
                output.Flush(true);
            }
            progress("BARS_FRACTION|" + (++work[0]) + "|" + work[1] + "|Обработан файл: " + Path.GetFileName(file));
        }
        private static void DeleteStage(string directory)
        {
            SafePath(directory);
            foreach (string child in Directory.GetDirectories(directory)) DeleteStage(child);
            foreach (string file in Directory.GetFiles(directory)) { SafePath(file); File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); }
            File.SetAttributes(directory, FileAttributes.Directory); Directory.Delete(directory);
        }
        internal static void Shortcuts(string source, string target, string desktop)
        {
            EnableAdministratorLaunch(source, target);
            ShortcutsAt(source, target, desktop);
        }
        internal const string CompatibilityKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
        internal static string AdministratorFlags(string current)
        {
            var flags = (current ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(f => !f.Equals("RUNASINVOKER", StringComparison.OrdinalIgnoreCase) && !f.Equals("RUNASHIGHEST", StringComparison.OrdinalIgnoreCase)).ToList();
            if (!flags.Contains("~")) flags.Insert(0, "~");
            if (!flags.Any(f => f.Equals("RUNASADMIN", StringComparison.OrdinalIgnoreCase))) flags.Add("RUNASADMIN");
            return String.Join(" ", flags);
        }
        internal static void AdministratorSettings(RegistryKey key, IEnumerable<string> executables)
        {
            foreach (string executable in executables)
            {
                string path = Path.GetFullPath(executable); SafePath(path);
                if (!File.Exists(path)) throw new FileNotFoundException("Не найден EXE для настройки запуска", path);
                key.SetValue(path, AdministratorFlags(Convert.ToString(key.GetValue(path, ""))), RegistryValueKind.String);
            }
        }
        internal static void EnableAdministratorLaunch(string source, string target,ISet<string> selected=null)
        {
            // This is the per-user EXE Compatibility property, not a modification of its
            // bytes/manifest/signature. Execute on the interactive user's UI thread.
            // Microsoft: The Program Compatibility Assistant - Part Two (AskPerf).
            using (var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32))
            using (var layers = user.CreateSubKey(CompatibilityKey))
                AdministratorSettings(layers, Launchers(source,selected,includeDeclared:false).Select(t => Path.Combine(target, t.Directory, t.Executable)));
        }
        internal static void ShortcutsAt(string source, string target, string desktop, bool create = true,ISet<string> selected=null,IEnumerable<BarsTool> explicitLaunchers=null)
        {
            if(!create)return;
            // Called in the interactive user's STA, never in the administrator helper.
            foreach (var tool in explicitLaunchers??Launchers(source,selected))
            {
                string folder = Path.Combine(target, tool.Directory), exe = Path.Combine(folder, tool.Executable);
                if (!File.Exists(exe)) throw new FileNotFoundException("Утилита не скопирована", exe);
                WriteDesktopShortcut(desktop, tool.Name, exe, Path.GetDirectoryName(exe), exe + ",0", "Утилита BARS: " + tool.Name,
                    previous => Path.GetFileName(previous).Equals(Path.GetFileName(tool.Executable), StringComparison.OrdinalIgnoreCase) &&
                        previous.StartsWith(target.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
            }
        }

        internal static void FolderShortcutAt(string folder, string desktop)
        {
            SafePath(folder);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Папка распаковки не найдена.");
            WriteDesktopShortcut(desktop, Path.GetFileName(folder), folder, folder, null, "Папка службы или агента Барс",
                previous => String.Equals(previous, folder, StringComparison.OrdinalIgnoreCase));
        }

        internal static void ProgramShortcutAt(string name, string executable, string desktop)
        {
            if (!Path.IsPathRooted(executable)) throw new InvalidDataException("Для ярлыка нужен полный путь к программе.");
            executable=Path.GetFullPath(executable);
            SafePath(executable);
            if (!File.Exists(executable)) throw new FileNotFoundException("Программа для ярлыка не найдена.",executable);
            WriteDesktopShortcut(desktop,name,executable,Path.GetDirectoryName(executable),executable+",0",name,
                previous=>String.Equals(previous,executable,StringComparison.OrdinalIgnoreCase));
        }

        private static void WriteDesktopShortcut(string desktop, string name, string target, string workingDirectory,
            string iconLocation, string description, Func<string, bool> canReplace)
        {
            Directory.CreateDirectory(desktop);
            SafePath(desktop);
            string link = Path.Combine(desktop, name + ".lnk");
            SafePath(link);
            object shell = null, shortcut = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
                if (File.Exists(link))
                {
                    string previous = Convert.ToString(shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null));
                    if (!canReplace(previous))
                    {
                        Marshal.FinalReleaseComObject(shortcut);
                        shortcut = null;
                        link = Path.Combine(desktop, name + " " + Guid.NewGuid().ToString("N").Substring(0, 8) + ".lnk");
                        shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
                    }
                }
                var properties = new[] { new[] { "TargetPath", target }, new[] { "WorkingDirectory", workingDirectory },
                    new[] { "IconLocation", iconLocation }, new[] { "Description", description } };
                foreach (var property in properties)
                    if (property[1] != null)
                        shortcut.GetType().InvokeMember(property[0], BindingFlags.SetProperty, null, shortcut, new object[] { property[1] });
                shortcut.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            finally { if (shortcut != null) Marshal.FinalReleaseComObject(shortcut); if (shell != null) Marshal.FinalReleaseComObject(shell); }
        }
        // Only recognizable tool directories below the selected _tools folder qualify.
        internal static List<BarsTool> Installed(string target,ISet<string> selected=null)
        {
            target=Path.GetFullPath(target); if(target.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("Для удаления выбери локальную папку"); SafePath(target);
            if(!Path.GetFileName(target.TrimEnd('\\')).Equals("_tools",StringComparison.OrdinalIgnoreCase)) throw new IOException("Для удаления выбери папку _tools");
            var result=new List<BarsTool>(); if(!Directory.Exists(target))return result;
            foreach(string folder in Directory.GetDirectories(target).OrderBy(path=>path,StringComparer.OrdinalIgnoreCase))
            {
                string name=Path.GetFileName(folder);
                if(name.StartsWith(".")||(selected!=null&&!selected.Contains(name))||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)continue;
                string executable=ShortcutExecutable(name);
                string marker=Path.Combine(folder,".bars-utility");
                bool managed=File.Exists(marker)&&(File.GetAttributes(marker)&FileAttributes.ReparsePoint)==0&&
                    new FileInfo(marker).Length<=128&&new[]{"Менеджер автоматизации Барс","BARS Manager 3000"}.Contains(File.ReadAllText(marker),StringComparer.Ordinal);
                var candidates=executable==null?new string[0]:ShortcutCandidates(folder,executable);
                if(!managed&&candidates.Length==0)continue;
                if(name.StartsWith("fiLinn",StringComparison.OrdinalIgnoreCase))
                    candidates=candidates.Concat(ShortcutCandidates(folder,"tftpd32.exe")).ToArray();
                result.Add(new BarsTool{Name=name,Directory=name,Executables=candidates});
            }
            return result;
        }
        internal static List<string> InstalledLaunchers(string target,IEnumerable<BarsTool> tools)
        {
            return tools.SelectMany(tool=>(tool.Executables??new[]{tool.Executable})
                .Where(executable=>!String.IsNullOrEmpty(executable))
                .Select(executable=>Path.Combine(target,tool.Directory,executable))).ToList();
        }
        internal static void Remove(string target,string confirmedDirectories,Action<string> progress)
        {
            target=Path.GetFullPath(target); var tools=Installed(target);
            if(tools.Count==0 || String.Join("\n",tools.Select(t=>t.Directory))!=confirmedDirectories)throw new IOException("Состав утилит изменился. Проверь путь и повтори удаление");
            foreach(string exe in InstalledLaunchers(target,tools))foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))using(process)
            {
                try{if(!process.HasExited && process.MainModule.FileName.StartsWith(target.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("Закрой утилиты перед удалением");}
                catch(System.ComponentModel.Win32Exception){throw new IOException("Не удалось проверить работающую утилиту. Закрой её перед удалением");}
            }
            // All resolved removal targets must stay inside the explicitly selected folder.
            foreach(var tool in tools){string directory=Path.GetFullPath(Path.Combine(target,tool.Directory));if(!directory.StartsWith(target.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("Путь удаления выходит за пределы _tools");SafePath(directory);}
            LibraryCancellation.Check();
            string stage=Path.Combine(target,".bars-remove-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
            var moved=new List<BarsTool>();
            try{foreach(var tool in tools){Directory.Move(Path.Combine(target,tool.Directory),Path.Combine(stage,tool.Directory));moved.Add(tool);}}
            catch{foreach(var tool in moved.AsEnumerable().Reverse())Directory.Move(Path.Combine(stage,tool.Directory),Path.Combine(target,tool.Directory));Directory.Delete(stage);throw;}
            // Backups and unrelated directories/files are deliberately outside this private stage.
            try{DeleteStage(stage);}catch(Exception ex){throw new IOException("Не удалось завершить удаление. Остатки находятся в "+stage+". "+ex.Message);}
            progress("Удалены: "+String.Join(", ",tools.Select(t=>t.Name))+". Посторонние файлы и резервные копии сохранены");
        }
        internal static void RemoveAdministratorSettings(RegistryKey layers,IEnumerable<string> paths)
        {
            foreach(string path in paths)
            {
                string value=Convert.ToString(layers.GetValue(path,""));if(value.Length==0)continue;
                string rest=String.Join(" ",value.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries).Where(f=>!f.Equals("RUNASADMIN",StringComparison.OrdinalIgnoreCase)));
                if(rest=="~"||rest.Length==0)layers.DeleteValue(path,false);else layers.SetValue(path,rest,RegistryValueKind.String);
            }
        }
        internal static void RemoveReferences(string target,IEnumerable<BarsTool> tools,string desktop)
        {
            RemoveReferences(InstalledLaunchers(target,tools),desktop);
        }
        internal static void RemoveReferences(IEnumerable<string> paths,string desktop,bool onlyOwnedShortcuts=false)
        {
            using(var user=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,Environment.Is64BitOperatingSystem?RegistryView.Registry64:RegistryView.Registry32))
            using(var layers=user.OpenSubKey(CompatibilityKey,true)){if(layers!=null)RemoveAdministratorSettings(layers,paths);}
            RemoveShortcuts(paths,desktop,onlyOwnedShortcuts);
        }
        internal static void RemoveShortcuts(IEnumerable<string> targets,string desktop,bool onlyOwned=false)
        {
            if(!Directory.Exists(desktop))return;SafePath(desktop);var expected=new HashSet<string>(targets.Select(Path.GetFullPath),StringComparer.OrdinalIgnoreCase);
            foreach(string link in Directory.GetFiles(desktop,"*.lnk"))
            {
                SafePath(link);object shell=null,shortcut=null;
                try
                {
                    shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));shortcut=shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{link});
                    string previous=Convert.ToString(shortcut.GetType().InvokeMember("TargetPath",BindingFlags.GetProperty,null,shortcut,null));
                    if(String.IsNullOrWhiteSpace(previous)||!expected.Contains(Path.GetFullPath(previous)))continue;
                    if(onlyOwned)
                    {
                        string description=Convert.ToString(shortcut.GetType().InvokeMember("Description",BindingFlags.GetProperty,null,shortcut,null));
                        if(!description.StartsWith("Утилита BARS: ",StringComparison.Ordinal))continue;
                    }
                    File.Delete(link);
                }
                finally{if(shortcut!=null)Marshal.FinalReleaseComObject(shortcut);if(shell!=null)Marshal.FinalReleaseComObject(shell);}
            }
        }
        internal static string FindSource()
        {
            return BundleFolders.FindSibling("_tools");
        }
    }
}
