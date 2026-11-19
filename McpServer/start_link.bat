@echo off
REM Starts the MCP server in HTTP (link) mode.
REM Connection link: http://localhost:8000/mcp
REM Keep this window open while you use it. SolidWorks + add-in must be running.
cd /d %~dp0
echo Starting SolidWorks MCP server in LINK mode...
echo Connection link: http://localhost:8000/mcp
echo.
python server.py --http
pause
