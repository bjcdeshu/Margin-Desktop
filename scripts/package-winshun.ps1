[CmdletBinding()]
param(
    [switch]$Install,
    [switch]$SkipBuild,
    [switch]$CreateStartMenuShortcut
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot   = Split-Path -Parent $PSScriptRoot
$DistDir    = Join-Path $RepoRoot "dist"
$PluginSrc  = Join-Path $RepoRoot "plugin"
$Manifest   = Get-Content (Join-Path $PluginSrc "plugin.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$PluginId   = $Manifest.id
$Version    = $Manifest.version

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot "build.ps1")
}

$MainExe = Join-Path $DistDir "MarginDesktop.exe"
if (-not (Test-Path $MainExe)) {
    throw "Missing dist\MarginDesktop.exe. Run scripts\build.ps1 first."
}

$StageDir = Join-Path $DistDir $PluginId
if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

foreach ($file in @("plugin.json", "icon.png", "icon.dark.png", "README.md")) {
    $src = Join-Path $PluginSrc $file
    if (Test-Path $src) {
        Copy-Item -Path $src -Destination (Join-Path $StageDir $file) -Force
    }
}
Copy-Item -Path $MainExe -Destination (Join-Path $StageDir "MarginDesktop.exe") -Force

$WsPluginPath = Join-Path $DistDir ("{0}-{1}.wsplugin" -f $PluginId, $Version)
$TempZipPath  = Join-Path $DistDir ("{0}-{1}.zip" -f $PluginId, $Version)
if (Test-Path $WsPluginPath) { Remove-Item $WsPluginPath -Force }
if (Test-Path $TempZipPath) { Remove-Item $TempZipPath -Force }
Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $TempZipPath -Force
Move-Item -Path $TempZipPath -Destination $WsPluginPath -Force
Write-Host ("[package] Created {0}" -f $WsPluginPath) -ForegroundColor Green

if ($Install) {
    $TargetDir = Join-Path $env:LOCALAPPDATA ("WinShun\plugins\" + $PluginId)
    Write-Host ("[install] Stopping any running MarginDesktop instances before deploying to {0}..." -f $TargetDir) -ForegroundColor Cyan

    # Request graceful shutdown first
    Get-Process -Name "MarginDesktop" -ErrorAction SilentlyContinue | ForEach-Object {
        try {
            Start-Process -FilePath $MainExe -ArgumentList @("--quit") -Wait -WindowStyle Hidden -ErrorAction SilentlyContinue | Out-Null
        } catch { }
    }
    Start-Sleep -Milliseconds 600
    Get-Process -Name "MarginDesktop" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 400

    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null

    # Clean up any leftover .old executable from an earlier hot-swap
    $OldExe = Join-Path $TargetDir "MarginDesktop.exe.old"
    if (Test-Path $OldExe) { Remove-Item $OldExe -Force -ErrorAction SilentlyContinue }

    Get-ChildItem -Path $StageDir | ForEach-Object {
        $item = $_
        $dest = Join-Path $TargetDir $item.Name
        if ($item.Name -eq "MarginDesktop.exe" -and (Test-Path $dest)) {
            # Windows allows renaming a running executable even if WinShun already respawned it
            try {
                Copy-Item -Path $item.FullName -Destination $dest -Force -ErrorAction Stop
            } catch {
                Move-Item -Path $dest -Destination $OldExe -Force
                Copy-Item -Path $item.FullName -Destination $dest -Force
                Get-Process -Name "MarginDesktop" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                Start-Sleep -Milliseconds 300
                if (Test-Path $OldExe) { Remove-Item $OldExe -Force -ErrorAction SilentlyContinue }
            }
        } else {
            Copy-Item -Path $item.FullName -Destination $dest -Force
        }
    }
    # Clean legacy .NET config file if left over from v1.2.0
    $LegacyCfg = Join-Path $TargetDir "MarginDesktop.exe.config"
    if (Test-Path $LegacyCfg) { Remove-Item $LegacyCfg -Force -ErrorAction SilentlyContinue }

    Write-Host ("[install] Deployed MarginDesktop v{0} to {1}" -f $Version, $TargetDir) -ForegroundColor Green
}

if ($CreateStartMenuShortcut) {
    $ShortcutExe = if ($Install) {
        Join-Path $env:LOCALAPPDATA ("WinShun\plugins\" + $PluginId + "\MarginDesktop.exe")
    } else {
        $MainExe
    }
    $StartDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
    $LnkPath  = Join-Path $StartDir "Margin Desktop.lnk"
    $Wsh      = New-Object -ComObject WScript.Shell
    $Lnk      = $Wsh.CreateShortcut($LnkPath)
    $Lnk.TargetPath = $ShortcutExe
    $Lnk.Arguments  = "--settings"
    $Lnk.WorkingDirectory = Split-Path -Parent $ShortcutExe
    $Lnk.Description = "Margin Desktop Studio & Translation Companion"
    $Lnk.Save()
    Write-Host ("[shortcut] Created Start Menu shortcut -> {0}" -f $LnkPath) -ForegroundColor Green
}
