@echo off
setlocal
cd /d "%~dp0"
start "Tide - type quit to close" /D "%~dp0Server" "%~dp0Server\bin\BallArena.Server.exe" --root . --config config\local64.json
timeout /t 3 /nobreak >nul
start "" /D "%~dp0Client" "%~dp0Client\BallArena.exe" -force-d3d11 --server 127.0.0.1:7777 --autoready --pack tide-pack
