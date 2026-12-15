@echo off
chcp 65001 > nul
title KassenBlick Auto-Release

:: ==========================================
:: EINSTELLUNG (Hier einfach umschalten):
:: DEV     = Version + Datum & Uhrzeit (z.B. v1.1-261215-2310)
:: RELEASE = Saubere Version aus .csproj (z.B. v1.1)
:: ==========================================
set MODE=DEV
:: set MODE=RELEASE


:: Liest die Basis-Version aus der .csproj (z.B. 1.1) und baut den Tag zusammen
for /f "delims=" %%i in ('powershell -NoProfile -Command "$xml = [xml](Get-Content 'KassenBlick.UI\KassenBlick.UI.csproj'); $ver = ($xml.Project.PropertyGroup.Version, $xml.Project.PropertyGroup.VersionPrefix, $xml.Project.PropertyGroup.AssemblyVersion, '1.1' | Where-Object { $_ } | Select-Object -First 1).Trim(); if ('%MODE%' -eq 'DEV') { $date = Get-Date -Format 'yyMMdd-HHmm'; Write-Output ('v' + $ver + '-' + $date) } else { Write-Output ('v' + $ver) }"') do set version=%%i

echo ==========================================
echo  Modus:   %MODE%
echo  Release: %version%
echo ==========================================
echo.

echo [1/4] Speichere alle aktuellen Aenderungen...
git add .
git commit -m "Update fuer %version%"

echo [2/4] Lade Code auf GitHub hoch...
git push

echo [3/4] Erstelle Release-Markierung %version%...
git tag %version%

echo [4/4] Starte GitHub-Build...
git push origin %version%

echo.
echo ==========================================
echo  FERTIG! %version% wird auf GitHub gebaut.
echo ==========================================
pause
