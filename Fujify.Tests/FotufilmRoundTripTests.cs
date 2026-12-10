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
using System.IO;
using System.Linq;
using System.Text.Json;
using Fujify.Services.Camera.Fotufilm;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Headless runtime round-trip over the Fotufilm C-ABI: install the 47 vendored stocks
    /// and the reflectance prior, list them, read one catalogue, and build one frame from a
    /// tiny synthetic linear Rec.2020 image. Requires a locally built fotufilm_ffi.dll
    /// (scripts/build-fotufilm-ffi-windows.ps1); without it the test records the reason and
    /// passes — device/emulator coverage comes later.
    /// </summary>
    [Trait("Category", "Fast")]
    public class FotufilmRoundTripTests
    {
        private const int FrameEdge = 8;

        private readonly ITestOutputHelper _output;

        public FotufilmRoundTripTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void InstallStocksCatalogueAndBuildFrameRoundTrip()
        {
            if (!FotufilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: fotufilm_ffi is unavailable (" +
                                  (FotufilmNative.LoadError ?? "no load path") + ").");
                return;
            }

            string? root = FindRepoRoot();
            Assert.False(root is null, "The repository root holding the vendored Fotufilm assets was not found.");
            Assert.Equal(2, FotufilmNative.NativeAbi);

            string assets = Path.Combine(root!, "native", "vendor", "fotufilm", "assets");
            string[] stockPaths = Directory.GetFiles(Path.Combine(assets, "stocks"), "*.json");
            Assert.Equal(47, stockPaths.Length);
            string priorPath = Path.Combine(assets, "rec2020-reflectance-prior.coeff");
            Assert.True(File.Exists(priorPath), $"missing reflectance prior: {priorPath}");

            string grainDirectory = Path.Combine(
                Path.GetTempPath(), "fujify-fotufilm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(grainDirectory);
            try
            {
                string[] stockJsons = stockPaths.OrderBy(p => p, StringComparer.Ordinal)
                    .Select(File.ReadAllText)
                    .ToArray();
                byte[] prior = File.ReadAllBytes(priorPath);

                Assert.True(
                    FotufilmNative.TryInstall(stockJsons, prior, grainDirectory, out string? installError),
                    installError ?? "install returned false without a reason");

                string? stocksJson = FotufilmNative.Stocks();
                Assert.False(string.IsNullOrWhiteSpace(stocksJson), "ff_stocks returned nothing.");
                using var stocksDocument = JsonDocument.Parse(stocksJson!);
                List<JsonElement> stocks = stocksDocument.RootElement.EnumerateArray().ToList();
                Assert.Equal(47, stocks.Count);

                string? stockId = stocks
                    .Select(s => s.TryGetProperty("defaultPaper", out JsonElement paper) &&
                                 paper.ValueKind == JsonValueKind.String
                        ? (Id: s.GetProperty("id").GetString(), Paper: paper.GetString())
                        : (Id: s.GetProperty("id").GetString(), Paper: null))
                    .Where(s => !string.IsNullOrEmpty(s.Id) && !string.IsNullOrEmpty(s.Paper))
                    .Select(s => s.Id)
                    .FirstOrDefault();
                Assert.False(string.IsNullOrEmpty(stockId), "no registered stock offers a paper medium.");
                _output.WriteLine($"stock under test: {stockId}");

                string? catalogue = FotufilmNative.Catalogue(stockId!);
                Assert.False(string.IsNullOrWhiteSpace(catalogue), "ff_catalogue returned nothing.");
                using var catalogueDocument = JsonDocument.Parse(catalogue!);
                JsonElement catalogueRoot = catalogueDocument.RootElement;
                Assert.Equal(JsonValueKind.Object, catalogueRoot.ValueKind);
                Assert.Equal(stockId, catalogueRoot.GetProperty("stock").GetString());
                JsonElement controls = catalogueRoot.GetProperty("controls");
                Assert.Equal(JsonValueKind.Array, controls.ValueKind);
                int controlCount = controls.GetArrayLength();
                Assert.True(controlCount > 0, "the control catalogue is empty.");
                _output.WriteLine($"catalogue controls: {controlCount}");

                // A synthetic linear Rec.2020 image: a horizontal ramp around mid-grey so the
                // engine has real exposure-domain content to build its tables from.
                var metering = new float[FrameEdge * FrameEdge * 4];
                for (int y = 0; y < FrameEdge; y++)
                {
                    for (int x = 0; x < FrameEdge; x++)
                    {
                        float value = 0.02f + 0.06f * (x + y) / (2f * (FrameEdge - 1));
                        int at = (y * FrameEdge + x) * 4;
                        metering[at] = value;
                        metering[at + 1] = value * 0.9f;
                        metering[at + 2] = value * 0.8f;
                        metering[at + 3] = 1f;
                    }
                }

                Assert.True(
                    FotufilmNative.TryBuildFrame(
                        stockId!, "{}", FrameEdge, FrameEdge, 0, metering, FrameEdge, FrameEdge,
                        sceneMetering: null, out FotufilmBuiltFrame? frame, out string? buildError),
                    buildError ?? "build returned false without a reason");

                Assert.NotNull(frame);
                Assert.Equal(FotufilmNative.CubeFloats, frame!.Exposure.Length);
                Assert.Equal(FotufilmNative.CubeFloats, frame.FilmOutput.Length);
                Assert.NotNull(frame.PaperOutput);
                Assert.Equal(FotufilmNative.CubeFloats, frame.PaperOutput!.Length);
                Assert.Equal(FotufilmNative.ConfigurationCount, frame.Configuration.Length);
                Assert.Equal(FrameEdge, frame.FrameWidth);
                Assert.Equal(FrameEdge, frame.FrameHeight);

                AssertFiniteAndNonDegenerate(frame.Exposure, "exposure cube");
                AssertFiniteAndNonDegenerate(frame.FilmOutput, "film-output cube");
                AssertFiniteAndNonDegenerate(frame.PaperOutput, "paper-output cube");
                AssertFiniteAndNonDegenerate(frame.Configuration, "configuration");

                Assert.NotEqual(frame.Exposure, frame.FilmOutput);
                _output.WriteLine(
                    $"feature mask 0x{frame.FeatureMask:X8}, seed 0x{frame.Seed:X8}, " +
                    $"supports {frame.SpatialSupport}/{frame.LightSupport}/{frame.HalationSupport}, " +
                    $"halation radii {string.Join('/', frame.HalationPixelRadii)}");
            }
            finally
            {
                try
                {
                    Directory.Delete(grainDirectory, recursive: true);
                }
                catch (IOException)
                {
                    _output.WriteLine($"left the grain cache at {grainDirectory}");
                }
                catch (UnauthorizedAccessException)
                {
                    _output.WriteLine($"left the grain cache at {grainDirectory}");
                }
            }
        }

        private void AssertFiniteAndNonDegenerate(float[] values, string name)
        {
            float min = float.PositiveInfinity;
            float max = float.NegativeInfinity;
            double sum = 0;
            foreach (float value in values)
            {
                Assert.True(float.IsFinite(value), $"{name} holds a non-finite value.");
                min = Math.Min(min, value);
                max = Math.Max(max, value);
                sum += value;
            }
            _output.WriteLine(
                $"{name}: min {min:R}, max {max:R}, mean {sum / values.Length:R}, range {max - min:R}");
            Assert.True(max - min > 1e-6f, $"{name} is degenerate.");
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "native", "vendor", "fotufilm", "assets")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }
    }
}