@echo off
rem Prefer the packaged exe (release zip), fall back to the Python script (source tree).
if exist "%~dp0LoveWMC-Importer.exe" (
  start "" "%~dp0LoveWMC-Importer.exe"
  exit /b 0
)
start "" pythonw "%~dp0tools\lwmc_importer.py"
