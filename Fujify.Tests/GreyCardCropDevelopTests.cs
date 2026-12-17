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
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S27: the mosaic-crop develop's region must equal the same region
    /// of a full-frame develop. Both sides are the linear working
    /// picture (linear Rec.2020 D65) taken to sRGB and to CIEDE2000;
    /// the seam target is a mean below 0.5.
    /// </summary>
    [Trait("Category", "Slow")]
    public class GreyCardCropDevelopTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardCropDevelopTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW", false)]
        [InlineData("Fujifilm-X-T4.RAF", false)]
        [InlineData("Canon-EOS-D60.CRW", true)]
        public async Task CropRegionMatchesTheFullDevelop(string name, bool detailEdit)
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!TestRequirements.Fixture(_output, raw)) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(DecodeFullResolution: true));
            var image = Assert.IsType<GreyCardOpenImage>(opened);

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                // This measures the mosaic-crop develop seam. A lens
                // profile resamples the whole frame, so the crop path is
                // deliberately not taken when one acts; turn it off here.
                LensCorrectionMode = LensCorrectionMode.Off
            };
            if (detailEdit)
            {
                edit.Texture = 60f;
                edit.Clarity = 40f;
                edit.Structure = 30f;
                edit.NoiseReduction = 50f;
                edit.Defringe = 40f;
            }
            // The capability sanitizer resets the unsupported lens group
            // to auto until L4 maps it; the native state is set directly
            // here so this diagnostic measures the crop seam.
            ApplyEditWithoutLens(engine, edit);

            int w = image.Metadata.DisplayWidth;
            int h = image.Metadata.DisplayHeight;
            int roiW = Math.Min(512, Math.Max(64, w / 3));
            int roiH = Math.Min(384, Math.Max(64, h / 3));
            int roiX = (w - roiW) / 2;
            int roiY = (h - roiH) / 2;

            float[] full = DebugLinear(engine, image, roiX, roiY, roiW, roiH, out int fw, out int fh);
            float[] crop = DebugCrop(engine, image, roiX, roiY, roiW, roiH, out int cw, out int ch);

            Assert.Equal(roiW, fw);
            Assert.Equal(roiH, fh);
            Assert.Equal(fw, cw);
            Assert.Equal(fh, ch);

            var metrics = Compare(full, crop, cw, ch);
            _output.WriteLine(
                "{0} {1}: dE00 mean {2:F4} p95 {3:F4} max {4:F3} over {5}x{6}",
                name, detailEdit ? "detail" : "neutral",
                metrics.Mean, metrics.P95, metrics.Max, cw, ch);
            Assert.True(metrics.Mean < 0.5,
                $"seam mean {metrics.Mean:F4} p95 {metrics.P95:F4} max {metrics.Max:F3}");
        }

        [Fact]
        public async Task CropPathIsChosenForAnUncachedRoi()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(DecodeFullResolution: true));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            engine.SetEdit(new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot
            });

            int w = image.Metadata.DisplayWidth;
            int h = image.Metadata.DisplayHeight;
            var request = new RenderPreviewRequest(
                RoiX: w / 3, RoiY: h / 3, RoiW: 512, RoiH: 384,
                TargetWidth: 512, TargetHeight: 384);
            var frame = await engine.RenderPreviewAsync(
                image, new RawEditParameters { FilmProfile = FilmProfileId.Neutral },
                0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            Assert.Equal(512, frame.Width);
            Assert.Equal(384, frame.Height);

            // The uncached ROI must not populate the full develop cache
            // the crop path bypasses.
            ulong memory = GreyCardNative.gc_image_memory(image.Handle);
            var cache = engine.GetDetailCacheInfo(image);
            _output.WriteLine("after crop ROI: image {0:N0} B, detail cache {1:N0} B, hits {2}, misses {3}",
                memory, cache.Bytes, cache.Hits, cache.Misses);
            Assert.Equal(1UL, cache.Misses);
            Assert.Equal(0UL, cache.Hits);

            var second = await engine.RenderPreviewAsync(
                image, new RawEditParameters { FilmProfile = FilmProfileId.Neutral },
                0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            Assert.Equal(512, second.Width);
            Assert.Equal(384, second.Height);
            var secondCache = engine.GetDetailCacheInfo(image);
            Assert.Equal(1UL, secondCache.Misses);
            Assert.Equal(1UL, secondCache.Hits);
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        public async Task Seam_WithoutGlobalStages(string name)
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!TestRequirements.Fixture(_output, raw)) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(DecodeFullResolution: true));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                // This measures the mosaic-crop develop seam. A lens
                // profile resamples the whole frame, so the crop path is
                // deliberately not taken when one acts; turn it off here.
                LensCorrectionMode = LensCorrectionMode.Off
            };
            // The capability sanitizer resets the unsupported lens group
            // to auto until L4 maps it; the native state is set directly
            // here so this diagnostic measures the crop seam.
            ApplyEditWithoutLens(engine, edit);
            // Isolate the crop border: no CA correction, no hot pixels.
            GreyCardNative.gc_debug_develop_stages(engine.HandleForTests, 0, 0, 0, 1);

            int w = image.Metadata.DisplayWidth;
            int h = image.Metadata.DisplayHeight;
            int roiW = Math.Min(512, Math.Max(64, w / 3));
            int roiH = Math.Min(384, Math.Max(64, h / 3));
            int roiX = (w - roiW) / 2;
            int roiY = (h - roiH) / 2;
            float[] full = DebugLinear(engine, image, roiX, roiY, roiW, roiH, out _, out _);
            float[] crop = DebugCrop(engine, image, roiX, roiY, roiW, roiH, out int cw, out int ch);
            var metrics = Compare(full, crop, cw, ch);
            _output.WriteLine(
                "{0} no CA/hot/highlights, dual pinned: dE00 mean {1:F4} p95 {2:F4} max {3:F3}",
                name, metrics.Mean, metrics.P95, metrics.Max);
            // Both rows are held to the S27 seam bound. The earlier X-T4 mean of
            // 2.4734 came from comparing a lens-corrected full develop with a crop
            // that skipped the lens stage, not from an engine bug; with lens
            // correction off both sides develop the same way.
            Assert.True(metrics.Mean < 0.5,
                $"{name}: seam mean {metrics.Mean:F4} p95 {metrics.P95:F4} max {metrics.Max:F3}");
        }

        /// <summary>
        /// M2: a masked develop with straighten and keystone. The report
        /// states that the geometry+mask mapping assumes the fitted
        /// picture's pixels are the frame's; this holds the ROI at the
        /// centre and at a corner to the same region of the whole-frame
        /// result within the S27 seam tolerance (mean ΔE00 below 0.5,
        /// p95 about 0.6), and exports the masked frame once.
        /// </summary>
        [Fact]
        public async Task MaskedGeometryRoiMatchesTheWholeFrame()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            var image = Assert.IsType<GreyCardOpenImage>(opened);

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off,
                StraightenAngleDeg = 2f,
                PerspectiveVertical = 10f,
                PerspectiveHorizontal = 4f
            };
            ApplyEditWithoutLens(engine, edit);

            int canvasW = image.Metadata.DisplayWidth;
            int canvasH = image.Metadata.DisplayHeight;
            // The fitted picture's own size: the working picture after the
            // geometry, which is what both renders must agree on. The
            // buffer is the canvas' worst case; the call reports the
            // fitted size and the array is dropped immediately.
            _ = DebugLinear(engine, image, 0, 0, canvasW, canvasH, out int fittedW, out int fittedH);
            _output.WriteLine("D60 {0}x{1} canvas, fitted {2}x{3}", canvasW, canvasH, fittedW, fittedH);
            Assert.True(fittedW > 64 && fittedH > 64);

            // The same render without masks, so the masked result below is
            // shown to move the picture (a vacuous mask would hide a
            // broken mapping behind a zero seam).
            PreviewFrame unmasked = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest(TargetWidth: fittedW, TargetHeight: fittedH));

            edit.Masks.Add(new ImageMask
            {
                Id = "sunset",
                Name = "Centre",
                Opacity = 100f,
                Components =
                {
                    new MaskComponent
                    {
                        Type = MaskComponentType.RadialGradient,
                        CenterX = 0.5f,
                        CenterY = 0.5f,
                        RadiusX = 0.7f,
                        RadiusY = 0.7f,
                        AngleDeg = 0f,
                        Feather = 60f
                    }
                },
                Adjustments = new MaskAdjustments
                {
                    ExposureEv = 0.25f,
                    Contrast = 60f,
                    TemperatureShift = 10f,
                    Saturation = 15f,
                    Clarity = 20f,
                    Texture = 15f
                }
            });

            PreviewFrame whole = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest(TargetWidth: fittedW, TargetHeight: fittedH));
            Assert.Equal(fittedW, whole.Width);
            Assert.Equal(fittedH, whole.Height);
            Assert.True(engine.HasMasks);

            int controlW = Math.Min(512, fittedW);
            int controlH = Math.Min(384, fittedH);
            Metrics control = CompareBgra(
                whole.BgraBytes, fittedW, unmasked.BgraBytes, controlW, controlH,
                (fittedW - controlW) / 2, (fittedH - controlH) / 2);
            _output.WriteLine(
                "D60 masked vs unmasked centre: dE00 mean {0:F4} max {1:F3}",
                control.Mean, control.Max);
            Assert.True(control.Mean > 0.2,
                $"the mask barely moved the picture (mean {control.Mean:F4}); the seam check would be vacuous");

            int roiW = Math.Min(512, Math.Max(64, fittedW / 3));
            int roiH = Math.Min(384, Math.Max(64, fittedH / 4));
            var cases = new (string Name, int X, int Y)[]
            {
                ("centre", (canvasW - roiW) / 2, (canvasH - roiH) / 2),
                ("corner", canvasW - roiW - 64, canvasH - roiH - 64)
            };
            foreach (var (name, roiX, roiY) in cases)
            {
                (int x0, int y0, int w, int h) = MapRoi(
                    roiX, roiY, roiW, roiH, canvasW, canvasH, fittedW, fittedH);
                PreviewFrame region = await engine.RenderPreviewAsync(
                    image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                    new RenderPreviewRequest(
                        RoiX: roiX, RoiY: roiY, RoiW: roiW, RoiH: roiH,
                        TargetWidth: w, TargetHeight: h));
                Assert.Equal(w, region.Width);
                Assert.Equal(h, region.Height);

                Metrics metrics = CompareBgra(
                    whole.BgraBytes, fittedW, region.BgraBytes, w, h, x0, y0);
                _output.WriteLine(
                    "D60 masked geometry {0}: dE00 mean {1:F4} p95 {2:F4} max {3:F3} over {4}x{5}",
                    name, metrics.Mean, metrics.P95, metrics.Max, w, h);
                Assert.True(metrics.Mean < 0.5,
                    $"{name}: seam mean {metrics.Mean:F4} p95 {metrics.P95:F4} max {metrics.Max:F3}");
                Assert.True(metrics.P95 < 0.65,
                    $"{name}: p95 {metrics.P95:F4} above the 0.6 seam tolerance");
            }

            string dir = Path.Combine(Path.GetTempPath(), $"gc_m2_geometry_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string output = Path.Combine(dir, "masked.png");
                await engine.ExportAsync(
                    raw, output, edit,
                    new PhotoExportSettings
                    {
                        Format = PhotoExportFormat.Png,
                        LongEdge = 1200,
                        OutputSharpening = OutputSharpeningLevel.Off
                    });
                var info = new FileInfo(output);
                Assert.True(info.Exists && info.Length > 0, "the masked export produced no bytes");
                _output.WriteLine(
                    "D60 masked geometry export: {0:N0} bytes at {1}", info.Length, output);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static (int X0, int Y0, int W, int H) MapRoi(
            int roiX, int roiY, int roiW, int roiH,
            int canvasW, int canvasH, int workW, int workH)
        {
            // Mirrors preview.rs's roi_region with rounding half away
            // from zero, as Rust's f32::round does for positive values.
            static int Round(float v) => (int)MathF.Floor(v + 0.5f);
            float sx = workW / (float)canvasW;
            float sy = workH / (float)canvasH;
            int x0 = Math.Min(Round(roiX * sx), workW - 1);
            int y0 = Math.Min(Round(roiY * sy), workH - 1);
            int x1 = Round((roiX + roiW) * sx);
            int y1 = Round((roiY + roiH) * sy);
            int w = Math.Clamp(x1 - x0, 1, workW - x0);
            int h = Math.Clamp(y1 - y0, 1, workH - y0);
            return (x0, y0, w, h);
        }

        private static Metrics CompareBgra(
            byte[] whole, int wholeW, byte[] region, int w, int h, int x0, int y0)
        {
            int n = w * h;
            var de = new double[n];
            double sum = 0;
            double max = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int a = ((y0 + y) * wholeW + (x0 + x)) * 4;
                    int b = (y * w + x) * 4;
                    double d = ColorMetrics.DeltaE00Unit(
                        whole[a + 2] / 255.0, whole[a + 1] / 255.0, whole[a] / 255.0,
                        region[b + 2] / 255.0, region[b + 1] / 255.0, region[b] / 255.0);
                    int i = y * w + x;
                    de[i] = d;
                    sum += d;
                    max = Math.Max(max, d);
                }
            }
            Array.Sort(de);
            return new Metrics(sum / n, de[(int)(n * 0.95)], max);
        }

        private sealed record Metrics(double Mean, double P95, double Max);

        private static Metrics Compare(float[] full, float[] crop, int w, int h)
        {
            int n = w * h;
            var de = new double[n];
            double sum = 0;
            double max = 0;
            for (int i = 0; i < n; i++)
            {
                var a = ToSrgb(full[i * 3], full[i * 3 + 1], full[i * 3 + 2]);
                var b = ToSrgb(crop[i * 3], crop[i * 3 + 1], crop[i * 3 + 2]);
                double d = ColorMetrics.DeltaE00Unit(a[0], a[1], a[2], b[0], b[1], b[2]);
                de[i] = d;
                sum += d;
                max = Math.Max(max, d);
            }
            Array.Sort(de);
            return new Metrics(sum / n, de[(int)(n * 0.95)], max);
        }

        private static double[] ToSrgb(float r, float g, float b)
        {
            // Linear Rec.2020 D65 to linear sRGB D65, then the sRGB curve.
            double lr = 1.6603 * r - 0.5876 * g - 0.0729 * b;
            double lg = -0.1245 * r + 1.1330 * g - 0.0084 * b;
            double lb = -0.0182 * r - 0.1006 * g + 1.1190 * b;
            return new[] { Encode(lr), Encode(lg), Encode(lb) };
        }

        private static double Encode(double v)
        {
            v = Math.Clamp(v, 0.0, 1.0);
            return v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055;
        }

        private static float[] DebugLinear(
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
            var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_linear(
                    engine.HandleForTests, image.Handle, ref desc,
                    pinned.AddrOfPinnedObject(), (UIntPtr)((ulong)buffer.Length * 4),
                    ref info, error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
            }
            finally
            {
                pinned.Free();
            }
            outW = (int)info.Width;
            outH = (int)info.Height;
            return buffer;
        }

        private static void ApplyEditWithoutLens(
            GreyCardRenderEngine engine, RawEditParameters edit)
        {
            byte[] json = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(edit));
            byte[] error = new byte[2048];
            int code = GreyCardNative.gc_edit_set_json(
                engine.HandleForTests, json, (UIntPtr)json.Length,
                error, (UIntPtr)error.Length);
            Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
        }

        private static float[] DebugCrop(
            GreyCardRenderEngine engine, GreyCardOpenImage image,
            int x, int y, int w, int h, out int outW, out int outH)
        {
            var info = new GreyCardNative.GcDebugImageInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[2048];
            var buffer = new float[w * h * 3];
            var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_develop_crop(
                    engine.HandleForTests, image.Handle, (uint)x, (uint)y, (uint)w, (uint)h,
                    pinned.AddrOfPinnedObject(), (UIntPtr)((ulong)buffer.Length * 4),
                    ref info, error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
            }
            finally
            {
                pinned.Free();
            }
            outW = (int)info.Width;
            outH = (int)info.Height;
            return buffer;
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
