param(
    [string]$Version,
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$rootDir = Resolve-Path "$PSScriptRoot\.."
$projectDir = Join-Path $rootDir "src\YMusic.WinUI"
$csprojPath = Join-Path $projectDir "YMusic.WinUI.csproj"
$distDir = Join-Path $rootDir "dist"
$binDir = Join-Path $projectDir "bin\Release\net8.0-windows10.0.26100.0\win-x64"
$publishDir = Join-Path $binDir "publish"
$iconPath = Join-Path $projectDir "Assets\AppIcon.ico"

if (-not $Version) {
    [xml]$xml = Get-Content $csprojPath
    $Version = $xml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $Version) { $Version = "1.0.0" }
}

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  WinYandex Velopack Packager v$Version" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan

if (-not (Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir | Out-Null
}

if (-not $SkipBuild) {
    Write-Host "[1/4] Building and publishing Release (win-x64)..." -ForegroundColor Yellow
    dotnet publish (Join-Path $projectDir "YMusic.WinUI.csproj") -c Release /p:PublishProfile=win-x64 "/p:Version=$Version"
    if ($LASTEXITCODE -ne 0) {
        Write-Error "dotnet publish failed!"
        exit 1
    }
} else {
    Write-Host "[1/4] Skipping build as requested..." -ForegroundColor DarkGray
}

# Ensure resources.pri is present for unpackaged WinUI 3 execution
if (Test-Path "$binDir\WinYandex.pri") {
    Copy-Item "$binDir\WinYandex.pri" "$publishDir\resources.pri" -Force
    Copy-Item "$binDir\WinYandex.pri" "$publishDir\WinYandex.pri" -Force
}

Write-Host "[2/4] Extracting release notes from CHANGELOG.md..." -ForegroundColor Yellow
$notesFile = Join-Path $distDir "release_notes.md"
$notes = "WinYandex v$Version release"
$changelogFile = Join-Path $rootDir "CHANGELOG.md"
if (Test-Path $changelogFile) {
    $changelog = Get-Content -Raw -Encoding UTF8 $changelogFile
    $escaped = [regex]::Escape($Version)
    $pattern = "(?ms)^##\s*\[?" + $escaped + "\]?[^\r\n]*\r?\n(.*?)(?=\r?\n---\s*(\r?\n|\Z)|\r?\n##\s*\[|\Z)"
    if ($changelog -match $pattern) {
        $notes = $matches[1].Trim()
    }
}
[System.IO.File]::WriteAllText($notesFile, $notes, [System.Text.Encoding]::UTF8)
Write-Host "  -> Release notes extracted to: $notesFile" -ForegroundColor Green

Write-Host "[3/4] Checking for Velopack CLI (vpk)..." -ForegroundColor Yellow
$vpkCmd = Get-Command vpk -ErrorAction SilentlyContinue
if ($vpkCmd) {
    Write-Host "  Found vpk at: $($vpkCmd.Source)" -ForegroundColor Green
    & $vpkCmd.Source pack `
        --packId WinYandex `
        --packVersion $Version `
        --runtime win-x64 `
        --packDir $publishDir `
        --mainExe WinYandex.exe `
        --packTitle "WinYandex" `
        --packAuthors "WinYandex" `
        --icon $iconPath `
        --releaseNotes $notesFile `
        --outputDir $distDir
    if ($LASTEXITCODE -ne 0) {
        Write-Error "vpk pack failed with exit code $LASTEXITCODE"
        exit $LASTEXITCODE
    }
    Write-Host "  -> Velopack packages created in: $distDir" -ForegroundColor Green
} else {
    Write-Host "  Velopack CLI (vpk) not found. Falling back to Portable ZIP only." -ForegroundColor DarkYellow
    Write-Host "  Install with: dotnet tool install -g vpk --version 1.2.161" -ForegroundColor Cyan
    $zipOutput = Join-Path $distDir "WinYandex-v$Version-win-x64-portable.zip"
    if (Test-Path $zipOutput) { Remove-Item $zipOutput -Force }
    Compress-Archive -Path "$publishDir\*" -DestinationPath $zipOutput -CompressionLevel Optimal
    Write-Host "  -> Portable ZIP created: $zipOutput" -ForegroundColor Green
}

Write-Host "[4/4] Generating SHA256SUMS.txt..." -ForegroundColor Yellow
$hashTargets = Get-ChildItem -Path $distDir -File | Where-Object { $_.Extension -in ".exe", ".zip" }
if ($hashTargets) {
    $hashTargets | Get-FileHash -Algorithm SHA256 | ForEach-Object {
        "$($_.Hash.ToLower())  $($_.Path | Split-Path -Leaf)"
    } | Set-Content -Path (Join-Path $distDir "SHA256SUMS.txt") -Encoding UTF8
    Write-Host "  -> SHA256SUMS.txt generated." -ForegroundColor Green
}

Write-Host "`nAll release artifacts available in: $distDir" -ForegroundColor Cyan
Get-ChildItem $distDir | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
