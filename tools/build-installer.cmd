@echo off
rem Baut das Installationsprogramm (Einzeldatei mit eingebetteter Anwendung).
rem
rem Ablauf:
rem   1. Anwendung als Einzeldatei bauen (selbsttragend)
rem   2. Anwendung packen und dem Installationsprogramm als Anhang mitgeben
rem   3. Installationsprogramm als Einzeldatei bauen
rem
rem Ergebnis: src\Setup\bin\Release\net8.0-windows\win-x64\publish\Busylight3CX-Setup.exe

setlocal
set SDK=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe
if not exist "%SDK%" set SDK=dotnet
cd /d "%~dp0.."

echo [1/3] Anwendung bauen ...
"%SDK%" publish "src\Busylight3CX" -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true -v q --nologo || goto :fehler

set APP=src\Busylight3CX\bin\Release\net8.0-windows\win-x64\publish\Busylight3CX.exe
if not exist "%APP%" (
  echo Anwendung wurde nicht gebaut: %APP%
  goto :fehler
)

echo [2/3] Anwendung packen ...
if not exist "src\Setup\payload" mkdir "src\Setup\payload"
powershell -NoProfile -Command ^
  "$in = (Resolve-Path '%APP%').Path; $out = Join-Path (Get-Location) 'src\Setup\payload\Busylight3CX.exe.gz';" ^
  "if (Test-Path $out) { Remove-Item $out -Force };" ^
  "$src = [IO.File]::OpenRead($in); $dst = [IO.File]::Create($out);" ^
  "$gz = New-Object IO.Compression.GZipStream($dst, [IO.Compression.CompressionLevel]::Optimal);" ^
  "$src.CopyTo($gz); $gz.Close(); $dst.Close(); $src.Close();" ^
  "Write-Host ('      ' + [math]::Round((Get-Item $out).Length / 1MB, 1) + ' MB')" || goto :fehler

echo [3/3] Installationsprogramm bauen ...
rem PublishTrimmed: Der Installer braucht von der .NET-Laufzeit nur einen Bruchteil -
rem ungenutzte Teile werden entfernt (rund 20 MB weniger).
"%SDK%" publish "src\Setup" -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=true -p:TrimMode=partial ^
  -v q --nologo || goto :fehler

echo.
echo Fertig: src\Setup\bin\Release\net8.0-windows\win-x64\publish\Busylight3CX-Setup.exe
exit /b 0

:fehler
echo.
echo Build fehlgeschlagen.
exit /b 1
