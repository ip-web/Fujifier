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
- `app/src/main/java/com/hinnka/mycamera/lut/DirectFlashShader.kt` — the
  radial axial-flash brightening was reimplemented independently in C#
  (`CameraDisplayOperators.ApplyDirectFlash`) and as our own GLSL ES 2.0
  term in the Android viewfinder. Changes: Kotlin/GLSL to C# and ES2;
  our Flash 0..100 maps to 0..1; the falloff is normalised to the frame
  corner so it is aspect-aware, and the boost is scaled by the remaining
  headroom so highlights converge to white without clipping; evaluated
  per displayed pixel after the composite cube (it is position-dependent,
  not bakeable into the cube); no neighbour taps or extra textures.
- `app/src/main/java/com/hinnka/mycamera/lut/SrgbSharpnessShader.kt` — the
  signed display sharpen/soften was reimplemented independently in C#
  (`CameraDisplayOperators.ApplySrgbSharpness`) and as our own GLSL ES 2.0
  term. Changes: Kotlin/GLSL to C# and ES2; our SrgbSharpness -100..100
  maps to -1..1; a 4-neighbour cross average forms the unsharp blur and
  the signed detail is scaled by a shared gain then clamped to gamut.
  This is the camera's display sharpness, distinct from the editor's
  GreyCardSharpenAmount and legacy Sharpness controls. Upstream branches
  not ported: none of the upstream sampler/LUT-localisation scaffolding
  is used — the taps cube-sample the same composite cube the rest of the
  viewfinder uses, keeping the fragment-uniform budget inside the ES2
  floor. A low-end device that cannot link the shader falls back to the
  existing software path (flash/sharpness skipped) rather than shipping a
  failing program.
- `app/src/main/java/com/hinnka/mycamera/lut/SoftLightGl.kt`, with the
  soft-light shaders in
  `app/src/main/java/com/hinnka/mycamera/lut/Shaders.kt`
  (`SOFT_LIGHT_PREVIEW_BLUR_H`, the vertical Gaussian in
  `HDF_PREVIEW_BLUR_V`, and the soft-light branch of
  `HDF_PREVIEW_COMPOSITE`) — the screen-blend diffusion of a blurred copy
  was reimplemented independently in C#
  (`RealTimeFilmPreviewRenderer` soft-light stage) and as our own GLSL
  ES 2.0 multi-pass in the Android viewfinder. Changes: Kotlin/GLSL to
  C# and ES2; our SoftLight 0..100 maps to 0..1; the blurred copy is
  rendered at a fixed working long edge (480, or the source long edge
  when smaller) so the diffusion radius is a fraction of the frame; the
  CPU stage runs a separable 9-tap blur over the display copy and the GL
  path splits it into a reduced-resolution horizontal pass, a vertical
  pass and a full-size screen-blend composite (two extra programs, 2 and
  3 uniform vectors, inside the ES2 16-vec4 floor; an RGBA8 working
  target pair replaces the upstream RGBA16F targets). Upstream branches
  not ported: the HDF bloom/halation mix that shares the composite
  shader (we keep separate HDF/halation stages), the soft-light sampler
  scaffolding, and the GLES30 video/export context management (our ES2
  viewfinder retains its own framebuffers and falls back to the single
  pass when the extra programs or targets cannot be created). No
  upstream GLSL or Kotlin was copied.

The Android GL viewfinder that consumes this bake
(`Fujify.Android/AndroidCameraPreviewGlView.cs`) samples the same 33^3
composite cube instead of re-running the pointwise operators in GLSL, so
the C4b CPU reimplementation above is the single implementation of those
stages. C4d flash and sharpness are position/neighbour-dependent and
therefore run in both paths: the CPU capture pass applies the C# operators
and the GLSL mirrors them with strengths injected from the same
`CameraDisplayOperators` constants. This is our own ES2-safe design; no
upstream GLSL was copied. The C4d additions raise the fragment uniform
budget to 10 vectors (2 samplers + 8), still below the ES2 floor of 16.
The unchanged legacy shader branches for direct LUT payload modes are not
used for these controls and contain no Photon-derived GLSL; the upstream
sky/density/mask/LUT-mask branches remain omitted as noted above.

Test coverage for the reimplementation lives in
`Fujify.Tests/CameraRenderParityTests.cs`.

Per-file statements for the C4fg Local Laplacian Highlights/Shadows
stage (pin above; public math per Paris/Hasinoff/Kautz 2011, MIT, and
Aubry et al. 2014; also BGU fit-and-slice, Apache-2.0):

