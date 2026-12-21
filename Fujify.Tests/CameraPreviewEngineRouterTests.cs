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
using Fujify.Services.Camera;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The CPU preview engine branch: Fujifier keeps the existing composite
    /// renderer byte-for-byte, Fotufilm and Spektrafilm use their composed LUT
    /// through the same 65^3 sampler, and a missing or malformed LUT falls back
    /// to Fujifier instead of breaking the preview.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class CameraPreviewEngineRouterTests
    {
        [Fact]
        public void FujifierEngineLeavesTheExistingRendererByteIdentical()
        {
            var fujifier = BuildFujifierRenderer();
            byte[] src = Pattern();
            byte[] direct = new byte[src.Length];
            fujifier.ApplyToPreviewBgra(src, 16, 16, direct);

            byte[] routed = new byte[src.Length];
            bool usedFotufilm = CameraPreviewEngineRouter.TryApplyFotufilm(
                RenderingEngine.Fujifier, ChannelSwapLut(), new FotufilmPreviewRenderer(),
                src, 16, 16, routed);

            Assert.False(usedFotufilm);
            // The VM's fallback is the same call the Fujifier path made before.
            fujifier.ApplyToPreviewBgra(src, 16, 16, routed);
            Assert.Equal(direct, routed);
        }

        [Fact]
        public void FotufilmEngineUsesTheComposedLut()
        {
            var lut = ChannelSwapLut();
            var renderer = new FotufilmPreviewRenderer();
            byte[] src = Pattern();

            byte[] expected = new byte[src.Length];
            renderer.ApplyToPreviewBgra(src, 16, 16, expected, lut);

            byte[] routed = new byte[src.Length];
            Assert.True(CameraPreviewEngineRouter.TryApplyFotufilm(
                RenderingEngine.Fotufilm, lut, renderer, src, 16, 16, routed));
            Assert.Equal(expected, routed);

            byte[] fujifier = new byte[src.Length];
            BuildFujifierRenderer().ApplyToPreviewBgra(src, 16, 16, fujifier);
            Assert.NotEqual(fujifier, routed);
        }

        [Fact]
        public void FujifierEngineIgnoresAComposedLut()
        {
            byte[] src = Pattern();
            byte[] dst = new byte[src.Length];
            Assert.False(CameraPreviewEngineRouter.TryApplyFotufilm(
                RenderingEngine.Fujifier, ChannelSwapLut(), new FotufilmPreviewRenderer(),
                src, 16, 16, dst));
        }

        [Fact]
        public void FotufilmEngineWithoutAValidLutFallsBackToFujifier()
        {
            var renderer = new FotufilmPreviewRenderer();
            byte[] src = Pattern();
            byte[] dst = new byte[src.Length];

            Assert.False(CameraPreviewEngineRouter.TryApplyFotufilm(
                RenderingEngine.Fotufilm, null, renderer, src, 16, 16, dst));

            var malformed = new FotufilmPreviewLut("bad", "{}", false, new float[7]);
            Assert.False(CameraPreviewEngineRouter.TryApplyFotufilm(
                RenderingEngine.Fotufilm, malformed, renderer, src, 16, 16, dst));
            Assert.All(dst, value => Assert.Equal(0, value));
        }

        [Fact]
        public void SpektrafilmEngineUsesTheComposedLutWithTheSharedSampler()
        {
            var lut = ChannelSwapSpektrafilmLut();
            var renderer = new FotufilmPreviewRenderer();
            byte[] src = Pattern();

            byte[] expected = new byte[src.Length];
            renderer.ApplyToPreviewBgra(src, 16, 16, expected, lut.Rgb, lut.Dimension);

            byte[] routed = new byte[src.Length];
            Assert.True(CameraPreviewEngineRouter.TryApply(
                RenderingEngine.Spektrafilm, null, lut, renderer, src, 16, 16, routed));
            Assert.Equal(expected, routed);

            byte[] fujifier = new byte[src.Length];
            BuildFujifierRenderer().ApplyToPreviewBgra(src, 16, 16, fujifier);
            Assert.NotEqual(fujifier, routed);
        }

        [Fact]
        public void SpektrafilmEngineWithoutAValidLutFallsBackToFujifier()
        {
            var renderer = new FotufilmPreviewRenderer();
            byte[] src = Pattern();
            byte[] dst = new byte[src.Length];

            Assert.False(CameraPreviewEngineRouter.TryApply(
                RenderingEngine.Spektrafilm, null, null, renderer, src, 16, 16, dst));

            var malformed = new SpektrafilmPreviewLut("film", "paper", "opts", new float[7]);
            Assert.False(CameraPreviewEngineRouter.TryApplySpektrafilm(
                RenderingEngine.Spektrafilm, malformed, renderer, src, 16, 16, dst));
            Assert.All(dst, value => Assert.Equal(0, value));
        }

        [Fact]
        public void EachEngineUsesOnlyItsOwnLut()
        {
            var fotufilm = ChannelSwapLut();
            var spektrafilm = ChannelSwapSpektrafilmLut();
            var renderer = new FotufilmPreviewRenderer();
            byte[] src = Pattern();
            byte[] dst = new byte[src.Length];

            // Fujifier ignores both composed looks.
            Assert.False(CameraPreviewEngineRouter.TryApply(
                RenderingEngine.Fujifier, fotufilm, spektrafilm, renderer, src, 16, 16, dst));

            // Fotufilm with no Fotufilm cube never falls through to Spektrafilm's.
            Assert.False(CameraPreviewEngineRouter.TryApply(
                RenderingEngine.Fotufilm, null, spektrafilm, renderer, src, 16, 16, dst));

            // Spektrafilm with no Spektrafilm cube never borrows Fotufilm's.
            Assert.False(CameraPreviewEngineRouter.TryApply(
                RenderingEngine.Spektrafilm, fotufilm, null, renderer, src, 16, 16, dst));

            byte[] spektraOut = new byte[src.Length];
            Assert.True(CameraPreviewEngineRouter.TryApply(
                RenderingEngine.Spektrafilm, fotufilm, spektrafilm, renderer, src, 16, 16, spektraOut));
            byte[] expected = new byte[src.Length];
            renderer.ApplyToPreviewBgra(
                src, 16, 16, expected, spektrafilm.Rgb, spektrafilm.Dimension);
            Assert.Equal(expected, spektraOut);
        }

        [Fact]
        public void SpektrafilmSamplerMapsLatticePointsExactly()
        {
            // A non-linear curve makes an axis-order or interpolation mistake visible:
            // only an exact tetrahedral lattice fetch returns the stored value.
            const int n = 65;
            var rgb = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            for (int g = 0; g < n; g++)
            for (int r = 0; r < n; r++)
            {
                float fr = r / (float)(n - 1);
                float fg = g / (float)(n - 1);
                float fb = b / (float)(n - 1);
                int at = ((b * n + g) * n + r) * 3;
                rgb[at] = fr * fr;
                rgb[at + 1] = fg * MathF.Sqrt(fg);
                rgb[at + 2] = 1f - fb;
            }
            var lut = new SpektrafilmPreviewLut("film", "paper", "opts", rgb);
            var renderer = new FotufilmPreviewRenderer();

            foreach ((int r, int g, int b) in new[] { (0, 0, 0), (64, 64, 64), (60, 2, 3), (3, 2, 60), (31, 47, 12) })
            {
                byte[] src =
                {
                    ToByte(b / (float)(n - 1)), ToByte(g / (float)(n - 1)),
                    ToByte(r / (float)(n - 1)), 255
                };
                byte[] dst = new byte[4];
                Assert.True(CameraPreviewEngineRouter.TryApplySpektrafilm(
                    RenderingEngine.Spektrafilm, lut, renderer, src, 1, 1, dst));
                int at = ((b * n + g) * n + r) * 3;
                Assert.InRange(dst[2], ToByte(rgb[at]) - 1, ToByte(rgb[at]) + 1);
                Assert.InRange(dst[1], ToByte(rgb[at + 1]) - 1, ToByte(rgb[at + 1]) + 1);
                Assert.InRange(dst[0], ToByte(rgb[at + 2]) - 1, ToByte(rgb[at + 2]) + 1);
                Assert.Equal(255, dst[3]);
            }
        }

        private static RealTimeFilmPreviewRenderer BuildFujifierRenderer()
        {
            var renderer = new RealTimeFilmPreviewRenderer();
            renderer.RebuildCompositeLut(new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                TemperatureKelvin = 5500f,
                Tint = 0f,
                ExposureEv = 0f,
                DynamicRange = DynamicRangeChoice.Dr100,
                LutStrength = 100f
            });
            return renderer;
        }

        private static FotufilmPreviewLut ChannelSwapLut() => new(
            "swap", "{}", false, BuildChannelSwapCube());

        private static SpektrafilmPreviewLut ChannelSwapSpektrafilmLut() => new(
            "film", "paper", "opts", BuildChannelSwapCube());

        // A 65^3 cube that swaps red and blue, so the composed look is visibly
        // distinct from the neutral Fujifier composite.
        private static float[] BuildChannelSwapCube()
        {
            const int n = 65;
            var rgb = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            for (int g = 0; g < n; g++)
            for (int r = 0; r < n; r++)
            {
                float fr = r / (float)(n - 1);
                float fg = g / (float)(n - 1);
                float fb = b / (float)(n - 1);
                int at = ((b * n + g) * n + r) * 3;
                rgb[at] = fb;
                rgb[at + 1] = fg;
                rgb[at + 2] = fr;
            }
            return rgb;
        }

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);

        private static byte[] Pattern()
        {
            byte[] bgra = new byte[16 * 16 * 4];
            for (int pixel = 0; pixel < 16 * 16; pixel++)
            {
                int at = pixel * 4;
                bgra[at] = (byte)(pixel * 7 % 256);
                bgra[at + 1] = (byte)(pixel * 13 % 256);
                bgra[at + 2] = (byte)(pixel * 29 % 256);
                bgra[at + 3] = 255;
            }
            return bgra;
        }
    }
}
