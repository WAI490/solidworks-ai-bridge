@echo off
REM Gives you a PUBLIC https link to your local SolidWorks MCP server,
REM for AI services that only accept a public URL (not localhost).
REM
REM One-time setup: install cloudflared
REM   winget install --id Cloudflare.cloudflared
REM
REM WARNING: anyone who has the public link can control your SolidWorks
REM while the tunnel is open. Use it only while you need it, never share
REM the link, and close BOTH windows when you are done. The link changes
REM every run.
cd /d %~dp0
start "SolidWorks MCP (local)" cmd /k python server.py --http
timeout /t 3 >nul
echo Your public link will appear below - add /mcp at the end of it.
echo Example: https://random-words.trycloudflare.com/mcp
echo.
cloudflared tunnel --url http://localhost:8000
pause
