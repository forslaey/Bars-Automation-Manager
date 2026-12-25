using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace ServiceTool
{
    internal static class InitialSystemSettings
    {
        internal sealed class Policy
        {
            internal string Name,Title; internal int? Bars,Default; internal bool Modern;
            internal Policy(string name,string title,int? bars,int? standard,bool modern=false){Name=name;Title=title;Bars=bars;Default=standard;Modern=modern;}
        }
        internal static readonly Policy[] AdminPolicies={
            new Policy("ConsentPromptBehaviorEnhancedAdmin","Запрос для защищённых администраторов: учётные данные на безопасном рабочем столе",1,1,true),
            new Policy("EnableVirtualization","Виртуализация сбоев записи",0,1),
            new Policy("EnableLUA","Все администраторы работают в режиме одобрения",0,1),
            new Policy("TypeOfAdminApprovalMode","Тип режима одобрения: традиционный",1,1,true),
            new Policy("EnableInstallerDetection","Обнаружение установки приложений",0,1),
            new Policy("PromptOnSecureDesktop","Безопасный рабочий стол при повышении",0,1),
            new Policy("ConsentPromptBehaviorAdmin","Запрос администратору: без запроса / стандарт: согласие для сторонних программ",0,5),
            new Policy("ConsentPromptBehaviorUser","Запрос обычному пользователю: учётные данные",3,3),
            new Policy("EnableSecureUIAPaths","UIAccess только из безопасных мест",0,1),
            new Policy("ValidateAdminCodeSignatures","Повышение только подписанных программ",0,0),
            new Policy("EnableUIADesktopToggle","UIAccess: запрос вне безопасного рабочего стола",0,0),
            new Policy("EnableFullTokenForRemoteAuth","Повышенные права при удалённом входе доменных администраторов",0,0,true),
            new Policy("RemoteAdminAllowList","Список доменных пользователей и групп для повышенного удалённого входа",null,null,true),
            new Policy("FilterAdministratorToken","Одобрение для встроенного администратора",0,0)
        };
        internal static readonly Policy[] PasswordPolicies={
            new Policy("MinimumPasswordLengthAudit","Аудит минимальной длины пароля",null,null,true),
            new Policy("PasswordHistorySize","Количество сохранённых паролей",0,0),
            new Policy("MaximumPasswordAge","Максимальный срок действия, дней (0 — бессрочно)",0,42),
            new Policy("MinimumPasswordLength","Минимальная длина пароля",0,0),
            new Policy("MinimumPasswordAge","Минимальный срок действия, дней",0,0),
            new Policy("RelaxMinimumPasswordLengthLimits","Ослабить ограничение минимальной длины",1,0,true),
            new Policy("PasswordComplexity","Требования сложности",0,0),
            new Policy("ClearTextPassword","Хранить с обратимым шифрованием",0,0)
        };
        internal static string Value(int? value){return value.HasValue?value.Value.ToString():"Не определено";}
        internal static string OperationPhase(string data)
        {
            return (data ?? "").StartsWith("query:", StringComparison.Ordinal)
                ? "Проверяем настройки Windows"
                : "Применяем настройки Windows";
        }

        internal static IDictionary<string, string> QueryCurrentUserSetting(string group)
        {
            if (group == "attachments") return AttachmentWarningSettings.Query();
            try { return new Dictionary<string, string> { { "desktop.Visible", DesktopComputerIcon.Visible() ? "1" : "0" } }; }
            catch (Exception error) { return new Dictionary<string, string> { { "desktop.Error", error.Message } }; }
        }

        internal static string Script(string operation,string group,bool sharedMetadata = false, bool nativeDomainRole = false)
        {
            if(operation!="query"&&operation!="apply"&&operation!="defaults")throw new InvalidDataException("Неизвестная операция настроек");
            if(group=="folders"){if(operation=="defaults")throw new InvalidDataException("Для папок нет универсального стандарта разрешений Windows");return BarsFolderPermissions.Script(operation=="apply");}
            if(group!="admin"&&group!="passwords"&&group!="firewall"&&group!="smartscreen")throw new InvalidDataException("Неизвестная группа настроек");
            bool query=operation=="query",defaults=operation=="defaults";
            var s=new StringBuilder(@"$ErrorActionPreference='Stop';
$system='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'; $sam='HKLM:\SYSTEM\CurrentControlSet\Control\SAM';
function ReadValue($path,$name){$key=Get-Item -LiteralPath $path -ErrorAction SilentlyContinue; if($key -and $key.GetValueNames() -contains $name){return [string]$key.GetValue($name)};return 'Не определено'}
function Put($path,$name,$value){if($null -eq $value){Remove-ItemProperty -LiteralPath $path -Name $name -ErrorAction SilentlyContinue}else{if(-not(Test-Path -LiteralPath $path)){New-Item -Path $path -Force | Out-Null};New-ItemProperty -LiteralPath $path -Name $name -Value $value -PropertyType DWord -Force | Out-Null};$expected=if($null -eq $value){'Не определено'}else{[string]$value};if((ReadValue $path $name) -ne $expected){throw ('Windows не подтвердила параметр '+$name)}}
");
            if (!sharedMetadata) s.AppendLine("$barsMetadata=@{};");
            if (group == "passwords")
            {
                if (nativeDomainRole)
                {
                    try
                    {
                        int role = WindowsAccountInfo.ReadMachineDomainRole();
                        s.AppendLine("$domainController=" + (role >= 4 ? "$true" : "$false") +
                            ";$domainMember=" + (role == 0 || role == 2 ? "$false" : "$true") + ";");
                    }
                    catch (System.ComponentModel.Win32Exception error)
                    {
                        s.AppendLine("throw 'Политика паролей: Windows не сообщила роль компьютера. Код " + error.NativeErrorCode + ".';");
                    }
                    catch (InvalidOperationException error)
                    {
                        s.AppendLine("throw 'Политика паролей: " + error.Message.Replace("'", "''") + "';");
                    }
                }
                else
                    s.AppendLine("$computer=Get-CimInstance Win32_ComputerSystem -OperationTimeoutSec 5;$domainController=$computer.DomainRole -ge 4;$domainMember=$computer.PartOfDomain;");
            }
            if (group == "admin" || group == "passwords")
                s.AppendLine(@"if(-not $barsMetadata.ContainsKey('definitions')){
 $definitions = @()
 foreach($file in @('System32\wsecedit.dll','inf\sceregvl.inf')){
  $path=Join-Path $env:windir $file
  if(Test-Path -LiteralPath $path){
   try {
    if($file.EndsWith('.dll')){$definitions += [Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes($path))}
    else{$definitions += (Get-Content -LiteralPath $path -Raw)}
   } catch { Write-Verbose ('Не удалось прочитать описание дополнительных политик: '+$_.Exception.Message) }
  }
 }
 $barsMetadata.definitions=$definitions -join [Environment]::NewLine
}
function Supported($name){return $barsMetadata.definitions.Contains($name)}");
            if(group=="smartscreen")
            {
                s.AppendLine(@"if(-not(Test-Path -LiteralPath (Join-Path $env:windir 'System32\smartscreen.exe'))){throw 'SmartScreen для приложений недоступен в этой Windows'}
$policy='HKLM:\SOFTWARE\Policies\Microsoft\Windows\System'
$explorer='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer'
$backupPath='HKLM:\SOFTWARE\BARS\Manager\SmartScreen'
$backupName='OriginalSettingsV1'
$missing='Не определено'
$backup=ReadValue $backupPath $backupName
function SetSmartScreen($policyValue,$localValue) {
    $number=if($policyValue -ne $missing){[int]$policyValue}
    Put $policy 'EnableSmartScreen' $number
    if($localValue -eq $missing) {
        if(Test-Path -LiteralPath $explorer){Remove-ItemProperty -LiteralPath $explorer -Name SmartScreenEnabled -ErrorAction SilentlyContinue}
    }else{
        if(-not(Test-Path -LiteralPath $explorer)){New-Item -Path $explorer -Force|Out-Null}
        New-ItemProperty -LiteralPath $explorer -Name SmartScreenEnabled -Value $localValue -PropertyType String -Force|Out-Null
    }
    if((ReadValue $explorer 'SmartScreenEnabled') -cne $localValue){throw 'Windows не подтвердила настройку SmartScreen'}
}");
                if (!query && !defaults)
                    s.AppendLine(@"
if($backup -eq $missing){
    $backup=@{Policy=(ReadValue $policy 'EnableSmartScreen');Local=(ReadValue $explorer 'SmartScreenEnabled')} | ConvertTo-Json -Compress
    if(-not(Test-Path -LiteralPath $backupPath)){New-Item -Path $backupPath -Force|Out-Null}
    New-ItemProperty -LiteralPath $backupPath -Name $backupName -Value $backup -PropertyType String -Force|Out-Null
    if((ReadValue $backupPath $backupName) -cne $backup){throw 'Не удалось сохранить прежние настройки SmartScreen'}
}
SetSmartScreen '0' 'Off'");
                if (defaults)
                    s.AppendLine(@"
if($backup -ne $missing){
    $original=$backup | ConvertFrom-Json
    if($original.Policy -isnot [string] -or $original.Local -isnot [string]){throw 'Не удалось прочитать прежние настройки SmartScreen'}
    SetSmartScreen $original.Policy $original.Local
    Remove-ItemProperty -LiteralPath $backupPath -Name $backupName
}");
                s.AppendLine("$p=ReadValue $policy 'EnableSmartScreen';$local=ReadValue $explorer 'SmartScreenEnabled';'Policy='+$p;'Local='+$local;'Backup='+[int]((ReadValue $backupPath $backupName) -ne $missing);'Mode='+$(if($p -eq '0'){'Отключён политикой'}elseif($p -eq '1'){'Включён политикой'}elseif($local -eq 'Off'){'Отключён'}else{'Включён'});");
            }
            else if(group=="firewall")
            {
                s.AppendLine(@"
$firewallNames=@('Domain','Private','Public')
$firewallBackupPath='HKLM:\SOFTWARE\BARS\Manager\Firewall'
$firewallBackupName='OriginalSettingsV1'
$firewallMissing='Не определено'
$firewallBackup=ReadValue $firewallBackupPath $firewallBackupName
function ReadFirewallProfiles($store){
 $items=@(Get-NetFirewallProfile -PolicyStore $store)
 $states=@{}
 foreach($p in $items){$states[[string]$p.Name]=[string]$p.Enabled}
 if($items.Count -ne 3 -or @($firewallNames | Where-Object { !$states.ContainsKey($_) }).Count){
  throw 'Windows не вернула все три профиля брандмауэра'
 }
 return $states
}
function ReadFirewallBackup {
 $saved=$firewallBackup | ConvertFrom-Json
 foreach($name in $firewallNames){
  if($saved.Local.$name -notin @('True','False') -or $saved.Active.$name -notin @('True','False')){
   throw 'Не удалось прочитать прежние настройки брандмауэра'
  }
 }
 return $saved
}
function ConfirmFirewallProfiles($expected){
 for($attempt=0;$attempt -lt 3;$attempt++){
  if($attempt -gt 0){Start-Sleep -Milliseconds 500}
  try{$actual=ReadFirewallProfiles 'ActiveStore'}catch{if($attempt -eq 2){throw};continue}
  if(@($firewallNames | Where-Object { $actual[$_] -ne $expected[$_] }).Count -eq 0){return $actual}
 }
 throw 'Действующая политика брандмауэра отличается от запрошенной. Проверь GPO/MDM'
}");
                if (query) s.AppendLine("$profiles=ReadFirewallProfiles 'ActiveStore';");
                else if (!defaults)
                    s.AppendLine(@"
if($firewallBackup -eq $firewallMissing){
 $local=ReadFirewallProfiles 'PersistentStore'
 $active=ReadFirewallProfiles 'ActiveStore'
 foreach($name in $firewallNames){
  if($local[$name] -notin @('True','False') -or $active[$name] -notin @('True','False')){
   throw 'Не удалось сохранить прежние настройки брандмауэра'
  }
 }
 $firewallBackup=@{Local=$local;Active=$active} | ConvertTo-Json -Compress
 if(-not(Test-Path -LiteralPath $firewallBackupPath)){New-Item -Path $firewallBackupPath -Force | Out-Null}
 New-ItemProperty -LiteralPath $firewallBackupPath -Name $firewallBackupName -Value $firewallBackup -PropertyType String -Force | Out-Null
 if((ReadValue $firewallBackupPath $firewallBackupName) -cne $firewallBackup){throw 'Не удалось сохранить прежние настройки брандмауэра'}
}
$null=ReadFirewallBackup
Set-NetFirewallProfile -Profile $firewallNames -Enabled False -PolicyStore PersistentStore
$profiles=ConfirmFirewallProfiles @{Domain='False';Private='False';Public='False'}
");
                else
                    s.AppendLine(@"
if($firewallBackup -eq $firewallMissing){throw 'Прежние настройки брандмауэра не сохранены. Откат недоступен.'}
$saved=ReadFirewallBackup
$expected=@{}
foreach($name in $firewallNames){$expected[$name]=[string]$saved.Active.$name}
foreach($name in $firewallNames){
 Set-NetFirewallProfile -Profile $name -Enabled $saved.Local.$name -PolicyStore PersistentStore
}
$local=ReadFirewallProfiles 'PersistentStore'
if(@($firewallNames | Where-Object { $local[$_] -ne $saved.Local.$_ }).Count){throw 'Windows не подтвердила откат локальных профилей брандмауэра'}
$profiles=ConfirmFirewallProfiles $expected
Remove-ItemProperty -LiteralPath $firewallBackupPath -Name $firewallBackupName
$firewallBackup=ReadValue $firewallBackupPath $firewallBackupName
");
                s.AppendLine("foreach($name in $firewallNames){$name+'='+$profiles[$name]};'Backup='+[int]($firewallBackup -ne $firewallMissing);");
            }
            else if(group=="admin")
            {

                foreach(var p in AdminPolicies)
                {
                    string expected=Value(defaults?p.Default:p.Bars);string value=(defaults?p.Default:p.Bars).HasValue?expected:"$null";
                    if(p.Modern)s.AppendLine("if(Supported '"+p.Name+"'){");
                    if(!query)s.AppendLine("Put $system '"+p.Name+"' "+value+";");
                    s.AppendLine("'"+p.Name+"='+(ReadValue $system '"+p.Name+"');");
                    if(p.Modern)s.AppendLine("}else{'"+p.Name+"=Недоступно в этой Windows'}");
                }
                if (query)
                    s.AppendLine("try{$os=Get-CimInstance Win32_OperatingSystem -OperationTimeoutSec 5;if($os.LastBootUpTime){'Boot='+$os.LastBootUpTime.ToUniversalTime().Ticks}}catch{'BootWarning=Не удалось прочитать время загрузки Windows (WMI). '+$_.Exception.Message.Replace([char]13,' ').Replace([char]10,' ')};");
                else s.AppendLine("'BARS_RESTART_REQUIRED';");
            }
            else
            {
                if(!query)s.AppendLine("if($domainController){throw 'На контроллере домена локальный профиль паролей не применяется. Используй доменную политику'};");
                s.AppendLine(@"$windowsDirectory=[Environment]::GetFolderPath([Environment+SpecialFolder]::Windows)
$policyTempRoot=Join-Path $windowsDirectory 'Temp'
$temp=Join-Path $policyTempRoot ('bars-policy-'+[guid]::NewGuid().ToString('N'))
$previousTemp=$env:TEMP
$previousTmp=$env:TMP
$acl=New-Object System.Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true,$false)
$operatorSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
foreach($sid in @('S-1-5-18','S-1-5-32-544',$operatorSid) | Select-Object -Unique){
 $identity=New-Object Security.Principal.SecurityIdentifier($sid)
 $rule=New-Object Security.AccessControl.FileSystemAccessRule($identity,'FullControl','ContainerInherit,ObjectInherit','None','Allow')
 $acl.AddAccessRule($rule)
}
try {[IO.Directory]::CreateDirectory($temp,$acl)|Out-Null}
catch {throw ('Политика паролей: не удалось создать временную папку. '+$_.Exception.Message)}
function InvokePasswordPolicy($stage,[string[]]$arguments){
 $log=Join-Path $temp 'secedit.log'
 if(Test-Path -LiteralPath $log){Remove-Item -LiteralPath $log -Force}
 $output=@(& (Join-Path $env:windir 'System32\secedit.exe') @arguments /log $log /quiet)
 $code=$LASTEXITCODE
 if($code -eq 0){return}
 if($code -eq 740){
  $failure=[InvalidOperationException]::new(('Политика паролей: '+$stage+' (secedit, код 740). Windows требует права администратора для проверки и применения.'))
  $failure.Data['BarsNeedsElevation']=$true
  throw $failure
 }
 $details=@()
 if(Test-Path -LiteralPath $log){
  try {
   $lines=@(Get-Content -LiteralPath $log | Where-Object {$_ -match '\S'})
   $problems=@($lines | Where-Object {$_ -match '(?i)error|failed|denied|ошиб|отказ|не удалось'})
   $details=if($problems.Count){@($problems | Select-Object -Last 6)}else{@($lines | Select-Object -Last 6)}
  }catch{}
 }
 if(!$details.Count){$details=@($output | Where-Object {$_ -match '\S'} | Select-Object -Last 4)}
 throw ('Политика паролей: '+$stage+' (secedit, код '+$code+'). '+($details -join ' '))
}
function ReadPolicies($file){
 if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw 'Политика паролей: Windows не создала файл экспорта.'}
 $values=@{};$section=''
 foreach($line in Get-Content -LiteralPath $file){
  if($line -match '^\s*\[(.+)\]\s*$'){$section=$matches[1]}
  elseif($section -eq 'System Access' -and $line -match '^\s*(\w+)\s*=\s*(.+)$'){$values[$matches[1]]=$matches[2].Trim()}
 }
 return $values
}
try {
$env:TEMP=$temp
$env:TMP=$temp
$export=Join-Path $temp 'export.inf'
$exportArgs=@('/export','/cfg',$export,'/areas','SECURITYPOLICY')
" + (query ? "if($domainMember){$exportArgs+='/mergedpolicy'}" : "") + @"
InvokePasswordPolicy 'не удалось прочитать исходные настройки' $exportArgs
$before=ReadPolicies $export;
");
                if (query)
                {
                    string keys = string.Join(",", PasswordPolicies.Where(p => !p.Modern).Select(p => "'" + p.Name + "'"));
                    s.AppendLine("$missing=@(@(" + keys + ") | Where-Object { !$before.ContainsKey($_) });");
                    s.AppendLine(@"if($missing.Count){
 $source=if($domainMember){'объединённая политика домена и компьютера'}else{'локальная политика компьютера'}
 throw ('Политика паролей: в экспорте secedit ('+$source+') отсутствуют параметры раздела [System Access]: '+($missing -join ', ')+'.')
}");
                }
                if(!query)
                {
                    s.AppendLine("$desired=@{};");
                    foreach(var p in PasswordPolicies.Where(p=>!p.Modern))s.AppendLine("$desired['"+p.Name+"']="+Value(defaults?p.Default:p.Bars)+";");
                    if(!defaults)s.AppendLine("$desired['MaximumPasswordAge']=-1;"); // secedit represents unlimited age as -1, while the UI displays 0.
                    // Read the operating system's own factory template, never apply the full template.
                    if(defaults)s.AppendLine("$factory=ReadPolicies (Join-Path $env:windir 'inf\\defltbase.inf');foreach($key in @($desired.Keys)){if(-not $factory.ContainsKey($key)){throw ('Windows не предоставила стандартное значение '+$key)};$desired[$key]=$factory[$key]}");
                    s.AppendLine("$lines=@('[Unicode]','Unicode=yes','[Version]','signature=\"$CHICAGO$\"','Revision=1','[System Access]');foreach($key in $desired.Keys){$lines+=($key+' = '+$desired[$key])};$cfg=Join-Path $temp 'profile.inf';[IO.File]::WriteAllLines($cfg,$lines,[Text.Encoding]::Unicode); InvokePasswordPolicy 'не удалось применить настройки' @('/configure','/db',(Join-Path $temp 'profile.sdb'),'/cfg',$cfg,'/areas','SECURITYPOLICY');");
                    foreach(var p in PasswordPolicies.Where(p=>p.Modern)){s.AppendLine("if(Supported '"+p.Name+"'){Put $sam '"+p.Name+"' "+((defaults?p.Default:p.Bars).HasValue?Value(defaults?p.Default:p.Bars):"$null")+"}else{'"+p.Name+"=Недоступно в этой Windows'}");}
                    s.AppendLine("Remove-Item -LiteralPath $export -Force;InvokePasswordPolicy 'не удалось прочитать настройки после применения' @('/export','/cfg',$export,'/areas','SECURITYPOLICY');$after=ReadPolicies $export;foreach($key in $desired.Keys){$actual=$after[$key];$expected=[string]$desired[$key];if($key -eq 'MaximumPasswordAge'){if($actual -eq '-1'){$actual='0'};if($expected -eq '-1'){$expected='0'}};if($actual -ne $expected){if(!$actual){$actual='нет значения'};throw ('Политика паролей: Windows не подтвердила '+$key+'. Ожидалось '+$expected+', получено '+$actual+'.')}};$before=$after;");
                }
                foreach(var p in PasswordPolicies)s.AppendLine(p.Modern?"'"+p.Name+"='+$(if(Supported '"+p.Name+"'){ReadValue $sam '"+p.Name+"'}else{'Недоступно в этой Windows'});":"'"+p.Name+"='+$before['"+p.Name+"'];");
                s.AppendLine("}finally{$env:TEMP=$previousTemp;$env:TMP=$previousTmp;if(Test-Path -LiteralPath $temp){try{Remove-Item -LiteralPath $temp -Recurse -Force}catch{Write-Verbose ('Не удалось очистить временную папку политик: '+$_.Exception.Message)}}};");
            }
            return s.ToString();
        }
        internal static string QueryScript(bool profile = false, bool includeFolders = true, bool nativeDomainRole = false)
        {
            var query = new StringBuilder("$barsMetadata=@{};");
            foreach (string group in new[] { "admin", "passwords", "firewall", "smartscreen", "folders" })
            {
                if (!includeFolders && group == "folders") continue;
                if (profile) query.Append("$barsGroupClock=[Diagnostics.Stopwatch]::StartNew();");
                query.Append("try{$lines=& {" + Script("query",group,true,nativeDomainRole) + "};foreach($line in $lines){'" +
                    group + ".'+$line}}catch{'" + group + ".Error='+$_.Exception.Message.Replace([char]13,' ').Replace([char]10,' ');" +
                    "if($_.Exception.Data['BarsNeedsElevation']){'" + group + ".NeedsElevation=1'}}");
                if (profile) query.Append("finally{'BARS_PROFILE." + group + "='+$barsGroupClock.ElapsedMilliseconds}");
                query.Append(';');
            }
            return query.ToString();
        }
        private static LibraryInstallResult RunScript(string script,Action<string> progress,string phase,bool cancellableRead=false,bool cooperativeCancellation=false){const string marker="BARS_SETTINGS_ERROR=";var result=WindowsComponents.Run("$ProgressPreference='SilentlyContinue';try{"+script+"}catch{[Console]::WriteLine('"+marker+"'+$_.Exception.Message)}",progress,cancellableRead,phase,cooperativeCancellation);int error=result.Message.IndexOf(marker,StringComparison.Ordinal);if(error>=0)throw new InvalidOperationException(result.Message.Substring(error+marker.Length).Trim());return result;}
        internal static LibraryInstallResult Run(string data,Action<string> progress)
        {
            var parts=(data??"").Split(':');if(parts.Length!=2)throw new InvalidDataException("Неверный запрос настроек");
            if(parts[1]=="power")return PowerSchemeSettings.Run(parts[0],progress);
            if(parts[1]=="kiosk")return KioskTouchSettings.Run(parts[0],progress);
            if(parts[1]=="certificates")return MintsifryCertificates.Run(parts[0],progress);
            if(parts[0]=="query" && parts[1]=="folders") return BarsFolderPermissions.Query();
            if(parts[1]=="folders" && (parts[0]=="apply" || parts[0]=="defaults"))
                return FolderPermissionBackup.Run(parts[0]=="defaults",
                    ()=>RunScript(BarsFolderPermissions.Script(true),progress,OperationPhase(data),false,true),progress);
            if(parts[0]=="query"&&(parts[1]=="all"||parts[1]=="all-profile"||parts[1]=="quick"||parts[1]=="quick-profile"))
            {
                bool profile = parts[1].EndsWith("-profile", StringComparison.Ordinal);
                bool includeFolders = parts[1].StartsWith("all", StringComparison.Ordinal);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var result=RunScript(QueryScript(profile, includeFolders: false, nativeDomainRole: true),progress,OperationPhase(data),true);
                if (profile) result.Message += Environment.NewLine + "BARS_PROFILE.powershell=" + clock.ElapsedMilliseconds;
                clock.Restart();
                try{result.Message+=Environment.NewLine+KioskTouchSettings.Run("query",null).Message;}
                catch(Exception ex){result.Message+=Environment.NewLine+"kiosk.Error="+ex.Message.Replace("\r"," ").Replace("\n"," ");}
                if (profile) result.Message += Environment.NewLine + "BARS_PROFILE.kiosk=" + clock.ElapsedMilliseconds;
                clock.Restart();
                try
                {
                    string status = PowerSchemeSettings.Run("query").Message;
                    result.Message += Environment.NewLine + "power." + status.Replace("\n", "\npower.");
                }
                catch (Exception ex) { result.Message += Environment.NewLine + "power.Error=" + ex.Message.Replace("\r", " ").Replace("\n", " "); }
                if (profile) result.Message += Environment.NewLine + "BARS_PROFILE.power=" + clock.ElapsedMilliseconds;
                try { result.Message += Environment.NewLine + MintsifryCertificates.Run("query", null).Message; }
                catch (Exception ex) { result.Message += Environment.NewLine + "certificates.Error=" + ex.Message.Replace('\r', ' ').Replace('\n', ' '); }
                if (includeFolders)
                {
                    clock.Restart();
                    foreach (var line in BarsFolderPermissions.Query().Message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        result.Message += Environment.NewLine + "folders." + line;
                    if (profile) result.Message += Environment.NewLine + "BARS_PROFILE.folders=" + clock.ElapsedMilliseconds;
                }
                return result;
            }
            return RunScript(Script(parts[0],parts[1],nativeDomainRole: true),progress,OperationPhase(data), parts[0] == "query",
                parts[0] == "apply" && parts[1] == "folders");
        }
    }
}
