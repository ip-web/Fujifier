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
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardParityTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardParityTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task NeutralPreviewParity(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var fuji = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            using var fujiImage = await fuji.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            float lift = await fuji.ComputeBaseLiftAsync(raw, fujiImage, 100);

            await using var grey = new GreyCardRenderEngine();
            if (!grey.Capabilities.IsAvailable || !grey.Capabilities.SupportsPreview) return;
            var openWatch = Stopwatch.StartNew();
            using var greyImage = await grey.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            openWatch.Stop();

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f
            };
            var (tw, th) = TargetOf(fujiImage.Width, fujiImage.Height, 512);
            var fujiRequest = new RenderPreviewRequest(
                RoiW: fujiImage.Width, RoiH: fujiImage.Height,
                TargetWidth: tw, TargetHeight: th);
            var greyRequest = new RenderPreviewRequest(
                RoiW: greyImage.Width, RoiH: greyImage.Height,
                TargetWidth: tw, TargetHeight: th);

            var fujiWatch = Stopwatch.StartNew();
            var a = await fuji.RenderPreviewAsync(
                fujiImage, edit, lift, fujiImage.Metadata.AsShotKelvin, fujiImage.Metadata.AsShotTint, fujiRequest);
            fujiWatch.Stop();
            var greyWatch = Stopwatch.StartNew();
            var b = await grey.RenderPreviewAsync(
                greyImage, edit, lift, greyImage.Metadata.AsShotKelvin, greyImage.Metadata.AsShotTint, greyRequest);
            greyWatch.Stop();

            Report(name, "neutral", a, b);
            _output.WriteLine(
                "  open {0} ms, Fujify preview {1} ms, GreyCard preview {2} ms (reduced open {3}x{4} -> {5}x{6})",
                openWatch.ElapsedMilliseconds, fujiWatch.ElapsedMilliseconds, greyWatch.ElapsedMilliseconds,
                greyImage.Metadata.DisplayWidth, greyImage.Metadata.DisplayHeight, b.Width, b.Height);
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        public async Task Flog2PreviewParity(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            var service = new OfficialLutService();
            if (service.ResolveLutFilePath(FilmProfileId.Provia) == null) return; // local-only

            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var fuji = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            using var fujiImage = await fuji.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            float lift = await fuji.ComputeBaseLiftAsync(raw, fujiImage, 100);

            await using var grey = new GreyCardRenderEngine();
            if (!grey.Capabilities.IsAvailable || !grey.Capabilities.SupportsPreview) return;
            using var greyImage = await grey.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f,
                Highlights = 10f,
                LutStrength = 100f
            };
            var (tw, th) = TargetOf(fujiImage.Width, fujiImage.Height, 512);
            var fujiRequest = new RenderPreviewRequest(
                RoiW: fujiImage.Width, RoiH: fujiImage.Height,
                TargetWidth: tw, TargetHeight: th);
            var greyRequest = new RenderPreviewRequest(
                RoiW: greyImage.Width, RoiH: greyImage.Height,
                TargetWidth: tw, TargetHeight: th);

            var a = await fuji.RenderPreviewAsync(
                fujiImage, edit, lift, fujiImage.Metadata.AsShotKelvin, fujiImage.Metadata.AsShotTint, fujiRequest);
            var b = await grey.RenderPreviewAsync(
                greyImage, edit, lift, greyImage.Metadata.AsShotKelvin, greyImage.Metadata.AsShotTint, greyRequest);
            Report(name, "PROVIA LUT", a, b);
        }

        private void Report(string name, string mode, PreviewFrame a, PreviewFrame b)
        {
            if (a.Width != b.Width || a.Height != b.Height)
            {
                _output.WriteLine("{0} {1}: size mismatch {2}x{3} vs {4}x{5}", name, mode, a.Width, a.Height, b.Width, b.Height);
                return;
            }
            int w = a.Width, h = a.Height;
            var de = ImageMetrics.DeltaE2000(a.BgraBytes, b.BgraBytes, w, h);
            double ssim = ImageMetrics.Ssim(a.BgraBytes, b.BgraBytes, w, h);
            var hist = ImageMetrics.HistogramShift(a.BgraBytes, b.BgraBytes, w, h);
            var hue = ImageMetrics.HueRotation(a.BgraBytes, b.BgraBytes, w, h);
            var ta = ImageMetrics.Tails(a.BgraBytes, w, h);
            var tb = ImageMetrics.Tails(b.BgraBytes, w, h);
            _output.WriteLine(
                "{0} {1} ({2}x{3}): dE2000 mean {4:F2} p95 {5:F2} p99 {6:F2}; SSIM {7:F4}; " +
                "hist shift R/G/B {8:F3}/{9:F3}/{10:F3}; hue mean {11:F1} deg, >15 deg {12:P1}; " +
                "crushed {13:P2} vs {14:P2}; clipped {15:P2} vs {16:P2}",
                name, mode, w, h, de.Mean, de.P95, de.P99, ssim,
                hist.R, hist.G, hist.B, hue.MeanDegrees, hue.ShareOver15,
                ta.CrushedBlacks, tb.CrushedBlacks, ta.ClippedHighlights, tb.ClippedHighlights);
        }

        private static (int Width, int Height) TargetOf(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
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