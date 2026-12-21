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
                DynamicRange = DynamicRangeChoice.Dr100,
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

            (byte R, byte G, byte B)[] pixels =
                [(0, 0, 0), (255, 255, 255), (51, 51, 51), (204, 153, 115), (30, 80, 230)];
            byte[] neutralFrame = Apply(Bake(Neutral()), pixels);
            byte[] frame = Apply(Bake(extreme), pixels);
            Assert.Equal(20, frame.Length);
            int changed = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (At(frame, i) != At(neutralFrame, i)) changed++;
                Assert.Equal((byte)255, frame[i * 4 + 3]);
            }
            Assert.True(changed > 0, "extreme grading must change the frame, not only stay finite");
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

        // C4e: a bright block on black so the diffusion direction is measurable.
        // The block bounds are normalized so the same scene can be rendered at
        // different frame sizes.
        private static byte[] BlockFrame(int w, int h, float left, float top, float right, float bottom)
        {
            byte[] src = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    float v = (y + 0.5f) / h;
                    byte value = u >= left && u < right && v >= top && v < bottom ? (byte)255 : (byte)0;
                    int o = (y * w + x) * 4;
                    src[o] = src[o + 1] = src[o + 2] = value;
                    src[o + 3] = 255;
                }
            }
            return src;
        }

        private static int GreenAt(byte[] bgra, int w, int x, int y) => bgra[(y * w + x) * 4 + 1];

        // (m) SoftLight zero is an exact no-op: the whole frame pass stays byte-identical.
        [Fact]
        public void SoftLight_Zero_IsExactNoOp()
        {
            byte[] frame = EdgeFrame(24, 16, 64, 192);
            byte[] plain = ApplyFrame(Bake(Neutral()), frame, 24, 16);
            byte[] zeroSoft = ApplyFrame(Bake(NeutralWith(p => p.SoftLight = 0f)), frame, 24, 16);
            Assert.Equal(plain, zeroSoft);
        }

        // (n) Golden SHA-256 of a fixed frame with SoftLight=0; guards the no-op path.
        [Fact]
        public void SoftLight_Zero_FrameGoldenHash()
        {
            byte[] frame = BlockFrame(32, 16, 0.35f, 0.25f, 0.65f, 0.75f);
            byte[] dst = ApplyFrame(Bake(NeutralWith(p => p.SoftLight = 0f)), frame, 32, 16);
            string hash = Convert.ToHexString(SHA256.HashData(dst)).ToLowerInvariant();
            Assert.Equal("800c4a0e4637a1c91267e9a3d4fb5025bf5ea00a54cf72fe810931a6ed833c0b", hash);
        }

        // (o) Glow direction: the blurred copy bleeds into dark neighbours of a
        // highlight (screen-blend lift) and the block edge step softens, while a
        // far corner outside the blur radius only carries the non-spatial contrast
        // term (identical to a uniform black frame at the same strength).
        [Fact]
        public void SoftLight_LiftsNeighboursOfHighlights_AndSoftensContrast()
        {
            const int w = 192;
            const int h = 96;
            byte[] frame = BlockFrame(w, h, 0.40f, 0.30f, 0.60f, 0.70f);
            byte[] neutral = ApplyFrame(Bake(Neutral()), frame, w, h);
            var softRenderer = Bake(NeutralWith(p => p.SoftLight = 100f));
            byte[] soft = ApplyFrame(softRenderer, frame, w, h);
            byte[] uniformBlack = ApplyFrame(softRenderer, UniformFrame(w, h, 0), w, h);

            // 5 px right of the block edge (block spans x 77..115 at y 48).
            int lifted = GreenAt(soft, w, 120, 48);
            int plain = GreenAt(neutral, w, 120, 48);
            Assert.True(lifted > plain + 4, $"diffusion must lift dark neighbours: {lifted} > {plain}");

            int neutralStep = GreenAt(neutral, w, 112, 48) - GreenAt(neutral, w, 120, 48);
            int softStep = GreenAt(soft, w, 112, 48) - GreenAt(soft, w, 120, 48);
            Assert.True(softStep < neutralStep, $"diffusion must soften the edge step: {softStep} < {neutralStep}");

            int baseline = GreenAt(uniformBlack, w, 8, 8);
            Assert.InRange(GreenAt(soft, w, 8, 8), baseline - 1, baseline + 1);
        }

        // (p) Strength is monotone: a nearer neighbour of the same highlight lifts
        // strictly more as SoftLight grows.
        [Fact]
        public void SoftLight_Strength_IsMonotone()
        {
            const int w = 192;
            const int h = 96;
            byte[] frame = BlockFrame(w, h, 0.40f, 0.30f, 0.60f, 0.70f);

            int LiftAt(float strength)
            {
                byte[] dst = ApplyFrame(Bake(NeutralWith(p => p.SoftLight = strength)), frame, w, h);
                return GreenAt(dst, w, 120, 48);
            }

            int zero = LiftAt(0f);
            int quarter = LiftAt(25f);
            int half = LiftAt(50f);
            int full = LiftAt(100f);
            Assert.True(quarter > zero, $"25 must lift above 0: {quarter} vs {zero}");
            Assert.True(half > quarter, $"50 must lift above 25: {half} vs {quarter}");
            Assert.True(full > half, $"100 must lift above 50: {full} vs {half}");
        }

        // (q) The diffusion radius is a fraction of the frame, not of the encoded
