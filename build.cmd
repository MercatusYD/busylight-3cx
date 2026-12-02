@echo off
rem Baut die Einzeldatei-EXE (selbsttragend, keine .NET-Installation auf dem Zielrechner nötig).
rem Nutzt das lokal im Benutzerprofil installierte .NET-SDK, falls vorhanden.

setlocal
set SDK=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe
if not exist "%SDK%" set SDK=dotnet

cd /d "%~dp0src\Busylight3CX"
"%SDK%" publish -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true
if errorlevel 1 goto :fehler

echo.
echo Fertig: %~dp0src\Busylight3CX\bin\Release\net8.0-windows\win-x64\publish\Busylight3CX.exe
exit /b 0

:fehler
echo.
echo Build fehlgeschlagen.
exit /b 1
