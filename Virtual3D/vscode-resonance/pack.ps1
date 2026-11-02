# Builds ResonanceLsp (self-contained) for common RIDs and packages the VSIX.
# Usage: powershell -NoProfile -File C:\GameProjects\Virtual3D\vscode-resonance\pack.ps1
param(
    [string[]]$Rids = @("win-x64", "linux-x64", "osx-x64", "osx-arm64"),
    [switch]$WinOnly
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $root
$lspProj = Join-Path $repo "ResonanceLsp\ResonanceLsp.csproj"
$serverRoot = Join-Path $root "server"

if ($WinOnly) { $Rids = @("win-x64") }

Write-Host "=== ResonanceLang VSIX pack ===" -ForegroundColor Cyan
Write-Host "Extension: $root"
Write-Host "LSP:       $lspProj"

if (-not (Test-Path $lspProj)) {
    throw "ResonanceLsp project not found: $lspProj"
}

# Clean previous server binaries
if (Test-Path $serverRoot) {
    Remove-Item -Recurse -Force $serverRoot
}
New-Item -ItemType Directory -Path $serverRoot | Out-Null

foreach ($rid in $Rids) {
    $out = Join-Path $serverRoot $rid
    Write-Host "Publishing ResonanceLsp ($rid)..." -ForegroundColor Yellow
    dotnet publish $lspProj `
        -c Release `
        -r $rid `
        --self-contained true `
        -p:PublishSingleFile=false `
        -p:PublishTrimmed=false `
        -p:PublishAot=false `
        -o $out
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid" }

    $exe = if ($rid.StartsWith("win-")) { "ResonanceLsp.exe" } else { "ResonanceLsp" }
    if (-not (Test-Path (Join-Path $out $exe))) {
        throw "Missing $exe in $out"
    }
}

Push-Location $root
try {
    if (-not (Test-Path "node_modules")) {
        Write-Host "npm install..." -ForegroundColor Yellow
        npm install
        if ($LASTEXITCODE -ne 0) { throw "npm install failed" }
    }

    Write-Host "Compiling TypeScript..." -ForegroundColor Yellow
    npm run compile
    if ($LASTEXITCODE -ne 0) { throw "tsc failed" }

    Write-Host "Packaging VSIX..." -ForegroundColor Yellow
    npx --yes @vscode/vsce package --no-dependencies --allow-missing-repository
    if ($LASTEXITCODE -ne 0) { throw "vsce package failed" }

    $vsix = Get-ChildItem -Path $root -Filter "resonance-lang-*.vsix" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $vsix) { throw "VSIX not produced" }
    Write-Host ""
    Write-Host "OK: $($vsix.FullName)" -ForegroundColor Green
    Write-Host "Install: VS Code / Cursor → Extensions → Install from VSIX…"
}
finally {
    Pop-Location
}
