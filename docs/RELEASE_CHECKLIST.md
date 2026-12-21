# Release checklist

Use with `docs/RELEASE_SIGNING.md` (signing, secrets, artifact naming) and
`docs/engine-swap/TESTING.md` (test gates and the Apple hardware section). The
version comes from `Fujify/Fujify.csproj`; do not bump it on a feature branch.

## Before the build

- [ ] `Fujify/Fujify.csproj` has the intended version (2.2.1 released; v3 in
      development).
- [ ] The branch is merged to `master` and the tree is clean (`git status`).
- [ ] `pwsh scripts/run-tests-batched.ps1 -All` is green locally, or the
      `multiplatform.yml` test job is green.
- [ ] Both workflows parse:
      `python -c "import yaml,glob; [yaml.safe_load(open(f, encoding='utf-8')) for f in glob.glob('.github/workflows/*.yml')]"`
- [ ] The last `multiplatform.yml` and `greycard-ffi-platforms.yml` runs on
      `master` are green. The `heads-*` jobs of `greycard-ffi-platforms.yml` are
      optional (`continue-on-error`): inspect their logs instead of assuming
      they passed. The native self-test steps in `multiplatform.yml` are
      required.
- [ ] Natives for every shipped RID are in `Fujify/libs/<RID>` or are built by
      CI (`docs/engine-swap/NATIVE_BUILD.md`).
- [ ] `presets/lightroom/*.xmp` and the other released assets are unchanged
      unless the release intends to change them.

## Build and artifacts

- [ ] Tag `v<version>` and let `multiplatform.yml` run on it. A tag build fails
      closed when the required signing credentials are missing.
- [ ] Windows: `fujify-desktop-builds` contains `win-x64` and `win-arm64`, and
      both logs show
      `FUJIFY_SELFTEST abi=10 fingerprint=<FINGERPRINT.txt> engine=GreyCard`.
- [ ] Linux: `fujify-linux-build` is uploaded and its self-test line matches the
      fingerprint.
- [ ] macOS: the archive is signed and notarized, or explicitly named
      `-adhoc`/`-unsigned` (`docs/RELEASE_SIGNING.md`).
- [ ] Android: the APK/AAB is signed with the upload key, or clearly named
      `-debug-signed`, and a release tag contains
      `lib/arm64-v8a/libgreycard_ffi.so`.
- [ ] iOS: the IPA is named `-unsigned` until iOS signing is implemented.
- [ ] Artifact names match the naming table in `docs/RELEASE_SIGNING.md`.

## Changed screens (manual spot check)

Screens changed by the library-viewer/mobile-settings batch; see
`docs/LIBRARY_VIEWER_AND_MOBILE_SETTINGS.md`.

- [ ] Camera gallery button opens the Library at the camera capture folder, the
      newest capture is visible, and Back returns to the camera.
- [ ] Library viewer: swipe, arrow keys, pinch zoom, double-tap fit/100%, info
      sheet, delete confirmation, share where supported.
- [ ] A large capture/catalog folder stays responsive while scrolling (lazy
      thumbnails, bounded memory).
- [ ] Mobile Settings: section list, open a section, Back returns to the list,
      Back again closes Settings, safe area on a notched device.
- [ ] Film recipe mode on mobile shows a single film panel and a single tone
      panel.
- [ ] Dynamic range shows exactly DR100/DR200/DR400 and an old recipe with an
      intermediate value loads as the nearest step.
- [ ] About is reachable only from Settings (desktop and mobile), and Back from
      About returns to Settings.
- [ ] Camera histogram toggle: overlay visible, preview still smooth, hidden
      when the GL viewfinder has no managed frames.

## Apple hardware (not covered by CI)

None of these can run on GitHub-hosted runners; a Mac with a trackpad and an
iPhone are required. Full detail: `docs/engine-swap/TESTING.md`, "Unverified on
Apple hardware".

- [ ] Metal adapter up on macOS: open a RAW; capsule
      `GPU: <adapter> · Metal · ...` and host log
      `viewport memory budget <N> MiB from host-statistics`.
- [ ] Metal adapter up on iOS: the capsule shows Metal and the budget line says
      `from os-proc-available`.
- [ ] `os_proc_available_memory()` returns a sane value on device: the budget
      `N` is greater than 0 and below the device RAM, with no `from system`
      fallback.
- [ ] Real trackpad magnify delivery: a two-finger pinch zooms focally with one
      settle and no double zoom.
- [ ] Pinch plus two-finger scroll does not double-zoom.
- [ ] A 60 MP RAW opens on iOS without a memory kill.

## Signing and publish

- [ ] The Android keystore secrets and the Apple identity/notary secrets are
      set, or the release is explicitly unsigned/adhoc.
- [ ] Release notes are written and the tag is pushed.
- [ ] The tag run's artifacts are downloaded and checked against the naming
      table before publishing.
