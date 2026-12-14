# Builds native/vendor/spektrafilm with the NDK CMake toolchain and writes
# libspektrafilm_ffi.so into the layout Fujify.Android already packages.
#
# NDK 27.2 is expected; set ANDROID_NDK_HOME when it is not under the default
# SDK location. Usage:
#   pwsh scripts/build-spektrafilm-ffi-android.ps1
#   pwsh scripts/build-spektrafilm-ffi-android.ps1 -Targets arm64-v8a,x86_64

param(
    [string[]]$Targets = @("arm64-v8a"),
    [int]$ApiLevel = 26,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$Targets = @(
    $Targets |
        ForEach-Object { $_ -split ',' } |
        ForEach-Object { $_.Trim() } |
        Where-Object { $_ }
)
$root = Split-Path -Parent $PSScriptRoot
$vendor = Join-Path $root "native/vendor/spektrafilm"
$libs = Join-Path $root "Fujify.Android/libs"

if (-not (Test-Path (Join-Path $vendor "CMakeLists.txt"))) {
    Write-Warning "expected $vendor/CMakeLists.txt to exist"
    exit 1
}

# ---- NDK ----
if (-not $env:ANDROID_NDK_HOME) {
    $sdkNdk = Join-Path $env:LOCALAPPDATA "Android/Sdk/ndk"
    if (Test-Path $sdkNdk) {
        $preferred = Get-ChildItem $sdkNdk -Directory |
            Where-Object { $_.Name -like "27.2*" } |
            Select-Object -First 1
        if (-not $preferred) {
            $preferred = Get-ChildItem $sdkNdk -Directory |
                Sort-Object Name -Descending |
                Select-Object -First 1
        }
        if ($preferred) {
            $env:ANDROID_NDK_HOME = $preferred.FullName
        }
    }
}
if (-not $env:ANDROID_NDK_HOME -or -not (Test-Path $env:ANDROID_NDK_HOME)) {
    Write-Warning "ANDROID_NDK_HOME is not set and no NDK was found under the default SDK path."
    exit 1
}
$ndk = $env:ANDROID_NDK_HOME
Write-Host "NDK: $ndk"
$toolchain = Join-Path $ndk "build/cmake/android.toolchain.cmake"
if (-not (Test-Path $toolchain)) {
    Write-Warning "missing NDK CMake toolchain: $toolchain"
    exit 1
}

# ---- CMake ----
$cmake = (Get-Command cmake -ErrorAction SilentlyContinue).Source
if (-not $cmake) {
    $cmakeGlobs = @(
        (Join-Path $env:ProgramFiles "CMake/bin/cmake.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/18/BuildTools/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/2022/BuildTools/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe"),
        (Join-Path $env:LOCALAPPDATA "Android/Sdk/cmake/*/bin/cmake.exe"),
        (Join-Path $env:APPDATA "Python/Python*/Scripts/cmake.exe"),
        (Join-Path $env:USERPROFILE "AppData/Roaming/Python/Python*/Scripts/cmake.exe")
    )
    foreach ($g in $cmakeGlobs) {
        $hit = Get-Item $g -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { $cmake = $hit.FullName; break }
    }
}
if (-not $cmake) {
    $python = (Get-Command python -ErrorAction SilentlyContinue).Source
    if ($python) {
        $pyScripts = & $python -c "import sysconfig; print(sysconfig.get_path('scripts'))" 2>$null
        if ($pyScripts -and (Test-Path (Join-Path $pyScripts "cmake.exe"))) {
            $cmake = Join-Path $pyScripts "cmake.exe"
        }
    }
}
if (-not $cmake) {
    Write-Warning "cmake not found; install it or set CMAKE_HOME."
    exit 1
}
Write-Host "CMake: $cmake"

# ---- Ninja (optional; fall back to the NDK's bundled GNU make) ----
$ninja = (Get-Command ninja -ErrorAction SilentlyContinue).Source
if (-not $ninja) {
    $ninjaGlobs = @(
        (Join-Path $env:PROGRAMFILES "Ninja/ninja.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/18/BuildTools/Common7/IDE/CommonExtensions/Microsoft/CMake/Ninja/ninja.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/2022/BuildTools/Common7/IDE/CommonExtensions/Microsoft/CMake/Ninja/ninja.exe"),
        (Join-Path $env:APPDATA "Python/Python*/Scripts/ninja.exe"),
        (Join-Path $env:USERPROFILE "AppData/Roaming/Python/Python*/Scripts/ninja.exe")
    )
    foreach ($g in $ninjaGlobs) {
        $hit = Get-Item $g -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { $ninja = $hit.FullName; break }
    }
}
if (-not $ninja) {
    $python = (Get-Command python -ErrorAction SilentlyContinue).Source
    if ($python) {
        $pyScripts = & $python -c "import sysconfig; print(sysconfig.get_path('scripts'))" 2>$null
        if ($pyScripts -and (Test-Path (Join-Path $pyScripts "ninja.exe"))) {
            $ninja = Join-Path $pyScripts "ninja.exe"
        }
    }
}
if ($ninja) {
    Write-Host "Ninja: $ninja"
    $generator = @("-G", "Ninja", "-DCMAKE_MAKE_PROGRAM=$ninja")
} else {
    $make = Join-Path $ndk "prebuilt/windows-x86_64/bin/make.exe"
    if (-not (Test-Path $make)) {
        Write-Warning "neither ninja nor the NDK's make.exe was found."
        exit 1
    }
    Write-Host "Make: $make"
    $generator = @("-G", "Unix Makefiles", "-DCMAKE_MAKE_PROGRAM=$make")
}

foreach ($t in $Targets) {
    $buildDir = Join-Path $vendor "build/android-$t"
    $outDir = Join-Path $libs $t
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null

    Write-Host "`nConfiguring Spektrafilm FFI for $t (API $ApiLevel)..." -ForegroundColor Yellow
    $cmakeArgs = @(
        "-S", $vendor,
        "-B", $buildDir,
        "-DCMAKE_TOOLCHAIN_FILE=$toolchain",
        "-DANDROID_ABI=$t",
        "-DANDROID_PLATFORM=android-$ApiLevel",
        "-DANDROID_NDK=$ndk",
        "-DANDROID_STL=c++_static",
        "-DANDROID_CPP_FEATURES=exceptions rtti",
        "-DCMAKE_BUILD_TYPE=$Configuration",
        "-DCMAKE_LIBRARY_OUTPUT_DIRECTORY=$outDir",
        "-DCMAKE_ARCHIVE_OUTPUT_DIRECTORY=$buildDir"
    ) + $generator
    & $cmake @cmakeArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "`nBuilding Spektrafilm FFI for $t..." -ForegroundColor Yellow
    & $cmake --build $buildDir --config $Configuration
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $so = Join-Path $outDir "libspektrafilm_ffi.so"
    if (-not (Test-Path $so)) {
        Write-Warning "expected $so to be produced"
        exit 1
    }
    $size = (Get-Item $so).Length
    Write-Host "libspektrafilm_ffi.so -> Fujify.Android/libs/$t ($size bytes)" -ForegroundColor Green

    $nm = Join-Path $ndk "toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-nm.exe"
    if (Test-Path $nm) {
        $symbols = & $nm -D --defined-only $so 2>$null
        $missing = @()
        foreach ($want in @("spektra_abi_version", "spektra_film_count")) {
            if ($symbols -match "\b$want\b") {
                Write-Host "symbol: $want" -ForegroundColor Green
            } else {
                $missing += $want
            }
        }
        if ($missing.Count -gt 0) {
            Write-Warning "missing exported symbol(s): $($missing -join ', ')"
            exit 1
        }
    } else {
        Write-Warning "llvm-nm not found; skipped symbol check"
    }
}