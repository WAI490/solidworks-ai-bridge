@echo off
REM Builds SolidWorksAIBridge-Setup-v<VERSION>.exe with Inno Setup 6.
REM 1) Build the add-in first: Visual Studio, Release | x64 (SolidWorks closed).
REM 2) Double-click this file. Output: installer\Output\
REM
REM New in this version: also packs the MCP server and the registration
REM helper into exes with PyInstaller, so end users need no Python:
REM   McpServer\server.py   -> payload\solidworks-mcp\solidworks-mcp.exe
REM                            (onedir: exe + _internal folder; starts fast,
REM                             which matters because AI apps launch it over
REM                             stdio and wait for it to answer)
REM   installer\register_mcp.py -> payload\register-mcp.exe
REM                            (onefile; stdlib only, small)
REM No manual pip setup: the script creates installer\.venv-build with
REM pinned pyinstaller + "mcp>=1.2.0,<2" (server.py needs mcp 1.x).
setlocal
set VERSION=1.6.0
set ROOT=%~dp0..
set SRC=%ROOT%\SolidWorksAIAddin\bin\x64\Release
set PAYLOAD=%~dp0payload

if not exist "%SRC%\SolidWorksAIAddin.dll" (
  echo Add-in DLL not found: %SRC%\SolidWorksAIAddin.dll
  echo Build the project first: Visual Studio - Configuration Release, Platform x64 - Build.
  pause
  exit /b 1
)

if not exist "%~dp0register_mcp.py" (
  echo register_mcp.py not found next to this file: %~dp0register_mcp.py
  echo Copy register_mcp.py into the installer folder, then run again.
  pause
  exit /b 1
)

REM --- Check Python + PyInstaller + mcp --------------------------------
set PYTHON=
where python >nul 2>nul && set PYTHON=python
if "%PYTHON%"=="" where py >nul 2>nul && set PYTHON=py
if "%PYTHON%"=="" (
  echo Python was not found on PATH.
  echo Install Python 3.11+ from https://www.python.org/downloads/
  echo tick "Add python.exe to PATH", then run this file again.
  pause
  exit /b 1
)
REM server.py needs mcp 1.x (FastMCP); mcp 2.x renamed it and the packed
REM exe crashes on launch. Pack inside an isolated venv with pinned
REM versions so the build PC's own Python packages are never touched.
set VENV=%~dp0.venv-build
if not exist "%VENV%\Scripts\python.exe" (
  echo Creating isolated build venv with pinned mcp 1.x...
  %PYTHON% -m venv "%VENV%"
  if errorlevel 1 (
    echo Failed to create venv at %VENV%
    pause
    exit /b 1
  )
)
"%VENV%\Scripts\python.exe" -c "import PyInstaller, mcp.server.fastmcp" >nul 2>nul
if errorlevel 1 (
  echo Installing pyinstaller and "mcp>=1.2.0,<2" into the build venv...
  "%VENV%\Scripts\python.exe" -m pip install --upgrade pip
  "%VENV%\Scripts\python.exe" -m pip install pyinstaller "mcp>=1.2.0,<2"
  if errorlevel 1 (
    echo pip install into the build venv FAILED - see messages above.
    pause
    exit /b 1
  )
)
"%VENV%\Scripts\python.exe" -c "import mcp.server.fastmcp" >nul 2>nul
if errorlevel 1 (
  echo The build venv still cannot import mcp.server.fastmcp.
  echo Delete %VENV% and run this file again.
  pause
  exit /b 1
)
set PYTHON="%VENV%\Scripts\python.exe"

echo Staging payload...
if not exist "%PAYLOAD%" mkdir "%PAYLOAD%"
copy /y "%SRC%\SolidWorksAIAddin.dll" "%PAYLOAD%\" >nul
copy /y "%ROOT%\SolidWorksAIAddin\SolidWorksAIAddin.png" "%PAYLOAD%\" >nul
copy /y "%SRC%\SolidWorks.Interop.sldworks.dll" "%PAYLOAD%\" >nul
copy /y "%SRC%\SolidWorks.Interop.swconst.dll" "%PAYLOAD%\" >nul
copy /y "%SRC%\SolidWorks.Interop.swpublished.dll" "%PAYLOAD%\" >nul
copy /y "%ROOT%\SolidWorksAIAddin\icon*.png" "%PAYLOAD%\" >nul

REM --- Pack the MCP server (onedir) ------------------------------------
REM --console is required: AI apps talk to it over stdio. server.py only
REM prints in --http link mode, never in stdio mode, so stdout stays clean
REM for the MCP protocol.
echo Packing MCP server with PyInstaller (onedir)...
%PYTHON% -m PyInstaller --noconfirm --clean --onedir --console ^
  --name solidworks-mcp ^
  --distpath "%PAYLOAD%" ^
  --workpath "%~dp0build\pyi-server" ^
  --specpath "%~dp0build" ^
  "%ROOT%\McpServer\server.py"
if errorlevel 1 (
  echo.
  echo PyInstaller FAILED for McpServer\server.py - see messages above.
  pause
  exit /b 1
)
if not exist "%PAYLOAD%\solidworks-mcp\solidworks-mcp.exe" (
  echo Expected %PAYLOAD%\solidworks-mcp\solidworks-mcp.exe was not produced.
  pause
  exit /b 1
)

REM --- Pack the registration helper (onefile) --------------------------
echo Packing register-mcp helper with PyInstaller (onefile)...
%PYTHON% -m PyInstaller --noconfirm --clean --onefile --console ^
  --name register-mcp ^
  --distpath "%PAYLOAD%" ^
  --workpath "%~dp0build\pyi-register" ^
  --specpath "%~dp0build" ^
  "%~dp0register_mcp.py"
if errorlevel 1 (
  echo.
  echo PyInstaller FAILED for register_mcp.py - see messages above.
  pause
  exit /b 1
)
if not exist "%PAYLOAD%\register-mcp.exe" (
  echo Expected %PAYLOAD%\register-mcp.exe was not produced.
  pause
  exit /b 1
)

set ISCC=
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe
if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" set ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe
if exist "%USERPROFILE%\AppData\Local\Programs\Inno Setup 6\ISCC.exe" set ISCC=%USERPROFILE%\AppData\Local\Programs\Inno Setup 6\ISCC.exe
if "%ISCC%"=="" (
  echo Inno Setup 6 was not found. It is a free, one-time install:
  echo   https://jrsoftware.org/isdl.php
  echo Install it, then run this file again.
  pause
  exit /b 1
)

echo Compiling installer with "%ISCC%" ...
"%ISCC%" /DAppVersion=%VERSION% "%~dp0SolidWorksAIBridge.iss"
if errorlevel 1 (
  echo.
  echo Installer build FAILED - see the messages above.
  pause
  exit /b 1
)
echo.
echo Done: %~dp0Output\SolidWorksAIBridge-Setup-v%VERSION%.exe
echo Run it as administrator on any PC with SolidWorks. Close SolidWorks first.
pause
