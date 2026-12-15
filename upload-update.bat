@echo off
chcp 65001 > nul
title KassenBlick Auto-Release

:: Liest die Version aus KassenBlick.UI.csproj aus und haengt -JJMMDD-HHmm an
for /f "delims=" %%i in ('powershell -NoProfile -Command "$xml = [xml](Get-Content 'KassenBlick.UI\KassenBlick.UI.csproj'); $ver = ($xml.Project.PropertyGroup.Version, $xml.Project.PropertyGroup.VersionPrefix, $xml.Project.PropertyGroup.AssemblyVersion, '1.0.0' | Where-Object { $_ } | Select-Object -First 1).Trim(); $date = Get-Date -Format 'yyMMdd-HHmm'; Write-Output ('v' + $ver + '-' + $date)"') do set version=%%i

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

