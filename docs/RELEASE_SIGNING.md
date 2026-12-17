# Release signing (Android F-005, macOS F-007)

Owner decision: **Android debug-key signing (F-005) and ad-hoc macOS signing
(F-007) must be fixed before any public build.** This document records what is
implemented, which certificate/secret the owner still has to supply, and how to
configure it. No certificate, keystore or password is stored in this repository
(`.gitignore` covers `*.keystore`, `*.jks`, `*.p12`, `*.mobileprovision`,
`keyandroid.txt`).

## Current state

| Platform | Release signing | Without credentials | Owner-blocked |
|---|---|---|---|
| Android APK/AAB | Upload keystore via the standard .NET Android properties | APK is **debug-signed** and named `-debug-signed`; a tag build **fails closed** | Owner supplies the existing upload keystore as CI secrets |
| macOS `.app` | Developer ID Application + hardened runtime with JIT entitlements + notarization/stapling | App is **ad-hoc signed**; archive named `-adhoc`; a tag build **fails closed** | Owner must obtain an Apple Developer ID certificate, Team ID and notarization credentials |
| iOS IPA | Not implemented | **Unsigned**, named `-unsigned` | Owner decision (Apple distribution certificate + provisioning profile) |
| Windows installer/EXE | Not part of this change | Unsigned | Windows code-signing certificate (see `docs/UPDATE_TRUST.md` for the update trust anchor) |

## GitHub secrets

Repository: **Settings → Secrets and variables → Actions → New repository secret**
(or `gh secret set <NAME>`). The workflows do not print secret values, and
GitHub additionally masks them in logs.

| Secret | Required | Meaning |
|---|---|---|
| `ANDROID_KEYSTORE_BASE64` | Android release | Base64 of the upload keystore (`base64 -w 0 fujifier-upload.keystore`) |
| `ANDROID_KEYSTORE_PASSWORD` | Android release | Keystore password |
| `ANDROID_KEY_ALIAS` | Android release | Key alias inside the keystore (local scripts default to `fujifier`) |
| `ANDROID_KEY_PASSWORD` | Android release | Key password |
| `ANDROID_SIGNING_CERT_SHA256` | Android release (recommended) | SHA-256 fingerprint of the upload certificate; the APK signer must match it exactly |
| `APPLE_SIGNING_IDENTITY` | macOS release | e.g. `Developer ID Application: Your Name (TEAMID)` |
| `APPLE_NOTARY_PROFILE` | macOS release (preferred) | Keychain profile name created with `notarytool store-credentials` |
| `APPLE_ID` | macOS release (fallback) | Apple ID, used only when no notary profile is set |
| `APPLE_TEAM_ID` | macOS release (fallback) | Apple Team ID |
| `APPLE_APP_SPECIFIC_PASSWORD` | macOS release (fallback) | App-specific password |

The fallback Apple ID trio passes the password to `notarytool` in its local
process arguments; the keychain profile is preferred. A keychain profile has to
exist on the runner, so on GitHub-hosted runners the owner still has to decide
how to create it (or import the certificate/keychain). That is an owner-blocked
CI decision, not something this repository can do without the certificate.

## Artifact naming (fail-closed)

All artifacts use the `Fujifier-v<version>-…` prefix.

| Artifact | Signed release | Not signed |
|---|---|---|
| Android APK | `Fujifier-v<version>-Android-arm64.apk` | `…-Android-arm64-debug-signed.apk` |
| Android AAB | `Fujifier-v<version>-Android[-<arch>].aab` | `…-debug-signed.aab` |
| macOS (`package_macos.sh`) | `Fujifier-v<version>-macOS-AppleSilicon.zip` | `…-macOS-AppleSilicon-adhoc.zip` |
| macOS (`build_macos.ps1`, `package_multiplatform.ps1`) | (not produced) | `…-macOS-AppleSilicon-unsigned.zip`, `…-macOS-Intel-unsigned.zip` |
| iOS | (not implemented) | `Fujifier-v<version>-iOS-unsigned.ipa` |

Tag builds (`refs/tags/v*`) fail when the required Android or macOS credentials
are absent, regardless of whether the tag was reached by `push` or
`workflow_dispatch`. Non-tag builds continue with a loud warning and the
non-release names above. An APK that carries the Android debug key
(`CN=Android Debug`, `androiddebugkey`) is rejected whenever a release key was
requested; when `ANDROID_SIGNING_CERT_SHA256` is configured, the APK signer must
match that fingerprint too.

## Android setup (owner)

The upload key is self-generated and already exists on the owner machine; keep
a backup. Do not commit it. Example (run by the owner, never in CI):

