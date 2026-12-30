@echo off
setlocal
cd /d "%~dp0..\src" || exit /b 1
set "SEAT_ROOT=%~dp0.."
set "folder=%TEMP%\seat-online-%RANDOM%-%RANDOM%"
if exist "%folder%" exit /b 1
mkdir "%folder%" || exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /nowarn:0649 /utf8output /codepage:65001 /platform:x64 /main:OnlineTests /out:"%folder%\test.exe" ^
    /r:Microsoft.CSharp.dll /lib:"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll /r:System.ServiceProcess.dll /r:System.Security.dll /r:System.IO.Compression.dll /r:System.Management.dll ^
    SeatTray.cs SeatService.cs SeatLink.cs SeatInput.cs SeatDoor.cs SeatPause.cs Session.cs UsbDevice.cs Handshake.cs SeatGate.cs SeatOnline.cs Ways.cs Rights.cs SeatFence.cs SeatWatch.cs SeatSteam.cs SeatTwin.cs SeatPlay.cs SeatPanel.cs Look.cs Lang.cs Fetch.cs Line.cs Frames.cs Pads.cs Update.cs UpdateKey.cs ^
    /resource:ui\Theme.xaml,Theme.xaml /resource:lang\en.txt,en.txt /resource:lang\ru.txt,ru.txt /resource:ui\Panel.xaml,Panel.xaml /resource:ui\Play.xaml,Play.xaml /resource:ui\Bar.xaml,Bar.xaml /resource:ui\Connect.xaml,Connect.xaml /resource:ui\Setup.xaml,Setup.xaml /resource:ui\Ask.xaml,Ask.xaml ..\client\Connect.cs ..\client\Session.cs ..\client\Caller.cs ..\client\Road.cs ..\tests\GateTests.cs ..\tests\FetchTests.cs ..\tests\LineTests.cs ..\tests\NewTests.cs ..\tests\SteamTests.cs ..\tests\TwinTests.cs ..\tests\LangTests.cs ..\tests\OnlineTests.cs || exit /b 1
"%folder%\test.exe"
set "result=%errorlevel%"
rmdir /s /q "%folder%"
exit /b %result%
