<#
.SYNOPSIS
    Generates the own-domain update manifest consumed by Fujifier's updater.

.DESCRIPTION
    Hashes each release artifact with SHA-256 and writes the manifest JSON that
    UpdateService fetches from https://fujifier.cc/updates/latest.json. The
    manifest is the only release metadata the updater trusts, so every asset
    must exist locally, be uniquely named, and stay under the 2 GiB download cap.

    The script never uploads or signs anything. Publishing the generated file
    and the artifacts is an owner step.

.EXAMPLE
    & ./scripts/generate-update-manifest.ps1 `
        -Tag v3.0.0 `
        -ReleaseUrl https://fujifier.cc/releases/v3.0.0 `
        -Files ./publish/Fujifier-3.0.0-Setup.exe, ./publish/Fujifier-3.0.0-macOS.zip `
        -BaseUrl https://fujifier.cc/updates/ `
        -NotesFile ./release-notes.md `
        -OutputPath ./latest.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Tag,

    [Parameter(Mandatory = $true)]
    [string[]]$Files,

    [string]$Version,

    [string]$BaseUrl = "https://fujifier.cc/updates/",

    [string]$ReleaseUrl = "https://fujifier.cc/releases",

    [string]$Title,

    [string]$NotesFile,

    [string]$PublishedAt,

    [string]$OutputPath = "latest.json"
)

$ErrorActionPreference = "Stop"

if ($Version -and (Test-Path -LiteralPath $Version -PathType Leaf)) {
    throw "The -Files array was flattened into positional arguments. Invoke with '& ./scripts/generate-update-manifest.ps1 ...' or pass -Files 'a.exe,b.zip'."
}

$MaxDownloadBytes = 2L * 1024 * 1024 * 1024

function Get-NormalizedVersion([string]$value) {
    $clean = $value.Trim().TrimStart('v', 'V')
    $dash = $clean.IndexOfAny([char[]]@('-', '+'))
    if ($dash -gt 0) { $clean = $clean.Substring(0, $dash) }
    return $clean
}

function Assert-HttpsUrl([string]$value, [string]$name) {
    $uri = $null
    if (-not [System.Uri]::TryCreate($value, [System.UriKind]::Absolute, [ref]$uri) -or
        $uri.Scheme -ne [System.Uri]::UriSchemeHttps) {
        throw "$name must be an absolute HTTPS URL: '$value'"
    }
    return $uri
}

$fileList = @($Files | ForEach-Object { $_ -split ',' } |
    ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($fileList.Count -eq 0) { throw "At least one release artifact is required." }

$resolvedFiles = foreach ($file in $fileList) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Release artifact not found: $file"
    }
    (Resolve-Path -LiteralPath $file).Path
}
$resolvedFiles = @($resolvedFiles)
if ($resolvedFiles.Count -eq 0) { throw "At least one release artifact is required." }

$tagVersion = Get-NormalizedVersion $Tag
$manifestVersion = if ($Version) { Get-NormalizedVersion $Version } else { $tagVersion }
if ($tagVersion -ne $manifestVersion) {
    throw "Version '$manifestVersion' does not match tag '$Tag' (expected '$tagVersion')."
}

$baseUri = Assert-HttpsUrl $BaseUrl "BaseUrl"
if (-not $baseUri.AbsoluteUri.EndsWith('/')) {
    $baseUri = [System.Uri]::new($baseUri.AbsoluteUri + '/')
}
$releaseUri = Assert-HttpsUrl $ReleaseUrl "ReleaseUrl"

$notes = ""
if ($NotesFile) {
    if (-not (Test-Path -LiteralPath $NotesFile -PathType Leaf)) {
        throw "Release notes file not found: $NotesFile"
    }
    $notes = Get-Content -LiteralPath $NotesFile -Raw
}

$contentTypes = @{
    ".exe" = "application/vnd.microsoft.portable-executable"
    ".msi" = "application/x-msi"
    ".zip" = "application/zip"
    ".dmg" = "application/x-apple-diskimage"
    ".pkg" = "application/vnd.apple.installer+xml"
    ".tar.gz" = "application/gzip"
    ".appimage" = "application/x-executable"
    ".deb" = "application/vnd.debian.binary-package"
}

$seenNames = @{}
$assets = foreach ($file in ($resolvedFiles | Sort-Object)) {
    $info = Get-Item -LiteralPath $file
    $name = $info.Name
    if ($seenNames.ContainsKey($name.ToLowerInvariant())) {
        throw "Duplicate release artifact name: $name"
    }
    $seenNames[$name.ToLowerInvariant()] = $true

    if ($info.Length -le 0) { throw "Release artifact is empty: $name" }
    if ($info.Length -gt $MaxDownloadBytes) {
        throw "Release artifact exceeds the 2 GiB updater limit: $name ($($info.Length) bytes)"
    }

    $digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    $extension = [System.IO.Path]::GetExtension($name).ToLowerInvariant()
    $contentType = if ($contentTypes.ContainsKey($extension)) { $contentTypes[$extension] } else { "application/octet-stream" }
    $assetUrl = [System.Uri]::new($baseUri, [System.Uri]::EscapeDataString($name)).AbsoluteUri

    [ordered]@{
        name = $name
        url = $assetUrl
        size = [long]$info.Length
        sha256 = $digest
        content_type = $contentType
    }
}
$assets = @($assets)

$published = if ($PublishedAt) {
    ([DateTimeOffset]::Parse($PublishedAt, [System.Globalization.CultureInfo]::InvariantCulture)).UtcDateTime.ToString("o")
} else {
    [DateTime]::UtcNow.ToString("o")
}

$manifest = [ordered]@{
    schema = 1
    tag = $Tag
    version = $manifestVersion
    title = if ($Title) { $Title } else { "Fujifier $manifestVersion" }
    release_notes = $notes
    release_url = $releaseUri.AbsoluteUri
    published_at = $published
    assets = $assets
}

$json = $manifest | ConvertTo-Json -Depth 6
$outputFullPath = [System.IO.Path]::GetFullPath($OutputPath)
$outputDirectory = [System.IO.Path]::GetDirectoryName($outputFullPath)
if ($outputDirectory -and -not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory | Out-Null
}
[System.IO.File]::WriteAllText($outputFullPath, $json, [System.Text.UTF8Encoding]::new($false))

Write-Host "Wrote $outputFullPath"
Write-Host "  tag:     $Tag"
Write-Host "  version: $manifestVersion"
Write-Host "  assets:  $($assets.Count)"
foreach ($asset in $assets) {
    Write-Host "    $($asset.name)  $($asset.size) bytes  sha256=$($asset.sha256)"
}
