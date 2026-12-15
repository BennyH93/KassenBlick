@echo off
chcp 65001 > nul
title KassenBlick Auto-Release

:: Liest exakt den Wert aus <Version> in KassenBlick.UI.csproj aus
for /f "delims=" %%i in ('powershell -NoProfile -Command "$xml = [xml](Get-Content 'KassenBlick.UI\KassenBlick.UI.csproj'); ($xml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).Trim()"') do set ver=%%i

if "%ver%"=="" (
    echo FEHLER: Keine ^<Version^> in KassenBlick.UI\KassenBlick.UI.csproj gefunden!
    pause
    exit /b
)

set tag=v%ver%

echo ==========================================
echo  Ausgelesene Version: %ver%
echo  GitHub-Tag:          %tag%
echo ==========================================
echo.

echo [1/4] Speichere alle aktuellen Aenderungen...
git add .
git commit -m "Release %tag%"

echo [2/4] Lade Code auf GitHub hoch...
git push
if errorlevel 1 (
    echo FEHLER beim Hochladen!
    pause
    exit /b
)

echo [3/4] Erstelle Release-Markierung %tag%...
git tag %tag%
if errorlevel 1 (
    echo FEHLER: Tag %tag% existiert bereits! Bitte Version in .csproj erhoehen.
    pause
    exit /b
)

echo [4/4] Starte GitHub-Build...
git push origin %tag%
if errorlevel 1 (
    echo FEHLER beim Starten des GitHub-Builds!
    pause
    exit /b
)

echo.
echo ==========================================
echo  FERTIG! %tag% wird jetzt auf GitHub gebaut.
echo ==========================================
timeout /t 2 > nul
exit
