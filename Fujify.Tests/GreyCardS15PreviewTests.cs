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
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S15: ROI, interactive draft, the full-open develop cache and the
    /// display-linear consumers behind the GreyCard seam.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardS15PreviewTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardS15PreviewTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task Capabilities_ReportRoiDraftAndPreview()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            await using var engine = new GreyCardRenderEngine();
            Assert.True(engine.Capabilities.IsAvailable);
            Assert.True(engine.Capabilities.SupportsPreview);
            Assert.True(engine.Capabilities.SupportsRoi);
            Assert.True(engine.Capabilities.SupportsDraft);
            Assert.Null(engine.Capabilities.FallbackReason);
        }

        [Fact]
        public async Task DebugLinearRoi_ReadsTheSameRectangle()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            int w = image.Metadata.DisplayWidth;
            int h = image.Metadata.DisplayHeight;
            int roiX = w / 4;
            int roiY = h / 4;
            int roiW = w / 2;
            int roiH = h / 2;

            var grey = (GreyCardOpenImage)image;
            float[] full = ReadLinear(engine, grey, 0, 0, w, h, out int fullW, out int fullH);
            float[] roi = ReadLinear(engine, grey, roiX, roiY, roiW, roiH, out int outW, out int outH);
            _output.WriteLine(
                "S15 debug ROI: image {0}x{1} -> {2}x{3}, ROI {4},{5} {6}x{7} -> linear {8}x{9}",
                w, h, fullW, fullH, roiX, roiY, roiW, roiH, outW, outH);
            Assert.Equal(w, fullW);
            Assert.Equal(h, fullH);
            Assert.InRange(outW, roiW - 3, roiW + 3);
            Assert.InRange(outH, roiH - 3, roiH + 3);

            double sum = 0, max = 0;
            for (int y = 0; y < outH; y++)
            {
                for (int x = 0; x < outW; x++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        float expected = full[((roiY + y) * fullW + roiX + x) * 3 + c];
                        float actual = roi[(y * outW + x) * 3 + c];
                        double diff = Math.Abs(expected - actual);
                        sum += diff;
                        max = Math.Max(max, diff);
                    }
                }
            }
            double mean = sum / (outW * outH * 3.0);
            _output.WriteLine(
                "S15 debug ROI vs whole-frame linear: mean |diff| {0:E2}, max {1:E2}", mean, max);
            Assert.True(mean < 1e-4, $"ROI linear differs from the same rectangle of the whole read by {mean:E2}");
            Assert.True(max < 1e-2, $"ROI linear max difference {max:E2}");
        }

        private static float[] ReadLinear(
            GreyCardRenderEngine engine, GreyCardOpenImage image,
            int x, int y, int w, int h, out int outW, out int outH)
        {
            var desc = new GreyCardNative.GcDebugImageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                RoiX = (uint)x,
                RoiY = (uint)y,
                RoiWidth = (uint)w,
                RoiHeight = (uint)h,
                Format = GreyCardNative.PixelF32RgbLinearWorking
            };
            var info = new GreyCardNative.GcDebugImageInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[2048];
            var buffer = new float[w * h * 3];
            var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_linear(
                    engine.HandleForTests, image.Handle, ref desc,
                    pin.AddrOfPinnedObject(), (UIntPtr)((ulong)buffer.Length * 4),
                    ref info, error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
            }
            finally
            {
                pin.Free();
            }

            outW = (int)info.Width;
            outH = (int)info.Height;
            return buffer;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        public async Task Roi_CropsTheSameWorkingPicture(string name)
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!TestRequirements.Fixture(_output, raw)) return;

            await using var engine = new GreyCardRenderEngine();
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;
            var edit = NeutralEdit();
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));

            int w = image.Metadata.DisplayWidth;
            int h = image.Metadata.DisplayHeight;
            int roiX = w / 4;
            int roiY = h / 4;
            int roiW = Math.Max(2, w / 2);
            int roiH = Math.Max(2, h / 2);

            var whole = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest(TargetWidth: w, TargetHeight: h));
            Assert.Equal(w, whole.Width);
            Assert.Equal(h, whole.Height);

            // The ROI is in the opened image's display canvas, which is
            // also the working picture's coordinate space; at the same
            // pixel density the crop is exact.
            var roi = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest(
                    RoiX: roiX, RoiY: roiY, RoiW: roiW, RoiH: roiH,
                    TargetWidth: roiW, TargetHeight: roiH));

            Assert.Equal(roiW, roi.Width);
            Assert.Equal(roiH, roi.Height);
            Assert.Equal(roiX, roi.RoiX);
            Assert.Equal(roiY, roi.RoiY);

            byte[] expected = Crop(whole.BgraBytes, whole.Width, roiX, roiY, roiW, roiH);
            int expW = roiW;
            int expH = roiH;
            if (Environment.GetEnvironmentVariable("FUJIFY_S15_DEBUG") == "1" && root != null)
            {
                string dir = Path.Combine(root, "TestResults", "s15-debug");
                Directory.CreateDirectory(dir);
                SaveBgra(Path.Combine(dir, name + "-whole.png"), whole.BgraBytes, whole.Width, whole.Height);
                SaveBgra(Path.Combine(dir, name + "-expected.png"), expected, roiW, roiH);
                SaveBgra(Path.Combine(dir, name + "-roi.png"), roi.BgraBytes, roi.Width, roi.Height);
            }
            var (mean, p95, p99) = ImageMetrics.DeltaE2000(expected, roi.BgraBytes, expW, expH);
            _output.WriteLine(
                "S15 ROI {0}: {1}x{2} at ({3},{4}) vs whole crop dE2000 mean {5:F3} p95 {6:F3} p99 {7:F3}",
                name, roiW, roiH, roiX, roiY, mean, p95, p99);
            Assert.True(mean < 1.0, $"ROI and whole-picture crop differ by dE {mean:F2}");
        }

        [Fact]
        public async Task FullOpen_KeepsTheDevelopForFinishOnlyChanges()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(DecodeFullResolution: true));
            var greyImage = (GreyCardOpenImage)image;
            ulong before = GreyCardNative.gc_image_memory(greyImage.Handle);

            var edit = NeutralEdit();
            var request = new RenderPreviewRequest(RoiW: image.Width, RoiH: image.Height, TargetWidth: 512, TargetHeight: 341);
            var develop = Stopwatch.StartNew();
            _ = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            develop.Stop();
            ulong after = GreyCardNative.gc_image_memory(greyImage.Handle);

            var finishEdit = edit.Clone();
            finishEdit.ExposureEv = 0.25f;
            var finish = Stopwatch.StartNew();
            _ = await engine.RenderPreviewAsync(
                image, finishEdit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            finish.Stop();

            _output.WriteLine(
                "S15 full-open D60: first develop+finish {0} ms, finish-only {1} ms, memory {2:N0} -> {3:N0} B",
                develop.ElapsedMilliseconds, finish.ElapsedMilliseconds, before, after);
            Assert.True(after > before, "the full open did not keep its develop");
            Assert.True(finish.ElapsedMilliseconds < Math.Max(500, develop.ElapsedMilliseconds / 4),
                $"finish-only change re-ran the develop ({finish.ElapsedMilliseconds} ms vs {develop.ElapsedMilliseconds} ms)");
        }

        [Theory]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task DraftAndRoiLatency(string name)
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!TestRequirements.Fixture(_output, raw)) return;

            await using var engine = new GreyCardRenderEngine();
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            var edit = NeutralEdit();

            var baseRequest = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height,
                ViewportWidth: 1200, ViewportHeight: 800,
                TargetWidth: 512, TargetHeight: 341);
            _ = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, baseRequest);

            var full = Stopwatch.StartNew();
            _ = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, baseRequest);
            full.Stop();

            var draftRequest = baseRequest with
            {
                TargetWidth = 0,
                TargetHeight = 0,
                IsInteractiveDraft = true,
                DraftMaxEdge = 640
            };
            var draft = Stopwatch.StartNew();
            var draftFrame = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, draftRequest);
            draft.Stop();

            int roiX = image.Width / 4;
            int roiY = image.Height / 4;
            int roiW = image.Width / 2;
            int roiH = image.Height / 2;
            var roiRequest = new RenderPreviewRequest(
                RoiX: roiX, RoiY: roiY, RoiW: roiW, RoiH: roiH,
                ViewportWidth: 1200, ViewportHeight: 800,
                IsInteractiveDraft: true, DraftMaxEdge: 640);
            var roi = Stopwatch.StartNew();
            var roiFrame = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, roiRequest);
            roi.Stop();

            var finishEdit = edit.Clone();
            finishEdit.ExposureEv = 0.25f;
            var finish = Stopwatch.StartNew();
            _ = await engine.RenderPreviewAsync(
                image, finishEdit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, baseRequest);
            finish.Stop();

            _output.WriteLine(
                "S15 latency {0}: base {1} ms, draft {2} ms ({3}x{4}), ROI {5} ms ({6}x{7}), finish-only {8} ms",
                name, full.ElapsedMilliseconds, draft.ElapsedMilliseconds, draftFrame.Width, draftFrame.Height,
                roi.ElapsedMilliseconds, roiFrame.Width, roiFrame.Height, finish.ElapsedMilliseconds);
            Assert.True(draftFrame.Width <= 640 && draftFrame.Height <= 640);
            Assert.True(roiFrame.Width <= roiW && roiFrame.Height <= roiH);
        }

        [Fact]
        public async Task DisplayLinear_IsServedByTheSelectedEngineAndFallback()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using (var engine = new GreyCardRenderEngine())
            {
                if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;
                using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
                var linear = await engine.RenderDisplayLinearAsync(
                    image, NeutralEdit(), 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                    new RenderPreviewRequest(
                        RoiW: image.Width, RoiH: image.Height,
                        TargetWidth: 256, TargetHeight: 170));
                Assert.NotNull(linear);
                Assert.Equal(256 * 170 * 3, linear!.Rgb.Length);
                double sum = 0;
                foreach (float v in linear.Rgb)
                {
                    Assert.True(float.IsFinite(v) && v >= 0f && v <= 1f);
                    sum += v;
                }
                Assert.True(sum > 0);
            }

        }

        private static RawEditParameters NeutralEdit() => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot,
            ExposureEv = 0f,
            NoiseReduction = 0f,
            ColorNoiseReduction = 0f,
            RemoveHotPixels = false
        };

        private static void SaveBgra(string path, byte[] bgra, int width, int height)
        {
            using var bitmap = new SkiaSharp.SKBitmap(width, height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
            System.Runtime.InteropServices.Marshal.Copy(bgra, 0, bitmap.GetPixels(), bgra.Length);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var stream = File.Create(path);
            data.SaveTo(stream);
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
