@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "ps=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%ProgramFiles%\PowerShell\7\pwsh.exe" set "ps=%ProgramFiles%\PowerShell\7\pwsh.exe"
"%ps%" -NoLogo -NoProfile -File "%~dp0build\local.ps1"
set "result=%errorlevel%"
if not "%result%"=="0" (
  echo.
  echo Build stopped. See BUILDING.md for requirements and troubleshooting.
  pause
) else (
  echo.
  echo Ready: Phonograph\Phonograph.exe
  start "" "%SystemRoot%\explorer.exe" "%~dp0Phonograph"
)
popd
exit /b %result%
