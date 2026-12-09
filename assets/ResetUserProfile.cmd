@echo off
setlocal DisableDelayedExpansion
if /i "%~1"=="--bars-reset-staged" if /i "%BARS_RESET_STAGE%"=="%~f0" goto run_reset
:prepare_reset
set "BARS_RESET_STAGE=%TEMP%\bars-profile-reset-%RANDOM%-%RANDOM%.cmd"
if exist "%BARS_RESET_STAGE%" goto prepare_reset
copy /y "%~f0" "%BARS_RESET_STAGE%" >nul
if errorlevel 1 goto reset_copy_failed
rem Chain to the temporary copy. The original CMD can then be deleted with the profile.
"%BARS_RESET_STAGE%" --bars-reset-staged
:reset_copy_failed
pause
exit /b 1
:run_reset
set "BARS_PROFILE_RESET_FILE=%~f0"
set "BARS_RESET_POWERSHELL=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "BARS_RESET_POWERSHELL=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
cd /d "%SystemRoot%"
setlocal EnableDelayedExpansion
(
    "!BARS_RESET_POWERSHELL!" -NoLogo -NoProfile -Command "$text = [IO.File]::ReadAllText($env:BARS_PROFILE_RESET_FILE, [Text.Encoding]::UTF8); & ([scriptblock]::Create($text.Substring($text.LastIndexOf('# BARS_PROFILE_RESET_BODY', [StringComparison]::Ordinal)))); exit $LASTEXITCODE"
    set "BARS_RESET_RESULT=!errorlevel!"
    pause
    start "" /b "!BARS_RESET_POWERSHELL!" -NoProfile -NonInteractive -WindowStyle Hidden -Command "Start-Sleep -Milliseconds 500; $path = $env:BARS_PROFILE_RESET_FILE; if ([IO.Path]::GetDirectoryName($path) -eq $env:TEMP.TrimEnd([char]92) -and [IO.Path]::GetFileName($path) -match '^bars-profile-reset-[0-9]+-[0-9]+[.]cmd$') { try { [IO.File]::Delete($path) } catch [IO.DirectoryNotFoundException] {} }"
    exit /b !BARS_RESET_RESULT!
)
# BARS_PROFILE_RESET_BODY
$ErrorActionPreference = 'Stop'

function Get-ResetItem {
    param([string] $path)
    try { $item = Get-Item -LiteralPath $path -Force }
    catch [System.Management.Automation.ItemNotFoundException] { return }
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Пропущена ссылка: $path"
    }
    return $item
}

function Remove-ResetEntry {
    param([string] $path, [string] $root, [switch] $removeLinks)
    $absolute = [IO.Path]::GetFullPath($path)
    $prefix = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    if (!$absolute.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Путь вне папки сброса: $absolute"
    }
    try { $item = Get-Item -LiteralPath $absolute -Force }
    catch [System.Management.Automation.ItemNotFoundException] { return }
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        if (!$removeLinks) { throw "Пропущена ссылка: $absolute" }
        if ($item.PSIsContainer) { [IO.Directory]::Delete($absolute, $false) }
        else { [IO.File]::Delete($absolute) }
        return
    }
    if ($item.PSIsContainer) {
        foreach ($child in Get-ChildItem -LiteralPath $absolute -Force) {
            Remove-ResetEntry $child.FullName $root -removeLinks:$removeLinks
        }
        [IO.Directory]::Delete($absolute, $false)
    } else {
        Remove-Item -LiteralPath $absolute -Force
    }
}

function Remove-EmptyResetDirectory([string] $path, [string] $root) {
    if (!(Get-ChildItem -LiteralPath $path -Force | Select-Object -First 1)) {
        Remove-ResetEntry $path $root
    }
}

