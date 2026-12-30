@echo off
setlocal
cd /d "%~dp0..\src" || exit /b 1
set "test=%TEMP%\seat-input-%RANDOM%-%RANDOM%.exe"
if exist "%test%" exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /nowarn:0649 /platform:x64 /main:InputTests /out:"%test%" ^
    /r:System.Web.Extensions.dll /r:System.ServiceProcess.dll /r:System.Security.dll /r:System.IO.Compression.dll /r:Microsoft.CSharp.dll /lib:"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll ^
    SeatTray.cs SeatService.cs SeatLink.cs SeatInput.cs SeatDoor.cs SeatPause.cs Session.cs UsbDevice.cs Handshake.cs SeatGate.cs SeatOnline.cs Ways.cs Rights.cs SeatFence.cs SeatWatch.cs SeatSteam.cs SeatTwin.cs SeatPlay.cs SeatPanel.cs Look.cs Lang.cs Line.cs Fetch.cs Frames.cs Pads.cs Update.cs UpdateKey.cs ..\tests\InputTests.cs || exit /b 1
"%test%"
set "result=%errorlevel%"
del "%test%"
exit /b %result%
