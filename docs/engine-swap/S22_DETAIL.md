# S22 — Detail-stage cache and the mobile policy

A full open now keeps the last detail-stage result, keyed by the white
balance and the detail/noise/defringe settings, so a full-resolution
drag does not re-run noise, local contrast and defringe every tick. The
cache has an explicit byte budget and evicts an over-budget result. The
interactive memory policy is a capability, not a platform check: below
the budget an interactive open uses the reduced picture, and
full-resolution detail belongs to export.

The default Fujify engine is byte-identical.

## Cache

`preview::develop_working` runs the detail stages as before, then
stores the result in `GcImage`:

| Item | Value |
|---|---|
| Scope | one entry per full open; the reduced open has no cache |
| Key | JSON hash of `white_balance`, `noise`, `detail`, `lens` (defringe and its windows) |
| Value | `Arc<WorkingImage>` linear Rec.2020, after WB shift and the stages |
| Default budget | 512 MiB (`GC_DEFAULT_DETAIL_CACHE_BUDGET_BYTES`) |
| Eviction | an entry larger than the budget is not kept; the previous entry is dropped |
| Reporting | `gc_image_memory` includes the cache; `gc_image_detail_cache_info` returns bytes, hits, misses and the budget |

Geometry is applied after the cache point, so changing a crop or a
quarter turn does not evict the detail result. A white-balance change
does, because its key is part of the entry.

## Interactive policy in code

- `RenderEngineCapabilities.InteractiveDetailBudgetBytes` is the budget
  a view can read. The default is `long.MaxValue` (desktop).
- `GreyCardRenderEngine(long interactiveDetailBudgetBytes)` passes a
  finite value to `gc_set_detail_budget` and reports it in the
  capability. A mobile head constructs the engine with its own value;
  no view checks the platform.
- `GreyCardRenderEngine.OpenAsync` probes the file's full dimensions
  when a finite budget is set and `DecodeFullResolution` is requested.
  If the projected working set (`width · height · 12`) is over the
  budget, it opens the reduced, binned picture instead. The reduced
  picture is what interacts; a full-resolution request is left to an
  engine without the cap (the export rail, out of S22 scope).

Measured: a 48 MB budget on the 26 MP X-T4 opens 2080 × 1386
(33.0 MB), `HasFullResolution = false`.

## Measurements

Release, Windows x64. Stage times from `gc_debug_stage`; the cache entry
is `width · height · 12` bytes. "Without cache" is the sum of the stages
a full detail edit runs; "with cache" is the copy of the cached result.

| Size | Cache entry | Budget | With cache (copy) | Without: texture | clarity | defringe | denoise | detail edit, no cache |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 12 MP (4000×3000) | 137.3 MB | kept | 41.6 ms | 114.1 ms | 92.3 ms | 194.6 ms | 479.8 ms | 881 ms |
| 24 MP (6000×4000) | 274.7 MB | kept | 81.1 ms | 222.1 ms | 184.0 ms | 384.0 ms | 964.4 ms | 1755 ms |
| 45 MP (8192×5472) | 513.0 MB | **over 512 MB, not kept** | 160.6 ms | 414.8 ms | 300.2 ms | 743.7 ms | 1808.1 ms | 3308 ms |

"Detail edit" is texture + clarity + defringe + denoise. At 12 MP the
cache turns an 881 ms drag into a 42 ms copy (21×); at 24 MP, 1755 ms
into 81 ms (22×); at 45 MP the entry is 1 MiB over the default budget,
so it is not kept and the drag pays 3.3 s every tick. Raising the
default budget to 640 MiB would keep the 45 MP entry; the trade is a
513 MB resident buffer.

Peak working set:

| Size | Without cache, peak | With cache, held |
|---|---:|---:|
| 12 MP | 323.6 MB (texture) to 479.8 MB (denoise) incremental | 137.3 MB |
| 24 MP | 641.3 MB to 964.4 MB | 274.7 MB |
| 45 MP | 1198 MB to 1808 MB | 513 MB (not kept) |

The cache is the smaller peak: it reuses the developed picture instead
of the stage's own copy plus bands.

## Tests

`GreyCardDetailCacheTests`:

1. a 48 MB budget opens the reduced picture (2080 × 1386, 33 MB, not
   full resolution) and the capability reports the budget;
2. a full open caches the first detail result (miss 1, 297.1 MB on the
   X-T4), serves the same edit from the cache (hit 1), reruns on a
   changed Texture (miss 2), and serves that (hit 2);
3. setting the native budget to 1 MB makes the next result over budget:
   bytes 0, the following render misses again (misses 4, hits 2).

`GreyCardDetailCacheTimingTests` (gated by `FUJIFY_S22_TIMING=1`)
produces the table above.

## Risks and limits

- The cache holds one result; alternating two detail settings misses
  every time.
- The key covers white balance, noise, detail and lens, not the camera
  profile. The diagnostic profile override is set before the first
  develop; a future profile switch must clear the cache.
- 45 MP is just over the 512 MiB default (513.0 MiB); the policy is the
  budget, not the camera, so the behaviour is explicit.
- Stage timings are single-thread diagnostic stages. The real finish
  parallelises, but the relative cache benefit is the point.
- The export rail is not wired to the GreyCard engine in S22; the
  full-resolution path is the engine without the interactive cap.

## Default engine

No Fujify render code changed. The default-engine hashes are the S14
values and were reproduced by the final runs:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```