$csprojText = Get-Content ".\KassenBlick.UI\KassenBlick.UI.csproj" -Raw
if ($csprojText -match "<Version>([^<]+)</Version>") {
    $version = $matches[1].Trim()
} else {
    Write-Error "Konnte <Version> in KassenBlick.UI.csproj nicht finden!"
    exit 1
}

$tag = "v$version"
Write-Host "Starte Release $tag ..." -ForegroundColor Cyan

# Prüfen, ob CHANGELOG.md bereits einen Abschnitt für diese Version enthält
$changelogPath = ".\CHANGELOG.md"
$changelogText = if (Test-Path $changelogPath) { Get-Content $changelogPath -Raw -Encoding UTF8 } else { "# KassenBlick – Entwicklungs- & Release-Log`r`n" }

if ($changelogText -notmatch "(?m)^##\s+\[?v?$([regex]::Escape($version))\]?") {
    Write-Host ""
    Write-Host "Für Version $version wurde noch kein Eintrag in CHANGELOG.md gefunden." -ForegroundColor Yellow
    Write-Host "Bitte kurze Änderungsnotizen eingeben (mehrere Punkte mit ';' trennen, Enter = überspringen):" -ForegroundColor Yellow
    $inputNotes = Read-Host "Änderungen"

    if (-not [string]::IsNullOrWhiteSpace($inputNotes)) {
        $today = Get-Date -Format "yyyy-MM-dd"
        $bullets = ($inputNotes -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' } | ForEach-Object { "- $_" }) -join "`r`n"
        $newSection = "## [$version] - $today`r`n### Änderungen`r`n$bullets`r`n"

        if ($changelogText -match "(?m)^#\s+[^\r\n]+\r?\n") {
            $headerEnd = $matches[0].Length
            $updated = $changelogText.Substring(0, $headerEnd) + "`r`n" + $newSection + "`r`n" + $changelogText.Substring($headerEnd).TrimStart("`r", "`n")
        } else {
            $updated = "# KassenBlick – Entwicklungs- & Release-Log`r`n`r`n$newSection`r`n$changelogText"
        }
        Set-Content -Path $changelogPath -Value $updated -Encoding UTF8
        Write-Host "CHANGELOG.md wurde um Version $version ergänzt." -ForegroundColor Green
    }
}

# Sicherstellen, dass der lokale Branch 'main' heißt
git branch -M main

# Alten leeren 'v'-Tag lokal und auf GitHub entfernen (falls noch vorhanden)
git tag -d v 2>$null
git push origin :refs/tags/v 2>$null

git add .
git commit -m "Release $tag"
git tag -f $tag
git push -u origin main
git push origin $tag --force

Write-Host "Fertig! GitHub baut jetzt automatisch KassenBlick $tag." -ForegroundColor Green
