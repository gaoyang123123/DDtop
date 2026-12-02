@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist dist mkdir dist
set "OUTPUT=dist\DDtop-v2.exe"
if not "%~1"=="" set "OUTPUT=%~1"
"%CSC%" /nologo /warn:4 /codepage:65001 /optimize+ /target:winexe /platform:anycpu /out:"%OUTPUT%" /win32icon:assets\naiwa.ico /win32manifest:DDtop.manifest /resource:assets\naiwa.png,naiwa /resource:assets\blink.png,blink /resource:assets\LICENCE.txt,NaiwaLicense /resource:assets\actions\frog-scissors.png,FrogScissors /resource:assets\actions\frog-book.png,FrogBook /resource:AgentSwarm.LICENSE.txt,AgentSwarmLicense /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.Net.Http.dll /reference:System.Security.dll /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll /reference:System.IO.Compression.dll Pet.cs PetAnimator.cs PetSurfaces.cs Capture.cs Assistant.cs Agent*.cs TaskBook.cs FileWorkspace.cs
exit /b %errorlevel%
