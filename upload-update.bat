@echo off
chcp 65001 > nul
title KassenBlick Release

:: === MODUS UMSCHALTEN (eine der beiden Zeilen mit :: auskommentieren) ===

:: 1. DEBUG-MODUS: Erhoeht die letzte kleine Ziffer automatisch um +1
for /f "delims=" %%i in ('powershell -NoProfile -Command "$path = 'KassenBlick.UI\KassenBlick.UI.csproj'; $content = Get-Content $path -Raw -Encoding UTF8; if ($content -match '<Version>\s*([0-9]+\.[0-9]+(?:\.[0-9]+)?(?:\.[0-9]+)?)\s*</Version>') { $ver = [version]$matches[1]; if ($ver.Revision -ge 0) { $newVer = '{0}.{1}.{2}.{3}' -f $ver.Major, $ver.Minor, $ver.Build, ($ver.Revision + 1) } elseif ($ver.Build -ge 0) { $newVer = '{0}.{1}.{2}' -f $ver.Major, $ver.Minor, ($ver.Build + 1) } else { $newVer = '{0}.{1}.1' -f $ver.Major, $ver.Minor }; $content = [regex]::Replace($content, '<Version>.*?</Version>', ('<Version>' + $newVer + '</Version>')); Set-Content $path $content -NoNewline -Encoding UTF8; Write-Output $newVer }"') do set ver=%%i

:: 2. RELEASE-MODUS: Uebernimmt die grosse Version unveraendert aus der .csproj
::for /f "delims=" %%i in ('powershell -NoProfile -Command "$path = 'KassenBlick.UI\KassenBlick.UI.csproj'; $content = Get-Content $path -Raw -Encoding UTF8; if ($content -match '<Version>([^<]+)</Version>') { Write-Output $matches[1].Trim() }"') do set ver=%%i

:: ========================================================================

if "%ver%"=="" (
    echo FEHLER: Keine ^<Version^> in KassenBlick.UI\KassenBlick.UI.csproj gefunden oder ungueltiges Format!
    pause
    exit /b 1
)

set tag=v%ver%

echo ==========================================
echo  Aktive Version: %ver%
echo  GitHub-Tag:     %tag%
echo ==========================================
echo.

:: Vorab-Check: Existiert der Tag bereits lokal oder auf GitHub?
git rev-parse "%tag%" >nul 2>&1
if not errorlevel 1 (
    echo FEHLER: Der Tag %tag% existiert bereits lokal!
    echo Bitte erhoehe die ^<Version^> in KassenBlick.UI\KassenBlick.UI.csproj.
    pause
    exit /b 1
)

git ls-remote --tags origin "refs/tags/%tag%" | findstr "%tag%" >nul 2>&1
if not errorlevel 1 (
    echo FEHLER: Der Tag %tag% existiert bereits auf GitHub!
    echo Bitte erhoehe die ^<Version^> in KassenBlick.UI\KassenBlick.UI.csproj.
    pause
    exit /b 1
)

echo [1/4] Speichere alle aktuellen Aenderungen...
git add .
git commit -m "Release %tag%"

echo [2/4] Lade Code auf GitHub hoch...
git push
if errorlevel 1 (
    echo FEHLER beim Hochladen!
    pause
    exit /b 1
)

echo [3/4] Erstelle Release-Markierung %tag%...
git tag %tag%
if errorlevel 1 (
    echo FEHLER: Tag %tag% existiert bereits!
    pause
    exit /b 1
)

echo [4/4] Starte GitHub-Build...
git push origin %tag%
if errorlevel 1 (
    echo FEHLER beim Starten des GitHub-Builds!
    pause
    exit /b 1
)

echo.
echo ==========================================
echo  FERTIG! %tag% wird jetzt auf GitHub gebaut.
echo ==========================================
timeout /t 2 > nul
exit
