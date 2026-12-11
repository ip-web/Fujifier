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
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// Installs the vendored Fotufilm stock registry and serves the preview-LUT composer.
    /// Headless service: the camera and GL wiring lands in a later step; nothing here touches
    /// the UI, the renderer, or the existing Fujifier real-time preview path.
    ///
    /// The stock profiles are CC BY-SA 4.0 (attributed in native/vendor/fotufilm/NOTICE);
    /// the engine tables are computed on device by the vendored Apache-2.0 Fotufilm core.
    /// </summary>
    internal sealed class FotufilmService
    {
        private const int PreviewLutCacheCapacity = 4;
        private const int CatalogueCacheCapacity = 16;

        public static FotufilmService Instance { get; } = new();

        private readonly object _installLock = new();
        private bool _installAttempted;
        private bool _installed;
        private string? _installError;

        private readonly object _cacheLock = new();
        private readonly Dictionary<(string Stock, string Document, bool Expand), FotufilmPreviewLut> _cache = new();
        private readonly Queue<(string Stock, string Document, bool Expand)> _cacheOrder = new();

        // The catalogue depends on the stock and the document (its medium and values), so both
        // form the key; a different stock or edit is a different entry. Bounded to keep the
        // per-slider-value documents from growing the cache without limit.
        private readonly object _catalogueLock = new();
        private readonly Dictionary<(string Stock, string Document), string> _catalogueCache = new();
        private readonly Queue<(string Stock, string Document)> _catalogueOrder = new();

        public bool IsAvailable => FotufilmNative.IsAvailable;

        public string? AvailabilityError => FotufilmNative.IsAvailable
            ? null
            : FotufilmNative.LoadError ?? "fotufilm_ffi is unavailable.";

        /// <summary>
        /// Registers the 47 vendored stock JSONs and the Rec.2020 reflectance prior exactly once.
        /// The grain bank persists under a temp directory. Returns false with a reason when the
        /// native library or the vendored assets are missing; never throws.
        /// </summary>
        public bool InstallOnce(out string? error)
        {
            lock (_installLock)
            {
                if (_installAttempted)
                {
                    error = _installError;
                    return _installed;
                }
                _installAttempted = true;
                _installed = TryInstallCore(out _installError);
                error = _installError;
                return _installed;
            }
        }

        private static bool TryInstallCore(out string? error)
        {
            try
            {
                if (!FotufilmNative.IsAvailable)
                {
                    error = FotufilmNative.LoadError ?? "fotufilm_ffi is unavailable.";
                    return false;
                }
                // Device packaging: the stock JSONs and the reflectance prior are
                // embedded in this assembly. The repository path is only a test/
                // source-checkout fallback for incremental builds.
                if (!FotufilmAssets.TryLoadEmbedded(out string[] stockJsons, out byte[] prior) &&
                    !TryLoadRepoAssets(out stockJsons, out prior, out error))
                {
                    return false;
                }
                string grainDirectory = Path.Combine(Path.GetTempPath(), "fujify-fotufilm-grain");
                Directory.CreateDirectory(grainDirectory);
                if (!FotufilmNative.TryInstall(stockJsons, prior, grainDirectory, out error))
                {
                    return false;
                }
                error = null;
                return true;
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"[FotufilmService] install failed: {exception.Message}");
                error = exception.Message;
                return false;
            }
        }

        private static bool TryLoadRepoAssets(out string[] stockJsons, out byte[] prior, out string? error)
        {
            stockJsons = Array.Empty<string>();
            prior = Array.Empty<byte>();
            string? root = FindRepoRoot();
            if (root == null)
            {
                error = "The repository root holding native/vendor/fotufilm/assets was not found.";
                return false;
            }
            string assets = Path.Combine(root, "native", "vendor", "fotufilm", "assets");
            string stocksDirectory = Path.Combine(assets, "stocks");
            string priorPath = Path.Combine(assets, "rec2020-reflectance-prior.coeff");
            if (!Directory.Exists(stocksDirectory) || !File.Exists(priorPath))
            {
                error = $"The vendored Fotufilm assets are incomplete under {assets}.";
                return false;
            }
            stockJsons = Directory.GetFiles(stocksDirectory, "*.json")
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(File.ReadAllText)
                .ToArray();
            if (stockJsons.Length == 0)
            {
                error = "No Fotufilm stock JSONs were found.";
                return false;
            }
            prior = File.ReadAllBytes(priorPath);
            error = null;
            return true;
        }

        /// <summary>The registered stocks, or null when the runtime could not be installed.</summary>
        public IReadOnlyList<FotufilmStockInfo>? Stocks()
        {
            if (!InstallOnce(out _)) return null;
            string? json = FotufilmNative.Stocks();
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                using var document = JsonDocument.Parse(json);
                var stocks = new List<FotufilmStockInfo>();
                foreach (JsonElement element in document.RootElement.EnumerateArray())
                {
                    string? id = ReadString(element, "id");
                    if (string.IsNullOrEmpty(id)) continue;
                    var papers = new List<string>();
                    if (element.TryGetProperty("papers", out JsonElement paperArray) &&
                        paperArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement paper in paperArray.EnumerateArray())
                        {
                            if (paper.ValueKind == JsonValueKind.String) papers.Add(paper.GetString()!);
                        }
                    }
                    stocks.Add(new FotufilmStockInfo(
                        id!,
                        ReadString(element, "name") ?? id!,
                        ReadString(element, "subtitle"),
                        ReadBool(element, "isMonochrome"),
                        ReadBool(element, "isReversal"),
                        ReadBool(element, "isReflectionPrint"),
                        ReadBool(element, "isExample"),
                        ReadString(element, "nativeFormat") ?? string.Empty,
                        ReadString(element, "defaultPaper"),
                        papers));
                }
                return stocks;
            }
            catch (JsonException exception)
            {
                Debug.WriteLine($"[FotufilmService] stocks JSON failed to parse: {exception.Message}");
                return null;
            }
        }

        /// <summary>The control catalogue for a stock under a document, as JSON; null on failure.</summary>
        public string? Catalogue(string stockId, string documentJson = "{}")
        {
            if (string.IsNullOrWhiteSpace(stockId)) return null;
            string document = string.IsNullOrWhiteSpace(documentJson) ? "{}" : documentJson;
            var key = (stockId, document);
            lock (_catalogueLock)
            {
                if (_catalogueCache.TryGetValue(key, out string? cached)) return cached;
            }

            if (!InstallOnce(out _)) return null;
            string? json = FotufilmNative.Catalogue(stockId, document);
            if (json == null) return null;

            lock (_catalogueLock)
            {
                if (!_catalogueCache.ContainsKey(key))
                {
                    _catalogueCache[key] = json;
                    _catalogueOrder.Enqueue(key);
                    while (_catalogueOrder.Count > CatalogueCacheCapacity)
                    {
                        _catalogueCache.Remove(_catalogueOrder.Dequeue());
                    }
                }
            }
            return json;
        }

        /// <summary>
        /// Builds (or returns the cached) 65^3 display-sRGB preview LUT for one stock and
        /// document. <paramref name="expandDisplayLinearToSceneLinear"/> selects the F-Log2
        /// look-parity input expansion for ISP-toned previews; it is part of the cache key.
        /// </summary>
        public bool TryComposePreviewLut(
            string stockId,
            string documentJson,
            bool expandDisplayLinearToSceneLinear,
            out FotufilmPreviewLut? lut,
            out string? error)
        {
            lut = null;
            error = null;
            if (string.IsNullOrWhiteSpace(stockId))
            {
                error = "A stock id is required.";
                return false;
            }
            string document = string.IsNullOrWhiteSpace(documentJson) ? "{}" : documentJson;
            var key = (stockId, document, expandDisplayLinearToSceneLinear);
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(key, out FotufilmPreviewLut? cached))
                {
                    lut = cached;
                    return true;
                }
            }

            if (!InstallOnce(out error)) return false;
            if (!FotufilmNative.TryBuildFrame(
                    stockId, document, FotufilmPreviewComposer.LutDimension,
                    FotufilmPreviewComposer.LutDimension, 0, meteringRgba: null,
                    meteringWidth: 0, meteringHeight: 0, sceneMetering: null,
                    out FotufilmBuiltFrame? frame, out error))
            {
                return false;
            }
            float[]? rgb = FotufilmPreviewComposer.Compose(
                frame!, expandDisplayLinearToSceneLinear, out error);
            if (rgb == null) return false;

            lut = new FotufilmPreviewLut(stockId, document, expandDisplayLinearToSceneLinear, rgb);
            lock (_cacheLock)
            {
                if (!_cache.ContainsKey(key))
                {
                    _cache[key] = lut;
                    _cacheOrder.Enqueue(key);
                    while (_cacheOrder.Count > PreviewLutCacheCapacity)
                    {
                        _cache.Remove(_cacheOrder.Dequeue());
                    }
                }
            }
            return true;
        }

        private static string? ReadString(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static bool ReadBool(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

        private static string? FindRepoRoot()
        {
            try
            {
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                while (directory != null)
                {
                    if (File.Exists(Path.Combine(directory.FullName, "FujifyNET.sln")) &&
                        Directory.Exists(Path.Combine(
                            directory.FullName, "native", "vendor", "fotufilm", "assets")))
                    {
                        return directory.FullName;
                    }
                    directory = directory.Parent;
                }
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"[FotufilmService] repo-root search failed: {exception.Message}");
            }
            return null;
        }
    }

    /// <summary>
    /// Reads the Fotufilm install assets embedded in the Fujifier assembly. The
    /// csproj globs the vendored stock JSONs and reflectance prior, so a device
    /// head needs no repository checkout or writable asset directory.
    /// </summary>
    internal static class FotufilmAssets
    {
        public const string StockResourcePrefix = "Fujifier.Fotufilm.stocks.";
        public const string PriorResourceName = "Fujifier.Fotufilm.rec2020-reflectance-prior.coeff";

        /// <summary>Loads every embedded stock JSON in ordinal name order plus the prior.</summary>
        public static bool TryLoadEmbedded(out string[] stockJsons, out byte[] prior)
        {
            stockJsons = Array.Empty<string>();
            prior = Array.Empty<byte>();
            try
            {
                var assembly = typeof(FotufilmAssets).Assembly;
                string[] names = assembly.GetManifestResourceNames()
                    .Where(name => name.StartsWith(StockResourcePrefix, StringComparison.Ordinal) &&
                                   name.EndsWith(".json", StringComparison.Ordinal))
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray();
                if (names.Length == 0) return false;

                var jsons = new string[names.Length];
                for (int i = 0; i < names.Length; i++)
                {
                    using Stream? stream = assembly.GetManifestResourceStream(names[i]);
                    if (stream == null) return false;
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    jsons[i] = reader.ReadToEnd();
                }

                using Stream? priorStream = assembly.GetManifestResourceStream(PriorResourceName);
                if (priorStream == null) return false;
                using var memory = new MemoryStream();
                priorStream.CopyTo(memory);

                stockJsons = jsons;
                prior = memory.ToArray();
                return prior.Length > 0;
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"[FotufilmAssets] embedded load failed: {exception.Message}");
                return false;
            }
        }
    }

    /// <summary>One registered Fotufilm stock as the C-ABI lists it.</summary>
    public sealed record FotufilmStockInfo(
        string Id,
        string Name,
        string? Subtitle,
        bool IsMonochrome,
        bool IsReversal,
        bool IsReflectionPrint,
        bool IsExample,
        string NativeFormat,
        string? DefaultPaper,
        IReadOnlyList<string> Papers);

    /// <summary>
    /// A composed 65^3 preview LUT in display sRGB, RGB interleaved
    /// `((blue * 65 + green) * 65 + red) * 3`, values in [0,1].
    /// </summary>
    public sealed record FotufilmPreviewLut(
        string StockId,
        string DocumentJson,
        bool ExpandDisplayLinearToSceneLinear,
        float[] Rgb)
    {
        public int Dimension => FotufilmPreviewComposer.LutDimension;
    }
}