@echo off
setlocal
if not exist "%~dp0tools\Build-OneFileRust.ps1" (
  echo ERROR: tools\Build-OneFileRust.ps1 is missing. Keep this launcher in the complete project folder.
  pause
  exit /b 2
)
echo Building BARS Automation Manager...
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\Build-OneFileRust.ps1" -OutputDirectory "%~dp0signed" -Sign -CertificateThumbprint "8901B18EC0CAF3F66D0A9601E86473FF342664C9"
set "BuildResult=%ERRORLEVEL%"
echo.
if not "%BuildResult%"=="0" (
  echo BUILD FAILED. Read the error above.
) else (
  echo BUILD COMPLETE. Output folder: "%~dp0signed"
)
echo.
pause
exit /b %BuildResult%
