# Update and installer trust

Fujifier updates fail closed. The updater downloads an installer only when the
own-domain manifest provides a SHA-256 digest for it, and it launches an
installer only when the downloaded bytes still match that digest **and** the
platform signature is valid **and** the signer matches a pin compiled into the
build. Until the owner provisions the signing identities and the hosted
manifest, no installer can be launched automatically.

## Trust model

1. **Manifest source.** Release metadata comes only from
   `https://fujifier.cc/updates/latest.json`
   (`UpdateTrustPolicy.ManifestUrl`). The host is pinned to `fujifier.cc`;
   redirects are followed manually, one hop at a time, and every hop is checked
   against the pin before it is contacted. The response's effective URI is
   checked too. Only HTTPS on the default port without embedded credentials is
   accepted, and the body is capped at 64 KiB.
2. **Manifest contents.** The parser rejects an unsupported schema, a version
   that does not match its tag, a missing/unsafe/duplicate asset name, a URL that
   is not HTTPS on an allowed host, a missing or malformed SHA-256 digest, an
   empty asset list, or an asset outside the 2 GiB limit. There is no fallback to
   GitHub release metadata.
3. **Download.** `DownloadUpdateAsync` refuses an asset without a digest,
   confines the URL to the allowed HTTPS hosts, caps the stream at the manifest
   size, hashes while writing, and compares both the byte count and the SHA-256
   digest. Each download goes into a fresh random directory under
   `%TEMP%/Fujifier_Updates`; directories older than 24 hours are removed at
   startup.
4. **Launch.** Immediately before launch the file is hashed again (TOCTOU
   check) and the platform signature is verified:
   - **Windows:** `WinVerifyTrust` (Authenticode signature and certificate
     chain, revocation checked) and then the signer certificate's SHA-256 DER
     hash must match `UpdateTrustPolicy.WindowsPublisherCertificateSha256`.
     Only `.exe`/`.msi` files are launchable. No pin means no launch.
   - **macOS:** `codesign --verify --deep --strict`, `spctl --assess`, and
     `xcrun stapler validate`, then the Apple Team ID must match
     `UpdateTrustPolicy.MacTeamIds`. Archives are not verified in place and are
     never opened automatically. No pin means no launch.
   - **Linux:** never auto-launches; the download folder is revealed instead.
5. **UI.** The update dialog shows the verification state. When the installer
   is not launched, the application stays open and offers **Open Download
   Folder** and **View Release Page** instead of exiting.

## Manifest format

```json
{
  "schema": 1,
  "tag": "v3.0.0",
  "version": "3.0.0",
  "title": "Fujifier 3.0.0",
  "release_notes": "Short markdown notes shown in the update dialog.",
  "release_url": "https://fujifier.cc/releases/v3.0.0",
  "published_at": "2026-12-17T04:00:00.0000000Z",
  "assets": [
    {
      "name": "Fujifier-3.0.0-Setup.exe",
      "url": "https://fujifier.cc/updates/Fujifier-3.0.0-Setup.exe",
      "size": 48234496,
      "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
      "content_type": "application/vnd.microsoft.portable-executable"
    }
  ]
}
```

- `schema` must be `1`.
- `tag` and `version` must parse to the same version.
- `release_url` must be HTTPS on `fujifier.cc` or `github.com`.
- Asset `url` must be HTTPS on `fujifier.cc`, `github.com`,
  `objects.githubusercontent.com` or `release-assets.githubusercontent.com`.
- `sha256` is 64 hex characters (the `sha256:` prefix is also accepted).
- Asset names must be unique (case-insensitive) and safe single path segments.

## Generating a manifest

`scripts/generate-update-manifest.ps1` hashes local release artifacts and emits
the JSON; it never uploads or signs anything. Invoke it with `&` (the call
operator) rather than `pwsh`: the `-Files` parameter takes an array, and a child
`pwsh` process would flatten the array into separate positional arguments.

```powershell
pwsh scripts/generate-update-manifest.ps1 `
    -Tag v3.0.0 `
    -ReleaseUrl https://fujifier.cc/releases/v3.0.0 `
    -Files ./publish/Fujifier-3.0.0-Setup.exe, ./publish/Fujifier-3.0.0-macOS.zip `
    -BaseUrl https://fujifier.cc/updates/ `
    -NotesFile ./release-notes.md `
    -OutputPath ./latest.json
```

## Owner-blocked configuration

The following are real trust anchors and must not be invented or guessed:

- **Hosted manifest path.** `UpdateTrustPolicy.ManifestUrl` points at the
  intended location; the file is not deployed yet.
- **Windows publisher pin.** `UpdateTrustPolicy.WindowsPublisherCertificateSha256`
  is empty. It must contain the SHA-256 of the DER certificate used to
  Authenticode-sign the installer. Empty means never launch.
- **macOS notarization identity.** `UpdateTrustPolicy.MacTeamIds` is empty. It
  must contain the Apple Developer Team ID. Empty means never launch.

The constants live in
[`Fujify/Services/UpdateTrustPolicy.cs`](../Fujify/Services/UpdateTrustPolicy.cs).
Tests inject their own pins through `InstallerTrustPolicy`, so the decision
logic is covered without any real certificate.
