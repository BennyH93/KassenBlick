@echo off
chcp 65001 > nul
title KassenBlick Auto-Release

:: Erstellt automatisch eine eindeutige Version aus Datum & Uhrzeit (z.B. v2026.12.15-2234)
for /f %%i in ('powershell -NoProfile -Command "Get-Date -Format 'vyyyy.MM.dd-HHmm'"') do set version=%%i

echo ==========================================
echo  Starte Release: %version%
echo ==========================================
echo.

echo [1/4] Speichere alle aktuellen Aenderungen...
git add .
git commit -m "Update fuer Release %version%"

echo [2/4] Lade Code auf GitHub hoch...
git push

echo [3/4] Erstelle Release-Markierung %version%...
git tag %version%

echo [4/4] Starte GitHub-Build...
git push origin %version%

echo.
echo ==========================================
echo FERTIG! GitHub baut jetzt KassenBlick.exe!
echo ==========================================
timeout /t 5 > nul
