using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
namespace ServiceTool
{
    internal static class BarsFolderPermissions
    {
        private sealed class Audit
        {
            internal int Checked, Restricted, Errors, Skipped;
            internal readonly List<string> Issues = new List<string>();
            internal void Note(string message)
            {
                if (Issues.Count < 10) Issues.Add(message);
            }
        }

        internal static LibraryInstallResult Query(IEnumerable<string> fixtureRoots = null)
        {
            var audit = new Audit();
            var roots = fixtureRoots == null ? FindRoots(audit) : fixtureRoots.Select(path => new DirectoryInfo(path)).ToList();
            var text = new StringBuilder().AppendLine("Count=" + roots.Count);
            text.AppendLine("Backup=" + (fixtureRoots==null && FolderPermissionBackup.Available() ? "1" : "0"));
            for (int i = 0; i < roots.Count; i++)
            {
                text.AppendLine("Root." + i + "=" + roots[i].FullName);
                AuditTree(roots[i], audit);
            }
            for (int i = 0; i < audit.Issues.Count; i++) text.AppendLine("Issue." + i + "=" + audit.Issues[i]);
            text.AppendLine("Checked=" + audit.Checked).AppendLine("Restricted=" + audit.Restricted)
                .AppendLine("Errors=" + audit.Errors).AppendLine("Skipped=" + audit.Skipped);
            return new LibraryInstallResult { ExitCode = 0, Message = text.ToString(), State = LibraryState.Unknown };
        }

        internal static string[] BackupRoots()
        {
            var audit=new Audit();
            var roots=FindRoots(audit);
            if(audit.Errors!=0) throw new IOException("Не удалось проверить все локальные диски.");
            return roots.Select(x=>x.FullName).ToArray();
        }

        private static List<DirectoryInfo> FindRoots(Audit audit)
        {
            var roots = new List<DirectoryInfo>();
            foreach (var drive in DriveInfo.GetDrives())
            {
                LibraryCancellation.Check();
                try
                {
                    var type = drive.DriveType;
                    if (type != DriveType.Fixed || !drive.IsReady) continue;
                    string format = null;
                    foreach (string name in new[] { "DataKrat", "Bars" })
                    {
                        var folder = new DirectoryInfo(Path.Combine(drive.RootDirectory.FullName, name));
                        FileAttributes attributes;
                        try { attributes = File.GetAttributes(folder.FullName); }
                        catch (FileNotFoundException) { continue; }
                        catch (DirectoryNotFoundException) { continue; }
                        if ((attributes & FileAttributes.Directory) == 0) continue;
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            audit.Skipped++;
                            audit.Note("Пропущена ссылка: " + folder.FullName);
                        }
                        else
                        {
                            if (format == null) format = drive.DriveFormat;
                            if (format.Equals("NTFS", StringComparison.OrdinalIgnoreCase) || format.Equals("ReFS", StringComparison.OrdinalIgnoreCase))
                                roots.Add(folder);
                            else
                            {
                                audit.Skipped++;
                                audit.Note("Разрешения Windows не поддерживаются: " + folder.FullName + " (" + format + ")");
                            }
                        }
                    }
                }
                catch (Exception error)
                {
                    if (!ReadError(error)) throw;
                    audit.Errors++;
                    audit.Note("Не удалось проверить диск " + drive.Name + ": " + error.Message);
                }
            }
            return roots;
        }

