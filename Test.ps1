param([string] $BuildDirectory, [switch] $Sign, [string] $ReferenceAssemblies, [switch] $UtilitySmoke, [switch] $SoftwareSmoke, [switch] $Audit, [switch] $LayoutAudit, [switch] $FindingsAudit, [switch] $BundleWorkflow, [switch] $BarsSql, [switch] $ProfileReset, [switch] $DevExpress, [string[]] $UiSuites, [switch] $ServiceInstallation, [switch] $Interactive, [string] $ZipCrcLibrary)
$ErrorActionPreference = 'Stop'
$taskCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $taskCompiler)) {
    $taskCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $taskCompiler)) { throw 'Не найден компилятор .NET Framework.' }
$taskSource = Join-Path $PSScriptRoot 'src'
$taskTests = Join-Path $PSScriptRoot 'tests'
$taskAssets = Join-Path $PSScriptRoot 'assets'
$taskBuild = if ([String]::IsNullOrWhiteSpace($BuildDirectory)) {
    Join-Path ([IO.Path]::GetTempPath()) ('sm3t-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
} else {
    [IO.Path]::GetFullPath($BuildDirectory)
}
New-Item -ItemType Directory -Path $taskBuild -Force | Out-Null
if ([String]::IsNullOrWhiteSpace($ReferenceAssemblies)) {
    $ReferenceAssemblies = & (Join-Path $PSScriptRoot 'tools\Prepare-References.ps1')
}
$taskDialogIcon = Join-Path $taskBuild 'Bars-window.ico'
& (Join-Path $PSScriptRoot 'tools\New-WindowIcon.ps1') -Source (Join-Path $taskAssets 'Bars.ico') -Destination $taskDialogIcon
$taskPackage = Join-Path $taskBuild 'package'
& (Join-Path $PSScriptRoot 'Build.ps1') -OutputDirectory $taskPackage -Sign:$Sign -ReferenceAssemblies $ReferenceAssemblies -ZipCrcLibrary $ZipCrcLibrary
$taskVersionMatch = [regex]::Match((Get-Content -LiteralPath (Join-Path $taskSource 'AssemblyInfo.cs') -Raw), 'AssemblyFileVersion\("([0-9.]+)"\)')
if (-not $taskVersionMatch.Success) { throw 'Не найдена версия сборки в AssemblyInfo.cs.' }
$taskPackageName = 'Bars.Automation.Manager.' + ([version]$taskVersionMatch.Groups[1].Value).ToString(3) + '.exe'
$taskPackageAssembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $taskPackage $taskPackageName)))
foreach ($taskArchitecture in @('x86','x64')) {
    $taskResource = $taskPackageAssembly.GetManifestResourceStream("BARS.Helper.$taskArchitecture")
    $taskResourceOutput = [IO.File]::Create((Join-Path $taskBuild "Installer.$taskArchitecture.exe"))
    try { $taskResource.CopyTo($taskResourceOutput) } finally { $taskResourceOutput.Dispose(); $taskResource.Dispose() }
}

$taskRunner = Join-Path $taskBuild 'TestDesktopRunner.exe'
if (!$Interactive) {
    & (Join-Path $PSScriptRoot 'tools\Build-TestDesktopRunner.ps1') -OutputPath $taskRunner
}

