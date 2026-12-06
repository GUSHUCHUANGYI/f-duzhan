@echo off
setlocal
set "PowerShell=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
start "" /b "%PowerShell%" -NoLogo -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "%~dp0Uninstall-Station.ps1" %*
exit /b 0