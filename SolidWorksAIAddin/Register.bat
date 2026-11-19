@echo off
REM Run this as Administrator AFTER building in Visual Studio (Release | x64)
REM It registers the add-in with SolidWorks via regasm.
set REGASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe
set DLL=%~dp0bin\x64\Release\SolidWorksAIAddin.dll
if not exist "%DLL%" (
  echo DLL not found: %DLL%
  echo Build the project first: Visual Studio -^> Configuration: Release, Platform: x64 -^> Build.
  pause
  exit /b 1
)
"%REGASM%" /codebase "%DLL%"
echo.
echo Registered. Now open SolidWorks -^> Tools -^> Add-ins -^> tick "SolidWorks AI Bridge".
pause
