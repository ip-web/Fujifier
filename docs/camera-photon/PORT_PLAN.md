# PORT_PLAN — Photon Camera → Fujify camera pipeline

Durable record for the one-time port of selected Photon Camera LUT/effect
math into the Fujify camera stack. This step adds the plan only; no
upstream source code or assets are copied.

## Pin

- Upstream: https://github.com/bjzhou/PhotonCamera (Apache-2.0)
- Tag: `v1.29.2.3`
- Commit: `666fb29acbcd306d5f3fea4eb82c5b3020b41eb`
  (`git describe 1.29.2.3-18-g666fb29ac`)
- Tracking: one-time port, then periodic manual diff of upstream against
  this plan. No git submodule, no vendored remote; re-pin only after a
  manual diff has been reviewed.

## GREEN port set (licence-clear; may port)

- `lut/CubeLutParser`, `XmpLutParser`, `LutConverter`,
  `CustomImportManager` (import flow)
- `lut/creator/LutGenerator`, `LutRecipe`, `OklchConverter`,
  `LocalImageAnalyzer`
- `model/ColorRecipe` (`ColorRecipeParams`) + `EffectParams` as schema
  only
- generic operators: `ColorRecipeGl`, `Shaders`, `LutShaderMappings`,
  `PreviewColorShaderModules`, `ContrastShader`, `SrgbSharpnessShader`,
  `ShadowsHighlightsShader`, `ThreeWayColorGradingShader`,
  `SoftLightGl`, `DirectFlashShader`, `ToneBaseGl`
- `processor/CaptureProcessingQueue`

## RED — excluded, must not copy

- `research/phocus_glsl` — Hasselblad Phocus disassembly; NOTICE
  forbids copying.
- all 18 `processor/GlesMgc*Shaders` + `raw/GlesMgc*` — MGC AOT/Halide
  translations.
- MGC assets: `mgc_hdrnet/*.tflite`, `mgc_ltm/curve_bank.bin.gz`,
  `mgc_denoise/*.binarypb`, `cpp/mgc_denoise_static/*.bin` + `*.S.in`.
- `HighlightDiffusionShaders/Gl` — Snapseed derived.
- `FilmGrainShaders` — Phocus derived.
- `ClarityShaders` — Phocus derived.
- `BasicToneLut` + `assets/internal/basic_tone` — Oplus derived.
- `Apple Depth Pro 2` — MLR non-commercial only.
- `DA3` model — licence unverified.
- brand LUTs (`hncs/leica/lumix/canon/dcp`).
- unlicensed fonts, audio and TFLite models.
- `Adobe DNG SDK` — licence absent.

## AMBER — isolate, then reimplement generically

Task-scoped items that cannot be ported as-is and need a clean-room
reimplementation before use:

- `LutRenderer`, `LutImageProcessor`, `PreviewColorShader`,
  `VideoLutEffect`, `LutSynthesisViewModel`
- `GlesMgcQuadBayerFusion`, `RgbAccumulation`, `RgbResolve`,
  `GlesYuvAlignmentShaders`
- `cpp/mgc_eis_reconstruction` (clean-room source, but
  disassembly-cited)

## Independent-reimplementation specs

Public math only; verify each reference licence before use.

- HDRNet — Gharbi 2017
- RAISR — Romano 2016
- multi-frame / Sabre — Wronski 2019, Hasinoff 2016
- local tone — Paris 2011 MIT + Google BGU Apache + Halide MIT
- denoise — Foi 2008 + own PSNR tuning

## Historical GREEN candidates ABSENT at HEAD

Recover only after their own audit.

- `DngPhotonLocalToneMapper.kt` (`f476c23af`, clean MIT/Apache lineage
  per `docs/third-party/local-tone-mapping/README.md`)
- independent Photon denoise (`bef83e201` / parent `d5b34c604`,
  reverted `a6db809e4`) — re-derive MGC numeric conventions before any
  reuse.

## Decisions

- Targeted port, not a Kotlin embed.
- Additive shared `RawEditParameters` (defaults preserve current output,
  six `DefaultEngineByteIdentity` hashes unchanged); explicit
  `ColorRecipeParams<->ours` mapping (ranges differ; redHalation current
  vs legacy halation zeroed).
- Do NOT adopt the internal `.plut` format.
- iPhone two-phase (basics first, Metal port later).
- MGC = phase-2 independent reimplementation, no extracted assets.
- fotufilm CC BY-SA profiles not shipped in v1.

## Recipe / render caveat

The camera engine (Photon-derived) and the editor engine (GreyCard)
differ; the same recipe may render slightly differently. Document and
visually verify, never assume parity.

## Boundaries

- No upstream source code or assets are copied by this step.
- This plan does not touch the GreyCard engine.