$taskFailures = New-Object 'System.Collections.Generic.List[string]'
function Invoke-TaskTests([string] $taskName, [string] $taskMain, [string[]] $taskInputs) {
    $taskOutput = Join-Path $taskBuild ($taskName + '.exe')
    $taskArguments = @('/nologo', '/target:exe', '/platform:anycpu', '/utf8output', '/codepage:65001', "/out:$taskOutput", "/main:$taskMain", '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Xml.dll', '/reference:System.Data.dll', '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll', '/reference:System.IO.Compression.dll',  '/reference:System.Configuration.Install.dll', '/reference:System.ServiceProcess.dll', '/reference:System.Security.dll', '/reference:System.Web.Extensions.dll','/reference:System.Management.dll', "/win32manifest:$(Join-Path $taskSource 'app.manifest')", "/resource:$(Join-Path $taskAssets 'BarsHeader.png'),BARS.Logo.png", "/resource:$(Join-Path $taskAssets 'BarsHeaderDark.png'),BARS.Logo.Dark.png", "/resource:$(Join-Path $taskAssets '12-novyy-god-300dpi.png'),BARS.NewYear.png", "/resource:$taskDialogIcon,BARS.Icon.ico", "/resource:$(Join-Path $taskAssets 'AnyDesk.png'),BARS.AnyDesk.png", "/resource:$(Join-Path $taskAssets 'RuDesktop.png'),BARS.RuDesktop.png", "/resource:$(Join-Path $taskAssets 'BundleManifest.json'),BARS.BundleManifest.json")
    # This VM fixture invokes the x86 vendor AssemblyInstaller in-process.
    if ($taskName -in @('WorkstationAccessPreview', 'JournalDesignPreview')) { $taskArguments += '/target:winexe' }
    if ($taskName -eq 'ServiceProfileCompatibilityVmTests') { $taskArguments += '/platform:x86' }
    $taskArguments += "/resource:$(Join-Path $taskAssets 'Polina.jpg'),BARS.PolinaPortrait.jpg"
    $taskArguments += "/resource:$(Join-Path $taskAssets 'FerrisHappy.png'),BARS.FerrisHappy.png"
    $taskArguments += "/resource:$(Join-Path $taskAssets 'DevExpressLegacyGac.bin'),BARS.DevExpressLegacyGac"
    $taskArguments += "/resource:$(Join-Path $taskAssets 'DevExpressModernGac.bin'),BARS.DevExpressModernGac"
    $taskArguments += "/resource:$(Join-Path $taskAssets 'DevExpressModernGac.config'),BARS.DevExpressModernGacConfig"
    $taskArguments += "/resource:$(Join-Path $taskAssets 'DevExpressGacResources.bin'),BARS.DevExpressGacResources"
    $taskArguments += "/resource:$(Join-Path $PSScriptRoot 'CHANGELOG.md'),BARS.Changelog.md"
    foreach ($asset in Get-ChildItem -LiteralPath (Join-Path $taskAssets "About") -Filter "*.png" -File) {
        $taskArguments += "/resource:$($asset.FullName),BARS.About.$($asset.Name)"
    }
    $taskArguments += "/resource:$(Join-Path $taskAssets 'BarsIcon.png'),BARS.StartupIcon.png"
    $taskArguments += "/resource:$(Join-Path $taskAssets 'TableIcons.png'),BARS.TableIcons.png"
    foreach ($cert in Get-ChildItem -LiteralPath (Join-Path $taskAssets 'MintsifryCertificates') -File -Filter '*.cer') {
        $taskArguments += "/resource:$($cert.FullName),BARS.Mintsifry.$($cert.Name)"
    }
    foreach ($event in @('Completed', 'Error', 'Attention')) {
        $taskArguments += "/resource:$(Join-Path $taskAssets ('notification-' + $event.ToLowerInvariant() + '.wav')),BARS.Sound.$event.wav"
    }
    $taskArguments += "/resource:$(Join-Path $taskAssets 'ResetUserProfile.cmd'),BARS.ResetUserProfile"
    $taskArguments += "/resource:$(Join-Path $taskAssets 'VcArchive7za.bin'),BARS.VcArchive7za"
    if ($ZipCrcLibrary) { $taskArguments += "/resource:$((Get-Item -LiteralPath $ZipCrcLibrary).FullName),BARS.ZipCrc" }
    $taskArguments += "/resource:$(Join-Path $taskAssets 'BarsControlSigner.cer'),BARS.WorkstationControlSigner"
    $taskArguments = @('/noconfig','/nostdlib+',"/reference:$(Join-Path $ReferenceAssemblies 'mscorlib.dll')") + @($taskArguments | ForEach-Object {
        if ($_.StartsWith('/reference:')) { "/reference:$(Join-Path $ReferenceAssemblies $_.Substring(11))" } else { $_ }
    })
    foreach ($taskArchitecture in @('x86','x64')) { $taskArguments += "/resource:$(Join-Path $taskBuild "Installer.$taskArchitecture.exe"),BARS.Helper.$taskArchitecture" }
    $taskArguments += '/define:BARS_TEST'
    & $taskCompiler @taskArguments @taskInputs
    if ($LASTEXITCODE -ne 0) { $taskFailures.Add($taskName); Write-Warning "Не удалось собрать $taskName"; return }
    # Surface UI-thread exceptions in stderr instead of leaving a modal dialog on the desktop.
    [IO.File]::WriteAllText(($taskOutput + '.config'), '<configuration><system.windows.forms jitDebugging="true"/></configuration>')
    $stdout = Join-Path $taskBuild ($taskName + '.out.txt')
    $stderr = Join-Path $taskBuild ($taskName + '.err.txt')
    $timeout = if ($taskName -eq 'KitRuntimeCloudTests') { 1020000 } elseif ($taskName -in @('PhysicalViewportAudit','ToolsLongLifetimeTests')) { 900000 } elseif ($taskName -eq 'LayoutFitTests') { 360000 } elseif ($taskName -in @('ResponsiveLayoutTests','DownloadProgressTests','InkAlignmentTests','FooterUniformityTests','WorkstationPasswordTests') -or ($taskName -eq 'DevExpressArchiveTests' -and $env:BARS_DEVEXPRESS_TEST_ARCHIVES)) { 240000 } else { 90000 }
    $start = @{
        FilePath = $taskOutput
        WindowStyle = 'Hidden'
        PassThru = $true
        RedirectStandardOutput = $stdout
        RedirectStandardError = $stderr
    }
    $wait = $timeout
    if (!$Interactive) {
        $start.FilePath = $taskRunner
        $start.ArgumentList = @(('"' + $taskOutput + '"'), $timeout)
        $wait += 15000
    }
    $process = Start-Process @start
    try {
        $null = $process.Handle
        $expired = !$process.WaitForExit($wait)
        if ($expired) { $process.Kill(); $process.WaitForExit() }
        if ($expired -or (!$Interactive -and $process.ExitCode -eq 124)) {
            $taskFailures.Add($taskName)
            Write-Warning "Истекло время теста $taskName"
        }
        elseif ($process.ExitCode -ne 0) {
            $taskFailures.Add($taskName)
            Write-Warning "Ошибка проверок $taskName"
        }
        Get-Content -LiteralPath $stdout,$stderr -Encoding OEM
    } finally { $process.Dispose() }
}

