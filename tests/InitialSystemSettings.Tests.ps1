param([Parameter(Mandatory=$true)][string]$ScriptFolder)
$ErrorActionPreference='Stop'
$folder=$ScriptFolder
foreach($file in Get-ChildItem -LiteralPath $folder -Filter '*-*.ps1' | Where-Object {$_.Name -match '^(query|apply|defaults)-'}){
 $tokens=$null;$errors=$null;[Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$tokens,[ref]$errors)|Out-Null
 if($errors.Count){throw ($file.Name+': '+($errors.Message -join '; '))}
}
function Get-CimInstance($ClassName){if($ClassName -eq 'Win32_OperatingSystem'){return [pscustomobject]@{Caption='Test Windows';ProductType=1}};return [pscustomobject]@{DomainRole=0;PartOfDomain=[bool]$script:domainMember}}
$script:registry=@{}
function Get-Item($LiteralPath){if($LiteralPath -notlike 'HKLM:\*'){throw 'Unexpected registry path'};$key=New-Object PSObject -Property @{Path=$LiteralPath};$key|Add-Member ScriptMethod GetValueNames {$prefix=$this.Path+'|';return @($script:registry.Keys|Where-Object {$_.StartsWith($prefix)}|ForEach-Object {$_.Substring($prefix.Length)})};$key|Add-Member ScriptMethod GetValue {param($name) return $script:registry[$this.Path+'|'+$name]};return $key}
function New-Item($Path,[switch]$Force){if($Path -notlike 'HKLM:\*'){throw 'Unexpected write path'}}
function New-ItemProperty($LiteralPath,$Name,$Value,$PropertyType,[switch]$Force){$script:registry[$LiteralPath+'|'+$Name]=[string]$Value}
function Remove-ItemProperty($LiteralPath,$Name,$ErrorAction){$script:registry.Remove($LiteralPath+'|'+$Name)}
$script:profiles=@('Domain','Private','Public')|ForEach-Object {[pscustomobject]@{Name=$_;Enabled=$true}}
$script:profiles[0].Enabled=$false
$script:profiles[2].Enabled=$true
function Set-NetFirewallProfile($Profile,$Enabled,$PolicyStore){
 if($PolicyStore -ne 'PersistentStore'){throw 'Expected local store'}
 if(@($Profile | Where-Object {$_ -notin @('Domain','Private','Public')}).Count){throw 'Wrong profiles'}
 $script:firewallWrites++
 foreach($p in $script:profiles | Where-Object Name -In $Profile){
  $p.Enabled=[bool]::Parse($Enabled)
 }
}
function Start-Sleep($Milliseconds){if($Milliseconds -ne 500){throw 'Unexpected verification delay'};$script:firewallWaits++}
function Get-NetFirewallProfile($PolicyStore){
 if($PolicyStore -eq 'PersistentStore'){return $script:profiles}
 if($PolicyStore -ne 'ActiveStore'){throw 'Expected effective profile store'}
 $script:firewallReads++
 return $script:profiles | ForEach-Object {
  $state=if($_.Name -eq $script:forcedFirewallProfile -and ($script:forceUntil -eq 0 -or $script:firewallReads -le $script:forceUntil)){$true}
      else{$_.Enabled}
  [pscustomobject]@{Name=$_.Name;Enabled=$state}
 }
}
$script:realtime=$true;$script:blocked=$false
foreach($group in @('admin','firewall','smartscreen')){foreach($mode in @('query','apply','defaults')){
 $s=[IO.File]::ReadAllText((Join-Path $folder ($mode+'-'+$group+'.ps1')))
 $result=& ([scriptblock]::Create($s))
 if($group -eq 'admin' -and $mode -eq 'apply' -and $script:registry['HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System|EnableLUA'] -ne '0'){throw 'UAC profile not applied'}
 if($group -eq 'admin' -and $mode -eq 'defaults' -and $script:registry['HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System|EnableLUA'] -ne '1'){throw 'UAC default not restored'}
 if($group -eq 'firewall' -and $mode -eq 'apply' -and @($script:profiles | Where-Object Enabled).Count -ne 0){throw 'Firewall profiles not disabled'}
 if($group -eq 'firewall' -and $mode -eq 'defaults' -and
    ('Domain=False' -notin $result -or 'Private=True' -notin $result -or 'Public=True' -notin $result -or
     'Backup=0' -notin $result)){throw 'Mixed firewall configuration was not restored'}
 if($group -eq 'smartscreen' -and $mode -eq 'apply' -and $script:registry['HKLM:\SOFTWARE\Policies\Microsoft\Windows\System|EnableSmartScreen'] -ne '0'){throw 'SmartScreen not disabled'}
 if($group -eq 'smartscreen' -and $mode -eq 'defaults' -and ($script:registry.ContainsKey('HKLM:\SOFTWARE\Policies\Microsoft\Windows\System|EnableSmartScreen') -or $script:registry.ContainsKey('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer|SmartScreenEnabled') -or 'Backup=0' -notin $result)){throw 'Absent SmartScreen settings not restored'}
 Write-Output ('Mock passed: '+$mode+' '+$group)
}}
$screenPolicy='HKLM:\SOFTWARE\Policies\Microsoft\Windows\System|EnableSmartScreen'
$screenLevel='HKLM:\SOFTWARE\Policies\Microsoft\Windows\System|ShellSmartScreenLevel'
$screenLocal='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer|SmartScreenEnabled'
$screenBackup='HKLM:\SOFTWARE\BARS\Manager\SmartScreen|OriginalSettingsV1'
$script:registry[$screenPolicy]='1'
$script:registry[$screenLevel]='Block'
$script:registry[$screenLocal]='RequireAdmin'
$applyScreen=[scriptblock]::Create([IO.File]::ReadAllText((Join-Path $folder 'apply-smartscreen.ps1')))
$queryScreen=[scriptblock]::Create([IO.File]::ReadAllText((Join-Path $folder 'query-smartscreen.ps1')))
$restoreScreen=[scriptblock]::Create([IO.File]::ReadAllText((Join-Path $folder 'defaults-smartscreen.ps1')))
$null=& $applyScreen
$saved=$script:registry[$screenBackup]
if(!$saved){throw 'SmartScreen original snapshot missing'}
$null=& $applyScreen
$screenState=@(& $queryScreen)
if($script:registry[$screenBackup] -cne $saved -or 'Policy=0' -notin $screenState -or 'Local=Off' -notin $screenState -or 'Backup=1' -notin $screenState -or $script:registry[$screenLevel] -ne 'Block'){throw 'SmartScreen apply or verification did not preserve the original snapshot and unrelated policy'}
$null=& $restoreScreen
$null=& $restoreScreen
$screenState=@(& $queryScreen)
if('Backup=0' -notin $screenState -or 'Policy=1' -notin $screenState -or 'Local=RequireAdmin' -notin $screenState -or $script:registry[$screenLevel] -ne 'Block'){throw 'SmartScreen rollback did not restore the custom values'}
Write-Output 'Mock passed: SmartScreen preserves custom values, keeps first snapshot, and supports repeated rollback.'
$firewallBackupKey='HKLM:\SOFTWARE\BARS\Manager\Firewall|OriginalSettingsV1'
$firewall=[IO.File]::ReadAllText((Join-Path $folder 'apply-firewall.ps1'))
$firewallRestore=[IO.File]::ReadAllText((Join-Path $folder 'defaults-firewall.ps1'))
$script:firewallWrites=0
try{
 & ([scriptblock]::Create($firewallRestore)) | Out-Null
 throw 'Expected rollback without a snapshot to be rejected'
}catch{if($_.Exception.Message -notlike '*Откат недоступен*'){throw}}
if($script:firewallWrites -ne 0){throw 'Rollback without a snapshot wrote a profile'}
& ([scriptblock]::Create($firewall)) | Out-Null
$savedFirewall=$script:registry[$firewallBackupKey]
& ([scriptblock]::Create($firewall)) | Out-Null
if(!$savedFirewall -or $savedFirewall -cne $script:registry[$firewallBackupKey]){throw 'Repeated apply lost the first firewall snapshot'}
$script:registry[$firewallBackupKey]='{"Local":{},"Active":{}}'
$script:firewallWrites=0
try{
 & ([scriptblock]::Create($firewall)) | Out-Null
 throw 'Expected an invalid firewall snapshot to be rejected'
}catch{if($_.Exception.Message -notlike '*Не удалось прочитать прежние настройки*'){throw}}
if($script:firewallWrites -ne 0){throw 'Apply with an invalid backup wrote a profile'}
$script:registry[$firewallBackupKey]=$savedFirewall
$script:forcedFirewallProfile='Public'
$script:firewallReads=0;$script:firewallWrites=0;$script:firewallWaits=0;$script:forceUntil=0
try{
 & ([scriptblock]::Create($firewall)) | Out-Null
 throw 'Expected policy override to fail'
}catch{
 if($_.Exception.Message -notlike 'Действующая политика брандмауэра отличается*'){throw}
}
if($script:firewallReads -ne 3 -or $script:firewallWrites -ne 1 -or $script:firewallWaits -ne 2){throw 'Policy override retries must be bounded and read-only'}
$script:firewallReads=0;$script:firewallWrites=0;$script:firewallWaits=0;$script:forceUntil=2
$retried=& ([scriptblock]::Create($firewall))
if('Public=False' -notin $retried -or $script:firewallReads -ne 3 -or $script:firewallWrites -ne 1){throw 'Delayed profile read did not converge'}
$script:forcedFirewallProfile=$null
if($savedFirewall -cne $script:registry[$firewallBackupKey]){throw 'Policy failure discarded the saved profiles'}
$script:forcedFirewallProfile='Domain'
$script:forceUntil=0
try{
 & ([scriptblock]::Create($firewallRestore)) | Out-Null
 throw 'Expected GPO to prevent confirmation of the original effective profiles'
}catch{if($_.Exception.Message -notlike 'Действующая политика брандмауэра отличается*'){throw}}
if($savedFirewall -cne $script:registry[$firewallBackupKey]){throw 'Blocked rollback discarded the saved profiles'}
$script:forcedFirewallProfile=$null
$restoredFirewall=& ([scriptblock]::Create($firewallRestore))
if('Backup=0' -notin $restoredFirewall){throw 'Retry did not restore the original profiles'}
Write-Output 'Mock passed: firewall mixed rollback, repeated apply, bounded readback and domain policy override.'
Write-Output 'Syntax of all generated Windows PowerShell scripts passed. Mock changes only.'
# Test the password-policy template with a fake secedit command; never call the real utility.
$script:passwords=@{MinimumPasswordAge='3';MaximumPasswordAge='20';MinimumPasswordLength='9';PasswordComplexity='1';PasswordHistorySize='4';ClearTextPassword='0';LockoutBadCount='7'}
$script:seceditError=0
function Fake-SecEdit {
 if($env:TEMP -ne $env:TMP -or !(Test-Path -LiteralPath $env:TEMP -PathType Container) -or $env:TEMP -notlike '*bars-policy-*'){
  throw 'The child command must use the private, existing policy workspace'
 }
 if($script:seceditError){
  $log=$args[[array]::IndexOf($args,'/log')+1]
  [IO.File]::WriteAllLines($log,@('Начало','Ошибка: проверка локальной политики','Сеанс завершён'),[Text.Encoding]::Unicode)
  $global:LASTEXITCODE=$script:seceditError
  return
 }
 $cfg=$args[[array]::IndexOf($args,'/cfg')+1]
 if($args[0] -eq '/export'){
  $script:lastMerged='/mergedpolicy' -in $args
  $lines=@('[System Access]')
  if(!$script:lastMerged -or ($script:domainMember -and !$script:emptyDomainExport)){
   foreach($key in $script:passwords.Keys){
    $value=$script:passwords[$key]
    if($script:lastMerged -and $key -eq 'MinimumPasswordLength'){$value=12}
    $lines+=($key+' = '+$value)
   }
  }
  [IO.File]::WriteAllLines($cfg,$lines,[Text.Encoding]::Unicode)
 }
 elseif($args[0] -eq '/configure'){foreach($line in Get-Content -LiteralPath $cfg){if($line -match '^(\w+) = (-?\d+)$'){$script:passwords[$matches[1]]=$matches[2]}}}
 else{throw 'Unexpected fake secedit command'}
 $global:LASTEXITCODE=0
}
foreach($mode in @('query','apply','defaults')){
 $s=[IO.File]::ReadAllText((Join-Path $folder ($mode+'-passwords.ps1')))
 if(($mode -eq 'query') -ne $s.Contains('/mergedpolicy')){throw 'Expected effective password-policy export only for verification'}
 $s=$s.Replace("& (Join-Path `$env:windir 'System32\secedit.exe')",'Fake-SecEdit')
 $s=$s.Replace('[IO.Directory]::CreateDirectory($temp,$acl)','[IO.Directory]::CreateDirectory($temp)')
 $s=$s.Replace('Join-Path $windowsDirectory ''Temp''','[IO.Path]::GetTempPath()')
 if($s.Contains('secedit.exe')){throw 'Unmocked secedit reference'}
 $oldTemp=$env:TEMP;$oldTmp=$env:TMP
 $invalidTemp=Join-Path $oldTemp 'BARS-NonexistentProfile\AppData\Temp'
 $env:TEMP=$invalidTemp;$env:TMP=$invalidTemp
 try {
  $s=$s.Replace('[IO.Path]::GetTempPath()',"'"+$folder.Replace("'","''")+"'")
  $returned=@(& ([scriptblock]::Create($s)))
  if($mode -eq 'query' -and ($script:lastMerged -or 'PasswordHistorySize=4' -notin $returned -or 'PasswordComplexity=1' -notin $returned)){throw 'Standalone policy read lost actual settings'}
  if($env:TEMP -ne $invalidTemp -or $env:TMP -ne $invalidTemp){throw 'TEMP and TMP were not restored'}
 }finally{$env:TEMP=$oldTemp;$env:TMP=$oldTmp}
 if($mode -eq 'apply' -and ($script:passwords.MaximumPasswordAge -ne '-1' -or $script:passwords.PasswordComplexity -ne '0')){throw 'Wrong BARS password profile'}
 if($mode -eq 'defaults' -and $script:passwords.MaximumPasswordAge -ne '42'){throw 'Factory password defaults not used'}
 if($script:passwords.LockoutBadCount -ne '7'){throw 'Unrelated policy changed'}
 Write-Output ('Mock passed: '+$mode+' passwords')
}
$query=[IO.File]::ReadAllText((Join-Path $folder 'query-passwords.ps1'))
$query=$query.Replace("& (Join-Path `$env:windir 'System32\secedit.exe')",'Fake-SecEdit')
$query=$query.Replace('[IO.Directory]::CreateDirectory($temp,$acl)','[IO.Directory]::CreateDirectory($temp)')
$query=$query.Replace('Join-Path $windowsDirectory ''Temp''',"'"+$folder.Replace("'","''")+"'")
if($query.Contains('secedit.exe')){throw 'Unmocked secedit reference'}
# Exercise the password group in the same output wrapper used by the form after Apply.
$allText=[IO.File]::ReadAllText((Join-Path $folder 'query-all.ps1'))
$allScript=[scriptblock]::Create($allText)
$groupTry=$allScript.Ast.Find({param($node)
 $node -is [Management.Automation.Language.TryStatementAst] -and $node.Body.Extent.Text.Contains("'passwords.'+")
},$true)
if(!$groupTry){throw 'Could not locate the form verification script'}
$groupCheck=$groupTry.Extent.Text.Replace("& (Join-Path $([char]36)env:windir 'System32\secedit.exe')",'Fake-SecEdit')
$groupCheck=$groupCheck.Replace('[IO.Directory]::CreateDirectory($temp,$acl)','[IO.Directory]::CreateDirectory($temp)')
$groupCheck=$groupCheck.Replace('Join-Path $windowsDirectory ''Temp''',"'"+$folder.Replace("'","''")+"'")
if($groupCheck.Contains('secedit.exe')){throw 'Unmocked secedit'}
$barsMetadata=@{}
$rows=@(& ([scriptblock]::Create($groupCheck)))
foreach($name in @('MinimumPasswordAge','MaximumPasswordAge','MinimumPasswordLength','PasswordComplexity','PasswordHistorySize','ClearTextPassword')){
 if(("passwords."+$name+'='+$script:passwords[$name]) -notin $rows){throw ("Full verification lost "+$name)}
}
$script:domainMember=$true
$domainResult=@(& ([scriptblock]::Create($query)))
if(!$script:lastMerged -or 'MinimumPasswordLength=12' -notin $domainResult){throw 'Domain override not observed'}
$script:emptyDomainExport=$true
try { & ([scriptblock]::Create($query)) | Out-Null; throw 'Incomplete export passed' }
catch { if($_.Exception.Message -notlike '*System Access*PasswordHistorySize*'){throw} }
$script:domainMember=$false
foreach($code in @(740,123)){
 $script:seceditError=$code
 $caught=''
 try { & ([scriptblock]::Create($query)) | Out-Null } catch { $caught=$_.Exception.Message }
 if($caught -notlike "*код $code*"){throw "Native failure $code was lost"}
 $expected=if($code -eq 740){'Windows требует права администратора'}else{'Ошибка: проверка локальной политики'}
 if(!$caught.Contains($expected)){throw "Native failure $code lost its explanation"}
}
Write-Output 'Mock passed: native password-policy failure includes stage, code, and explanation.'
