# Lens maintenance

The GreyCard rail uses the Lensfun database shipped inside the app and
GreyCard's own matcher. Nothing is downloaded at runtime, nothing is
installed by the user, and Fujify's own lensfun code is not called on
this rail. This page is the routine for keeping the database current,
the user paths for a missing lens, the notices to ship, the mobile
cost, and the exact deletion list for when the old engine goes.

## Refresh routine (every app release)

1. Pick the upstream commit. Use the latest commit touching
   `https://github.com/lensfun/lensfun` `data/`, not `master`.
2. Run:

   ```powershell
   pwsh scripts/refresh-lensfun-snapshot.ps1 -Commit <sha> -CommitDate <yyyy-MM-dd>
   ```

   It fetches `https://github.com/lensfun/lensfun/archive/<sha>.tar.gz`,
   validates 56 XML files and every `<lensdatabase version="2">`,
   rebuilds `Fujify/Assets/Lensfun/version_2.zip` deterministically and
   `LENSFUN_SNAPSHOT.json` (commit, dates, `asset_sha256`, counts), and
   copies `COPYING.CC_BY-SA_3.0`. `-SourceDir <data>` refreshes offline;
   `-PublishedTarballSha` records the published tarball's hash.
3. **Review the diff summary** the script prints: new, removed and
   changed lenses (by maker and first model). Treat it as data, not as
   numbers. Look first at Fujifilm X/G, Canon RF, Nikon Z, Sony E and
   Micro 4/3.
4. Run `pwsh scripts/check-lensfun-snapshot.ps1` and the lens tests:
   `pwsh scripts/run-tests-batched.ps1 -Class GreyCardLensSnapshotTests`,
   `-Class GreyCardLensTests`, and the Study framing table.
5. Update `THIRD_PARTY_NOTICES.md` (commit, date, hash, counts) and the
   `LensfunNotice` string's date/counts if it ever spells them out.
6. Commit the ZIP, manifest, licence and notice as one change. Record
   the upstream commit in the release notes.

Cadence: every release, optionally quarterly. Upstream changes `data/`
several times a week, so an annual refresh looks stale; a per-release
refresh is cheap. Never edit the XML by hand; a local fix is a patch
file applied to the snapshot, recorded as a modification in the notice
(CC BY-SA share-alike applies).

## Users adding a lens

1. **Contribute upstream** (best long-term): Lensfun's calibration
   service, then the next snapshot carries it.
2. **Import an Adobe `.lcp`** in the Lens section of the GreyCard
   editor ("Import Adobe .lcp"). The file is validated, copied to
   `<app data>/Fujify/lensfun/profiles/`, listed in the picker, and
   stored in the edit by its file name. The profile is read as XMP
   `acm` distortion, `pa` vignetting and a radial TCA fit. Fujifier ships
   no LCPs; Adobe's licence keeps them on the user's machine.
3. **Pick a close database lens** in the picker, or set manual
   distortion / red-cyan / blue-yellow CA. Manual values are on top of
   the profile's, as GreyCard defines them.
4. **Turn correction off** at any time; the edit keeps its values and
   switching back restores them.

An approximate database name is shown in the picker and badge with its
matched name but is not applied until the user accepts it. Accepting
turns it into an explicit manual choice, so an edit carries the choice,
not the profile contents, and moves between machines and snapshots.

## Licences, notice files and where they appear

| Item | Licence | Shipped as |
|---|---|---|
| Lensfun database | CC BY-SA 3.0 Unported | `Fujify/Assets/Lensfun/version_2.zip`; licence copied beside the extracted XML |
| CC BY-SA 3.0 text | — | `LICENSES/CC-BY-SA-3.0.txt` and `Fujify/Assets/Lensfun/CC-BY-SA-3.0.txt` (embedded) |
| Notice text | — | `THIRD_PARTY_NOTICES.md` and the About screen |
| greycard-lens and Fujifier | GPL-3.0-or-later | root `LICENSE`, vendored GreyCard `LICENSE` |

The About screen (desktop `Views/AboutWindow.axaml`, mobile About modal
in `Views/MainView.axaml`) shows the localized `LensfunNotice` line:
"Lens profiles: the Lensfun lens database (CC BY-SA 3.0). Content
unchanged; see the third-party notices." `THIRD_PARTY_NOTICES.md` and
`LICENSES/CC-BY-SA-3.0.txt` are copied beside the built executable; the
database licence also travels with the extracted data.

