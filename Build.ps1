param([string] $OutputDirectory = $PSScriptRoot, [switch] $Sign, [string] $CertificateThumbprint, [string] $TimestampServer = 'http://timestamp.digicert.com', [string] $ReferenceAssemblies, [switch] $EmbedWorkstationSettings, [string] $WorkstationTemplate, [switch] $InitializeServiceToolsPassword, [string] $WorkstationTemplateCertificateThumbprint, [string] $CashDeskKeyFile, [switch] $PublicBuild, [string] $ZipCrcLibrary)
$ErrorActionPreference = 'Stop'
if ($PublicBuild -and ($EmbedWorkstationSettings -or $WorkstationTemplate -or $InitializeServiceToolsPassword -or $CashDeskKeyFile)) {
    throw 'Публичная сборка несовместима с параметрами встраивания внутренних данных.'
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = $PSScriptRoot }
$taskCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $taskCompiler)) { $taskCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $taskCompiler)) { throw 'Не найден компилятор .NET Framework. Нужен компилятор .NET Framework 4.x.' }
$taskSource = Join-Path $PSScriptRoot 'src'
$taskAssets = Join-Path $PSScriptRoot 'assets'
$serviceToolsPasswordFile = Join-Path $taskAssets 'ServiceToolsPassword.key'
if ($InitializeServiceToolsPassword) {
    if (Test-Path -LiteralPath $serviceToolsPasswordFile) { throw 'Единый пароль для служебных программ уже задан.' }
    $password = Read-Host 'Единый пароль для служебных программ' -AsSecureString
    try {
        if ($password.Length -eq 0 -or $password.Length -gt 256) { throw 'Введи от 1 до 256 символов.' }
        $salt = New-Object byte[] 16
        $random = [Security.Cryptography.RandomNumberGenerator]::Create()
        try { $random.GetBytes($salt) } finally { $random.Dispose() }
        $secret = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($password)
        try {
            $key = [Security.Cryptography.Rfc2898DeriveBytes]::new(
                [Runtime.InteropServices.Marshal]::PtrToStringBSTR($secret), $salt, 210000,
                [Security.Cryptography.HashAlgorithmName]::SHA256)
            try { $verifier = [byte[]]($salt + $key.GetBytes(32)) } finally { $key.Dispose() }
        }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($secret) }
        $file = [IO.File]::Open($serviceToolsPasswordFile, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        try { $file.Write($verifier, 0, $verifier.Length) } finally { $file.Dispose() }
    }
    finally { $password.Dispose() }
}
$taskOutput = [IO.Path]::GetFullPath($OutputDirectory)
if ($taskOutput.TrimEnd('\') -eq 'C:\ServiceManager3000\releases') {
    throw 'Для выпуска в releases используй Build-OneFileRust.ps1.'
}
New-Item -ItemType Directory -Path $taskOutput -Force | Out-Null
$taskBuild = Join-Path ([IO.Path]::GetTempPath()) ('bars-build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $taskBuild | Out-Null
$taskReferences = @('System.dll','System.Core.dll','System.Xml.dll','System.Data.dll','System.Drawing.dll','System.Windows.Forms.dll','System.IO.Compression.dll','System.Configuration.Install.dll','System.ServiceProcess.dll','System.Security.dll','System.Web.Extensions.dll')
$taskCommon = @('/nologo','/target:winexe','/optimize+','/utf8output','/codepage:65001', "/win32manifest:$(Join-Path $taskSource 'app.manifest')", "/win32icon:$(Join-Path $taskAssets 'Bars.ico')")
if ([String]::IsNullOrWhiteSpace($ReferenceAssemblies)) { $ReferenceAssemblies = & (Join-Path $PSScriptRoot 'tools\Prepare-References.ps1') }
$taskReferenceRoot = [IO.Path]::GetFullPath($ReferenceAssemblies)
if (-not (Test-Path -LiteralPath (Join-Path $taskReferenceRoot 'mscorlib.dll'))) { throw 'Нет reference assemblies .NET Framework 4.8.' }
$taskCommon += @('/noconfig','/nostdlib+',('/reference:' + (Join-Path $taskReferenceRoot 'mscorlib.dll')))
$taskCommon += @($taskReferences | ForEach-Object { '/reference:' + (Join-Path $taskReferenceRoot $_) })
try {
    $taskHelperSources = @('ServiceCore.cs','HttpServiceConfiguration.cs','ServiceManagement.cs','ServiceInstallProfile.cs','ServiceProfileInstaller.cs','WindowsAccountInfo.cs','EmbeddedHelpers.cs','ApplicationStorage.cs','AssemblyInfo.cs','Helpers\HelperProgram.cs') | ForEach-Object { Join-Path $taskSource $_ }
    foreach ($taskArchitecture in @('x86','x64')) {
        $taskHelper = Join-Path $taskBuild ("Installer.$taskArchitecture.exe")
        & $taskCompiler @taskCommon "/platform:$taskArchitecture" '/main:ServiceTool.HelperProgram' "/out:$taskHelper" @taskHelperSources
        if ($LASTEXITCODE -ne 0) { throw "Не удалось собрать встроенный установщик $taskArchitecture" }
    }
    if ($Sign) { foreach ($taskArchitecture in @('x86','x64')) { & (Join-Path $PSScriptRoot 'tools\Sign-File.ps1') -FilePath (Join-Path $taskBuild "Installer.$taskArchitecture.exe") -CertificateThumbprint $CertificateThumbprint -TimestampServer $TimestampServer } }
    $taskSources = @(Get-ChildItem -LiteralPath $taskSource -File -Filter '*.cs' | ForEach-Object FullName)
    $taskResources = @("/resource:$(Join-Path $taskAssets 'BundleManifest.json'),BARS.BundleManifest.json", "/resource:$(Join-Path $taskAssets 'BarsHeader.png'),BARS.Logo.png", "/resource:$(Join-Path $taskAssets 'BarsHeaderDark.png'),BARS.Logo.Dark.png", "/resource:$(Join-Path $taskAssets '12-novyy-god-300dpi.png'),BARS.NewYear.png", "/resource:$(Join-Path $taskAssets 'Bars.ico'),BARS.Icon.ico", "/resource:$(Join-Path $taskAssets 'AnyDesk.png'),BARS.AnyDesk.png", "/resource:$(Join-Path $taskAssets 'RuDesktop.png'),BARS.RuDesktop.png")
    $taskResources += "/resource:$(Join-Path $taskAssets 'PolinaPortrait.png'),BARS.PolinaPortrait.png"
    $taskResources += "/resource:$(Join-Path $taskAssets 'FerrisHappy.png'),BARS.FerrisHappy.png"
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
    $taskResources += "/resource:$(Join-Path $taskAssets 'WinacDiamond.png'),BARS.WinacDiamond.png"
    $taskResources += "/resource:$(Join-Path $taskAssets 'ResetUserProfile.cmd'),BARS.ResetUserProfile"
    $taskResources += "/resource:$(Join-Path $taskAssets 'VcArchive7za.bin'),BARS.VcArchive7za"
    $taskResources += "/resource:$(Join-Path $taskAssets 'BarsControlSigner.cer'),BARS.WorkstationControlSigner"
    $taskResources += "/resource:$(Join-Path $taskAssets 'VcArchive7za-LICENSE.txt'),BARS.VcArchive7zaLicense"
    if ($ZipCrcLibrary) {
        $taskResources += "/resource:$((Get-Item -LiteralPath $ZipCrcLibrary -ErrorAction Stop).FullName),BARS.ZipCrc"
        $taskResources += "/resource:$(Join-Path $PSScriptRoot 'tools\ZipCrc\LICENSES.txt'),BARS.ZipCrc.Licenses"
    }
    $archivePasswordFile = Join-Path $taskAssets 'ArchivePassword.key'
    if (!$PublicBuild -and (Test-Path -LiteralPath $archivePasswordFile -PathType Leaf)) {
        $taskResources += "/resource:$archivePasswordFile,BARS.ArchivePassword,private"
    }
    if (!$PublicBuild -and (Test-Path -LiteralPath $serviceToolsPasswordFile -PathType Leaf)) {
        if ((Get-Item -LiteralPath $serviceToolsPasswordFile).Length -ne 48) { throw 'Повреждён ресурс пароля служебных программ.' }
        $taskResources += "/resource:$serviceToolsPasswordFile,BARS_SERVICE_TOOLS_PASSWORD,private"
    }
    $serviceInstallerPasswordFile = Join-Path $taskAssets 'ServiceInstallerPassword.key'
    if (!$PublicBuild -and (Test-Path -LiteralPath $serviceInstallerPasswordFile -PathType Leaf)) {
        if ((Get-Item -LiteralPath $serviceInstallerPasswordFile).Length -ne 48) { throw 'Повреждён ресурс пароля модуля установки.' }
        $taskResources += "/resource:$serviceInstallerPasswordFile,BARS_SERVICE_INSTALLER_PASSWORD,private"
    }
    foreach ($taskArchitecture in @('x86','x64')) { $taskResources += "/resource:$(Join-Path $taskBuild "Installer.$taskArchitecture.exe"),BARS.Helper.$taskArchitecture" }
    if ($CashDeskKeyFile) {
        $keyPath = (Resolve-Path -LiteralPath $CashDeskKeyFile).ProviderPath
        $utf8 = [Text.UTF8Encoding]::new($false, $true)
        $keyText = [IO.File]::ReadAllText($keyPath, $utf8).TrimEnd([char]13, [char]10)
        try {
            $keyLength = $utf8.GetByteCount($keyText)
            if ($keyLength -lt 1 -or $keyLength -gt 1024 -or $keyText -match '[\x00\r\n\uFEFF]') {
                throw 'Файл ключа кассира должен содержать одну строку UTF-8 длиной до 1024 байт.'
            }
            $keyResource = Join-Path $taskBuild 'BARS_CASHDESK_KEY'
            [IO.File]::WriteAllText($keyResource, $keyText, $utf8)
            $taskResources += "/resource:$keyResource,BARS_CASHDESK_KEY,private"
        }
        finally { $keyText = $null }
    }
    if ($EmbedWorkstationSettings) {
        if ([String]::IsNullOrWhiteSpace($WorkstationTemplate)) { throw 'Для сборки на объект укажи проверенный внутренний EXE предыдущей сборки в -WorkstationTemplate.' }
        if ([String]::IsNullOrWhiteSpace($CertificateThumbprint)) { throw 'Укажи отпечаток текущего сертификата издателя для проверки шаблона.' }
        $templatePath = (Resolve-Path -LiteralPath $WorkstationTemplate).ProviderPath
        $templateThumbprint = if ([String]::IsNullOrWhiteSpace($WorkstationTemplateCertificateThumbprint)) { $CertificateThumbprint } else { $WorkstationTemplateCertificateThumbprint }
        $null = & (Join-Path $PSScriptRoot 'tools\Test-FileSignature.ps1') -FilePath $templatePath -CertificateThumbprint $templateThumbprint
        $template = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($templatePath))
        foreach ($name in @('BARS_RELEASE_PASSWORD','BARS_REMOTE_STANDARD_PASSWORD')) {
            $inputResource = $template.GetManifestResourceStream($name)
            if ($null -eq $inputResource) { throw 'В шаблоне отсутствует обязательный ресурс внутренней сборки.' }
            $data = Join-Path $taskBuild $name
            try {
                if ($inputResource.Length -eq 0) { throw 'Обязательный ресурс в шаблоне пуст.' }
                $temporaryResource = [IO.File]::Create($data)
                try { $inputResource.CopyTo($temporaryResource) }
                finally { $temporaryResource.Dispose() }
            }
            finally { $inputResource.Dispose() }
            $taskResources += "/resource:$data,$name,private"
        }
    }
    $taskStaged = Join-Path $taskBuild 'Bars.Automation.Manager.exe'
    & $taskCompiler @taskCommon @taskResources '/platform:anycpu' "/out:$taskStaged" @taskSources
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
    foreach ($taskName in @('Installer.x86.exe','Installer.x64.exe','Bars.Automation.Manager.exe','BARS_RELEASE_PASSWORD','BARS_REMOTE_STANDARD_PASSWORD','BARS_CASHDESK_KEY')) {
        $taskFile = Join-Path $taskBuild $taskName
        if (Test-Path -LiteralPath $taskFile) { Remove-Item -LiteralPath $taskFile -Force }
    }
    Remove-Item -LiteralPath $taskBuild -ErrorAction SilentlyContinue
}
