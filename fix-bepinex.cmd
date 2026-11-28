@echo off
setlocal
rem Reinstalls BepInEx 6 IL2CPP (be.793) WITHOUT touching plugins\ or config\.
rem Usage: close FM27 and run this script.

set "GAME=C:\Program Files (x86)\Steam\steamapps\common\Football Manager 27"
set "ZIP=%~dp0_ref\bepinex-be793.zip"
set "TMP=%TEMP%\bepinex-fix"

for /f %%p in ('powershell -NoProfile -Command "if (Get-Process fm -ErrorAction SilentlyContinue) { 'running' }"') do set "RUNNING=%%p"
if /i "%RUNNING%"=="running" (
  echo FM27 is running: close it and run this script again.
  exit /b 1
)

if not exist "%ZIP%" (
  echo Missing %ZIP%
  exit /b 1
)

echo Extracting BepInEx into a temp folder...
if exist "%TMP%" rmdir /s /q "%TMP%"
powershell -NoProfile -Command "Expand-Archive -LiteralPath '%ZIP%' -DestinationPath '%TMP%' -Force"
if errorlevel 1 (
  echo Could not extract the zip.
  exit /b 1
)

echo Copying over the installation (plugins and config untouched)...
copy /Y "%TMP%\winhttp.dll"              "%GAME%\winhttp.dll"              >nul
copy /Y "%TMP%\doorstop_config.ini"      "%GAME%\doorstop_config.ini"      >nul
copy /Y "%TMP%\.doorstop_version"        "%GAME%\.doorstop_version"        >nul
xcopy /E /I /Y /Q "%TMP%\BepInEx\core"     "%GAME%\BepInEx\core"     >nul
xcopy /E /I /Y /Q "%TMP%\BepInEx\patchers" "%GAME%\BepInEx\patchers" >nul
xcopy /E /I /Y /Q "%TMP%\dotnet"           "%GAME%\dotnet"           >nul

echo.
echo Done. Boot files:
for %%f in ("%GAME%\winhttp.dll" "%GAME%\doorstop_config.ini" "%GAME%\.doorstop_version") do echo   %%~nxf  %%~zf bytes
echo Core: 
dir /b "%GAME%\BepInEx\core\*.dll" | find /c ".dll"
echo.
echo Start FM27 (the first load is slow: it regenerates interop) and check BepInEx\LogOutput.log
