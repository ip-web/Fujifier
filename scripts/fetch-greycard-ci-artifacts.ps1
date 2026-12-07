# SPDX-License-Identifier: GPL-3.0-or-later
# Fetch the latest successful GreyCard FFI CI run and place its libraries in
# the git-ignored locations the app heads load from. Nothing is committed.
#
# Usage:
#   pwsh scripts/fetch-greycard-ci-artifacts.ps1
#   pwsh scripts/fetch-greycard-ci-artifacts.ps1 -RunId 123456789
#   pwsh scripts/fetch-greycard-ci-artifacts.ps1 -Branch feat/greycard-platforms
#
# Requires an authenticated gh CLI and, for verification, Rust LLVM tools
# (rustup component add llvm-tools) unless GC_LLVM_BIN is set.

[CmdletBinding()]
param(
    [string]$Branch = "feat/greycard-platforms",
    [string]$Workflow = "greycard-ffi-platforms.yml",
    [string]$RunId,
    [switch]$KeepTemp
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw "gh CLI not found. Install GitHub CLI and run gh auth login."
}
gh auth status *> $null
if ($LASTEXITCODE -ne 0) { throw "gh is not authenticated." }

if (-not $RunId) {
    $runs = gh run list --workflow $Workflow --branch $Branch --status success `
        --limit 1 --json databaseId,headSha,createdAt,url | ConvertFrom-Json
    if (-not $runs) { throw "No successful $Workflow run on branch $Branch." }
    $RunId = [string]$runs.databaseId
    Write-Host ("Latest successful run {0} ({1}) {2}" -f $RunId, $runs.headSha, $runs.url)
}

$python = $null
foreach ($candidate in @("python", "python3")) {
    if (Get-Command $candidate -ErrorAction SilentlyContinue) { $python = $candidate; break }
}
if (-not $python) { throw "python or python3 is required for library verification." }

$temp = Join-Path ([IO.Path]::GetTempPath()) "greycard-ci-$RunId"
if (Test-Path $temp) { Remove-Item -Recurse -Force $temp }
New-Item -ItemType Directory -Path $temp | Out-Null

$artifactNames = @(
    "greycard-ffi-win-x64",
    "greycard-ffi-win-arm64",
    "greycard-ffi-linux-x64",
    "greycard-ffi-osx-arm64",
    "greycard-ffi-osx-x64",
    "greycard-ffi-osx-universal",
    "greycard-ffi-ios-arm64",
    "greycard-ffi-iossim-universal",
    "greycard-ffi-ios-xcframework"
)
foreach ($name in $artifactNames) {
    gh run download $RunId -n $name -D (Join-Path $temp $name)
    if ($LASTEXITCODE -ne 0) { throw "Artifact download failed: $name (run $RunId)." }
}

$hostRid = if ($IsWindows) {
    if ([RuntimeInformation]::ProcessArchitecture -eq [Architecture]::Arm64) { "win-arm64" } else { "win-x64" }
} elseif ($IsLinux) {
    if ([RuntimeInformation]::ProcessArchitecture -eq [Architecture]::Arm64) { "linux-arm64" } else { "linux-x64" }
} elseif ($IsMacOS) {
    if ([RuntimeInformation]::ProcessArchitecture -eq [Architecture]::Arm64) { "osx-arm64" } else { "osx-x64" }
} else {
    "unknown"
}

$placements = @(
    @{ Source = "greycard-ffi-win-x64/greycard_ffi.dll";                  Destination = "Fujify/libs/win-x64/greycard_ffi.dll";                Rid = "win-x64" },
    @{ Source = "greycard-ffi-win-arm64/greycard_ffi.dll";                Destination = "Fujify/libs/win-arm64/greycard_ffi.dll";              Rid = "win-arm64" },
    @{ Source = "greycard-ffi-linux-x64/libgreycard_ffi.so";              Destination = "Fujify/libs/linux-x64/libgreycard_ffi.so";            Rid = "linux-x64" },
    @{ Source = "greycard-ffi-linux-x64/libgreycard_ffi.a";               Destination = "Fujify/libs/linux-x64/libgreycard_ffi.a";             Rid = "linux-x64" },
    @{ Source = "greycard-ffi-osx-arm64/libgreycard_ffi.dylib";           Destination = "Fujify/libs/osx-arm64/libgreycard_ffi.dylib";         Rid = "osx-arm64" },
    @{ Source = "greycard-ffi-osx-x64/libgreycard_ffi.dylib";             Destination = "Fujify/libs/osx-x64/libgreycard_ffi.dylib";           Rid = "osx-x64" },
    @{ Source = "greycard-ffi-osx-universal/libgreycard_ffi.dylib";       Destination = "Fujify/libs/osx-universal/libgreycard_ffi.dylib";     Rid = "osx-universal" },
    @{ Source = "greycard-ffi-ios-arm64/libgreycard_ffi.a";               Destination = "Fujify.iOS/Frameworks/libgreycard_ffi.a";             Rid = "ios-arm64" },
    @{ Source = "greycard-ffi-ios-arm64/libgreycard_ffi.dylib";           Destination = "Fujify.iOS/Frameworks/libgreycard_ffi.dylib";         Rid = "ios-arm64" },
    @{ Source = "greycard-ffi-iossim-universal/libgreycard_ffi.a";        Destination = "Fujify.iOS/Frameworks/libgreycard_ffi_sim.a";         Rid = "iossim-universal" },
    @{ Source = "greycard-ffi-iossim-universal/libgreycard_ffi.dylib";    Destination = "Fujify.iOS/Frameworks/libgreycard_ffi_sim.dylib";     Rid = "iossim-universal" }
)

foreach ($entry in $placements) {
    $source = Join-Path $temp $entry.Source
    if (-not (Test-Path $source)) { throw "Missing artifact file: $($entry.Source)." }
    $destination = Join-Path $root $entry.Destination
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
    Copy-Item -Force $source $destination
    Write-Host ("placed {0}" -f $entry.Destination)

    $arguments = @((Join-Path $root "scripts/ci/verify-greycard-library.py"))
    if ($entry.Rid -eq $hostRid -and $entry.Destination -notmatch "\.a$") {
        $arguments += "--load"
    }
    $arguments += $destination
    & $python @arguments
    if ($LASTEXITCODE -ne 0) { throw "Verification failed: $($entry.Destination)." }
}

$frameworkSource = Join-Path $temp "greycard-ffi-ios-xcframework/GreyCardFFI.xcframework"
if (Test-Path $frameworkSource) {
    $frameworkTarget = Join-Path $root "Fujify.iOS/Frameworks/GreyCardFFI.xcframework"
    if (Test-Path $frameworkTarget) { Remove-Item -Recurse -Force $frameworkTarget }
    Copy-Item -Recurse $frameworkSource $frameworkTarget
    Write-Host "placed Fujify.iOS/Frameworks/GreyCardFFI.xcframework"
    Get-ChildItem -Recurse -Filter *.a $frameworkTarget | ForEach-Object {
        & $python (Join-Path $root "scripts/ci/verify-greycard-library.py") $_.FullName
        if ($LASTEXITCODE -ne 0) { throw "Verification failed: $($_.FullName)." }
    }
} else {
    Write-Warning "greycard-ffi-ios-xcframework was not published by run $RunId."
}

$dirty = git -C $root status --short -- Fujify/libs Fujify.iOS/Frameworks
if ($dirty) {
    throw "Fetched artifacts are not ignored (extends .gitignore before retrying):`n$dirty"
}

if (-not $KeepTemp) { Remove-Item -Recurse -Force $temp }
Write-Host ("Fetched GreyCard libraries for run {0}; nothing is staged or committed." -f $RunId)