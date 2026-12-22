#!/bin/bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PUBLISH_DIR="$REPO_ROOT/publish"
DIST_DIR="$REPO_ROOT/dist"
RELEASE_DIR="$REPO_ROOT/release"
ENTITLEMENTS_FILE="$REPO_ROOT/scripts/macos/Fujifier.entitlements"

# Directory.Build.props is the single version source; reuse the shared helper
# instead of a second dotnet-msbuild query. A Mac without PowerShell falls back
# to reading the same property.
VERSION=""
if command -v pwsh >/dev/null 2>&1; then
    if ! VERSION="$(pwsh -NoProfile -File "$REPO_ROOT/scripts/get-version.ps1" | tr -d '[:space:]')"; then
        VERSION=""
    fi
fi
if [ -z "$VERSION" ]; then
    VERSION_LINE=""
    if ! VERSION_LINE="$(grep -m1 '<Version>' "$REPO_ROOT/Directory.Build.props")"; then
        VERSION_LINE=""
    fi
    VERSION="$(printf '%s\n' "$VERSION_LINE" | sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' | tr -d '[:space:]')"
    if [ -z "$VERSION" ]; then
        echo "Could not read Version from Directory.Build.props." >&2
        exit 1
    fi
fi
echo "=== Fujifier version: $VERSION ==="

mkdir -p "$DIST_DIR" "$RELEASE_DIR" "$PUBLISH_DIR"

# ---------------------------------------------------------------------------
# Signing & notarization configuration. Credentials come only from the
# environment (CI secrets or the owner's shell); nothing is stored in the
# repository. Without them the app is ad-hoc signed for local use and the
# archive is named "-adhoc" so it can never be mistaken for a release. A tag
# build fails closed. See docs/RELEASE_SIGNING.md.
# ---------------------------------------------------------------------------
SIGNING_IDENTITY="${APPLE_SIGNING_IDENTITY:-}"
NOTARY_PROFILE="${APPLE_NOTARY_PROFILE:-}"
NOTARY_APPLE_ID="${APPLE_ID:-}"
NOTARY_TEAM_ID="${APPLE_TEAM_ID:-}"
NOTARY_PASSWORD="${APPLE_APP_SPECIFIC_PASSWORD:-}"

IS_RELEASE="false"
if [ "${FUJIFY_RELEASE:-0}" = "1" ] || [[ "${GITHUB_REF:-}" == refs/tags/v* ]]; then
    IS_RELEASE="true"
fi

CAN_NOTARIZE="false"
if [ -n "$NOTARY_PROFILE" ]; then
    CAN_NOTARIZE="true"
elif [ -n "$NOTARY_APPLE_ID" ] && [ -n "$NOTARY_TEAM_ID" ] && [ -n "$NOTARY_PASSWORD" ]; then
    CAN_NOTARIZE="true"
fi

SIGNING_MODE="adhoc"
if [ -n "$SIGNING_IDENTITY" ] && [ "$CAN_NOTARIZE" = "true" ]; then
    SIGNING_MODE="developer-id"
fi

if [ "$IS_RELEASE" = "true" ] && [ "$SIGNING_MODE" != "developer-id" ]; then
    echo "Refusing to build a release artifact without Developer ID signing and notarization." >&2
    echo "Set APPLE_SIGNING_IDENTITY plus APPLE_NOTARY_PROFILE (or APPLE_ID, APPLE_TEAM_ID and APPLE_APP_SPECIFIC_PASSWORD)." >&2
    echo "See docs/RELEASE_SIGNING.md; certificates are owner-supplied and never committed." >&2
    exit 1
fi

echo "$SIGNING_MODE" > "$DIST_DIR/macos-signing-mode.txt"
if [ "$SIGNING_MODE" = "developer-id" ]; then
    echo "=== macOS signing: Developer ID ($SIGNING_IDENTITY) + notarization ==="
else
    echo "=== macOS signing: ad-hoc only; archives will be named -adhoc ===" >&2
    if [ -n "$SIGNING_IDENTITY" ] || [ "$CAN_NOTARIZE" = "true" ]; then
        echo "Incomplete signing credentials: both an identity and notarization credentials are required." >&2
    fi
