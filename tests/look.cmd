@echo off
rem Tests the owner's window onto the friend's screen. Opens it for some seconds in the corner of this screen.
setlocal
cd /d "%~dp0" || exit /b 1
if not defined VCToolsVersion for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do call "%%i\VC\Auxiliary\Build\vcvars64.bat" >nul
set "folder=%TEMP%\seat-look-%RANDOM%-%RANDOM%"
mkdir "%folder%" || exit /b 1
cl /nologo /W3 /EHsc /std:c++20 /DUNICODE /O2 /MT /utf-8 /Fo"%folder%\\" /Fe"%folder%\looktest.exe" looktest.cpp windowsapp.lib user32.lib gdi32.lib dxgi.lib d3d11.lib || exit /b 1
set "seen=%~2"
if "%~1"=="" (set "look=..\dist\seatlook.exe") else set "look=%~1"
"%folder%\looktest.exe" "%look%" %seen%
set "result=%errorlevel%"
rmdir /s /q "%folder%"
exit /b %result%
