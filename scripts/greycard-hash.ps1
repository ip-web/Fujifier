# Shared hashing for the GreyCard FFI and its vendored snapshot.
# The fingerprint is SHA-256 over the sorted relative paths and their
# LF-normalized contents; build.rs computes the same stream. The
# snapshot hashes each file on its own after the same normalization,
# and hashes binary files raw.

function Get-GreyCardRepoRoot {
    return (Split-Path -Parent $PSScriptRoot)
}

function Get-GreyCardSourceFiles([string]$Root) {
    $files = [System.Collections.Generic.List[string]]::new()
    $addTree = {
        param([string]$rel)
        $dir = Join-Path $Root $rel
        if (-not (Test-Path $dir)) { return }
        Get-ChildItem $dir -Recurse -File |
            Where-Object { $_.FullName -notmatch '[\\/]target[\\/]' } |
            ForEach-Object {
                $files.Add([System.IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\', '/'))
            }
    }
    & $addTree "native/greycard_ffi/src"
    & $addTree "native/greycard_ffi/patches"
    & $addTree "native/vendor/greycard/crates"
    foreach ($rel in @(
        "native/greycard_ffi/Cargo.toml",
        "native/greycard_ffi/Cargo.lock",
        "native/greycard_ffi/build.rs",
        "native/vendor/greycard/Cargo.toml",
        "native/vendor/greycard/Cargo.lock",
        "native/vendor/greycard/LICENSE"
    )) {
        $path = Join-Path $Root $rel
        if (Test-Path $path) { $files.Add($rel) }
    }
    $sorted = $files.ToArray()
    [Array]::Sort($sorted, [StringComparer]::Ordinal)
    return $sorted
}

function Write-GreyCardNormalized([System.IO.Stream]$Stream, [byte[]]$Bytes) {
    # Latin-1 is a byte-for-byte round trip; only CRLF changes.
    $text = [System.Text.Encoding]::Latin1.GetString($Bytes).Replace("`r`n", "`n")
    $normalized = [System.Text.Encoding]::Latin1.GetBytes($text)
    $Stream.Write($normalized, 0, $normalized.Length)
}

function Get-GreyCardBytesHash([byte[]]$Bytes) {
    # Git's own text test: a NUL in the first 8000 bytes means binary.
    $head = [Math]::Min(8000, $Bytes.Length)
    $binary = $false
    for ($i = 0; $i -lt $head; $i++) {
        if ($Bytes[$i] -eq 0) { $binary = $true; break }
    }
    if (-not $binary) {
        $stream = [System.IO.MemoryStream]::new()
        try {
            Write-GreyCardNormalized $stream $Bytes
            $Bytes = $stream.ToArray()
        }
        finally { $stream.Dispose() }
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return (([BitConverter]::ToString($sha.ComputeHash($Bytes))).Replace("-", "")).ToLowerInvariant()
    }
    finally { $sha.Dispose() }
}

function Get-GreyCardSnapshotHash([string]$Path) {
    return (Get-GreyCardBytesHash ([System.IO.File]::ReadAllBytes($Path)))
}

function Get-GreyCardSourceFingerprint([string]$Root) {
    $tmp = [System.IO.Path]::GetTempFileName()
    try {
        $stream = [System.IO.File]::Create($tmp)
        try {
            foreach ($rel in (Get-GreyCardSourceFiles $Root)) {
                $pathBytes = [System.Text.Encoding]::UTF8.GetBytes($rel)
                $stream.Write($pathBytes, 0, $pathBytes.Length)
                $stream.WriteByte(0)
                Write-GreyCardNormalized $stream ([System.IO.File]::ReadAllBytes((Join-Path $Root $rel)))
                $stream.WriteByte(0)
            }
        }
        finally {
            $stream.Dispose()
        }
        return (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    finally {
        Remove-Item $tmp -ErrorAction SilentlyContinue
    }
}

function Get-GreyCardSnapshotFiles([string]$Root) {
    $files = [System.Collections.Generic.List[string]]::new()
    foreach ($rel in @("native/greycard_ffi", "native/vendor/greycard")) {
        $dir = Join-Path $Root $rel
        if (-not (Test-Path $dir)) { continue }
        Get-ChildItem $dir -Recurse -File |
            Where-Object {
                $_.FullName -notmatch '[\\/]target[\\/]' -and
                $_.Name -notin @("FINGERPRINT.txt", "VENDORED_SNAPSHOT.sha256")
            } |
            ForEach-Object {
                $files.Add([System.IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\', '/'))
            }
    }
    $sorted = $files.ToArray()
    [Array]::Sort($sorted, [StringComparer]::Ordinal)
    return $sorted
}