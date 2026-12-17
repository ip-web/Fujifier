# build_mobile.ps1
# Automates building and packaging of Fujify for Android and iOS
param(
    [string]$Configuration = "Release",
    [switch]$SkipAndroid = $false,
    [switch]$SkipiOS = $false,
    [string]$KeystorePath = "",
    [string]$KeystorePass = $(if ($env:KEYSTORE_PASSWORD) { $env:KEYSTORE_PASSWORD } else { "" }),
    [string]$KeyAlias = "fujifier",
    # Local device testing only: allows Android artifacts without an upload
    # keystore. They are debug-signed and named "-debug-signed".
    [switch]$AllowDebugSigning = $false
)

$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
$distDir = Join-Path $repoRoot "dist\mobile"
$releaseDir = Join-Path $repoRoot "release\mobile"
$dotnet = "dotnet"
$version = & (Join-Path $repoRoot "scripts/get-version.ps1")

function Get-ApkSignerPath {
    $localAppDataSdk = if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA "Android\Sdk" } else { $null }
    $sdkCandidates = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, $localAppDataSdk) |
        Where-Object { $_ -and (Test-Path $_) } |
        Select-Object -Unique

    $candidates = @()
    foreach ($sdk in $sdkCandidates) {
        $buildTools = Join-Path $sdk "build-tools"
        if (-not (Test-Path $buildTools)) { continue }
        foreach ($directory in Get-ChildItem -Path $buildTools -Directory -ErrorAction SilentlyContinue) {
            foreach ($fileName in @("apksigner.bat", "apksigner")) {
                $executable = Join-Path $directory.FullName $fileName
                if (-not (Test-Path $executable)) { continue }
                # build-tools directories are versioned (36.0.0, 35.0.0, ...).
                $versionText = ($directory.Name -split '-')[0]
                $parsedVersion = [version]::new(0, 0)
                $version = if ([version]::TryParse($versionText, [ref]$parsedVersion)) { $parsedVersion } else { [version]::new(0, 0) }
                $candidates += [pscustomobject]@{ Path = $executable; Version = $version }
            }
        }
    }

    $best = $candidates | Sort-Object Version -Descending | Select-Object -First 1
    if ($best) { return $best.Path }
    return $null
}

# Rejects an APK that is only debug-signed when a release key was requested, and
# warns when a local-only artifact is debug-signed. Never prints the keystore.
function Assert-ApkSignature {
    param(
        [Parameter(Mandatory = $true)][string]$ApkPath,
        [Parameter(Mandatory = $true)][bool]$RequireReleaseKey,
        [string]$ExpectedCertificateSha256 = ""
    )
    $apksigner = Get-ApkSignerPath
    if (-not $apksigner) {
        if ($RequireReleaseKey) {
            throw "apksigner was not found, so $ApkPath cannot be verified as release-signed."
        }
        Write-Warning "apksigner was not found; cannot verify that $ApkPath is only debug-signed."
        return
    }
    $certInfo = & $apksigner verify --print-certs $ApkPath 2>&1
    if ($LASTEXITCODE -ne 0) {
        if ($RequireReleaseKey) { throw "apksigner could not verify $ApkPath." }
        Write-Warning "apksigner could not verify $ApkPath; it is not release-signed."
        return
    }
    $isDebugKey = ($certInfo -join "`n") -match "CN=Android Debug"

    # When the owner configured the upload certificate digest, the APK signer
    # must match it exactly (not merely differ from the debug key).
    if (-not $ExpectedCertificateSha256) { $ExpectedCertificateSha256 = $env:ANDROID_SIGNING_CERT_SHA256 }
    $expectedSha256 = ($ExpectedCertificateSha256 -replace '[^0-9A-Fa-f]', '').ToLowerInvariant()
    if ($expectedSha256) {
        $digestMatch = [regex]::Match(($certInfo -join "`n"), "Signer #1 certificate SHA-256 digest:\s*([0-9A-Fa-f]+)")
        $actualSha256 = if ($digestMatch.Success) { $digestMatch.Groups[1].Value.ToLowerInvariant() } else { "" }
        if (-not $actualSha256 -or $actualSha256 -ne $expectedSha256) {
            throw "$ApkPath signer certificate SHA-256 ('$actualSha256') does not match the configured upload certificate."
        }
    }

    if ($isDebugKey -and $RequireReleaseKey) {
        throw "$ApkPath is signed with the Android debug key (androiddebugkey); refusing to ship it as a release artifact."
    }
    if ($isDebugKey) {
        Write-Warning "$ApkPath is signed with the Android debug key; the artifact is named -debug-signed."
    }
}

