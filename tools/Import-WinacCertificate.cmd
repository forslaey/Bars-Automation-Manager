@echo off
setlocal
set "BARS_PFX_IMPORT_CMD=%~f0"
set "BARS_PFX_IMPORT_FILE=%~dp0Winac-DataKrat-E.pfx"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -Command "$text=[IO.File]::ReadAllText($env:BARS_PFX_IMPORT_CMD); $marker=[regex]::Match($text,'(?m)^:POWERSHELL\r?\n'); if(!$marker.Success){ throw 'Import script is missing.' }; & ([ScriptBlock]::Create($text.Substring($marker.Index+$marker.Length)))"
set "result=%errorlevel%"
if /i not "%~1"=="--no-pause" pause
exit /b %result%
:POWERSHELL
$ErrorActionPreference = 'Stop'
$file = $env:BARS_PFX_IMPORT_FILE
if (!(Test-Path -LiteralPath $file -PathType Leaf)) {
    throw 'Положи Winac-DataKrat-E.pfx рядом с этим файлом.'
}
if (!(Get-PSDrive -Name Cert -ErrorAction SilentlyContinue)) {
    Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1')
}
$store = 'Cert:\CurrentUser\My'
$thumbprint = '0B1C0B1DA59C6E46CD8A811EFFA4E6A925796785'
$expectedHash = '83E6F9F84890C2133AB745557C294D9D212BB867E56E8025A9F949A33EC950CF'
$certPath = Join-Path $store $thumbprint
$password = Read-Host 'Пароль от PFX' -AsSecureString
try {
    $stream = [IO.File]::Open($file, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $certificates = New-Object Security.Cryptography.X509Certificates.X509Certificate2Collection
        try {
            $flags = [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet
            $passwordBuffer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($password)
            try { $certificates.Import($file, [Runtime.InteropServices.Marshal]::PtrToStringBSTR($passwordBuffer), $flags) }
            catch { throw 'Не удалось открыть PFX. Проверь пароль и файл.' }
            finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($passwordBuffer) }
            if ($certificates.Count -ne 1 -or !$certificates[0].HasPrivateKey) {
                throw 'В PFX должен быть один сертификат с закрытым ключом.'
            }
            $cert = $certificates[0]
            $sha256 = [Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($sha256.ComputeHash($cert.RawData)).Replace('-', '') }
            finally { $sha256.Dispose() }
            if ($hash -ne $expectedHash -or $cert.Thumbprint -ne $thumbprint) {
                throw 'В PFX находится другой сертификат.'
            }
        }
        finally { foreach ($cert in $certificates) { $cert.Dispose() } }

        $existing = Get-Item -LiteralPath $certPath -ErrorAction SilentlyContinue
        if ($existing -and $existing.HasPrivateKey) {
            Write-Host 'ДатаКрат-Е уже установлен в личном хранилище текущего пользователя.'
            return
        }

        Import-Module (Join-Path $PSHOME 'Modules\PKI\PKI.psd1')
        Import-PfxCertificate -FilePath $file -CertStoreLocation $store -Password $password | Out-Null
        $installed = Get-Item -LiteralPath $certPath
        if (!$installed.HasPrivateKey) { throw 'Сертификат установлен без закрытого ключа.' }
        Write-Host 'ДатаКрат-Е установлен. Теперь можно запускать Sign-winac.cmd.'
    }
    finally { $stream.Dispose() }
}
finally { $password.Dispose() }
