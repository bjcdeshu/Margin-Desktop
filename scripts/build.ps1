[CmdletBinding()]
param(
    [switch]$SkipTestsBuild
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistDir  = Join-Path $RepoRoot "dist"
$FwDir    = Join-Path ($env:WINDIR) "Microsoft.NET\Framework64\v4.0.30319"
$WinMdDir = Join-Path ($env:WINDIR) "System32\WinMetadata"
$CscPath  = Join-Path $FwDir "csc.exe"

if (-not (Test-Path $CscPath)) {
    throw "Required stock Windows .NET Framework 4.8 C# compiler not found at: $CscPath"
}

New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

$References = @(
    (Join-Path $FwDir "System.dll"),
    (Join-Path $FwDir "System.Core.dll"),
    (Join-Path $FwDir "System.Drawing.dll"),
    (Join-Path $FwDir "System.Security.dll"),
    (Join-Path $FwDir "System.Net.Http.dll"),
    (Join-Path $FwDir "System.Web.Extensions.dll"),
    (Join-Path $FwDir "System.Runtime.Serialization.dll"),
    (Join-Path $FwDir "System.Windows.Forms.dll"),
    (Join-Path $FwDir "System.Xml.dll"),
    (Join-Path $FwDir "System.Xaml.dll"),
    (Join-Path $FwDir "WPF\WindowsBase.dll"),
    (Join-Path $FwDir "WPF\PresentationCore.dll"),
    (Join-Path $FwDir "WPF\PresentationFramework.dll"),
    (Join-Path $FwDir "WPF\UIAutomationClient.dll"),
    (Join-Path $FwDir "WPF\UIAutomationTypes.dll"),
    (Join-Path $FwDir "System.Runtime.dll"),
    (Join-Path $FwDir "System.Runtime.InteropServices.WindowsRuntime.dll"),
    (Join-Path $FwDir "System.Runtime.WindowsRuntime.dll"),
    (Join-Path $WinMdDir "Windows.Foundation.winmd"),
    (Join-Path $WinMdDir "Windows.Globalization.winmd"),
    (Join-Path $WinMdDir "Windows.Graphics.winmd"),
    (Join-Path $WinMdDir "Windows.Media.winmd"),
    (Join-Path $WinMdDir "Windows.Storage.winmd")
)

foreach ($ref in $References) {
    if (-not (Test-Path $ref)) {
        throw "Required system reference assembly not found: $ref"
    }
}

$RefArgs = $References | ForEach-Object { "/r:$_" }

$AppSources = Get-ChildItem -Path (Join-Path $RepoRoot "src") -Recurse -Filter "*.cs" |
    Sort-Object FullName |
    Select-Object -ExpandProperty FullName

$ManifestPath = Join-Path $RepoRoot "src\App\app.manifest"
$ConfigPath   = Join-Path $RepoRoot "src\App\app.config"
$MainExe      = Join-Path $DistDir "MarginDesktop.exe"
$TempStageDir = Join-Path $DistDir (".tmp-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $TempStageDir | Out-Null

try {
    $TempMainExe = Join-Path $TempStageDir "MarginDesktop.exe"
    Write-Host "[build] Compiling MarginDesktop.exe ($($AppSources.Count) C# source files)..." -ForegroundColor Cyan

    & $CscPath /nologo /target:winexe /platform:x64 /optimize+ /warnaserror+ /utf8output `
        "/win32manifest:$ManifestPath" `
        "/out:$TempMainExe" `
        @RefArgs `
        @AppSources

    if ($LASTEXITCODE -ne 0) {
        throw "MarginDesktop.exe compilation failed with exit code $LASTEXITCODE"
    }

    Copy-Item -Path $ConfigPath -Destination ($MainExe + ".config") -Force
    Move-Item -Path $TempMainExe -Destination $MainExe -Force

    $ExeInfo = Get-Item $MainExe
    Write-Host ("[build] OK -> {0} ({1:N1} KB)" -f $MainExe, ($ExeInfo.Length / 1KB)) -ForegroundColor Green

    $TestDir = Join-Path $RepoRoot "tests"
    if ((-not $SkipTestsBuild) -and (Test-Path $TestDir)) {
        $TestSources = Get-ChildItem -Path $TestDir -Recurse -Filter "*.cs" |
            Sort-Object FullName |
            Select-Object -ExpandProperty FullName

        if ($TestSources -and @($TestSources).Count -gt 0) {
            $LibSources = $AppSources | Where-Object { $_ -notlike "*\src\App\Program.cs" }
            $AllTestSources = @($LibSources) + @($TestSources)
            $TestsExe = Join-Path $DistDir "MarginDesktopTests.exe"
            $TempTestsExe = Join-Path $TempStageDir "MarginDesktopTests.exe"

            Write-Host "[build] Compiling MarginDesktopTests.exe ($(@($TestSources).Count) test files)..." -ForegroundColor Cyan
            & $CscPath /nologo /target:exe /platform:x64 /optimize+ /warnaserror+ /utf8output `
                "/win32manifest:$ManifestPath" `
                "/out:$TempTestsExe" `
                @RefArgs `
                @AllTestSources

            if ($LASTEXITCODE -ne 0) {
                throw "MarginDesktopTests.exe compilation failed with exit code $LASTEXITCODE"
            }

            Copy-Item -Path $ConfigPath -Destination ($TestsExe + ".config") -Force
            Move-Item -Path $TempTestsExe -Destination $TestsExe -Force
            $TestInfo = Get-Item $TestsExe
            Write-Host ("[build] OK -> {0} ({1:N1} KB)" -f $TestsExe, ($TestInfo.Length / 1KB)) -ForegroundColor Green
        }
    }
}
finally {
    if (Test-Path $TempStageDir) {
        Remove-Item $TempStageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
