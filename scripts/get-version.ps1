# Prints the release version (or a store version/build number) from
# Directory.Build.props, the single source of truth. Packaging scripts and CI
# call this instead of repeating a literal.
#
# Usage:
#   pwsh scripts/get-version.ps1                          # release version
#   pwsh scripts/get-version.ps1 -Property AndroidVersionCode
#   pwsh scripts/get-version.ps1 -Property IosBuildNumber

param(
    [ValidateSet("Version", "AndroidVersionCode", "IosBuildNumber")]
    [string]$Property = "Version"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$props = Join-Path $root "Directory.Build.props"
if (-not (Test-Path $props)) {
    throw "Directory.Build.props not found at $props"
}

[xml]$xml = Get-Content $props -Raw
$node = $xml.SelectSingleNode("/Project/PropertyGroup/$Property")
if (-not $node -or [string]::IsNullOrWhiteSpace($node.InnerText)) {
    throw "Property '$Property' is not set in $props"
}

Write-Output $node.InnerText.Trim()
