param([Parameter(Mandatory=$true)][string]$Manager,[switch]$QueryOnly)
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    if (!$QueryOnly -and -not ([Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))) {
        throw 'Run this test in an elevated session on a dedicated VM.'
    }
} finally { $identity.Dispose() }

$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Manager))
$entryPoint = $assembly.GetType('ServiceTool.ManagerSystemActions').GetMethod('Execute', [Reflection.BindingFlags]'Static,NonPublic')
$resources = @($assembly.GetManifestResourceNames() | Where-Object { $_ -like 'BARS.Mintsifry.*.cer' })
if ($resources.Count -ne 4) { throw 'Expected four embedded certificates.' }
$items = foreach ($resource in $resources) {
    $stream = $assembly.GetManifestResourceStream($resource)
    $buffer = [IO.MemoryStream]::new()
    try { $stream.CopyTo($buffer); $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new($buffer.ToArray()) }
    finally { $stream.Dispose(); $buffer.Dispose() }
    $store = if ($resource -like '*_root_*') { 'Root' } else { 'CA' }
    [pscustomobject]@{ Store = $store; Thumbprint = $cert.Thumbprint }
    $cert.Dispose()
}
function Run-Operation($operation) {
    $response = $entryPoint.Invoke($null, @('initial-settings', ($operation + ':certificates'), '', $null))
    if ($response.ExitCode -ne 0) { throw $response.Message }
    $values = @{}
    foreach ($line in ($response.Message -split '\r?\n')) {
        $parts = $line -split '=', 2
        if ($parts.Length -eq 2) { $values[$parts[0]] = $parts[1] }
    }
    if ($values.ContainsKey('certificates.Error')) { throw ($response.Message) }
    return $values
}
function Store-Snapshot {
    return @($items | Where-Object { Test-Path -LiteralPath ('Cert:\LocalMachine\' + $_.Store + '\' + $_.Thumbprint) })
}
$before = @(Store-Snapshot)
if ($QueryOnly) {
    $check = Run-Operation 'query'
    if ([int]$check['certificates.Present'] -ne $before.Count -or [int]$check['certificates.Added'] -ne 0 -or @(Store-Snapshot).Count -ne $before.Count) {
        throw 'Read-only check should match the existing stores and leave them intact.'
    }
    $sku = Get-CimInstance Win32_OperatingSystem
    'PASS {0} build {1}; read-only inventory reports {2} of 4 and preserves the stores.' -f $sku.Caption,$sku.BuildNumber,$before.Count
    return
}
try {
    $check = Run-Operation 'query'
    if ([int]$check['certificates.Present'] -ne $before.Count -or [int]$check['certificates.Added'] -ne 0) { throw 'Read-only check disagrees with store.' }
    $install = Run-Operation 'apply'
    if ([int]$install['certificates.Present'] -ne 4 -or [int]$install['certificates.Added'] -ne (4 - $before.Count) -or @(Store-Snapshot).Count -ne 4) {
        throw 'The worker did not add precisely the missing certificates to their stores.'
    }
    $again = Run-Operation 'apply'
    if ([int]$again['certificates.Present'] -ne 4 -or [int]$again['certificates.Added'] -ne 0) { throw 'Repeated installation changed the stores.' }
    if ($before.Count -eq 0) {
        $clear = Run-Operation 'remove'
        if ([int]$clear['certificates.Removed'] -ne 4 -or [int]$clear['certificates.Removable'] -ne 0 -or
            [int]$clear['certificates.Present'] -ne 0 -or @(Store-Snapshot).Count -ne 0) {
            throw 'The worker did not remove the four physical copies.'
        }
        $again = Run-Operation 'remove'
        if ([int]$again['certificates.Removed'] -ne 0) { throw 'Repeated removal changed the stores.' }
        $restore = Run-Operation 'apply'
        if ([int]$restore['certificates.Added'] -ne 4) { throw 'Reinstallation did not restore the embedded set.' }
        'Removed four local copies; a repeated removal changed nothing; reinstalled four from embedded resources.'
    }
    $testOwned = $items | Where-Object { $_.Thumbprint -notin $before.Thumbprint } | Select-Object -First 1
    if ($testOwned) {
        Remove-Item -LiteralPath ('Cert:\LocalMachine\' + $testOwned.Store + '\' + $testOwned.Thumbprint)
        $partial = Run-Operation 'apply'
        if ([int]$partial['certificates.Present'] -ne 4 -or [int]$partial['certificates.Added'] -ne 1) {
            throw 'The worker did not repair the partially installed set.'
        }
        'Partially installed set repaired by adding exactly one certificate.'
    }
    $sku = Get-CimInstance Win32_OperatingSystem
    'PASS {0} build {1}; initially present {2}; installed {3}; repeated installation added 0.' -f $sku.Caption,$sku.BuildNumber,$before.Count,$install['certificates.Added']
}
finally {
    foreach ($item in $items | Where-Object { $_.Thumbprint -notin $before.Thumbprint }) {
        $certificatePath = 'Cert:\LocalMachine\' + $item.Store + '\' + $item.Thumbprint
        if (Test-Path -LiteralPath $certificatePath) { Remove-Item -LiteralPath $certificatePath }
    }
    $after = @(Store-Snapshot)
    if ($after.Count -ne $before.Count -or @($after | Where-Object { $_.Thumbprint -notin $before.Thumbprint }).Count) {
        throw 'The original certificate state was not fully restored.'
    }
    'Original certificate store state restored.'
}
