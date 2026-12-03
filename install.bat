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
echo [ok] version.dll

rem The proxy forwards every call to the original system DLL, so it needs a
rem copy named version_orig.dll next to it. We copy the system one at install
rem time instead of shipping Microsoft's binary in this repository.
if not exist "%DEST%\version_orig.dll" (
  if exist "%SystemRoot%\System32\version.dll" (
    copy /Y "%SystemRoot%\System32\version.dll" "%DEST%\version_orig.dll" >nul
    echo [ok] version_orig.dll ^(copied from System32^)
  ) else (
    echo [!] could not find %SystemRoot%\System32\version.dll
    echo     copy your system version.dll and rename it to version_orig.dll
  )
) else (
  echo [ok] version_orig.dll already present
)

if not exist "%DEST%\Mods\LoveWMC\songs" mkdir "%DEST%\Mods\LoveWMC\songs" >nul 2>&1
echo.
echo [ok] installed to "%DEST%"
echo [ok] drop charts into "%DEST%\Mods\LoveWMC\songs\<name>\data_01.txt"
pause
exit /b 0

:fail
echo [!] copy failed - is the game running? close it and retry.
pause
exit /b 1
