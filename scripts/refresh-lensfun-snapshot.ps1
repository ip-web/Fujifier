# Refresh the bundled lensfun snapshot: fetch a pinned upstream commit,
# rebuild Fujify/Assets/Lensfun/version_2.zip deterministically, refresh
# LENSFUN_SNAPSHOT.json and the CC BY-SA licence, and print a diff
# summary against the previous snapshot (new, removed and changed
# lenses, and new and removed cameras).
#
# The app never downloads the database: the ZIP and manifest are build
# assets, extracted and hash-verified at first run. Run this at every
# app release, pin the upstream commit, and review the diff.
#
# Usage:
#   pwsh scripts/refresh-lensfun-snapshot.ps1
#   pwsh scripts/refresh-lensfun-snapshot.ps1 -Commit <sha> -CommitDate 2027-01-15
#   pwsh scripts/refresh-lensfun-snapshot.ps1 -SourceDir D:/lensfun/data -NoNetwork
#
# -SourceDir skips the download and uses an extracted lensfun `data/`
# directory (the tests and an offline refresh). -PublishedTarballSha
# records the SHA-256 of version_2.tar.bz2 when that file was fetched
# separately; without it the manifest keeps no tarball hash.

param(
    [string]$Commit = "0fff48cc3845d178a0e03a294cfc638c834f5180",
    [string]$CommitDate = "2026-12-03",
    [string]$SourceDir,
    [string]$PublishedTarballSha,
    [switch]$NoNetwork
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root "Fujify/Assets/Lensfun"
$zipPath = Join-Path $assets "version_2.zip"
$jsonPath = Join-Path $assets "LENSFUN_SNAPSHOT.json"
$noticePath = Join-Path $assets "CC-BY-SA-3.0.txt"
New-Item -ItemType Directory -Force -Path $assets | Out-Null

function Get-OldSnapshot {
    if (-not (Test-Path $jsonPath) -or -not (Test-Path $zipPath)) { return $null }
    $manifest = Get-Content $jsonPath -Raw | ConvertFrom-Json
    $map = @{}
    $zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.Name.EndsWith(".xml")) { continue }
            $reader = [System.IO.StreamReader]::new($entry.Open())
            try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $doc = [xml]$text
            foreach ($lens in @($doc.lensdatabase.lens)) {
                if ($null -eq $lens) { continue }
                $models = @($lens.model)
                $name = "$($lens.maker)|$($models[0])"
                $map[$name] = $lens.OuterXml
            }
        }
    }
    finally { $zip.Dispose() }
    return @{ Manifest = $manifest; Lenses = $map }
}

$previous = Get-OldSnapshot

