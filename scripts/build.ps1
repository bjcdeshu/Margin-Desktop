[CmdletBinding()]
param(
    [switch]$SkipWebUi,
    [switch]$DebugBuild
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistDir  = Join-Path $RepoRoot "dist"
$WebUiDir = Join-Path $RepoRoot "web-ui"

. (Join-Path $PSScriptRoot "cargo_env.ps1")

if (-not $SkipWebUi) {
    Write-Host "[build] Building embedded web-ui (typecheck + build)..." -ForegroundColor Cyan
    Push-Location $WebUiDir
    try {
        if (-not (Test-Path (Join-Path $WebUiDir "node_modules"))) {
            npm ci
            if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }
        }
        npm run typecheck
        if ($LASTEXITCODE -ne 0) { throw "web-ui typecheck failed" }
        npm run build
        if ($LASTEXITCODE -ne 0) { throw "web-ui build failed" }
    } finally {
        Pop-Location
    }
}

$TargetSub = if ($DebugBuild) { "debug" } else { "release" }

Write-Host "[build] Compiling Rust MarginDesktop.exe ($TargetSub)..." -ForegroundColor Cyan
$PrevRustFlags = $env:RUSTFLAGS
$RemapFlags = "--remap-path-prefix=$($env:USERPROFILE)=/user --remap-path-prefix=$RepoRoot=/workspace"
$env:RUSTFLAGS = if ([string]::IsNullOrWhiteSpace($PrevRustFlags)) { $RemapFlags } else { "$PrevRustFlags $RemapFlags" }
Push-Location $RepoRoot
try {
    if ($DebugBuild) {
        cargo build -p margin-app
    } else {
        cargo build --release -p margin-app
    }
    if ($LASTEXITCODE -ne 0) { throw "cargo build failed with exit code $LASTEXITCODE" }
} finally {
    $env:RUSTFLAGS = $PrevRustFlags
    Pop-Location
}

$BuiltExe = Join-Path $RepoRoot "target\$TargetSub\MarginDesktop.exe"
if (-not (Test-Path $BuiltExe)) {
    throw "Expected compiled binary not found at: $BuiltExe"
}

New-Item -ItemType Directory -Force -Path $DistDir | Out-Null
$OutExe = Join-Path $DistDir "MarginDesktop.exe"
Copy-Item -Path $BuiltExe -Destination $OutExe -Force

$Info = Get-Item $OutExe
Write-Host ("[build] OK -> {0} ({1:N2} MB)" -f $OutExe, ($Info.Length / 1MB)) -ForegroundColor Green
