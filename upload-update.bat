@echo off
chcp 65001 > nul
title KassenBlick Auto-Release

:: ==========================================
:: EINSTELLUNG (Hier einfach per :: umschalten):
:: DEV     = Schreibt 3-stellige Version + Datum/Uhrzeit in .csproj (z.B. 1.0.2-dev.261215-2320)
:: RELEASE = Schreibt nur die saubere 3-stellige Version in .csproj (z.B. 1.0.2)
:: ==========================================
set MODE=DEV
:: set MODE=RELEASE


:: Liest die 3-stellige Basis-Version (z.B. 1.0.2) aus .csproj und schreibt DEV- oder RELEASE-Version zurueck
for /f "delims=" %%i in ('powershell -NoProfile -Command "$file = 'KassenBlick.UI\KassenBlick.UI.csproj'; [xml]$xml = Get-Content $file; $pg = $xml.Project.PropertyGroup | Select-Object -First 1; $raw = if ($pg.Version) { $pg.Version.Trim() } else { '1.0.2' }; if ($raw -match '^(\d+\.\d+\.\d+)') { $base = $matches[1] } else { $base = '1.0.2' }; if ('%MODE%' -eq 'DEV') { $date = Get-Date -Format 'yyMMdd-HHmm'; $newVer = $base + '-dev.' + $date } else { $newVer = $base }; if ($pg.Version) { $pg.Version = $newVer } else { $el = $xml.CreateElement('Version'); $el.InnerText = $newVer; $pg.AppendChild($el) | Out-Null }; $xml.Save((Resolve-Path $file).Path); Write-Output $newVer"') do set fullver=%%i

set tag=v%fullver%

echo ==========================================
echo  Modus:                   %MODE%
echo  In .csproj geschrieben:  %fullver%
echo  GitHub-Tag:              %tag%
echo ==========================================
echo.

echo [1/4] Speichere alle aktuellen Aenderungen (inkl. aktualisierter .csproj)...
git add .
git commit -m "Build %tag%"

echo [2/4] Lade Code auf GitHub hoch...
git push

echo [3/4] Erstelle Release-Markierung %tag%...
git tag %tag%

echo [4/4] Starte GitHub-Build...
git push origin %tag%

echo.
echo ==========================================
echo  FERTIG! %tag% ist in der .csproj gespeichert
echo  und wird jetzt auf GitHub gebaut.
echo ==========================================
pause
