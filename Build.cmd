@echo off
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo .NET 10 SDK was not found. Install the official .NET 10 SDK, then run this script again.
  echo SDK downloads: https://dotnet.microsoft.com/download/dotnet/10.0
  exit /b 1
)
dotnet --version
if not "%errorlevel%"=="0" exit /b 1
echo Running the core test suite...
dotnet run --project tests\KoraIsland.Core.Tests\KoraIsland.Core.Tests.csproj -c Release
if not "%errorlevel%"=="0" exit /b 1
echo Running the Drop network test suite...
dotnet run --project tests\KoraIsland.Drop.Tests\KoraIsland.Drop.Tests.csproj -c Release
if not "%errorlevel%"=="0" exit /b 1
echo Running the Windows app regression suite...
dotnet run --project tests\KoraIsland.App.Tests\KoraIsland.App.Tests.csproj -c Release
if not "%errorlevel%"=="0" exit /b 1
echo Publishing a self-contained Windows x64 application...
rem Start from an empty folder so nothing from an older build is shipped.
if exist artifacts\win-x64 rmdir /s /q artifacts\win-x64
dotnet publish src\KoraIsland.App\KoraIsland.App.csproj -c Release -r win-x64 --self-contained true -o artifacts\win-x64
if not "%errorlevel%"=="0" exit /b 1
echo Bundling Kora Voice, the dictation engine...
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\bundle-voice.ps1
if not "%errorlevel%"=="0" exit /b 1
echo Staging public documentation and dependency notices...
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\stage-release-docs.ps1 -Publish artifacts\win-x64
if not "%errorlevel%"=="0" exit /b 1
echo Checking the publish for leftover names...
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\check-names.ps1 -Publish artifacts\win-x64
if not "%errorlevel%"=="0" exit /b 1
echo.
echo Build completed: artifacts\win-x64\KoraIsland.exe
echo Compilation is not a substitute for the Windows manual tests in docs\MANUAL_TESTS.md.
exit /b 0
