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

set "notes="
set /p "notes=Aenderungsnotizen fuer %tag% (leer = Standard): "
if "%notes%"=="" set "notes=Release %tag%"


echo [1/5] Speichere alle aktuellen Aenderungen...
git add .
git commit -m "Release %tag%"

echo [2/5] Lade Code auf GitHub hoch...
git push
if errorlevel 1 (
    echo FEHLER beim Hochladen!
    pause
    exit /b 1
)

echo [3/5] Erstelle Release-Markierung %tag%...
git tag -a %tag% -m "%notes%"
if errorlevel 1 (
    echo FEHLER: Tag %tag% existiert bereits!
    pause
    exit /b 1
)

echo [4/5] Starte GitHub-Build...
git push origin %tag%
if errorlevel 1 (
    echo FEHLER beim Starten des GitHub-Builds!
    pause
    exit /b 1
)

echo [5/5] Raeume alte Releases, Tags und Workflow-Laeufe auf (behalte letzte 5)...
powershell -NoProfile -Command ^
  "$oldLocalTags = git tag --sort=-creatordate | Select-Object -Skip 5;" ^
  "foreach ($t in $oldLocalTags) { if ($t) { git tag -d $t | Out-Null; git push origin --delete $t 2>$null | Out-Null } }" ^
  "if (Get-Command gh -ErrorAction SilentlyContinue) {" ^
  "  $releases = gh release list --limit 100 --json tagName | ConvertFrom-Json | Select-Object -Skip 5;" ^
  "  foreach ($r in $releases) { Write-Host ('  -> Loesche altes Release: ' + $r.tagName); gh release delete $r.tagName --yes --cleanup-tag 2>$null | Out-Null }" ^
  "  $runs = gh run list --limit 100 --json databaseId | ConvertFrom-Json | Select-Object -Skip 5;" ^
  "  foreach ($run in $runs) { Write-Host ('  -> Loesche alten Workflow-Run: ' + $run.databaseId); gh run delete $run.databaseId 2>$null | Out-Null }" ^
  "} else {" ^
  "  Write-Host '  (Hinweis: GitHub CLI [gh] nicht installiert - alte Remote-Tags wurden bereinigt. Fuer Releases/Workflows: winget install GitHub.cli)'" ^
  "}"

echo.
echo ==========================================
echo  FERTIG! %tag% wird jetzt auf GitHub gebaut.
echo ==========================================
timeout /t 2 > nul
exit
