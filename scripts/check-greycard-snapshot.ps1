# Fails when a vendored GreyCard file was added, removed or changed
# without regenerating VENDORED_SNAPSHOT.sha256.
#
# Usage: pwsh scripts/check-greycard-snapshot.ps1

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "greycard-hash.ps1")
$root = Get-GreyCardRepoRoot
$manifest = Join-Path $root "native/greycard_ffi/VENDORED_SNAPSHOT.sha256"
if (-not (Test-Path $manifest)) {
    throw "missing native/greycard_ffi/VENDORED_SNAPSHOT.sha256; run scripts/update-greycard-snapshot.ps1"
}

$expected = @{}
foreach ($line in Get-Content $manifest) {
    if ($line -match '^([0-9a-f]{64})  (.+)$') {
        $expected[$Matches[2]] = $Matches[1]
    }
}
$actualFiles = @(Get-GreyCardSnapshotFiles $root)
$failures = [System.Collections.Generic.List[string]]::new()
foreach ($rel in $actualFiles) {
    $hash = (Get-FileHash (Join-Path $root $rel) -Algorithm SHA256).Hash.ToLowerInvariant()
    if (-not $expected.ContainsKey($rel)) {
        $failures.Add("added: $rel")
    }
    elseif ($expected[$rel] -ne $hash) {
        $failures.Add("changed: $rel")
    }
}
foreach ($rel in $expected.Keys) {
    if ($rel -notin $actualFiles) { $failures.Add("removed: $rel") }
}

if ($failures.Count -gt 0) {
    Write-Host "GreyCard vendored snapshot differs:" -ForegroundColor Red
    $failures | Sort-Object | ForEach-Object { Write-Host "  $_" }
    Write-Host "Run scripts/update-greycard-snapshot.ps1 after an intentional update." -ForegroundColor Yellow
    exit 1
}
Write-Host "GreyCard vendored snapshot matches $($actualFiles.Count) files." -ForegroundColor Green