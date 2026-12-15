@echo off
chcp 65001 > nul
title KassenBlick Auto-Release

:: Liest die Version aus KassenBlick.UI.csproj aus und haengt -JJMMDD-HHmm an
for /f "delims=" %%i in ('powershell -NoProfile -Command "$xml = [xml](Get-Content 'KassenBlick.UI\KassenBlick.UI.csproj'); $ver = ($xml.Project.PropertyGroup.Version, $xml.Project.PropertyGroup.VersionPrefix, $xml.Project.PropertyGroup.AssemblyVersion, '1.0.0' | Where-Object { $_ } | Select-Object -First 1).Trim(); $date = Get-Date -Format 'yyMMdd-HHmm'; Write-Output ('v' + $ver + '-' + $date)"') do set version=%%i

:: Ermittelt automatisch deinen GitHub-Benutzernamen und Projektnamen aus Git
for /f "delims=" %%i in ('powershell -NoProfile -Command "$url = git remote get-url origin; if ($url -match 'github\.com[:/](.+?)(?:\.git)?$') { $matches[1] }"') do set repo=%%i

echo ==========================================
echo  Starte Release: %version%
echo  Repository:     %repo%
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
echo  Warte auf GitHub-Build (dauert ca. 1-2 Min)...
echo ==========================================

powershell -NoProfile -Command ^
  "$uri = 'https://github.com%'; " ^
  "$ready = $false; " ^
  "while (-not $ready) { " ^
  "  Start-Sleep -Seconds 5; " ^
  "  try { " ^
  "    $res = Invoke-RestMethod -Uri $uri -Headers @{'User-Agent'='PowerShell'} -ErrorAction Stop; " ^
  "    $asset = $res.assets | Where-Object { $_.name -eq 'KassenBlick.exe' }; " ^
  "    if ($asset -and $asset.state -eq 'uploaded') { " ^
  "      Write-Host ''; " ^
  "      Write-Host '==========================================' -ForegroundColor Green; " ^
  "      Write-Host ' FERTIG! KassenBlick.exe ist online!' -ForegroundColor Green; " ^
  "      Write-Host (' Download: ' + $asset.browser_download_url) -ForegroundColor Cyan; " ^
  "      Write-Host '==========================================' -ForegroundColor Green; " ^
  "      $ready = $true; " ^
  "    } else { Write-Host -NoNewline '.' } " ^
  "  } catch { " ^
  "    if ($_.Exception.Response.StatusCode.value__ -eq 404) { Write-Host -NoNewline '.' } " ^
  "    else { Write-Host (' [Hinweis: ' + $_.Exception.Message + '] ') } " ^
  "  } " ^
  "}"

echo.
pause
