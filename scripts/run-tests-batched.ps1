# Runs the Fujify test suite one test class per test-host process.
#
# Each class gets a fresh process, which keeps one class's native/managed peak
# from accumulating into the next and makes abort attribution obvious. The
# optional memory log comes from Fujify.Tests/MemoryProbe.cs.
#
# Usage:
#   pwsh scripts/run-tests-batched.ps1
#   pwsh scripts/run-tests-batched.ps1 -NoBuild -Configuration Release
#   pwsh scripts/run-tests-batched.ps1 -CsvPath TestResults/batch-memory.csv

param(
    [string]$Configuration = "Release",
    [switch]$NoBuild,
    [string]$CsvPath = "TestResults/batch-memory.csv",
    [int]$HangTimeoutSeconds = 120
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$testProject = Join-Path $root "Fujify.Tests/Fujify.Tests.csproj"
$testSource = Join-Path $root "Fujify.Tests"

# S29: a stale or unknown native library must not silently run the tests.
$LASTEXITCODE = 0
& (Join-Path $PSScriptRoot "check-greycard-snapshot.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$LASTEXITCODE = 0
if ($NoBuild) {
    & (Join-Path $PSScriptRoot "verify-greycard-ffi.ps1") -NoRebuild
}
else {
    & (Join-Path $PSScriptRoot "verify-greycard-ffi.ps1")
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $NoBuild) {
    dotnet build $testProject -c $Configuration
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$classes = Get-ChildItem $testSource -Filter *.cs |
    Select-String -Pattern '^\s*public\s+(sealed\s+)?class\s+([A-Za-z0-9_]+)' |
    ForEach-Object { $_.Matches[0].Groups[2].Value } |
    Sort-Object -Unique |
    Where-Object { $_ -ne "RenderEngineContractCollection" -and $_ -ne "GcAfterClassFixture" }

$csvFull = Join-Path $root $CsvPath
$csvDir = Split-Path -Parent $csvFull
if ($csvDir -and -not (Test-Path $csvDir)) {
    New-Item -ItemType Directory -Path $csvDir | Out-Null
}
"Class,ExitCode,ManagedPeakBytes,LohPeakBytes,WorkingSetPeakBytes" | Set-Content $csvFull

$failures = 0
foreach ($class in $classes) {
    $memFile = Join-Path ([System.IO.Path]::GetTempPath()) "fujify-test-memory-$PID-$class.txt"
    Remove-Item $memFile -ErrorAction SilentlyContinue
    $env:FUJIFY_TEST_MEMORY_LOG = $memFile

    $filter = "FullyQualifiedName~Fujify.Tests.$class."
    $log = Join-Path ([System.IO.Path]::GetTempPath()) "fujify-test-$PID-$class.log"
    dotnet test $testProject -c $Configuration --no-build --filter $filter `
        --blame-hang --blame-hang-timeout "${HangTimeoutSeconds}s" `
        --blame-hang-dump-type none -- xunit.parallelizeTestCollections=false *> $log
    $code = $LASTEXITCODE

    $managed = 0
    $loh = 0
    $ws = 0
    if (Test-Path $memFile) {
        $line = Get-Content $memFile -Tail 1
        $parts = $line -split ','
        if ($parts.Length -ge 4) {
            $managed = [int64]$parts[1]
            $loh = [int64]$parts[2]
            $ws = [int64]$parts[3]
        }
    }

    if ($code -ne 0) { $failures++ }
    $managedMb = [math]::Round($managed / 1MB, 1)
    $lohMb = [math]::Round($loh / 1MB, 1)
    $wsMb = [math]::Round($ws / 1MB, 1)
    Write-Host ("{0,-42} exit={1} managed={2,8} MB loh={3,8} MB ws={4,8} MB" -f $class, $code, $managedMb, $lohMb, $wsMb)
    "$class,$code,$managed,$loh,$ws" | Add-Content $csvFull

    Remove-Item $memFile -ErrorAction SilentlyContinue
    Remove-Item $log -ErrorAction SilentlyContinue
    Remove-Item Env:FUJIFY_TEST_MEMORY_LOG -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "CSV: $csvFull"
if ($failures -ne 0) {
    Write-Host "$failures class run(s) failed or aborted."
    exit 1
}