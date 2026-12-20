@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-Generator.ps1" %*
if errorlevel 1 (
  echo Setup failed. Please see README.md.
  pause
  exit /b 1
)
exit /b 0
