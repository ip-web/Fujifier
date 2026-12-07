# Verifies that the loaded greycard_ffi.dll was built from the current
# sources. A mismatch rebuilds once when cargo is available, unless
# -NoRebuild is given.
#
# Usage:
#   pwsh scripts/verify-greycard-ffi.ps1
#   pwsh scripts/verify-greycard-ffi.ps1 -NoRebuild

param(
    [switch]$NoRebuild,
    [ValidateSet("win-x64", "win-arm64")]
    [string]$RuntimeIdentifier = "win-x64"
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "greycard-hash.ps1")
$root = Get-GreyCardRepoRoot
$fingerprintFile = Join-Path $root "native/greycard_ffi/FINGERPRINT.txt"
if (-not (Test-Path $fingerprintFile)) {
    throw "missing native/greycard_ffi/FINGERPRINT.txt; run scripts/update-greycard-fingerprint.ps1"
}
$expected = (Get-Content $fingerprintFile -Raw).Trim().ToLowerInvariant()
$source = Get-GreyCardSourceFingerprint $root
if ($source -ne $expected) {
    throw "GreyCard sources changed ($source) but FINGERPRINT.txt is $expected; run scripts/update-greycard-fingerprint.ps1"
}

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class GreyCardProbe {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr FingerprintGetter();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint AbiGetter();
    public static string Read(string path) {
        IntPtr lib = NativeLibrary.Load(path);
        try {
            var fingerprint = Marshal.GetDelegateForFunctionPointer<FingerprintGetter>(
                NativeLibrary.GetExport(lib, "gc_build_fingerprint"));
            var abi = Marshal.GetDelegateForFunctionPointer<AbiGetter>(
                NativeLibrary.GetExport(lib, "gc_abi_version"));
            return abi() + ":" + (Marshal.PtrToStringUTF8(fingerprint()) ?? "");
        }
        finally {
            NativeLibrary.Free(lib);
        }
    }
}
"@

$dll = Join-Path $root "Fujify/libs/$RuntimeIdentifier/greycard_ffi.dll"
function Read-Fingerprint {
    if (-not (Test-Path $dll)) { return $null }
    return [GreyCardProbe]::Read($dll)
}

$actual = Read-Fingerprint
$libRs = Get-Content (Join-Path $root "native/greycard_ffi/src/lib.rs") -Raw
$abi = [regex]::Match($libRs, 'GC_ABI_VERSION: u32 = (\d+)').Groups[1].Value
if (-not $abi) {
    throw "could not read GC_ABI_VERSION from native/greycard_ffi/src/lib.rs"
}
$want = "${abi}:$expected"
if ($actual -ne $want -and -not $NoRebuild) {
    $cargo = Get-Command cargo -ErrorAction SilentlyContinue
    if ($cargo) {
        Write-Warning "greycard_ffi.dll is stale or missing; rebuilding."
        & (Join-Path $PSScriptRoot "build-greycard-ffi.ps1") -RuntimeIdentifier $RuntimeIdentifier
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        $actual = Read-Fingerprint
    }
}

if ($actual -ne $want) {
    throw "greycard_ffi.dll fingerprint is '$actual', expected '$want'. Build it with scripts/build-greycard-ffi.ps1."
}

Write-Host "greycard_ffi.dll matches the source fingerprint $expected." -ForegroundColor Green