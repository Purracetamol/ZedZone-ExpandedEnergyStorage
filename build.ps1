param(
    [string]$GameRoot = "D:\SteamLibrary\steamapps\common\ZED ZONE",
    [switch]$SkipInstall
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$projPath = Join-Path $repoRoot "src\ExpandedEnergyStorage\ExpandedEnergyStorage.csproj"

if (-not $SkipInstall -and (Get-Process ZEDZONE -ErrorAction SilentlyContinue)) {
    Write-Host "ZED ZONE is running. Close the game before deploying DLL." -ForegroundColor Yellow
    exit 1
}

$gameRootClean = $GameRoot.TrimEnd('\')
Write-Host "==> Building ExpandedEnergyStorage (Release)..." -ForegroundColor Cyan
dotnet build $projPath -c Release -v minimal -nologo "-p:GameRoot=$gameRootClean"
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$dllPath = Join-Path $repoRoot "src\ExpandedEnergyStorage\bin\Release\ExpandedEnergyStorage.dll"
if (-not (Test-Path $dllPath)) { throw "Built DLL not found at $dllPath" }

# Stage clean workshop-ready bundle in dist/ExpandedEnergyStorage
$distDir = Join-Path $repoRoot "dist\ExpandedEnergyStorage"
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
Copy-Item $dllPath (Join-Path $distDir "ExpandedEnergyStorage.dll") -Force
Copy-Item (Join-Path $repoRoot "release\mod.json") (Join-Path $distDir "mod.json") -Force
if (Test-Path (Join-Path $repoRoot "README.md")) {
    Copy-Item (Join-Path $repoRoot "README.md") (Join-Path $distDir "README.md") -Force
}
Write-Host "    staged workshop bundle -> $distDir" -ForegroundColor Green

if (-not $SkipInstall) {
    $modDir = Join-Path $GameRoot "Mods\ExpandedEnergyStorage"
    New-Item -ItemType Directory -Force -Path $modDir | Out-Null
    Copy-Item $dllPath (Join-Path $modDir "ExpandedEnergyStorage.dll") -Force
    Copy-Item (Join-Path $repoRoot "release\mod.json") (Join-Path $modDir "mod.json") -Force
    if (Test-Path (Join-Path $repoRoot "README.md")) {
        Copy-Item (Join-Path $repoRoot "README.md") (Join-Path $modDir "README.md") -Force
    }
    Write-Host "    installed to game -> $modDir" -ForegroundColor Green
}

Write-Host "Done." -ForegroundColor Green