- `app/src/main/java/com/hinnka/mycamera/lut/ShadowsHighlightsShader.kt`
  — the log2-luminance local Laplacian remap was reimplemented in C#
  and GLSL ES 2.0. Changes: Kotlin host bindings and GLES30 GLSL to a
  pure-math C# operator (`CameraLocalTone.ApplyToRgb`) plus an ES2
  multi-pass (`AndroidCameraPreviewGlView.Tone.cs`); the operator runs
  in the display domain after the composite cube (the upstream stage
  runs on linear light before output encode), so the knees, black fade,
  fill gates and band scales are recalibrated for sRGB-encoded luma;
  amounts remain functions of the pixel's own level and the only
  spatial term is the dark-side band fill, gated to dark pixels;
  omitted upstream branches: the host colour-pass `uToneBaseOnly`
  mode (our cube pass writes the colour target and the first downsample
  reads it), sky/density/mask/LUT localization (there is no background
  segmentation here), and the GLES30 program/context management.
- `app/src/main/java/com/hinnka/mycamera/lut/ToneBaseGl.kt` — the
  log2-luminance pyramid host was reimplemented independently as a C#
  pyramid and as ES2 framebuffer passes. Changes: three box levels at
  1/2, 1/4 and 1/8 of the working frame instead of 1/4, 1/8 and 1/16
  (the cube output is the level input), levels stored as 16-bit fixed
  point across two RGBA8 channels instead of RGBA16F, four-tap joint-
  bilateral upsample via ES2 texel-center sampling instead of
  `texelFetch`/`textureSize`, a 32x32 bilinear 1x1 statistics pass, and
  the same constants injected from `CameraLocalTone` into every shader
  so CPU capture and GL preview cannot drift. Each added program stays
  inside the ES2 16-vec4 fragment uniform floor. If the pyramid or
  apply programs/targets fail, the cube output is read back and the
  same C# operator runs on the CPU before the display pass; the plain
  single pass is the last resort only when no tone program exists at
  all. Upstream branches not ported: the separate RGBA16F stats target,
  the GLES30 downsample shader's integer texture store, and the host's
  GLES30 level-0 colour mode. No upstream GLSL or Kotlin was copied.

Future ported files will be listed in this section with a per-file
statement of the changes made to them.

Not covered by Apache-2.0: third-party material distributed inside
Photon Camera that the Photon project cannot license is excluded from
this port. That includes the MGC/Google extracted assets and assembly,
the Phocus/Hasselblad-derived GLSL, Snapseed-derived diffusion shaders,
Oplus tone tables, Apple Depth Pro 2, brand LUTs, and unlicensed fonts,
audio and models. The Apache-2.0 grant applies only to material authored
by the Photon Camera project.

## Fotufilm

The vendored Fotufilm engine core and film profiles.
Source: https://github.com/DhaliwalX/fotufilm-engine (project https://fotufilm.com).
Snapshot: Photon Camera source tree pin `v1.29.2.3`, commit
`666fb29acbcd306d5f3fea4eb82c5b3020b41eb` (`git describe 1.29.2.3-18-g666fb29ac`);
upstream paths `app/src/main/cpp/fotufilm/` and `app/src/main/assets/fotufilm/`.

Vendored at `native/vendor/fotufilm/`:
- the engine code in `core/` is a C++ port of FotufilmCore authored by
  MUAStudio Inc., licensed under the Apache License, Version 2.0
  (`LICENSES/Apache-2.0.txt`; upstream copy at `native/vendor/fotufilm/LICENSE`).
- the 47 runtime film profiles in `assets/stocks/` are licensed under
  Creative Commons Attribution-ShareAlike 4.0 International (CC BY-SA 4.0):
  https://creativecommons.org/licenses/by-sa/4.0/
  Attribution: Fotufilm, https://fotufilm.com. Source and profile manifest:
  https://github.com/DhaliwalX/fotufilm-engine.
  Full licence text: `LICENSES/CC-BY-SA-4.0.txt` (also
  `native/vendor/fotufilm/assets/license/CC-BY-SA-4.0.txt`).
- the upstream engine and asset notices are kept beside the vendored code:
  `native/vendor/fotufilm/NOTICE`, `THIRD_PARTY_NOTICES.md`, and
  `assets/license/{FILM-PROFILES.txt,FILM-PROFILES.json,FOTUFILM-APACHE-2.0.txt,CC-BY-SA-4.0.txt}`.

