# Activate user-space Rust + PortableBuildTools MSVC + xwin Windows SDK environment.
$cargoBin = Join-Path $env:USERPROFILE '.cargo\bin'
if ((Test-Path $cargoBin) -and ($env:PATH -notlike "*$cargoBin*")) {
    $env:PATH = "$cargoBin;$env:PATH"
}

if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $msvcRoot = Join-Path $env:USERPROFILE '.msvc'
    $xwinRoot = Join-Path $env:USERPROFILE '.xwin'
    $vcBase = Join-Path $msvcRoot 'VC\Tools\MSVC'
    if (Test-Path $vcBase) {
        $vcVer = (Get-ChildItem -Directory $vcBase | Sort-Object LastWriteTime -Descending | Select-Object -First 1).Name
        $vcDir = Join-Path $vcBase $vcVer
        $vcBin = Join-Path $vcDir 'bin\Hostx64\x64'
        if ((Test-Path $vcBin) -and ($env:PATH -notlike "*$vcBin*")) {
            $env:PATH = "$vcBin;$env:PATH"
        }
        $incParts = @(Join-Path $vcDir 'include')
        $libParts = @(Join-Path $vcDir 'lib\x64')

        $winSdkDir = Join-Path $msvcRoot 'Windows Kits\10'
        if (Test-Path (Join-Path $winSdkDir 'Include')) {
            $sdkVer = (Get-ChildItem -Directory (Join-Path $winSdkDir 'Include') | Sort-Object LastWriteTime -Descending | Select-Object -First 1).Name
            foreach ($sub in @('ucrt', 'shared', 'um', 'winrt', 'cppwinrt')) {
                $p = Join-Path $winSdkDir "Include\$sdkVer\$sub"
                if (Test-Path $p) { $incParts += $p }
            }
            foreach ($sub in @('ucrt', 'um')) {
                $p = Join-Path $winSdkDir "Lib\$sdkVer\$sub\x64"
                if (Test-Path $p) { $libParts += $p }
            }
            $sdkBin = Join-Path $winSdkDir "bin\$sdkVer\x64"
            if (Test-Path $sdkBin) { $env:PATH = "$sdkBin;$env:PATH" }
        } elseif (Test-Path (Join-Path $xwinRoot 'sdk')) {
            foreach ($sub in @('ucrt', 'shared', 'um', 'winrt', 'cppwinrt')) {
                $p = Join-Path $xwinRoot "sdk\include\$sub"
                if (Test-Path $p) { $incParts += $p }
            }
            foreach ($sub in @('ucrt', 'um')) {
                $p = Join-Path $xwinRoot "sdk\lib\$sub\x64"
                if (Test-Path $p) { $libParts += $p }
            }
        }
        $env:INCLUDE = ($incParts -join ';')
        $env:LIB = ($libParts -join ';')
    }
}

$llvmBin = Get-ChildItem -Path (Join-Path $env:USERPROFILE '.rustup\toolchains') -Filter 'llvm-rc.exe' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if ($llvmBin) {
    $llvmDir = $llvmBin.DirectoryName
    if ($env:PATH -notlike "*$llvmDir*") {
        $env:PATH = "$env:PATH;$llvmDir"
    }
    if (-not (Get-Command rc.exe -ErrorAction SilentlyContinue)) {
        $rcShim = Join-Path $cargoBin 'rc.exe'
        if (-not (Test-Path $rcShim)) {
            Copy-Item -Path $llvmBin.FullName -Destination $rcShim -Force
        }
        $env:RC = $rcShim
    }
}

$linkCmd = Get-Command link.exe -ErrorAction SilentlyContinue
if ($linkCmd) { $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_LINKER = $linkCmd.Source }
$clCmd = Get-Command cl.exe -ErrorAction SilentlyContinue
if ($clCmd) { $env:CC_x86_64_pc_windows_msvc = $clCmd.Source }
$libCmd = Get-Command lib.exe -ErrorAction SilentlyContinue
if ($libCmd) { $env:AR_x86_64_pc_windows_msvc = $libCmd.Source }
