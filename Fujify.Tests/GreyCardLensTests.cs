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
using System.IO;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S-L4: GreyCard's lens rail from a real file — the exact match,
    /// the approximate match that is offered but not applied, a manual
    /// override, correction off, a file the snapshot lacks, the
    /// D60/60D collision, and the lens over crop, rotation, straighten
    /// and keystone.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardLensTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardLensTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task ExactLensIsMatchedAndApplied()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = Raw("Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw);
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            GreyCardLensReport report = engine.ResolveLens(image)!;
            Assert.Equal("exact", report.Quality);
            Assert.Contains("XF16-55mmF2.8", report.Lens);
            Assert.NotNull(report.Scale);

            byte[] auto = await Render(engine, image, LensEdit(LensCorrectionMode.Auto));
            byte[] off = await Render(engine, image, LensEdit(LensCorrectionMode.Off));
            Assert.True(Difference(auto, off) > 0.2,
                $"an exact profile should move the picture: {Difference(auto, off):F4}");
        }

        [Fact]
        public async Task ApproximateNameIsShownButNotAppliedUntilPicked()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = Raw("Panasonic-G9.RW2");
            if (!TestRequirements.Fixture(_output, raw, "Panasonic-G9.RW2")) return;
            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw);
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            GreyCardLensReport report = engine.ResolveLens(image)!;
            Assert.Equal("approximate", report.Quality);
            Assert.False(string.IsNullOrWhiteSpace(report.Lens));

            byte[] auto = await Render(engine, image, LensEdit(LensCorrectionMode.Auto));
            byte[] off = await Render(engine, image, LensEdit(LensCorrectionMode.Off));
            Assert.Equal(off, auto);

            var picked = LensEdit(LensCorrectionMode.Manual);
            picked.LensProfileModel = report.Lens;
            byte[] manual = await Render(engine, image, picked);
            Assert.True(Difference(manual, off) > 0.05,
                "accepting the approximate lens should apply its profile");
        }

        [Fact]
        public async Task ManualOverrideUsesThePickedLens()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = Raw("Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw);
            var image = Assert.IsType<GreyCardOpenImage>(opened);

            byte[] auto = await Render(engine, image, LensEdit(LensCorrectionMode.Auto));
            var manual = LensEdit(LensCorrectionMode.Manual);
            manual.LensProfileModel = "XF23mmF2 R WR";
            byte[] picked = await Render(engine, image, manual);
            Assert.True(Difference(picked, auto) > 0.05,
                "a different lens must correct differently");
        }

        [Fact]
        public async Task CorrectionOffLeavesThePictureUncorrected()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = Raw("Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw);
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            byte[] off = await Render(engine, image, LensEdit(LensCorrectionMode.Off));
            byte[] auto = await Render(engine, image, LensEdit(LensCorrectionMode.Auto));
            Assert.NotEqual(off, auto);
            byte[] offAgain = await Render(engine, image, LensEdit(LensCorrectionMode.Off));
            Assert.Equal(off, offAgain);
        }

        [Fact]
        public async Task AFileTheSnapshotLacksCorrectsNothing()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = Raw("DJI-Mavic-3-Pro.DNG");
            if (!TestRequirements.Fixture(_output, raw, "DJI-Mavic-3-Pro.DNG")) return;
            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw);
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            GreyCardLensReport report = engine.ResolveLens(image)!;
            Assert.True(report.Status is "no_lens_name" or "not_matched");
            byte[] auto = await Render(engine, image, LensEdit(LensCorrectionMode.Auto));
            byte[] off = await Render(engine, image, LensEdit(LensCorrectionMode.Off));
            Assert.Equal(off, auto);
        }

        [Fact]
        public async Task D60And60DAreDifferentBodies()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = Raw("Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;
            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw);
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            GreyCardLensReport report = engine.ResolveLens(image)!;
            Assert.Equal("Canon EOS D60", report.Camera);
        }

        [Fact]
        public async Task LensAppliesOverCropRotationStraightenAndKeystone()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? raw = Raw("Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw);
            var image = Assert.IsType<GreyCardOpenImage>(opened);

            var auto = LensEdit(LensCorrectionMode.Auto);
            auto.Rotation90Steps = 1;
            auto.CropLeft = 0.1f;
            auto.CropTop = 0.1f;
            auto.CropWidth = 0.8f;
            auto.CropHeight = 0.8f;
            auto.StraightenAngleDeg = 3f;
            auto.PerspectiveVertical = 20f;
            auto.PerspectiveHorizontal = -15f;
            var off = auto.Clone();
            off.LensCorrectionMode = LensCorrectionMode.Off;

            byte[] withLens = await Render(engine, image, auto);
            byte[] without = await Render(engine, image, off);
            Assert.NotEmpty(withLens);
            Assert.Equal(without.Length, withLens.Length);
            Assert.True(Difference(withLens, without) > 0.05,
                "the lens stage must run before/with the geometry combination");
        }

        private static RawEditParameters LensEdit(LensCorrectionMode mode) => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot,
            LensCorrectionMode = mode,
            LensFixDistortion = true,
            LensFixChromaticAberration = true,
            LensFixVignetting = true
        };

        private static async Task<byte[]> Render(
            GreyCardRenderEngine engine, GreyCardOpenImage image, RawEditParameters edit)
        {
            int width = image.Metadata.DisplayWidth;
            int height = image.Metadata.DisplayHeight;
            double scale = 256.0 / Math.Max(width, height);
            int targetWidth = Math.Max(1, (int)Math.Round(width * scale));
            int targetHeight = Math.Max(1, (int)Math.Round(height * scale));
            PreviewFrame frame = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest(width, height, targetWidth, targetHeight));
            return frame.BgraBytes;
        }

        private static double Difference(byte[] a, byte[] b)
        {
            int length = Math.Min(a.Length, b.Length);
            long different = 0;
            for (int i = 0; i < length; i++)
            {
                if (a[i] != b[i]) different++;
            }
            return length == 0 ? 0 : different / (double)length;
        }

        private static string? Raw(string name)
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
