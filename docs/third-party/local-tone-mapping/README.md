# Local tone mapping (Highlights / Shadows)

The camera's Highlights/Shadows sliders use a local Laplacian operator on
log2 luminance instead of a pointwise tone curve. The operator is spatial, so
it cannot be baked into the 33^3 composite cube; it runs as a separate stage
right after the cube, before direct flash, sRGB sharpness and soft light.

## Public math and provenance

- Paris, Hasinoff, Kautz, *Local Laplacian Filters: Edge-aware Image
  Processing with a Laplacian Pyramid* (SIGGRAPH 2011), MIT-licensed reference
  implementation.
- Aubry et al., *Fast Local Laplacian Filters: Theory and Applications*
  (2014), the faster pyramid/remap form.
- Google BGU, *fit-and-slice* local tone mapping (Apache-2.0).

The C# operator (`Fujify/Services/Camera/CameraLocalTone.cs`) and the ES2
multi-pass (`Fujify.Android/AndroidCameraPreviewGlView.Tone.cs`) are
independent reimplementations from that math. The algorithm shape was also
informed by Photon Camera's GREEN `ShadowsHighlightsShader.kt` and
`ToneBaseGl.kt` (Apache-2.0, pin v1.29.2.3 / 666fb29); no upstream
Kotlin/GLSL text is copied. See the Photon Camera section of
`THIRD_PARTY_NOTICES.md` for the per-file statements.

## Where it runs

- Display domain: the operator consumes the post-cube sRGB-encoded RGB, so
  knees, black fade, fill gates and band scales are recalibrated for
  `log2(luma)` of display values (black ~ -12, mid ~ -1, white ~ 0), not for
  scene-linear values.
- CPU: `RealTimeFilmPreviewRenderer.ApplyToPreviewBgra` runs cube -> local
  tone -> flash -> sharpness -> soft light. Capture JPEG development uses the
  same pass at full resolution; the CPU preview uses the frame's working
  resolution.
- GL: an ES2 pyramid pass per program: cube colour target, three log2-luma
  levels (1/2, 1/4, 1/8), a 1x1 statistics pass, the remap/recombine pass,
  then the display pass. Every program stays inside the 16-vec4 fragment
  uniform floor. Level values are 16-bit fixed point spread over two RGBA8
  channels so ES2 render targets are guaranteed.

## Parity and degradation

The pyramid/strength constants live once in `CameraLocalTone` and are
injected into the GLSL, so the CPU and GL paths cannot drift. If the pyramid
or remap programs/targets fail, the cube output is read back and the same CPU
operator runs before the display pass; the plain single pass remains only as
a last resort when no tone program exists. The Fast headless tests in
`Fujify.Tests/CameraRenderParityTests.cs` cover the neutral no-op, highlight
and shadow sidedness, neighbourhood locality, and a GL storage mirror
(RGBA8 colour, 16-bit levels, 8-bit stats) against the float CPU pass.