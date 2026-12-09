param([Parameter(Mandatory)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'

function Assert-Reset([bool] $condition, [string] $description) {
    if (!$condition) { throw $description }
}

function Run-ResetFixture([string] $answer, [string] $mode = '1', [string] $scriptFile = $externalCmd) {
    $arguments = '/d /s /c ""' + $scriptFile + '""'
    $start = [Diagnostics.ProcessStartInfo]::new($env:ComSpec, $arguments)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = [IO.Path]::GetDirectoryName($scriptFile)
    $start.RedirectStandardInput = $true
    $start.EnvironmentVariables['BARS_RESET_TEST_LOCAL'] = $scratch
    $start.EnvironmentVariables['BARS_RESET_TEST_PF'] = $programFiles
    $start.EnvironmentVariables['BARS_RESET_TEST_PD'] = $programData
    $start.EnvironmentVariables['BARS_RESET_TEST_TEMP'] = $launchTemp
    $start.EnvironmentVariables['TEMP'] = $launchTemp
    $start.EnvironmentVariables['TMP'] = $launchTemp
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.StandardInput.WriteLine($mode)
        $process.StandardInput.WriteLine($answer)
        $process.StandardInput.WriteLine()
        $process.StandardInput.Close()
        if (!$process.WaitForExit(15000)) { $process.Kill(); $process.WaitForExit(); throw 'Reset fixture timed out.' }
        return $process.ExitCode
    } finally { $process.Dispose() }
}

$id = [Guid]::NewGuid().ToString('N')
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$scratch = Join-Path $temp ('bars-user-reset-' + $id)
$userRoot = Join-Path $scratch 'BARS'
$current = Join-Path $userRoot 'Менеджер автоматизации Барс'
$legacy = Join-Path $userRoot 'ServiceManager3000'
$outside = Join-Path $scratch 'Other application'
$externalCmd = Join-Path $scratch 'ResetFixture.cmd'
$programFiles = Join-Path $scratch 'Program Files'
$programData = Join-Path $scratch 'ProgramData'
$launchTemp = Join-Path $scratch 'Private Temp'
$history = 'Software\BARS\Tests\Reset-' + $id
$fixtureMutex = 'Local\BARS.ResetTest.' + $id
$reparse = Join-Path $current 'SoftwareCache\linked'
$utf8 = [Text.UTF8Encoding]::new($false)
try {
    [void][IO.Directory]::CreateDirectory($launchTemp)
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($AssemblyPath))
    $generator = $assembly.GetType('ServiceTool.UserProfileReset', $true).GetMethod('WriteTo', [Reflection.BindingFlags]'NonPublic,Static')
    $generatorArgs = [object[]]@($current.PSObject.BaseObject)
    $cmd = $generator.Invoke($null, $generatorArgs)
    Assert-Reset ((Test-Path -LiteralPath $cmd) -and $cmd.EndsWith('.cmd')) 'Launching the generator produces a runnable CMD.'
    $original = [IO.File]::ReadAllText($cmd, $utf8)
    Assert-Reset ($original.StartsWith('@echo off') -and $original.Contains('Настройки, история и кэш менеджера очищены.')) 'The generated CMD contains the expected Unicode script.'
    $timestamp = [IO.File]::GetLastWriteTimeUtc($cmd)
    $null = $generator.Invoke($null, $generatorArgs)
    Assert-Reset ([IO.File]::GetLastWriteTimeUtc($cmd) -eq $timestamp) 'An unchanged CMD is reused at subsequent startups.'
    [IO.File]::WriteAllText($cmd, 'outdated')
    $null = $generator.Invoke($null, $generatorArgs)
    Assert-Reset ([IO.File]::ReadAllText($cmd, $utf8) -ceq $original) 'An outdated CMD is replaced.'
    [IO.File]::Delete($cmd)
    $null = $generator.Invoke($null, $generatorArgs)
    Assert-Reset (Test-Path -LiteralPath $cmd) 'A deleted CMD is recreated.'

    $replacement = '$local = $env:BARS_RESET_TEST_LOCAL'
    $fixture = $original.Replace('$local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)', $replacement).
        Replace("'Software\BARS\Менеджер автоматизации Барс'", "'$history'").
        Replace("'Local\BARS.AutomationManager.Interactive'", "'$fixtureMutex'").
        Replace('[Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)', '$env:BARS_RESET_TEST_PF').
        Replace('[Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData)', '$env:BARS_RESET_TEST_PD').
        Replace('([IO.Path]::GetTempPath())', '$env:BARS_RESET_TEST_TEMP').
        Replace('$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)', '$false').
        Replace("'Bars.Automation.Manager','Bars.Automation.Manager.*'", "'Bars.ResetFixture.$id'").
        Replace(' -Verb RunAs -Wait', ' -Wait')
    Assert-Reset ($fixture.Contains($replacement) -and $fixture.Contains("'$history'") -and $fixture.Contains("'$fixtureMutex'")) 'The runnable fixture targets only isolated paths and registry keys.'
    Assert-Reset (!$fixture.Contains('::GetFolderPath(') -and !$fixture.Contains('::GetTempPath()') -and !$fixture.Contains('-Verb RunAs')) 'The full-reset fixture cannot request elevation or resolve real special folders.'
    [IO.File]::WriteAllText($externalCmd, $fixture, $utf8)

    $transfer = Join-Path $current ('BundleTransfers\' + ('A' * 64))
    $clear = @(
        (Join-Path $current 'theme.txt'), (Join-Path $current 'bundle-root.txt'), (Join-Path $current 'services.xml.lock'),
        (Join-Path $current 'service-executable-directory.txt'),
        (Join-Path $current 'admin-setup-restart.txt'), (Join-Path $current ('admin-setup-restart.txt.' + $id + '.tmp')),
        (Join-Path $current 'workstation-password.bin'), (Join-Path $current ('workstation-password.bin.' + $id + '.tmp')),
        (Join-Path $current 'library-catalog.xml'), (Join-Path $current 'software-password-fixture.bin'),
        (Join-Path $current ('services.xml.' + $id + '.tmp')), (Join-Path $current ('.profile-reset-' + $id + '.tmp')),
        (Join-Path $current 'SoftwareCache\cached.dat'), (Join-Path $current 'LibraryReports\report.txt'),
        (Join-Path $legacy 'services.xml'), (Join-Path $legacy 'install-profiles.xml'),
        (Join-Path $transfer 'transfer.log'), (Join-Path $transfer 'receipts\receipt.xml'),
        (Join-Path $userRoot 'Diagnostics\profile-123.txt'), (Join-Path $userRoot 'Diagnostics\native-startup-123.txt')
    )
    $keep = @(
        (Join-Path $current 'signing.json'), (Join-Path $current 'UninstallBackups\user-file.txt'),
        (Join-Path $transfer 'recovery\last-copy.bak'), (Join-Path $userRoot 'Diagnostics\other-app.txt'),
        (Join-Path $outside 'keep.txt'), (Join-Path $outside '_barsmanager\service.dtk'),
        (Join-Path $outside '_soft\_SQL\SQL Server 2022\service.dtk')
    )
    foreach ($file in $clear + $keep) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        [IO.File]::WriteAllText($file, 'fixture')
    }
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($history + '\SqlServers')
    try { $key.SetValue('fixture', 1) } finally { $key.Dispose() }
    Assert-Reset ((Run-ResetFixture 'NO') -eq 0) 'Declining the reset exits normally.'
    Assert-Reset (Test-Path -LiteralPath $clear[0]) 'Declining leaves the files intact.'

    $mutex = [Threading.Mutex]::new($false, $fixtureMutex)
    try {
        Assert-Reset ($mutex.WaitOne(0)) 'The fixture holds the same exclusive mutex as the program.'
        try { Assert-Reset ((Run-ResetFixture 'YES') -eq 2) 'An open manager prevents the reset.' }
        finally { $mutex.ReleaseMutex() }
    } finally { $mutex.Dispose() }
    Assert-Reset (Test-Path -LiteralPath $clear[0]) 'The locked program profile is intact.'

    $null = New-Item -ItemType Junction -Path $reparse -Target $outside
    Assert-Reset ((Run-ResetFixture 'YES') -eq 1) 'A junction is reported as a partial reset.'
    Assert-Reset (Test-Path -LiteralPath (Join-Path $outside 'keep.txt')) 'The reset never follows the junction.'
    [IO.Directory]::Delete($reparse, $false)
    Assert-Reset ((Run-ResetFixture 'YES') -eq 0) 'Retried reset clears the remainder.'
    foreach ($file in $clear) { Assert-Reset (!(Test-Path -LiteralPath $file)) ('Expected cleanup of ' + $file) }
    foreach ($file in $keep + @($cmd)) { Assert-Reset (Test-Path -LiteralPath $file) ('Expected preservation of ' + $file) }
    Assert-Reset (!(Test-Path -LiteralPath (Join-Path 'HKCU:\' $history))) 'The private registry branch is removed.'
    Assert-Reset ((Run-ResetFixture 'YES') -eq 0) 'Repeating the reset on an empty profile succeeds.'

    $machineFiles = @(
        (Join-Path $programFiles 'Менеджер автоматизации Барс Startup Cache\abc\manager.exe'),
        (Join-Path $programData 'BARS\Manager\LibraryLogs\library.log'),
        (Join-Path $programData 'BARS\Manager\SoftwareLogs\software.log'),
        (Join-Path $programData 'BARS\Manager\SoftwareApprovals\approval.json'),
        (Join-Path $launchTemp 'bars-manager-301-1024\custom-manager.exe')
    )
    $unrelated = @(
        (Join-Path $programFiles 'DataKrat\Bars\Local.config'),
        (Join-Path $programData 'ДатаКрат\Барс\SkiLocal.config'),
        (Join-Path $programData 'BARS\Manager\DefaultAssociations\defaults.xml'),
        (Join-Path $programData 'BARS\OtherProgram\log.txt'),
        (Join-Path $launchTemp 'Other Tool\payload.exe'),
        (Join-Path $legacy 'UninstallBackups\restore.txt')
    )
    foreach ($file in $machineFiles + $unrelated) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        [IO.File]::WriteAllText($file, 'fixture')
    }
    [IO.File]::WriteAllText($cmd, $fixture, $utf8)
    [IO.File]::WriteAllText((Join-Path $current 'extra-file.txt'), 'unknown file')
    $null = New-Item -ItemType Junction -Path (Join-Path $current 'linked') -Target $outside
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($history + '\SqlServers')
    $key.Dispose()
    Assert-Reset ((Run-ResetFixture 'NO' '2' $cmd) -eq 0) 'Full cleanup can be declined.'
    Assert-Reset ((Test-Path -LiteralPath $cmd) -and (Test-Path -LiteralPath $machineFiles[0])) 'Declining keeps both the full profile and the startup cache.'
    Assert-Reset ((Run-ResetFixture 'YES' '2' $cmd) -eq 0) 'Full cleanup can remove the directory containing its own CMD.'
    Assert-Reset (!(Test-Path -LiteralPath $current)) 'The entire current profile directory is gone.'
    foreach ($file in $machineFiles) { Assert-Reset (!(Test-Path -LiteralPath $file)) ('Expected full cleanup of ' + $file) }
    foreach ($file in $unrelated + @((Join-Path $outside 'keep.txt'))) { Assert-Reset (Test-Path -LiteralPath $file) ('Expected preservation of ' + $file) }
    foreach ($file in $keep | Where-Object { $_ -like (Join-Path $outside '*service.dtk') }) {
        Assert-Reset (Test-Path -LiteralPath $file) ('Full reset leaves the kit file in place: ' + $file)
    }
    Assert-Reset (!(Test-Path -LiteralPath (Join-Path 'HKCU:\' $history))) 'The full reset cleans the private registry branch.'
    Assert-Reset ((Run-ResetFixture 'YES' '2') -eq 0) 'An independent copy can repeat the full cleanup.'
    $null = $generator.Invoke($null, $generatorArgs)
    Assert-Reset ([IO.File]::ReadAllText($cmd, $utf8) -ceq $original) 'The next startup recreates the original command file in a clean profile.'
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ((Get-ChildItem -LiteralPath $launchTemp -Filter 'bars-profile-reset-*.cmd') -and $watch.ElapsedMilliseconds -lt 4000) {
        Start-Sleep -Milliseconds 50
    }
    Assert-Reset (!(Get-ChildItem -LiteralPath $launchTemp -Filter 'bars-profile-reset-*.cmd')) 'The temporary command copies are deleted after exit.'
    Write-Output 'PASS: initial CMD creation, both cleanup modes, self-deletion, restart, shared worker, registry, blocked running manager, and preserved BARS configs and external folders.'
} finally {
    if (Test-Path -LiteralPath $reparse) { [IO.Directory]::Delete($reparse, $false) }
    $fullLink = Join-Path $current 'linked'
    if (Test-Path -LiteralPath $fullLink) { [IO.Directory]::Delete($fullLink, $false) }
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($history, $false)
    if ([IO.Path]::GetDirectoryName($scratch).TrimEnd('\') -eq $temp.TrimEnd('\') -and (Test-Path -LiteralPath $scratch)) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
