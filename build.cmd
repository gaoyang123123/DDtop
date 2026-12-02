@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist dist mkdir dist
set "OUTPUT=dist\DDtop-v3.exe"
if not "%~1"=="" set "OUTPUT=%~1"
for %%F in ("%CSC%") do set "WPF=%%~dpFWPF"
"%CSC%" /nologo /lib:"%WPF%" /reference:UIAutomationClient.dll /reference:UIAutomationTypes.dll /reference:WindowsBase.dll /warn:4 /codepage:65001 /optimize+ /target:winexe /platform:anycpu /out:"%OUTPUT%" /win32icon:assets\naiwa-v3.ico /win32manifest:DDtop.manifest /resource:assets\LICENCE.txt,NaiwaLicense /resource:assets\actions\frog-scissors.png,FrogScissors /resource:assets\actions\frog-book.png,FrogBook /resource:AgentSwarm.LICENSE.txt,AgentSwarmLicense /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.Net.Http.dll /reference:System.Security.dll /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll /reference:System.IO.Compression.dll Pet.cs PetAnimator.cs Rig*.cs PetActions.cs GestureCommand.cs GestureIpc.cs CompanionMemory.cs PetSurfaces.cs Capture.cs Assistant.cs Agent*.cs TaskBook.cs FileWorkspace.cs
exit /b %errorlevel%
