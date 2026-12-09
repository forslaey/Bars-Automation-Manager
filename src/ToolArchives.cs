using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace ServiceTool
{
    internal static class ToolArchives
    {
        private static Encoding ZipEntryEncoding(string path)
        {
            return ToolsDeployment.IsDesktopPackage(path) ? Encoding.GetEncoding(866) : null;
        }

        internal static bool IsZip(string path) { return Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase); }

        internal static bool Supports(string path)
        {
            string extension=Path.GetExtension(path);
            return IsZip(path)||String.Equals(extension,".rar",StringComparison.OrdinalIgnoreCase)||
                String.Equals(extension,".7z",StringComparison.OrdinalIgnoreCase);
        }

        internal enum ReadState { Ready, Damaged, Unavailable, MissingTool }

        internal static ReadState Inspect(string path,CancellationToken token,out string[] entries)
        {
            entries=new string[0];
            token.ThrowIfCancellationRequested();
            try
            {
                // Detect access/sharing failures before asking tar to parse the file.
                using(var input=File.OpenRead(path))
                {
                    if(!IsZip(path)&&!File.Exists(WindowsTar()))return ReadState.MissingTool;
                    entries=IsZip(path)?ValidateOpenZip(input,path,token):Entries(path,token);
                    return entries.Length==0?ReadState.Damaged:ReadState.Ready;
                }
            }
            catch(InvalidDataException){return ReadState.Damaged;}
            catch(IOException){return ReadState.Unavailable;}
            catch(UnauthorizedAccessException){return ReadState.Unavailable;}
        }

        internal static string[] ValidateOpenZip(Stream input,string path,CancellationToken token)
        {
            return PackageZipExtraction.Validate(input,token,ZipEntryEncoding(path));
        }

        internal static string ReadStatus(ReadState state)
        {
            switch(state)
            {
                case ReadState.Damaged:return "Архив повреждён";
                case ReadState.MissingTool:return "Для RAR и 7z нужен tar.exe из Windows";
                case ReadState.Unavailable:return "Локальный файл недоступен";
                default:return "";
            }
        }

        internal static string[] Entries(string path,CancellationToken token=default(CancellationToken))
        {
            if(IsZip(path))
            {
                token.ThrowIfCancellationRequested();
                using(var input=File.OpenRead(path))
                using(var zip=new ZipArchive(input,ZipArchiveMode.Read,false,ZipEntryEncoding(path)))
                    return zip.Entries.Select(entry=>entry.FullName.Replace('\\','/')).ToArray();
            }
            return RunTar("-tf",path,null,token).Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                .Select(entry=>entry.Replace('\\','/')).Where(entry=>entry!="."&&entry!="./").ToArray();
        }

        internal static string[] NormalizeEntries(string path,string[] entries)
        {
            string prefix=WrapperPrefix(path,entries);
            return prefix!=null
                ?entries.Select(entry=>entry.Substring(prefix.Length)).Where(entry=>entry.Length>0).ToArray():entries;
        }

        internal static string WrapperPrefix(string path,string[] entries)
        {
            string prefix=Path.GetFileNameWithoutExtension(path)+"/";
            return HasWrapper(entries,prefix)?prefix:null;
        }

        internal static void CopyIconResource(string archive, string entry, Stream destination, CancellationToken token)
        {
            if (IsZip(archive))
            {
                using (var input = File.OpenRead(archive))
                using (var zip = new ZipArchive(input, ZipArchiveMode.Read, false, ZipEntryEncoding(archive)))
                {
                    using (var contents = IconEntry(zip, entry).Open())
                        CopyIconExecutable(contents, destination, token).GetAwaiter().GetResult();
                }
                return;
            }

            if (entry.IndexOfAny(new[] { '*', '?', '[', ']', '"' }) >= 0)
                throw new InvalidDataException("Имя файла значка не поддерживается.");
            RunArchiveTool(WindowsTar(), "-xOf " + LibraryPlan.Quote(archive) + " -- " + LibraryPlan.Quote(entry),
                token, TimeSpan.FromSeconds(10), false, destination);
        }

        internal static byte[] ReadSmallZipIconExecutable(string archive, string entry, int limit, CancellationToken token)
        {
            using (var input = File.OpenRead(WindowsFilePath.ForIo(archive)))
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read, false, ZipEntryEncoding(archive)))
            {
                var member = IconEntry(zip, entry);
                if (member.Length <= 0 || member.Length > limit) return null;
                var bytes = new byte[(int)member.Length];
                using (var contents = member.Open())
                {
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        int count = contents.Read(bytes, offset, Math.Min(bytes.Length - offset, 65536));
                        if (count == 0) throw new InvalidDataException("ZIP содержит неполный файл значка.");
                        offset += count;
                    }
                    token.ThrowIfCancellationRequested();
                    if (contents.ReadByte() != -1) throw new InvalidDataException("Размер файла значка в ZIP не совпадает.");
                }
                return bytes;
            }
        }

        private static ZipArchiveEntry IconEntry(ZipArchive zip, string path)
        {
            var matches = zip.Entries.Where(item =>
                String.Equals(item.FullName.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("В архиве нужен один файл с указанным путём к значку.");
            return matches[0];
        }

        private static async System.Threading.Tasks.Task CopyIconExecutable(Stream input, Stream output, CancellationToken token)
        {
            const long limit = 128L * 1024 * 1024;
            var buffer = new byte[64 * 1024];
            long total = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
            {
                token.ThrowIfCancellationRequested();
                total += count;
                if (total > limit) throw new InvalidDataException("Файл значка слишком большой.");
                output.Write(buffer, 0, count);
            }
        }

        private static bool HasWrapper(string[] entries,string prefix)
        {
            return entries.Length>0&&entries.All(entry=>entry.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
        }

        internal static void ValidateDownload(string path,string formatPath,CancellationToken token)
        {
            if(!IsZip(formatPath))
            {
                if(Entries(path,token).Length==0)throw new InvalidDataException("Архив пуст.");
                RunTar("-xOf",path,null,token,true);
                return;
            }

            using(var input=File.OpenRead(path))
                PackageZipExtraction.Validate(input,token,ZipEntryEncoding(formatPath));
        }

        internal static string Extract(string path,CancellationToken token,Action<TransferProgress> report,bool replace,string destinationName=null,string topFolder=null,bool useBundled7Zip=false)
        {
            if(IsZip(path))return PackageZipExtraction.Extract(path,token,report,replace,destinationName,entryEncoding:ZipEntryEncoding(path));
            string parent=Path.GetDirectoryName(path);
            string name=Path.GetFileNameWithoutExtension(path);
            string target=YandexBundleSource.LocalPath(parent,"/"+(destinationName??name));
            string staging=YandexBundleSource.LocalPath(parent,"/.s"+Guid.NewGuid().ToString("N").Substring(0,8));
            if(!replace&&Directory.Exists(target))throw new IOException("Папка уже существует: "+target+".");
            string extractor = null;
            try
            {
                if (useBundled7Zip)
                {
                    extractor = Path.Combine(parent, ".7za-" + Guid.NewGuid().ToString("N").Substring(0,8) + ".exe");
                    ExtractBundledEngine(extractor);
                }
                var entries = extractor == null ? Entries(path, token) : SevenZipEntries(extractor, path, token);
                if(entries.Length==0)throw new InvalidDataException("Архив пуст.");
                foreach(string entry in entries)
                    YandexBundleSource.LocalPath(staging,"/"+entry.TrimEnd('/'));
                Directory.CreateDirectory(staging);
                if(report!=null)report(new TransferProgress{Stage="Распаковываем комплект…"});
                if (extractor == null) RunTar("-xkf",path,staging,token,pattern:topFolder==null?null:topFolder+"/*");
                else RunArchiveTool(extractor, "x -y -aos -bd -bb0 -sccUTF-8 -o" + LibraryPlan.Quote(staging) +
                    " -- " + LibraryPlan.Quote(path) + (topFolder == null ? "" : " " + LibraryPlan.Quote(topFolder + "/*")),
                    token, TimeSpan.FromMinutes(30), false);
                var pending=new System.Collections.Generic.Stack<string>();
                pending.Push(staging);
                while(pending.Count>0)
                {
                    token.ThrowIfCancellationRequested();
                    foreach(string item in Directory.EnumerateFileSystemEntries(pending.Pop()))
                    {
                        var attributes=File.GetAttributes(item);
                        if((attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Архив содержит ссылку.");
                        if((attributes&FileAttributes.Directory)!=0)pending.Push(item);
                    }
                }
                string wrapped=Path.Combine(staging,name);
                string prepared=Directory.Exists(wrapped)&&HasWrapper(entries,name+"/")?wrapped:staging;
                PackageZipExtraction.PublishDirectory(prepared, target, staging + "-old", replace, token, report);
                return target;
            }
            finally
            {
                PackageZipExtraction.CleanupFolder(staging,"Не удалось удалить временную папку: ",report);
                if (extractor != null)
                {
                    try { File.Delete(extractor); }
                    catch (IOException error) { if (report != null) report(new TransferProgress { CleanupWarning=true, Stage=error.Message }); }
                    catch (UnauthorizedAccessException error) { if (report != null) report(new TransferProgress { CleanupWarning=true, Stage=error.Message }); }
                }
            }
        }

        private static void ExtractBundledEngine(string path)
        {
            using (var resource = typeof(ToolArchives).Assembly.GetManifestResourceStream("BARS.VcArchive7za"))
            {
                if (resource == null) throw new IOException("В сборке отсутствует распаковщик 7-Zip.");
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    resource.CopyTo(output);
            }
        }

        private static string[] SevenZipEntries(string extractor, string path, CancellationToken token)
        {
            string listing = RunArchiveTool(extractor, "l -ba -slt -sccUTF-8 -- " + LibraryPlan.Quote(path),
                token, TimeSpan.FromSeconds(30), false);
            var entries = new System.Collections.Generic.List<string>();
            foreach (string line in listing.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("Symbolic Link = ", StringComparison.Ordinal) ||
                    line.StartsWith("Hard Link = ", StringComparison.Ordinal) ||
                    line.StartsWith("Alternate Stream = +", StringComparison.Ordinal) ||
                    line.StartsWith("Attributes = ", StringComparison.Ordinal) &&
                    System.Text.RegularExpressions.Regex.IsMatch(line, @"\sl[rwxstST-]{9}(?:\s|$)"))
                    throw new InvalidDataException("Архив 7z содержит ссылку или альтернативный поток.");
                if (line.StartsWith("Path = ", StringComparison.Ordinal))
                    entries.Add(line.Substring(7).Replace('\\','/'));
            }
            return entries.ToArray();
        }

        private static string WindowsTar()
        {
            string system=Environment.Is64BitOperatingSystem&&!Environment.Is64BitProcess
                ?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Sysnative"):Environment.SystemDirectory;
            return Path.Combine(system,"tar.exe");
        }

        private static string RunTar(string options,string path,string folder,CancellationToken token,bool discardOutput=false,string pattern=null)
        {
            string tar=WindowsTar();
            if(!File.Exists(tar))throw new IOException("Для архивов RAR и 7z нужен tar.exe из Windows.");
            return RunArchiveTool(tar, options+" \""+path+"\""+(folder==null?"":" -C \""+folder+"\"")+
                (pattern==null?"":" -- "+LibraryPlan.Quote(pattern)), token,
                options=="-tf"?TimeSpan.FromSeconds(30):TimeSpan.FromMinutes(30), discardOutput);
        }

        private static string RunArchiveTool(string executable, string arguments, CancellationToken token,
            TimeSpan limit, bool discardOutput, Stream iconOutput=null)
        {
            var start=new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8
            };
            token.ThrowIfCancellationRequested();
            using(var process=Process.Start(start))
            {
                process.StandardInput.Close();
                var output=discardOutput||iconOutput!=null?null:process.StandardOutput.ReadToEndAsync();
                var drain=iconOutput!=null?CopyIconExecutable(process.StandardOutput.BaseStream,iconOutput,token):
                    discardOutput?process.StandardOutput.BaseStream.CopyToAsync(Stream.Null):null;
                var clock=Stopwatch.StartNew();
                var errors=process.StandardError.ReadToEndAsync();
                while(!process.WaitForExit(100))
                {
                    if(!token.IsCancellationRequested&&clock.Elapsed<limit&&(drain==null||!drain.IsFaulted))continue;
                    try{process.Kill();}catch(InvalidOperationException){}
                    process.WaitForExit();
                    if(iconOutput!=null)drain.GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    throw new IOException("Превышено время обработки архива.");
                }
                if(iconOutput!=null)drain.GetAwaiter().GetResult();
                token.ThrowIfCancellationRequested();
                if(process.ExitCode!=0)throw new InvalidDataException("Не удалось прочитать архив. "+errors.GetAwaiter().GetResult().Trim());
                if(iconOutput==null&&drain!=null)drain.GetAwaiter().GetResult();
                return output==null?"":output.GetAwaiter().GetResult();
            }
        }
    }
}
