# Builds native/greycard_ffi for Android with cargo-ndk and writes the .so
# into the layout Fujify.Android already packages.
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