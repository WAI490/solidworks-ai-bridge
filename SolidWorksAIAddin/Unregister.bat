@echo off
REM Run as Administrator to remove the add-in registration.
set REGASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe
set DLL=%~dp0bin\x64\Release\SolidWorksAIAddin.dll
"%REGASM%" /unregister "%DLL%"
echo Unregistered.
pause
