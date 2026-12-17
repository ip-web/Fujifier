# Runs the Fujify test suite one test class per test-host process.
#
# Each class gets a fresh process, which keeps one class's native/managed peak
# from accumulating into the next and makes abort attribution obvious. Classes
# are grouped by xUnit category: Fast is the default loop, Slow is the
# pre-merge loop, Study is opt-in, and Native is the native smoke set.
#
# Usage:
#   pwsh scripts/run-tests-batched.ps1                                  # Fast + Native smoke
#   pwsh scripts/run-tests-batched.ps1 -Category Fast,Native,Slow       # pre-merge
#   pwsh scripts/run-tests-batched.ps1 -Category Study                  # opt-in studies
#   pwsh scripts/run-tests-batched.ps1 -All                             # full gate
#   pwsh scripts/run-tests-batched.ps1 -Class GreyCardParityTests -NoBuild
#   pwsh scripts/run-tests-batched.ps1 -All -Serial                      # one at a time
#   pwsh scripts/run-tests-batched.ps1 -RequireNative                    # missing native deps fail
#   pwsh scripts/run-tests-batched.ps1 -ResultsDirectory TestResults     # keep per-class TRX
#
# -RequireNative (or FUJIFY_REQUIRE_NATIVE=1) turns a missing native library
# into a test failure instead of a silent skip, and fails the whole run if any
# native skip still reaches the ledger. Every test class also gets a
# skip ledger: guards routed through Fujify.Tests/TestRequirements.cs append
# their reasons to per-class files that are aggregated and printed here, so a
# fully skipped run still shows what did not run.

param(
    [string]$Configuration = "Release",
    [switch]$NoBuild,
    [string]$CsvPath = "TestResults/batch-memory.csv",
    [int]$HangTimeoutSeconds = 120,
    [string[]]$Category = @(),
    [string[]]$Class = @(),
    [switch]$All,
    [int]$LightParallel = 3,
    [switch]$Serial,
    [switch]$RequireNative,
    [string]$ResultsDirectory = ""
)

$ErrorActionPreference = "Stop"
# The environment variable is honored too, so CI can set it without changing
# the command line. The switch wins when both are present.
$requireNative = $RequireNative -or $env:FUJIFY_REQUIRE_NATIVE -eq '1'
$root = Split-Path -Parent $PSScriptRoot
$testProject = Join-Path $root "Fujify.Tests/Fujify.Tests.csproj"
$testSource = Join-Path $root "Fujify.Tests"

# Accept both -Category Fast,Slow and -Category @('Fast','Slow'); the -File
# host passes the comma form as one argument.
$Category = @($Category | ForEach-Object { $_ -split ',' } |
    ForEach-Object { $_.Trim() } | Where-Object { $_ })
$Class = @($Class | ForEach-Object { $_ -split ',' } |
    ForEach-Object { $_.Trim() } | Where-Object { $_ })