Changes: none to the vendored core source or asset contents. The only
additions are the Fujify CMake build glue (`native/vendor/fotufilm/CMakeLists.txt`
and `fotufilm_capi.cpp`) plus file paths. The engine is compiled into the
Android FFI library but is not referenced by the application yet.
Adaptations made to the profiles must be licensed under CC BY-SA 4.0 or an
officially compatible licence, with attribution to Fotufilm, a licence link
and an indication of changes; retain the copyright and licence notices.
Rendering photographs or videos with these profiles does not make the
rendered work a ShareAlike adaptation, and film or manufacturer names remain
their owners' trademarks without implying endorsement.

Third-party material inside the vendored core retains its own terms; see
`native/vendor/fotufilm/THIRD_PARTY_NOTICES.md` for the full statements.
In particular:
- `assets/rec2020-reflectance-prior.coeff` is a derived posterior table from
  open measurement datasets: USGS Spectral Library Version 7 (CC0 1.0 /
  public domain), rawtoaces-data (Apache-2.0), Southern-cone natural-object
  reflectance and Barro Colorado plant reflectance (CC BY 4.0). It is a
  bounded resampling, clipping and quadratic-optimisation adaptation for the
  engine's 41 bands, not a copy of the source records.
- The Xenon projector spectrum transcribed from colour-science is
  BSD 3-Clause.
- Halide is MIT-licensed. The current CMake build does not fetch or link
  Halide and carries no Halide runtime; if a later ahead-of-time frame build
  links a Halide archive, the MIT notice must travel with that binary.

These notices accompany every binary that links the vendored engine.

## Spektrafilm

The vendored Spektrafilm spectral film engine, its spectral profiles and its
supporting colour data.
Source: https://github.com/andreavolpato/spektrafilm.
Snapshot: Photon Camera source tree pin `v1.29.2.3`, commit
`666fb29acbcd306d5f3fea4eb82c5b3020b41eb` (`git describe 1.29.2.3-18-g666fb29ac`);
the bundled engine is Spektrafilm `0.3.4` at upstream commit
`3bb2c2d2801ff68b92019cf1dbcbb133d60832bc`; upstream paths
`app/src/main/cpp/spektrafilm/` and `app/src/main/assets/spektrafilm/`.

Vendored at `native/vendor/spektrafilm/`:
- the engine code (`spectral_*.cpp`, `spectral_*.h`) is licensed under the
  GNU General Public License, Version 3 (`native/vendor/spektrafilm/LICENSE.spektrafilm`;
  upstream asset copy `native/vendor/spektrafilm/assets/license/SPEKTRAFILM_CODE_LICENSE.txt`).
  It is compatible with this application, which is GPL-3.0-or-later; the
  combined work is distributed under the application's GPL-3.0-or-later
  terms (`LICENSE`), and the GPL-3.0 text is retained beside the vendored code.
- the colour-science derived constants are licensed under the BSD 3-Clause
  licence, Copyright 2013 Colour Developers
  (`native/vendor/spektrafilm/LICENSE.colour-science`; upstream asset copy
  `native/vendor/spektrafilm/assets/license/COLOUR_SCIENCE_LICENSE.txt`).
  The BSD 3-Clause notice travels with every binary that links this code.
- the spectral film and print profiles in `assets/model/*.spkm` and the
  `assets/manifest.json` model index are licensed under Creative Commons
  Attribution-ShareAlike 4.0 International (CC BY-SA 4.0):
  https://creativecommons.org/licenses/by-sa/4.0/
  Attribution: Andrea Volpato and attributed contributors,
  https://github.com/andreavolpato/spektrafilm.
  Full licence text: `LICENSES/CC-BY-SA-4.0.txt` (also
  `native/vendor/spektrafilm/assets/license/SPEKTRAFILM_LICENSE.txt`).

Changes: none to the vendored engine source, headers or asset contents. The
only additions are the Fujify CMake build glue
(`native/vendor/spektrafilm/CMakeLists.txt`), the C-ABI stub
(`spektrafilm_capi.cpp`/`.h`) and file paths. The engine is compiled into the
Android FFI library and a headless Windows DLL but is not referenced by the
application yet.
Adaptations made to the profiles must be licensed under CC BY-SA 4.0 or an
officially compatible licence, with attribution to Spektrafilm and its
contributors, a licence link and an indication of changes; retain the
copyright and licence notices. Rendering photographs or videos with these
profiles does not make the rendered work a ShareAlike adaptation; film and
manufacturer names remain their owners' trademarks without implying
endorsement. The model files are bundled alongside the GPL application but
are not relicensed under the GPL.

## Other components

The application also uses DNGLab/rawler, Avalonia UI, SkiaSharp and their
dependencies under their respective licences. This file records the
lensfun database notice required by CC BY-SA 3.0; the source tree's
package manifests and the About screen name the rest.
