@echo off
setlocal
rem Build the BepInEx plugin. Requires .NET SDK 6+ and BepInEx 6 bleeding edge
rem (Unity.IL2CPP, win-x64) extracted somewhere; point BEPINEX_CORE at its
rem BepInEx\core folder, e.g. set BEPINEX_CORE=C:\\bepinex\\BepInEx\\core
if "%BEPINEX_CORE%"=="" set "BEPINEX_CORE=%~dp0..\..\bepinex\be\BepInEx\core"
dotnet build -c Release -v q -p:BepInExCore="%BEPINEX_CORE%"
