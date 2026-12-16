@echo off
setlocal
rem Removes Nodal AcadMcp for the current Windows user. No administrator rights are needed.
rem install.ps1, in this folder, does the work; read it to see exactly what it changes.
if not exist "%~dp0install.ps1" goto missing
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Uninstall
set "rc=%errorlevel%"
echo.
pause
exit /b %rc%

:missing
echo install.ps1 is not in this folder. Extract the whole zip first: right-click it,
echo choose Extract All, then run Uninstall.cmd from the extracted folder.
echo.
pause
exit /b 3
