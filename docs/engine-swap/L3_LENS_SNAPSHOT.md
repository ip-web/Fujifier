# L3 — The bundled lensfun snapshot

The lensfun database travels inside the app as one verified ZIP, a
manifest and the CC BY-SA licence. On first run (or when the snapshot's
hash changes) the app extracts it to its own data directory and gives
that directory to `greycard_ffi`; no build contains a downloader, and
no user action installs anything.

The default Fujify engine is unchanged and byte-identical.

## Bundle

| Asset | Size |
|---|---:|
| `Fujify/Assets/Lensfun/version_2.zip` | 569,756 B (56 XML files, deflate level 9) |
| `Fujify/Assets/Lensfun/LENSFUN_SNAPSHOT.json` | commit, dates, hashes and counts |
| `Fujify/Assets/Lensfun/CC-BY-SA-3.0.txt` | 22,240 B, verbatim upstream `data/COPYING.CC_BY-SA_3.0` |
| Unpacked XML | 5,215,358 B |

The ZIP is embedded as a resource (`Fujifier.Lensfun.version_2.zip`
and its siblings), so a desktop head and a test host read the same bytes
without an Avalonia asset loader; the mobile heads get the same embedded
resource. The manifest pins the upstream `data/` commit
`0fff48cc3845d178a0e03a294cfc638c834f5180` (2026-12-03), the published
tarball's SHA-256 `d48de54e…fab7`, the shipped ZIP's own SHA-256, and
the counts **1,062 cameras / 1,580 lenses / 52 mounts / 56 files**.

The ZIP is regenerated deterministically by
`scripts/refresh-lensfun-snapshot.ps1`: sorted entries, a fixed 1980
timestamp and level 9, so a rebuild of the same files is reproducible
except for the ZIP implementation's own metadata; the manifest always
records the hash of the file actually shipped.

## Extraction

`LensfunDataService.EnsureInstalled()`:

1. reads `LENSFUN_SNAPSHOT.json` from the assembly;
2. hashes the embedded ZIP and refuses it unless it matches
   `asset_sha256`;
3. installs to
   `%LOCALAPPDATA%/Fujifier/lensfun/version_2-<commit12>/` on Windows,
   the platform's local application-data directory elsewhere (the same
   call resolves to the app's files directory on Android and to
   `Library/Application Support` on iOS);
4. extracts only `.xml` entries, rejects any name that escapes the
   folder, requires the manifest's file count, and writes the licence
   and manifest beside the XML;
5. writes `.ready` last and renames the `.part` directory into place. A
   matching `.ready` skips the work; a different hash reinstalls.

A failure logs and leaves lens correction off; it never blocks the
editor. The Adobe `.lcp` profile folder is `<root>/profiles`, created by
the FFI when the profile directory is set.

## Checks

- `scripts/check-lensfun-snapshot.ps1` hashes the shipped ZIP against
  the manifest, counts the ZIP's files, parses every XML and compares
  its top-level camera/lens/mount counts with the manifest, and checks
  the licence is not truncated. `scripts/run-tests-batched.ps1` runs it
  before every build, beside the S29 fingerprint and vendored-snapshot
  checks.
- `GreyCardLensSnapshotTests` (Native) asserts the manifest's counts,
  the extraction's 56 XML files and licence, and that
  `gc_lens_database_set` reports the same 1,062/1,580/52; an empty
  directory is rejected with an error, not a panic.
- The engine logs a count mismatch after loading; the runner and the
  contract test make it a build failure first.

## Load time and memory (release)

Measured with `GreyCardLensStudyTests` on Windows x64, .NET 10, Release,
one quiet run, three fresh engines:

| Run | `gc_lens_database_set` | Working set delta |
|---|---:|---:|
| 1 | 79.7 ms | +3.9 MB |
| 2 | 84.8 ms | +3.7 MB |
| 3 | 77.1 ms | +3.7 MB |

The research snapshot measured 42–50 ms on the same host; the app's DLL
is also carrying `greycard-core`'s dependency graph and the measurement
includes the first parse of the day's file cache. The retained size
(~3.8 MB) agrees with the research figure. Mobile is unmeasured; the
ZIP is 570 KB and the extracted XML 5.2 MB, a one-off write on first run.

## Refreshing

```powershell
pwsh scripts/refresh-lensfun-snapshot.ps1 -Commit <upstream-sha> -CommitDate <yyyy-MM-dd>
```

The script fetches `https://github.com/lensfun/lensfun/archive/<sha>.tar.gz`,
takes `data/*.xml`, validates 56 files and every `<lensdatabase
version="2">`, rebuilds the ZIP and manifest (updating `asset_sha256` and
`fetched`), copies the licence, and prints the diff against the previous
ZIP: new, removed and changed lenses (by maker and first model). Use
`-SourceDir <data>` for an offline or pinned local refresh, and
`-PublishedTarballSha` to record the published tarball's hash. Refresh at
every release and review the diff as data, not as numbers.

## Notices

The database is CC BY-SA 3.0 Unported (not GPL). The full licence ships
as `CC-BY-SA-3.0.txt` and is copied beside the extracted XML; the
third-party notice and the About screen are added in L5
(`THIRD_PARTY_NOTICES.md`). Repacking the XML into a ZIP is the only
change; no database content is modified.

## Default engine

No Fujify render code changed. The S14 hashes were reproduced by the
pre-merge runs.