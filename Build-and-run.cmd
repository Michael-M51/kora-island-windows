@echo off
cd /d "%~dp0"
call Build.cmd
if errorlevel 1 (
  echo.
  echo Build did not complete. The error is shown above; no working binary is being claimed.
  pause
  exit /b 1
)
start "" "%~dp0artifacts\win-x64\KoraIsland.exe"
