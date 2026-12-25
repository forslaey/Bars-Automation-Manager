param([string] $OutputDirectory = $PSScriptRoot, [switch] $Sign, [string] $CertificateThumbprint, [string] $TimestampServer = 'http://timestamp.digicert.com', [string] $ReferenceAssemblies, [switch] $EmbedWorkstationSettings, [string] $WorkstationTemplate, [switch] $InitializeServiceToolsPassword, [string] $WorkstationTemplateCertificateThumbprint, [string] $CashDeskKeyFile, [switch] $PublicBuild, [string] $ZipCrcLibrary, [string] $DotNetSdkRoot, [string] $CashDeskLauncherKeyFile = 'C:\ServiceManager3000\tools\Winac\CashDeskLauncherKey.enc')
$ErrorActionPreference = 'Stop'
# PublicBuild is retained only for compatibility; all builds contain the same functions.
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = $PSScriptRoot }
$taskCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $taskCompiler)) { $taskCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $taskCompiler)) { throw 'Не найден компилятор .NET Framework. Нужен компилятор .NET Framework 4.x.' }
$taskCompilerArgs = @()
if (-not [string]::IsNullOrWhiteSpace($DotNetSdkRoot)) {
    # Explicit build-time toolchain. The manager and both helpers still reference .NET Framework.
    $taskSdkRoot = (Resolve-Path -LiteralPath $DotNetSdkRoot).ProviderPath
    $taskCompiler = Join-Path $taskSdkRoot 'dotnet.exe'
    $taskSdk = Get-ChildItem -LiteralPath (Join-Path $taskSdkRoot 'sdk') -Directory |
        Where-Object { $_.Name -match '^10\.\d+\.\d+$' } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$taskSdk -or !(Test-Path -LiteralPath $taskCompiler -PathType Leaf)) { throw 'Не найден .NET SDK 10.' }
    $taskRoslyn = Join-Path $taskSdk.FullName 'Roslyn\bincore\csc.dll'
    if (!(Test-Path -LiteralPath $taskRoslyn -PathType Leaf)) { throw 'Не найден компилятор Roslyn.' }
    $taskCompilerArgs = @('exec', $taskRoslyn, '/langversion:14.0', '/deterministic+')
    Write-Output "Roslyn SDK $($taskSdk.Name) / .NET Framework"
}
$taskSource = Join-Path $PSScriptRoot 'src'
$taskAssets = Join-Path $PSScriptRoot 'assets'
# The project assets are authoritative on the owner's workstation. Keep only
# these explicitly selected graphics in sync; portable checkouts use their copy.
foreach ($taskRelativeAsset in @('Polina.jpg', 'About\BAT.png')) {
    $taskProjectAsset = Join-Path 'C:\ServiceManager3000\assets' $taskRelativeAsset
    $taskSourceAsset = Join-Path $taskAssets $taskRelativeAsset
    if (Test-Path -LiteralPath $taskProjectAsset -PathType Leaf) {
        if (!(Test-Path -LiteralPath $taskSourceAsset -PathType Leaf) -or
            (Get-FileHash -LiteralPath $taskProjectAsset).Hash -ne (Get-FileHash -LiteralPath $taskSourceAsset).Hash) {
            Copy-Item -LiteralPath $taskProjectAsset -Destination $taskSourceAsset -Force
        }
    }
}
if ($InitializeServiceToolsPassword -or $CashDeskKeyFile -or $EmbedWorkstationSettings -or $WorkstationTemplate) {
    throw 'Используй единый мастер-пароль и подписанный файл авторизации. Встраивание прежних паролей отключено.'
}
$taskOutput = [IO.Path]::GetFullPath($OutputDirectory)
if ($taskOutput.TrimEnd('\') -eq 'C:\ServiceManager3000\releases') {
    throw 'Для выпуска в releases используй Build-OneFileRust.ps1.'
}
New-Item -ItemType Directory -Path $taskOutput -Force | Out-Null
$taskBuild = Join-Path ([IO.Path]::GetTempPath()) ('bars-build-' + [Guid]::NewGuid().ToString('N'))
$taskReferences = @('System.dll','System.Core.dll','System.Xml.dll','System.Data.dll','System.Drawing.dll','System.Windows.Forms.dll','System.IO.Compression.dll','System.Configuration.Install.dll','System.ServiceProcess.dll','System.Security.dll','System.Web.Extensions.dll','System.Management.dll')
$taskCommon = @('/nologo','/target:winexe','/optimize+','/utf8output','/codepage:65001', "/win32manifest:$(Join-Path $taskSource 'app.manifest')", "/win32icon:$(Join-Path $taskAssets 'Bars.ico')")
if ([String]::IsNullOrWhiteSpace($ReferenceAssemblies)) { $ReferenceAssemblies = & (Join-Path $PSScriptRoot 'tools\Prepare-References.ps1') }
$taskReferenceRoot = [IO.Path]::GetFullPath($ReferenceAssemblies)
if (-not (Test-Path -LiteralPath (Join-Path $taskReferenceRoot 'mscorlib.dll'))) { throw 'Нет reference assemblies .NET Framework 4.8.' }
$taskCommon += @('/noconfig','/nostdlib+',('/reference:' + (Join-Path $taskReferenceRoot 'mscorlib.dll')))
$taskCommon += @($taskReferences | ForEach-Object { '/reference:' + (Join-Path $taskReferenceRoot $_) })
try {
    New-Item -ItemType Directory -Path $taskBuild | Out-Null
    $taskDialogIcon = Join-Path $taskBuild 'Bars-window.ico'
    & (Join-Path $PSScriptRoot 'tools\New-WindowIcon.ps1') -Source (Join-Path $taskAssets 'Bars.ico') -Destination $taskDialogIcon
    $taskHelperSources = @('ServiceCore.cs','HttpServiceConfiguration.cs','ServiceManagement.cs','ServiceInstallProfile.cs','ServiceProfileInstaller.cs','WindowsAccountInfo.cs','EmbeddedHelpers.cs','ApplicationStorage.cs','AssemblyInfo.cs','Helpers\HelperProgram.cs') | ForEach-Object { Join-Path $taskSource $_ }
    foreach ($taskArchitecture in @('x86','x64')) {
        $taskHelper = Join-Path $taskBuild ("Installer.$taskArchitecture.exe")
        & $taskCompiler @taskCompilerArgs @taskCommon "/platform:$taskArchitecture" '/main:ServiceTool.HelperProgram' "/out:$taskHelper" @taskHelperSources
        if ($LASTEXITCODE -ne 0) { throw "Не удалось собрать встроенный установщик $taskArchitecture" }
    }
    if ($Sign) { foreach ($taskArchitecture in @('x86','x64')) { & (Join-Path $PSScriptRoot 'tools\Sign-File.ps1') -FilePath (Join-Path $taskBuild "Installer.$taskArchitecture.exe") -CertificateThumbprint $CertificateThumbprint -TimestampServer $TimestampServer } }
    $taskSources = @(Get-ChildItem -LiteralPath $taskSource -File -Filter '*.cs' | ForEach-Object FullName)
    $taskResources = @("/resource:$(Join-Path $taskAssets 'BundleManifest.json'),BARS.BundleManifest.json", "/resource:$(Join-Path $taskAssets 'BarsHeader.png'),BARS.Logo.png", "/resource:$(Join-Path $taskAssets 'BarsHeaderDark.png'),BARS.Logo.Dark.png", "/resource:$(Join-Path $taskAssets '12-novyy-god-300dpi.png'),BARS.NewYear.png", "/resource:$taskDialogIcon,BARS.Icon.ico", "/resource:$(Join-Path $taskAssets 'AnyDesk.png'),BARS.AnyDesk.png", "/resource:$(Join-Path $taskAssets 'RuDesktop.png'),BARS.RuDesktop.png")
    $taskResources += "/resource:$(Join-Path $taskAssets 'Polina.jpg'),BARS.PolinaPortrait.jpg"
    $taskResources += "/resource:$(Join-Path $taskAssets 'FerrisHappy.png'),BARS.FerrisHappy.png"
    $taskResources += "/resource:$(Join-Path $taskAssets 'DevExpressLegacyGac.bin'),BARS.DevExpressLegacyGac"
    $taskResources += "/resource:$(Join-Path $taskAssets 'DevExpressModernGac.bin'),BARS.DevExpressModernGac"
    $taskResources += "/resource:$(Join-Path $taskAssets 'DevExpressModernGac.config'),BARS.DevExpressModernGacConfig"
    $taskResources += "/resource:$(Join-Path $taskAssets 'DevExpressGacResources.bin'),BARS.DevExpressGacResources"
    $taskResources += "/resource:$(Join-Path $PSScriptRoot 'CHANGELOG.md'),BARS.Changelog.md"
    foreach ($asset in Get-ChildItem -LiteralPath (Join-Path $taskAssets "About") -Filter "*.png" -File) {
        $taskResources += "/resource:$($asset.FullName),BARS.About.$($asset.Name)"
    }
    $taskResources += "/resource:$(Join-Path $taskAssets 'BarsIcon.png'),BARS.StartupIcon.png"
    $taskResources += "/resource:$(Join-Path $taskAssets 'TableIcons.png'),BARS.TableIcons.png"
    foreach ($cert in Get-ChildItem -LiteralPath (Join-Path $taskAssets 'MintsifryCertificates') -File -Filter '*.cer') {
        $taskResources += "/resource:$($cert.FullName),BARS.Mintsifry.$($cert.Name)"
    }
    foreach ($event in @('Completed', 'Error', 'Attention')) {
        $taskResources += "/resource:$(Join-Path $taskAssets ('notification-' + $event.ToLowerInvariant() + '.wav')),BARS.Sound.$event.wav"
    }
    $taskResources += "/resource:$(Join-Path $taskAssets 'ServiceToolsPassword.key'),BARS_SERVICE_TOOLS_PASSWORD"
    $taskResources += "/resource:$(Join-Path $taskAssets 'ServiceInstallerPassword.key'),BARS_SERVICE_INSTALLER_PASSWORD"
    $taskResources += "/resource:$CashDeskLauncherKeyFile,BARS.CashDeskLauncherKey"
    $taskResources += "/resource:$(Join-Path $taskAssets 'ResetUserProfile.cmd'),BARS.ResetUserProfile"
    $taskResources += "/resource:$(Join-Path $taskAssets 'VcArchive7za.bin'),BARS.VcArchive7za"
    $taskResources += "/resource:$(Join-Path $taskAssets 'BarsControlSigner.cer'),BARS.WorkstationControlSigner"
    $taskResources += "/resource:$(Join-Path $taskAssets 'VcArchive7za-LICENSE.txt'),BARS.VcArchive7zaLicense"
    if ($ZipCrcLibrary) {
        $taskResources += "/resource:$((Get-Item -LiteralPath $ZipCrcLibrary -ErrorAction Stop).FullName),BARS.ZipCrc"
        $taskResources += "/resource:$(Join-Path $PSScriptRoot 'tools\ZipCrc\LICENSES.txt'),BARS.ZipCrc.Licenses"
    }
    foreach ($taskArchitecture in @('x86','x64')) { $taskResources += "/resource:$(Join-Path $taskBuild "Installer.$taskArchitecture.exe"),BARS.Helper.$taskArchitecture" }
    $taskStaged = Join-Path $taskBuild 'Bars.Automation.Manager.exe'
    & $taskCompiler @taskCompilerArgs @taskCommon @taskResources '/platform:anycpu' "/out:$taskStaged" @taskSources
    if ($LASTEXITCODE -ne 0) { throw "Ошибка компиляции: $LASTEXITCODE" }
    if ($Sign) { & (Join-Path $PSScriptRoot 'tools\Sign-File.ps1') -FilePath $taskStaged -CertificateThumbprint $CertificateThumbprint -TimestampServer $TimestampServer }
    $taskVersion = ([version][Diagnostics.FileVersionInfo]::GetVersionInfo($taskStaged).FileVersion).ToString(3)
    $taskBinary = Join-Path $taskOutput ("Bars.Automation.Manager.$taskVersion.exe")
    Copy-Item -LiteralPath $taskStaged -Destination $taskBinary -Force
    foreach ($taskOld in @('Bars Service Manager 3000.exe','ServiceManager3000.exe','ServiceManager3000.exe.config','ServiceManager3000.x86.exe','ServiceManager3000.x86.exe.config','ServiceManager3000.x64.exe','ServiceManager3000.x64.exe.config','Bars Service Manager 3000.exe.config')) {
        $taskOldPath = Join-Path $taskOutput $taskOld
        if (Test-Path -LiteralPath $taskOldPath) { Remove-Item -LiteralPath $taskOldPath -Force }
    }
    Write-Output "Собрано: $taskBinary (один файл; установщики x86/x64 встроены)"
}
finally {
    foreach ($taskName in @('Bars-window.ico','Installer.x86.exe','Installer.x64.exe','Bars.Automation.Manager.exe','BARS_RELEASE_PASSWORD','BARS_REMOTE_STANDARD_PASSWORD','BARS_CASHDESK_KEY')) {
        $taskFile = Join-Path $taskBuild $taskName
        if (Test-Path -LiteralPath $taskFile) { Remove-Item -LiteralPath $taskFile -Force }
    }
    Remove-Item -LiteralPath $taskBuild -ErrorAction SilentlyContinue
}
