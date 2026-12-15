@echo off
setlocal
rem Build version.dll for LoveWMC ChartLoader.
rem Requires Visual Studio 2022+ with the MSVC x64 toolchain.

where cl >nul 2>nul
if not errorlevel 1 goto build

set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" (
  echo [!] Visual Studio Installer not found.
  echo     Install "Desktop development with C++" and run this again.
  exit /b 1
)

for /f "usebackq tokens=*" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSPATH=%%i"
if not defined VSPATH (
  echo [!] No Visual Studio installation with C++ tools found.
  exit /b 1
)

call "%VSPATH%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1

:build
echo [*] generating version_orig.lib
lib /nologo /DEF:version_orig.def /OUT:version_orig.lib /MACHINE:X64 || exit /b 1

echo [*] compiling
cl /nologo /std:c++17 /EHsc /O2 /MT /c mod.cpp proxy.cpp || exit /b 1

echo [*] linking
link /nologo /DLL /DEF:version_exports.def mod.obj proxy.obj version_orig.lib /OUT:version.dll /SUBSYSTEM:WINDOWS || exit /b 1

echo.
echo [ok] built legacy\native\version.dll
echo      copy it next to LoveWMC.exe together with bin\version_orig.dll
exit /b 0
