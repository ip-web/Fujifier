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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardRetouchParityTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardRetouchParityTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public async Task HealAndCloneRetouchFitAndRoiMatchTheFullDevelop()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            RawEditParameters edit = CreateRetouchEdit();

            // (a) the full-resolution develop: the reference the export uses.
            byte[] full;
            int fullW, fullH;
            using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(DecodeFullResolution: true));
                fullW = image.Width;
                fullH = image.Height;
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                full = await RenderBytesAsync(engine, image, edit, lift,
                    new RenderPreviewRequest(TargetWidth: fullW, TargetHeight: fullH));
            }

            // (b) the fit preview at the app's preview size. A retouch
            // makes the app ask for the full-resolution develop.
            byte[] fit;
            int fitW, fitH;
            using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(DecodeFullResolution: true));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                PreviewFrame frame = await RenderFrameAsync(engine, image, edit, lift,
                    new RenderPreviewRequest());
                fitW = frame.Width;
                fitH = frame.Height;
                fit = frame.BgraBytes;
            }

            // The reference downscale: full develop, resized to the fit size.
            byte[] down;
            using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(DecodeFullResolution: true));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                down = await RenderBytesAsync(engine, image, edit, lift,
                    new RenderPreviewRequest(TargetWidth: fitW, TargetHeight: fitH));
            }

            string scratch = Path.Combine(root, "Fujify.Tests", "TestResults", "retouch-parity");
            Directory.CreateDirectory(scratch);

            Diff fitDiff = Compare(fit, fitW, fitH, down, fitW, fitH);
            WriteDiff(Path.Combine(scratch, "fit-vs-downscale.ppm"),
                fit, fitW, fitH, down, fitW, fitH);

            _output.WriteLine(
                "fit: max {0:F4} mean {1:F4} over {2}x{3}",
                fitDiff.Max, fitDiff.Mean, fitW, fitH);

            // (c) the zoomed ROI at 2x, 4x and 8x, centered on the clone.
            const int vpWidth = 1600;
            const int vpHeight = 1000;
            int cx = (int)Math.Round(fullW * 0.6);
            int cy = (int)Math.Round(fullH * 0.6);

            float worstRoi = 0f;
            foreach (int zoom in new[] { 2, 4, 8 })
            {
                int roiW = Math.Max(1, (int)Math.Round((double)vpWidth / zoom));
                int roiH = Math.Max(1, (int)Math.Round((double)vpHeight / zoom));
                int x0 = Math.Clamp(cx - roiW / 2, 0, fullW - roiW);
                int y0 = Math.Clamp(cy - roiH / 2, 0, fullH - roiH);

                byte[] roi;
                using (var engine = new GreyCardRenderEngine())
                {
                    using IOpenImage image = await engine.OpenAsync(
                        raw, new RenderOpenOptions(DecodeFullResolution: true));
                    float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                    roi = await RenderBytesAsync(engine, image, edit, lift,
                        new RenderPreviewRequest(
                            RoiX: x0, RoiY: y0, RoiW: roiW, RoiH: roiH,
                            ViewportWidth: vpWidth, ViewportHeight: vpHeight));
                }

                byte[] crop = Crop(full, fullW, fullH, x0, y0, roiW, roiH);
                Diff roiDiff = Compare(crop, roiW, roiH, roi, roiW, roiH);
                WriteDiff(Path.Combine(scratch, $"roi-{zoom}x-vs-crop.ppm"),
                    crop, roiW, roiH, roi, roiW, roiH);

                _output.WriteLine(
                    "roi {0}x: max {1:F4} mean {2:F4} over {3}x{4} at {5},{6}",
                    zoom, roiDiff.Max, roiDiff.Mean, roiW, roiH, x0, y0);
                worstRoi = Math.Max(worstRoi, roiDiff.Max);
            }

            _output.WriteLine("diff images written under {0}", scratch);

            Assert.True(fitDiff.Max <= 2.0f,
                $"fit preview differs from the full develop: max {fitDiff.Max:F4}");
            Assert.True(worstRoi <= 2.0f,
                $"ROI differs from the matching crop: max {worstRoi:F4}");
        }

        [Fact]
        public async Task NoPatchesKeepsTheReducedPreviewPath()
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
                LensCorrectionMode = LensCorrectionMode.Off
            };

            byte[] fit;
            int fitW, fitH;
            using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 1920));
                fitW = image.Width;
                fitH = image.Height;
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                fit = await RenderBytesAsync(engine, image, edit, lift,
                    new RenderPreviewRequest());
            }

            byte[] down;
            using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(DecodeFullResolution: true));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                down = await RenderBytesAsync(engine, image, edit, lift,
                    new RenderPreviewRequest(TargetWidth: fitW, TargetHeight: fitH));
            }

            Diff diff = Compare(fit, fitW, fitH, down, fitW, fitH);
            _output.WriteLine(
                "zero-patch fit: max {0:F4} mean {1:F4} over {2}x{3}",
                diff.Max, diff.Mean, fitW, fitH);
            // Zero patches deliberately keep the reduced/binned preview path: commit
            // c253a81 and docs/engine-swap/S40_RETOUCH.md ("Parity rule and tolerance")
            // record that its gap to the full downscale is the inherent binned-decode
            // difference (max ~145, mean ~5.25), not a retouch regression.
            Assert.True(diff.Max > 2.0f,
                $"the zero-patch reduced preview no longer shows the documented binned-decode gap: max {diff.Max:F4}");
            Assert.InRange(diff.Mean, 4.0f, 6.5f);
        }

        private static RawEditParameters CreateRetouchEdit()
        {
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off
            };
            edit.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = 0.05f,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(0.4f, 0.4f)]
            });
            edit.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Clone,
                Size = 0.05f,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(0.6f, 0.6f)],
                SourceOffsetX = 0.09f,
                SourceOffsetY = 0.07f
            });
            return edit;
        }

        private static async Task<PreviewFrame> RenderFrameAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift,
            RenderPreviewRequest request)
        {
            return await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f, request, CancellationToken.None);
        }

        private static async Task<byte[]> RenderBytesAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift,
            RenderPreviewRequest request)
        {
            PreviewFrame frame = await RenderFrameAsync(engine, image, edit, lift, request);
            return frame.BgraBytes;
        }

        private static Diff Compare(
            byte[] a, int aW, int aH,
            byte[] b, int bW, int bH)
        {
            if (aW != bW || aH != bH)
            {
                throw new InvalidOperationException($"size mismatch {aW}x{aH} vs {bW}x{bH}");
            }
            float worst = 0f;
            float sum = 0f;
            long count = 0;
            for (int i = 0; i < aW * aH * 4; i += 4)
            {
                for (int c = 0; c < 3; c++)
                {
                    float d = Math.Abs(a[i + c] - b[i + c]);
                    worst = Math.Max(worst, d);
                    sum += d;
                    count++;
                }
            }
            return new Diff(worst, sum / count);
        }

        private static byte[] Crop(
            byte[] source, int width, int height, int x0, int y0, int w, int h)
        {
            var data = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                int src = ((y0 + y) * width + x0) * 4;
                int dst = y * w * 4;
                Array.Copy(source, src, data, dst, w * 4);
            }
            return data;
        }

        private static void WriteDiff(
            string path, byte[] a, int aW, int aH, byte[] b, int bW, int bH)
        {
            byte[] header = Encoding.ASCII.GetBytes($"P6\n{aW} {aH}\n255\n");
            var rgb = new byte[aW * aH * 3];
            for (int y = 0; y < aH; y++)
            {
                for (int x = 0; x < aW; x++)
                {
                    int i = (y * aW + x) * 4;
                    int o = (y * aW + x) * 3;
                    for (int c = 0; c < 3; c++)
                    {
                        int d = Math.Abs(a[i + c] - b[i + c]);
                        rgb[o + c] = (byte)Math.Min(255, d * 4);
                    }
                }
            }
            using FileStream stream = File.Create(path);
            stream.Write(header);
            stream.Write(rgb);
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

        private readonly record struct Diff(float Max, float Mean);
    }
}
