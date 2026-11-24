[CmdletBinding()]
param(
    [switch]$Install,
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot   = Split-Path -Parent $PSScriptRoot
$BuildPs1   = Join-Path $PSScriptRoot "build.ps1"
$DistDir    = Join-Path $RepoRoot "dist"
$PluginSrc  = Join-Path $RepoRoot "plugin"
$MainExe    = Join-Path $DistDir "MarginDesktop.exe"
$MainCfg    = Join-Path $DistDir "MarginDesktop.exe.config"

if (-not $SkipBuild) {
    & $BuildPs1
    if ($LASTEXITCODE -ne 0) {
        throw "build.ps1 failed with exit code $LASTEXITCODE"
    }
}

if (-not (Test-Path $MainExe)) {
    throw "Compiled binary not found: $MainExe"
}

$ManifestPath = Join-Path $PluginSrc "plugin.json"
$ManifestObj  = Get-Content -Path $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$PluginId     = [string]$ManifestObj.id
$PluginVer    = [string]$ManifestObj.version

if ([string]::IsNullOrWhiteSpace($PluginId) -or [string]::IsNullOrWhiteSpace($PluginVer)) {
    throw "Invalid id or version in $ManifestPath"
}

Write-Host "[package] Exporting crisp 128x128 PNG icons into plugin/..." -ForegroundColor Cyan
$IconProc = Start-Process -FilePath $MainExe -ArgumentList @("--export-plugin-icons", $PluginSrc) -PassThru -Wait -WindowStyle Hidden
if ($IconProc.ExitCode -ne 0) {
    throw "--export-plugin-icons failed with exit code $($IconProc.ExitCode)"
}

$StageDir = Join-Path $DistDir $PluginId
if (Test-Path $StageDir) {
    Remove-Item $StageDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

Copy-Item -Path (Join-Path $PluginSrc "plugin.json")   -Destination (Join-Path $StageDir "plugin.json")   -Force
Copy-Item -Path (Join-Path $PluginSrc "README.md")     -Destination (Join-Path $StageDir "README.md")     -Force
Copy-Item -Path (Join-Path $PluginSrc "icon.png")      -Destination (Join-Path $StageDir "icon.png")      -Force
Copy-Item -Path (Join-Path $PluginSrc "icon.dark.png") -Destination (Join-Path $StageDir "icon.dark.png") -Force
Copy-Item -Path $MainExe                               -Destination (Join-Path $StageDir "MarginDesktop.exe")        -Force
Copy-Item -Path $MainCfg                               -Destination (Join-Path $StageDir "MarginDesktop.exe.config") -Force

Add-Type -AssemblyName System.IO.Compression.FileSystem
$ArchivePath = Join-Path $DistDir ("{0}-{1}.wsplugin" -f $PluginId, $PluginVer)
if (Test-Path $ArchivePath) {
    Remove-Item $ArchivePath -Force
}
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $StageDir,
    $ArchivePath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

$PkgInfo = Get-Item $ArchivePath
Write-Host ("[package] OK -> {0} ({1:N1} KB)" -f $ArchivePath, ($PkgInfo.Length / 1KB)) -ForegroundColor Green
Write-Host ("[package] Staged folder -> {0}" -f $StageDir) -ForegroundColor Green

if ($Install) {
    $WinShunPluginsRoot = Join-Path $env:LOCALAPPDATA "WinShun\plugins"
    $TargetDir = Join-Path $WinShunPluginsRoot $PluginId
    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null

    # Clean up any temporary scheduled task if one ever existed
    $LeftoverTasks = @(Get-ScheduledTask -TaskName "MarginDesktop*" -ErrorAction SilentlyContinue)
    foreach ($t in $LeftoverTasks) {
        Unregister-ScheduledTask -TaskName $t.TaskName -Confirm:$false -ErrorAction SilentlyContinue
    }

    # Stop any running MarginDesktop instance cleanly and wait for exit, then write MarginDesktop.exe FIRST
    # (before WinShun's 300ms directory ChangeWatcher respawns the eager resident plugin!)
    $RunningProcs = @(Get-Process -Name "MarginDesktop" -ErrorAction SilentlyContinue)
    if ($RunningProcs.Count -gt 0) {
        Write-Host "[install] Stopping running MarginDesktop instance(s) for hot-update..." -ForegroundColor Yellow
        try {
            Start-Process -FilePath $MainExe -ArgumentList @("--quit") -Wait -WindowStyle Hidden | Out-Null
        }
        catch {
        }
        $WaitSw = [System.Diagnostics.Stopwatch]::StartNew()
        while ($WaitSw.ElapsedMilliseconds -lt 2500) {
            if (@(Get-Process -Name "MarginDesktop" -ErrorAction SilentlyContinue).Count -eq 0) {
                break
            }
            Start-Sleep -Milliseconds 60
        }
        Get-Process -Name "MarginDesktop" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 80
    }

    # Copy executable FIRST while unlocked, and plugin.json LAST to trigger WinShun's 300ms ChangeWatcher reload cleanly!
    $OrderedFiles = @("MarginDesktop.exe", "MarginDesktop.exe.config", "icon.png", "icon.dark.png", "README.md", "plugin.json")
    foreach ($fileName in $OrderedFiles) {
        $srcFile = Join-Path $StageDir $fileName
        if (Test-Path $srcFile) {
            Copy-Item -Path $srcFile -Destination (Join-Path $TargetDir $fileName) -Force
        }
    }

    Write-Host ("[install] Installed {0} v{1} -> {2}" -f $PluginId, $PluginVer, $TargetDir) -ForegroundColor Green
}
