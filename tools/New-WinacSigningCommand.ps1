param([Parameter(Mandatory = $true)][string] $OutputPath)

$ErrorActionPreference = 'Stop'
$bootstrap = @'
@echo off
setlocal
set "BARS_SIGN_COMMAND=%~f0"
set "BARS_SIGN_TARGET=%~dp0winac.exe"
set "result=1"
if not exist "%BARS_SIGN_TARGET%" (
    echo winac.exe is missing from this folder.
    goto finish
)
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -Command "$ErrorActionPreference='Stop'; $scripts=@('Sign-Winac.ps1','Sign-File.ps1','Test-FileSignature.ps1'); $text=[IO.File]::ReadAllText($env:BARS_SIGN_COMMAND); $temp=Join-Path ([IO.Path]::GetTempPath()) ('bars-launcher-sign-'+[guid]::NewGuid().ToString('N')); [IO.Directory]::CreateDirectory($temp) | Out-Null; try { foreach($name in $scripts){ $start='(?m)^:SCRIPT '+[regex]::Escape($name)+'\r?\n'; $content=[regex]::Match($text,$start+'(?<body>[\s\S]*?)^:END_SCRIPT\r?$'); if(!$content.Success){ throw ('Embedded signing script missing: '+$name) }; [IO.File]::WriteAllText((Join-Path $temp $name),$content.Groups['body'].Value,[Text.UTF8Encoding]::new($true)); }; & (Join-Path $temp $scripts[0]) -FilePath $env:BARS_SIGN_TARGET; } finally { foreach($name in $scripts){ [IO.File]::Delete((Join-Path $temp $name)) }; [IO.Directory]::Delete($temp); }"
set "result=%errorlevel%"
if "%result%"=="0" (echo winac.exe signed.) else (echo Signing failed.)
:finish
if /i not "%~1"=="--no-pause" pause
exit /b %result%
'@

$sections = foreach ($name in 'Sign-Winac.ps1', 'Sign-File.ps1', 'Test-FileSignature.ps1') {
    ":SCRIPT $name"
    [IO.File]::ReadAllText((Join-Path $PSScriptRoot $name)).TrimEnd()
    ':END_SCRIPT'
}
$content = (@($bootstrap) + $sections) -join "`r`n"
$content = $content -replace '\r?\n', "`r`n"
[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath), $content + "`r`n", [Text.UTF8Encoding]::new($false))
