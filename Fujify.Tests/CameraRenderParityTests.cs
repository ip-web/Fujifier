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
using System.Security.Cryptography;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Camera CPU bake parity for the display-domain pointwise batch
    /// (contrast sigmoid, three-way color grading, LCH/skin). Synthetic pixels
    /// are evaluated through the 33^3 composite cube baker and tetrahedral
    /// processor of <see cref="RealTimeFilmPreviewRenderer"/>.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class CameraRenderParityTests
    {
        private static RawEditParameters Neutral()
        {
            return new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                TemperatureKelvin = 5500f,
                Tint = 0f,
                ExposureEv = 0f,
                DynamicRange = 100,
                Contrast = 0f,
                LutStrength = 100f
            };
        }

        private static RealTimeFilmPreviewRenderer Bake(RawEditParameters recipe)
        {
            var renderer = new RealTimeFilmPreviewRenderer();
            renderer.RebuildCompositeLut(recipe);
            return renderer;
        }

        private static byte[] Apply(RealTimeFilmPreviewRenderer renderer, params (byte R, byte G, byte B)[] pixels)
        {
            byte[] src = new byte[pixels.Length * 4];
            for (int i = 0; i < pixels.Length; i++)
            {
                int o = i * 4;
                src[o] = pixels[i].B;
                src[o + 1] = pixels[i].G;
                src[o + 2] = pixels[i].R;
                src[o + 3] = 255;
            }
            byte[] dst = new byte[src.Length];
            renderer.ApplyToPreviewBgra(src, pixels.Length, 1, dst);
            return dst;
        }

        private static (byte R, byte G, byte B) At(byte[] bgra, int index)
        {
            int o = index * 4;
            return (bgra[o + 2], bgra[o + 1], bgra[o]);
        }

        private static float Node(float[] cube, int rIdx, int gIdx, int bIdx) =>
            cube[((rIdx * RealTimeFilmPreviewRenderer.CubeSize + gIdx) * RealTimeFilmPreviewRenderer.CubeSize + bIdx) * 3];

        // (a) Neutral settings must be byte-identical to the pre-batch bake.
        [Fact]
        public void NeutralSettings_CubeIsByteIdenticalToPreBatchGolden()
        {
            float[] cube = Bake(Neutral()).GetCompositeCubeCopy();
            byte[] bytes = new byte[cube.Length * 4];
            Buffer.BlockCopy(cube, 0, bytes, 0, bytes.Length);
            string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

            // Golden SHA-256 of the Neutral composite cube recorded from the pre-batch
            // master bake: the display-domain batch must stay an exact no-op when neutral.
            Assert.Equal("ee835f0157042ac88ce071293518403ba9373afba15c568d5cebe9930805f54a", hash);

            var defaults = new RawEditParameters();
            Assert.True(defaults.ColorGrading.IsNeutral);
            Assert.True(defaults.ColorMixer.IsNeutral);
            Assert.True(defaults.SkinAdjustment.IsNeutral);
        }

        // (b) contrast sigmoid: monotonic, midpoint anchored, known quarter-tone values at +/-100.
        [Theory]
        [InlineData(100f, 1.5)]
        [InlineData(-100f, 0.5)]
        public void ContrastSigmoid_QuarterToneMatchesAlgebraicCurve(float contrast, float slope)
        {
            float[] cube = Bake(NeutralWith(p => p.Contrast = contrast)).GetCompositeCubeCopy();
            double centered = 0.25 * 2.0 - 1.0;
            double expected = 0.5 + 0.5 * slope * centered /
                Math.Sqrt(1.0 + (slope * slope - 1.0) * centered * centered);

            Assert.InRange(Node(cube, 8, 8, 8), (float)expected - 1.5e-3f, (float)expected + 1.5e-3f);
        }

        [Fact]
        public void ContrastSigmoid_IsMonotonicAndAnchoredThroughBake()
        {
            var renderer = Bake(NeutralWith(p => p.Contrast = 100f));
            float[] cube = renderer.GetCompositeCubeCopy();

            Assert.InRange(Node(cube, 16, 16, 16), 0.5f - 1e-4f, 0.5f + 1e-4f);
            Assert.InRange(Node(cube, 0, 0, 0), 0f, 1e-6f);
            Assert.InRange(Node(cube, 32, 32, 32), 1f - 1e-6f, 1f + 1e-6f);

            byte[] src = new byte[256 * 4];
            for (int i = 0; i < 256; i++)
            {
                src[i * 4] = src[i * 4 + 1] = src[i * 4 + 2] = (byte)i;
                src[i * 4 + 3] = 255;
            }
            byte[] dst = new byte[src.Length];
            renderer.ApplyToPreviewBgra(src, 256, 1, dst);

            for (int i = 1; i < 256; i++)
            {
                Assert.True(dst[i * 4 + 1] >= dst[(i - 1) * 4 + 1],
                    $"contrast sigmoid must be monotonic at ramp step {i}");
            }
        }

        // (c) shadow wheel shifts shadows, not highlights; balance/blending move the crossover.
        [Fact]
        public void ShadowWheel_ShiftsShadows_NotHighlights()
        {
            var graded = NeutralWith(p => p.ColorGrading.Shadows = new GradingWheel(120f, 100f, 0f));

            var neutral = Apply(Bake(Neutral()), (51, 51, 51), (230, 230, 230));
            var shifted = Apply(Bake(graded), (51, 51, 51), (230, 230, 230));

            Assert.True(At(shifted, 0).R < At(neutral, 0).R, "shadow wheel must darken the shadow red channel");
            Assert.Equal(At(neutral, 1), At(shifted, 1));
        }

        [Fact]
        public void ShadowWheel_BalanceAndBlending_MoveCrossover()
        {
            var neutral = Apply(Bake(Neutral()), (102, 102, 102), (115, 115, 115));

            var pushShadows = NeutralWith(p =>
            {
                p.ColorGrading.Shadows = new GradingWheel(120f, 100f, 0f);
                p.ColorGrading.Balance = -100f;
            });
            var pullShadows = NeutralWith(p =>
            {
                p.ColorGrading.Shadows = new GradingWheel(120f, 100f, 0f);
                p.ColorGrading.Balance = 100f;
            });
            var wide = NeutralWith(p =>
            {
                p.ColorGrading.Shadows = new GradingWheel(120f, 100f, 0f);
                p.ColorGrading.Blending = 100f;
            });
            var narrow = NeutralWith(p =>
            {
                p.ColorGrading.Shadows = new GradingWheel(120f, 100f, 0f);
                p.ColorGrading.Blending = 0f;
            });

            // Balance -100 pushes the shadow range up: a 0.4 gray is graded.
            Assert.True(At(Apply(Bake(pushShadows), (102, 102, 102)), 0).R < At(neutral, 0).R);
            // Balance +100 pulls it down: the same gray stays untouched.
            Assert.Equal(At(neutral, 0), At(Apply(Bake(pullShadows), (102, 102, 102)), 0));
            // Blending widens the shadow transition: a 0.45 gray is graded only when wide.
            Assert.True(At(Apply(Bake(wide), (115, 115, 115)), 0).R < At(neutral, 1).R);
            Assert.Equal(At(neutral, 1), At(Apply(Bake(narrow), (115, 115, 115)), 0));
        }

        // (d) LCH band hue shift moves its hue region and leaves others untouched.
        [Fact]
        public void LchBlueBandHue_ShiftsBlues_NotRedsOrGreens()
        {
            var graded = NeutralWith(p => p.ColorMixer.Blue = new HslBandAdjustment(50f, 0f, 0f));
            (byte R, byte G, byte B) red = (230, 40, 40);
            (byte R, byte G, byte B) green = (40, 200, 60);
            (byte R, byte G, byte B) blue = (30, 80, 230);

            var neutral = Apply(Bake(Neutral()), red, green, blue);
            var shifted = Apply(Bake(graded), red, green, blue);

            Assert.NotEqual(At(neutral, 2), At(shifted, 2));
            Assert.Equal(At(neutral, 0), At(shifted, 0));
            Assert.Equal(At(neutral, 1), At(shifted, 1));
        }

        // (e) skin band is isolated from saturated green/blue.
        [Fact]
        public void SkinAdjustment_ShiftsSkin_NotGreenOrBlue()
        {
            var graded = NeutralWith(p => p.SkinAdjustment = new HslBandAdjustment(100f, 0f, 0f));
            (byte R, byte G, byte B) skin = (204, 153, 115);
            (byte R, byte G, byte B) green = (25, 204, 25);
            (byte R, byte G, byte B) blue = (30, 80, 230);

            var neutral = Apply(Bake(Neutral()), skin, green, blue);
            var shifted = Apply(Bake(graded), skin, green, blue);

            Assert.NotEqual(At(neutral, 0), At(shifted, 0));
            Assert.Equal(At(neutral, 1), At(shifted, 1));
            Assert.Equal(At(neutral, 2), At(shifted, 2));
        }

        // (f) extreme grading stays finite and in gamut.
        [Fact]
        public void ExtremeGrading_StaysFiniteAndInGamut()
        {
            var extreme = NeutralWith(p =>
            {
                p.Contrast = -100f;
                p.ColorGrading.Shadows = new GradingWheel(0f, 100f, -100f);
                p.ColorGrading.Midtones = new GradingWheel(120f, 100f, 100f);
                p.ColorGrading.Highlights = new GradingWheel(240f, 100f, -100f);
                p.ColorGrading.Global = new GradingWheel(60f, 100f, 100f);
                p.ColorGrading.Balance = -100f;
                p.ColorGrading.Blending = 100f;
                for (int band = 0; band < 8; band++)
                    p.ColorMixer.SetBand(band, new HslBandAdjustment(100f, -100f, 100f));
                p.SkinAdjustment = new HslBandAdjustment(-100f, 100f, -100f);
            });

            float[] cube = Bake(extreme).GetCompositeCubeCopy();
            foreach (float value in cube)
            {
                Assert.True(float.IsFinite(value));
                Assert.InRange(value, 0f, 1f);
            }

            byte[] frame = Apply(Bake(extreme), (0, 0, 0), (255, 255, 255), (51, 51, 51), (204, 153, 115), (30, 80, 230));
            Assert.Equal(20, frame.Length);
        }

        // (g) The Android GL viewfinder samples this same 33^3 cube through a half-float
        // atlas. The GL runtime is device-only, so mirror its pack and sampleLut3D math
        // here: the mirrored sample must match the CPU byte consumer for every C4b
        // operator, within half-float quantization (< 1/255 per channel).
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void GlAtlasSample_MatchesCpuBake_ForC4bOperators(int recipe)
        {
            RawEditParameters graded = recipe switch
            {
                0 => NeutralWith(p => p.Contrast = 100f),
                1 => NeutralWith(p =>
                {
                    p.ColorGrading.Shadows = new GradingWheel(120f, 100f, 0f);
                    p.ColorGrading.Midtones = new GradingWheel(200f, 60f, 40f);
                    p.ColorGrading.Global = new GradingWheel(40f, 40f, 0f);
                    p.ColorGrading.Balance = -30f;
                    p.ColorGrading.Blending = 60f;
                }),
                _ => NeutralWith(p =>
                {
                    p.ColorMixer.Blue = new HslBandAdjustment(60f, 40f, -20f);
                    p.ColorMixer.Red = new HslBandAdjustment(-40f, 30f, 0f);
                    p.SkinAdjustment = new HslBandAdjustment(80f, 30f, -20f);
                })
            };

            (byte R, byte G, byte B)[] pixels =
            [
                (0, 0, 0), (51, 51, 51), (102, 102, 102), (128, 128, 128),
                (204, 204, 204), (255, 255, 255), (204, 153, 115),
                (230, 40, 40), (40, 200, 60), (30, 80, 230)
            ];

            var renderer = Bake(graded);
            var (atlas, n, cols, atlasW, atlasH) = PackGlAtlas(renderer.GetCompositeCubeCopy());
            byte[] cpu = Apply(renderer, pixels);
            var (neutralAtlas, nn, nCols, nAtlasW, nAtlasH) =
                PackGlAtlas(Bake(Neutral()).GetCompositeCubeCopy());

            bool effectVisible = false;
            for (int i = 0; i < pixels.Length; i++)
            {
                float sr = pixels[i].R / 255f;
                float sg = pixels[i].G / 255f;
                float sb = pixels[i].B / 255f;
                var gl = SampleGlAtlas(atlas, n, cols, atlasW, atlasH, sr, sg, sb);
                var neutralGl = SampleGlAtlas(neutralAtlas, nn, nCols, nAtlasW, nAtlasH, sr, sg, sb);
                var cpuPixel = At(cpu, i);

                Assert.InRange(gl.R * 255f, cpuPixel.R - 1.5f, cpuPixel.R + 1.5f);
                Assert.InRange(gl.G * 255f, cpuPixel.G - 1.5f, cpuPixel.G + 1.5f);
                Assert.InRange(gl.B * 255f, cpuPixel.B - 1.5f, cpuPixel.B + 1.5f);

                if (MathF.Abs(gl.R - neutralGl.R) * 255f > 1.5f ||
                    MathF.Abs(gl.G - neutralGl.G) * 255f > 1.5f ||
                    MathF.Abs(gl.B - neutralGl.B) * 255f > 1.5f)
                {
                    effectVisible = true;
                }
            }

            Assert.True(effectVisible, "recipe must visibly change at least one probe pixel");
        }

        // Packing mirrors AndroidCameraPreviewGlView.UpdateLutAndOpticalParams.
        private static (Half[] Atlas, int N, int Cols, int AtlasW, int AtlasH) PackGlAtlas(float[] cube)
        {
            int n = RealTimeFilmPreviewRenderer.CubeSize;
            int cols = (int)Math.Ceiling(Math.Sqrt(n));
            int rows = (n + cols - 1) / cols;
            int atlasW = cols * n;
            int atlasH = rows * n;
            var atlas = new Half[atlasW * atlasH * 4];
            for (int b = 0; b < n; b++)
            {
                int row = b / cols;
                int col = b - row * cols;
                for (int g = 0; g < n; g++)
                {
                    for (int r = 0; r < n; r++)
                    {
                        int src = ((r * n + g) * n + b) * 3;
                        int dst = ((row * n + g) * atlasW + col * n + r) * 4;
                        atlas[dst] = (Half)Math.Clamp(cube[src], 0f, 1f);
                        atlas[dst + 1] = (Half)Math.Clamp(cube[src + 1], 0f, 1f);
                        atlas[dst + 2] = (Half)Math.Clamp(cube[src + 2], 0f, 1f);
                        atlas[dst + 3] = (Half)1f;
                    }
                }
            }
            return (atlas, n, cols, atlasW, atlasH);
        }

        // Mirrors the sampleLut3D GLSL: RG bilinear inside each B layer, then mix over B.
        private static (float R, float G, float B) SampleGlAtlas(
            Half[] atlas, int n, int cols, int atlasW, int atlasH, float r, float g, float b)
        {
            float nm1 = n - 1;
            float bScaled = Math.Clamp(b, 0f, 1f) * nm1;
            float b0 = MathF.Floor(bScaled);
            float b1 = MathF.Min(b0 + 1f, nm1);
            float bf = bScaled - b0;
            float rx = Math.Clamp(r, 0f, 1f) * nm1 + 0.5f;
            float gy = Math.Clamp(g, 0f, 1f) * nm1 + 0.5f;

            float row0 = MathF.Floor(b0 / cols);
            float col0 = b0 - row0 * cols;
            float row1 = MathF.Floor(b1 / cols);
            float col1 = b1 - row1 * cols;

            var c0 = SampleBilinear(atlas, atlasW, atlasH,
                (col0 * n + rx) / atlasW, (row0 * n + gy) / atlasH);
            var c1 = SampleBilinear(atlas, atlasW, atlasH,
                (col1 * n + rx) / atlasW, (row1 * n + gy) / atlasH);
            return (
                c0.R + (c1.R - c0.R) * bf,
                c0.G + (c1.G - c0.G) * bf,
                c0.B + (c1.B - c0.B) * bf);
        }

        private static (float R, float G, float B) SampleBilinear(
            Half[] atlas, int w, int h, float u, float v)
        {
            float x = u * w - 0.5f;
            float y = v * h - 0.5f;
            int x0 = Math.Clamp((int)MathF.Floor(x), 0, w - 1);
            int y0 = Math.Clamp((int)MathF.Floor(y), 0, h - 1);
            int x1 = Math.Min(x0 + 1, w - 1);
            int y1 = Math.Min(y0 + 1, h - 1);
            float fx = x - x0;
            float fy = y - y0;
            int i00 = (y0 * w + x0) * 4;
            int i10 = (y0 * w + x1) * 4;
            int i01 = (y1 * w + x0) * 4;
            int i11 = (y1 * w + x1) * 4;
            float w00 = (1f - fx) * (1f - fy);
            float w10 = fx * (1f - fy);
            float w01 = (1f - fx) * fy;
            float w11 = fx * fy;
            return (
                (float)atlas[i00] * w00 + (float)atlas[i10] * w10 +
                    (float)atlas[i01] * w01 + (float)atlas[i11] * w11,
                (float)atlas[i00 + 1] * w00 + (float)atlas[i10 + 1] * w10 +
                    (float)atlas[i01 + 1] * w01 + (float)atlas[i11 + 1] * w11,
                (float)atlas[i00 + 2] * w00 + (float)atlas[i10 + 2] * w10 +
                    (float)atlas[i01 + 2] * w01 + (float)atlas[i11 + 2] * w11);
        }

        // C4d: DirectFlash is a position-dependent post-cube stage, so radial tests
