@echo off
cd /d "%~dp0"
if not exist NeuroIT.exe (
  "%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /r:System.Web.Extensions.dll /out:NeuroIT.exe Server.cs
  if errorlevel 1 exit /b 1
)
NeuroIT.exe
pause