fi

# 1. Build native dnglab_ffi for both aarch64 and x86_64
echo "=== Building native dnglab_ffi dylib for macOS ==="
cd "$REPO_ROOT/native/dnglab_ffi"
rustup target add aarch64-apple-darwin x86_64-apple-darwin || true

echo "Building dnglab_ffi for aarch64-apple-darwin (Apple Silicon)..."
cargo build --release --target aarch64-apple-darwin

echo "Building dnglab_ffi for x86_64-apple-darwin (Intel)..."
cargo build --release --target x86_64-apple-darwin

UNIVERSAL_DIR="$REPO_ROOT/dist/native-macos"
mkdir -p "$UNIVERSAL_DIR"

lipo -create -output "$UNIVERSAL_DIR/libdnglab_ffi.dylib" \
  target/aarch64-apple-darwin/release/libdnglab_ffi.dylib \
  target/x86_64-apple-darwin/release/libdnglab_ffi.dylib

echo "Universal dnglab_ffi dylib created successfully:"
file "$UNIVERSAL_DIR/libdnglab_ffi.dylib"

cd "$REPO_ROOT"

# 1b. Build native raw2raf for both aarch64 and x86_64
echo "=== Building native raw2raf dylib & binary for macOS ==="
if [ ! -f "$REPO_ROOT/tools/Raw2Raf/Cargo.toml" ]; then
    echo "tools/Raw2Raf/Cargo.toml not found. Cloning Raw2Raf repository..."
    if [ -d "$REPO_ROOT/tools/Raw2Raf/target" ]; then
        mv "$REPO_ROOT/tools/Raw2Raf/target" /tmp/raw2raf_target_mac_cache
    fi
    rm -rf "$REPO_ROOT/tools/Raw2Raf"
    mkdir -p "$REPO_ROOT/tools"
    git clone --depth 1 https://github.com/ip-web/Raw2Raf.git "$REPO_ROOT/tools/Raw2Raf" || true
    if [ -d "/tmp/raw2raf_target_mac_cache" ]; then
        mkdir -p "$REPO_ROOT/tools/Raw2Raf/target"
        mv /tmp/raw2raf_target_mac_cache/* "$REPO_ROOT/tools/Raw2Raf/target/" 2>/dev/null || true
        rm -rf /tmp/raw2raf_target_mac_cache
    fi
fi
if [ -d "$REPO_ROOT/tools/Raw2Raf" ]; then
    cd "$REPO_ROOT/tools/Raw2Raf"
    echo "Building raw2raf for aarch64-apple-darwin..."
    cargo build --release --target aarch64-apple-darwin || true
    echo "Building raw2raf for x86_64-apple-darwin..."
    cargo build --release --target x86_64-apple-darwin || true

    if [ -f "target/aarch64-apple-darwin/release/libraw2raf_ffi.dylib" ] && [ -f "target/x86_64-apple-darwin/release/libraw2raf_ffi.dylib" ]; then
        lipo -create -output "$UNIVERSAL_DIR/libraw2raf_ffi.dylib" \
          target/aarch64-apple-darwin/release/libraw2raf_ffi.dylib \
          target/x86_64-apple-darwin/release/libraw2raf_ffi.dylib || true
    fi

    if [ -f "target/aarch64-apple-darwin/release/raw2raf" ] && [ -f "target/x86_64-apple-darwin/release/raw2raf" ]; then
        lipo -create -output "$UNIVERSAL_DIR/raw2raf" \
          target/aarch64-apple-darwin/release/raw2raf \
          target/x86_64-apple-darwin/release/raw2raf || true
        chmod +x "$UNIVERSAL_DIR/raw2raf" || true
    fi
    cd "$REPO_ROOT"
fi

# Copy universal dylib to project libs so dotnet publish includes it
mkdir -p "$REPO_ROOT/Fujify/libs"
cp "$UNIVERSAL_DIR/libdnglab_ffi.dylib" "$REPO_ROOT/Fujify/libs/libdnglab_ffi.dylib"
if [ -f "$UNIVERSAL_DIR/libraw2raf_ffi.dylib" ]; then
    cp "$UNIVERSAL_DIR/libraw2raf_ffi.dylib" "$REPO_ROOT/Fujify/libs/libraw2raf_ffi.dylib"
fi

# 2. Publish .NET projects
echo "=== Publishing .NET for osx-arm64 ==="
dotnet publish Fujify/Fujify.csproj -c Release -f net11.0 -r osx-arm64 --self-contained true -o "$PUBLISH_DIR/osx-arm64"

echo "=== Publishing .NET for osx-x64 ==="
dotnet publish Fujify/Fujify.csproj -c Release -f net11.0 -r osx-x64 --self-contained true -o "$PUBLISH_DIR/osx-x64"

for RID in osx-arm64 osx-x64; do
    GREYCARD="$PUBLISH_DIR/$RID/libs/$RID/libgreycard_ffi.dylib"
    if [ ! -f "$GREYCARD" ]; then
        echo "GreyCard is the only editor engine, but $GREYCARD is missing." >&2
        echo "Fetch the CI artifact with scripts/fetch-greycard-ci-artifacts.ps1 or build native/greycard_ffi for $RID." >&2
        exit 1
    fi
done

# Sign every nested code file first, then the main executable and the bundle.
# --deep is deliberately avoided: it signs in the wrong order and hides
# missing nested signatures. A .NET app keeps its managed assemblies beside
# the apphost in Contents/MacOS, and the bundle signer requires every one of
# those files to carry a signature (not only the Mach-O binaries).
sign_nested_code() {
    local APP_DIR="$1"
    local IDENTITY="$2"
    # package_app always writes CFBundleExecutable=Fujifier.
    local MAIN_EXECUTABLE="$APP_DIR/Contents/MacOS/Fujifier"
    local BINARY
    local FILE_TYPE
    while IFS= read -r -d '' BINARY; do
        if [ "$BINARY" = "$MAIN_EXECUTABLE" ]; then
            continue
        fi
        FILE_TYPE="$(file -b "$BINARY")"
        if [[ "$BINARY" == "$APP_DIR/Contents/MacOS/"* ]] || [[ "$FILE_TYPE" == *Mach-O* ]]; then
            codesign --force --options runtime --timestamp --sign "$IDENTITY" "$BINARY"
        fi
    done < <(find "$APP_DIR/Contents" -type f -print0)
    codesign --force --options runtime --timestamp --entitlements "$ENTITLEMENTS_FILE" --sign "$IDENTITY" "$MAIN_EXECUTABLE"
}

sign_and_notarize() {
    local APP_DIR="$1"
    local APP_NAME="$2"
    local NOTARIZE_ZIP="$DIST_DIR/$APP_NAME-notarize.zip"
    local NOTARY_OUTPUT
    local ENTITLEMENTS_OUTPUT
    local TARGET

    if [ ! -f "$ENTITLEMENTS_FILE" ]; then
        echo "Missing entitlements file: $ENTITLEMENTS_FILE" >&2
        exit 1
    fi
    sign_nested_code "$APP_DIR" "$SIGNING_IDENTITY"
    codesign --force --options runtime --timestamp --entitlements "$ENTITLEMENTS_FILE" --sign "$SIGNING_IDENTITY" "$APP_DIR"
    codesign --verify --strict --verbose=2 "$APP_DIR"

    # The hardened runtime plus a JITting .NET runtime requires allow-jit.
    for TARGET in "$APP_DIR" "$APP_DIR/Contents/MacOS/Fujifier"; do
        ENTITLEMENTS_OUTPUT=""
        if ! ENTITLEMENTS_OUTPUT="$(codesign -d --entitlements :- "$TARGET" 2>/dev/null)"; then
            echo "Could not read the code signature entitlements from $TARGET." >&2
            exit 1
        fi
        if ! printf '%s' "$ENTITLEMENTS_OUTPUT" | grep -q "com.apple.security.cs.allow-jit"; then
            echo "The signed code at $TARGET is missing com.apple.security.cs.allow-jit." >&2
            exit 1
        fi
    done

    rm -f "$NOTARIZE_ZIP"
    ( cd "$DIST_DIR" && ditto -c -k --keepParent "$APP_NAME.app" "$NOTARIZE_ZIP" )

    if [ -n "$NOTARY_PROFILE" ]; then
        if ! NOTARY_OUTPUT="$(xcrun notarytool submit "$NOTARIZE_ZIP" --keychain-profile "$NOTARY_PROFILE" --wait 2>&1)"; then
            printf '%s\n' "$NOTARY_OUTPUT" >&2
            echo "Notarization submission failed for $APP_NAME." >&2
            exit 1
        fi
    else
        if ! NOTARY_OUTPUT="$(xcrun notarytool submit "$NOTARIZE_ZIP" --apple-id "$NOTARY_APPLE_ID" --team-id "$NOTARY_TEAM_ID" --password "$NOTARY_PASSWORD" --wait 2>&1)"; then
            printf '%s\n' "$NOTARY_OUTPUT" >&2
            echo "Notarization submission failed for $APP_NAME." >&2
            exit 1
        fi
    fi
    printf '%s\n' "$NOTARY_OUTPUT"
    if ! printf '%s\n' "$NOTARY_OUTPUT" | grep -q "status: Accepted"; then
        echo "Notarization was not accepted for $APP_NAME (expected status: Accepted)." >&2
        exit 1
    fi
    rm -f "$NOTARIZE_ZIP"

    xcrun stapler staple "$APP_DIR"
    xcrun stapler validate "$APP_DIR"
    codesign --verify --strict --verbose=2 "$APP_DIR"
    spctl --assess --type execute --verbose=2 "$APP_DIR"
}

sign_adhoc() {
    local APP_DIR="$1"
    local MAIN_EXECUTABLE="$APP_DIR/Contents/MacOS/Fujifier"
    local BINARY
    local FILE_TYPE
    while IFS= read -r -d '' BINARY; do
        if [ "$BINARY" = "$MAIN_EXECUTABLE" ]; then
            continue
        fi
        FILE_TYPE="$(file -b "$BINARY")"
        if [[ "$BINARY" == "$APP_DIR/Contents/MacOS/"* ]] || [[ "$FILE_TYPE" == *Mach-O* ]]; then
            codesign --force --sign - "$BINARY"
        fi
    done < <(find "$APP_DIR/Contents" -type f -print0)
    codesign --force --sign - "$MAIN_EXECUTABLE"
    codesign --force --sign - "$APP_DIR"
    codesign --verify --strict --verbose=2 "$APP_DIR"
}

# 3. Helper function to create .app bundle
package_app() {
    local APP_NAME="$1"
    local RID="$2"
    local ARCH_NAME="$3"
    local APP_DIR="$DIST_DIR/$APP_NAME.app"

    echo "=== Packaging $APP_NAME.app ($ARCH_NAME) ==="
    rm -rf "$APP_DIR"
    mkdir -p "$APP_DIR/Contents/MacOS/libs"
    mkdir -p "$APP_DIR/Contents/Resources"
    mkdir -p "$APP_DIR/Contents/Frameworks"

    # Copy published files
    cp -R "$PUBLISH_DIR/$RID/"* "$APP_DIR/Contents/MacOS/"

    # Copy native dylib to standard probing locations
    cp "$UNIVERSAL_DIR/libdnglab_ffi.dylib" "$APP_DIR/Contents/MacOS/libdnglab_ffi.dylib"
    cp "$UNIVERSAL_DIR/libdnglab_ffi.dylib" "$APP_DIR/Contents/MacOS/libs/libdnglab_ffi.dylib"
    cp "$UNIVERSAL_DIR/libdnglab_ffi.dylib" "$APP_DIR/Contents/Frameworks/libdnglab_ffi.dylib"

    if [ -f "$UNIVERSAL_DIR/libraw2raf_ffi.dylib" ]; then
        cp "$UNIVERSAL_DIR/libraw2raf_ffi.dylib" "$APP_DIR/Contents/MacOS/libraw2raf_ffi.dylib"
        cp "$UNIVERSAL_DIR/libraw2raf_ffi.dylib" "$APP_DIR/Contents/MacOS/libs/libraw2raf_ffi.dylib"
        cp "$UNIVERSAL_DIR/libraw2raf_ffi.dylib" "$APP_DIR/Contents/Frameworks/libraw2raf_ffi.dylib"
    fi
    if [ -f "$UNIVERSAL_DIR/raw2raf" ]; then
        cp "$UNIVERSAL_DIR/raw2raf" "$APP_DIR/Contents/MacOS/libs/raw2raf"
        chmod +x "$APP_DIR/Contents/MacOS/libs/raw2raf" || true
    fi

    # Cleanup Windows DLLs and Linux files
    rm -f "$APP_DIR/Contents/MacOS/libs/dnglab_ffi.dll"
    rm -f "$APP_DIR/Contents/MacOS/libs/raw2raf_ffi.dll"
    rm -f "$APP_DIR/Contents/MacOS/libs/raw2raf.exe"
    rm -rf "$APP_DIR/Contents/MacOS/libs/linux-x64"
    rm -rf "$APP_DIR/Contents/MacOS/libs/win-x64"

    # dnglab CLI fallback if present
    if [ "$RID" = "osx-arm64" ]; then
        if [ -f "$REPO_ROOT/Fujify/libs/osx-arm64/dnglab" ]; then
            cp "$REPO_ROOT/Fujify/libs/osx-arm64/dnglab" "$APP_DIR/Contents/MacOS/libs/dnglab"
            cp "$REPO_ROOT/Fujify/libs/osx-arm64/dnglab" "$APP_DIR/Contents/MacOS/dnglab"
            chmod +x "$APP_DIR/Contents/MacOS/libs/dnglab" "$APP_DIR/Contents/MacOS/dnglab"
        fi
    fi

    # Create exiftool launcher script
    cat << 'EOF' > "$APP_DIR/Contents/MacOS/libs/exiftool"
#!/bin/sh
if command -v exiftool >/dev/null 2>&1; then
    exec exiftool "$@"
fi
if [ -x /opt/homebrew/bin/exiftool ]; then
    exec /opt/homebrew/bin/exiftool "$@"
fi
if [ -x /usr/local/bin/exiftool ]; then
    exec /usr/local/bin/exiftool "$@"
fi
if [ -x /usr/bin/exiftool ]; then
    exec /usr/bin/exiftool "$@"
fi
if [ -x /opt/local/bin/exiftool ]; then
    exec /opt/local/bin/exiftool "$@"
fi
exec exiftool "$@"
EOF
    chmod +x "$APP_DIR/Contents/MacOS/libs/exiftool"
    cp "$APP_DIR/Contents/MacOS/libs/exiftool" "$APP_DIR/Contents/MacOS/exiftool"

    # Info.plist
    cat << 'EOF' > "$APP_DIR/Contents/Info.plist"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>
    <string>Fujifier</string>
    <key>CFBundleDisplayName</key>
    <string>Fujifier</string>
    <key>CFBundleIdentifier</key>
    <string>dev.ipweb.fujifier</string>
    <key>CFBundleVersion</key>
    <string>__VERSION__</string>
    <key>CFBundleShortVersionString</key>
    <string>__VERSION__</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleSignature</key>
    <string>????</string>
    <key>CFBundleExecutable</key>
    <string>Fujifier</string>
    <key>CFBundleIconFile</key>
    <string>logo.icns</string>
    <key>NSHighResolutionCapable</key>
    <true/>
    <key>LSMinimumSystemVersion</key>
    <string>12.0</string>
    <key>CFBundleDocumentTypes</key>
    <array>
        <dict>
            <key>CFBundleTypeName</key>
            <string>Camera RAW Image</string>
            <key>CFBundleTypeRole</key>
            <string>Viewer</string>
            <key>LSHandlerRank</key>
            <string>Alternate</string>
            <key>LSItemContentTypes</key>
            <array>
                <string>public.camera-raw-image</string>
                <string>com.adobe.raw-image</string>
            </array>
            <key>CFBundleTypeExtensions</key>
            <array>
                <string>arw</string>
                <string>cr2</string>
                <string>cr3</string>
                <string>crw</string>
                <string>dng</string>
                <string>nef</string>
                <string>nrw</string>
                <string>orf</string>
                <string>raf</string>
                <string>rw2</string>
                <string>pef</string>
                <string>srw</string>
                <string>srf</string>
                <string>sr2</string>
                <string>3fr</string>
                <string>erf</string>
                <string>kdc</string>
                <string>dcs</string>
                <string>dcr</string>
                <string>iiq</string>
                <string>mos</string>
                <string>mef</string>
                <string>mrw</string>
            </array>
        </dict>
    </array>
</dict>
</plist>
EOF
    sed -i '' "s/__VERSION__/$VERSION/g" "$APP_DIR/Contents/Info.plist"

    # Copy Icons
    cp "$REPO_ROOT/Fujify/Assets/images/logo.icns" "$APP_DIR/Contents/Resources/logo.icns"
    cp "$REPO_ROOT/Fujify/Assets/images/logo.ico" "$APP_DIR/Contents/Resources/logo.ico"
    cp "$REPO_ROOT/Fujify/Assets/images/logoXL.png" "$APP_DIR/Contents/Resources/logo.png"
    cp "$REPO_ROOT/Fujify/Assets/images/logos.png" "$APP_DIR/Contents/Resources/logos.png"

    # Copy Quick Actions
    if [ -d "$REPO_ROOT/Fujify/Assets/QuickActions" ]; then
        mkdir -p "$APP_DIR/Contents/Resources/QuickActions"
        cp -R "$REPO_ROOT/Fujify/Assets/QuickActions/"* "$APP_DIR/Contents/Resources/QuickActions/"
    elif [ -d "$REPO_ROOT/build_assets/mac/QuickActions" ]; then
        mkdir -p "$APP_DIR/Contents/Resources/QuickActions"
        cp -R "$REPO_ROOT/build_assets/mac/QuickActions/"* "$APP_DIR/Contents/Resources/QuickActions/"
    fi

    # Set execute bits on main executable, dylibs, and helper scripts
    chmod +x "$APP_DIR/Contents/MacOS/Fujifier" || true
    chmod +x "$APP_DIR/Contents/MacOS/libs/exiftool" || true
    chmod +x "$APP_DIR/Contents/MacOS/exiftool" || true
    chmod +x "$APP_DIR/Contents/Frameworks/"*.dylib || true
    chmod -R u+w,a+rx "$APP_DIR/Contents/MacOS" || true

    # Sync folders and browsers can attach Finder metadata that codesign
    # rejects. Clear it on the unfinished bundle only.
    xattr -cr "$APP_DIR"

    # Sign before archiving: Developer ID + notarization when credentials are
    # configured, otherwise ad-hoc for local use only (archive named -adhoc).
    if [ "$SIGNING_MODE" = "developer-id" ]; then
        sign_and_notarize "$APP_DIR" "$APP_NAME"
    else
        sign_adhoc "$APP_DIR"
    fi

    # Create Zip
    local ARTIFACT_SUFFIX=""
    if [ "$SIGNING_MODE" != "developer-id" ]; then
        ARTIFACT_SUFFIX="-adhoc"
    fi
    local ZIP_PATH="$RELEASE_DIR/Fujifier-v$VERSION-macOS-$ARCH_NAME$ARTIFACT_SUFFIX.zip"
    rm -f "$ZIP_PATH"
    (cd "$DIST_DIR" && zip -r -y "$ZIP_PATH" "$APP_NAME.app")
    echo "Created Archive: $ZIP_PATH"
}

# 4. Package Apple Silicon and Intel
package_app "Fujifier" "osx-arm64" "AppleSilicon"
package_app "Fujifier-Intel" "osx-x64" "Intel"

echo "=== macOS Packaging Complete! ==="
ls -lh "$RELEASE_DIR"
