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
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S41: the GreyCard optical finish. The four optical fields must leave
    /// the default render untouched at zero, each must change the picture
    /// at full strength, a 100 % ROI tile must equal the crop of the full
    /// render, and the neutral compare must ignore them. Skips without the
    /// native library or a test RAW.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class GreyCardOpticalNativeTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardOpticalNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task ZeroOpticsEqualsTheDefaultRender()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var zero = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                BleachBypass = 0f,
                Fade = 0f,
                HighlightDiffusion = 0f,
                Halation = 0f
            };
            var defaults = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot
            };

            byte[] withZero;
            byte[] withDefaults;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                withZero = await RenderAsync(engine, image, zero, lift);
            }
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                withDefaults = await RenderAsync(engine, image, defaults, lift);
            }
            Assert.Equal(withDefaults, withZero);
        }

        [Theory]
        [InlineData("bleach")]
        [InlineData("fade")]
        [InlineData("diffusion")]
        [InlineData("halation")]
        public async Task EachEffectAt100ChangesTheRender(string effect)
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var zero = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot
            };
            var changed = zero.Clone();
            switch (effect)
            {
                case "bleach":
                    changed.BleachBypass = 100f;
                    break;
                case "fade":
                    changed.Fade = 100f;
                    break;
                case "diffusion":
                    changed.HighlightDiffusion = 100f;
                    break;
                case "halation":
                    changed.Halation = 100f;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(effect), effect, "Unknown optical effect.");
            }

            byte[] neutral;
            byte[] rendered;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutral = await RenderAsync(engine, image, zero, lift);
                rendered = await RenderAsync(engine, image, changed, lift);
            }
            Assert.NotEqual(neutral, rendered);
        }

        [Fact]
        public async Task RoiEqualsCropOfFull()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                Halation = 100f,
                BleachBypass = 100f
            };

            byte[] expected;
            byte[] tile;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                byte[] full = await RenderAsync(engine, image, edit, lift);
                int roiX = image.Width / 4;
                int roiY = image.Height / 4;
                int roiW = Math.Max(2, image.Width / 2);
                int roiH = Math.Max(2, image.Height / 2);
                expected = Crop(full, image.Width, roiX, roiY, roiW, roiH);
                tile = await RenderAsync(
                    engine, image, edit, lift,
                    new RenderPreviewRequest(
                        TargetWidth: roiW,
                        TargetHeight: roiH,
                        RoiX: roiX,
                        RoiY: roiY,
                        RoiW: roiW,
                        RoiH: roiH));
            }
            Assert.Equal(expected, tile);
        }

        [Fact]
        public async Task CompareIsUnaffected()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var zero = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot
            };
            var optics = zero.Clone();
            optics.BleachBypass = 100f;
            optics.Fade = 100f;
            optics.HighlightDiffusion = 100f;
            optics.Halation = 100f;

            byte[] neutralZero;
            byte[] neutralOptics;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                var compare = new RenderPreviewRequest(
                    TargetWidth: image.Width,
                    TargetHeight: image.Height,
                    ForceNeutralCompare: true);
                neutralZero = await RenderAsync(engine, image, zero, lift, compare);
                neutralOptics = await RenderAsync(engine, image, optics, lift, compare);
            }
            Assert.Equal(neutralZero, neutralOptics);
        }

        private static async Task<byte[]> RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift)
        {
            return await RenderAsync(
                engine, image, edit, lift,
                new RenderPreviewRequest(
                    TargetWidth: image.Width,
                    TargetHeight: image.Height));
        }

        private static async Task<byte[]> RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift,
            RenderPreviewRequest request)
        {
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f, request);
            return frame.BgraBytes;
        }

        private static byte[] Crop(byte[] bgra, int width, int x, int y, int w, int h)
        {
            var output = new byte[w * h * 4];
            for (int row = 0; row < h; row++)
            {
                Buffer.BlockCopy(bgra, ((y + row) * width + x) * 4, output, row * w * 4, w * 4);
            }
            return output;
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
