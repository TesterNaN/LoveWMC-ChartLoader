@echo off
setlocal
set "DEST=%~1"
if "%DEST%"=="" set "DEST=D:\Program Files (x86)\Steam\steamapps\common\LoveWMC Demo\game"

if not exist "%DEST%\LoveWMC.exe" (
  echo [!] LoveWMC.exe not found in "%DEST%"
  echo     usage: install.bat "path\to\game"
  pause
  exit /b 1
)

rem remove the old version.dll proxy install if present
if exist "%DEST%\version.dll" del /F "%DEST%\version.dll" >nul 2>&1
if exist "%DEST%\version_orig.dll" del /F "%DEST%\version_orig.dll" >nul 2>&1

if not exist "%~dp0BepInEx\core\BepInEx.Unity.IL2CPP.dll" (
  echo [!] BepInEx runtime not found next to install.bat.
  echo     Use the release zip, which bundles BepInEx 6 bleeding edge ^(IL2CPP, win-x64^).
  pause
  exit /b 1
)

xcopy /E /I /Y "%~dp0BepInEx" "%DEST%\BepInEx\" >nul || goto :fail
xcopy /E /I /Y "%~dp0dotnet" "%DEST%\dotnet\" >nul || goto :fail
copy /Y "%~dp0winhttp.dll" "%DEST%\" >nul || goto :fail
copy /Y "%~dp0doorstop_config.ini" "%DEST%\" >nul || goto :fail

if not exist "%DEST%\Mods\LoveWMC\songs" mkdir "%DEST%\Mods\LoveWMC\songs" >nul 2>&1
echo.
echo [ok] BepInEx + LoveWMC.ChartLoader installed to "%DEST%"
echo [ok] drop charts into "%DEST%\Mods\LoveWMC\songs\<name>\data_01.txt"
echo [ok] log: "%DEST%\Mods\LoveWMC\mod.log" and "%DEST%\BepInEx\LogOutput.log"
pause
exit /b 0

:fail
echo [!] copy failed - is the game running? close it and retry.
pause
exit /b 1