// resolution: the same scene at two source sizes (both above the 480 working
// long edge, so both blur on the same working grid) matches within tolerance.
        [Fact]
        public void SoftLight_WorkingResolution_IsStableAcrossFrameSizes()
        {
            var recipe = NeutralWith(p => p.SoftLight = 60f);
            const int smallW = 576, smallH = 288, largeW = 1152, largeH = 576;
            byte[] small = ApplyFrame(Bake(recipe), BlockFrame(smallW, smallH, 0.40f, 0.30f, 0.60f, 0.70f), smallW, smallH);
            byte[] large = ApplyFrame(Bake(recipe), BlockFrame(largeW, largeH, 0.40f, 0.30f, 0.60f, 0.70f), largeW, largeH);

            float[] us = [0.68f, 0.50f, 0.72f, 0.10f, 0.50f, 0.90f];
            float[] vs = [0.50f, 0.50f, 0.10f, 0.50f, 0.90f, 0.60f];
            for (int i = 0; i < us.Length; i++)
            {
                int sx = Math.Clamp((int)(us[i] * smallW), 0, smallW - 1);
                int sy = Math.Clamp((int)(vs[i] * smallH), 0, smallH - 1);
                int lx = Math.Clamp((int)(us[i] * largeW), 0, largeW - 1);
                int ly = Math.Clamp((int)(vs[i] * largeH), 0, largeH - 1);
                int s = GreenAt(small, smallW, sx, sy);
                int l = GreenAt(large, largeW, lx, ly);
                Assert.InRange(l, s - 6, s + 6);
            }
        }

        // (r) Extreme SoftLight stays in gamut and keeps opaque alpha.
        [Fact]
        public void SoftLight_Extreme_StaysFiniteAndInGamut()
        {
            var renderer = Bake(NeutralWith(p => p.SoftLight = 100f));
            (byte[] Frame, int W, int H)[] frames =
            [
                (UniformFrame(16, 8, 0), 16, 8),
                (UniformFrame(16, 8, 255), 16, 8),
                (EdgeFrame(16, 8, 0, 255), 16, 8),
                (BlockFrame(32, 16, 0.35f, 0.25f, 0.65f, 0.75f), 32, 16)
            ];
            foreach (var (frame, w, h) in frames)
            {
                byte[] dst = ApplyFrame(renderer, frame, w, h);
                Assert.Equal(frame.Length, dst.Length);
                for (int i = 0; i < w * h; i++)
                {
                    Assert.Equal(255, dst[i * 4 + 3]);
                }
            }
        }

        // (s) GL runtime is device-only; mirror the C4e multi-pass math with the
        // RGBA8 storage precision of the ES2 working targets (H and V passes are
        // quantized between passes, as an RGBA8 FBO stores them) and compare to
        // the CPU stage with both active.
        [Theory]
        [InlineData(30f)]
        [InlineData(60f)]
        [InlineData(100f)]
        public void SoftLight_GlMultiPassMirror_MatchesCpu(float softLight)
        {
            const int w = 48;
            const int h = 32;
            byte[] source = BlockFrame(w, h, 0.35f, 0.25f, 0.65f, 0.75f);
            byte[] cpu = ApplyFrame(Bake(NeutralWith(p => p.SoftLight = softLight)), source, w, h);
            byte[] display = ApplyFrame(Bake(Neutral()), source, w, h);
            float strength = Math.Clamp(softLight / 100f, 0f, 1f);
            byte[] gl = MirrorGlSoftLightPasses(display, w, h, strength);

            for (int i = 0; i < w * h; i++)
            {
                int o = i * 4;
                int dx = Math.Abs(gl[o + 2] - cpu[o + 2]);
                int dy = Math.Abs(gl[o + 1] - cpu[o + 1]);
                int dz = Math.Abs(gl[o] - cpu[o]);
                Assert.True(dx <= 3 && dy <= 3 && dz <= 3,
                    $"pixel {i % w},{i / w} cpu=({cpu[o + 2]},{cpu[o + 1]},{cpu[o]}) " +
                    $"gl=({gl[o + 2]},{gl[o + 1]},{gl[o]}) strength={softLight}");
            }
        }

        // Mirrors RenderPreviewScene: cube target (RGBA8 display frame) -> blur H
        // target -> blur V target -> screen-blend composite. Each intermediate
        // target is RGBA8, so the planes are re-quantized between passes.
        private static byte[] MirrorGlSoftLightPasses(byte[] display, int w, int h, float strength)
        {
            var (ww, wh) = CameraDisplayOperators.SoftLightWorkingSize(w, h);
            float[] offsets = CameraDisplayOperators.SoftLightBlurOffsets;
            float[] weights = CameraDisplayOperators.SoftLightBlurWeights;
            float center = CameraDisplayOperators.SoftLightBlurCenterWeight;

            float[] hPlane = new float[ww * wh * 3];
            for (int y = 0; y < wh; y++)
            {
                float v = (y + 0.5f) / wh;
                for (int x = 0; x < ww; x++)
                {
                    float u = (x + 0.5f) / ww;
                    var c = SampleTestFrame(display, w, h, u, v);
                    float r = c.R * center, g = c.G * center, b = c.B * center;
                    for (int tap = 0; tap < offsets.Length; tap++)
                    {
                        float off = offsets[tap] * CameraDisplayOperators.SoftLightHorizontalSpread / ww;
                        float wgt = weights[tap];
                        var p = SampleTestFrame(display, w, h, Math.Clamp(u + off, 0f, 1f), v);
                        r += p.R * wgt; g += p.G * wgt; b += p.B * wgt;
                        p = SampleTestFrame(display, w, h, Math.Clamp(u - off, 0f, 1f), v);
                        r += p.R * wgt; g += p.G * wgt; b += p.B * wgt;
                    }
                    int o = (y * ww + x) * 3;
                    hPlane[o] = Quantize(r);
                    hPlane[o + 1] = Quantize(g);
                    hPlane[o + 2] = Quantize(b);
                }
            }

            float[] vPlane = new float[ww * wh * 3];
            for (int y = 0; y < wh; y++)
            {
                float v = (y + 0.5f) / wh;
                for (int x = 0; x < ww; x++)
                {
                    float u = (x + 0.5f) / ww;
                    var c = SampleTestPlane(hPlane, ww, wh, u, v);
                    float r = c.R * center, g = c.G * center, b = c.B * center;
                    for (int tap = 0; tap < offsets.Length; tap++)
                    {
                        float off = offsets[tap] * CameraDisplayOperators.SoftLightVerticalSpread / wh;
                        float wgt = weights[tap];
                        var p = SampleTestPlane(hPlane, ww, wh, u, Math.Clamp(v + off, 0f, 1f));
                        r += p.R * wgt; g += p.G * wgt; b += p.B * wgt;
                        p = SampleTestPlane(hPlane, ww, wh, u, Math.Clamp(v - off, 0f, 1f));
                        r += p.R * wgt; g += p.G * wgt; b += p.B * wgt;
                    }
                    int o = (y * ww + x) * 3;
                    vPlane[o] = Quantize(r);
                    vPlane[o + 1] = Quantize(g);
                    vPlane[o + 2] = Quantize(b);
                }
            }

            byte[] result = new byte[display.Length];
            float screenMix = CameraDisplayOperators.SoftLightScreenMix;
            float strengthScale = strength * CameraDisplayOperators.SoftLightStrengthScale;
            float lumaLift = strength * CameraDisplayOperators.SoftLightLumaLift;
            float contrastSoften = 1f - strength * CameraDisplayOperators.SoftLightContrastSoften;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var c = SampleTestFrame(display, w, h, (x + 0.5f) / w, (y + 0.5f) / h);
                    var s = SampleTestPlane(vPlane, ww, wh, (x + 0.5f) / w, (y + 0.5f) / h);
                    float luma = 0.2126f * s.R + 0.7152f * s.G + 0.0722f * s.B;
                    float r = Screen(c.R, s.R, screenMix, strengthScale);
                    float g = Screen(c.G, s.G, screenMix, strengthScale);
                    float b = Screen(c.B, s.B, screenMix, strengthScale);
                    int o = (y * w + x) * 4;
                    result[o + 2] = ToByte((r + luma * lumaLift - 0.5f) * contrastSoften + 0.5f);
                    result[o + 1] = ToByte((g + luma * lumaLift - 0.5f) * contrastSoften + 0.5f);
                    result[o] = ToByte((b + luma * lumaLift - 0.5f) * contrastSoften + 0.5f);
                    result[o + 3] = 255;
                }
            }
            return result;
        }

        private static float Screen(float channel, float blurred, float mix, float strengthScale)
        {
            float screen = 1f - (1f - channel) * (1f - blurred);
            float glow = channel + (screen - channel) * mix;
            return channel + (glow - channel) * strengthScale;
        }

        private static float Quantize(float value) =>
            MathF.Round(Math.Clamp(value, 0f, 1f) * 255f, MidpointRounding.AwayFromZero) / 255f;

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)(Math.Clamp(value, 0f, 1f) * 255f + 0.5f), 0, 255);

        private static (float R, float G, float B) SampleTestFrame(
            byte[] bgra, int w, int h, float u, float v)
        {
            float x = Math.Clamp(u * w - 0.5f, 0f, w - 1f);
            float y = Math.Clamp(v * h - 0.5f, 0f, h - 1f);
            int x0 = (int)MathF.Floor(x);
            int y0 = (int)MathF.Floor(y);
            int x1 = Math.Min(x0 + 1, w - 1);
            int y1 = Math.Min(y0 + 1, h - 1);
            float fx = x - x0;
            float fy = y - y0;
            float w00 = (1f - fx) * (1f - fy);
            float w10 = fx * (1f - fy);
            float w01 = (1f - fx) * fy;
            float w11 = fx * fy;
            int i00 = (y0 * w + x0) * 4;
            int i10 = (y0 * w + x1) * 4;
            int i01 = (y1 * w + x0) * 4;
            int i11 = (y1 * w + x1) * 4;
            return (
                (bgra[i00 + 2] * w00 + bgra[i10 + 2] * w10 + bgra[i01 + 2] * w01 + bgra[i11 + 2] * w11) / 255f,
                (bgra[i00 + 1] * w00 + bgra[i10 + 1] * w10 + bgra[i01 + 1] * w01 + bgra[i11 + 1] * w11) / 255f,
                (bgra[i00] * w00 + bgra[i10] * w10 + bgra[i01] * w01 + bgra[i11] * w11) / 255f);
        }

        private static (float R, float G, float B) SampleTestPlane(
            float[] plane, int w, int h, float u, float v)
        {
            float x = Math.Clamp(u * w - 0.5f, 0f, w - 1f);
            float y = Math.Clamp(v * h - 0.5f, 0f, h - 1f);
            int x0 = (int)MathF.Floor(x);
            int y0 = (int)MathF.Floor(y);
            int x1 = Math.Min(x0 + 1, w - 1);
            int y1 = Math.Min(y0 + 1, h - 1);
            float fx = x - x0;
            float fy = y - y0;
            float w00 = (1f - fx) * (1f - fy);
            float w10 = fx * (1f - fy);
            float w01 = (1f - fx) * fy;
            float w11 = fx * fy;
            int i00 = (y0 * w + x0) * 3;
            int i10 = (y0 * w + x1) * 3;
            int i01 = (y1 * w + x0) * 3;
            int i11 = (y1 * w + x1) * 3;
            return (
                plane[i00] * w00 + plane[i10] * w10 + plane[i01] * w01 + plane[i11] * w11,
                plane[i00 + 1] * w00 + plane[i10 + 1] * w10 + plane[i01 + 1] * w01 + plane[i11 + 1] * w11,
                plane[i00 + 2] * w00 + plane[i10 + 2] * w10 + plane[i01 + 2] * w01 + plane[i11 + 2] * w11);
        }

        // (t) C4fg Local Laplacian H/S: zero is an exact no-op and the neutral
        // frame hash is unchanged from the pre-C4fg pipeline.
        [Fact]
        public void LocalTone_Zero_IsExactNoOp_AndFrameGoldenHash()
        {
            byte[] frame = BlockFrame(32, 16, 0.35f, 0.25f, 0.65f, 0.75f);
            byte[] plain = ApplyFrame(Bake(Neutral()), frame, 32, 16);
            byte[] zero = ApplyFrame(Bake(NeutralWith(p =>
            {
                p.Highlights = 0f;
                p.Shadows = 0f;
            })), frame, 32, 16);
            Assert.Equal(plain, zero);

            string hash = Convert.ToHexString(SHA256.HashData(zero)).ToLowerInvariant();
            Assert.Equal("800c4a0e4637a1c91267e9a3d4fb5025bf5ea00a54cf72fe810931a6ed833c0b", hash);
        }

        // (u) Highlights raise the bright side only; the inverse lowers it and
        // leaves the shadow side untouched.
        [Fact]
        public void Highlights_LiftHighlights_NotShadows()
        {
            const int w = 64, h = 32;
            byte[] frame = EdgeFrame(w, h, 40, 235);
            byte[] neutral = ApplyFrame(Bake(Neutral()), frame, w, h);
            byte[] up = ApplyFrame(Bake(NeutralWith(p => p.Highlights = 100f)), frame, w, h);
            byte[] down = ApplyFrame(Bake(NeutralWith(p => p.Highlights = -100f)), frame, w, h);

            const int y = 16;
            int bright = GreenAt(neutral, w, 56, y);
            int dark = GreenAt(neutral, w, 8, y);
            Assert.True(GreenAt(up, w, 56, y) > bright + 2,
                $"highlights +100 must brighten highlights: {GreenAt(up, w, 56, y)} > {bright}");
            Assert.True(GreenAt(down, w, 56, y) < bright - 2,
                $"highlights -100 must darken highlights: {GreenAt(down, w, 56, y)} < {bright}");
            Assert.InRange(GreenAt(up, w, 8, y), dark - 1, dark + 1);
            Assert.InRange(GreenAt(down, w, 8, y), dark - 1, dark + 1);
        }

        // (v) Shadows raise the dark side only; the inverse lowers it and leaves
        // the highlight side untouched.
        [Fact]
        public void Shadows_LiftShadows_NotHighlights()
        {
            const int w = 64, h = 32;
            byte[] frame = EdgeFrame(w, h, 40, 235);
            byte[] neutral = ApplyFrame(Bake(Neutral()), frame, w, h);
            byte[] up = ApplyFrame(Bake(NeutralWith(p => p.Shadows = 100f)), frame, w, h);
            byte[] down = ApplyFrame(Bake(NeutralWith(p => p.Shadows = -100f)), frame, w, h);

            const int y = 16;
            int dark = GreenAt(neutral, w, 8, y);
            int bright = GreenAt(neutral, w, 56, y);
            Assert.True(GreenAt(up, w, 8, y) > dark + 1,
                $"shadows +100 must brighten shadows: {GreenAt(up, w, 8, y)} > {dark}");
            Assert.True(GreenAt(down, w, 8, y) < dark - 1,
                $"shadows -100 must darken shadows: {GreenAt(down, w, 8, y)} < {dark}");
            Assert.InRange(GreenAt(up, w, 56, y), bright - 1, bright + 1);
            Assert.InRange(GreenAt(down, w, 56, y), bright - 1, bright + 1);
        }

        private static byte[] PatchFrame(int w, int h, byte field, byte patch, float left, float top, float right, float bottom)
        {
            byte[] src = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    float v = (y + 0.5f) / h;
                    byte value = u >= left && u < right && v >= top && v < bottom ? patch : field;
                    int o = (y * w + x) * 4;
                    src[o] = src[o + 1] = src[o + 2] = value;
                    src[o + 3] = 255;
                }
            }
            return src;
        }

        // (w) Locality: the same dark patch responds differently when it sits on a
        // bright field than when the frame's own dark end is near that level.
        [Fact]
        public void LocalTone_Locality_DependsOnSurroundingField()
        {
            const int w = 64, h = 64;
            byte[] onBright = PatchFrame(w, h, 235, 40, 0.42f, 0.42f, 0.58f, 0.58f);
            byte[] onDark = PatchFrame(w, h, 12, 40, 0.42f, 0.42f, 0.58f, 0.58f);
            var recipe = NeutralWith(p => p.Shadows = 100f);

            byte[] brightResult = ApplyFrame(Bake(recipe), onBright, w, h);
            byte[] darkResult = ApplyFrame(Bake(recipe), onDark, w, h);
            byte[] brightNeutral = ApplyFrame(Bake(Neutral()), onBright, w, h);
            byte[] darkNeutral = ApplyFrame(Bake(Neutral()), onDark, w, h);

            int brightLift = GreenAt(brightResult, w, 32, 32) - GreenAt(brightNeutral, w, 32, 32);
            int darkLift = GreenAt(darkResult, w, 32, 32) - GreenAt(darkNeutral, w, 32, 32);
            Assert.True(Math.Abs(brightLift - darkLift) >= 2,
                $"tone lift must depend on the neighbourhood: bright-field {brightLift} vs dark-field {darkLift}");
        }

        // (x) GL runtime is device-only; mirror the ES2 multi-pass with RGBA8
        // color storage, 16-bit encoded level textures and 8-bit stats, then
        // compare with the float CPU capture stage.
        [Theory]
        [InlineData(100f, 0f)]
        [InlineData(0f, 100f)]
        [InlineData(-100f, 0f)]
        [InlineData(0f, -100f)]
        [InlineData(60f, 60f)]
        [InlineData(-60f, -60f)]
        public void LocalTone_GlStorageMirror_MatchesCpu(float highlights, float shadows)
        {
            const int w = 48, h = 32;
            byte[] scene = BlockFrame(w, h, 0.35f, 0.25f, 0.65f, 0.75f);
            byte[] cubeFrame = ApplyFrame(Bake(Neutral()), scene, w, h);
            byte[] cpu = ApplyFrame(Bake(NeutralWith(p =>
            {
                p.Highlights = highlights;
                p.Shadows = shadows;
            })), scene, w, h);
            byte[] gl = MirrorGlLocalTone(cubeFrame, w, h, highlights, shadows);

            for (int i = 0; i < w * h; i++)
            {
                int o = i * 4;
                Assert.True(Math.Abs(gl[o + 2] - cpu[o + 2]) <= 6 &&
                            Math.Abs(gl[o + 1] - cpu[o + 1]) <= 6 &&
                            Math.Abs(gl[o] - cpu[o]) <= 6,
                    $"pixel {i % w},{i / w} cpu=({cpu[o + 2]},{cpu[o + 1]},{cpu[o]}) " +
                    $"gl=({gl[o + 2]},{gl[o + 1]},{gl[o]}) H={highlights} S={shadows}");
            }
        }

        private static float ToneQ16(float level)
        {
            float t = Math.Clamp((level - CameraLocalTone.LevelMin) / CameraLocalTone.LevelRange, 0f, 1f);
            float v = MathF.Floor(t * 65535f + 0.5f);
            return v / 65535f * CameraLocalTone.LevelRange + CameraLocalTone.LevelMin;
        }

        private static float ToneQ8(float level)
        {
            float t = Math.Clamp((level - CameraLocalTone.LevelMin) / CameraLocalTone.LevelRange, 0f, 1f);
            float v = MathF.Floor(t * 255f + 0.5f);
            return v / 255f * CameraLocalTone.LevelRange + CameraLocalTone.LevelMin;
        }

        private static float ToneLog2(float r, float g, float b) =>
            MathF.Log2(CameraLocalTone.Flare + 0.2126f * r + 0.7152f * g + 0.0722f * b);

        private static float SampleToneLevel(float[] plane, int pw, int ph, float u, float v)
        {
            float x = Math.Clamp(u, 0f, 1f) * pw - 0.5f;
            float y = Math.Clamp(v, 0f, 1f) * ph - 0.5f;
            int x0 = Math.Clamp((int)MathF.Floor(x), 0, pw - 1);
            int y0 = Math.Clamp((int)MathF.Floor(y), 0, ph - 1);
            int x1 = Math.Min(x0 + 1, pw - 1);
            int y1 = Math.Min(y0 + 1, ph - 1);
            float fx = Math.Clamp(x - x0, 0f, 1f);
            float fy = Math.Clamp(y - y0, 0f, 1f);
            float top = plane[y0 * pw + x0] * (1f - fx) + plane[y0 * pw + x1] * fx;
            float bot = plane[y1 * pw + x0] * (1f - fx) + plane[y1 * pw + x1] * fx;
            return top * (1f - fy) + bot * fy;
        }

        private static float JointToneQ16(float[] plane, int pw, int ph, float u, float v, float level)
        {
            float px = Math.Clamp(u, 0f, 1f) * pw - 0.5f;
            float py = Math.Clamp(v, 0f, 1f) * ph - 0.5f;
            int x0 = Math.Clamp((int)MathF.Floor(px), 0, pw - 1);
            int y0 = Math.Clamp((int)MathF.Floor(py), 0, ph - 1);
            int x1 = Math.Min(x0 + 1, pw - 1);
            int y1 = Math.Min(y0 + 1, ph - 1);
            float fx = px - MathF.Floor(px);
            float fy = py - MathF.Floor(py);
            float Weight(float b)
            {
                float d = (b - level) / CameraLocalTone.UpsampleRange;
                return MathF.Exp(-0.5f * d * d) + CameraLocalTone.UpsampleFloor;
            }
            float w00 = (1f - fx) * (1f - fy) * Weight(plane[y0 * pw + x0]);
            float w10 = fx * (1f - fy) * Weight(plane[y0 * pw + x1]);
            float w01 = (1f - fx) * fy * Weight(plane[y1 * pw + x0]);
            float w11 = fx * fy * Weight(plane[y1 * pw + x1]);
            float sum = w00 + w10 + w01 + w11;
            if (sum <= 1e-8f) return level;
            return (plane[y0 * pw + x0] * w00 + plane[y0 * pw + x1] * w10 +
                    plane[y1 * pw + x0] * w01 + plane[y1 * pw + x1] * w11) / sum;
        }

        private static byte[] MirrorGlLocalTone(byte[] cube, int w, int h, float highlights, float shadows)
        {
            float hAmt = Math.Clamp(highlights / 100f, -1f, 1f);
            float sAmt = Math.Clamp(shadows / 100f, -1f, 1f);
            float[] color = new float[w * h * 3];
            float[] luma = new float[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int s = (y * w + x) * 4, d = (y * w + x) * 3;
                    float r = cube[s + 2] / 255f, g = cube[s + 1] / 255f, b = cube[s] / 255f;
                    color[d] = r; color[d + 1] = g; color[d + 2] = b;
                    luma[y * w + x] = ToneLog2(r, g, b);
                }
            }

            var (b1W, b1H) = CameraLocalTone.LevelSize(w, h, 0);
            var (b2W, b2H) = CameraLocalTone.LevelSize(w, h, 1);
            var (b3W, b3H) = CameraLocalTone.LevelSize(w, h, 2);
            float[] b1 = new float[b1W * b1H];
            float[] b2 = new float[b2W * b2H];
            float[] b3 = new float[b3W * b3H];
            float sx = 0.5f / w, sy = 0.5f / h;
            for (int y = 0; y < b1H; y++)
            {
                for (int x = 0; x < b1W; x++)
                {
                    float u = (x + 0.5f) / b1W, v = (y + 0.5f) / b1H;
                    float sum = 0f;
                    for (int tap = 0; tap < 4; tap++)
                    {
                        float du = (tap & 1) == 0 ? -sx : sx;
                        float dv = (tap & 2) == 0 ? -sy : sy;
                        float tu = Math.Clamp(u + du, 0f, 1f), tv = Math.Clamp(v + dv, 0f, 1f);
                        float fx = tu * w - 0.5f, fy = tv * h - 0.5f;
                        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, w - 1);
                        int y0 = Math.Clamp((int)MathF.Floor(fy), 0, h - 1);
                        int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
                        float ax = Math.Clamp(fx - x0, 0f, 1f), ay = Math.Clamp(fy - y0, 0f, 1f);
                        float top = luma[y0 * w + x0] * (1f - ax) + luma[y0 * w + x1] * ax;
                        float bot = luma[y1 * w + x0] * (1f - ax) + luma[y1 * w + x1] * ax;
                        sum += top * (1f - ay) + bot * ay;
                    }
                    b1[y * b1W + x] = ToneQ16(sum * 0.25f);
                }
            }
            DownsampleMirror(b1, b1W, b1H, b2, b2W, b2H);
            DownsampleMirror(b2, b2W, b2H, b3, b3W, b3H);

            float low = 1e9f, high = -1e9f;
            for (int y = 0; y < CameraLocalTone.StatsGrid; y++)
            {
                for (int x = 0; x < CameraLocalTone.StatsGrid; x++)
                {
                    float value = SampleToneLevel(b3, b3W, b3H,
                        (x + 0.5f) / CameraLocalTone.StatsGrid, (y + 0.5f) / CameraLocalTone.StatsGrid);
                    low = MathF.Min(low, value);
                    high = MathF.Max(high, value);
                }
            }

            float statsLow = ToneQ8(low);
            float statsHigh = ToneQ8(high);
            bool valid = statsHigh > statsLow && statsHigh > -11f;
            float shift = valid ? MathF.Min(statsHigh - CameraLocalTone.ReferenceHigh, 0f) : 0f;
            float highlightKnee = CameraLocalTone.HighlightKnee + shift;
            float shadowKnee = CameraLocalTone.ShadowKnee + shift;
            float blackLevel = valid
                ? Math.Clamp(statsLow, CameraLocalTone.BlackLevel, CameraLocalTone.BlackFloor)
                : CameraLocalTone.BlackLevel;
            float fillLow = CameraLocalTone.FillGateLow + shift;
            float fillHigh = CameraLocalTone.FillGateHigh + shift;

            byte[] result = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int d = (y * w + x) * 3;
                    float r = color[d], g = color[d + 1], b = color[d + 2];
                    float luminance = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    int o = (y * w + x) * 4;
                    result[o + 3] = 255;
                    if (luminance <= 0f)
                    {
                        result[o] = ToByte(b);
                        result[o + 1] = ToByte(g);
                        result[o + 2] = ToByte(r);
                        continue;
                    }

                    float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                    float level = luma[y * w + x];
                    float base1 = JointToneQ16(b1, b1W, b1H, u, v, level);
                    float base2 = JointToneQ16(b2, b2W, b2H, u, v, level);
                    float base3 = JointToneQ16(b3, b3W, b3H, u, v, level);

                    float blackGate = Smooth(blackLevel, blackLevel + CameraLocalTone.BlackFade, level);
                    float shadowGate = sAmt > 0f ? blackGate : 1f;
                    float fillGate = Smooth(fillLow, fillHigh, level);
                    float local = Band(base1 - base2, sAmt * fillGate * CameraLocalTone.BandAmountScale, CameraLocalTone.BandSigma1)
                        + Band(base2 - base3, sAmt * fillGate * CameraLocalTone.BandAmountScale, CameraLocalTone.BandSigma2);
                    float tonal =
                        CameraLocalTone.HighlightScale * hAmt * Knee(level - highlightKnee, CameraLocalTone.HighlightWidth)
                        + CameraLocalTone.ShadowScale * sAmt * shadowGate * Knee(shadowKnee - level, CameraLocalTone.ShadowWidth);
                    float adjusted = MathF.Pow(2f, level + tonal + local) - CameraLocalTone.Flare;
                    float gain = Math.Clamp(adjusted / luminance, CameraLocalTone.MinGain, CameraLocalTone.MaxGain);
                    result[o] = ToByte(b * gain);
                    result[o + 1] = ToByte(g * gain);
                    result[o + 2] = ToByte(r * gain);
                }
            }
            return result;
        }

        private static void DownsampleMirror(float[] src, int sw, int sh, float[] dst, int dw, int dh)
        {
            for (int y = 0; y < dh; y++)
            {
                for (int x = 0; x < dw; x++)
                {
                    float u = (x + 0.5f) / dw, v = (y + 0.5f) / dh;
                    float hx = 0.5f / sw, hy = 0.5f / sh;
                    float sum = SampleToneLevel(src, sw, sh, u - hx, v - hy)
                        + SampleToneLevel(src, sw, sh, u + hx, v - hy)
                        + SampleToneLevel(src, sw, sh, u - hx, v + hy)
                        + SampleToneLevel(src, sw, sh, u + hx, v + hy);
                    dst[y * dw + x] = ToneQ16(sum * 0.25f);
                }
            }
        }

        private static float Smooth(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static float Knee(float distance, float width) =>
            width * (1f - MathF.Exp(-MathF.Max(distance, 0f) / width));

        private static float Band(float band, float amount, float sigma)
        {
            float magnitude = MathF.Max(-band, 0f);
            return amount * magnitude * magnitude / (magnitude + sigma);
        }

        private static RawEditParameters NeutralWith(Action<RawEditParameters> mutate)
        {
            var p = Neutral();
            mutate(p);
            return p;
        }
    }
}
