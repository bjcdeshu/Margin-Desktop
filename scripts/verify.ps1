[CmdletBinding()]
param(
    [string]$PreviewOutputDir = ""
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot  = Split-Path -Parent $PSScriptRoot
$BuildPs1  = Join-Path $PSScriptRoot "build.ps1"
$MainExe   = Join-Path $RepoRoot "dist\MarginDesktop.exe"
$TestsExe  = Join-Path $RepoRoot "dist\MarginDesktopTests.exe"

Write-Host "==> [1/4] Building MarginDesktop.exe and MarginDesktopTests.exe..." -ForegroundColor Cyan
& $BuildPs1
if ($LASTEXITCODE -ne 0) {
    throw "build.ps1 failed with exit code $LASTEXITCODE"
}
$EmbeddedAsmName = [System.Reflection.AssemblyName]::GetAssemblyName($MainExe).Name
if ($EmbeddedAsmName -ne "MarginDesktop") {
    throw "Expected embedded PE AssemblyName 'MarginDesktop', got '$EmbeddedAsmName'"
}
Write-Host "[PASS] Verified embedded PE AssemblyName = $EmbeddedAsmName" -ForegroundColor Green

Write-Host "`n==> [2/4] Running MarginDesktopTests.exe (13 deterministic unit & integration suites)..." -ForegroundColor Cyan
& $TestsExe
if ($LASTEXITCODE -ne 0) {
    throw "MarginDesktopTests.exe failed with exit code $LASTEXITCODE"
}

Write-Host "`n==> [3/4] Rendering Quiet Paper Light & Dark UI Previews (--demo-screenshots)..." -ForegroundColor Cyan
$CleanTempPreview = $false
if ([string]::IsNullOrWhiteSpace($PreviewOutputDir)) {
    $PreviewOutputDir = Join-Path ([System.IO.Path]::GetTempPath()) ("MarginDesktopPreviews_" + [Guid]::NewGuid().ToString("N"))
    $CleanTempPreview = $true
}
New-Item -ItemType Directory -Force -Path $PreviewOutputDir | Out-Null

try {
    $ProcPreview = Start-Process -FilePath $MainExe -ArgumentList @("--demo-screenshots", $PreviewOutputDir) -PassThru -Wait -WindowStyle Hidden
    if ($ProcPreview.ExitCode -ne 0) {
        throw "--demo-screenshots exited with code $($ProcPreview.ExitCode)"
    }
    $PngFiles = @(Get-ChildItem -Path $PreviewOutputDir -Filter "*.png")
    if ($PngFiles.Count -lt 8) {
        throw "Expected at least 8 rendered UI preview PNGs, found $($PngFiles.Count)"
    }
    foreach ($png in $PngFiles) {
        if ($png.Length -lt 2048) {
            throw "Preview PNG $($png.Name) is unexpectedly small ($($png.Length) bytes)"
        }
    }
    Write-Host ("[PASS] Rendered {0} Quiet Paper Light/Dark preview PNGs cleanly." -f $PngFiles.Count) -ForegroundColor Green
}
finally {
    if ($CleanTempPreview -and (Test-Path $PreviewOutputDir)) {
        Remove-Item $PreviewOutputDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "`n==> [4/4] Live Isolated Tray Process Footprint, 0-Child-Process & Clean --quit Audit..." -ForegroundColor Cyan
$IsolatedDataDir = Join-Path ([System.IO.Path]::GetTempPath()) ("MarginDesktopLiveAudit_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $IsolatedDataDir | Out-Null

$PrevEnv = $env:MARGIN_DESKTOP_DATA_DIR
$LiveProc = $null
try {
    $env:MARGIN_DESKTOP_DATA_DIR = $IsolatedDataDir
    $LiveProc = Start-Process -FilePath $MainExe -PassThru

    # Allow 2.0s for hooks, hotkeys, WinEventHook, and system tray initialization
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
        throw "Expected 0 child processes, found $($ChildProcs.Count)!"
    }

    Write-Host ("[PASS] Live PID={0} | WorkingSet={1} MB | PrivateBytes={2} MB | ChildProcesses=0 | IdleCpuDelta(1.5s)={3} ms" -f `
        $LiveProc.Id, $WorkingSetMB, $PrivateMB, $IdleCpuMs) -ForegroundColor Green

    # Send --quit via NamedPipe CLI and verify clean exit with 0 orphans
    $QuitProc = Start-Process -FilePath $MainExe -ArgumentList @("--quit") -PassThru -Wait -WindowStyle Hidden
    if (-not $LiveProc.WaitForExit(4000)) {
        throw "MarginDesktop.exe did not exit within 4s of --quit!"
    }
    if ($LiveProc.ExitCode -ne 0) {
        throw "MarginDesktop.exe exited with non-zero code $($LiveProc.ExitCode) on --quit"
    }
    Write-Host "[PASS] NamedPipe --quit shut down live tray instance cleanly (ExitCode=0, 0 orphans)." -ForegroundColor Green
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

Write-Host "`nALL VERIFICATION CHECKS PASSED 100%!" -ForegroundColor Green
