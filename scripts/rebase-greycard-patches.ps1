# Rebases the vendored GreyCard copy onto a newer source checkout and
# re-applies patches 0001, 0002, 0004, 0005, 0006, 0010, 0013, 0014,
# 0016, 0018–0034. Patches 0003, 0007, 0008, 0009, 0011, 0012, 0015 and
# 0017 are the FFI's own plumbing and are not applied to the vendored
# crates.
#
# The new tree must be a full GreyCard checkout with the same six
# crates. The script copies only those crates and the workspace files,
# so GreyCard's excluded UI/library crates stay out.
#
# Usage:
#   pwsh scripts/rebase-greycard-patches.ps1 -SourcePath D:/Dev/greycard-master
#   pwsh scripts/rebase-greycard-patches.ps1 -SourcePath ... -DryRun

param(
    [Parameter(Mandatory = $true)][string]$SourcePath,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$vendor = Join-Path $root "native/vendor/greycard"
$crates = @(
    "greycard-core", "greycard-edit", "greycard-render",
    "greycard-gpu", "greycard-lens", "greycard-viewport"
)
$source = (Resolve-Path $SourcePath).Path
foreach ($crate in $crates) {
    $path = Join-Path $source "crates/$crate"
    if (-not (Test-Path $path)) { throw "source checkout has no crates/$crate" }
}

Write-Host "Vendoring $($crates.Count) crates from $source" -ForegroundColor Cyan
if (-not $DryRun) {
    foreach ($file in @("Cargo.toml", "Cargo.lock", "LICENSE")) {
        $from = Join-Path $source $file
        if (Test-Path $from) { Copy-Item $from (Join-Path $vendor $file) -Force }
    }
    foreach ($crate in $crates) {
        $to = Join-Path $vendor "crates/$crate"
        if (Test-Path $to) { Remove-Item $to -Recurse -Force }
        Copy-Item (Join-Path $source "crates/$crate") $to -Recurse -Force
    }
    # The fuzz corpus is part of the source project; two seeds are
    # include_bytes!/include_str! dependencies of the crates' tests.
    foreach ($rel in @(
        "fuzz/corpus/focus_point/seed-cr3-two-in-focus",
        "fuzz/corpus/join_json/seed-meta-location",
        "crates/greycard-library/tests/fixtures/rawler-rw2-divide-by-zero.RW2"
    )) {
        $from = Join-Path $source $rel
        if (Test-Path $from) {
            $to = Join-Path $vendor $rel
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to) | Out-Null
            Copy-Item $from $to -Force
        }
    }
}

$patches = @(
    "0001-blake3-pure.patch",
    "0002-gpu-limits.patch",
    "0004-export-finish-first.patch",
    "0005-local-contrast-at-frame-size.patch",
    "0006-vendored-test-scope.patch",
    "0010-color-chrome-finish.patch",
    "0013-lens-no-downloader.patch",
    "0014-fujifilm-viewport.patch",
    "0016-vendored-golden-crlf.patch",
    "0018-viewport-two-pass.patch",
    "0019-brush-planes.patch",
    "0020-viewport-split-only.patch",
    "0021-viewport-strips-deadline.patch",
    "0022-optical-finish.patch",
    "0023-retouch-dirty-region.patch",
    "0024-dynamic-range.patch",
    "0025-camera-calibration.patch",
    "0026-point-color.patch",
    "0027-lens-number-validation.patch",
    "0028-viewport-pass-a-cache-and-roi.patch",
    "0029-viewport-bgra-output-and-readback-reuse.patch",
    "0030-film-effects-schema.patch",
    "0031-halation.patch",
    "0032-diffusion.patch",
    "0033-wb-crossover.patch",
    "0034-film-gpu-stage.patch"
)
foreach ($name in $patches) {
    $patch = Join-Path $root "native/greycard_ffi/patches/$name"
    Push-Location $root
    try {
        & git apply --reverse --check --ignore-whitespace --recount -p2 --directory=native/vendor/greycard $patch 2>$null
        if ($LASTEXITCODE -eq 0) {
            Write-Host "  $name already applied" -ForegroundColor DarkGray
            continue
        }
        if ($DryRun) {
            & git apply --check --ignore-whitespace --recount -p2 --directory=native/vendor/greycard $patch
        }
        else {
            & git apply --ignore-whitespace --recount -p2 --directory=native/vendor/greycard $patch
        }
        if ($LASTEXITCODE -ne 0) { throw "$name does not apply to the new snapshot" }
        Write-Host "  applied $name" -ForegroundColor Green
    }
    finally {
        Pop-Location
    }
}

if (-not $DryRun) {
    & (Join-Path $PSScriptRoot "update-greycard-fingerprint.ps1")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & (Join-Path $PSScriptRoot "update-greycard-snapshot.ps1")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & (Join-Path $PSScriptRoot "check-greycard-pin.ps1")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "Rebase complete. Run cargo test in native/vendor/greycard and scripts/verify-greycard-ffi.ps1." -ForegroundColor Green
}
else {
    Write-Host "Dry run complete; no files changed." -ForegroundColor Yellow
}