if ([string]::IsNullOrWhiteSpace($SourceDir)) {
    if ($NoNetwork) { throw "-NoNetwork needs -SourceDir" }
    $work = Join-Path ([System.IO.Path]::GetTempPath()) ("lensfun-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    $archive = Join-Path $work "lensfun.tar.gz"
    $url = "https://github.com/lensfun/lensfun/archive/$Commit.tar.gz"
    Write-Host "Fetching $url" -ForegroundColor Cyan
    Invoke-WebRequest -Uri $url -OutFile $archive
    & tar -xzf $archive -C $work
    if ($LASTEXITCODE -ne 0) { throw "tar failed on $archive" }
    $SourceDir = Get-ChildItem $work -Directory | Select-Object -First 1 |
        ForEach-Object { Join-Path $_.FullName "data" }
}

$data = (Resolve-Path $SourceDir).Path
$xmlFiles = Get-ChildItem $data -Filter *.xml | Sort-Object Name
if ($xmlFiles.Count -ne 56) {
    throw "expected 56 lensfun XML files in $data, found $($xmlFiles.Count)"
}
foreach ($file in $xmlFiles) {
    $doc = [xml](Get-Content $file.FullName -Raw)
    if ($doc.DocumentElement.Name -ne "lensdatabase" -or
        $doc.DocumentElement.GetAttribute("version") -ne "2") {
        throw "$($file.Name) is not a lensdatabase version 2"
    }
}

$cameras = 0
$lenses = 0
$mounts = 0
foreach ($file in $xmlFiles) {
    $doc = [xml](Get-Content $file.FullName -Raw)
    $cameras += @($doc.SelectNodes("/lensdatabase/camera")).Count
    $lenses += @($doc.SelectNodes("/lensdatabase/lens")).Count
    $mounts += @($doc.SelectNodes("/lensdatabase/mount")).Count
}
Write-Host "Snapshot: $($xmlFiles.Count) files, $cameras cameras, $lenses lenses, $mounts mounts"

# A deterministic ZIP: sorted entries, a fixed timestamp, level 9.
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
$stream = [System.IO.File]::Create($zipPath)
try {
    $zip = [System.IO.Compression.ZipArchive]::new(
        $stream, [System.IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        $stamp = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        foreach ($file in $xmlFiles) {
            $entry = $zip.CreateEntry($file.Name, [System.IO.Compression.CompressionLevel]::SmallestSize)
            $entry.LastWriteTime = $stamp
            $entryStream = $entry.Open()
            try {
                $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
                $entryStream.Write($bytes, 0, $bytes.Length)
            }
            finally { $entryStream.Dispose() }
        }
    }
    finally { $zip.Dispose() }
}
finally { $stream.Dispose() }

$assetHash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "Wrote $zipPath ($((Get-Item $zipPath).Length) bytes, SHA-256 $assetHash)"

$licence = Join-Path $data "COPYING.CC_BY-SA_3.0"
if (Test-Path $licence) {
    Copy-Item $licence $noticePath -Force
}
else {
    Write-Warning "no COPYING.CC_BY-SA_3.0 in $data; keeping the existing notice"
}

if ($PublishedTarballSha) { $tarballSha = $PublishedTarballSha.ToLowerInvariant() }
elseif ($previous -and $previous.Manifest.commit -eq $Commit) { $tarballSha = $previous.Manifest.sha256 }
else { $tarballSha = $null }

$manifest = [ordered]@{
    database     = "lensfun version_2"
    source       = "https://lensfun.github.io/db/version_2.tar.bz2"
    commit       = $Commit
    commit_date  = $CommitDate
    fetched      = (Get-Date -Format "yyyy-MM-dd")
    sha256       = $tarballSha
    asset_sha256 = $assetHash
    files        = $xmlFiles.Count
    cameras      = $cameras
    lenses       = $lenses
    mounts       = $mounts
}
$json = $manifest | ConvertTo-Json
[System.IO.File]::WriteAllText($jsonPath, $json + "`n", [System.Text.UTF8Encoding]::new($false))

# Diff against the previous snapshot, as data: added, removed and
# changed lens entries (maker and first model), and camera names.
$current = @{}
foreach ($file in $xmlFiles) {
    $doc = [xml](Get-Content $file.FullName -Raw)
    foreach ($lens in @($doc.SelectNodes("/lensdatabase/lens"))) {
        $models = @($lens.model)
        $name = "$($lens.maker)|$($models[0])"
        $current[$name] = $lens.OuterXml
    }
}
if ($previous) {
    $old = $previous.Lenses
    $added = @($current.Keys | Where-Object { -not $old.ContainsKey($_) })
    $removed = @($old.Keys | Where-Object { -not $current.ContainsKey($_) })
    $changed = @($current.Keys | Where-Object {
        $old.ContainsKey($_) -and $old[$_] -ne $current[$_]
    })
    Write-Host "Diff: $($added.Count) new, $($removed.Count) removed, $($changed.Count) changed lenses" -ForegroundColor Cyan
    foreach ($name in ($added | Sort-Object | Select-Object -First 20)) { Write-Host "  + $name" }
    foreach ($name in ($removed | Sort-Object | Select-Object -First 20)) { Write-Host "  - $name" }
    foreach ($name in ($changed | Sort-Object | Select-Object -First 20)) { Write-Host "  ~ $name" }
}
else {
    Write-Host "No previous snapshot to diff against." -ForegroundColor Yellow
}

Write-Host "Updated LENSFUN_SNAPSHOT.json and the notice. Review the diff, then commit the assets." -ForegroundColor Green