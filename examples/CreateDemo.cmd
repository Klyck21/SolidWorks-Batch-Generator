@echo off
setlocal
set "EXAMPLES=%~dp0."
set "DLLDIR=%~dp0.."
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo .NET Framework 4.8 csc.exe was not found.
  exit /b 1
)
if not exist "%DLLDIR%\SolidWorks.Interop.sldworks.dll" (
  echo Missing SolidWorks.Interop.sldworks.dll in the parent directory.
  exit /b 1
)
if not exist "%DLLDIR%\SolidWorks.Interop.swconst.dll" (
  echo Missing SolidWorks.Interop.swconst.dll in the parent directory.
  exit /b 1
)
set "OUT=%DLLDIR%\CreateDemo_%RANDOM%_%RANDOM%.exe"
if exist "%OUT%" exit /b 1
"%CSC%" /nologo /codepage:65001 /target:exe /platform:x64 /optimize+ /out:"%OUT%" /reference:"%DLLDIR%\SolidWorks.Interop.sldworks.dll" /reference:"%DLLDIR%\SolidWorks.Interop.swconst.dll" "%EXAMPLES%\CreateDemo.cs"
if errorlevel 1 exit /b 1
"%OUT%" "%EXAMPLES%"
set "RC=%ERRORLEVEL%"
del /q "%OUT%" >nul 2>&1
exit /b %RC%
