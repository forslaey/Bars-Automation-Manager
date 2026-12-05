param([Parameter(Mandatory=$true)][string]$Path,[Parameter(Mandatory=$true)][version]$Version,[switch]$Signed)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath $Path).ProviderPath
$wantName = "Bars.Automation.Manager.$($Version.ToString(3)).exe"
if ([IO.Path]::GetFileName($exe) -cne $wantName) { throw "Expected $wantName" }
$info=[Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
if($info.ProductName -ne 'Менеджер автоматизации Барс' -or [version]$info.FileVersion -ne $Version){throw 'Unexpected version metadata'}
if($Signed -and (Get-AuthenticodeSignature -LiteralPath $exe).Status -ne 'Valid'){throw 'Invalid signature'}
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class BarsReleaseIcons {
 [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
 public static extern uint ExtractIconEx(string path,int index,IntPtr large,IntPtr small,uint count);
}
"@
if([BarsReleaseIcons]::ExtractIconEx($exe,-1,0,0,0) -lt 1){throw 'Missing EXE icon'}
$temp = Join-Path ([IO.Path]::GetTempPath()) ('bars-release-preview-' + [Guid]::NewGuid().ToString('N'))
$png = $temp + '.png'
$runner = $temp + '.exe'
$project = Split-Path -Parent $PSScriptRoot
try {
    & (Join-Path $project 'tools\Build-TestDesktopRunner.ps1') -OutputPath $runner
    & $runner $exe 15000 --preview-hub $png dark
    if ($LASTEXITCODE -eq 124) { throw 'Launcher timed out' }
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $png -PathType Leaf)) {
        throw 'Embedded manager did not render preview'
    }
}
finally {
    [IO.File]::Delete($png)
    [IO.File]::Delete($runner)
}
'PASS: Rust EXE version, icon, signature when requested and embedded manager preview'