We do not link liblensfun. GreyCard reimplements the reader and models,
so the LGPL-3.0 library obligations do not attach. The data is an
aggregate beside the GPL program: keep it in its own files, do not
compile it into GPL source with a conflicting notice, and do not
relicense the data as GPL.

## Mobile size and cost

- ZIP asset: 569,756 B (embedded resource).
- Extracted XML: 5,215,358 B in the app's files/data directory; written
  once on first run and kept by versioned commit.
- Parse: about 80 ms and +3.8 MB retained on Windows x64 Release
  (`GreyCardLensStudyTests`; the research snapshot measured 42–50 ms).
  Android and iOS are expected to be the same order; the parse runs once
  per engine.
- No networking dependency is compiled: `greycard-lens` is built with
  `--no-default-features`, so `ureq`, `rustls`, `ring`, `bzip2` and
  `tar` are absent.
- Platform check (compile only; the mobile apps are later work):

  ```sh
  cargo check -p greycard-lens --no-default-features --target aarch64-linux-android
  cargo check -p greycard-lens --no-default-features --target aarch64-apple-ios
  ```

## Deletion list when the old engine is removed

Fujify's own lens correction stays until the default engine goes, so
the default engine remains byte-identical. Delete these together with
`native/dnglab_ffi`'s `lensfun = "0.7"` dependency; the GreyCard rail
uses none of them.

C# — default-engine path:

- `Services/DngLabNative.cs`: `dnglab_lensfun_match_profile`,
  `dnglab_lensfun_search_lenses`, `dnglab_lensfun_apply_correction`;
  `MatchLensfunProfile`, `SearchLensfunProfiles`, `ApplyLensCorrection`;
  records `LensfunMatchResult`, `LensfunProfileItem`.
- `Services/PhotoEditor/RenderSupport.cs`: `ApplyOpticalLensCorrectionIfEnabled`.
- `Services/PhotoEditor/RawPhotoRenderEngine.cs`: its wrapper and call.
- `Services/PhotoEditor/FujifyRenderEngineAdapter.cs`: lens application,
  log line and request flag.
- `Services/PhotoEditor/IRenderEngine.cs`: `RenderPreviewRequest.ApplyLensCorrection`.
- `Services/PhotoEditor/RawEditParameters.cs`: `LensCorrectionMode`'s old
  meaning, the 16 `Lens*` fields and `HasAnyLensCorrection`. **Keep the
  fields the mapper still reads** (mode, profile maker/model, LCP file,
  switches, manual values, defringe) and migrate the catalog JSON (old
  catalog rows load with unknown properties ignored; verify before
  removal).
- `Services/PhotoEditor/FujifilmRecipeParser.cs`, `LightroomPresetImporter.cs`:
  the Fujify lens copies.
- `Services/PhotoEditor/RenderEngineControls.cs`: the catalog entry's
  Fujify-specific reason/reset only. Keep the group: GreyCard maps it.

C# — view/UI that exists only for Fujify's lensfun:

- `ViewModels/PhotoEditorViewModel.cs`: Fujify match/profiles caches and
  commands (`FilteredLensProfiles`, `SetLensCorrectionModeCommand`,
  `UseMatchedLensProfileCommand`) become GreyCard-only or go; the
  GreyCard `ResolveLens`/`ListLenses`/`ImportLcp` calls stay.
- `PhotoEditorView.axaml`: the section stays; only Fujify-only rows go.
- `Localization`: the 17 `EditorLens*` keys stay if the section stays.

Native:

- `native/dnglab_ffi/Cargo.toml`: `lensfun = "0.7"`.
- `native/dnglab_ffi/src/lib.rs`: the whole `LENSFUN_DB`/`get_lensfun_db`,
  match, search and apply block.
- The `lensfun-0.7.0` crate's bundled 60 XML files disappear with it.

Tests:

- `Fujify.Tests/PhotoEditorTests.cs`: the lensfun native test and lens
  assertions.
- `RenderEngineContractTests.cs`: lens calls and `ApplyLensCorrection`
  flags.
- `GreyCardGroundTruthSupport.cs`: the request flag.
- Keep `GreyCardLensTests`, `GreyCardLensSnapshotTests`,
  `GreyCardLensFramingTests` and the mapper lens test.

Do not delete `LensfunDataService`, the bundled snapshot, the profile
folder or the `gc_lens_*` exports: they are the new rail.