# S29: a stale or unknown native library must not silently run the tests.
$LASTEXITCODE = 0
& (Join-Path $PSScriptRoot "check-greycard-snapshot.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# S-L3: the bundled lensfun snapshot must match its manifest, or the
# lens contract test would load a different database than the app ships.
$LASTEXITCODE = 0
& (Join-Path $PSScriptRoot "check-lensfun-snapshot.ps1")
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

$classes = Get-ChildItem $testSource -Filter *Tests.cs |
    Select-String -Pattern '^\s*public\s+(sealed\s+)?class\s+([A-Za-z0-9_]+)' |
    ForEach-Object { $_.Matches[0].Groups[2].Value } |
    Sort-Object -Unique |
    Where-Object { $_ -ne "RenderEngineContractCollection" -and $_ -ne "GcAfterClassFixture" }

# Class-level [Trait("Category", "...")] is the source of truth; every test
# class must carry one so the categories partition the suite exactly.
$traitByClass = @{}
foreach ($file in Get-ChildItem $testSource -Filter *.cs) {
    $pending = $null
    foreach ($line in Get-Content $file.FullName) {
        if ($line -match '\[Trait\("Category",\s*"(\w+)"\)\]') {
            $pending = $Matches[1]
            continue
        }
        if ($line -match '^\s*public\s+(?:sealed\s+)?class\s+(\w+)') {
            if ($pending) { $traitByClass[$Matches[1]] = $pending }
            $pending = $null
        }
    }
}

$allCategories = @('Fast', 'Slow', 'Study', 'Native')
$unknownRequested = @($Category | Where-Object { $_ -notin $allCategories })
if ($unknownRequested.Count -gt 0) {
    Write-Host "Unknown categories: $($unknownRequested -join ', ') (use Fast, Slow, Study, Native)" -ForegroundColor Red
    exit 2
}
$missingTrait = @($classes | Where-Object { -not $traitByClass.ContainsKey($_) })
if ($missingTrait.Count -gt 0) {
    Write-Host "Test classes without a Category trait: $($missingTrait -join ', ')" -ForegroundColor Red
    exit 2
}
$unknownCategories = @($classes | Where-Object { $traitByClass[$_] -notin $allCategories })
if ($unknownCategories.Count -gt 0) {
    Write-Host "Test classes with an unknown Category trait: $($unknownCategories -join ', ')" -ForegroundColor Red
    exit 2
}

if ($All) {
    $Category = $allCategories
}
elseif (-not $PSBoundParameters.ContainsKey('Category')) {
    $Category = if ($Class.Count -gt 0) { $allCategories } else { @('Fast', 'Native') }
}

$selected = @($classes | Where-Object { $Category -contains $traitByClass[$_] })
if ($Class.Count -gt 0) {
    $unknownClasses = @($Class | Where-Object { $_ -notin $classes })
    if ($unknownClasses.Count -gt 0) {
        Write-Host "Unknown test classes: $($unknownClasses -join ', ')" -ForegroundColor Red
        exit 2
    }
    $selected = @($selected | Where-Object { $Class -contains $_ })
}
if ($selected.Count -eq 0) {
    Write-Host "No test classes matched Category=$($Category -join ',') Class=$($Class -join ',')" -ForegroundColor Red
    exit 2
}

# Heavy classes stay serial: every Slow/Study class plus the Fast classes whose
# measured peak working set exceeded ~2 GB in the S5.5 batch run.
$heavyFast = @(
    'FeatureEnhancementsTests',
    'MetadataAndConversionTests',
    'ObsidianGlassMobileUiTests',
    'PhotoEditorTests'
)
$heavy = @($selected | Where-Object { $traitByClass[$_] -in @('Slow', 'Study') -or $heavyFast -contains $_ })
$light = @($selected | Where-Object { $heavy -notcontains $_ })
$heavy = @($heavy | Sort-Object)
$light = @($light | Sort-Object)
$parallel = if ($Serial -or $LightParallel -le 1) { 1 } else { $LightParallel }

$csvFull = Join-Path $root $CsvPath
$csvDir = Split-Path -Parent $csvFull
if ($csvDir -and -not (Test-Path $csvDir)) {
    New-Item -ItemType Directory -Path $csvDir | Out-Null
}
$resultsFull = if ($ResultsDirectory) { Join-Path $root $ResultsDirectory } else { "" }
if ($resultsFull -and -not (Test-Path $resultsFull)) {
    New-Item -ItemType Directory -Path $resultsFull -Force | Out-Null
}
"Class,ExitCode,WallTimeSeconds,ManagedPeakBytes,LohPeakBytes,WorkingSetPeakBytes,SkipCount" | Set-Content $csvFull

$logDir = Join-Path ([System.IO.Path]::GetTempPath()) "fujify-batch-$PID"
New-Item -ItemType Directory -Path $logDir -Force | Out-Null

$supportsCim = $null -ne (Get-Command Get-CimInstance -ErrorAction SilentlyContinue)

function Update-PeakWorkingSets {
    param([object[]]$Active)
    if ($Active.Count -eq 0) { return }

    # Find each run's test host once through the process ancestry, then sample
    # its cumulative peak by PID. PeakWorkingSet64 keeps the maximum, so a
    # cheap 100 ms poll does not miss a peak between samples.
    $pending = @($Active | Where-Object { $_.TestHostId -eq 0 })
    if ($pending.Count -gt 0 -and $supportsCim) {
        $snapshot = Get-CimInstance Win32_Process -Filter "Name='testhost.exe' OR Name='dotnet.exe' OR Name='vstest.console.exe'" -ErrorAction SilentlyContinue
        if ($snapshot) {
            $parent = @{}
            foreach ($p in $snapshot) { $parent[[int]$p.ProcessId] = [int]$p.ParentProcessId }
            foreach ($p in $snapshot) {
                if ($p.Name -ne 'testhost.exe') { continue }
                $cursor = [int]$p.ProcessId
                for ($depth = 0; $depth -lt 10 -and $parent.ContainsKey($cursor); $depth++) {
                    $cursor = $parent[$cursor]
                    $owner = $pending | Where-Object { $_.Proc.Id -eq $cursor } | Select-Object -First 1
                    if ($owner) {
                        $owner.TestHostId = [int]$p.ProcessId
                        break
                    }
                    if ($cursor -le 0) { break }
                }
            }
        }
    }
    elseif ($pending.Count -eq 1) {
        $run = $pending[0]
        $testHost = Get-Process -Name testhost -ErrorAction SilentlyContinue |
            Where-Object { $_.StartTime -ge $run.Started } |
            Select-Object -First 1
        if ($testHost) { $run.TestHostId = [int]$testHost.Id }
    }

    foreach ($run in $Active) {
        if ($run.TestHostId -le 0) { continue }
        try {
            $testHost = Get-Process -Id $run.TestHostId -ErrorAction Stop
            $run.PeakWs = [Math]::Max($run.PeakWs, [int64]$testHost.PeakWorkingSet64)
        }
        catch {
            $run.TestHostId = -1
        }
    }
}

function Start-ClassRun {
    param([string]$Name)

    $memFile = Join-Path ([System.IO.Path]::GetTempPath()) "fujify-test-memory-$PID-$Name.txt"
    $ledgerFile = Join-Path ([System.IO.Path]::GetTempPath()) "fujify-test-skips-$PID-$Name.txt"
    Remove-Item $memFile, $ledgerFile -ErrorAction SilentlyContinue
    $log = Join-Path $logDir "$Name.log"
    $filter = "FullyQualifiedName~Fujify.Tests.$Name."
    $testArgs = @(
        'test', $testProject, '-c', $Configuration, '--no-build',
        '--filter', $filter,
        '--blame-hang', '--blame-hang-timeout', "${HangTimeoutSeconds}s",
        '--blame-hang-dump-type', 'none'
    )
    if ($resultsFull) {
        # Per-class TRX keeps the diagnostics the old single-process dotnet test
        # step produced; the file name is the class so failures stay attributable.
        $testArgs += @('--logger', "trx;LogFileName=$Name.trx", '--results-directory', $resultsFull)
    }
    $testArgs += @('--', 'xunit.parallelizeTestCollections=false')
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $childEnvironment = @{
        FUJIFY_TEST_MEMORY_LOG = $memFile
        # The process exits after this class, so a blocking compacting GC
        # in GcAfterClassFixture buys nothing and can cost tens of seconds.
        FUJIFY_TEST_CLASS_PER_PROCESS = '1'
        FUJIFY_SKIP_LEDGER = $ledgerFile
    }
    if ($requireNative) { $childEnvironment['FUJIFY_REQUIRE_NATIVE'] = '1' }
    $proc = Start-Process -FilePath 'dotnet' -ArgumentList $testArgs -WorkingDirectory $root `
        -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err" `
        -Environment $childEnvironment
    return [pscustomobject]@{
        Name = $Name
        Proc = $proc
        Watch = $watch
        MemFile = $memFile
        LedgerFile = $ledgerFile
        Log = $log
        Started = Get-Date
        PeakWs = 0L
        TestHostId = 0
    }
}

function Complete-ClassRun {
    param($Run)

    try { $Run.Proc.WaitForExit() } catch { }
    $Run.Watch.Stop()
    $code = $Run.Proc.ExitCode
    if ($null -eq $code) { $code = 1 }

    # MemoryProbe writes on ProcessExit; dotnet test can return before the
    # test host has finished flushing the file. The external working-set
    # sample keeps the peak even when the probe misses that window.
    $managed = 0L
    $loh = 0L
    $ws = 0L
    $deadline = [DateTime]::UtcNow.AddSeconds(2)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (Test-Path $Run.MemFile) {
            $line = Get-Content $Run.MemFile -Tail 1 -ErrorAction SilentlyContinue
            $parts = $line -split ','
            if ($parts.Length -ge 4) {
                $managed = [int64]$parts[1]
                $loh = [int64]$parts[2]
                $ws = [int64]$parts[3]
                break
            }
        }
        Start-Sleep -Milliseconds 50
    }
    if ($ws -eq 0) { $ws = $Run.PeakWs }

    # TestRequirements appends one line per skipped check while the test host
    # runs, so the ledger is complete once the process has exited.
    $skipReasons = @()
    if (Test-Path $Run.LedgerFile) {
        foreach ($ledgerLine in Get-Content $Run.LedgerFile -ErrorAction SilentlyContinue) {
            if ($ledgerLine -notlike "SKIP`t*") { continue }
            $parts = $ledgerLine -split "`t"
            $skipReasons += if ($parts.Length -ge 3) { "$($parts[1]):$($parts[2])" } else { $ledgerLine }
        }
    }
    $skipCount = $skipReasons.Count
    $skipSummary = ($skipReasons | Group-Object | Sort-Object Count -Descending |
        ForEach-Object { "$($_.Name)=$($_.Count)" }) -join '; '

    $seconds = [math]::Round($Run.Watch.Elapsed.TotalSeconds, 3)
    $secondsText = $seconds.ToString("F3", [System.Globalization.CultureInfo]::InvariantCulture)
    Write-Host ("{0,-42} exit={1} time={2,7:F1}s managed={3,8:F1} MB loh={4,8:F1} MB ws={5,8:F1} MB skips={6}" -f `
        $Run.Name, $code, $seconds, ($managed / 1MB), ($loh / 1MB), ($ws / 1MB), $skipCount)
    if ($skipCount -gt 0) {
        Write-Host ("  skips: {0}" -f $skipSummary) -ForegroundColor Yellow
    }
    if ($code -ne 0) {
        Write-Host ("  log: {0}" -f $Run.Log) -ForegroundColor Red
    }
    else {
        Remove-Item $Run.Log, "$($Run.Log).err" -ErrorAction SilentlyContinue
    }
    Remove-Item $Run.MemFile, $Run.LedgerFile -ErrorAction SilentlyContinue

    return [pscustomobject]@{
        Class = $Run.Name
        ExitCode = $code
        WallTimeSeconds = $secondsText
        ManagedPeakBytes = $managed
        LohPeakBytes = $loh
        WorkingSetPeakBytes = $ws
        SkipCount = $skipCount
        SkipReasons = $skipReasons
    }
}

function Invoke-Chunk {
    param([string[]]$Names)

    $runs = @()
    foreach ($name in $Names) {
        $runs += Start-ClassRun $name
    }
    while (@($runs | Where-Object { -not $_.Proc.HasExited }).Count -gt 0) {
        Update-PeakWorkingSets -Active @($runs | Where-Object { -not $_.Proc.HasExited })
        Start-Sleep -Milliseconds 100
    }
    $completed = @()
    foreach ($run in $runs) {
        $completed += Complete-ClassRun $run
    }
    return $completed
}

$results = @()
$failures = 0
$suiteWatch = [System.Diagnostics.Stopwatch]::StartNew()

Write-Host ("Running {0} class(es): {1} serial, {2} light at {3} parallel (categories: {4})" -f `
    $selected.Count, $heavy.Count, $light.Count, $parallel, ($Category -join ','))
Write-Host ""

for ($i = 0; $i -lt $light.Count; $i += $parallel) {
    $end = [Math]::Min($i + $parallel - 1, $light.Count - 1)
    $chunk = @($light[$i..$end])
    $results += @(Invoke-Chunk -Names $chunk)
}
foreach ($name in $heavy) {
    $results += @(Invoke-Chunk -Names @($name))
}

foreach ($result in @($results | Sort-Object Class)) {
    if ($result.ExitCode -ne 0) { $failures++ }
    "$($result.Class),$($result.ExitCode),$($result.WallTimeSeconds),$($result.ManagedPeakBytes),$($result.LohPeakBytes),$($result.WorkingSetPeakBytes),$($result.SkipCount)" |
        Add-Content $csvFull
}

$suiteWatch.Stop()
Write-Host ""
Write-Host ("Total wall time: {0:F1}s across {1} class runs" -f $suiteWatch.Elapsed.TotalSeconds, $results.Count)
$allSkipReasons = @($results | ForEach-Object { $_.SkipReasons })
Write-Host ("Skipped checks: {0}" -f $allSkipReasons.Count)
$allSkipReasons | Group-Object | Sort-Object Count -Descending | ForEach-Object {
    Write-Host ("  {0,5}x {1}" -f $_.Count, $_.Name)
}
if ($requireNative) {
    $strictNativeSkips = @($allSkipReasons | Where-Object { $_ -like 'native:*' })
    if ($strictNativeSkips.Count -gt 0) {
        Write-Host ("ERROR: {0} native skip(s) remained in strict mode; a fixture guard may run before the native guard." -f $strictNativeSkips.Count) -ForegroundColor Red
    }
    else {
        Write-Host "Strict native mode: no native dependency was skipped."
    }
}
else {
    $strictNativeSkips = @()
}
Write-Host "CSV: $csvFull"
if ($failures -ne 0 -or $strictNativeSkips.Count -gt 0) {
    if ($failures -ne 0) { Write-Host "$failures class run(s) failed or aborted." }
    if ($strictNativeSkips.Count -gt 0) {
        Write-Host "$($strictNativeSkips.Count) native skip(s) remained in strict mode."
    }
    exit 1
}
