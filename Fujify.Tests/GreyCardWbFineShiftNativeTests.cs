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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S48 Stage 0 Part B: with the as-shot white balance known the
    /// Fujifilm R/B fine shift reaches the GreyCard mapper and moves the
    /// render warmer (R) or cooler (B); at zero it must equal the pre-change
    /// master bytes, and without an as-shot white balance it must be
    /// skipped with the notice. Skips without the native library or RAW.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class GreyCardWbFineShiftNativeTests : IClassFixture<GcAfterClassFixture>
    {
        private const string ZeroShiftMasterHash =
            "ecb0c92efa425ac79c3e85800490c8ca1987bdeb84eb104914eb6f846301c1d7";

        private readonly ITestOutputHelper _output;

        public GreyCardWbFineShiftNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task ZeroFineShiftEqualsThePreMoveMasterHash()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = RawPath("Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 320));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot
            };

            byte[] bytes = await Render(engine, image, edit, lift, 5500f, 0f);
            string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            _output.WriteLine("zero-shift hash " + hash);
            Assert.Equal(ZeroShiftMasterHash, hash);
        }

        [Fact]
        public async Task RedShiftWarmsAndBlueShiftCools()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = RawPath("Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 320));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var neutral = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot
            };
            var red = neutral.Clone();
            red.WbShiftRed = 9;
            var blue = neutral.Clone();
            blue.WbShiftBlue = 9;

            byte[] neutralBytes = await Render(engine, image, neutral, lift, 5500f, 0f);
            byte[] redBytes = await Render(engine, image, red, lift, 5500f, 0f);
            byte[] blueBytes = await Render(engine, image, blue, lift, 5500f, 0f);

            double neutralRatio = RedToBlue(neutralBytes);
            double redRatio = RedToBlue(redBytes);
            double blueRatio = RedToBlue(blueBytes);
            _output.WriteLine(
                $"R/B neutral {neutralRatio:F6} red+9 {redRatio:F6} blue+9 {blueRatio:F6}");
            Assert.True(redRatio > neutralRatio,
                $"the red shift must warm: red R/B {redRatio} vs neutral {neutralRatio}");
            Assert.True(blueRatio < neutralRatio,
                $"the blue shift must cool: blue R/B {blueRatio} vs neutral {neutralRatio}");
        }

        [Fact]
        public async Task UnknownAsShotSkipsTheShiftAndNotifies()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = RawPath("Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            string? notice = null;
            engine.Notice += message => notice = message;
            using IOpenImage image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 320));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var shifted = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot
            };
            shifted.WbShiftRed = 9;
            var plain = shifted.Clone();
            plain.WbShiftRed = 0;
            plain.WbShiftBlue = 0;

            byte[] shiftedBytes = await Render(engine, image, shifted, lift, 0f, 0f);
            byte[] plainBytes = await Render(engine, image, plain, lift, 0f, 0f);

            Assert.Equal(plainBytes, shiftedBytes);
            Assert.Contains("not applied", notice ?? string.Empty, StringComparison.Ordinal);
        }

        private static async Task<byte[]> Render(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift,
            float asShotKelvin,
            float asShotTint)
        {
            var request = new RenderPreviewRequest(
                TargetWidth: image.Width,
                TargetHeight: image.Height);
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift, asShotKelvin, asShotTint, request);
            return frame.BgraBytes;
        }

        private static double RedToBlue(byte[] bgra)
        {
            double red = 0.0;
            double blue = 0.0;
            for (int i = 0; i < bgra.Length; i += 4)
            {
                blue += bgra[i];
                red += bgra[i + 2];
            }
            return blue > 0.0 ? red / blue : 0.0;
        }

        private static string? RawPath(string name)
        {
            string? root = FindRepoRoot();
            if (root == null) return null;
            string path = Path.Combine(root, "test_files", name);
            return File.Exists(path) ? path : null;
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "test_files")) &&
                    File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }
    }
}
