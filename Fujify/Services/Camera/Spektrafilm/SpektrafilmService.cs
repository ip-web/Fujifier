/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// Headless Spektrafilm generation: resolves a film (and optional print paper)
    /// from the embedded spectral models and builds the 65^3 RGBA tables with the
    /// default upstream tuning. The camera, renderer and UI are wired in a later
    /// step; nothing here touches them.
    ///
    /// The engine profiles are CC BY-SA 4.0 and the colour-science constants
    /// BSD-3; both are attributed in THIRD_PARTY_NOTICES.md and beside the code.
    /// </summary>
    internal sealed class SpektrafilmService
    {
        private const int CacheCapacity = 4;
        private const int PreviewCacheCapacity = 4;

        public static SpektrafilmService Instance { get; } = new();

        private readonly object _cacheLock = new();
        private readonly Dictionary<string, SpektrafilmGenerated> _cache = new(StringComparer.Ordinal);
        private readonly Queue<string> _cacheOrder = new();

        private readonly object _previewCacheLock = new();
        private readonly Dictionary<string, SpektrafilmPreviewLut> _previewCache = new(StringComparer.Ordinal);
        private readonly Queue<string> _previewCacheOrder = new();

        private readonly object _modelLock = new();
        private readonly Dictionary<string, byte[]> _models = new(StringComparer.Ordinal);
        private SpektrafilmManifest? _manifest;
        private string? _manifestError;
        private bool _manifestAttempted;

        private readonly object _generateLock = new();

        public bool IsAvailable => SpektrafilmNative.IsAvailable;

        public string? AvailabilityError => SpektrafilmNative.IsAvailable
            ? null
            : SpektrafilmNative.LoadError ?? "spektrafilm_ffi is unavailable.";

        /// <summary>The vendored manifest, or null when the assets are missing.</summary>
        public SpektrafilmManifest? Manifest
        {
            get
            {
                EnsureManifest(out SpektrafilmManifest? manifest, out _);
                return manifest;
            }
        }

        /// <summary>
        /// Builds the film and print tables for a film and paper with the default
        /// tuning. Pass a null paper for a direct scan (required for positive
        /// films). Results are cached by film/paper/options.
        /// </summary>
        public bool TryGenerate(
            string filmId,
            string? paperId,
            out SpektrafilmGenerated? result,
            out string? error) =>
            TryGenerate(filmId, paperId, SpektrafilmOptions.CreateDefault(), buildGraph: false, out result, out error);

        public bool TryGenerate(
            string filmId,
            string? paperId,
            SpektrafilmOptions options,
            bool buildGraph,
            out SpektrafilmGenerated? result,
            out string? error)
        {
            result = null;
            if (!IsAvailable)
            {
                error = AvailabilityError;
                return false;
            }
            if (SpektrafilmNative.NativeAbi != SpektrafilmNative.AbiVersion)
            {
                error = $"spektrafilm_ffi is ABI v{SpektrafilmNative.NativeAbi}, expected v{SpektrafilmNative.AbiVersion}.";
                return false;
            }
            if (!EnsureManifest(out SpektrafilmManifest? manifest, out error) || manifest == null)
            {
                return false;
            }
            if (!manifest.Films.TryGetValue(filmId, out SpektrafilmFilmEntry? film))
            {
                error = $"Unknown Spektrafilm film '{filmId}' ({manifest.Films.Count} vendored).";
                return false;
            }
            SpektrafilmPrintEntry? paper = null;
            if (paperId != null && !manifest.Prints.TryGetValue(paperId, out paper))
            {
                error = $"Unknown Spektrafilm paper '{paperId}' ({manifest.Prints.Count} vendored).";
                return false;
            }

            bool positive = string.Equals(film.Type, "positive", StringComparison.OrdinalIgnoreCase);
            bool directScan = paper == null;
            if (positive && !directScan)
            {
                error = $"A positive film ({filmId}) is scanned directly; pick no print paper.";
                return false;
            }

            string sharedKey = SpektrafilmModelKeys.Shared(manifest);
            string modelFilmKey = SpektrafilmModelKeys.ModelFilm(sharedKey, film.Model, positive);
            string filmKey = SpektrafilmModelKeys.FilmStage(modelFilmKey, directScan);
            string? printKey = paper == null
                ? null
                : SpektrafilmModelKeys.PrintStage(modelFilmKey, paperId!, paper.Model);
            string cacheKey = $"{filmKey}|{printKey}|{options.CacheKey()}|graph={buildGraph}";

            lock (_cacheLock)
            {
                if (_cache.TryGetValue(cacheKey, out SpektrafilmGenerated? cached))
                {
                    result = cached;
                    error = null;
                    return true;
                }
            }

            // One generation at a time; the native bridge serializes its model
            // cache anyway, and a miss must not race two full builds.
            lock (_generateLock)
            {
                lock (_cacheLock)
                {
                    if (_cache.TryGetValue(cacheKey, out SpektrafilmGenerated? cached))
                    {
                        result = cached;
                        error = null;
                        return true;
                    }
                }

                if (!TryLoadModel(manifest.Shared, out byte[]? sharedData, out error) ||
                    !TryLoadModel(film.Model, out byte[]? filmData, out error))
                {
                    return false;
                }
                byte[]? paperBytes = paper == null ? null : LoadModelBytes(paper.Model, out error);
                if (paper != null && paperBytes == null) return false;

                var request = new SpektrafilmGenerateRequest(
                    sharedKey,
                    filmKey,
                    sharedData!,
                    filmData!,
                    paper != null ? paperId : null,
                    paperBytes,
                    Positive: positive,
                    DirectScan: directScan,
                    BuildFilm: true,
                    BuildPrint: paper != null,
                    options.FilmOptions,
                    options.PrintOptions,
                    options.FilmDyeOrder,
                    options.PaperDyeOrder,
                    options.ScanOptions,
                    BuildGraph: buildGraph,
                    NeedsGlare: false,
                    NeedsGrain: false);

                long started = Stopwatch.GetTimestamp();
                if (!SpektrafilmNative.TryGenerate(request, out float[][] tables, out error))
                {
                    return false;
                }

                int expected = buildGraph ? 9 : 2;
                if (tables.Length != expected)
                {
                    error = $"The Spektrafilm engine returned {tables.Length} tables, expected {expected}.";
                    return false;
                }
                if (!ValidateLut(tables[0], "film", out error))
                {
                    return false;
                }
                if (paper != null && !ValidateLut(tables[1], "print", out error))
                {
                    return false;
                }
                if (buildGraph)
                {
                    for (int i = 2; i < tables.Length; i++)
                    {
                        if (tables[i].Any(value => !float.IsFinite(value)))
                        {
                            error = $"The Spektrafilm graph table {i} has non-finite values.";
                            return false;
                        }
                    }
                }

                result = new SpektrafilmGenerated(
                    filmKey,
                    printKey,
                    filmId,
                    paperId,
                    tables[0],
                    paper != null ? tables[1] : null,
                    buildGraph ? tables.Skip(2).ToArray() : null);

                lock (_cacheLock)
                {
                    _cache[cacheKey] = result;
                    _cacheOrder.Enqueue(cacheKey);
                    while (_cacheOrder.Count > CacheCapacity)
                    {
                        _cache.Remove(_cacheOrder.Dequeue());
                    }
                }

                double elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                Debug.WriteLine($"[SpektrafilmService] generated film={filmId} paper={paperId ?? "-"} " +
                                $"graph={buildGraph} in {elapsedMs:F0}ms");
                error = null;
                return true;
            }
        }

        /// <summary>
        /// Builds (or returns the cached) 65^3 display-sRGB preview LUT for one film and
        /// print paper. A null paper performs a direct scan, which positive films require.
        /// The pointwise composition is described in <see cref="SpektrafilmPreviewComposer"/>;
        /// results are cached by film/paper/options.
        /// </summary>
        public bool TryComposePreviewLut(
            string filmId,
            string? paperId,
            out SpektrafilmPreviewLut? lut,
            out string? error) =>
            TryComposePreviewLut(filmId, paperId, SpektrafilmOptions.CreateDefault(), out lut, out error);

        public bool TryComposePreviewLut(
            string filmId,
            string? paperId,
            SpektrafilmOptions options,
            out SpektrafilmPreviewLut? lut,
            out string? error)
        {
            lut = null;
            string optionsKey = options.CacheKey();
            string cacheKey = $"{filmId}|{paperId ?? "-"}|{optionsKey}";
            lock (_previewCacheLock)
            {
                if (_previewCache.TryGetValue(cacheKey, out SpektrafilmPreviewLut? cached))
                {
                    lut = cached;
                    error = null;
                    return true;
                }
            }

            if (!TryGenerate(filmId, paperId, options, buildGraph: false,
                    out SpektrafilmGenerated? generated, out error) || generated == null)
            {
                return false;
            }
            float[]? rgb = SpektrafilmPreviewComposer.Compose(generated, out error);
            if (rgb == null) return false;

            lut = new SpektrafilmPreviewLut(filmId, paperId, optionsKey, rgb);
            lock (_previewCacheLock)
            {
                if (!_previewCache.ContainsKey(cacheKey))
                {
                    _previewCache[cacheKey] = lut;
                    _previewCacheOrder.Enqueue(cacheKey);
                    while (_previewCacheOrder.Count > PreviewCacheCapacity)
                    {
                        _previewCache.Remove(_previewCacheOrder.Dequeue());
                    }
                }
            }
            Debug.WriteLine($"[SpektrafilmService] composed preview film={filmId} paper={paperId ?? "-"} " +
                            $"{SpektrafilmPreviewComposer.LutDimension}^3 display sRGB");
            error = null;
            return true;
        }

        private bool TryLoadModel(SpektrafilmModelEntry entry, out byte[]? data, out string? error)
        {
            data = LoadModelBytes(entry, out error);
            return data != null;
        }

        private byte[]? LoadModelBytes(SpektrafilmModelEntry entry, out string? error)
        {
            lock (_modelLock)
            {
                if (_models.TryGetValue(entry.Sha256, out byte[]? cached))
                {
                    error = null;
                    return cached;
                }
            }
            if (!SpektrafilmAssets.TryLoadModel(entry, out byte[]? data, out error) || data == null)
            {
                return null;
            }
            lock (_modelLock)
            {
                _models[entry.Sha256] = data;
            }
            return data;
        }

        private bool EnsureManifest(out SpektrafilmManifest? manifest, out string? error)
        {
            lock (_modelLock)
            {
                if (_manifestAttempted)
                {
                    manifest = _manifest;
                    error = _manifestError;
                    return manifest != null;
                }
                _manifestAttempted = true;
                if (SpektrafilmAssets.TryLoadManifest(out _manifest, out string? failure))
                {
                    // Cross-check the native count so a stale embedded model set is
                    // reported instead of silently generating from fewer films.
                    int nativeCount = SpektrafilmNative.NativeFilmCount;
                    if (nativeCount != 0 && _manifest != null &&
                        nativeCount != _manifest.Films.Count + _manifest.Prints.Count)
                    {
                        Debug.WriteLine($"[SpektrafilmService] film count mismatch: native {nativeCount}, " +
                                        $"assets {_manifest.Films.Count + _manifest.Prints.Count}");
                    }
                    _manifestError = null;
                }
                else
                {
                    _manifestError = failure;
                }
                manifest = _manifest;
                error = _manifestError;
                return manifest != null;
            }
        }

        private static bool ValidateLut(float[] table, string which, out string? error)
        {
            if (table.Length != SpektrafilmNative.CubeFloats)
            {
                error = $"The Spektrafilm {which} table has {table.Length} floats, expected {SpektrafilmNative.CubeFloats}.";
                return false;
            }
            for (int i = 0; i < table.Length; i += 4)
            {
                float r = table[i], g = table[i + 1], b = table[i + 2], a = table[i + 3];
                if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b) || !float.IsFinite(a))
                {
                    error = $"The Spektrafilm {which} table has a non-finite value.";
                    return false;
                }
                if (a != 1f || r < 0f || r > 1f || g < 0f || g > 1f || b < 0f || b > 1f)
                {
                    error = $"The Spektrafilm {which} table has an out-of-domain value.";
                    return false;
                }
            }
            error = null;
            return true;
        }

        /// <summary>
        /// The default print paper for a negative film; the same paper the upstream
        /// Photon Camera app falls back to. Positive (reversal) films scan directly
        /// and take no paper.
        /// </summary>
        public const string DefaultPaperId = "kodak_portra_endura";

        /// <summary>The vendored film ids with display names, sorted by id.</summary>
        public IReadOnlyList<SpektrafilmFilmInfo> Films()
        {
            SpektrafilmManifest? manifest = Manifest;
            if (manifest == null) return Array.Empty<SpektrafilmFilmInfo>();
            return SpektrafilmAssets.FilmIds(manifest)
                .Select(id => new SpektrafilmFilmInfo(
                    id,
                    FilmDisplayName(id),
                    string.Equals(manifest.Films[id].Type, "positive", StringComparison.OrdinalIgnoreCase)))
                .ToArray();
        }

        /// <summary>The vendored print-paper ids with display names, sorted by id.</summary>
        public IReadOnlyList<SpektrafilmPaperInfo> Papers()
        {
            SpektrafilmManifest? manifest = Manifest;
            if (manifest == null) return Array.Empty<SpektrafilmPaperInfo>();
            return SpektrafilmAssets.PrintIds(manifest)
                .Select(id => new SpektrafilmPaperInfo(id, PaperDisplayName(id)))
                .ToArray();
        }

        /// <summary>
        /// True for a reversal film that scans directly; such a film must be
        /// generated with no print paper. Reads the vendored manifest type and
        /// falls back to the known set when the assets are unavailable.
        /// </summary>
        public bool IsPositiveFilm(string? filmId)
        {
            if (string.IsNullOrWhiteSpace(filmId)) return false;
            SpektrafilmManifest? manifest = Manifest;
            if (manifest != null && manifest.Films.TryGetValue(filmId!, out SpektrafilmFilmEntry? film))
            {
                return string.Equals(film.Type, "positive", StringComparison.OrdinalIgnoreCase);
            }
            return KnownPositiveFilms.Contains(filmId!);
        }

        /// <summary>The print paper a film needs, or null when it scans directly.</summary>
        public string? RequiredPaper(string? filmId) =>
            IsPositiveFilm(filmId) ? null : DefaultPaperId;

        public static string FilmDisplayName(string id) =>
            FilmDisplayNames.TryGetValue(id, out string? name)
                ? name
                : string.Join(' ', id.Split('_', StringSplitOptions.RemoveEmptyEntries));

        public static string PaperDisplayName(string id) =>
            PaperDisplayNames.TryGetValue(id, out string? name)
                ? name
                : string.Join(' ', id.Split('_', StringSplitOptions.RemoveEmptyEntries));

        private static readonly HashSet<string> KnownPositiveFilms = new(StringComparer.Ordinal)
        {
            "fujifilm_provia_100f",
            "fujifilm_velvia_100",
            "kodak_ektachrome_100",
            "kodak_kodachrome_64"
        };

        // Brand names mirror the upstream SpectralFilmUiInfo; they are product
        // identifiers, not translatable UI copy.
        private static readonly Dictionary<string, string> FilmDisplayNames = new(StringComparer.Ordinal)
        {
            ["fujifilm_c200"] = "Fujifilm C200",
            ["fujifilm_pro_400h"] = "Fujifilm Pro 400H",
            ["fujifilm_provia_100f"] = "Fujifilm Provia 100F",
            ["fujifilm_velvia_100"] = "Fujifilm Velvia 100",
            ["fujifilm_xtra_400"] = "Fujifilm Superia X-TRA 400",
            ["kodak_ektachrome_100"] = "Kodak Ektachrome 100",
            ["kodak_ektar_100"] = "Kodak Ektar 100",
            ["kodak_gold_200"] = "Kodak Gold 200",
            ["kodak_kodachrome_64"] = "Kodak Kodachrome 64",
            ["kodak_portra_160"] = "Kodak Portra 160",
            ["kodak_portra_400"] = "Kodak Portra 400",
            ["kodak_portra_800"] = "Kodak Portra 800",
            ["kodak_portra_800_push1"] = "Kodak Portra 800 Push 1",
            ["kodak_portra_800_push2"] = "Kodak Portra 800 Push 2",
            ["kodak_ultramax_400"] = "Kodak UltraMax 400",
            ["kodak_verita_200d"] = "Kodak Vericolor II 200D",
            ["kodak_vision3_200t"] = "Kodak Vision3 200T",
            ["kodak_vision3_250d"] = "Kodak Vision3 250D",
            ["kodak_vision3_500t"] = "Kodak Vision3 500T",
            ["kodak_vision3_50d"] = "Kodak Vision3 50D"
        };

        private static readonly Dictionary<string, string> PaperDisplayNames = new(StringComparer.Ordinal)
        {
            ["fujifilm_crystal_archive_typeii"] = "Fujifilm Crystal Archive Type II",
            ["kodak_2383"] = "Kodak 2383 Color Print",
            ["kodak_2393"] = "Kodak 2393 Color Print",
            ["kodak_ektacolor_edge"] = "Kodak Ektacolor Edge",
            ["kodak_endura_premier"] = "Kodak Endura Premier",
            ["kodak_portra_endura"] = "Kodak Portra Endura",
            ["kodak_supra_endura"] = "Kodak Supra Endura",
            ["kodak_ultra_endura"] = "Kodak Ultra Endura"
        };
    }

    /// <summary>
    /// One generated stage pair: the film LUT, the optional print LUT, and the
    /// seven spatial graph tables when requested. Linear ProPhoto RGB, 65^3 RGBA.
    /// </summary>
    internal sealed record SpektrafilmGenerated(
        string FilmKey,
        string? PrintKey,
        string FilmId,
        string? PaperId,
        float[] FilmTable,
        float[]? PrintTable,
        float[][]? GraphTables);

    /// <summary>
    /// A composed 65^3 preview LUT in display sRGB, RGB interleaved
    /// `((blue * 65 + green) * 65 + red) * 3`, values in [0,1].
    /// </summary>
    public sealed record SpektrafilmPreviewLut(
        string FilmId,
        string? PaperId,
        string OptionsKey,
        float[] Rgb)
    {
        public int Dimension => SpektrafilmPreviewComposer.LutDimension;
    }

    /// <summary>One selectable film with its display name and reversal flag.</summary>
    internal sealed record SpektrafilmFilmInfo(string Id, string DisplayName, bool IsPositive);

    /// <summary>One selectable print paper with its display name.</summary>
    internal sealed record SpektrafilmPaperInfo(string Id, string DisplayName);
}
