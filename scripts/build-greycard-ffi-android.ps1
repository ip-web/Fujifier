# Builds native/greycard_ffi for Android with cargo-ndk and writes the .so
# into the layout Fujify.Android already packages.
#
# The Android viewport only has a GPU path through wgpu's Vulkan backend
# (Adreno and Mali drivers expose Vulkan; GLES is the fallback wgpu also
# builds). wgpu's default features include "vulkan" today, but a future
# feature change, or a crate that turns default features off, would ship a
# .so without it and the viewport would silently stay on the CPU. Before
# compiling, this script asks Cargo for the resolved wgpu feature set of each
# Android target (`cargo tree -e features -i wgpu`) and fails loudly when
# "vulkan" is not among them. The fix belongs in greycard_ffi's Cargo.toml
# (e.g. an explicit wgpu feature), never in native/vendor/greycard.
#
# NDK 27.2 is expected; set ANDROID_NDK_HOME when it is not under the default
# SDK location. Usage:
#   pwsh scripts/build-greycard-ffi-android.ps1
#   pwsh scripts/build-greycard-ffi-android.ps1 -Targets arm64-v8a,x86_64

param(
    [string[]]$Targets = @("arm64-v8a"),
    [int]$ApiLevel = 26
)

$ErrorActionPreference = "Stop"
$Targets = @(
    $Targets |
        ForEach-Object { $_ -split ',' } |
        ForEach-Object { $_.Trim() } |
        Where-Object { $_ }
)
$root = Split-Path -Parent $PSScriptRoot
$crate = Join-Path $root "native/greycard_ffi"
$outDir = Join-Path $root "Fujify.Android/libs"

# Android ABI name -> Rust target triple, for the feature query.
$androidTriples = @{
    "arm64-v8a"   = "aarch64-linux-android"
    "armeabi-v7a" = "armv7-linux-androideabi"
    "x86"         = "i686-linux-android"
    "x86_64"      = "x86_64-linux-android"
}

& (Join-Path $PSScriptRoot "check-greycard-pin.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$cargoNdk = Get-Command cargo-ndk -ErrorAction SilentlyContinue
if (-not $cargoNdk) {
    Write-Warning "cargo-ndk not found; install it with 'cargo install cargo-ndk' (or the packaged binary) first."
    exit 1
}

if (-not $env:ANDROID_NDK_HOME) {
    $sdkNdk = Join-Path $env:LOCALAPPDATA "Android/Sdk/ndk"
    if (Test-Path $sdkNdk) {
        $latest = Get-ChildItem $sdkNdk -Directory | Sort-Object Name -Descending | Select-Object -First 1
        if ($latest) { $env:ANDROID_NDK_HOME = $latest.FullName }
    }
}
if (-not $env:ANDROID_NDK_HOME) {
    Write-Warning "ANDROID_NDK_HOME is not set and no NDK was found under the default SDK path."
    exit 1
}
Write-Host "NDK: $env:ANDROID_NDK_HOME"

Push-Location $crate
try {
    # Fail before the long compile when the resolved wgpu has no Vulkan
    # backend for an Android target: the viewport would have no GPU path on
    # the devices this build is for.
    foreach ($t in $Targets) {
        if (-not $androidTriples.ContainsKey($t)) {
            Write-Warning "unknown Android ABI '$t'; known: $($androidTriples.Keys -join ', ')"
            exit 1
        }
        $triple = $androidTriples[$t]
        $featureTree = & cargo tree --locked --target $triple -e features -i wgpu 2>&1
        if ($LASTEXITCODE -ne 0) {
            $featureTree | Write-Host
            Write-Warning "cargo tree failed for $triple; cannot verify the wgpu Vulkan feature."
            exit $LASTEXITCODE
        }
        if (-not ($featureTree -match 'wgpu feature "vulkan"')) {
            $featureTree | Write-Host
            Write-Warning (
                "wgpu is resolved WITHOUT the vulkan feature for $triple ($t)." +
                " The Android viewport needs it; enable it in native/greycard_ffi/Cargo.toml" +
                " (do not edit native/vendor/greycard).")
            exit 1
        }
        Write-Host "wgpu Vulkan feature: present for $t ($triple)" -ForegroundColor Green
    }

    $cargoArgs = @("ndk")
    foreach ($t in $Targets) { $cargoArgs += @("-t", $t) }
    $cargoArgs += @("-P", "$ApiLevel", "-o", $outDir, "build", "--release", "--locked")
    & cargo @cargoArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    Pop-Location
}

foreach ($t in $Targets) {
    $so = Join-Path (Join-Path $outDir $t) "libgreycard_ffi.so"
    if (Test-Path $so) { Write-Host "libgreycard_ffi.so -> Fujify.Android/libs/$t" -ForegroundColor Green }
    else { Write-Warning "expected $so to be produced" }
}