        private static void AuditTree(DirectoryInfo root, Audit audit)
        {
            var pending = new Stack<FileSystemInfo>();
            pending.Push(root);
            while (pending.Count != 0)
            {
                LibraryCancellation.Check();
                var item = pending.Pop();
                var folder = item as DirectoryInfo;
                try
                {
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        audit.Skipped++;
                        audit.Note("Пропущена ссылка: " + item.FullName);
                        continue;
                    }
                }
                catch (Exception error)
                {
                    if (!ReadError(error)) throw;
                    audit.Errors++;
                    continue;
                }
                try
                {
                    var acl = folder != null ? (FileSystemSecurity)folder.GetAccessControl(AccessControlSections.Access)
                        : ((FileInfo)item).GetAccessControl(AccessControlSections.Access);
                    bool fullAccess = FullAccess(acl);
                    audit.Checked++;
                    if (!fullAccess)
                    {
                        audit.Restricted++;
                        audit.Note("Полный доступ не подтверждён: " + item.FullName);
                    }
                }
                catch (Exception error)
                {
                    if (!ReadError(error)) throw;
                    audit.Errors++;
                }
                if (folder == null) continue;
                try
                {
                    foreach (var child in folder.EnumerateFileSystemInfos())
                    {
                        LibraryCancellation.Check();
                        pending.Push(child);
                    }
                }
                catch (Exception error)
                {
                    if (!ReadError(error)) throw;
                    audit.Errors++;
                }
            }
        }

        private static bool FullAccess(FileSystemSecurity acl)
        {
            int allowed = 0;
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Deny) return false;
                if ((rule.FileSystemRights & FileSystemRights.FullControl) != FileSystemRights.FullControl ||
                    (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                switch (rule.IdentityReference.Value)
                {
                    case "S-1-5-32-545": allowed |= 1; break;
                    case "S-1-5-32-544": allowed |= 2; break;
                    case "S-1-5-18": allowed |= 4; break;
                }
            }
            return allowed == 7;
        }

        private static bool ReadError(Exception error)
        { return error is IOException || error is UnauthorizedAccessException || error is SecurityException; }

        internal static string Script(bool apply)
        {
            return @"$ErrorActionPreference='Stop';
$errors=0;$issues=New-Object 'System.Collections.Generic.List[string]';$auditErrors=0;$auditSkipped=0;
$stop=if($env:BARS_SETTINGS_CANCEL){[Threading.EventWaitHandle]::OpenExisting($env:BARS_SETTINGS_CANCEL)};
function Assert-BarsFolderNotCancelled {
 if($stop -and $stop.WaitOne(0)){throw 'Операция отменена между изменениями разрешений.'}
}
$roots=New-Object 'System.Collections.Generic.List[string]';
foreach($drive in [IO.DriveInfo]::GetDrives()){
 Assert-BarsFolderNotCancelled;
 try{
  if($drive.DriveType -ne [IO.DriveType]::Fixed -or -not $drive.IsReady){continue}
  foreach($name in @('DataKrat','Bars')){
   $path=Join-Path $drive.RootDirectory.FullName $name;
   if(-not [IO.Directory]::Exists($path)){continue}
   $item=Get-Item -LiteralPath $path -Force;
   if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){$auditSkipped++;'Пропущена ссылка: '+$path;continue}
   if($drive.DriveFormat -notin @('NTFS','ReFS')){$auditSkipped++;'Разрешения Windows не поддерживаются: '+$path+' ('+$drive.DriveFormat+')';continue}
   $roots.Add($path)
  }
 }catch{$auditErrors++;'Не удалось проверить диск '+$drive.Name+': '+$_.Exception.Message}
}
function GrantBarsFolder($root){
 $pending=New-Object 'System.Collections.Generic.Stack[string]';$pending.Push($root);$changed=0;$failed=0;$skipped=0;
 while($pending.Count -gt 0){
  Assert-BarsFolderNotCancelled;
  $path=$pending.Pop();$item=$null;
  try{
   $item=Get-Item -LiteralPath $path -Force;
   if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){$skipped++;continue}
   $acl=Get-Acl -LiteralPath $path;
   $inherit=if($item.PSIsContainer){[Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'}else{[Security.AccessControl.InheritanceFlags]::None};
   foreach($id in @('S-1-5-32-545','S-1-5-32-544','S-1-5-18')){
    $sid=New-Object Security.Principal.SecurityIdentifier($id);
    $rule=New-Object Security.AccessControl.FileSystemAccessRule($sid,'FullControl',$inherit,'None','Allow');$acl.SetAccessRule($rule)
   }
   Set-Acl -LiteralPath $path -AclObject $acl;
   $verify=Get-Acl -LiteralPath $path;$rules=$verify.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]);
   foreach($id in @('S-1-5-32-545','S-1-5-32-544','S-1-5-18')){
    if(-not @($rules|Where-Object {$_.IdentityReference.Value -eq $id -and $_.AccessControlType -eq 'Allow' -and (($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::FullControl) -eq [Security.AccessControl.FileSystemRights]::FullControl)}).Count){throw ('Не подтверждены права '+$id)}
   }
   if(@($rules|Where-Object {$_.AccessControlType -eq 'Deny'}).Count){$failed++;'Есть запрещающие правила, полный доступ не гарантирован: '+$path}else{$changed++}
  }catch{$failed++;'Не удалось применить права: '+$path+' — '+$_.Exception.Message}
  if($item -and $item.PSIsContainer -and (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0)){
   try{foreach($child in Get-ChildItem -LiteralPath $path -Force){if(($child.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){$skipped++}else{$pending.Push($child.FullName)}}}catch{$failed++;'Не удалось прочитать содержимое: '+$path+' — '+$_.Exception.Message}
  }
 }
 'Папка: '+$root+'; права подтверждены: '+$changed+'; ошибок / ограничений: '+$failed+'; ссылок пропущено: '+$skipped;
 return $failed
}
'Count='+$roots.Count;$rootIndex=0;$auditChecked=0;$auditRestricted=0;$auditNotes=0;
foreach($root in $roots){'Папка: '+$root;
'Root.'+$rootIndex+'='+$root;$rootIndex++;
" + (apply ? @"
 $results=@(GrantBarsFolder $root);$results|Where-Object {$_ -is [string]};foreach($note in $results){if($note -is [string] -and $issues.Count -lt 50){$issues.Add($note)}};$errors+= [int]$results[-1];
" : @"
 $pending=New-Object 'System.Collections.Generic.Stack[string]';$pending.Push($root);
 while($pending.Count -gt 0){
  Assert-BarsFolderNotCancelled;
  $path=$pending.Pop();$item=$null;
  try{
   $item=Get-Item -LiteralPath $path -Force;
   if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){$auditSkipped++;if($auditNotes -lt 10){'Issue.'+$auditNotes+'=Пропущена ссылка: '+$path;$auditNotes++};continue}
   $acl=Get-Acl -LiteralPath $path;$rules=$acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]);$ok=$true;
   foreach($id in @('S-1-5-32-545','S-1-5-32-544','S-1-5-18')){
    if(-not @($rules|Where-Object {$_.IdentityReference.Value -eq $id -and $_.AccessControlType -eq 'Allow' -and (($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::FullControl) -eq [Security.AccessControl.FileSystemRights]::FullControl) -and (($_.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -eq 0)}).Count){$ok=$false}
   }
   if(@($rules|Where-Object {$_.AccessControlType -eq 'Deny'}).Count){$ok=$false};$auditChecked++;if(-not $ok){$auditRestricted++;if($auditNotes -lt 10){'Issue.'+$auditNotes+'=Полный доступ не подтверждён: '+$path;$auditNotes++}}
  }catch{$auditErrors++}
  if($item -and $item.PSIsContainer -and (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0)){
   try{foreach($child in Get-ChildItem -LiteralPath $path -Force -ErrorAction Stop){$pending.Push($child.FullName)}}catch{$auditErrors++}
  }
 }
") + @"
}
'Checked='+$auditChecked;'Restricted='+$auditRestricted;'Errors='+$auditErrors;'Skipped='+$auditSkipped;
" + (apply ? "if($errors -gt 0){throw ('Часть папок или файлов не обработана полностью: '+$errors+'. '+[string]::Join([Environment]::NewLine,$issues))}" : "");
        }
    }
}
