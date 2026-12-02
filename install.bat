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
copy /Y "%~dp0bin\version.dll" "%DEST%\" >nul || goto :fail
copy /Y "%~dp0bin\version_orig.dll" "%DEST%\" >nul || goto :fail
if not exist "%DEST%\Mods\LoveWMC\songs" mkdir "%DEST%\Mods\LoveWMC\songs" >nul 2>&1
echo [ok] installed to "%DEST%"
echo [ok] drop charts into "%DEST%\Mods\LoveWMC\songs\<name>\data_01.txt"
pause
exit /b 0
:fail
echo [!] copy failed - is the game running? close it and retry.
pause
exit /b 1
