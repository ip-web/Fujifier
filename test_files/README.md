# Committed RAW test fixtures

These three camera RAW files are committed so the native and RAW-pipeline tests
have real samples in a clean checkout and in CI. They are **unmodified**
originals, downloaded from [raw.pixls.us](https://raw.pixls.us/), which
publishes them under **CC0 1.0 Universal** (public domain dedication).

Retrieval date: **2026-12-17**.

| File | Camera | Original EXIF name | Length (bytes) | SHA-256 |
|---|---|---|---|---|
| `Canon-EOS-D60.CRW` | Canon EOS D60 | `CRW_0099.CRW` | 8,591,234 | `2b98659ecff170af1dfe44f89b493139e75e995b2979686f6ff0847cfb56b97f` |
| `Fujifilm-X-T4.RAF` | Fujifilm X-T4 | `DSCF0268.RAF` | 26,971,008 | `871836938ffa695f4c41765ddb107c2703ce755f7f3ced7e10f9e04746f1734e` |
| `Nikon-Z6.NEF` | Nikon Z 6 | `DSC_0751.NEF` | 25,994,889 | `8ca94584578b35a422744c1a610174ce37df0691588edfdecaec3111b3fbbb02` |

## Provenance

| File | raw.pixls.us row | Source URL | License |
|---|---|---|---|
| `Canon-EOS-D60.CRW` | 2010 (2017-12-02) | <https://raw.pixls.us/getfile.php/2010/nice/Canon%20-%20EOS%20D60%20-%20RAW%20(3:2).CRW> | CC0 1.0 |
| `Fujifilm-X-T4.RAF` | 3918 (2020-05-08) | <https://raw.pixls.us/getfile.php/3918/nice/Fujifilm%20-%20X-T4%20-%2014bit%2014bit%20compressed%20(3:2).RAF> | CC0 1.0 |
| `Nikon-Z6.NEF` | 3581 (2019-11-29) | <https://raw.pixls.us/getfile.php/3581/nice/Nikon%20-%20Z%206%20-%2014bit%2014bit%20compressed%20(3:2).NEF> | CC0 1.0 |

The rows were matched by SHA-256 against the raw.pixls.us repository index
(<https://raw.pixls.us/json/getrepository.php?set=all>). CC0 1.0 requires no
attribution; the source is recorded here for reproducibility.

## Notes

- `test_files/` is gitignored (`.gitignore`). Only these files (and this
  README) are tracked, force-added with `git add -f`; every other local sample
  stays untracked.
- `.gitattributes` marks `*.CRW`, `*.RAF` and `*.NEF` as binary so Git never
  normalizes their bytes. `Fujify.Tests/TestFixtureProvenanceTests.cs` verifies
  presence, length and SHA-256.
