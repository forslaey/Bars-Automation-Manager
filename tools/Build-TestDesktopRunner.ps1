[CmdletBinding()]
param([Parameter(Mandatory = $true)][string] $OutputPath)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'Missing .NET Framework compiler.' }

$source = Join-Path $PSScriptRoot 'TestDesktopRunner.cs'
$output = [IO.Path]::GetFullPath($OutputPath)
$messages = & $compiler /nologo /target:exe /platform:anycpu /utf8output "/out:$output" $source
if ($LASTEXITCODE -ne 0) { throw ('Test desktop runner compilation failed. ' + ($messages -join ' ')) }
