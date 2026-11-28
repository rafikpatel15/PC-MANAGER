@echo off
rem Builds PCManager.exe, then packages it into dist\PCManager-Setup-<version>.exe.
rem Needs Inno Setup 6: winget install JRSoftware.InnoSetup
call "%~dp0build.cmd" || exit /b 1

set ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe
if not exist "%ISCC%" set ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe
if not exist "%ISCC%" (
  echo Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup
  exit /b 1
)
"%ISCC%" /Q "%~dp0installer.iss" || exit /b 1

rem Portable copy: the app alone (no browser relay; use the installer for browser downloads).
for /f "delims=" %%v in ('powershell -NoProfile -Command "(Get-Item '%~dp0build\PCManager.exe').VersionInfo.ProductVersion"') do set VER=%%v
copy /y "%~dp0build\PCManager.exe" "%~dp0dist\PCManager-Portable-%VER%.exe" >nul || exit /b 1
echo Installer and portable exe written to %~dp0dist\
