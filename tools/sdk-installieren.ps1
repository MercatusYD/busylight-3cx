# Installiert lokal im Benutzerprofil ein .NET-8-SDK (kein Administrator nötig).
# Nötig, wenn auf dem Rechner nur die .NET-Laufzeit vorhanden ist (Normalfall bei 3CX-Arbeitsplätzen).

$ErrorActionPreference = 'Stop'
$ziel = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'

Write-Host "Installiere .NET-8-SDK nach $ziel ..."
$skript = Join-Path $env:TEMP 'dotnet-install.ps1'
Invoke-WebRequest -UseBasicParsing -Uri https://dot.net/v1/dotnet-install.ps1 -OutFile $skript
& $skript -Channel 8.0 -InstallDir $ziel -NoPath

Write-Host ""
Write-Host "Installierte SDKs:"
& (Join-Path $ziel 'dotnet.exe') --list-sdks
Write-Host ""
Write-Host "Fertig. build.cmd findet das SDK automatisch."