# Signs a JAR/AAB without putting the password on the command line: jarsigner
# reads it from the process environment (-storepass:env / -keypass:env).
function Invoke-JarSigner {
    param(
        [Parameter(Mandatory = $true)][string]$JarPath,
        [Parameter(Mandatory = $true)][string]$KeystorePath,
        [Parameter(Mandatory = $true)][string]$KeystorePass,
        [Parameter(Mandatory = $true)][string]$KeyAlias,
        [string]$TsaUrl = ""
    )
    $previousStorePass = $env:KEYSTORE_PASSWORD
    $previousKeyPass = $env:KEY_PASSWORD
    $env:KEYSTORE_PASSWORD = $KeystorePass
    $env:KEY_PASSWORD = $KeystorePass
    try {
        $jarsignerArgs = @(
            "-sigalg", "SHA256withRSA",
            "-digestalg", "SHA-256",
            "-keystore", $KeystorePath,
            "-storepass:env", "KEYSTORE_PASSWORD",
            "-keypass:env", "KEY_PASSWORD"
        )
        if ($TsaUrl) { $jarsignerArgs += @("-tsa", $TsaUrl) }
        $jarsignerArgs += @($JarPath, $KeyAlias)
        & jarsigner @jarsignerArgs
        if ($LASTEXITCODE -ne 0) { throw "jarsigner failed with exit code $LASTEXITCODE" }
        & jarsigner -verify $JarPath | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "jarsigner verification failed for $JarPath" }
    } finally {
        if ($null -eq $previousStorePass) { Remove-Item Env:KEYSTORE_PASSWORD -ErrorAction SilentlyContinue } else { $env:KEYSTORE_PASSWORD = $previousStorePass }
        if ($null -eq $previousKeyPass) { Remove-Item Env:KEY_PASSWORD -ErrorAction SilentlyContinue } else { $env:KEY_PASSWORD = $previousKeyPass }
    }
}

# Passes the upload key to the .NET Android build through the environment so
# the passwords never appear in the dotnet command line.
function Invoke-AndroidBuild {
    param(
        [Parameter(Mandatory = $true)][string]$Project,
        [Parameter(Mandatory = $true)][string[]]$BuildArgs,
        [bool]$UseReleaseKey,
        [string]$KeystorePath,
        [string]$KeystorePass,
        [string]$KeyAlias
    )
    $saved = @{}
    if ($UseReleaseKey) {
        $signing = @{
            AndroidKeyStore = "true"
            AndroidSigningKeyStore = $KeystorePath
            AndroidSigningStorePass = $KeystorePass
            AndroidSigningKeyAlias = $KeyAlias
            AndroidSigningKeyPass = $KeystorePass
        }
        foreach ($name in $signing.Keys) {
            $saved[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
            [Environment]::SetEnvironmentVariable($name, [string]$signing[$name], "Process")
        }
    }
    try {
        & $dotnet build $Project @BuildArgs
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }
    } finally {
        foreach ($name in $saved.Keys) {
            [Environment]::SetEnvironmentVariable($name, $saved[$name], "Process")
        }
    }
}

New-Item -ItemType Directory -Force -Path $distDir | Out-Null
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host " Fujify Mobile Build Engine (Android & iOS)" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. Environment & Workload Detection
Write-Host "`n[1/4] Verifying .NET Mobile Workloads & Environment..." -ForegroundColor Yellow
$workloads = & $dotnet workload list
Write-Host $workloads