function Invoke-ScriptTest([string] $name, [hashtable] $parameters) {
    try { & (Join-Path $taskTests $name) @parameters }
    catch {
        $taskFailures.Add($name)
        Write-Warning ("Ошибка проверок {0}: {1}" -f $name, $_.Exception.Message)
    }
}

$taskUiSources = @(Get-ChildItem -LiteralPath $taskSource -File -Filter '*.cs' | ForEach-Object FullName)
if ($ServiceInstallation) {
    foreach ($name in @('ServiceInstallProfileTests','HttpServiceConfigurationTests','ServiceRemovalRecoveryTests','ServiceRemovalCancellationTests')) {
        $entry = if ($name.StartsWith('ServiceRemoval')) { 'ServiceTool.' + $name } else { $name }
        Invoke-TaskTests $name $entry ($taskUiSources + (Join-Path $taskTests ($name + '.cs')))
    }
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    return
}
if ($UiSuites) {
    foreach ($name in $UiSuites) {
        if ($name -notmatch '^[A-Za-z][A-Za-z0-9]+$') { throw "Недопустимое имя набора UI: $name" }
        $test = Join-Path $taskTests ($name + '.cs')
        if (!(Test-Path -LiteralPath $test -PathType Leaf)) { throw "Набор UI не найден: $name" }
        if ($name -eq 'BundleUpdateTests') { & (Join-Path $taskTests 'New-BundleFixtures.ps1') -OutputDirectory (Join-Path $taskBuild 'package-fixtures') }
        Invoke-TaskTests $name ("ServiceTool." + $name) ($taskUiSources + $test)
    }
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    return
}
if ($DevExpress) {
    foreach ($name in @('DevExpressArchiveTests','LibraryManagerTests','LibraryMaintenanceTests','LibraryCancellationTests','BundleTransportTests')) {
        Invoke-TaskTests $name ("ServiceTool." + $name) ($taskUiSources + (Join-Path $taskTests ($name + '.cs')))
    }
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    return
}
if ($ProfileReset) {
    & (Join-Path $taskTests 'UserProfileReset.Tests.ps1') -AssemblyPath (Join-Path $taskPackage $taskPackageName)
    Invoke-TaskTests 'UserGuideTests' 'ServiceTool.UserGuideTests' ($taskUiSources + (Join-Path $taskTests 'UserGuideTests.cs'))
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    return
}
if ($BarsSql) {
    foreach ($name in @('BarsSqlDiscoveryTests','BarsSqlConfigurationTests','ServiceSqlTests','UserGuideTests')) {
        Invoke-TaskTests $name ("ServiceTool." + $name) ($taskUiSources + (Join-Path $taskTests ($name + '.cs')))
    }
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    return
}
if ($FindingsAudit) {
    Invoke-TaskTests 'DeepWorkflowTests' 'ServiceTool.DeepWorkflowTests' ($taskUiSources + (Join-Path $taskTests 'DeepWorkflowTests.cs'))
    Invoke-TaskTests 'FullAuditFindingsTests' 'ServiceTool.FullAuditFindingsTests' ($taskUiSources + (Join-Path $taskTests 'FullAuditFindingsTests.cs'))
    Invoke-TaskTests 'Audit2393Tests' 'ServiceTool.Audit2393Tests' ($taskUiSources + (Join-Path $taskTests 'Audit2393Tests.cs'))
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    return
}
if ($BundleWorkflow) {
    foreach ($name in @('ReleaseNotesTests','ReleaseAuditTests','Audit2393Tests','BundleUiRevisionTests','BundleTests','BundleTransportTests','BundleMirrorTests','BundleFailureTests','SqlManagerTests','GuideDpiTests','UserGuideTests')) {
        Invoke-TaskTests $name ("ServiceTool." + $name) ($taskUiSources + (Join-Path $taskTests ($name + '.cs')))
    }
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    return
}

