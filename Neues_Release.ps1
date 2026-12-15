# Liest die <Version> automatisch aus KassenBlick.UI.csproj
[xml]$csproj = Get-Content ".\KassenBlick.UI\KassenBlick.UI.csproj"
$version = ($csproj.Project.PropertyGroup.Version | Where-Object { $_ })[0].Trim()
$tag = "v$version"

Write-Host "Starte Release $tag ..." -ForegroundColor Cyan

git add .
git commit -m "Release $tag"
git tag -f $tag
git push origin main
git push origin $tag --force

Write-Host "Fertig! GitHub baut jetzt automatisch KassenBlick $tag." -ForegroundColor Green
