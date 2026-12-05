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

        internal static string Script(string operation,string group,bool sharedMetadata = false)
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
            if (query)
                s.AppendLine("if(-not $barsMetadata.ContainsKey('os')){$barsMetadata.os=Get-CimInstance Win32_OperatingSystem};'Windows='+$barsMetadata.os.Caption;");
            if (query || group == "passwords")
                s.AppendLine("if(-not $barsMetadata.ContainsKey('computer')){$barsMetadata.computer=Get-CimInstance Win32_ComputerSystem};$computer=$barsMetadata.computer;");
            if (query) s.AppendLine("'DomainJoined='+$computer.PartOfDomain;");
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
$policy='HKLM:\SOFTWARE\Policies\Microsoft\Windows\System';$explorer='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer';");
                if(!query)
                {
                    s.AppendLine("Put $policy 'EnableSmartScreen' "+(defaults?"$null":"0")+";");
                    s.AppendLine("Remove-ItemProperty -LiteralPath $policy -Name ShellSmartScreenLevel -ErrorAction SilentlyContinue;");
                    s.AppendLine("if(-not(Test-Path -LiteralPath $explorer)){New-Item -Path $explorer -Force|Out-Null};New-ItemProperty -LiteralPath $explorer -Name SmartScreenEnabled -Value '"+(defaults?"Warn":"Off")+"' -PropertyType String -Force|Out-Null;");
                    s.AppendLine("if((ReadValue $explorer 'SmartScreenEnabled') -ne '"+(defaults?"Warn":"Off")+"'){throw 'Windows не подтвердила настройку SmartScreen'};");
                }
                s.AppendLine("$p=ReadValue $policy 'EnableSmartScreen';$local=ReadValue $explorer 'SmartScreenEnabled';'Policy='+$p;'Local='+$local;'Mode='+$(if($p -eq '0'){'Отключён политикой'}elseif($p -eq '1'){'Включён политикой'}elseif($local -eq 'Off'){'Отключён'}else{'Включён'});");
                if(!query)s.AppendLine("'Настройка сохранена. Если окно предупреждения уже открыто, закрой его и запусти приложение заново. Доменные политики и MDM имеют приоритет.';");
            }
            else if(group=="firewall")
            {
                s.AppendLine(@"function ReadFirewallProfiles {
 $items=@(Get-NetFirewallProfile -PolicyStore ActiveStore)
 if($items.Count -ne 3 -or @('Domain','Private','Public' | Where-Object { $items.Name -notcontains $_ }).Count){
  throw 'Windows не вернула все три профиля брандмауэра'
 }
 return $items
}");
                if (query) s.AppendLine("$profiles=@(ReadFirewallProfiles);");
                else
                {
                    string expected = defaults ? "True" : "False";
                    s.AppendLine("Set-NetFirewallProfile -Profile Domain,Private,Public -Enabled "+expected+" -PolicyStore PersistentStore;");
                    s.AppendLine("$expected='"+expected+"';");
                    s.AppendLine(@"for($attempt=0;$attempt -lt 3;$attempt++){
 if($attempt -gt 0){Start-Sleep -Milliseconds 500}
 try{$profiles=@(ReadFirewallProfiles)}catch{if($attempt -eq 2){throw};continue}
 if(@($profiles | Where-Object {[string]$_.Enabled -ne $expected}).Count -eq 0){break}
}
if(@($profiles | Where-Object {[string]$_.Enabled -ne $expected}).Count){throw 'Действующая политика брандмауэра отличается от запрошенной. Проверь GPO/MDM'}");
                }
                s.AppendLine("foreach($p in $profiles){$p.Name+'='+$p.Enabled}");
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
                if(!query)s.AppendLine("'BARS_RESTART_REQUIRED';");
            }
            else
            {
                if(!query)s.AppendLine("if($computer.DomainRole -ge 4){throw 'На контроллере домена локальный профиль паролей не применяется. Используй доменную политику'};");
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
  throw ('Политика паролей: '+$stage+' (secedit, код 740). Windows требует права администратора для проверки и применения.')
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
" + (query ? "if($computer.PartOfDomain){$exportArgs+='/mergedpolicy'}" : "") + @"
InvokePasswordPolicy 'не удалось прочитать исходные настройки' $exportArgs
$before=ReadPolicies $export;
");
                if (query)
                {
                    string keys = string.Join(",", PasswordPolicies.Where(p => !p.Modern).Select(p => "'" + p.Name + "'"));
                    s.AppendLine("$missing=@(@(" + keys + ") | Where-Object { !$before.ContainsKey($_) });");
                    s.AppendLine(@"if($missing.Count){
 $source=if($computer.PartOfDomain){'объединённая политика домена и компьютера'}else{'локальная политика компьютера'}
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
        internal static string QueryScript(bool profile = false)
        {
            var query = new StringBuilder("$barsMetadata=@{};");
            foreach (string group in new[] { "admin", "passwords", "firewall", "smartscreen", "folders" })
            {
                if (profile) query.Append("$barsGroupClock=[Diagnostics.Stopwatch]::StartNew();");
                query.Append("try{$lines=& {" + Script("query",group,true) + "};foreach($line in $lines){'" +
                    group + ".'+$line}}catch{'" + group + ".Error='+$_.Exception.Message.Replace([char]13,' ').Replace([char]10,' ')}");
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
            if(parts[0]=="query"&&(parts[1]=="all"||parts[1]=="all-profile"))
            {
                bool profile = parts[1] == "all-profile";
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var result=RunScript(QueryScript(profile),progress,OperationPhase(data),true);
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
                return result;
            }
            return RunScript(Script(parts[0],parts[1]),progress,OperationPhase(data), parts[0] == "query",
                parts[0] == "apply" && parts[1] == "folders");
        }
    }
}
