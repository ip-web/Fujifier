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
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Fujify.Services.Camera;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Camera preview dither. A 4096-step display-sRGB BGRA gradient is pushed
    /// through the Fujifier 33^3 composite and, for comparison, through the
    /// engine 65^3 sampler with the same look. The dither is a deterministic 8x8
    /// ordered threshold at the final preview byte write only: plain rounding
    /// stays available (and byte-identical) for capture.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class CameraPreviewDitherTests
    {
        private const int Steps = 4096;
        private const int Other = 8;
        private const int WidestAllowedRun = 24;

        private readonly ITestOutputHelper _output;

        public CameraPreviewDitherTests(ITestOutputHelper output) => _output = output;

        private readonly record struct Census(int Distinct, int LongestRun)
        {
            public override string ToString() => $"distinct={Distinct} longest={LongestRun}";
        }

        private static Census CensusOf(IReadOnlyList<byte> values)
        {
            var set = new HashSet<byte>();
            int longest = 0, run = 0;
            byte previous = 0;
            for (int i = 0; i < values.Count; i++)
            {
                set.Add(values[i]);
                run = i > 0 && values[i] == previous ? run + 1 : 1;
                if (run > longest) longest = run;
                previous = values[i];
            }
            return new Census(set.Count, longest);
        }

        private static int InteriorLongestRun(IReadOnlyList<byte> values)
        {
            int best = 0;
            for (int i = 0; i < values.Count;)
            {
                int j = i + 1;
                while (j < values.Count && values[j] == values[i]) j++;
                if (values[i] != 0 && values[i] != 255 && j - i > best) best = j - i;
                i = j;
            }
            return best;
        }

        private static (int Width, int Height) Size(bool vertical) =>
            vertical ? (Other, Steps) : (Steps, Other);

        private static byte[] Gradient(bool vertical)
        {
            var (w, h) = Size(vertical);
            byte[] src = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int k = vertical ? y : x;
                    byte v = (byte)((k * 255 + (Steps - 1) / 2) / (Steps - 1));
                    int o = (y * w + x) * 4;
                    src[o] = v;
                    src[o + 1] = v;
                    src[o + 2] = v;
                    src[o + 3] = 255;
                }
            }
            return src;
        }

        private static byte[] Uniform(int w, int h, byte value)
        {
            byte[] src = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                int o = i * 4;
                src[o] = value;
                src[o + 1] = value;
                src[o + 2] = value;
                src[o + 3] = 255;
            }
            return src;
        }

        private static byte[] Line(byte[] bgra, int w, int h, bool vertical, int line, int channel)
        {
            int len = vertical ? h : w;
            byte[] values = new byte[len];
            for (int i = 0; i < len; i++)
            {
                int x = vertical ? line : i;
                int y = vertical ? i : line;
                values[i] = bgra[(y * w + x) * 4 + channel];
            }
            return values;
        }

        private static string Orientation(bool vertical) => vertical ? "vertical" : "horizontal";

        private static RawEditParameters DefaultRecipe() =>
            new() { FilmProfile = FilmProfileId.ClassicChrome };

        private static RawEditParameters NeutralRecipe() => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot,
            TemperatureKelvin = 5500f,
            Tint = 0f,
            ExposureEv = 0f,
            DynamicRange = DynamicRangeChoice.Dr100,
            LutStrength = 100f
        };

        private static RealTimeFilmPreviewRenderer FujifierRenderer(RawEditParameters recipe)
        {
            // An empty custom directory isolates the bake from any user-installed
            // official LUT: the camera default takes the baked 33^3 fallback look.
            var luts = new OfficialLutService(
                Path.Combine(Path.GetTempPath(), "fujify-dither-test-luts", Guid.NewGuid().ToString("N")));
            var renderer = new RealTimeFilmPreviewRenderer(luts);
            renderer.RebuildCompositeLut(recipe);
            return renderer;
        }

        private static (float R, float G, float B) Trilinear(float[] cube, float r, float g, float b)
        {
            const int n = RealTimeFilmPreviewRenderer.CubeSize;
            const int maxIdx = n - 1;
            const int strideR = n * n * 3;
            const int strideG = n * 3;
            float rx = Math.Clamp(r, 0f, 1f) * maxIdx;
            float gx = Math.Clamp(g, 0f, 1f) * maxIdx;
            float bx = Math.Clamp(b, 0f, 1f) * maxIdx;
            int r0 = (int)rx; if (r0 >= maxIdx) r0 = maxIdx - 1;
            int g0 = (int)gx; if (g0 >= maxIdx) g0 = maxIdx - 1;
            int b0 = (int)bx; if (b0 >= maxIdx) b0 = maxIdx - 1;
            float fr = rx - r0, fg = gx - g0, fb = bx - b0;
            int i000 = r0 * strideR + g0 * strideG + b0 * 3;
            int i001 = i000 + 3, i010 = i000 + strideG, i011 = i010 + 3;
            int i100 = i000 + strideR, i101 = i100 + 3, i110 = i100 + strideG, i111 = i110 + 3;
            float omr = 1f - fr, omg = 1f - fg, omb = 1f - fb;
            float w000 = omr * omg * omb, w001 = omr * omg * fb;
            float w010 = omr * fg * omb, w011 = omr * fg * fb;
            float w100 = fr * omg * omb, w101 = fr * omg * fb;
            float w110 = fr * fg * omb, w111 = fr * fg * fb;
            return (
                cube[i000] * w000 + cube[i001] * w001 + cube[i010] * w010 + cube[i011] * w011 +
                    cube[i100] * w100 + cube[i101] * w101 + cube[i110] * w110 + cube[i111] * w111,
                cube[i000 + 1] * w000 + cube[i001 + 1] * w001 + cube[i010 + 1] * w010 + cube[i011 + 1] * w011 +
                    cube[i100 + 1] * w100 + cube[i101 + 1] * w101 + cube[i110 + 1] * w110 + cube[i111 + 1] * w111,
                cube[i000 + 2] * w000 + cube[i001 + 2] * w001 + cube[i010 + 2] * w010 + cube[i011 + 2] * w011 +
                    cube[i100 + 2] * w100 + cube[i101 + 2] * w101 + cube[i110 + 2] * w110 + cube[i111 + 2] * w111);
        }

        /// <summary>The same 33^3 look sampled into the engine's 65^3 display-sRGB cube.</summary>
        private static float[] Resample65(float[] cube33)
        {
            const int n = 65;
            float[] rgb = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            for (int g = 0; g < n; g++)
            for (int r = 0; r < n; r++)
            {
                var s = Trilinear(cube33, r / 64f, g / 64f, b / 64f);
                int at = ((b * n + g) * n + r) * 3;
                rgb[at] = s.R;
                rgb[at + 1] = s.G;
                rgb[at + 2] = s.B;
            }
            return rgb;
        }

        private static float[] ConstantLut65(float value)
        {
            const int n = 65;
            float[] rgb = new float[n * n * n * 3];
            Array.Fill(rgb, value);
            return rgb;
        }

        private static string Sha256(byte[] bytes) =>
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        private static void AssertAtMostOneLevel(byte[] plain, byte[] dithered)
        {
            Assert.Equal(plain.Length, dithered.Length);
            for (int i = 0; i < plain.Length; i += 4)
            {
                Assert.Equal(255, dithered[i + 3]);
                for (int c = 0; c < 3; c++)
                {
                    Assert.InRange(Math.Abs(dithered[i + c] - plain[i + c]), 0, 1);
                }
            }
        }

        // Phase-1 baseline (ClassicChrome, fallback 33^3, 4096-step gradient):
        // plain: 241 distinct, longest 33 (green centre line).
        // dithered: 254/255 distinct, longest 18, every byte moved by at most 1.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void FujifierPreviewDither_ReducesTheLongestGradientBand(bool vertical)
        {
            var renderer = FujifierRenderer(DefaultRecipe());
            byte[] src = Gradient(vertical);
            var (w, h) = Size(vertical);
            int line = vertical ? w / 2 : h / 2;
            byte[] plain = new byte[src.Length];
            byte[] dithered = new byte[src.Length];

            renderer.ApplyToPreviewBgra(src, w, h, plain);
            renderer.ApplyToPreviewBgra(src, w, h, dithered, null, dither: true);

            Census before = CensusOf(Line(plain, w, h, vertical, line, 1));
            Census after = CensusOf(Line(dithered, w, h, vertical, line, 1));
            _output.WriteLine($"Fujifier {Orientation(vertical)}: plain {before}; dithered {after}; " +
                $"source {CensusOf(Line(src, w, h, vertical, line, 1))}");

            Assert.True(before.LongestRun >= 30,
                $"the pre-dither gradient must show its 33-step band (got {before.LongestRun})");
            Assert.True(after.LongestRun < WidestAllowedRun,
                $"dithered longest run {after.LongestRun} must be < {WidestAllowedRun}");
            Assert.True(after.Distinct >= 250,
                $"dithered levels {after.Distinct} should approach the 256 input levels");
            Assert.True(after.Distinct > before.Distinct);
            Assert.NotEqual(plain, dithered);
            AssertAtMostOneLevel(plain, dithered);
        }

        // The 65^3 path carrying the same look has the same 241 levels / 33-long
        // run before dither: raising cube resolution is not the fix.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EngineLutPreviewDither_ReducesTheLongestGradientBand(bool vertical)
        {
            var fuji = FujifierRenderer(DefaultRecipe());
            float[] engine65 = Resample65(fuji.GetCompositeCubeCopy());
            var engine = new FotufilmPreviewRenderer();
            byte[] src = Gradient(vertical);
            var (w, h) = Size(vertical);
            int line = vertical ? w / 2 : h / 2;
            byte[] plain = new byte[src.Length];
            byte[] dithered = new byte[src.Length];

            engine.ApplyToPreviewBgra(src, w, h, plain, engine65, 65);
            engine.ApplyToPreviewBgra(src, w, h, dithered, engine65, 65, null, dither: true);

            Census before = CensusOf(Line(plain, w, h, vertical, line, 1));
            Census after = CensusOf(Line(dithered, w, h, vertical, line, 1));
            _output.WriteLine($"Engine65 {Orientation(vertical)}: plain {before}; dithered {after}");

            Assert.True(before.LongestRun >= 30);
            Assert.True(after.LongestRun < WidestAllowedRun);
            Assert.True(after.Distinct >= 250);
            AssertAtMostOneLevel(plain, dithered);

            // The preview router must forward the dither flag, and keep the plain
            // call byte-identical (capture goes through that undithered form).
            var lut = new FotufilmPreviewLut("dither-test", "{}", false, engine65);
            byte[] routed = new byte[src.Length];
            byte[] routedPlain = new byte[src.Length];
            Assert.True(CameraPreviewEngineRouter.TryApply(
                RenderingEngine.Fotufilm, lut, null, engine, src, w, h, routed, null, dither: true));
            Assert.True(CameraPreviewEngineRouter.TryApply(
                RenderingEngine.Fotufilm, lut, null, engine, src, w, h, routedPlain));
            Assert.Equal(dithered, routed);
            Assert.Equal(plain, routedPlain);
        }

        // Exact-level uniform fields: threshold rounding is floor(k + t) = k for
        // every t in (0,1), so a flat field at an integer float level is unchanged
        // byte for byte. Neutral 128 is the exact mid-grey anchor; ClassicChrome
        // pure white is the camera default's exact-level anchor.
        [Fact]
        public void PreviewDither_LeavesAnExactUniformFieldBitIdentical()
        {
            byte[] neutralSrc = Uniform(32, 16, 128);
            byte[] neutralPlain = new byte[neutralSrc.Length];
            byte[] neutralDither = new byte[neutralSrc.Length];
            FujifierRenderer(NeutralRecipe()).ApplyToPreviewBgra(neutralSrc, 32, 16, neutralPlain);
            FujifierRenderer(NeutralRecipe()).ApplyToPreviewBgra(
                neutralSrc, 32, 16, neutralDither, null, dither: true);
            Assert.Equal(neutralPlain, neutralDither);
            for (int i = 0; i < neutralDither.Length; i += 4)
            {
                Assert.Equal(128, neutralDither[i]);
                Assert.Equal(128, neutralDither[i + 1]);
                Assert.Equal(128, neutralDither[i + 2]);
                Assert.Equal(255, neutralDither[i + 3]);
            }

            byte[] whiteSrc = Uniform(16, 8, 255);
            byte[] whitePlain = new byte[whiteSrc.Length];
            byte[] whiteDither = new byte[whiteSrc.Length];
            FujifierRenderer(DefaultRecipe()).ApplyToPreviewBgra(whiteSrc, 16, 8, whitePlain);
            FujifierRenderer(DefaultRecipe()).ApplyToPreviewBgra(
                whiteSrc, 16, 8, whiteDither, null, dither: true);
            Assert.Equal(whitePlain, whiteDither);
            Assert.All(whiteDither, b => Assert.Equal(255, b));
        }

        // Determinism: the threshold is a function of the pixel only (no frame
        // seed), so repeated frames are byte-identical. The plain (capture-seam)
        // output must match the two SHA-256 values measured before the fix at
        // ClassicChrome / 4096 steps / 8 rows.
        [Theory]
        [InlineData(false, "f5f7ad4014a00b292c169e6717b48d37a7213f1c55c2c687a57b580a52e366bd")]
        [InlineData(true, "7da2734e7c0874b1cae1e1fffb7eb93430a0de28ce7e5cd7f6eadf41d58dc5e6")]
        public void PreviewDither_IsFrameStable_AndTheUnditheredSeamIsUnchanged(bool vertical, string goldenSha)
        {
            var renderer = FujifierRenderer(DefaultRecipe());
            byte[] src = Gradient(vertical);
            var (w, h) = Size(vertical);
            byte[] plain = new byte[src.Length];
            byte[] plainAgain = new byte[src.Length];
            byte[] dithered = new byte[src.Length];
            byte[] ditheredAgain = new byte[src.Length];

            renderer.ApplyToPreviewBgra(src, w, h, plain);
            renderer.ApplyToPreviewBgra(src, w, h, plainAgain);
            renderer.ApplyToPreviewBgra(src, w, h, dithered, null, dither: true);
            renderer.ApplyToPreviewBgra(src, w, h, ditheredAgain, null, dither: true);

            Assert.Equal(plain, plainAgain);
            Assert.Equal(dithered, ditheredAgain);
            Assert.NotEqual(plain, dithered);
            Assert.Equal(goldenSha, Sha256(plain));
            _output.WriteLine($"plain sha256 {Sha256(plain)}; dithered sha256 {Sha256(dithered)}");
        }

        // The display stages keep the same single final quantisation on the CPU
        // path. Local tone (Highlights/Shadows) has a clipped-white plateau in
        // both modes; the run inside the unclipped range is the banding metric.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void FujifierPreviewDither_ReducesBandingWithDisplayStagesActive(bool vertical)
        {
            byte[] src = Gradient(vertical);
            var (w, h) = Size(vertical);
            int line = vertical ? w / 2 : h / 2;

            var toneRecipe = DefaultRecipe();
            toneRecipe.Highlights = 40f;
            toneRecipe.Shadows = 40f;
            var tone = FujifierRenderer(toneRecipe);
            byte[] tonePlain = new byte[src.Length];
            byte[] toneDither = new byte[src.Length];
            tone.ApplyToPreviewBgra(src, w, h, tonePlain);
            tone.ApplyToPreviewBgra(src, w, h, toneDither, null, dither: true);
            var tonePlainLine = Line(tonePlain, w, h, vertical, line, 1);
            var toneDitherLine = Line(toneDither, w, h, vertical, line, 1);
            _output.WriteLine($"tone {Orientation(vertical)}: plain interior {InteriorLongestRun(tonePlainLine)}; " +
                $"dithered interior {InteriorLongestRun(toneDitherLine)}");
            Assert.True(InteriorLongestRun(tonePlainLine) >= 30);
            Assert.True(InteriorLongestRun(toneDitherLine) < WidestAllowedRun);

            var softRecipe = DefaultRecipe();
            softRecipe.SoftLight = 50f;
            var soft = FujifierRenderer(softRecipe);
            byte[] softPlain = new byte[src.Length];
            byte[] softDither = new byte[src.Length];
            soft.ApplyToPreviewBgra(src, w, h, softPlain);
            soft.ApplyToPreviewBgra(src, w, h, softDither, null, dither: true);
            Census softBefore = CensusOf(Line(softPlain, w, h, vertical, line, 1));
            Census softAfter = CensusOf(Line(softDither, w, h, vertical, line, 1));
            _output.WriteLine($"soft-light {Orientation(vertical)}: plain {softBefore}; dithered {softAfter}");
            Assert.True(softBefore.LongestRun >= 30);
            Assert.True(softAfter.LongestRun < WidestAllowedRun);
        }

        // The shared threshold is an 8x8 Bayer order: a permutation of 0..63,
        // mean 0.5. The GLSL arithmetic (mirrored below in float) must produce
        // exactly the same value. GL counts gl_FragCoord.y from the bottom, so
        // CPU top-down row y pairs with GL row h-1-y.
        [Fact]
        public void OrderedDitherTable_MatchesTheGlslMirror()
        {
            var seen = new HashSet<int>();
            double sum = 0;
            for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                int index = CameraPreviewDither.BayerIndex(x, y);
                Assert.InRange(index, 0, 63);
                Assert.True(seen.Add(index), $"duplicate Bayer index at {x},{y}");
                Assert.InRange(CameraPreviewDither.Threshold(x, y), 0f, 1f);
                sum += CameraPreviewDither.Threshold(x, y);
            }
            Assert.Equal(64, seen.Count);
            Assert.InRange(sum, 31.9, 32.1);

            for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                Assert.Equal(CameraPreviewDither.Threshold(x, y),
                    GlslMirrorDither(x + 0.5f, y + 0.5f));
            }

            // CPU top-down row y pairs with GL bottom-up row h-1-y (gl_FragCoord.y).
            // The CPU loop calls Quantize(..., x, h-1-y); GL evaluates previewDither
            // on its own gl_FragCoord.y for that same visual row. Both therefore see
            // the identical threshold index.
            const int height = 16;
            for (int topY = 0; topY < height; topY++)
            for (int x = 0; x < height; x++)
            {
                int glY = height - 1 - topY;
                Assert.Equal(CameraPreviewDither.Threshold(x, glY),
                    GlslMirrorDither(x + 0.5f, glY + 0.5f));
            }

            for (int level = 0; level < 256; level++)
            for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                float value = (level + 0.37f) / 255f;
                int plain = Math.Clamp((int)(value * 255f + 0.5f), 0, 255);
                Assert.InRange(CameraPreviewDither.Quantize(value, x, y) - plain, -1, 1);
            }
            for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                Assert.Equal(128, CameraPreviewDither.Quantize(128f / 255f, x, y));
            }
        }

        // Pin the CPU pixel loop to the shared threshold, including the
        // top-down/bottom-up row pairing: a constant 65^3 cube (0.5 -> 127.5)
        // makes every sampled value exactly threshold-driven.
        [Fact]
        public void EnginePreviewDither_UsesTheSharedThresholdAtEachPixel()
        {
            const int w = 16, h = 16;
            byte[] src = Uniform(w, h, 77);
            byte[] first = new byte[src.Length];
            byte[] second = new byte[src.Length];
            float[] cube = ConstantLut65(0.5f);
            var renderer = new FotufilmPreviewRenderer();

            renderer.ApplyToPreviewBgra(src, w, h, first, cube, 65, null, dither: true);
            renderer.ApplyToPreviewBgra(src, w, h, second, cube, 65, null, dither: true);
            Assert.Equal(first, second);

            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int expected = (int)MathF.Floor(127.5f + CameraPreviewDither.Threshold(x, h - 1 - y));
                int expectedGl = (int)MathF.Floor(127.5f + GlslMirrorDither(x + 0.5f, h - 1 - y + 0.5f));
                Assert.Equal(expected, expectedGl);
                int o = (y * w + x) * 4;
                Assert.Equal(expected, first[o]);
                Assert.Equal(expected, first[o + 1]);
                Assert.Equal(expected, first[o + 2]);
            }
        }

        // Source guard: every Android preview output pass that writes to an 8-bit
        // target must use the shared ordered dither. Five passes: the main/engine
        // pass, the soft-light composite, tone cube, tone apply and tone display.
        [Fact]
        public void AndroidPreviewShaders_UseTheSharedOrderedThresholdInEveryOutputPass()
        {
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;

            string main = File.ReadAllText(Path.Combine(root, "Fujify.Android", "AndroidCameraPreviewGlView.cs"));
            string tone = File.ReadAllText(Path.Combine(root, "Fujify.Android", "AndroidCameraPreviewGlView.Tone.cs"));
            string both = main + "\n" + tone;

            Assert.Equal(5, Regex.Matches(both, Regex.Escape("CameraPreviewDither.GlslHelpers")).Count);
            Assert.Equal(5, Regex.Matches(both, Regex.Escape("previewDither(gl_FragCoord.xy)")).Count);
            Assert.DoesNotContain("float tri = (hash12(", both);
            Assert.DoesNotContain("preTri", both);
            Assert.Contains("look + vec3(ditherOffset)", main);
            Assert.Contains("color.rgb + vec3(ditherOffset)", main);
            Assert.Contains("color * gain + vec3(ditherOffset)", tone);
            Assert.Contains("clamp(color + vec3(ditherOffset)", tone);
        }

        private static float Fmod(float a, float b) => a - b * MathF.Floor(a / b);

        private static float GlslDitherB2(float x, float y) =>
            Fmod(2f * Fmod(x, 2f) + 3f * Fmod(y, 2f), 4f);

        private static float GlslDitherB4(float x, float y)
        {
            float x4 = Fmod(x, 4f), y4 = Fmod(y, 4f);
            return 4f * GlslDitherB2(x4, y4) +
                GlslDitherB2(MathF.Floor(x4 * 0.5f), MathF.Floor(y4 * 0.5f));
        }

        private static float GlslDitherB8(float x, float y)
        {
            float x8 = Fmod(x, 8f), y8 = Fmod(y, 8f);
            return 4f * GlslDitherB4(x8, y8) +
                GlslDitherB2(MathF.Floor(x8 * 0.25f), MathF.Floor(y8 * 0.25f));
        }

        private static float GlslMirrorDither(float px, float py) =>
            (GlslDitherB8(MathF.Floor(px), MathF.Floor(py)) + 0.5f) / 64f;
    }
}
