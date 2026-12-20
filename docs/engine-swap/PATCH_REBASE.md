# Rebasing the GreyCard patch series

The vendored copy is GreyCard `0.13.0` with patches `0001`, `0002`,
`0004`, `0005`, `0006`, `0010`, `0013`, `0014`, `0016`, `0018`, `0019`,
`0020`, `0021`, `0022`, `0023`, `0024`, `0025`, `0026` and `0027`
applied, and `0028` (the viewport's pass A cache and region) on top.
`0029` (the viewport's BGRA output and the reused read-back staging
buffer) is on top of that, and `0030` (the linear-light film effects'
edit schema) on top of `0029`, and `0031` (the linear-light halation
render stage) on top of `0030`, and `0032` (the linear-light diffusion
render stage) on top of `0031`, and `0033` (the linear-light
white-balance crossover) on top of `0032`, and `0034` (the film stage in
the viewport's pass A) on top of `0033`.
Patches `0003`, `0007`, `0008`, `0009`, `0011`, `0012`, `0015` and
`0017` are FFI-only and are already in `native/greycard_ffi/src`.
`0020` and `0021` also carry FFI plumbing: the viewport falls back to
the two passes where a driver refuses the single-pass stage, and a
frame that outlives its deadline or loses the device fails the viewport
with its own status. Patch `0013` also
vendors `greycard-lens` with its downloader behind a feature the app
does not enable. `GREYCARD_PIN.md` records the source provenance;
`VENDORED_SNAPSHOT.sha256` records every vendored file, hashed after
CRLF normalization (binary files raw), so it is line-ending independent.

## Process

1. Put the new GreyCard checkout at a local path. It must have the six
   vendored crates (`greycard-core`, `greycard-edit`,
   `greycard-render`, `greycard-gpu`, `greycard-lens`,
   `greycard-viewport`) and the same `rawler` fork revision.

2. Run the dry run:

   ```powershell
   pwsh scripts/rebase-greycard-patches.ps1 -SourcePath D:/Dev/greycard-master -DryRun
   ```

   The script checks every patch against the new tree with
   `git apply --check -p2 --directory=native/vendor/greycard`.

3. Run the real rebase:

   ```powershell
   pwsh scripts/rebase-greycard-patches.ps1 -SourcePath D:/Dev/greycard-master
   ```

   It copies the six crates plus `Cargo.toml`, `Cargo.lock` and
   `LICENSE`, copies the two fuzz seed fixtures the tests include, and
   applies each patch that is not already present (`--reverse --check`
   detects an applied patch). If a patch conflicts it stops; resolve the
   conflict by updating the patch against the new snapshot, never by
   dropping the behavior.

4. Update the pin document and build:

   ```powershell
   pwsh scripts/check-greycard-pin.ps1
   pwsh scripts/update-greycard-fingerprint.ps1
   pwsh scripts/update-greycard-snapshot.ps1
   pwsh scripts/build-greycard-ffi.ps1
   ```

5. Run the Rust tests and the C# suite:

   ```powershell
   cd native/vendor/greycard; cargo test --workspace
   cd ../../..; pwsh scripts/run-tests-batched.ps1
   ```

## What can break

- The patches assert behavior, not line numbers: `blake3`'s `pure`
  feature, the four clamped GPU limits, `render_finish_first` /
  `render_from_linear`, `local_contrast_reaching`, and the ACROS filter
  matrix / `fujifilm.mono_filter` plumbing, and the cut-carrying brush
  raster (`Raster::from_planes`).
  `native/greycard_ffi/tests/patch_regression.rs` fails when any marker
  disappears.
- The vendored `greycard-core/tests/layering.rs` reads the full fuzz
  workspace. The vendored tree intentionally omits that workspace; patch
  `0006-vendored-test-scope.patch` makes the integration test read it
  only when it exists.
- `Cargo.lock` and the `rawler` fork revision must agree between the
  vendored workspace and `native/greycard_ffi`; `check-greycard-pin.ps1`
  is the gate.

Never commit official Fujifilm `.cube` LUTs, LUT-derived images, or
anything from `fuji_samples/`.
