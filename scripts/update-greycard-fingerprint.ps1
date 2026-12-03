# Writes native/greycard_ffi/FINGERPRINT.txt from the current FFI and
# vendored sources. Run after an intentional source change; the build
# embeds the same hash and the C# loader compares the DLL with it.
#
# Usage: pwsh scripts/update-greycard-fingerprint.ps1

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "greycard-hash.ps1")
$root = Get-GreyCardRepoRoot
$hash = Get-GreyCardSourceFingerprint $root
$out = Join-Path $root "native/greycard_ffi/FINGERPRINT.txt"
[System.IO.File]::WriteAllText($out, "$hash`n", [System.Text.UTF8Encoding]::new($false))
Write-Host "GreyCard source fingerprint $hash -> native/greycard_ffi/FINGERPRINT.txt" -ForegroundColor Green