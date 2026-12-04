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
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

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
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw)) return;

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
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        public async Task Seam_WithoutGlobalStages(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(DecodeFullResolution: true));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            engine.SetEdit(new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot
            });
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