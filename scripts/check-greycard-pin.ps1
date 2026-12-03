# Fails when the rawler fork revision in the vendored GreyCard workspace and
# the greycard_ffi manifest (or either Cargo.lock) diverge.
#
# Usage: pwsh scripts/check-greycard-pin.ps1

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

$manifests = @(
    "native/vendor/greycard/Cargo.toml",
    "native/greycard_ffi/Cargo.toml"
)
$locks = @(
    "native/vendor/greycard/Cargo.lock",
    "native/greycard_ffi/Cargo.lock"
)

$revs = @{}
foreach ($rel in $manifests) {
    $path = Join-Path $root $rel
    if (-not (Test-Path $path)) { throw "missing manifest: $rel" }
    $text = Get-Content $path -Raw
    $m = [regex]::Match($text, 'rawler\s*=\s*\{\s*git\s*=\s*"[^"]+"\s*,\s*rev\s*=\s*"([0-9a-fA-F]+)"')
    if (-not $m.Success) { throw "no rawler patch revision found in $rel" }
    $revs[$rel] = $m.Groups[1].Value.ToLowerInvariant()
}

foreach ($rel in $locks) {
    $path = Join-Path $root $rel
    if (-not (Test-Path $path)) { throw "missing lock: $rel" }
    $text = Get-Content $path -Raw
    $m = [regex]::Match($text, 'name\s*=\s*"rawler"\s*\r?\nversion\s*=\s*"[^"]+"\s*\r?\nsource\s*=\s*"git\+https://github\.com/jessolmstead/dnglab\?rev=([0-9a-fA-F]+)')
    if (-not $m.Success) { throw "no rawler git source found in $rel" }
    $revs[$rel] = $m.Groups[1].Value.ToLowerInvariant()
}

$unique = $revs.Values | Sort-Object -Unique
if ($unique.Count -ne 1) {
    Write-Host "rawler fork revision mismatch:" -ForegroundColor Red
    foreach ($k in $revs.Keys | Sort-Object) { Write-Host ("  {0} = {1}" -f $k, $revs[$k]) }
    exit 1
}

Write-Host ("rawler fork pin {0} agrees across {1} files." -f $unique[0], $revs.Count)
exit 0