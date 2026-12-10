# Builds native/vendor/fotufilm with the host C++ toolchain (CMake's default
# generator, i.e. MSVC when Visual Studio is installed) and writes
# fotufilm_ffi.dll into the layout Fujify.Tests already copies to its output.
#
# The Android .so cannot load on Windows, so this DLL is what the headless
# Fotufilm round-trip test uses. Usage:
#   pwsh scripts/build-fotufilm-ffi-windows.ps1

param(
    [string]$Configuration = "Release",
    [string]$Architecture = "x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$vendor = Join-Path $root "native/vendor/fotufilm"
$outDir = Join-Path $root "Fujify/libs/win-$Architecture"

if (-not (Test-Path (Join-Path $vendor "CMakeLists.txt"))) {
    Write-Warning "expected $vendor/CMakeLists.txt to exist"
    exit 1
}

# ---- CMake (VS-bundled, Android SDK, PATH or Python scripts) ----
$cmake = (Get-Command cmake -ErrorAction SilentlyContinue).Source
if (-not $cmake) {
    $cmakeGlobs = @(
        (Join-Path $env:ProgramFiles "CMake/bin/cmake.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/18/BuildTools/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/2022/BuildTools/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/2022/Community/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe"),
        (Join-Path $env:LOCALAPPDATA "Android/Sdk/cmake/*/bin/cmake.exe"),
        (Join-Path $env:APPDATA "Python/Python*/Scripts/cmake.exe")
    )
    foreach ($g in $cmakeGlobs) {
        $hit = Get-Item $g -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { $cmake = $hit.FullName; break }
    }
}
if (-not $cmake) {
    Write-Warning "cmake not found; install it or add it to PATH."
    exit 1
}
Write-Host "CMake: $cmake"

$buildDir = Join-Path $vendor "build/windows-$Architecture"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Write-Host "`nConfiguring Fotufilm FFI for win-$Architecture..." -ForegroundColor Yellow
& $cmake -S $vendor -B $buildDir -A $Architecture -DCMAKE_BUILD_TYPE=$Configuration
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "`nBuilding Fotufilm FFI..." -ForegroundColor Yellow
& $cmake --build $buildDir --config $Configuration
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$candidates = @(
    (Join-Path $buildDir "$Configuration/fotufilm_ffi.dll"),
    (Join-Path $buildDir "fotufilm_ffi.dll")
)
$built = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $built) {
    Write-Warning "expected fotufilm_ffi.dll under $buildDir"
    exit 1
}

Copy-Item $built (Join-Path $outDir "fotufilm_ffi.dll") -Force
$size = (Get-Item (Join-Path $outDir "fotufilm_ffi.dll")).Length
Write-Host "fotufilm_ffi.dll -> Fujify/libs/win-$Architecture ($size bytes)" -ForegroundColor Green

# ---- Symbol check (optional: dumpbin ships with MSVC) ----
$dumpbin = Get-Command dumpbin -ErrorAction SilentlyContinue
if (-not $dumpbin) {
    $dumpbinGlob = Get-Item (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/18/BuildTools/VC/Tools/MSVC/*/bin/Hostx64/x64/dumpbin.exe") -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($dumpbinGlob) { $dumpbin = $dumpbinGlob.FullName }
}
if ($dumpbin) {
    $exports = & $dumpbin /exports (Join-Path $outDir "fotufilm_ffi.dll") 2>$null
    $missing = @()
    foreach ($want in @("ff_abi_version", "ff_stock_count", "ff_install", "ff_stocks", "ff_catalogue", "ff_build_frame")) {
        if ($exports -match "\b$want\b") {
            Write-Host "symbol: $want" -ForegroundColor Green
        } else {
            $missing += $want
        }
    }
    if ($missing.Count -gt 0) {
        Write-Warning "missing exported symbol(s): $($missing -join ', ')"
        exit 1
    }
} else {
    Write-Warning "dumpbin not found; skipped symbol check (the round-trip test loads the DLL)"
}