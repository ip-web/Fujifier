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
using System.Linq;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Headless checks of the Fotufilm preview-LUT composer and its color contract. The native
    /// round-trip cases need a locally built fotufilm_ffi.dll
    /// (scripts/build-fotufilm-ffi-windows.ps1); without it they record the reason and pass.
    /// The color-contract case is pure math and always runs.
    /// </summary>
    [Trait("Category", "Fast")]
    public class FotufilmPreviewLutTests
    {
        private const int Side = 65;

        private readonly ITestOutputHelper _output;

        public FotufilmPreviewLutTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void ColorContractMatchesReferenceVectors()
        {
            // sRGB EOTF / OETF (IEC 61966-2-1).
            AssertNear(0.0031308f, FotufilmColorContract.SrgbToLinear(0.04045f), 2e-5f);
            AssertNear(0.21404114f, FotufilmColorContract.SrgbToLinear(0.5f), 2e-5f);
            AssertNear(1f, FotufilmColorContract.SrgbToLinear(1f), 1e-6f);
            AssertNear(0f, FotufilmColorContract.SrgbToLinear(0f), 1e-6f);
            AssertNear(0.04045f, FotufilmColorContract.LinearToSrgb(0.0031308f), 2e-5f);
            AssertNear(0.5f, FotufilmColorContract.LinearToSrgb(0.21404114f), 2e-5f);
            AssertNear(0.46135613f, FotufilmColorContract.LinearToSrgb(0.18f), 2e-5f);
            AssertNear(0f, FotufilmColorContract.LinearToSrgb(-0.01f), 1e-6f);
            AssertNear(1f, FotufilmColorContract.LinearToSrgb(1.2f), 1e-6f);

            // Linear sRGB -> linear Rec.2020: white is preserved, primaries rotate.
            FotufilmColorContract.DisplaySrgbToSceneLinearRec2020(1f, 1f, 1f, expandDisplayLinear: false,
                out float wr, out float wg, out float wb);
            AssertNear(1f, wr, 2e-5f);
            AssertNear(1f, wg, 2e-5f);
            AssertNear(1f, wb, 2e-5f);
            FotufilmColorContract.DisplaySrgbToSceneLinearRec2020(1f, 0f, 0f, expandDisplayLinear: false,
                out float rr, out float rg, out float rb);
            AssertNear(FLog2ColorPipeline.M00, rr, 1e-6f);
            AssertNear(FLog2ColorPipeline.M10, rg, 1e-6f);
            AssertNear(FLog2ColorPipeline.M20, rb, 1e-6f);

            // Look-parity expansion: anchored at 18% and 8.5x at display white.
            AssertNear(0f, FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(0f), 1e-6f);
            AssertNear(0.18f, FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(0.18f), 1e-5f);
            AssertNear(8.5f, FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(1f), 1e-4f);
            float previous = -1f;
            for (int i = 0; i <= 64; i++)
            {
                float expanded = FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(i / 64f);
                Assert.True(expanded >= previous, $"expansion is not monotonic at {i}/64");
                previous = expanded;
            }

            // Linear Display P3 (D65) -> linear sRGB (D65): a pure change of basis, white and
            // greys fixed, P3 red outside the sRGB gamut as the known matrix says.
            FotufilmColorContract.DisplayP3ToSrgb(1f, 1f, 1f, out float pr, out float pg, out float pb);
            AssertNear(1f, pr, 2e-6f);
            AssertNear(1f, pg, 2e-6f);
            AssertNear(1f, pb, 2e-6f);
            FotufilmColorContract.DisplayP3ToSrgb(0.3f, 0.3f, 0.3f, out float nr, out float ng, out float nb);
            AssertNear(0.3f, nr, 1e-6f);
            AssertNear(0.3f, ng, 1e-6f);
            AssertNear(0.3f, nb, 1e-6f);
            FotufilmColorContract.DisplayP3ToSrgb(1f, 0f, 0f, out float xr, out float xg, out float xb);
            AssertNear(1.22494018f, xr, 1e-6f);
            AssertNear(-0.042056955f, xg, 1e-6f);
            AssertNear(-0.019637555f, xb, 1e-6f);

            // The stored finish clamps to the display box after the matrix.
            FotufilmColorContract.FinishDisplaySrgb(1f, 0f, 0f, out float fr, out float fg, out float fb);
            AssertNear(1f, fr, 1e-6f);
            AssertNear(0f, fg, 1e-6f);
            AssertNear(0f, fb, 1e-6f);
            FotufilmColorContract.FinishDisplaySrgb(-0.2f, -0.2f, -0.2f,
                out float br, out float bg, out float bb);
            AssertNear(0f, br, 1e-6f);
            AssertNear(0f, bg, 1e-6f);
            AssertNear(0f, bb, 1e-6f);
        }

        [Fact]
        public void CubeSamplerMatchesAffineAnalyticAndEditorSampler()
        {
            // Tetrahedral interpolation is exact for affine fields, so this pins the shader's
            // lut_sample corner selection, axis order and RGBA layout ((z*33+y)*33+x)*4 against
            // both the analytic value and the editor's independently written sampler.
            const int n = 33;
            var rgba = new float[n * n * n * 4];
            var rgb = new float[n * n * n * 3];
            for (int z = 0; z < n; z++)
            {
                for (int y = 0; y < n; y++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        float fx = x / (float)(n - 1);
                        float fy = y / (float)(n - 1);
                        float fz = z / (float)(n - 1);
                        float r = 0.10f + 0.55f * fx + 0.20f * fy + 0.10f * fz;
                        float g = 0.05f + 0.15f * fx + 0.60f * fy + 0.15f * fz;
                        float b = 0.90f - 0.30f * fx - 0.35f * fy - 0.20f * fz;
                        float a = 0.40f + 0.10f * fx + 0.20f * fy + 0.30f * fz;
                        int at4 = ((z * n + y) * n + x) * 4;
                        rgba[at4] = r;
                        rgba[at4 + 1] = g;
                        rgba[at4 + 2] = b;
                        rgba[at4 + 3] = a;
                        int at3 = ((z * n + y) * n + x) * 3;
                        rgb[at3] = r;
                        rgb[at3 + 1] = g;
                        rgb[at3 + 2] = b;
                    }
                }
            }
            var editorCube = new LutCube3D(n, rgb);
            var probes = new List<(float R, float G, float B)>
            {
                (0f, 0f, 0f), (1f, 1f, 1f), (0.5f, 0.5f, 0.5f),
                (0.25f, 0.25f, 0.1f), (0.1f, 0.25f, 0.25f), (0.25f, 0.1f, 0.25f),
                (0.9f, 0.1f, 0.4f), (0.4f, 0.9f, 0.1f), (0.1f, 0.4f, 0.9f),
                (1f, 0f, 0f), (0f, 1f, 0f), (0f, 0f, 1f)
            };
            var random = new Random(1234);
            for (int i = 0; i < 16; i++)
            {
                probes.Add(((float)random.NextDouble(), (float)random.NextDouble(),
                    (float)random.NextDouble()));
            }
            foreach ((float r, float g, float b) in probes)
            {
                float expectedR = 0.10f + 0.55f * r + 0.20f * g + 0.10f * b;
                float expectedG = 0.05f + 0.15f * r + 0.60f * g + 0.15f * b;
                float expectedB = 0.90f - 0.30f * r - 0.35f * g - 0.20f * b;
                float expectedA = 0.40f + 0.10f * r + 0.20f * g + 0.30f * b;
                FotufilmPreviewComposer.SampleCube(rgba, r, g, b,
                    out float sr, out float sg, out float sb, out float sa);
                AssertNear(expectedR, sr, 2e-5f);
                AssertNear(expectedG, sg, 2e-5f);
                AssertNear(expectedB, sb, 2e-5f);
                AssertNear(expectedA, sa, 2e-5f);
                FLog2ColorPipeline.SampleTetrahedral(editorCube, r, g, b,
                    out float er, out float eg, out float eb);
                AssertNear(er, sr, 2e-5f);
                AssertNear(eg, sg, 2e-5f);
                AssertNear(eb, sb, 2e-5f);
            }
        }

        [Fact]
        public void InstallRegistersFortySevenStocks()
        {
            if (!FotufilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: fotufilm_ffi is unavailable (" +
                                  (FotufilmNative.LoadError ?? "no load path") + ").");
                return;
            }

            var service = new FotufilmService();
            Assert.True(service.InstallOnce(out string? error), error ?? "install returned false");
            var stocks = service.Stocks();
            Assert.NotNull(stocks);
            Assert.Equal(47, stocks!.Count);
            Assert.All(stocks, stock => Assert.False(string.IsNullOrWhiteSpace(stock.Id)));
            Assert.Contains(stocks, stock => stock.IsMonochrome);
            Assert.Contains(stocks, stock => stock.IsReversal);

            FotufilmStockInfo printable = stocks.First(stock =>
                !string.IsNullOrEmpty(stock.DefaultPaper) && !stock.IsMonochrome && !stock.IsReversal);
            _output.WriteLine($"stocks {stocks.Count}, LUT stock {printable.Id}, papers " +
                              string.Join('/', printable.Papers));
            string? catalogue = service.Catalogue(printable.Id);
            Assert.False(string.IsNullOrWhiteSpace(catalogue), "ff_catalogue returned nothing.");
        }

        [Fact]
        public void ComposePreviewLutIsFiniteNeutralAndDeterministic()
        {
            if (!FotufilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: fotufilm_ffi is unavailable (" +
                                  (FotufilmNative.LoadError ?? "no load path") + ").");
                return;
            }

            var service = new FotufilmService();
            var stocks = service.Stocks();
            Assert.NotNull(stocks);
            FotufilmStockInfo stock = stocks!.First(item =>
                !string.IsNullOrEmpty(item.DefaultPaper) && !item.IsMonochrome && !item.IsReversal);

            Assert.True(
                service.TryComposePreviewLut(stock.Id, "{}", expandDisplayLinearToSceneLinear: false,
                    out FotufilmPreviewLut? lut, out string? error),
                error ?? "compose returned false");
            Assert.NotNull(lut);
            Assert.Equal(Side * Side * Side * 3, lut!.Rgb.Length);

            float minimum = float.PositiveInfinity;
            float maximum = float.NegativeInfinity;
            float maximumTint = 0f;
            float worstTintAt = 0f;
            foreach (float value in lut.Rgb)
            {
                Assert.True(float.IsFinite(value), "the preview LUT holds a non-finite value.");
                Assert.InRange(value, 0f, 1f);
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }

            // Neutral axis: display-sRGB (v, v, v). A calibrated negative-through-paper chain
            // keeps greys near-neutral, and its tone rises with input.
            float previousLuma = -1f;
            int drops = 0;
            float at025 = 0f, at05 = 0f, at075 = 0f;
            for (int i = 0; i < Side; i++)
            {
                Read(lut.Rgb, i, i, i, out float r, out float g, out float b);
                float tint = MathF.Max(MathF.Abs(r - g), MathF.Abs(g - b));
                if (tint > maximumTint)
                {
                    maximumTint = tint;
                    worstTintAt = i / (float)(Side - 1);
                }
                float luma = (r + g + b) / 3f;
                Assert.True(tint <= 0.12f,
                    $"neutral input {i / (float)(Side - 1):F3} prints with tint {tint:F4}");
                if (luma < previousLuma - 0.02f) drops++;
                previousLuma = luma;
                if (i == 16) at025 = luma;
                if (i == 32) at05 = luma;
                if (i == 48) at075 = luma;
            }
            Assert.True(drops <= 1, $"neutral tone falls back at {drops} lattice steps");
            Assert.True(at025 < at05 && at05 < at075,
                $"neutral tone is not rising ({at025:F3}, {at05:F3}, {at075:F3})");

            Read(lut.Rgb, 0, 0, 0, out float blackR, out _, out _);
            Read(lut.Rgb, Side - 1, Side - 1, Side - 1, out float whiteR, out _, out _);
            Read(lut.Rgb, Side - 1, 0, 0, out float redPrintR, out _, out float redPrintB);
            Read(lut.Rgb, 0, Side - 1, 0, out float greenR, out float greenG, out float greenB);
            Read(lut.Rgb, 0, 0, Side - 1, out float bluePrintR, out _, out float bluePrintB);
            Assert.True(redPrintR > redPrintB,
                $"a red input prints r {redPrintR:F3} <= b {redPrintB:F3}");
            Assert.True(bluePrintB > bluePrintR,
                $"a blue input prints b {bluePrintB:F3} <= r {bluePrintR:F3}");
            Assert.True(greenG > greenR && greenG > greenB,
                $"a green input prints least green ({greenR:F3}/{greenG:F3}/{greenB:F3})");
            _output.WriteLine(
                $"stock {stock.Id}: min {minimum:F4}, max {maximum:F4}, " +
                $"neutral 0.25/0.5/0.75 = {at025:F3}/{at05:F3}/{at075:F3}, " +
                $"max tint {maximumTint:F4} at {worstTintAt:F2}, black {blackR:F3}, white {whiteR:F3}, " +
                $"red {redPrintR:F3}/{redPrintB:F3}, green {greenR:F3}/{greenG:F3}/{greenB:F3}, " +
                $"blue {bluePrintR:F3}/{bluePrintB:F3}");
            Assert.True(blackR < 0.2f, $"black prints at {blackR:F3}");
            Assert.True(whiteR > 0.7f, $"white prints at {whiteR:F3}");

            // Same instance serves the cache; a fresh instance recomposes bit-exactly.
            Assert.True(service.TryComposePreviewLut(stock.Id, "{}", false,
                out FotufilmPreviewLut? cached, out _));
            Assert.Same(lut, cached);
            var second = new FotufilmService();
            Assert.True(second.TryComposePreviewLut(stock.Id, "{}", false,
                out FotufilmPreviewLut? again, out string? secondError), secondError);
            Assert.Equal(lut.Rgb, again!.Rgb);
        }

        private static void Read(float[] rgb, int red, int green, int blue,
            out float r, out float g, out float b)
        {
            int at = ((blue * Side + green) * Side + red) * 3;
            r = rgb[at];
            g = rgb[at + 1];
            b = rgb[at + 2];
        }

        private static void AssertNear(float expected, float actual, float tolerance) =>
            Assert.True(MathF.Abs(expected - actual) <= tolerance,
                $"expected {expected:R} +- {tolerance:R}, got {actual:R}");
    }
}