if ($LayoutAudit) {
    foreach ($name in @('LogArchiveUiTests','ResponsiveLayoutTests','PhysicalViewportAudit','DownloadProgressTests')) {
        Invoke-TaskTests $name ("ServiceTool." + $name) ($taskUiSources + (Join-Path $taskTests ($name + '.cs')))
    }
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    return
}
if ($Audit) {
    $auditFailures = @()
    foreach ($name in @('AuditRegressionTests','NavigationTests','ThemeTests','GridViewportTests','TouchGridTests','TouchTextTests','ComboStabilityTests','LogArchivePolishTests','LogArchiveTests','DotNetPresentationTests','SoftwareMaintenanceTests','BundleMirrorTests','BundleUiRevisionTests')) {
        try { Invoke-TaskTests $name ("ServiceTool." + $name) ($taskUiSources + (Join-Path $taskTests ($name + '.cs'))) }
        catch { $auditFailures += $name; Write-Warning $_.Exception.Message }
    }
    if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
    if ($auditFailures.Count) { throw ("Не пройдены проверки: " + ($auditFailures -join ", ")) }
    Write-Output "Проверки повторного аудита пройдены: $taskBuild"
    return
}

$taskCore = Join-Path $taskSource 'ServiceCore.cs'
$taskManagement = Join-Path $taskSource 'ServiceManagement.cs'
Invoke-TaskTests 'CoreTests' 'CoreTests' @($taskCore, (Join-Path $taskTests 'CoreTests.cs'))
Invoke-TaskTests 'ManagementTests' 'ManagementTests' @($taskCore, $taskManagement, (Join-Path $taskSource 'HttpServiceConfiguration.cs'),
    (Join-Path $taskSource 'ServiceInstallProfile.cs'), (Join-Path $taskSource 'ApplicationStorage.cs'),
    (Join-Path $taskTests 'ManagementTests.cs'))
