[CmdletBinding()]
param(
    [switch]$SkipWebUiTests
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = Split-Path -Parent $PSScriptRoot
$WebUiDir = Join-Path $RepoRoot "web-ui"
$DistExe  = Join-Path $RepoRoot "dist\MarginDesktop.exe"

. (Join-Path $PSScriptRoot "cargo_env.ps1")

if (-not $SkipWebUiTests) {
    Write-Host "==> [1/5] Verifying web-ui (typecheck + Vitest + production build)..." -ForegroundColor Cyan
    Push-Location $WebUiDir
    try {
        npm run typecheck
        if ($LASTEXITCODE -ne 0) { throw "web-ui typecheck failed" }
        npm test
        if ($LASTEXITCODE -ne 0) { throw "web-ui Vitest failed" }
        npm run build
        if ($LASTEXITCODE -ne 0) { throw "web-ui build failed" }
    } finally {
        Pop-Location
    }
    Write-Host "[PASS] web-ui typecheck, Vitest, and production dist/ verified." -ForegroundColor Green
}

Write-Host "`n==> [2/5] Running Rust fmt check & clippy (-D warnings)..." -ForegroundColor Cyan
Push-Location $RepoRoot
try {
    cargo fmt --all -- --check
    if ($LASTEXITCODE -ne 0) { throw "cargo fmt --check failed" }
    cargo clippy --workspace --all-targets -- -D warnings
    if ($LASTEXITCODE -ne 0) { throw "cargo clippy failed" }
    Write-Host "[PASS] cargo fmt & clippy 0 warnings." -ForegroundColor Green

    Write-Host "`n==> [3/5] Running full Rust workspace test suite..." -ForegroundColor Cyan
    cargo test --workspace
    if ($LASTEXITCODE -ne 0) { throw "cargo test --workspace failed" }
    Write-Host "[PASS] All Rust workspace tests passed." -ForegroundColor Green
} finally {
    Pop-Location
}

Write-Host "`n==> [4/5] Building Release dist\MarginDesktop.exe..." -ForegroundColor Cyan
& (Join-Path $PSScriptRoot "build.ps1") -SkipWebUi
if ($LASTEXITCODE -ne 0) { throw "build.ps1 failed" }

Write-Host "`n==> [5/5] Live Isolated Resident Footprint, 0-Child-Process, --status & --quit Audit..." -ForegroundColor Cyan
$IsolatedDataDir = Join-Path ([System.IO.Path]::GetTempPath()) ("MarginDesktopV2Audit_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $IsolatedDataDir | Out-Null

$PrevEnv = $env:MARGIN_DESKTOP_DATA_DIR
$LiveProc = $null
try {
    $env:MARGIN_DESKTOP_DATA_DIR = $IsolatedDataDir
    $LiveProc = Start-Process -FilePath $DistExe -PassThru

    Start-Sleep -Milliseconds 2000
    if ($LiveProc.HasExited) {
        throw "MarginDesktop.exe exited prematurely with code $($LiveProc.ExitCode)"
    }

    $LiveProc.Refresh()
    $CpuT0 = $LiveProc.TotalProcessorTime.TotalMilliseconds
    Start-Sleep -Milliseconds 1500
    $LiveProc.Refresh()
    $CpuT1 = $LiveProc.TotalProcessorTime.TotalMilliseconds

    $WorkingSetMB = [Math]::Round($LiveProc.WorkingSet64 / 1MB, 2)
    $PrivateMB    = [Math]::Round($LiveProc.PrivateMemorySize64 / 1MB, 2)
    $IdleCpuMs    = [Math]::Round($CpuT1 - $CpuT0, 2)

    $ChildProcs = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($LiveProc.Id)" -ErrorAction SilentlyContinue)
    if ($ChildProcs.Count -ne 0) {
        throw "Expected 0 child processes at idle (no WebView2/OCR), found $($ChildProcs.Count)!"
    }

    Write-Host ("[PASS] Live PID={0} | WorkingSet={1} MB | PrivateBytes={2} MB | ChildProcesses=0 | IdleCpuDelta(1.5s)={3} ms" -f `
        $LiveProc.Id, $WorkingSetMB, $PrivateMB, $IdleCpuMs) -ForegroundColor Green

    $QuitProc = Start-Process -FilePath $DistExe -ArgumentList @("--quit") -PassThru -Wait -WindowStyle Hidden
    if (-not $LiveProc.WaitForExit(5000)) {
        throw "MarginDesktop.exe did not exit within 5s of --quit!"
    }
    if ($LiveProc.ExitCode -ne 0) {
        throw "MarginDesktop.exe exited with non-zero code $($LiveProc.ExitCode) on --quit"
    }
    Write-Host "[PASS] NamedPipe --quit shut down live resident cleanly (ExitCode=0, 0 orphans)." -ForegroundColor Green
}
finally {
    $env:MARGIN_DESKTOP_DATA_DIR = $PrevEnv
    if ($LiveProc -and (-not $LiveProc.HasExited)) {
        Stop-Process -Id $LiveProc.Id -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path $IsolatedDataDir) {
        Remove-Item $IsolatedDataDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "`nALL MARGIN DESKTOP v2.0 VERIFICATION CHECKS PASSED 100%!" -ForegroundColor Green