// run through the full BGRA pass on synthetic frames.
        private static byte[] UniformFrame(int w, int h, byte value)
        {
            byte[] src = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                int o = i * 4;
                src[o] = src[o + 1] = src[o + 2] = value;
                src[o + 3] = 255;
            }
            return src;
        }

        private static byte[] EdgeFrame(int w, int h, byte left, byte right)
        {
            byte[] src = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    byte v = x < w / 2 ? left : right;
                    src[o] = src[o + 1] = src[o + 2] = v;
                    src[o + 3] = 255;
                }
            }
            return src;
        }

        private static byte[] ApplyFrame(RealTimeFilmPreviewRenderer renderer, byte[] src, int w, int h)
        {
            byte[] dst = new byte[src.Length];
            renderer.ApplyToPreviewBgra(src, w, h, dst);
            return dst;
        }

        // (h) Flash zero is an exact no-op: the whole frame pass must stay byte-identical.
        [Fact]
        public void DirectFlash_Zero_IsExactNoOp()
        {
            byte[] frame = EdgeFrame(24, 16, 64, 192);
            byte[] plain = ApplyFrame(Bake(Neutral()), frame, 24, 16);
            byte[] zeroFlash = ApplyFrame(Bake(NeutralWith(p => p.Flash = 0f)), frame, 24, 16);
            Assert.Equal(plain, zeroFlash);
        }

        // (i) radial profile holds on both portrait-ish 4:3 and wide 16:9 frames.
        [Theory]
        [InlineData(64, 48)]
        [InlineData(96, 54)]
        public void DirectFlash_RadialProfile_CenterAboveMidAboveCorners(int w, int h)
        {
            var renderer = Bake(NeutralWith(p => p.Flash = 100f));
            byte[] dst = ApplyFrame(renderer, UniformFrame(w, h, 128), w, h);

            int G(int x, int y) => dst[(y * w + x) * 4 + 1];
            int center = G(w / 2, h / 2);
            int mid = G(w / 2, h / 4);
            int corner = G(0, h - 1);

            Assert.True(center > mid, $"flash must fall off radially: center {center} > mid {mid}");
            Assert.True(mid > corner, $"flash must fall off radially: mid {mid} > corner {corner}");
            Assert.True(corner >= 128, "the corner weight must never darken below the unflashed value");
            Assert.True(center > 128 && center < 255, "the center must brighten without clipping to white");
        }

        // (j) extreme flash stays in gamut and leaves white untouched (headroom-scaled boost).
        [Fact]
        public void DirectFlash_Extreme_StaysInGamutAndHighlightSafe()
        {
            var renderer = Bake(NeutralWith(p => p.Flash = 100f));
            byte[] black = ApplyFrame(renderer, UniformFrame(32, 24, 0), 32, 24);
            byte[] white = ApplyFrame(renderer, UniformFrame(32, 24, 255), 32, 24);

            Assert.True(black[((12 * 32) + 16) * 4 + 1] > 0, "flash must lift black at the center");
            Assert.Equal(255, white[((12 * 32) + 16) * 4 + 1]);
            foreach (byte b in black) Assert.InRange(b, 0, 255);
            foreach (byte b in white) Assert.Equal(255, b);
        }

        // (k) signed sRGB sharpness: positive raises edge contrast, negative lowers it,
        // zero is a no-op, and the effect is monotone with magnitude.
        [Theory]
        [InlineData(100f)]
        [InlineData(50f)]
        [InlineData(0f)]
        [InlineData(-50f)]
        [InlineData(-100f)]
        public void SrgbSharpness_EdgeContrast_IsSignedAndMonotone(float sharpness)
        {
            byte[] frame = EdgeFrame(16, 8, 80, 160);
            var renderer = Bake(NeutralWith(p => p.SrgbSharpness = sharpness));
            byte[] dst = ApplyFrame(renderer, frame, 16, 8);

            int left = dst[(4 * 16 + 7) * 4 + 1];
            int right = dst[(4 * 16 + 8) * 4 + 1];
            int contrast = right - left;

            int NeutralContrast()
            {
                byte[] neutral = ApplyFrame(Bake(Neutral()), frame, 16, 8);
                return neutral[(4 * 16 + 8) * 4 + 1] - neutral[(4 * 16 + 7) * 4 + 1];
            }

            int neutralContrast = NeutralContrast();
            if (sharpness == 0f)
            {
                Assert.Equal(NeutralContrast(), contrast);
            }
            else if (sharpness > 0f)
            {
                Assert.True(contrast > neutralContrast, $"sharpness {sharpness} must raise edge contrast");
            }
            else
            {
                Assert.True(contrast < neutralContrast, $"sharpness {sharpness} must lower edge contrast");
            }
        }

        [Fact]
        public void SrgbSharpness_IsMonotoneWithMagnitude()
        {
            byte[] frame = EdgeFrame(16, 8, 80, 160);
            int ContrastAt(float sharpness)
            {
                byte[] dst = ApplyFrame(Bake(NeutralWith(p => p.SrgbSharpness = sharpness)), frame, 16, 8);
                return dst[(4 * 16 + 8) * 4 + 1] - dst[(4 * 16 + 7) * 4 + 1];
            }

            Assert.True(ContrastAt(100f) > ContrastAt(50f));
            Assert.True(ContrastAt(50f) > ContrastAt(0f));
            Assert.True(ContrastAt(0f) > ContrastAt(-50f));
            Assert.True(ContrastAt(-50f) > ContrastAt(-100f));
        }

        [Fact]
        public void SrgbSharpness_Extreme_StaysFiniteAndInGamut()
        {
            foreach (float value in new[] { -100f, 100f })
            {
                var renderer = Bake(NeutralWith(p => p.SrgbSharpness = value));
                foreach (byte[] frame in new[]
                {
                    UniformFrame(16, 8, 0),
                    UniformFrame(16, 8, 255),
                    EdgeFrame(16, 8, 0, 255),
                })
                {
                    byte[] dst = ApplyFrame(renderer, frame, 16, 8);
                    Assert.Equal(frame.Length, dst.Length);
                    for (int i = 0; i < 16 * 8; i++)
                    {
                        Assert.Equal(255, dst[i * 4 + 3]);
                    }
                }
            }
        }

        // (l) GL runtime is device-only; mirror the C4d GLSL display math (flash term
        // and 5-tap sharpness over the half-float GL atlas sampler) and compare it to
        // the CPU byte consumer with both effects active.
        [Theory]
        [InlineData(100f, 0f)]
        [InlineData(60f, 60f)]
        [InlineData(0f, -100f)]
        public void GlDisplayMath_MatchesCpuBake(float flash, float sharpness)
        {
            var renderer = Bake(NeutralWith(p =>
            {
                p.Flash = flash;
                p.SrgbSharpness = sharpness;
            }));
            var (atlas, n, cols, atlasW, atlasH) = PackGlAtlas(renderer.GetCompositeCubeCopy());

            const int w = 8;
            const int h = 6;
            (byte R, byte G, byte B)[] colors =
            [
                (32, 32, 32), (96, 96, 96), (200, 200, 200), (255, 255, 255),
                (200, 60, 40), (40, 180, 90), (30, 70, 220), (140, 120, 160)
            ];
            byte[] src = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                int o = i * 4;
                var c = colors[i % colors.Length];
                src[o] = c.B; src[o + 1] = c.G; src[o + 2] = c.R; src[o + 3] = 255;
            }

            byte[] cpu = ApplyFrame(renderer, src, w, h);
            float aspect = w / (float)h;
            float flashAmt = Math.Clamp(flash / 100f, 0f, 1f);
            float sharpAmt = Math.Clamp(sharpness / 100f, -1f, 1f);

            (float R, float G, float B) SrcAt(int x, int y)
            {
                int o = (y * w + x) * 4;
                return (src[o + 2] / 255f, src[o + 1] / 255f, src[o] / 255f);
            }

            (float R, float G, float B) SampleGl(int x, int y)
            {
                var c = SrcAt(x, y);
                return SampleGlAtlas(atlas, n, cols, atlasW, atlasH, c.R, c.G, c.B);
            }

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    float v = (y + 0.5f) / h;
                    var center = SampleGl(x, y);
                    center = MirrorFlash(center, u, v, aspect, flashAmt);
                    if (MathF.Abs(sharpAmt) > 0.0005f)
                    {
                        int xp = Math.Min(x + 1, w - 1);
                        int xm = Math.Max(x - 1, 0);
                        int yp = Math.Min(y + 1, h - 1);
                        int ym = Math.Max(y - 1, 0);
                        float ue = (xp + 0.5f) / w, uw = (xm + 0.5f) / w;
                        float vs = (yp + 0.5f) / h, vn = (ym + 0.5f) / h;
                        var e = MirrorFlash(SampleGl(xp, y), ue, v, aspect, flashAmt);
                        var wst = MirrorFlash(SampleGl(xm, y), uw, v, aspect, flashAmt);
                        var s = MirrorFlash(SampleGl(x, yp), u, vs, aspect, flashAmt);
                        var nn = MirrorFlash(SampleGl(x, ym), u, vn, aspect, flashAmt);
                        center = MirrorSharpness(center,
                            (e.R + wst.R + s.R + nn.R) * 0.25f,
                            (e.G + wst.G + s.G + nn.G) * 0.25f,
                            (e.B + wst.B + s.B + nn.B) * 0.25f,
                            sharpAmt);
                    }

                    int o = (y * w + x) * 4;
                    Assert.InRange(center.R * 255f, cpu[o + 2] - 2.5f, cpu[o + 2] + 2.5f);
                    Assert.InRange(center.G * 255f, cpu[o + 1] - 2.5f, cpu[o + 1] + 2.5f);
                    Assert.InRange(center.B * 255f, cpu[o] - 2.5f, cpu[o] + 2.5f);
                }
            }
        }

        private static (float R, float G, float B) MirrorFlash(
            (float R, float G, float B) c, float u, float v, float aspect, float amount)
        {
            if (amount <= 0.0005f)
            {
                return c;
            }

            float ax = (u - 0.5f) * aspect;
            float ay = v - 0.5f;
            float cornerNorm = MathF.Sqrt(0.25f * aspect * aspect + 0.25f);
            float radiusSq = Math.Clamp((ax * ax + ay * ay) / (cornerNorm * cornerNorm), 0f, 1f);
            float falloff = (1f - radiusSq) * (1f - radiusSq);
            float boost = amount * CameraDisplayOperators.FlashMaxBoost * falloff;
            return (
                c.R + boost * Math.Clamp(1f - c.R, 0f, 1f),
                c.G + boost * Math.Clamp(1f - c.G, 0f, 1f),
                c.B + boost * Math.Clamp(1f - c.B, 0f, 1f));
        }

        private static (float R, float G, float B) MirrorSharpness(
            (float R, float G, float B) c, float blurR, float blurG, float blurB, float amount)
        {
            float gain = amount * CameraDisplayOperators.SrgbSharpnessGain;
            return (
                Math.Clamp(c.R + gain * (c.R - blurR), 0f, 1f),
                Math.Clamp(c.G + gain * (c.G - blurG), 0f, 1f),
                Math.Clamp(c.B + gain * (c.B - blurB), 0f, 1f));
        }

        private static RawEditParameters NeutralWith(Action<RawEditParameters> mutate)
        {
            var p = Neutral();
            mutate(p);
            return p;
        }
    }
}