Invoke-TaskTests 'ManagedServiceStoreTests' 'ManagedServiceStoreTests' @($taskCore, (Join-Path $taskSource 'ApplicationStorage.cs'), (Join-Path $taskSource 'ManagedServiceStore.cs'), (Join-Path $taskTests 'ManagedServiceStoreTests.cs'))
Invoke-TaskTests 'BarsSqlConfigurationTests' 'ServiceTool.BarsSqlConfigurationTests' ($taskUiSources + (Join-Path $taskTests 'BarsSqlConfigurationTests.cs'))
Invoke-TaskTests 'BarsSqlDiscoveryTests' 'ServiceTool.BarsSqlDiscoveryTests' ($taskUiSources + (Join-Path $taskTests 'BarsSqlDiscoveryTests.cs'))
Invoke-TaskTests 'ServiceSqlTests' 'ServiceTool.ServiceSqlTests' ($taskUiSources + (Join-Path $taskTests 'ServiceSqlTests.cs'))
Invoke-ScriptTest 'UserProfileReset.Tests.ps1' @{AssemblyPath = (Join-Path $taskPackage $taskPackageName)}
Invoke-TaskTests 'NavigationTests' 'ServiceTool.NavigationTests' ($taskUiSources + (Join-Path $taskTests 'NavigationTests.cs'))
Invoke-TaskTests 'ReviewRegressionTests' 'ServiceTool.ReviewRegressionTests' ($taskUiSources + (Join-Path $taskTests 'ReviewRegressionTests.cs'))
Invoke-ScriptTest 'WindowsFeatureCommands.Tests.ps1' @{AssemblyPath = (Join-Path $taskPackage $taskPackageName)}
Invoke-TaskTests 'UtilityModuleTests' 'ServiceTool.UtilityModuleTests' ($taskUiSources + (Join-Path $taskTests 'UtilityModuleTests.cs'))
if ($UtilitySmoke) { Invoke-TaskTests 'UtilitySmokeTests' 'ServiceTool.UtilitySmokeTests' ($taskUiSources + (Join-Path $taskTests 'UtilitySmokeTests.cs')) }
Invoke-TaskTests 'SoftwareTests' 'ServiceTool.SoftwareTests' ($taskUiSources + (Join-Path $taskTests 'SoftwareTests.cs'))
Invoke-TaskTests 'SoftwareMaintenanceTests' 'ServiceTool.SoftwareMaintenanceTests' ($taskUiSources + (Join-Path $taskTests 'SoftwareMaintenanceTests.cs'))
Invoke-TaskTests 'LayoutFitTests' 'ServiceTool.LayoutFitTests' ($taskUiSources + (Join-Path $taskTests 'LayoutFitTests.cs'))
Invoke-TaskTests 'ResponsiveLayoutTests' 'ServiceTool.ResponsiveLayoutTests' ($taskUiSources + (Join-Path $taskTests 'ResponsiveLayoutTests.cs'))
Invoke-TaskTests 'HeaderStyleTests' 'ServiceTool.HeaderStyleTests' ($taskUiSources + (Join-Path $taskTests 'HeaderStyleTests.cs'))
Invoke-TaskTests 'RapidSelectionTests' 'ServiceTool.RapidSelectionTests' ($taskUiSources + (Join-Path $taskTests 'RapidSelectionTests.cs'))
Invoke-TaskTests 'StartupModeUiTests' 'ServiceTool.StartupModeUiTests' ($taskUiSources + (Join-Path $taskTests 'StartupModeUiTests.cs'))
Invoke-TaskTests 'NewSettingsTests' 'ServiceTool.NewSettingsTests' ($taskUiSources + (Join-Path $taskTests 'NewSettingsTests.cs'))
Invoke-ScriptTest 'InitialSystemSettings.Tests.ps1' @{ScriptFolder = $taskBuild}
Invoke-ScriptTest 'BarsFolderPermissions.Tests.ps1' @{ScriptFolder = $taskBuild}
Invoke-TaskTests 'GuideDpiTests' 'ServiceTool.GuideDpiTests' ($taskUiSources + (Join-Path $taskTests 'GuideDpiTests.cs'))
Invoke-TaskTests 'UserGuideTests' 'ServiceTool.UserGuideTests' ($taskUiSources + (Join-Path $taskTests 'UserGuideTests.cs'))
Invoke-TaskTests 'WindowsRestartTests' 'ServiceTool.WindowsRestartTests' ($taskUiSources + (Join-Path $taskTests 'WindowsRestartTests.cs'))
if ($SoftwareSmoke) { Invoke-TaskTests 'SoftwareStartupTests' 'ServiceTool.SoftwareStartupTests' ($taskUiSources + (Join-Path $taskTests 'SoftwareStartupTests.cs')) }
if ($SoftwareSmoke) { Invoke-TaskTests 'SoftwareVersionCheckTests' 'ServiceTool.SoftwareVersionCheckTests' ($taskUiSources + (Join-Path $taskTests 'SoftwareVersionCheckTests.cs')) }
if ($SoftwareSmoke) { Invoke-TaskTests 'SoftwareStorageTests' 'ServiceTool.SoftwareStorageTests' ($taskUiSources + (Join-Path $taskTests 'SoftwareStorageTests.cs')) }
Invoke-TaskTests 'ToolsRemovalTests' 'ServiceTool.ToolsRemovalTests' ($taskUiSources + (Join-Path $taskTests 'ToolsRemovalTests.cs'))
if ($SoftwareSmoke) { Invoke-TaskTests 'SoftwareSmokeTests' 'ServiceTool.SoftwareSmokeTests' ($taskUiSources + (Join-Path $taskTests 'SoftwareSmokeTests.cs')) }
Invoke-TaskTests 'UiTests' 'ServiceTool.UiTests' ($taskUiSources + (Join-Path $taskTests 'UiTests.cs'))
Invoke-TaskTests 'ThemeTests' 'ServiceTool.ThemeTests' ($taskUiSources + (Join-Path $taskTests 'ThemeTests.cs'))
Invoke-TaskTests 'DownloadAvailabilityTests' 'ServiceTool.DownloadAvailabilityTests' ($taskUiSources + (Join-Path $taskTests 'DownloadAvailabilityTests.cs'))
Invoke-TaskTests 'TableIconsTests' 'ServiceTool.TableIconsTests' ($taskUiSources + (Join-Path $taskTests 'TableIconsTests.cs'))
Invoke-TaskTests 'StartupSplashTests' 'ServiceTool.StartupSplashTests' ($taskUiSources + (Join-Path $taskTests 'StartupSplashTests.cs'))
Invoke-TaskTests 'RemoteAndNotificationsTests' 'ServiceTool.RemoteAndNotificationsTests' ($taskUiSources + (Join-Path $taskTests 'RemoteAndNotificationsTests.cs'))
Invoke-TaskTests 'ChoiceMarkTests' 'ServiceTool.ChoiceMarkTests' ($taskUiSources + (Join-Path $taskTests 'ChoiceMarkTests.cs'))
Invoke-TaskTests 'BrandInteractionTests' 'ServiceTool.BrandInteractionTests' ($taskUiSources + (Join-Path $taskTests 'BrandInteractionTests.cs'))
Invoke-TaskTests 'LibraryManagerTests' 'ServiceTool.LibraryManagerTests' ($taskUiSources + (Join-Path $taskTests 'LibraryManagerTests.cs'))
Invoke-TaskTests 'DevExpressArchiveTests' 'ServiceTool.DevExpressArchiveTests' ($taskUiSources + (Join-Path $taskTests 'DevExpressArchiveTests.cs'))
Invoke-TaskTests 'ProgressUiPolishTests' 'ServiceTool.ProgressUiPolishTests' ($taskUiSources + (Join-Path $taskTests 'ProgressUiPolishTests.cs'))
Invoke-TaskTests 'UiPolishTests' 'ServiceTool.UiPolishTests' ($taskUiSources + (Join-Path $taskTests 'UiPolishTests.cs'))
Invoke-TaskTests 'LibraryMaintenanceTests' 'ServiceTool.LibraryMaintenanceTests' ($taskUiSources + (Join-Path $taskTests 'LibraryMaintenanceTests.cs'))
Invoke-TaskTests 'LibraryCancellationTests' 'ServiceTool.LibraryCancellationTests' ($taskUiSources + (Join-Path $taskTests 'LibraryCancellationTests.cs'))
Invoke-TaskTests 'ManagedCatalogUiTests' 'ServiceTool.ManagedCatalogUiTests' ($taskUiSources + (Join-Path $taskTests 'ManagedCatalogUiTests.cs'))
Invoke-TaskTests 'JournalScrollTests' 'ServiceTool.JournalScrollTests' ($taskUiSources + (Join-Path $taskTests 'JournalScrollTests.cs'))
Invoke-TaskTests 'LogArchiveTests' 'ServiceTool.LogArchiveTests' ($taskUiSources + (Join-Path $taskTests 'LogArchiveTests.cs'))
Invoke-TaskTests 'LogArchiveUiTests' 'ServiceTool.LogArchiveUiTests' ($taskUiSources + (Join-Path $taskTests 'LogArchiveUiTests.cs'))
Invoke-TaskTests 'ServiceInstallProfileTests' 'ServiceInstallProfileTests' ($taskUiSources + (Join-Path $taskTests 'ServiceInstallProfileTests.cs'))
Invoke-TaskTests 'HttpServiceConfigurationTests' 'HttpServiceConfigurationTests' ($taskUiSources + (Join-Path $taskTests 'HttpServiceConfigurationTests.cs'))
Invoke-TaskTests 'ProductTests' 'ServiceTool.ProductTests' ($taskUiSources + (Join-Path $taskTests 'ProductTests.cs'))
Invoke-TaskTests 'RegressionTests' 'ServiceTool.RegressionTests' ($taskUiSources + (Join-Path $taskTests 'RegressionTests.cs'))

