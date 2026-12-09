@echo off
setlocal
if not exist "C:\ServiceManager3000\signing\Build-BarsRelease.ps1" (
  echo ERROR: C:\ServiceManager3000\signing\Build-BarsRelease.ps1 is missing.
  pause
  exit /b 2
)
echo Building BARS Manager 3000...
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "C:\ServiceManager3000\signing\Build-BarsRelease.ps1" -SourceRoot "%~dp0." -OutputDirectory "C:\ServiceManager3000\releases"
set "BuildResult=%ERRORLEVEL%"
echo.
if not "%BuildResult%"=="0" (
  echo BUILD FAILED. Read the error above.
) else (
  echo BUILD COMPLETE. Output folder: "C:\ServiceManager3000\releases"
)
echo.
pause
exit /b %BuildResult%
