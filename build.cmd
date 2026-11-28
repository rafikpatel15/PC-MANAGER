@echo off
rem Builds PCManager.exe (and PCManagerHost.exe) with Roslyn from the .NET SDK, against .NET Framework 4.8.
rem   build.cmd           -> build\
rem   build.cmd <folder>  -> <folder>\ (e.g. a preview copy while the app runs)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
if errorlevel 1 exit /b 1