Invoke-TaskTests 'TouchGridTests' 'ServiceTool.TouchGridTests' ($taskUiSources + (Join-Path $taskTests 'TouchGridTests.cs'))
Invoke-TaskTests 'SqlManagerTests' 'ServiceTool.SqlManagerTests' ($taskUiSources + (Join-Path $taskTests 'SqlManagerTests.cs'))
Invoke-TaskTests 'WorkstationPasswordTests' 'ServiceTool.WorkstationPasswordTests' ($taskUiSources + (Join-Path $taskTests 'WorkstationPasswordTests.cs'))
Invoke-TaskTests 'AdminSetupGuideTests' 'ServiceTool.AdminSetupGuideTests' ($taskUiSources + (Join-Path $taskTests 'AdminSetupGuideTests.cs'))
Invoke-TaskTests 'BundleTests' 'ServiceTool.BundleTests' ($taskUiSources + (Join-Path $taskTests 'BundleTests.cs'))
Invoke-TaskTests 'OpeningProgressTests' 'ServiceTool.OpeningProgressTests' ($taskUiSources + (Join-Path $taskTests 'OpeningProgressTests.cs'))
Invoke-TaskTests 'DownloadProgressTests' 'ServiceTool.DownloadProgressTests' ($taskUiSources + (Join-Path $taskTests 'DownloadProgressTests.cs'))
foreach ($name in @('BundleResultsTests','ServiceRemovalRecoveryTests','ServiceRemovalCancellationTests','FooterLiveTests','LauncherFooterVisualTests','UserScreenshotRegressionTests','ServiceEndpointTests','LocalServiceAddressTests','AuditFixRegressionTests')) {
    Invoke-TaskTests $name ("ServiceTool." + $name) ($taskUiSources + (Join-Path $taskTests ($name + '.cs')))
}
Invoke-TaskTests 'BundleTransportTests' 'ServiceTool.BundleTransportTests' ($taskUiSources + (Join-Path $taskTests 'BundleTransportTests.cs'))
Invoke-TaskTests 'ScrollAuditTests' 'ServiceTool.ScrollAuditTests' ($taskUiSources + (Join-Path $taskTests 'ScrollAuditTests.cs'))
Invoke-TaskTests 'TouchTextTests' 'ServiceTool.TouchTextTests' ($taskUiSources + (Join-Path $taskTests 'TouchTextTests.cs'))
Invoke-TaskTests 'LibraryJournalTests' 'ServiceTool.LibraryJournalTests' ($taskUiSources + (Join-Path $taskTests 'LibraryJournalTests.cs'))

