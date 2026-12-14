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
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Fujify.Services.Camera.Spektrafilm;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Headless verification of the Spektrafilm preview color contract and the pointwise
    /// 65^3 display-sRGB composer. The colour helpers always run; the composer tests need a
    /// locally built spektrafilm_ffi.dll (scripts/build-spektrafilm-ffi-windows.ps1) and
    /// record the reason and pass when it is absent — device coverage comes later.
    /// </summary>
    [Trait("Category", "Fast")]
    public class SpektrafilmComposeTests
    {
        private const string NegativeFilm = "kodak_portra_400";
        private const string NegativePaper = "kodak_portra_endura";
        private const string PositiveFilm = "fujifilm_velvia_100";

        private readonly ITestOutputHelper _output;

        public SpektrafilmComposeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void ColorContract_SrgbTransferMatchesReferenceVectors()
        {
            Assert.Equal(0.0031308f, SpektrafilmColorContract.SrgbToLinear(0.04045f), 1e-6f);
            Assert.Equal(0.21404114f, SpektrafilmColorContract.SrgbToLinear(0.5f), 1e-6f);
            Assert.Equal(0.0f, SpektrafilmColorContract.SrgbToLinear(0f));
            Assert.Equal(1.0f, SpektrafilmColorContract.SrgbToLinear(1f), 1e-7f);

            Assert.Equal(0.04045f, SpektrafilmColorContract.LinearToSrgb(0.0031308f), 1e-6f);
            Assert.Equal(0.5f, SpektrafilmColorContract.LinearToSrgb(0.21404114f), 1e-6f);
            Assert.Equal(0.0f, SpektrafilmColorContract.LinearToSrgb(-0.1f));
            Assert.Equal(1.0f, SpektrafilmColorContract.LinearToSrgb(2f));
        }

        [Fact]
        public void ColorContract_ProPhotoTransferMatchesEngine()
        {
            // 2^-9 maps to 2^-5 on both sides of the engine's linear toe.
            Assert.Equal(0.03125f, SpektrafilmColorContract.ProPhotoEncode(0.001953125f), 1e-7f);
            Assert.Equal(0.001953125f, SpektrafilmColorContract.ProPhotoDecode(0.03125f), 1e-7f);
            Assert.Equal(0.0f, SpektrafilmColorContract.ProPhotoEncode(-0.5f));
            Assert.Equal(1.0f, SpektrafilmColorContract.ProPhotoEncode(2f));

            foreach (float value in new[] { 0.002f, 0.05f, 0.18f, 0.5f, 0.9f })
            {
                float roundTrip = SpektrafilmColorContract.ProPhotoDecode(
                    SpektrafilmColorContract.ProPhotoEncode(value));
                Assert.Equal(value, roundTrip, 1e-6f);
            }
            // 0.18^ (1/1.8) on the pure power segment.
            Assert.Equal(0.385662f, SpektrafilmColorContract.ProPhotoEncode(0.18f), 2e-4f);
        }

        [Fact]
        public void ColorContract_SrgbToProPhotoWhitePointAndRoundTrip()
        {
            SpektrafilmColorContract.DisplaySrgbToLinearProPhoto(1f, 1f, 1f,
                out float wr, out float wg, out float wb);
            _output.WriteLine($"sRGB white -> linear ProPhoto {wr:F7}/{wg:F7}/{wb:F7}");
            Assert.Equal(1f, wr, 1e-5f);
            Assert.Equal(1f, wg, 1e-5f);
            Assert.Equal(1f, wb, 1e-5f);

            SpektrafilmColorContract.DisplaySrgbToLinearProPhoto(0f, 0f, 0f,
                out float br, out float bg, out float bb);
            Assert.Equal(0f, br);
            Assert.Equal(0f, bg);
            Assert.Equal(0f, bb);

            // Linear sRGB red is the first column of the documented D65-to-D50 product.
            SpektrafilmColorContract.DisplaySrgbToLinearProPhoto(1f, 0f, 0f,
                out float rr, out float rg, out float rb);
            Assert.Equal(SpektrafilmColorContract.SrgbToProPhoto00, rr, 1e-6f);
            Assert.Equal(SpektrafilmColorContract.SrgbToProPhoto10, rg, 1e-6f);
            Assert.Equal(SpektrafilmColorContract.SrgbToProPhoto20, rb, 1e-6f);

            SpektrafilmColorContract.DisplaySrgbToLinearProPhoto(0.3f, 0.6f, 0.2f,
                out float pr, out float pg, out float pb);
            SpektrafilmColorContract.LinearProPhotoToDisplaySrgb(pr, pg, pb,
                out float backR, out float backG, out float backB);
            Assert.Equal(0.3f, backR, 2e-5f);
            Assert.Equal(0.6f, backG, 2e-5f);
            Assert.Equal(0.2f, backB, 2e-5f);
        }

        [Fact]
        public void Composer_ComposesSaneDisplayLutForNegativeFilm()
        {
            if (!Available(out string? error))
            {
                _output.WriteLine("SKIPPED: " + error);
                return;
            }
            var service = SpektrafilmService.Instance;
            Assert.True(
                service.TryComposePreviewLut(NegativeFilm, NegativePaper, out SpektrafilmPreviewLut? lut, out error),
                error);
            Assert.NotNull(lut);
            Assert.Equal(65, lut!.Dimension);
            Assert.Equal(65 * 65 * 65 * 3, lut.Rgb.Length);
            AssertDomain(lut.Rgb, "negative");

            float maxSpread = 0f;
            float previousY = -1f;
            foreach (int level in new[] { 0, 8, 16, 32, 48, 56, 64 })
            {
                Node(lut.Rgb, level, level, level, out float r, out float g, out float b);
                float spread = Math.Max(Math.Abs(r - g), Math.Abs(g - b));
                maxSpread = Math.Max(maxSpread, spread);
                float y = 0.2126f * SpektrafilmColorContract.SrgbToLinear(r)
                    + 0.7152f * SpektrafilmColorContract.SrgbToLinear(g)
                    + 0.0722f * SpektrafilmColorContract.SrgbToLinear(b);
                _output.WriteLine($"neutral {level / 64f:F3} -> {r:F4}/{g:F4}/{b:F4} (Y={y:F4})");
                Assert.True(y >= previousY - 1e-4f,
                    $"luminance fell at neutral {level}: {y:F6} after {previousY:F6}");
                previousY = y;
            }
            _output.WriteLine($"max neutral channel spread {maxSpread:F4}");
            Assert.InRange(maxSpread, 0f, 0.06f);

            Node(lut.Rgb, 0, 0, 0, out float blackR, out float blackG, out float blackB);
            Node(lut.Rgb, 64, 64, 64, out float whiteR, out float whiteG, out float whiteB);
            _output.WriteLine($"black {blackR:F4}/{blackG:F4}/{blackB:F4}, " +
                              $"white {whiteR:F4}/{whiteG:F4}/{whiteB:F4}");
            Assert.InRange(blackR + blackG + blackB, 0f, 0.5f);
            Assert.InRange(whiteR + whiteG + whiteB, 1.5f, 3f);
        }

        [Fact]
        public void Composer_ComposesPositiveDirectScan()
        {
            if (!Available(out string? error))
            {
                _output.WriteLine("SKIPPED: " + error);
                return;
            }
            var service = SpektrafilmService.Instance;
            Assert.True(
                service.TryComposePreviewLut(PositiveFilm, null, out SpektrafilmPreviewLut? lut, out error),
                error);
            Assert.NotNull(lut);
            Assert.Null(lut!.PaperId);
            Assert.Equal(65 * 65 * 65 * 3, lut.Rgb.Length);
            AssertDomain(lut.Rgb, "positive");

            Node(lut.Rgb, 32, 32, 32, out float r, out float g, out float b);
            _output.WriteLine($"positive neutral 0.5 -> {r:F4}/{g:F4}/{b:F4}");
            Assert.InRange(Math.Max(Math.Abs(r - g), Math.Abs(g - b)), 0f, 0.08f);
        }

        [Fact]
        public void Composer_IsDeterministicAndCached()
        {
            if (!Available(out string? error))
            {
                _output.WriteLine("SKIPPED: " + error);
                return;
            }
            var service = SpektrafilmService.Instance;
            Assert.True(service.TryGenerate(NegativeFilm, NegativePaper,
                out SpektrafilmGenerated? generated, out error), error);
            float[]? first = SpektrafilmPreviewComposer.Compose(generated!, out error);
            Assert.NotNull(first);
            float[]? second = SpektrafilmPreviewComposer.Compose(generated!, out error);
            Assert.NotNull(second);
            Assert.Equal(Hash(first!), Hash(second!));
            _output.WriteLine("composed hash " + Hash(first!));

            Assert.True(service.TryComposePreviewLut(NegativeFilm, NegativePaper,
                out SpektrafilmPreviewLut? cachedFirst, out error), error);
            Assert.True(service.TryComposePreviewLut(NegativeFilm, NegativePaper,
                out SpektrafilmPreviewLut? cachedSecond, out error), error);
            Assert.Same(cachedFirst, cachedSecond);
        }

        private bool Available(out string? error)
        {
            error = null;
            if (SpektrafilmNative.IsAvailable) return true;
            error = "spektrafilm_ffi is unavailable (" +
                    (SpektrafilmNative.LoadError ?? "no load path") + ").";
            return false;
        }

        private void AssertDomain(float[] rgb, string which)
        {
            float min = float.MaxValue, max = float.MinValue;
            for (int i = 0; i < rgb.Length; i++)
            {
                float value = rgb[i];
                Assert.True(float.IsFinite(value), $"{which} LUT has a non-finite value at {i}");
                Assert.InRange(value, 0f, 1f);
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
            _output.WriteLine($"{which} display LUT: range [{min:F4}, {max:F4}]");
        }

        private static void Node(float[] rgb, int r, int g, int b, out float red, out float green, out float blue)
        {
            int at = ((b * 65 + g) * 65 + r) * 3;
            red = rgb[at];
            green = rgb[at + 1];
            blue = rgb[at + 2];
        }

        private static string Hash(float[] values) =>
            Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(values.AsSpan()))).ToLowerInvariant();
    }
}
