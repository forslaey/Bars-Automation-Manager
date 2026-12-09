param(
    [Parameter(Mandatory = $true)][string]$ManagerAssembly,
    [Parameter(Mandatory = $true)][string]$BundleRoot,
    [switch]$Replace
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $BundleRoot).ProviderPath
$section = Join-Path $root '_barsmanager'
if (!(Test-Path -LiteralPath $section -PathType Container)) { throw 'В выбранном комплекте нет папки _barsmanager.' }
$output = Join-Path $section 'service.dtk'
if ((Test-Path -LiteralPath $output) -and !$Replace) { throw 'Контрольный файл уже существует. Для замены укажи -Replace.' }
$source = (Resolve-Path -LiteralPath $ManagerAssembly).ProviderPath
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($source))
$control = $assembly.GetType('ServiceTool.WorkstationAuthorization', $true)
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$readSigner = $control.GetMethod('ReadSigner', $flags).CreateDelegate([Func[Security.Cryptography.X509Certificates.X509Certificate2]])
$issue = $control.GetMethod('Issue', $flags).CreateDelegate([Func[string,Security.Cryptography.RSA,byte[]]])
$certificate = $readSigner.Invoke()
try {
    $cert = Get-ChildItem Cert:/CurrentUser/My, Cert:/LocalMachine/My | Where-Object {
        $_.Thumbprint -eq $certificate.Thumbprint -and $_.HasPrivateKey
    } | Select-Object -First 1
    if (!$cert) { throw 'Закрытый ключ издателя отсутствует на этом компьютере.' }
    $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
    if (!$key) { throw 'Windows не предоставила ключ подписи RSA.' }
    $password = $null
    $temporary = $output + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $secure = Read-Host 'Пароль объекта' -AsSecureString
        $encoded = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        try { $password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($encoded) }
        finally {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($encoded)
            $secure.Dispose()
        }
        [IO.File]::WriteAllBytes($temporary, $issue.Invoke($password, $key))
        $check = $control.GetMethod('Load', $flags).Invoke($null, @($temporary.ToString(), $null))
        $accepts = $control.GetMethod('Accepts', [Reflection.BindingFlags]'Instance,NonPublic').CreateDelegate([Func[string,bool]], $check)
        if (!$accepts.Invoke($password)) { throw 'Ошибка контрольной проверки подписанного файла.' }
        if ($Replace -and (Test-Path -LiteralPath $output)) { [IO.File]::Replace($temporary, $output, $null) }
        else { [IO.File]::Move($temporary, $output) }
        Get-Item -LiteralPath $output
    }
    finally {
        $password = $null
        $key.Dispose()
        if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary }
    }
}
finally { $certificate.Dispose() }