# Detect Java SDK
if (-not $env:JAVA_HOME) {
    $possibleJdks = @(
        (Get-ChildItem "C:\Program Files\Microsoft\jdk-17*" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName,
        (Get-ChildItem "C:\Program Files\Eclipse Adoptium\jdk-17*" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName,
        (Get-ChildItem "C:\Program Files\Java\jdk-17*" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
    )
    foreach ($j in $possibleJdks) {
        if ($j -and (Test-Path $j)) {
            $env:JAVA_HOME = $j
            Write-Host "Detected JAVA_HOME: $j" -ForegroundColor Green
            break
        }
    }
}

# Detect Android SDK
if (-not $env:ANDROID_HOME) {
    $possibleAndroid = @(
        "$env:LOCALAPPDATA\Android\Sdk",
        "C:\Program Files (x86)\Android\android-sdk"
    )
    foreach ($a in $possibleAndroid) {
        if ($a -and (Test-Path $a)) {
            $env:ANDROID_HOME = $a
            Write-Host "Detected ANDROID_HOME: $a" -ForegroundColor Green
            break
        }
    }
}

# Detect Android NDK
if (-not $env:ANDROID_NDK_HOME) {
    $possibleNdk = (Get-ChildItem "$env:LOCALAPPDATA\Android\Sdk\ndk\*" -ErrorAction SilentlyContinue | Select-Object -Last 1).FullName
    if ($possibleNdk -and (Test-Path $possibleNdk)) {
        $env:ANDROID_NDK_HOME = $possibleNdk
        $env:NDK_HOME = $possibleNdk
        Write-Host "Detected ANDROID_NDK_HOME: $possibleNdk" -ForegroundColor Green
    }
}

if ($env:JAVA_HOME -and $env:ANDROID_HOME) {
    $env:PATH = "$env:JAVA_HOME\bin;$env:ANDROID_HOME\cmdline-tools\latest\bin;$env:ANDROID_HOME\platform-tools;$env:PATH"
}

# 2. Build Android App (ARM64 & x86_64)
if (-not $SkipAndroid) {
    Write-Host "`n[2/4] Building Fujify for Android ($Configuration)..." -ForegroundColor Yellow
    $androidProj = Join-Path $repoRoot "Fujify.Android\Fujify.Android.csproj"

    # GreyCard is the only editor engine: never package an APK/AAB without it.
    foreach ($abi in @("arm64-v8a", "x86_64")) {
        $greycardSo = Join-Path $repoRoot "Fujify.Android\libs\$abi\libgreycard_ffi.so"
        if (-not (Test-Path $greycardSo)) {
            throw "GreyCard is the only editor engine, but $greycardSo is missing. Build it with scripts/build-greycard-ffi-android.ps1 -Targets arm64-v8a,x86_64."
        }
    }
    
    # Ensure native dnglab_ffi libraries are present and up to date
    $arm64Lib = Join-Path $repoRoot "Fujify.Android\libs\arm64-v8a\libdnglab_ffi.so"
    $x64Lib = Join-Path $repoRoot "Fujify.Android\libs\x86_64\libdnglab_ffi.so"
    $nativeDir = Join-Path $repoRoot "native\dnglab_ffi"
    $libRs = Join-Path $nativeDir "src\lib.rs"
    $cargoToml = Join-Path $nativeDir "Cargo.toml"
    $latestSrcTime = @((Get-Item $libRs).LastWriteTimeUtc, (Get-Item $cargoToml).LastWriteTimeUtc) | Sort-Object -Descending | Select-Object -First 1
    $needsNativeDngLabRebuild = (-not (Test-Path $arm64Lib)) -or (-not (Test-Path $x64Lib)) -or
        ((Get-Item $arm64Lib).LastWriteTimeUtc -lt $latestSrcTime) -or
        ((Get-Item $x64Lib).LastWriteTimeUtc -lt $latestSrcTime)
    if ($needsNativeDngLabRebuild) {
        Write-Host "Building dnglab_ffi native libraries for Android (arm64-v8a and x86_64)..." -ForegroundColor Cyan
        $outputLibs = Join-Path $repoRoot "Fujify.Android\libs"
        Push-Location $nativeDir
        & cargo ndk -t arm64-v8a -t x86_64 -P 26 -o $outputLibs build --release
        Pop-Location
    }

    # Ensure native raw2raf_ffi libraries are present
    $arm64Raw2Raf = Join-Path $repoRoot "Fujify.Android\libs\arm64-v8a\libraw2raf_ffi.so"
    $x64Raw2Raf = Join-Path $repoRoot "Fujify.Android\libs\x86_64\libraw2raf_ffi.so"
    if (-not (Test-Path $arm64Raw2Raf) -or -not (Test-Path $x64Raw2Raf)) {
        Write-Host "Building raw2raf_ffi native libraries for Android (arm64-v8a and x86_64)..." -ForegroundColor Cyan
        $raw2rafDir = Join-Path $repoRoot "tools\Raw2Raf"
        $outputLibs = Join-Path $repoRoot "Fujify.Android\libs"
        Push-Location $raw2rafDir
        & cargo ndk -t arm64-v8a -t x86_64 -P 26 -o $outputLibs build --release
        Pop-Location
    }

    
    # Detect release upload keystore if not explicitly provided
    if (-not $KeystorePath) {
        $candidateKeystores = @(
            (Join-Path $repoRoot "fujifier-upload.keystore"),
            "$env:USERPROFILE\.android\fujifier-upload.keystore"
        )
        foreach ($k in $candidateKeystores) {
            if (Test-Path $k) {
                $KeystorePath = $k
                Write-Host "Using release upload keystore: $k" -ForegroundColor Green
                break
            }
        }
    }

    if (-not $KeystorePass) {
        $candidateKeyNotes = @(
            (Join-Path $repoRoot "keyandroid.txt")
        )
        foreach ($kn in $candidateKeyNotes) {
            if (Test-Path $kn) {
                $keyText = Get-Content $kn -Raw
                if ($keyText -match "Password:\s*([^\r\n]+)") {
                    $KeystorePass = $matches[1].Trim()
                    Write-Host "Loaded keystore password from local configuration." -ForegroundColor Green
                    break
                }
            }
        }
    }

    # Fail closed for release artifacts without an upload key. The keystore and
    # password are never printed; only the resulting signing state is.
    $hasReleaseKey = [bool]($KeystorePath -and (Test-Path $KeystorePath) -and $KeystorePass)
    if (-not $hasReleaseKey -and $Configuration -eq "Release" -and -not $AllowDebugSigning) {
        throw "Release Android artifacts require an upload keystore and password. Set KEYSTORE_PASSWORD (and optionally -KeystorePath), or pass -AllowDebugSigning to build clearly named -debug-signed artifacts for local testing only."
    }
    $signingSuffix = if ($hasReleaseKey) { "" } else { "-debug-signed" }
    if (-not $hasReleaseKey) {
        Write-Warning "No release upload key: Android artifacts will be DEBUG-SIGNED and named '$signingSuffix'. They cannot be published."
    }

    $globalVersionCode = [int](& (Join-Path $repoRoot "scripts/get-version.ps1") -Property AndroidVersionCode)
    $architectures = @(
        @{ Rid = "android-arm64"; Arch = "arm64" },
        @{ Rid = "android-x64"; Arch = "x64" }
    )
    foreach ($target in $architectures) {
        $rid = $target.Rid
        $archSuffix = $target.Arch
        $versionCode = $globalVersionCode

        # 2a. Build APK (for local device testing & direct download)
        Write-Host "`nBuilding APK for $rid (versionCode $versionCode)..." -ForegroundColor Cyan
        try {
            Invoke-AndroidBuild -Project $androidProj -BuildArgs @(
                "-c", $Configuration,
                "-r", $rid,
                "-p:AndroidPackageFormat=apk",
                "-p:ApplicationVersion=$versionCode"
            ) -UseReleaseKey $hasReleaseKey -KeystorePath $KeystorePath -KeystorePass $KeystorePass -KeyAlias $KeyAlias
            
            $signedApk = Get-ChildItem -Path (Join-Path $repoRoot "Fujify.Android\bin\$Configuration") -Filter "*Signed.apk" -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.FullName -like "*\$rid\*" } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if (-not $signedApk) {
                $signedApk = Get-ChildItem -Path (Join-Path $repoRoot "Fujify.Android\bin\$Configuration") -Filter "*.apk" -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.FullName -like "*\$rid\*" } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            }

            if ($signedApk) {
                $targetRelease = Join-Path $releaseDir "Fujifier-v$version-Android-$archSuffix$signingSuffix.apk"
                $targetDist = Join-Path $distDir "Fujifier-v$version-Android-$archSuffix$signingSuffix.apk"
                Copy-Item -Path $signedApk.FullName -Destination $targetRelease -Force
                Copy-Item -Path $signedApk.FullName -Destination $targetDist -Force
                Assert-ApkSignature -ApkPath $targetRelease -RequireReleaseKey $hasReleaseKey
                $sizeMb = [math]::Round($signedApk.Length / 1MB, 2)
                Write-Host "APK generated ($archSuffix): $targetRelease ($sizeMb MB)" -ForegroundColor Green
            } else {
                throw "The Android build produced no APK for $rid."
            }
        } catch {
            $err = $_.Exception.Message
            throw "Error building APK for ${rid}: $err"
        }

        # 2b. Build Android App Bundle (.aab) for Google Play Store Release
        Write-Host "`nBuilding Android App Bundle (AAB) for $rid (versionCode $versionCode)..." -ForegroundColor Cyan
        try {
            & $dotnet build $androidProj -c $Configuration -r $rid -p:AndroidPackageFormat=aab -p:ApplicationVersion=$versionCode
            if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

            # Locate the unsigned or signed AAB
            $rawAab = Get-ChildItem -Path (Join-Path $repoRoot "Fujify.Android\bin\$Configuration") -Filter "*.aab" -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.FullName -like "*\$rid\*" -and $_.Name -notlike "*Signed*" } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if (-not $rawAab) {
                $rawAab = Get-ChildItem -Path (Join-Path $repoRoot "Fujify.Android\bin\$Configuration") -Filter "*.aab" -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.FullName -like "*\$rid\*" } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            }

            if ($rawAab) {
                $targetReleaseAab = Join-Path $releaseDir "Fujifier-v$version-Android-$archSuffix$signingSuffix.aab"
                $targetDistAab = Join-Path $distDir "Fujifier-v$version-Android-$archSuffix$signingSuffix.aab"
                Copy-Item -Path $rawAab.FullName -Destination $targetReleaseAab -Force

                # Sign AAB with release upload key if available
                if ($hasReleaseKey) {
                    Write-Host "Signing AAB with release upload key ($KeystorePath)..." -ForegroundColor Yellow
                    Invoke-JarSigner -JarPath $targetReleaseAab -KeystorePath $KeystorePath -KeystorePass $KeystorePass -KeyAlias $KeyAlias -TsaUrl "http://timestamp.digicert.com"
                    Write-Host "[OK] AAB signed with release key '$KeyAlias'." -ForegroundColor Green
                } else {
                    Write-Warning "AAB is DEBUG-SIGNED (no release upload key). It cannot be uploaded to Google Play: $targetReleaseAab"
                }

                Copy-Item -Path $targetReleaseAab -Destination $targetDistAab -Force
                $sizeMb = [math]::Round((Get-Item $targetReleaseAab).Length / 1MB, 2)
                Write-Host "AAB bundle generated ($archSuffix): $targetReleaseAab ($sizeMb MB)" -ForegroundColor Green
            } else {
                throw "The Android build produced no AAB for $rid."
            }
        } catch {
            $err = $_.Exception.Message
            throw "Error building AAB for ${rid}: $err"
        }
    }

    # 2c. Assemble Universal Multi-Architecture AAB (both ARM64 & x86_64 in one bundle, versionCode 3)
    Write-Host "`nAssembling Universal Multi-Architecture Android App Bundle (AAB) with both ARM64 and x64 (versionCode $globalVersionCode)..." -ForegroundColor Cyan
    $arm64AabPath = Join-Path $releaseDir "Fujifier-v$version-Android-arm64$signingSuffix.aab"
    $x64AabPath = Join-Path $releaseDir "Fujifier-v$version-Android-x64$signingSuffix.aab"
    $universalAabPath = Join-Path $releaseDir "Fujifier-v$version-Android$signingSuffix.aab"
    $bundletoolJar = "C:\Program Files\dotnet\packs\Microsoft.Android.Sdk.Windows\36.1.2\tools\bundletool.jar"
    if (-not (Test-Path $bundletoolJar)) {
        $bundletoolJar = (Get-ChildItem -Path "C:\Program Files\dotnet\packs" -Filter "bundletool*.jar" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
    }

    if ((Test-Path $arm64AabPath) -and (Test-Path $x64AabPath) -and ($bundletoolJar -and (Test-Path $bundletoolJar))) {
        $tempCombine = Join-Path $repoRoot "obj\temp_bundle_combine"
        if (Test-Path $tempCombine) { Remove-Item -Path $tempCombine -Recurse -Force }
        New-Item -ItemType Directory -Path $tempCombine -Force | Out-Null

        Add-Type -AssemblyName System.IO.Compression.FileSystem

        # 1. Extract base and metadata from arm64 AAB
        [System.IO.Compression.ZipFile]::ExtractToDirectory($arm64AabPath, $tempCombine)
        $baseDir = Join-Path $tempCombine "base"
        $metadataDir = Join-Path $tempCombine "BUNDLE-METADATA"

        # 2. Extract x86_64 native libraries from x64 AAB
        $x64Zip = [System.IO.Compression.ZipFile]::OpenRead($x64AabPath)
        $x86TargetDir = Join-Path $baseDir "lib\x86_64"
        New-Item -ItemType Directory -Path $x86TargetDir -Force | Out-Null
        foreach ($entry in $x64Zip.Entries) {
            if ($entry.FullName.StartsWith("base/lib/x86_64/")) {
                $subFile = $entry.FullName.Substring("base/lib/x86_64/".Length)
                if ($subFile) {
                    $destPath = Join-Path $x86TargetDir $subFile
                    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destPath, $true)
                }
            }
        }
        $x64Zip.Dispose()

        # 3. Create module zip for bundletool (ensure forward slashes for Linux/Java zip format)
        $baseZip = Join-Path $tempCombine "base.zip"
        if (Test-Path $baseZip) { Remove-Item -Force $baseZip }
        $zipStream = [System.IO.File]::Open($baseZip, [System.IO.FileMode]::Create)
        $zipArchive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create)
        $allFiles = Get-ChildItem -Path $baseDir -Recurse -File
        foreach ($file in $allFiles) {
            $relPath = $file.FullName.Substring($baseDir.Length).TrimStart('\', '/').Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zipArchive, $file.FullName, $relPath) | Out-Null
        }
        $zipArchive.Dispose()
        $zipStream.Dispose()

        # 4. Prepare metadata flags for bundletool to include R8/ProGuard obfuscation maps
        $metadataArgs = @()
        if (Test-Path $metadataDir) {
            $metaFiles = Get-ChildItem -Path $metadataDir -Recurse -File
            foreach ($mf in $metaFiles) {
                $relMeta = $mf.FullName.Substring($metadataDir.Length).TrimStart('\', '/').Replace('\', '/')
                $metadataArgs += "--metadata-file=$relMeta`:$($mf.FullName)"
            }
        }

        # 5. Run bundletool build-bundle with metadata
        if ($metadataArgs.Count -gt 0) {
            & java -jar $bundletoolJar build-bundle --modules=$baseZip --output=$universalAabPath --overwrite @metadataArgs | Out-Null
        } else {
            & java -jar $bundletoolJar build-bundle --modules=$baseZip --output=$universalAabPath --overwrite | Out-Null
        }
        if ($LASTEXITCODE -ne 0) { throw "bundletool build-bundle failed with exit code $LASTEXITCODE" }

        # 6. Sign the universal AAB with release upload keystore
        if ($hasReleaseKey) {
            Write-Host "Signing Universal AAB with release upload key ($KeystorePath)..." -ForegroundColor Yellow
            Invoke-JarSigner -JarPath $universalAabPath -KeystorePath $KeystorePath -KeystorePass $KeystorePass -KeyAlias $KeyAlias -TsaUrl "http://timestamp.digicert.com"
            Write-Host "[OK] Universal AAB signed with release key '$KeyAlias'." -ForegroundColor Green
        } else {
            Write-Warning "Universal AAB is DEBUG-SIGNED (no release upload key). It cannot be uploaded to Google Play: $universalAabPath"
        }

        # 7. Copy to dist
        Copy-Item -Path $universalAabPath -Destination (Join-Path $distDir "Fujifier-v$version-Android$signingSuffix.aab") -Force
        $uniSizeMb = [math]::Round((Get-Item $universalAabPath).Length / 1MB, 2)
        Write-Host "Universal Multi-Architecture AAB generated: $universalAabPath ($uniSizeMb MB)" -ForegroundColor Green

        # Cleanup
        Remove-Item -Path $tempCombine -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        Write-Warning "Skipped the universal AAB: per-architecture AABs or bundletool are missing."
    }
} else {
    Write-Host "`n[2/4] Skipping Android build (-SkipAndroid specified)." -ForegroundColor DarkGray
}