Invoke-TaskTests 'SoftwareConfirmationTests' 'ServiceTool.SoftwareConfirmationTests' ($taskUiSources + (Join-Path $taskTests 'SoftwareConfirmationTests.cs'))

Invoke-TaskTests 'WindowSizingPolicyTests' 'ServiceTool.WindowSizingPolicyTests' ($taskUiSources + (Join-Path $taskTests 'WindowSizingPolicyTests.cs'))
Invoke-TaskTests 'SystemSettingsRegressionTests' 'ServiceTool.SystemSettingsRegressionTests' ($taskUiSources + (Join-Path $taskTests 'SystemSettingsRegressionTests.cs'))
Invoke-TaskTests 'WallpaperPreviewTests' 'ServiceTool.WallpaperPreviewTests' ($taskUiSources + (Join-Path $taskTests 'WallpaperPreviewTests.cs'))


Invoke-TaskTests 'RequestedUi2322Tests' 'ServiceTool.RequestedUi2322Tests' ($taskUiSources + (Join-Path $taskTests 'RequestedUi2322Tests.cs'))

Invoke-TaskTests 'Ui2323Tests' 'ServiceTool.Ui2323Tests' ($taskUiSources + (Join-Path $taskTests 'Ui2323Tests.cs'))
Invoke-TaskTests 'FolderAuditTests' 'ServiceTool.FolderAuditTests' ($taskUiSources + (Join-Path $taskTests 'FolderAuditTests.cs'))

