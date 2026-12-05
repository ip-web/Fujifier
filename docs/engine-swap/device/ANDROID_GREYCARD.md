# Android — GreyCard engine: build, package, test

Branch `feat/android-greycard` (from master `7e07f35`). Device used:
Samsung Galaxy S22 Ultra `SM-S908U1`, serial `R5CT32JDDBA`, Adreno 730.
No Rust sources, patches, ABI, fingerprint or snapshot were changed.

## 1. Build the native library

```pwsh
pwsh scripts/build-greycard-ffi-android.ps1                 # arm64-v8a
pwsh scripts/build-greycard-ffi-android.ps1 -Targets x86_64 # emulators
```

The script runs `check-greycard-pin.ps1`, uses NDK 27.2 from the default SDK
path, builds the unchanged `native/greycard_ffi` crate with
`cargo ndk ... build --release` and writes the library into the layout the
Android csproj globs:

- `Fujify.Android/libs/arm64-v8a/libgreycard_ffi.so`
- `Fujify.Android/libs/x86_64/libgreycard_ffi.so`

The Android `.so` is git-ignored (`.gitignore`, `Fujify.Android/libs/*/libgreycard_ffi.so`),
like the other prebuilt FFI libraries; do not commit it.

Verified artifacts (this run): arm64 14,877,952 bytes, x86_64 17,447,864 bytes,
both ELF, 49 `gc_*` exports each (the full set declared by `GreyCardNative`),
including `gc_abi_version`, `gc_build_fingerprint`, `gc_engine_create`,
`gc_image_open`, `gc_preview`, `gc_edit_set_json`, `gc_lut_set`,
`gc_fujifilm_apply`, `gc_viewport_create`, `gc_viewport_render`.

## 2. Package and install

```pwsh
dotnet build Fujify.Android/Fujify.Android.csproj -c Debug -r android-arm64 -p:AndroidPackageFormat=apk
adb -s R5CT32JDDBA install -r Fujify.Android/bin/Debug/net10.0-android36.0/android-arm64/com.ipweb.fujifier-Signed.apk
```

The APK contains `lib/arm64-v8a/libgreycard_ffi.so` (14,877,952 bytes).
Launch the activity (the Java name is hashed):

```sh
adb -s R5CT32JDDBA shell am start -n com.ipweb.fujifier/crc64fb69c1a65953c40d.MainActivity
```

`MainActivity.OnCreate` logs one line under tag `FujifierGreyCard`:

```
[Fujify] engine=GreyCard greycardAvailable=True
```

Android drops Debug logs unless the tag is enabled first:

```sh
adb -s R5CT32JDDBA shell setprop log.tag.FujifierGreyCard DEBUG
adb -s R5CT32JDDBA logcat -d | grep FujifierGreyCard
```

## 3. Enable GreyCard

On the phone: **Settings (gear) → Editor → toggle “Engine GreyCard”**. The
toggle lives in the shared mobile settings panel (`PreferencesViewModel.UseGreyCardEngine`)
and writes `EditorRenderEngine` to `settings.json` immediately
(`/data/user/0/com.ipweb.fujifier/files/...`).

Master builds the render seam once per `PhotoEditorViewModel`, so the choice
applies **the next time a photo is opened, or after an app restart**. A live
re-seam exists only on the `wip/engine-switch` branch and was not merged here.

## 4. Push the official LUTs (testing only)

The app reads `LocalApplicationData/Fujifier/luts`, on Android
`/data/user/0/com.ipweb.fujifier/files/Fujifier/luts`. Nothing is bundled or
committed.

```pwsh
pwsh scripts/android-push-luts.ps1 -LutDir "C:\path\to\luts"
```

Default folder: `FUJIFY_LUT_PATH`'s parent, else `%LOCALAPPDATA%\Fujifier\luts`,
else `%LOCALAPPDATA%\Kora\luts`. The script streams each `*.cube` through
`adb exec-out run-as com.ipweb.fujifier sh -c 'cat > …'` (no root, no shared
storage); the Debug build must be installed. Verified: all ten official cubes
(provia, velvia, astia, classic_chrome, classic_negative, pro_neg_std, eterna,
eterna_bleach, reala_ace, acros) at 7,415,025–7,415,044 bytes each.

## 5. Known gaps / not validated yet

- **Compare, masks, retouch, DNG export, custom LUT** were not exercised on
  the device in this pass.
- **GPU viewport**: the Adreno 730 shader validation error is unchanged
  (`device/S22U_VIEWPORT.md`); the editor keeps the CPU preview fallback.
- **Engine switch timing**: no live switch on master (see §3).
- **Device lock** blocked the first startup probe: with the keyguard up the
  activity is stopped before OnCreate reaches the probe. Unlock the phone and
  relaunch to read the log line.

## Manual test checklist

- [ ] Phone unlocked, Debug APK installed, `log.tag.FujifierGreyCard=DEBUG`.
- [ ] `adb logcat -d | grep FujifierGreyCard` shows
      `engine=GreyCard greycardAvailable=True` after restart.
- [ ] Settings → Editor → GreyCard toggle is on and survives an app restart.
- [ ] Push the LUTs; the editor lists the film simulations in GreyCard mode.
- [ ] Open a RAW; the preview renders (CPU fallback is expected on this GPU).
- [ ] Change exposure/colour, then compare against the Fujify engine.
- [ ] Export JPEG; record any crash/exception in logcat.