# 3. Build iOS App & Package IPA
if (-not $SkipiOS) {
    Write-Host "`n[3/4] Building Fujifier for iOS & Packaging IPA ($Configuration)..." -ForegroundColor Yellow
    $iosProj = Join-Path $repoRoot "Fujify.iOS\Fujify.iOS.csproj"

    # GreyCard is the only editor engine; the static archive must be linked.
    $greycardIos = Join-Path $repoRoot "Fujify.iOS\Frameworks\libgreycard_ffi.a"
    if (-not (Test-Path $greycardIos)) {
        throw "GreyCard is the only editor engine, but $greycardIos is missing. Fetch the CI artifact with scripts/fetch-greycard-ci-artifacts.ps1."
    }
    
    try {
        & $dotnet build $iosProj -c $Configuration -r ios-arm64
        Write-Host "[OK] iOS project code compiled cleanly for ios-arm64." -ForegroundColor Green

        # Package IPA payload
        $ipaStaging = Join-Path $distDir "ipa_staging"
        if (Test-Path $ipaStaging) { Remove-Item -Recurse -Force $ipaStaging }
        $appDir = Join-Path $ipaStaging "Payload\Fujifier.app"
        New-Item -ItemType Directory -Force -Path $appDir | Out-Null

        $srcBin = Join-Path $repoRoot "Fujify.iOS\bin\$Configuration\net10.0-ios\ios-arm64"
        if (-not (Test-Path $srcBin)) {
            $srcBin = (Get-ChildItem -Path (Join-Path $repoRoot "Fujify.iOS\bin\$Configuration") -Filter "ios-arm64" -Directory -Recurse | Select-Object -First 1).FullName
        }
        Copy-Item -Path "$srcBin\*" -Destination $appDir -Recurse -Force

        # Ensure Info.plist & AppIcon are included
        Copy-Item -Path (Join-Path $repoRoot "Fujify.iOS\Info.plist") -Destination (Join-Path $appDir "Info.plist") -Force
        $iconSrc = Join-Path $repoRoot "Fujify.iOS\Resources\AppIcon.png"
        if (Test-Path $iconSrc) {
            Copy-Item -Path $iconSrc -Destination (Join-Path $appDir "AppIcon.png") -Force
        }

        # Remove all static library archives (.a) which trigger Sideloadly signing errors
        Get-ChildItem -Path $appDir -Filter "*.a" -Recurse | Remove-Item -Force

        $machoBinary = Join-Path $appDir "Fujify.iOS"
        if (-not (Test-Path $machoBinary)) {
            Write-Warning "Native Mach-O executable 'Fujify.iOS' is not present in the app bundle. Windows builds MSIL assemblies only and requires a Mac build host (or GitHub Actions macos runner) to produce an installable iOS IPA."
        }

        # No signing identity is supplied here, so the IPA is unsigned: the
        # name must never suggest a release artifact.
        $targetIpa = Join-Path $releaseDir "Fujifier-v$version-iOS-unsigned.ipa"
        if (Test-Path $targetIpa) { Remove-Item -Force $targetIpa }

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory($ipaStaging, $targetIpa, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        
        $ipaSizeMb = [math]::Round((Get-Item $targetIpa).Length / 1MB, 2)
        Write-Warning "IPA package is UNSIGNED (no signing identity configured); not a release artifact: $targetIpa ($ipaSizeMb MB)"
    } catch {
        Write-Host "iOS build/packaging error: $_" -ForegroundColor Red
    }
} else {
    Write-Host "`n[3/4] Skipping iOS build (-SkipiOS specified)." -ForegroundColor DarkGray
}

# 4. Summary
Write-Host "`n[4/4] Mobile Build Workflow Summary:" -ForegroundColor Yellow
Write-Host "Artifacts location: $releaseDir" -ForegroundColor Cyan
Get-ChildItem -Path $releaseDir | ForEach-Object {
    $itemMb = [math]::Round($_.Length / 1MB, 2)
    Write-Host "  - $($_.Name) ($itemMb MB)" -ForegroundColor White
}
Write-Host "`nMobile build script finished." -ForegroundColor Green
