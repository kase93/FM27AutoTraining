@echo off
setlocal
rem Copies the built plugin into the game. Refuses while FM27 is open (the DLL is locked).
set "GAME=C:\Program Files (x86)\Steam\steamapps\common\Football Manager 27"
set "SRC=%~dp0src\Fm27AutoTraining\bin\Release\Fm27AutoTraining.dll"
set "DST=%GAME%\BepInEx\plugins\Fm27AutoTraining.dll"

for /f %%p in ('powershell -NoProfile -Command "if (Get-Process fm -ErrorAction SilentlyContinue) { 'running' }"') do set "RUNNING=%%p"
if /i "%RUNNING%"=="running" (
  echo FM27 is running: close it and run this script again.
  exit /b 1
)

if not exist "%SRC%" (
  echo No build found. Run:
  echo   dotnet build src\Fm27AutoTraining -c Release
  exit /b 1
)

copy /Y "%SRC%" "%DST%" >nul
if errorlevel 1 (
  echo Copy failed. Check the game path in this script.
  exit /b 1
)

for %%f in ("%DST%") do echo Copied ^(%%~zf bytes, %%~tf^): %DST%
