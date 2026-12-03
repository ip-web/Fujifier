# Engine-swap baseline (pre-engine-seam)

Captured before the GreyCard engine seam work. This is the reference for
behavior-preserving checks in S1/S2 and for the later GreyCard comparison.

## Baseline commit and tag

- Phase 1 + Phase 2 baseline commit: `7f15c17`
  (`feat(editor): add export pipeline and scene-linear detail/scopes`)
- Tag: `pre-engine-seam`
- Branch: `master`
- The phases are one commit because `RawPhotoRenderEngine`, the PhotoEditor
  view models, XAML, localization and AGENTS files carry interleaved changes
  from both phases; the Phase 2 processors are called from the same render
  path, so a Phase 1-only commit would not build.

## Verified build and tests

- Build: `dotnet build Fujify/Fujify.csproj -c Debug -f net10.0 -r win-x64 --no-self-contained`
  - Result: 0 warnings, 0 errors
- Tests: `dotnet test Fujify.Tests/Fujify.Tests.csproj -c Release --blame-hang --blame-hang-timeout 2m -- xunit.parallelizeTestCollections=false`
  - Result: 506 passed, 11 skipped, 0 failed (517 total)

## Toolchain

- .NET SDK: 10.0.402
- Fujify: 2.2.1 (`AssemblyVersion` 2.2.1.0)
- Avalonia: 12.1.2
- SkiaSharp: 3.119.4
- rustc: 1.99.1 (58cf8f9c3 2026-10-13)
- cargo: 1.99.1 (5f94df478 2026-08-27)

## Native libraries (SHA-256)

Hashes are of the committed binaries under `Fujify/libs` and
`Fujify.Android/libs`.

```text
e87aa687d50e5f225831e7e94b50ce1ac92f7e56b4e674a5d1a045c0d5f24558  Fujify.Android/libs/arm64-v8a/libdnglab_ffi.so
1747d8761a2760f692377bda2619c9d73be43dd3a641904e159a46e9b7293d4c  Fujify.Android/libs/arm64-v8a/libraw2raf_ffi.so
33ce70e325b4a48d9f5f1cf786195ecbf700512bf858d229f03012f9451ac94a  Fujify.Android/libs/arm64-v8a/librender_gpu_ffi.so
7eaa8b3e82ed76d76478fc85f12af1264b4f1dc7d60a97c80f734f2aacaf5a37  Fujify.Android/libs/x86_64/libdnglab_ffi.so
f4a400a0785b7023fa254dc58789cd9698774113c22759105c4c952e63b7dae1  Fujify.Android/libs/x86_64/libraw2raf_ffi.so
74d0129b517fea061ba76f7a97a40163deeb87a80dd4084703092db948045385  Fujify.Android/libs/x86_64/librender_gpu_ffi.so
d45334659d008b010966f56c3a472677f510a1775d78debd45f5078612ac0683  Fujify/libs/linux-x64/dnglab
b75d19965db19eae66d50ed97b10512208379b48a6006949a7266f1515b0e683  Fujify/libs/osx-arm64/dnglab
933a891efef294e1b79f53c7da8bc5eab478e85059804b37da2ce21bdf0638b3  Fujify/libs/win-arm64/dnglab_ffi.dll
849776bf3f271137801d770c07274c65e10d83fddf3a4539f670828a1d5c45d5  Fujify/libs/win-arm64/libunwind.dll
3d5803a3cafbe806ce74f037a0781b5cb460295f00c1207e98ad46ef2a302a63  Fujify/libs/win-x64/dnglab_ffi.dll
665e45d98ca47145930b3aafa09636068266f860f89500d4212a258cbba895ef  Fujify/libs/win-x64/raw2raf.exe
9aa08c4b7b33125cfa312562e91705f1bc9ab9e88ceead150253213d11f4ab9e  Fujify/libs/win-x64/raw2raf_ffi.dll
bca35b39439c737146adbc6dc35abbe3bf2c84febaf6136cd5fec2941e3d2e3f  Fujify/libs/win-x64/render_gpu_ffi.dll
```

## Native crate pins

- `native/dnglab_ffi`: 0.8.0, edition 2024
  - `rawler` 0.8.0 from `https://github.com/dnglab/dnglab.git`,
    rev `99ef87759ad9b166125093008205035b81fabacb` (Cargo.lock)
- `native/render_gpu_ffi`: 0.1.0, edition 2024
  - `wgpu` 30.0.2 (Cargo.lock), features: std, parking_lot, metal,
    vulkan, dx12, wgsl

## Edit and catalog schema

- Catalog document: `PhotoCatalogDocument.FormatVersion = 1`
  (`Fujify/Services/PhotoEditor/PhotoCatalogService.cs`)
- Canonical edit model: `RawEditParameters` JSON POCO; it remains the UI and
  catalog model. No schema change is made by this baseline.

## Baselines for later checks

- Byte-identity checks in S1/S2 use a real RAW from `test_files/` when
  present; otherwise the check is skipped cleanly.
- Official Fujifilm `.cube` LUT files and images derived from them are never
  committed.