# Writes native/greycard_ffi/VENDORED_SNAPSHOT.sha256: one SHA-256 per
# FFI and vendored file, sorted by path. Any change to the vendored set
# is then detectable.
#
# Usage: pwsh scripts/update-greycard-snapshot.ps1

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "greycard-hash.ps1")
$root = Get-GreyCardRepoRoot
$lines = foreach ($rel in (Get-GreyCardSnapshotFiles $root)) {
    $hash = (Get-FileHash (Join-Path $root $rel) -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $rel"
}
$out = Join-Path $root "native/greycard_ffi/VENDORED_SNAPSHOT.sha256"
[System.IO.File]::WriteAllLines($out, $lines, [System.Text.UTF8Encoding]::new($false))
Write-Host "Wrote $($lines.Count) vendored file hashes -> native/greycard_ffi/VENDORED_SNAPSHOT.sha256" -ForegroundColor Green