@echo off
rem Rebuild dist\GS.Download.Sorter.exe (C# compiler ships with Windows).
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File make-assets.ps1 || exit /b 1
if not exist dist mkdir dist
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /win32icon:app.ico ^
  /resource:res\grifon.png,grifon.png /resource:res\logo.png,logo.png /resource:app.ico,app.ico /resource:Organizer.ps1,Organizer.ps1 ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.Web.Extensions.dll /r:Microsoft.CSharp.dll /r:System.Core.dll ^
  /out:dist\GS.Download.Sorter.exe DownloadOrganizer.cs LiquidGriffin.cs Ui.cs Tray.cs Updater.cs
