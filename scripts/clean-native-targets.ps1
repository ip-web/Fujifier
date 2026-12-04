# Reports the disk use of every Cargo target folder under native/ and, with
# -Apply, removes them. Never touches product sources, manifests, the S29
# fingerprint or the vendored snapshot manifests; a target folder is build
# output only.
#
# The vendored tools/Raw2Raf/ tree is its own repository and is not scanned,
# and no git worktree is visited. Remove a finished worktree with
# `git worktree remove <path>` (see docs/engine-swap/TESTING.md), then run
# this script in that checkout if its target folders are still around.
#
# Usage:
#   pwsh scripts/clean-native-targets.ps1                 # report only
#   pwsh scripts/clean-native-targets.ps1 -Sweep          # prune artifacts older than 30 days
#   pwsh scripts/clean-native-targets.ps1 -Apply          # remove the target folders
#   pwsh scripts/clean-native-targets.ps1 -Apply -Sweep -SweepDays 14
#
# -Sweep is skipped by -Apply: the folders it would prune are removed whole.
# If cargo-sweep is not installed, -Sweep prints one warning and exits 0.

param(
    [switch]$Apply,
    [switch]$Sweep,
    [ValidateRange(1, 3650)]
    [int]$SweepDays = 30
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root "native"

# Cargo hardlinks examples and some test binaries to their deps artifacts.
# Counting each link would report a tree up to a fifth larger than it is,
# so a file's (volume, index) is counted once per query, as `du` does.
$onWindows = ($env:OS -eq "Windows_NT")
$fileIdentityReady = $false
if ($onWindows) {
    try {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class TargetFileIdentity {
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint Low; public uint High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION {
        public uint FileAttributes;
        public FILETIME CreationTime;
        public FILETIME LastAccessTime;
        public FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,
        out BY_HANDLE_FILE_INFORMATION info);

    public static string Read(string path) {
        using (SafeFileHandle handle = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
            BY_HANDLE_FILE_INFORMATION info;
            if (!GetFileInformationByHandle(handle, out info)) { return null; }
            return info.VolumeSerialNumber.ToString("x8") + ":" +
                info.FileIndexHigh.ToString("x8") + info.FileIndexLow.ToString("x8");
        }
    }
}
"@
        $fileIdentityReady = $true
    }
    catch {
        Write-Warning "hardlink probe unavailable; sizes may overcount hardlinked artifacts: $($_.Exception.Message)"
    }
}

function Get-DirectorySizeMB([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return [long]0 }
    $seen = [System.Collections.Generic.HashSet[string]]::new()
    $bytes = [long]0
    foreach ($file in Get-ChildItem -LiteralPath $Path -Recurse -File -Force -ErrorAction SilentlyContinue) {
        if ($fileIdentityReady) {
            $id = [TargetFileIdentity]::Read($file.FullName)
            if ($id -and -not $seen.Add($id)) { continue }
        }
        $bytes += $file.Length
    }
    return [long]([math]::Round($bytes / 1MB, 0))
}

function Format-MB([long]$MB) {
    if ($MB -ge 1024) { return ("{0:N1} GB" -f ($MB / 1024)) }
    return ("{0:N0} MB" -f $MB)
}

# Descends crate folders but never into a target folder, so a 30 GB tree
# costs one directory read.
function Find-TargetDirectories([string]$Directory, [int]$Depth) {
    if ($Depth -gt 6) { return }
    foreach ($child in Get-ChildItem -LiteralPath $Directory -Directory -Force -ErrorAction SilentlyContinue) {
        if ($child.Name -eq ".git" -or $child.Name -eq "node_modules") { continue }
        if ($child.Name -eq "target") {
            $child.FullName
            continue
        }
        Find-TargetDirectories $child.FullName ($Depth + 1)
    }
}

if (-not (Test-Path -LiteralPath $native)) {
    throw "missing $native; run this script from a Fujify checkout"
}

$targets = @(Find-TargetDirectories $native 0 | Sort-Object)
if ($targets.Count -eq 0) {
    Write-Host "No Cargo target folders under native/." -ForegroundColor Green
    exit 0
}

$rows = foreach ($target in $targets) {
    $total = Get-DirectorySizeMB $target
    $debug = Join-Path $target "debug"
    $release = Join-Path $target "release"
    $triples = @(Get-ChildItem -LiteralPath $target -Directory -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notin @("debug", "release", "tmp", "doc", "package") })
    [pscustomobject]@{
        Target             = $target
        Relative           = $target.Substring($root.Length).TrimStart('\', '/') -replace '\\', '/'
        TotalMB            = $total
        DebugMB            = Get-DirectorySizeMB $debug
        DepsMB             = Get-DirectorySizeMB (Join-Path $debug "deps")
        IncrementalMB      = Get-DirectorySizeMB (Join-Path $debug "incremental")
        ExamplesMB         = Get-DirectorySizeMB (Join-Path $debug "examples")
        ReleaseMB          = Get-DirectorySizeMB $release
        TripleRows         = @($triples | Where-Object { $_.Name -match '-' } | ForEach-Object {
            $mb = Get-DirectorySizeMB $_.FullName
            if ($mb -ge 1) { [pscustomobject]@{ Name = $_.Name; MB = $mb } }
        })
    }
}

$grandTotal = [long](($rows | Measure-Object -Property TotalMB -Sum).Sum)
Write-Host ""
Write-Host ("Cargo target folders under native/ ({0}, {1}):" -f $rows.Count, (Format-MB $grandTotal)) -ForegroundColor Cyan
Write-Host ""

foreach ($row in ($rows | Sort-Object TotalMB -Descending)) {
    Write-Host ("{0,12}  {1}" -f (Format-MB $row.TotalMB), $row.Relative) -ForegroundColor White
    $parts = @()
    if ($row.DebugMB -gt 0) { $parts += ("debug {0} (deps {1}, incremental {2}, examples {3})" -f
        (Format-MB $row.DebugMB), (Format-MB $row.DepsMB),
        (Format-MB $row.IncrementalMB), (Format-MB $row.ExamplesMB)) }
    if ($row.ReleaseMB -gt 0) { $parts += ("release {0}" -f (Format-MB $row.ReleaseMB)) }
    foreach ($triple in $row.TripleRows) { $parts += ("{0} {1}" -f $triple.Name, (Format-MB $triple.MB)) }
    if ($parts.Count -gt 0) {
        Write-Host ("              " + ($parts -join " | ")) -ForegroundColor DarkGray
    }
}

if ($Sweep -and -not $Apply) {
    $sweepCommand = Get-Command "cargo-sweep" -ErrorAction SilentlyContinue
    if (-not $sweepCommand) {
        Write-Warning "cargo-sweep is not installed; skipping -Sweep (install with 'cargo install cargo-sweep')."
    }
    else {
        foreach ($workspace in @($rows | ForEach-Object { Split-Path -Parent $_.Target } | Sort-Object -Unique)) {
            if (-not (Test-Path -LiteralPath (Join-Path $workspace "Cargo.toml"))) { continue }
            Write-Host ""
            Write-Host "cargo sweep --time $SweepDays in $workspace" -ForegroundColor Cyan
            Push-Location $workspace
            try {
                & cargo sweep --time $SweepDays
                if ($LASTEXITCODE -ne 0) {
                    Write-Warning "cargo sweep exited $LASTEXITCODE in $workspace"
                }
            }
            finally {
                Pop-Location
            }
        }
    }
}

if (-not $Apply) {
    Write-Host ""
    Write-Host "Report only. Re-run with -Apply to remove the folders above." -ForegroundColor Yellow
    exit 0
}

$nativeFull = [System.IO.Path]::GetFullPath($native).TrimEnd('\', '/')
$freed = [long]0
foreach ($row in $rows) {
    $full = [System.IO.Path]::GetFullPath($row.Target).TrimEnd('\', '/')
    if (-not $full.StartsWith($nativeFull + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "refusing to remove ${full}: outside $native"
    }
    if ((Split-Path -Leaf $full) -ne "target") {
        throw "refusing to remove ${full}: not a target folder"
    }
    Write-Host ("Removing {0} ({1})" -f $row.Relative, (Format-MB $row.TotalMB)) -ForegroundColor Yellow
    try {
        Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction Stop
        $freed += $row.TotalMB
    }
    catch {
        Write-Warning "could not remove $full (a cargo build may still be running): $($_.Exception.Message)"
    }
}

Write-Host ""
Write-Host ("Freed {0}." -f (Format-MB $freed)) -ForegroundColor Green