function Clear-ManagerUserProfile([string] $root, [string] $historyKey, [bool] $fullReset) {
    $errors = [Collections.Generic.List[string]]::new()
    $stateFiles = @('theme.txt', 'services.xml', 'services.xml.lock', 'install-profiles.xml', 'bundle-root.txt',
        'library-source.txt', 'library-catalog.xml', 'paused-library-selection.xml', 'logs-source-folder.txt', 'service-executable-directory.txt',
        'workstation-password.bin', 'admin-setup-restart.txt')
    $tempNames = ($stateFiles | ForEach-Object { [regex]::Escape($_) + '\.' }) -join '|'
    $generatedFiles = '^(?:software-password-.+\.bin|(?:' + $tempNames + '|\.profile-reset-)[0-9a-f]{32}\.tmp)$'

    try { $parent = Get-ResetItem $root }
    catch { $errors.Add($_.Exception.Message); return $errors }
    if ($parent) {
        foreach ($profileName in 'Менеджер автоматизации Барс', 'ServiceManager3000') {
            if ($fullReset -and $profileName -eq 'Менеджер автоматизации Барс') { continue }
            try { $profileDirectory = Get-ResetItem (Join-Path $root $profileName) }
            catch { $errors.Add($_.Exception.Message); continue }
            if (!$profileDirectory) { continue }
            $profilePath = $profileDirectory.FullName
            foreach ($name in $stateFiles + @('LibraryReports', 'SoftwareCache')) {
                try { Remove-ResetEntry (Join-Path $profilePath $name) $profilePath }
                catch { $errors.Add($_.Exception.Message) }
            }
            try {
                foreach ($setting in (Get-ChildItem -LiteralPath $profilePath -Force -File | Where-Object Name -Match $generatedFiles)) {
                    Remove-ResetEntry $setting.FullName $profilePath
                }
            } catch { $errors.Add($_.Exception.Message) }

            try {
                $transfers = Get-ResetItem (Join-Path $profilePath 'BundleTransfers')
                if ($transfers) {
                    foreach ($queue in (Get-ChildItem -LiteralPath $transfers.FullName -Force -Directory | Where-Object Name -Match '^[0-9A-F]{64}$')) {
                        try {
                            [void](Get-ResetItem $queue.FullName)
                            foreach ($entry in 'active.lock', 'transfer.log', 'transfer.previous.log', 'receipts') {
                                Remove-ResetEntry (Join-Path $queue.FullName $entry) $profilePath
                            }
                            Remove-EmptyResetDirectory $queue.FullName $profilePath
                        } catch { $errors.Add($_.Exception.Message) }
                    }
                    Remove-EmptyResetDirectory $transfers.FullName $profilePath
                }
            } catch { $errors.Add($_.Exception.Message) }
        }

        try {
            $diagnostics = Get-ResetItem (Join-Path $root 'Diagnostics')
            if ($diagnostics) {
                foreach ($pattern in 'profile-*.txt', 'native-startup-*.txt') {
                    foreach ($trace in Get-ChildItem -LiteralPath $diagnostics.FullName -Force -File -Filter $pattern) {
                        Remove-ResetEntry $trace.FullName $root
                    }
                }
                Remove-EmptyResetDirectory $diagnostics.FullName $root
            }
        } catch { $errors.Add($_.Exception.Message) }
    }

    try { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($historyKey, $false) }
    catch { $errors.Add($_.Exception.Message) }
    if ($parent -and $fullReset -and !$errors.Count) {
        try { Remove-ResetEntry (Join-Path $root 'Менеджер автоматизации Барс') $root -removeLinks }
        catch { $errors.Add($_.Exception.Message) }
    }
    return $errors
}

function Clear-ManagerMachineData {
    param([string] $programFiles, [string] $programData)
    if ([string]::IsNullOrWhiteSpace($programFiles) -or [string]::IsNullOrWhiteSpace($programData)) {
        throw 'Не удалось определить папки Program Files и ProgramData.'
    }
    $running = Get-Process -Name 'Bars.Automation.Manager','Bars.Automation.Manager.*' -ErrorAction SilentlyContinue
    if ($running) { throw 'На компьютере ещё запущен менеджер. Закрой его и повтори очистку.' }
    $errors = [Collections.Generic.List[string]]::new()
    try {
        if (Get-ResetItem $programFiles) {
            Remove-ResetEntry (Join-Path $programFiles 'Менеджер автоматизации Барс Startup Cache') $programFiles
        }
    } catch { $errors.Add($_.Exception.Message) }

    try {
        $vendor = Join-Path $programData 'BARS'
        $shared = Join-Path $vendor 'Manager'
        if ((Get-ResetItem $programData) -and (Get-ResetItem $vendor) -and (Get-ResetItem $shared)) {
            foreach ($name in 'LibraryLogs', 'SoftwareLogs', 'SoftwareApprovals') {
                try { Remove-ResetEntry (Join-Path $shared $name) $shared }
                catch { $errors.Add($_.Exception.Message) }
            }
        }
    } catch { $errors.Add($_.Exception.Message) }
    if ($errors.Count) { throw ($errors -join [Environment]::NewLine) }
}

