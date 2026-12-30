@echo off
setlocal
cd /d "%~dp0src"
if not exist ..\dist mkdir ..\dist
rem /managed: only the C# part, when dist already holds the rest (see package.ps1)
if "%~1"=="/managed" goto managed
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%i"
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cl /nologo /D_CRT_SECURE_NO_WARNINGS /W4 /EHsc /std:c++17 /O2 /MT /utf-8 /Fo%TEMP%\ /Fe..\dist\seatview.exe seatview.cpp seatsound.cpp windowsapp.lib ole32.lib avrt.lib user32.lib dxgi.lib d3d11.lib dxguid.lib winmm.lib advapi32.lib d3dcompiler.lib shlwapi.lib dwmapi.lib /link /SUBSYSTEM:WINDOWS /ENTRY:wmainCRTStartup || exit /b 1
set rdp=%~dp0freerdp
cl /nologo /LD /D_CRT_SECURE_NO_WARNINGS /W3 /wd4081 /EHsc /std:c++17 /O2 /MD /utf-8 /I"%rdp%\dist\include\freerdp3" /I"%rdp%\dist\include\winpr3" /I"%rdp%\ssl\include" /Fo%TEMP%\ /Fe..\dist\seatlink.dll seatlink.cpp /link /IMPLIB:%TEMP%\seatlink.lib /LIBPATH:"%rdp%\dist\lib" freerdp3.lib winpr3.lib freerdp-client3.lib winmm.lib || exit /b 1
copy /y "%rdp%\dist\bin\*.dll" ..\dist >nul & copy /y "%rdp%\ssl\bin\*.dll" ..\dist >nul
cl /nologo /D_CRT_SECURE_NO_WARNINGS /EHsc /std:c++17 /O2 /MT /utf-8 /Fo%TEMP%\ /Fe..\dist\seateye.exe seateye.cpp user32.lib gdi32.lib dwmapi.lib winmm.lib /link /SUBSYSTEM:WINDOWS /ENTRY:mainCRTStartup || exit /b 1
:managed
if not defined vs for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%i"
if not defined VCToolsVersion call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cl /nologo /W4 /EHsc /std:c++17 /O2 /MT /guard:cf /utf-8 /Fo%TEMP%\ /Fe..\dist\seatmoat.exe seatmoat.cpp fwpuclnt.lib iphlpapi.lib ws2_32.lib advapi32.lib rpcrt4.lib /link /guard:cf /DEPENDENTLOADFLAG:0x800 || exit /b 1
rc /nologo /fo %TEMP%\seatlook.res seatlook.rc || exit /b 1
cl /nologo /W3 /EHsc /std:c++20 /DUNICODE /O2 /MT /guard:cf /utf-8 /D_CRT_SECURE_NO_WARNINGS /Fo%TEMP%\ /Fe..\dist\seatlook.exe seatlook.cpp %TEMP%\seatlook.res windowsapp.lib user32.lib gdi32.lib dwmapi.lib dxgi.lib d3d11.lib advapi32.lib /link /SUBSYSTEM:WINDOWS /guard:cf /DEPENDENTLOADFLAG:0x800 || exit /b 1
set net=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set csc=%net%\csc.exe
set wpf=/lib:%net%\WPF /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll
set opt=/nologo /optimize /nowarn:0649 /utf8output /codepage:65001 /platform:x64 /target:winexe /win32icon:seat.ico /r:System.Web.Extensions.dll /r:System.ServiceProcess.dll /r:System.Security.dll /r:Microsoft.CSharp.dll /r:System.IO.Compression.dll %wpf%
set seat=SeatTray.cs SeatService.cs SeatLink.cs SeatInput.cs SeatDoor.cs SeatPause.cs Session.cs UsbDevice.cs Handshake.cs SeatGate.cs SeatOnline.cs Ways.cs Rights.cs SeatFence.cs SeatWatch.cs SeatSteam.cs SeatTwin.cs SeatPlay.cs SeatPanel.cs Look.cs Lang.cs Line.cs Frames.cs Pads.cs Update.cs UpdateKey.cs Fetch.cs
powershell -NoProfile -ExecutionPolicy Bypass -File ..\sign.ps1 key || exit /b 1
%csc% %opt% /out:..\dist\Seat.exe /resource:ui\Theme.xaml,Theme.xaml /resource:lang\en.txt,en.txt /resource:lang\ru.txt,ru.txt /resource:ui\Panel.xaml,Panel.xaml /resource:ui\Play.xaml,Play.xaml /resource:ui\Bar.xaml,Bar.xaml /resource:ui\Ask.xaml,Ask.xaml SeatAssembly.cs %seat% || exit /b 1
%csc% /nologo /optimize /utf8output /codepage:65001 /platform:x64 /target:winexe /win32icon:seat.ico /r:System.Web.Extensions.dll /r:System.IO.Compression.dll %wpf% /resource:ui\Theme.xaml,Theme.xaml /resource:lang\en.txt,en.txt /resource:lang\ru.txt,ru.txt /resource:ui\Connect.xaml,Connect.xaml /resource:ui\Ask.xaml,Ask.xaml /out:..\SecondSeatConnect.exe ..\client\Program.cs ..\client\Connect.cs ..\client\Session.cs ..\client\Caller.cs ..\client\Road.cs Handshake.cs Fetch.cs Look.cs Lang.cs Line.cs Update.cs UpdateKey.cs || exit /b 1
copy /y ..\THIRD-PARTY.txt ..\dist >nul
set setup=%opt% /main:Setup /win32manifest:setup.manifest /resource:ui\Theme.xaml,Theme.xaml /resource:lang\en.txt,en.txt /resource:lang\ru.txt,ru.txt /resource:ui\Setup.xaml,Setup.xaml /resource:ui\Ask.xaml,Ask.xaml /r:System.DirectoryServices.AccountManagement.dll SeatSetup.cs SetupStart.cs %seat%
%csc% /out:..\dist\Setup.exe %setup% || exit /b 1
powershell -NoProfile -ExecutionPolicy Bypass -File ..\sign.ps1 files || exit /b 1
%WINDIR%\System32\tar.exe -a -cf %TEMP%\seat-dist.zip -C ..\dist . || exit /b 1
%csc% /out:..\SecondSeatSetup.exe /resource:%TEMP%\seat-dist.zip,dist %setup% || exit /b 1
powershell -NoProfile -ExecutionPolicy Bypass -File ..\sign.ps1 setup || exit /b 1
echo BUILT
