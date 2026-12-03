@echo off
rem Build a single-file importer executable (no Python needed on the target PC).
rem Requires: Python 3 with tkinter + PyInstaller   (pip install pyinstaller)
setlocal
cd /d "%~dp0"
python -m PyInstaller --noconfirm --onefile --windowed ^
  --name "LoveWMC-Importer" ^
  --distpath "..\..\dist\tools\dist_exe" ^
  --workpath build --specpath build lwmc_importer.py
if errorlevel 1 exit /b 1
echo.
echo [ok] built ..\..\dist\tools\dist_exe\LoveWMC-Importer.exe
