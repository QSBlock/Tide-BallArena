@echo off
rem Build the Unity Windows client with the FULL project path.
rem Do NOT use a short path such as C:\Games\TIDEBA~1 here: Unity may fail
rem to resolve scene MonoScript GUIDs, producing a player with missing scripts
rem (CameraFollow/HudStyle etc. disappear and the camera/UI break).
cd /d "%~dp0.."
if not exist "Logs" mkdir "Logs"
start "" /wait "C:\Program Files\Unity\Hub\Editor\6000.6.10f1\Editor\Unity.exe" -batchmode -quit -projectPath "%CD%" -executeMethod ClientBuildMenu.BuildClient -logFile "%CD%\Logs\build_client.log"
exit /b %ERRORLEVEL%
