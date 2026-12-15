$csprojText = Get-Content ".\KassenBlick.UI\KassenBlick.UI.csproj" -Raw
if ($csprojText -match "<Version>([^<]+)</Version>") {
    $version = $matches[1].Trim()
} else {
    Write-Error "Konnte <Version> in KassenBlick.UI.csproj nicht finden!"
    exit 1
}

$tag = "v$version"
Write-Host "Starte Release $tag ..." -ForegroundColor Cyan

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
