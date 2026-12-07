# Third-party notices

Fujifier is licensed under the GNU General Public License, version 3 or
later (`LICENSE`). The components and data below are third-party works
with their own terms; this file is shipped with the application and the
same lensfun notice appears in the About screen.

## Lensfun lens database

The Lensfun project and its contributors.
Licensed under the Creative Commons Attribution-ShareAlike 3.0
Unported licence (CC BY-SA 3.0):
https://creativecommons.org/licenses/by-sa/3.0/
Full licence text: `LICENSES/CC-BY-SA-3.0.txt`

Source: https://github.com/lensfun/lensfun
Snapshot: `data/` at commit `0fff48cc3845d178a0e03a294cfc638c834f5180`
(2026-12-03); `version_2.tar.bz2` published 2026-12-03 19:41 UTC,
SHA-256 `d48de54e61c83c2e49cd0eb1686049b783e7c25da13396f27b096f4e9488fab7`;
56 XML files, 1,062 cameras, 1,580 lenses, 52 mounts.

Changes: the XML files are repacked unchanged into a ZIP for the
application bundle; no database content was modified.
The database is not covered by this application's GPL licence.
Machine-readable pin: `Fujify/Assets/Lensfun/LENSFUN_SNAPSHOT.json`.
The full licence is copied beside the extracted XML at first run.

## GreyCard

The vendored GreyCard libraries and the application are licensed under
GPL-3.0-or-later; the upstream `LICENSE` is vendored beside
`native/vendor/greycard/Cargo.toml`. GreyCard reads the lensfun database
with its own XML reader and does not link liblensfun, so the LGPL-3.0
obligations of that library do not attach to this binary.

## Photon Camera

The Photon Camera project and its contributors.
Licensed under the Apache License, Version 2.0:
https://www.apache.org/licenses/LICENSE-2.0
Full licence text: `LICENSES/Apache-2.0.txt`

Source: https://github.com/bjzhou/PhotonCamera
Pinned: tag `v1.29.2.3`, commit `666fb29acbcd306d5f3fea4eb82c5b3020b41eb`
(`git describe 1.29.2.3-18-g666fb29ac`).

Currently derived: the CameraDiscovery probe behaviour in
`Fujify.Android/AndroidCameraService.cs` (probe IDs 0..5 plus Samsung
hidden camera IDs 52/54/56/58). The candidate list was adapted from the
upstream CameraDiscovery and extended by us: every probed ID is still
filtered through our own camera-characteristics checks (backward-
compatible capability, YUV output sizes, logical multi-camera and
zoom-ratio routing) before it is exposed as a lens, and the surrounding
service is our own code.

Per-file statements for the camera CPU colour batch in
`Fujify/Services/Camera/RealTimeFilmPreviewRenderer.cs` (pin above):

- `app/src/main/java/com/hinnka/mycamera/lut/ContrastShader.kt` — the
  normalized algebraic sigmoid contrast curve was reimplemented in C#.
  Changes: GLSL to C#; our Contrast -100..100 is mapped to the upstream
  0.5..1.5 slope; the curve is evaluated per cube entry while baking the
  33^3 composite cube instead of per viewfinder pixel; the GLSL sampler
  branch is omitted.
- `app/src/main/java/com/hinnka/mycamera/lut/ThreeWayColorGradingShader.kt`
  — the shadow/midtone/highlight wheel grading (hue vector, tonal
  weights from balance/blending, luminance shift) was reimplemented in
  C#. Changes: GLSL to C#; our hue degrees map to upstream 0..1 turns,
  Saturation 0..100 to amount 0..1, Luminance -100..100 to -1..1, Balance
  -100..100 to -1..1, Blending 0..100 to 0..1; our extra Global wheel is
  applied as a uniform shift in the same math (upstream has no Global
  wheel); baked into the composite cube; all non-pointwise upstream
  branches are omitted.
- `app/src/main/java/com/hinnka/mycamera/lut/ColorRecipeGl.kt` — the
  host shader was consulted only for the relative stage order
  (contrast, then LCH mixer, then three-way grading). It is not ported:
  its other stages are non-GREEN hosts or already implemented by our
  own pipeline.
- `app/src/main/java/com/hinnka/mycamera/lut/PreviewColorShaderModules.kt`
  (LCH_MIXER and LCH_CLASSIFIERS, roughly lines 78-253) — the 8-band
  OkLab LCh hue/chroma/lightness mixer and the skin-band classifier in
  CIE Lab were reimplemented in C#. Changes: GLSL to C#; band centres
  and coverage weights unchanged; our ColorMixer Hue/Saturation/
  Luminance ±100 map to -1..1 and SkinAdjustment likewise; baked into the
  composite cube; the sky, density and LUT-mask classifier branches are
  omitted.

The Android GL viewfinder that consumes this bake
(`Fujify.Android/AndroidCameraPreviewGlView.cs`) samples the same 33^3
composite cube instead of re-running the operators in GLSL, so the C4b
CPU reimplementation above is the single implementation of those stages
(CPU/GL split: all Photon-derived math stays in the C# bake; the GLSL
only samples the baked cube atlas). This is our own ES2-safe design; no
upstream GLSL was copied, and the ES2 viewfinder keeps its existing
uniform set. The unchanged legacy shader branches for direct LUT payload
modes are not used for these controls and contain no Photon-derived
GLSL; the upstream sky/density/mask/LUT-mask branches remain omitted as
noted above.

Test coverage for the reimplementation lives in
`Fujify.Tests/CameraRenderParityTests.cs`.

Future ported files will be listed in this section with a per-file
statement of the changes made to them.

Not covered by Apache-2.0: third-party material distributed inside
Photon Camera that the Photon project cannot license is excluded from
this port. That includes the MGC/Google extracted assets and assembly,
the Phocus/Hasselblad-derived GLSL, Snapseed-derived diffusion shaders,
Oplus tone tables, Apple Depth Pro 2, brand LUTs, and unlicensed fonts,
audio and models. The Apache-2.0 grant applies only to material authored
by the Photon Camera project.

## Other components

The application also uses DNGLab/rawler, Avalonia UI, SkiaSharp and their
dependencies under their respective licences. This file records the
lensfun database notice required by CC BY-SA 3.0; the source tree's
package manifests and the About screen name the rest.