```bash
keytool -genkeypair -v -keystore fujifier-upload.keystore \
  -alias fujifier -keyalg RSA -keysize 4096 -validity 10000
base64 -w 0 fujifier-upload.keystore > fujifier-upload.keystore.b64
gh secret set ANDROID_KEYSTORE_BASE64 < fujifier-upload.keystore.b64
gh secret set ANDROID_KEYSTORE_PASSWORD
gh secret set ANDROID_KEY_ALIAS --body fujifier
gh secret set ANDROID_KEY_PASSWORD
# optional but recommended: pin the certificate the APK must carry
keytool -list -v -keystore fujifier-upload.keystore -alias fujifier | grep SHA256
gh secret set ANDROID_SIGNING_CERT_SHA256
```

AABs are signed by `jarsigner` with the password passed through the environment
(`-storepass:env` / `-keypass:env`), never on the command line. APKs use the
standard `AndroidKeyStore` / `AndroidSigning*` MSBuild properties, also supplied
through the environment. The APK guard locates the newest `apksigner` across
`ANDROID_HOME`, `ANDROID_SDK_ROOT` and `%LOCALAPPDATA%\Android\Sdk`.

Local packaging:

```powershell
$env:KEYSTORE_PASSWORD = "…"
pwsh build_mobile.ps1 -KeystorePath C:\path\fujifier-upload.keystore
# local device testing only (artifacts are named -debug-signed):
pwsh build_mobile.ps1 -AllowDebugSigning
```

## Android GreyCard native library (release builds)

A release-tag APK must contain `lib/arm64-v8a/libgreycard_ffi.so`. The
`greycard-android` job in `.github/workflows/multiplatform.yml` builds and
verifies it on tags and manual dispatches only (normal pushes skip it), and the
APK job downloads the artifact into `Fujify.Android/libs/arm64-v8a/` before
packaging. The existing APK guard still fails a tag build when the library is
missing. See `docs/engine-swap/NATIVE_BUILD.md` for the manual dispatch command
and the expected duration.

## macOS setup (owner)

1. Enroll in the Apple Developer Program and create a **Developer ID
   Application** certificate (Xcode → Settings → Accounts → Manage
   Certificates, or developer.apple.com). Export it as `.p12`; never commit it.
2. Put the identity and certificate in the CI runner's keychain (self-hosted
   runner, or a future temporary-keychain import step that needs the `.p12` as a
   secret).
3. Create the notarization profile on the runner:

   ```bash
   xcrun notarytool store-credentials "fujifier-notary" \
     --apple-id "you@example.com" --team-id "TEAMID" --password "app-specific-password"
   ```

4. Set `APPLE_SIGNING_IDENTITY` and `APPLE_NOTARY_PROFILE` (or the Apple ID
   fallback trio) as repository secrets.

`package_macos.sh` then signs every nested Mach-O binary inside-out, signs the
main executable and the bundle with `--options runtime --timestamp
--entitlements scripts/macos/Fujifier.entitlements` (no `--deep`), submits a zip
with `notarytool submit --wait`, staples the ticket, and verifies with
`codesign --verify`, `stapler validate` and `spctl --assess`. Any failure aborts
the build; nothing is hidden with `|| true`.

The hardened runtime blocks JIT compilation, so the .NET (non-NativeAOT)
runtime needs `com.apple.security.cs.allow-jit` (and
`com.apple.security.cs.allow-unsigned-executable-memory` for CoreCLR's dynamic
code). The signing step verifies that the entitlement is present on the bundle
and on the main executable:

```bash
codesign -d --entitlements :- Fujifier.app
codesign -d --entitlements :- Fujifier.app/Contents/MacOS/Fujifier
```

Verify a produced app manually:

```bash
codesign --verify --strict --verbose=2 Fujifier.app
spctl --assess --type execute --verbose=2 Fujifier.app
xcrun stapler validate Fujifier.app
```

`build_macos.ps1` and `package_multiplatform.ps1` do not sign or notarize; their
macOS archives are named `-unsigned` and are not release artifacts.

## Remaining owner decisions

- **Which certificates to buy**: Apple Developer Program membership (required
  for macOS Developer ID + notarization) and optionally a Windows code-signing
  certificate. The Android upload key is free and self-generated.
- How the Apple certificate reaches CI (self-hosted runner vs. importing a
  `.p12` secret into a temporary keychain).
- Notarization authentication: keychain profile vs. Apple ID/app-specific
  password.
- iOS release signing approach (certificate, provisioning profile, TestFlight
  or App Store distribution) - the IPA stays clearly named `-unsigned` until
  then.
- Windows Authenticode signing and its publisher pin for update trust.

## Guards

`Fujify.Tests/SigningPolicyTests.cs` asserts the policy on the workflow and
scripts: no ad-hoc `-s -` on the release path, no `--deep`, no `|| true` around
signing, JIT entitlements on the signed macOS path, no keystore password on a
PowerShell command line, debug/unsigned artifacts named as such, tag builds
failing closed, artifact uploads failing when empty, and iOS artifacts never
claiming to be signed releases. These guards parse text only; they never sign
or inspect a certificate.
