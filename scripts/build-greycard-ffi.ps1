# Builds native/greycard_ffi and copies the shared library into the layout
# Fujify's native resolver searches. When cargo is absent the script warns and
# succeeds, so a checkout without Rust still builds; GreyCard is the only
# editor engine, so without greycard_ffi the editor is unavailable.
#
# Usage:
#   pwsh scripts/build-greycard-ffi.ps1
#   pwsh scripts/build-greycard-ffi.ps1 -RuntimeIdentifier win-arm64

param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$RuntimeIdentifier = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$crate = Join-Path $root "native/greycard_ffi"

& (Join-Path $PSScriptRoot "check-greycard-pin.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$cargo = Get-Command cargo -ErrorAction SilentlyContinue
if (-not $cargo) {
    Write-Warning "cargo not found; skipping greycard_ffi. GreyCard is the only editor engine, so the editor is unavailable."
    exit 0
}

$cargoArgs = @("build", "--manifest-path", (Join-Path $crate "Cargo.toml"))
if ($Configuration -eq "Release") { $cargoArgs += "--release" }
if ($RuntimeIdentifier -eq "win-arm64") { $cargoArgs += @("--target", "aarch64-pc-windows-msvc") }

Push-Location $crate
try {
    & cargo @cargoArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    Pop-Location
}

$targetRoot = if ($RuntimeIdentifier -eq "win-arm64") { Join-Path $crate "target/aarch64-pc-windows-msvc" } else { Join-Path $crate "target" }
$profileDir = if ($Configuration -eq "Release") { "release" } else { "debug" }
$built = Join-Path $targetRoot (Join-Path $profileDir "greycard_ffi.dll")
if (-not (Test-Path $built)) { throw "build produced no greycard_ffi.dll at $built" }

$destDir = Join-Path $root "Fujify/libs/$RuntimeIdentifier"
New-Item -ItemType Directory -Force -Path $destDir | Out-Null
Copy-Item $built (Join-Path $destDir "greycard_ffi.dll") -Force
Write-Host "greycard_ffi.dll -> Fujify/libs/$RuntimeIdentifier" -ForegroundColor Green