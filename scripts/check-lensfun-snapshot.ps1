# Verifies the bundled lensfun snapshot against LENSFUN_SNAPSHOT.json:
# the ZIP's SHA-256, its file count, and the camera, lens and mount
# counts the app's FFI must report after loading it. A stale or missing
# snapshot stops the batched test runner, like the S29 fingerprint
# check does for the native library.
#
# Usage: pwsh scripts/check-lensfun-snapshot.ps1

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root "Fujify/Assets/Lensfun"
$jsonPath = Join-Path $assets "LENSFUN_SNAPSHOT.json"
$zipPath = Join-Path $assets "version_2.zip"
$noticePath = Join-Path $assets "CC-BY-SA-3.0.txt"

foreach ($path in @($jsonPath, $zipPath, $noticePath)) {
    if (-not (Test-Path $path)) { throw "missing lensfun asset: $path" }
}
$manifest = Get-Content $jsonPath -Raw | ConvertFrom-Json
$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ne $manifest.asset_sha256.ToLowerInvariant()) {
    throw "version_2.zip is $hash but LENSFUN_SNAPSHOT.json pins $($manifest.asset_sha256); run scripts/refresh-lensfun-snapshot.ps1"
}

$cameras = 0
$lenses = 0
$mounts = 0
$files = 0
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    foreach ($entry in $zip.Entries) {
        if (-not $entry.Name.EndsWith(".xml")) {
            throw "unexpected non-XML entry in version_2.zip: $($entry.FullName)"
        }
        $files++
        $reader = [System.IO.StreamReader]::new($entry.Open())
        try { $doc = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($doc.DocumentElement.Name -ne "lensdatabase" -or
            $doc.DocumentElement.GetAttribute("version") -ne "2") {
            throw "$($entry.Name) is not a lensdatabase version 2"
        }
        $cameras += @($doc.SelectNodes("/lensdatabase/camera")).Count
        $lenses += @($doc.SelectNodes("/lensdatabase/lens")).Count
        $mounts += @($doc.SelectNodes("/lensdatabase/mount")).Count
    }
}
finally { $zip.Dispose() }

if ($files -ne $manifest.files) {
    throw "version_2.zip has $files XML files but the manifest says $($manifest.files)"
}
if ($cameras -ne $manifest.cameras -or $lenses -ne $manifest.lenses -or $mounts -ne $manifest.mounts) {
    throw "snapshot counts are $cameras/$lenses/$mounts but the manifest says $($manifest.cameras)/$($manifest.lenses)/$($manifest.mounts)"
}
$notice = (Get-Item $noticePath).Length
if ($notice -lt 20000) { throw "the CC BY-SA 3.0 notice looks truncated ($notice bytes)" }

Write-Host "lensfun snapshot matches: $files files, $cameras cameras, $lenses lenses, $mounts mounts." -ForegroundColor Green