# Pushes the local official Fujifilm .cube LUTs into the Fujifier app's private
# LUT directory on a connected Android device, using run-as (debug builds only,
# no root). The app reads %LocalApplicationData%/Fujifier/luts, which maps to
# /data/user/0/<package>/files/Fujifier/luts.
#
# Usage:
#   pwsh scripts/android-push-luts.ps1
#   pwsh scripts/android-push-luts.ps1 -LutDir "C:\path\to\luts"
#
# The LUTs are Fujifilm-proprietary and must never be committed to the repo.

param(
    [string]$LutDir,
    [string]$Serial = "R5CT32JDDBA",
    [string]$Package = "com.ipweb.fujifier"
)

$ErrorActionPreference = "Stop"

if (-not $LutDir) {
    if ($env:FUJIFY_LUT_PATH -and (Test-Path (Split-Path -Parent $env:FUJIFY_LUT_PATH))) {
        $LutDir = Split-Path -Parent $env:FUJIFY_LUT_PATH
    }
    elseif (Test-Path (Join-Path $env:LOCALAPPDATA "Fujifier/luts")) {
        $LutDir = Join-Path $env:LOCALAPPDATA "Fujifier/luts"
    }
    elseif (Test-Path (Join-Path $env:LOCALAPPDATA "Kora/luts")) {
        $LutDir = Join-Path $env:LOCALAPPDATA "Kora/luts"
    }
    else {
        throw "No local LUT folder found. Pass -LutDir or set FUJIFY_LUT_PATH."
    }
}

$cubes = @(Get-ChildItem -Path $LutDir -Filter "*.cube" -File -ErrorAction Stop)
if ($cubes.Count -eq 0) { throw "No .cube files found in $LutDir" }

$adb = Get-Command adb -ErrorAction SilentlyContinue
if (-not $adb) { throw "adb not found on PATH." }

$target = "files/Fujifier/luts"
& adb -s $Serial shell run-as $Package pwd | Out-Null
if ($LASTEXITCODE -ne 0) { throw "run-as failed for $Package; is the installed build debuggable?" }
& adb -s $Serial shell run-as $Package mkdir -p $target
if ($LASTEXITCODE -ne 0) { throw "Could not create $target on the device." }

foreach ($cube in $cubes) {
    # Binary-safe: feed the local file to `cat` inside the app's uid via stdin.
    $pushed = $false
    for ($attempt = 1; $attempt -le 3 -and -not $pushed; $attempt++) {
        $psi = Start-Process -FilePath $adb.Source -ArgumentList @(
            "-s", $Serial, "exec-out", "run-as", $Package, "sh", "-c", "cat > $target/$($cube.Name)"
        ) -RedirectStandardInput $cube.FullName -NoNewWindow -Wait -PassThru
        if ($psi.ExitCode -eq 0) { $pushed = $true }
        else { Start-Sleep -Seconds 2 }
    }
    if (-not $pushed) { throw "Failed to push $($cube.Name) after 3 attempts." }
    Write-Host "pushed $($cube.Name) ($($cube.Length) bytes)"
}

Write-Host "LUTs in $target on $Serial`:"
& adb -s $Serial shell run-as $Package ls -l $target