function Clear-ManagerTemporaryLaunches([string] $temp) {
    if (Get-ResetItem $temp) {
        foreach ($directory in (Get-ChildItem -LiteralPath $temp -Force -Directory | Where-Object Name -Match '^bars-manager-[0-9]+-[0-9]+$')) {
            Remove-ResetEntry $directory.FullName $temp
        }
    }
}

function Invoke-ManagerMachineReset {
    $programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
    $programData = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData)
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = [Security.Principal.WindowsPrincipal]::new($identity)
        $isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } finally { $identity.Dispose() }
    if ($isAdmin) { Clear-ManagerMachineData $programFiles $programData; return }

    $definitions = foreach ($name in 'Get-ResetItem', 'Remove-ResetEntry', 'Clear-ManagerMachineData') {
        $body = (Get-Command $name -CommandType Function).Definition
        "function $name {`n$body`n}"
    }
    $run = @'
$ErrorActionPreference = 'Stop'
try {
    Clear-ManagerMachineData ([Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)) `
        ([Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData))
    exit 0
} catch {
    Write-Host $_.Exception.Message
    [void](Read-Host 'Нажми Enter, чтобы закрыть окно')
    exit 1
}
'@
    $command = ($definitions -join [Environment]::NewLine) + [Environment]::NewLine + $run
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $worker = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList '-NoProfile','-EncodedCommand',$encoded -Verb RunAs -Wait -PassThru
    try {
        if ($worker.ExitCode -ne 0) { throw 'Общие данные менеджера не удалось очистить полностью.' }
    } finally { $worker.Dispose() }
}

Write-Host '1 — Сбросить настройки и историю текущего пользователя.'
Write-Host '2 — Полностью очистить данные менеджера на компьютере.'
[string]$mode = Read-Host 'Выбери 1 или 2. Другой ответ отменит очистку'
$mode = $mode.Trim()
if ($mode -notin @('1', '2')) { Write-Host 'Сброс отменён.'; exit 0 }
$fullReset = $mode -eq '2'
$question = if ($fullReset) {
    'Будут удалены вся папка профиля менеджера со всеми файлами, общие журналы и кэш запуска. Введи ДА для подтверждения'
} else { 'Сбросить настройки, историю и кэш менеджера для текущего пользователя? Введи ДА для подтверждения' }
[string]$answer = Read-Host $question
if ($answer.Trim() -notin @('ДА', 'YES')) { Write-Host 'Сброс отменён.'; exit 0 }

$mutex = $null
$ownsMutex = $false
try {
    $mutex = [Threading.Mutex]::new($false, 'Local\BARS.AutomationManager.Interactive')
    try { $ownsMutex = $mutex.WaitOne(0) }
    catch [Threading.AbandonedMutexException] { $ownsMutex = $true }
    if (!$ownsMutex) { Write-Host 'Сначала полностью закрой менеджер и запусти файл ещё раз.'; exit 2 }
    $local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    if ([string]::IsNullOrWhiteSpace($local)) { throw 'Папка локальных данных пользователя недоступна.' }
    if ($fullReset) {
        Invoke-ManagerMachineReset
        Clear-ManagerTemporaryLaunches ([IO.Path]::GetTempPath())
    }
    $issues = @(Clear-ManagerUserProfile (Join-Path $local 'BARS') 'Software\BARS\Менеджер автоматизации Барс' $fullReset)
    if ($issues.Count) {
        Write-Host 'Часть данных не удалось очистить.'
        foreach ($issue in $issues) { Write-Host "  $issue" }
        exit 1
    }
    if ($fullReset) { Write-Host 'Полная очистка данных менеджера завершена.' }
    else { Write-Host 'Настройки, история и кэш менеджера очищены.' }
    exit 0
} catch {
    Write-Host ('Очистка не завершена. ' + $_.Exception.Message)
    exit 1
} finally {
    if ($ownsMutex) { $mutex.ReleaseMutex() }
    if ($mutex) { $mutex.Dispose() }
}