Invoke-TaskTests 'Ui2324Tests' 'ServiceTool.Ui2324Tests' ($taskUiSources + (Join-Path $taskTests 'Ui2324Tests.cs'))
Invoke-TaskTests 'Ui2328Tests' 'ServiceTool.Ui2328Tests' ($taskUiSources + (Join-Path $taskTests 'Ui2328Tests.cs'))
Invoke-TaskTests 'Ui2329Tests' 'ServiceTool.Ui2329Tests' ($taskUiSources + (Join-Path $taskTests 'Ui2329Tests.cs'))
Invoke-TaskTests 'Ui2330Tests' 'ServiceTool.Ui2330Tests' ($taskUiSources + (Join-Path $taskTests 'Ui2330Tests.cs'))

Invoke-TaskTests 'KioskTouchTests' 'ServiceTool.KioskTouchTests' ($taskUiSources + (Join-Path $taskTests 'KioskTouchTests.cs'))

Invoke-TaskTests 'Ui2332Tests' 'ServiceTool.Ui2332Tests' ($taskUiSources + (Join-Path $taskTests 'Ui2332Tests.cs'))
Write-Output 'Реальные процедуры установки, удаления и управления службами не выполнялись.'

Invoke-TaskTests 'WindowSessionTests' 'ServiceTool.WindowSessionTests' ($taskUiSources + (Join-Path $taskTests 'WindowSessionTests.cs'))
Invoke-TaskTests 'ServiceToolsWindowTests' 'ServiceTool.ServiceToolsWindowTests' ($taskUiSources + (Join-Path $taskTests 'ServiceToolsWindowTests.cs'))

Invoke-TaskTests 'InkAlignmentTests' 'ServiceTool.InkAlignmentTests' ($taskUiSources + (Join-Path $taskTests 'InkAlignmentTests.cs'))

Invoke-TaskTests 'RuntimeFeatureTests' 'ServiceTool.RuntimeFeatureTests' ($taskUiSources + (Join-Path $taskTests 'RuntimeFeatureTests.cs'))
foreach ($name in @('JournalRetentionTests','SqlIsoCancellationTests','LibraryLogPresentationTests','OptimizationParityTests')) {
    Invoke-TaskTests $name ("ServiceTool." + $name) ($taskUiSources + (Join-Path $taskTests ($name + '.cs')))
}
if ($taskFailures.Count) { throw ("Не пройдены проверки: " + ($taskFailures -join ", ")) }
Write-Output "Все проверки пройдены. Временные сборки: $taskBuild"
