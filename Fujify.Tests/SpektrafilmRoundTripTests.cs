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
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Fujify.Services.Camera.Spektrafilm;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Headless runtime round-trip over the Spektrafilm C-ABI: load the embedded
    /// shared/film/paper spectral models, generate the default 65^3 film and
    /// print LUTs, check the documented linear-ProPhoto domain, and optionally
    /// build the seven-table spatial graph. Requires a locally built
    /// spektrafilm_ffi.dll (scripts/build-spektrafilm-ffi-windows.ps1); without it
    /// the tests record the reason and pass — device coverage comes later.
    /// </summary>
    [Trait("Category", "Fast")]
    public class SpektrafilmRoundTripTests
    {
        private const string Film = "kodak_portra_400";
        private const string Paper = "kodak_portra_endura";

        private readonly ITestOutputHelper _output;

        public SpektrafilmRoundTripTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void GenerateFilmAndPrintTablesRoundTrip()
        {
            if (!SpektrafilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: spektrafilm_ffi is unavailable (" +
                                  (SpektrafilmNative.LoadError ?? "no load path") + ").");
                return;
            }
            Assert.Equal(2, SpektrafilmNative.NativeAbi);
            Assert.Equal(SpektrafilmNative.FilmCount, SpektrafilmNative.NativeFilmCount);

            var service = SpektrafilmService.Instance;
            Assert.True(
                service.TryGenerate(Film, Paper, out SpektrafilmGenerated? generated, out string? error),
                error);

            Assert.NotNull(generated);
            Assert.Equal(Film, generated!.FilmId);
            Assert.Equal(Paper, generated.PaperId);
            Assert.NotNull(generated.PrintTable);
            Assert.Null(generated.GraphTables);
            Assert.Equal(SpektrafilmNative.CubeFloats, generated.FilmTable.Length);
            Assert.Equal(SpektrafilmNative.CubeFloats, generated.PrintTable!.Length);

            AssertDomain(generated.FilmTable, "film");
            AssertDomain(generated.PrintTable, "print");
            AssertNeutralEndpoints(generated.FilmTable, "film");
            AssertNeutralEndpoints(generated.PrintTable, "print");
        }

        [Fact]
        public void GenerateIsDeterministicAcrossRuns()
        {
            if (!SpektrafilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: spektrafilm_ffi is unavailable (" +
                                  (SpektrafilmNative.LoadError ?? "no load path") + ").");
                return;
            }
            Assert.True(SpektrafilmAssets.TryLoadManifest(out SpektrafilmManifest? manifest, out string? error), error);
            Assert.NotNull(manifest);
            Assert.True(manifest!.Films.TryGetValue(Film, out SpektrafilmFilmEntry? film), "missing vendored film");
            Assert.True(manifest.Prints.TryGetValue(Paper, out SpektrafilmPrintEntry? paper), "missing vendored paper");
            Assert.True(SpektrafilmAssets.TryLoadModel(manifest.Shared, out byte[]? shared, out error), error);
            Assert.True(SpektrafilmAssets.TryLoadModel(film!.Model, out byte[]? filmBytes, out error), error);
            Assert.True(SpektrafilmAssets.TryLoadModel(paper!.Model, out byte[]? paperBytes, out error), error);

            string sharedKey = SpektrafilmModelKeys.Shared(manifest);
            string modelFilmKey = SpektrafilmModelKeys.ModelFilm(sharedKey, film.Model, positive: false);
            string filmKey = SpektrafilmModelKeys.FilmStage(modelFilmKey, directScan: false);
            var options = SpektrafilmOptions.CreateDefault();
            var request = new SpektrafilmGenerateRequest(
                sharedKey, filmKey, shared!, filmBytes!, Paper, paperBytes!,
                Positive: false, DirectScan: false, BuildFilm: true, BuildPrint: true,
                options.FilmOptions, options.PrintOptions, options.FilmDyeOrder, options.PaperDyeOrder,
                options.ScanOptions, BuildGraph: false, NeedsGlare: false, NeedsGrain: false);

            Assert.True(SpektrafilmNative.TryGenerate(request, out float[][] first, out error), error);
            Assert.True(SpektrafilmNative.TryGenerate(request, out float[][] second, out error), error);
            Assert.Equal(first.Length, second.Length);
            for (int i = 0; i < first.Length; i++)
            {
                Assert.Equal(first[i].Length, second[i].Length);
                Assert.Equal(Hash(first[i]), Hash(second[i]));
            }
            _output.WriteLine("Deterministic film hash " + Hash(first[0]) + ", print hash " + Hash(first[1]));
        }

        [Fact]
        public void GenerateSpatialGraphRoundTrip()
        {
            if (!SpektrafilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: spektrafilm_ffi is unavailable (" +
                                  (SpektrafilmNative.LoadError ?? "no load path") + ").");
                return;
            }
            var service = SpektrafilmService.Instance;
            Assert.True(
                service.TryGenerate(
                    Film, Paper, SpektrafilmOptions.CreateDefault(), buildGraph: true,
                    out SpektrafilmGenerated? generated, out string? error),
                error);

            Assert.NotNull(generated);
            Assert.NotNull(generated!.PrintTable);
            Assert.NotNull(generated.GraphTables);
            Assert.Equal(7, generated.GraphTables!.Length);
            int index = 2;
            foreach (float[] table in generated.GraphTables)
            {
                Assert.NotNull(table);
                Assert.True(table.All(float.IsFinite), $"graph table {index} has a non-finite value");
                _output.WriteLine($"graph table {index}: {table.Length} floats");
                index++;
            }
            AssertDomain(generated.FilmTable, "film");
            AssertDomain(generated.PrintTable, "print");
        }

        [Fact]
        public void EmbeddedModelsAreBundled()
        {
            string[] names = typeof(SpektrafilmService).Assembly.GetManifestResourceNames();
            Assert.Contains("Fujifier.Spektrafilm.manifest.json", names);
            Assert.Contains("Fujifier.Spektrafilm.model.shared.spkm", names);
            Assert.Contains($"Fujifier.Spektrafilm.model.{Film}.spkm", names);
            Assert.Contains($"Fujifier.Spektrafilm.model.{Paper}.spkm", names);

            SpektrafilmManifest? manifest = SpektrafilmService.Instance.Manifest;
            Assert.NotNull(manifest);
            Assert.Equal(4, manifest!.SchemaVersion);
            Assert.Equal(65, manifest.LutSize);
            Assert.Equal(20, manifest.Films.Count);
            Assert.Equal(8, manifest.Prints.Count);
            Assert.Equal(SpektrafilmNative.FilmCount, manifest.Films.Count + manifest.Prints.Count);
        }

        private void AssertDomain(float[] table, string which)
        {
            float min = float.MaxValue, max = float.MinValue;
            for (int i = 0; i < table.Length; i += 4)
            {
                float r = table[i], g = table[i + 1], b = table[i + 2], a = table[i + 3];
                Assert.True(float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b) && float.IsFinite(a),
                    $"{which} table has a non-finite value at texel {i / 4}");
                Assert.Equal(1f, a);
                Assert.InRange(r, 0f, 1f);
                Assert.InRange(g, 0f, 1f);
                Assert.InRange(b, 0f, 1f);
                min = Math.Min(min, Math.Min(r, Math.Min(g, b)));
                max = Math.Max(max, Math.Max(r, Math.Max(g, b)));
            }
            _output.WriteLine($"{which} table: rgb range [{min:F4}, {max:F4}]");
        }

        private void AssertNeutralEndpoints(float[] table, string which)
        {
            (float r, float g, float b) Texel(int r, int g, int b)
            {
                int offset = ((b * 65 + g) * 65 + r) * 4;
                return (table[offset], table[offset + 1], table[offset + 2]);
            }

            var black = Texel(0, 0, 0);
            var center = Texel(32, 32, 32);
            var white = Texel(64, 64, 64);
            _output.WriteLine($"{which} black {black.r:F4}/{black.g:F4}/{black.b:F4}, " +
                              $"center {center.r:F4}/{center.g:F4}/{center.b:F4}, " +
                              $"white {white.r:F4}/{white.g:F4}/{white.b:F4}");

            Assert.InRange(black.r + black.g + black.b, 0f, 0.75f);
            Assert.InRange(white.r + white.g + white.b, 2.25f, 3f);
            Assert.InRange(center.r + center.g + center.b, 0.3f, 2.7f);
        }

        private static string Hash(float[] values) =>
            Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(values.AsSpan()))).ToLowerInvariant();
    }
}
