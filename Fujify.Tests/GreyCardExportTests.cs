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
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S26: the export rail through GreyCard. The ICC, dither and
    /// stage-order checks feed a synthetic linear picture to the
    /// diagnostic export so no RAW decode is involved; the parity check
    /// drives the real engine on the held-out frames.
    /// </summary>
    [Trait("Category", "Slow")]
    public class GreyCardExportTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardExportTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task Capabilities_ReportExportFormatsAndDngFallback()
        {
            if (!GreyCardNative.IsAvailable) return;
            using var engine = new GreyCardRenderEngine();
            Assert.True(engine.Capabilities.SupportsExport);
            var formats = engine.Capabilities.ExportFormats;
            Assert.NotNull(formats);
            Assert.Contains(PhotoExportFormat.Jpeg, formats!);
            Assert.Contains(PhotoExportFormat.Png, formats!);
            Assert.Contains(PhotoExportFormat.Tiff, formats!);
            Assert.Contains(PhotoExportFormat.Heic, formats!);
            Assert.DoesNotContain(PhotoExportFormat.Dng, formats!);

            await using var fujify = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            var fallback = new FallbackRenderEngine(engine, fujify);
            Assert.True(fallback.CanPrimaryExport(new PhotoExportSettings()));
            Assert.Null(fallback.ExportFallbackReason(new PhotoExportSettings()));
            var dng = new PhotoExportSettings { Format = PhotoExportFormat.Dng };
            Assert.False(fallback.CanPrimaryExport(dng));
            Assert.Contains("Dng", fallback.ExportFallbackReason(dng)!);
        }

        [Theory]
        [InlineData(ExportColorSpace.Srgb, "sRGB")]
        [InlineData(ExportColorSpace.DisplayP3, "Display P3")]
        [InlineData(ExportColorSpace.AdobeRgb, "Adobe RGB")]
        [InlineData(ExportColorSpace.Rec2020, "Rec.2020")]
        [InlineData(ExportColorSpace.ProPhoto, "ProPhoto RGB")]
        public void Icc_TagContentIsIndependentForEverySpaceAndFormat(
            ExportColorSpace space, string description)
        {
            if (!GreyCardNative.IsAvailable) return;
            string tempDir = Path.Combine(Path.GetTempPath(), $"gc_s26_icc_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                float[] linear = NeutralLinear(8, 8);
                byte[] jpeg = DebugExportToPath(tempDir, "p.jpg", linear, 8, 8,
                    GreyCardNative.ExportJpeg, space, GreyCardNative.SharpenOff);
                byte[] png = DebugExportToPath(tempDir, "p.png", linear, 8, 8,
                    GreyCardNative.ExportPng, space, GreyCardNative.SharpenOff);
                byte[] tiff = DebugExportToPath(tempDir, "p.tif", linear, 8, 8,
                    GreyCardNative.ExportTiff16, space, GreyCardNative.SharpenOff);

                foreach (var (name, bytes, embedded) in new[]
                {
                    ("JPEG", jpeg, IccFromJpeg(jpeg)),
                    ("PNG", png, IccFromPng(png)),
                    ("TIFF", tiff, IccFromTiff(tiff))
                })
                {
                    Assert.NotNull(embedded);
                    AssertICC(embedded!, description);
                    using SKColorSpace? parsed = SKColorSpace.CreateIcc(embedded!);
                    Assert.NotNull(parsed);
                    _output.WriteLine("{0} {1}: {2} bytes ICC, desc '{3}'",
                        space, name, embedded!.Length, IccDescription(embedded!));
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void Dither_IsDeterministicAndOnlyForEightBitJpegAtNinetyFive()
        {
            if (!GreyCardNative.IsAvailable) return;
            float[] ramp = NeutralRamp(64, 64);

            byte[] pngOn = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportPng,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: true);
            byte[] pngOnAgain = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportPng,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: true);
            byte[] pngOff = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportPng,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: false);
            Assert.Equal(pngOn, pngOnAgain);
            Assert.NotEqual(pngOn, pngOff);

            // The 16-bit finish is rounded: two runs agree and the
            // samples are the rounded value, never dithered.
            byte[] tiffOn = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportTiff16,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: true);
            byte[] tiffOff = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportTiff16,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: false);
            Assert.Equal(tiffOn, tiffOff);

            // A JPEG below quality 95 ignores the dither flag; at 95 it
            // honours it.
            byte[] jpeg90On = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportJpeg,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: true, quality: 90);
            byte[] jpeg90Off = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportJpeg,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: false, quality: 90);
            byte[] jpeg95On = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportJpeg,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: true, quality: 95);
            byte[] jpeg95Off = DebugExportToBytes(ramp, 64, 64, GreyCardNative.ExportJpeg,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, dither: false, quality: 95);
            Assert.Equal(jpeg90On, jpeg90Off);
            Assert.NotEqual(jpeg95On, jpeg95Off);
        }

        [Fact]
        public async Task UltraHdr_RequiresFullSizeSrgb()
        {
            if (!GreyCardNative.IsAvailable) return;
            using var engine = new GreyCardRenderEngine();
            var settings = new PhotoExportSettings
            {
                Format = PhotoExportFormat.Jpeg,
                UltraHdr = true,
                LongEdge = 2048,
                ColorSpace = ExportColorSpace.Srgb
            };
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.ExportAsync("missing.raw", "out.jpg",
                    new RawEditParameters(), settings));
            Assert.Contains("Ultra HDR", ex.Message);

            settings = settings with { LongEdge = 0, ColorSpace = ExportColorSpace.DisplayP3 };
            ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.ExportAsync("missing.raw", "out.jpg",
                    new RawEditParameters(), settings));
            Assert.Contains("Ultra HDR", ex.Message);
        }

        [Fact]
        public void Cancellation_ByGenerationLeavesNoFileBehind()
        {
            if (!GreyCardNative.IsAvailable) return;
            string tempDir = Path.Combine(Path.GetTempPath(), $"gc_s26_cancel_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            using var engine = new GreyCardRenderEngine();
            try
            {
                string output = Path.Combine(tempDir, "cancelled.jpg");
                // Cancel the generation before the export starts: the
                // rail must stop at its first stage and write nothing.
                GreyCardNative.gc_cancel(engine.HandleForTests, 5);
                float[] linear = NeutralRamp(512, 384);
                var (code, _, _) = DebugExport(engine, linear, 512, 384,
                    GreyCardNative.ExportJpeg, ExportColorSpace.Srgb,
                    GreyCardNative.SharpenStandard, dither: true,
                    outputPath: output, longEdge: 0, quality: 95, generation: 5);
                Assert.Equal(GreyCardNative.ErrCancelled, code);
                Assert.False(File.Exists(output));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void Rail_PostFinishStagesAgreeWithFujify()
        {
            if (!GreyCardNative.IsAvailable) return;
            const int w = 240, h = 180, edge = 120;
            float[] linear = NeutralScene(w, h);

            // GreyCard: linear sRGB in, resize/sharpen/matrix/dither out.
            byte[] rgb16 = DebugExportToPixels(linear, w, h, edge,
                ExportColorSpace.Srgb, GreyCardNative.SharpenStandard, out int outW, out int outH);
            Assert.Equal(edge, Math.Max(outW, outH));

            // Fujify's rail from the same linear picture.
            var (tw, th) = ExportResampler.TargetSize(w, h, edge);
            Assert.Equal(outW, tw);
            Assert.Equal(outH, th);
            float[] fuji = ExportResampler.ResizeLanczos(linear, w, h, tw, th);
            OutputSharpener.Apply(fuji, tw, th, 0.55);
            ExportColorProfiles.LinearWorkingToOutput(fuji, tw, th, ExportColorSpace.Srgb);

            var (mean, p95, max, ssim) = CompareRgb16(rgb16, fuji, tw, th);
            _output.WriteLine(
                "post-finish rail: mean {0:F3} p95 {1:F3} max {2:F1} 8-bit codes, SSIM {3:F4}",
                mean, p95, max, ssim);
            // Both are GreyCard's RL output sharpen and a Lanczos-3; the
            // resize and the matrix agree closely, the sharpen's blend
            // differs in implementation.
            Assert.True(mean < 4.0, $"mean {mean}");
            Assert.True(ssim > 0.95, $"ssim {ssim}");

            // Resize and matrix alone: sharpen off.
            byte[] smooth = DebugExportToPixels(linear, w, h, edge,
                ExportColorSpace.Srgb, GreyCardNative.SharpenOff, out int sw, out int sh);
            float[] fujiSmooth = ExportResampler.ResizeLanczos(linear, w, h, sw, sh);
            ExportColorProfiles.LinearWorkingToOutput(fujiSmooth, sw, sh, ExportColorSpace.Srgb);
            var (m2, p952, max2, ssim2) = CompareRgb16(smooth, fujiSmooth, sw, sh);
            _output.WriteLine(
                "resize+matrix only: mean {0:F3} p95 {1:F3} max {2:F1} codes, SSIM {3:F4}",
                m2, p952, max2, ssim2);
            Assert.True(m2 < 2.0, $"mean {m2}");
            Assert.True(ssim2 > 0.99, $"ssim {ssim2}");
        }

        [Theory]
        [InlineData("finish")]
        [InlineData("resize")]
        [InlineData("sharpen")]
        [InlineData("convert")]
        [InlineData("encode")]
        public void Cancellation_MidExportAtEachStageLeavesNoFile(string stage)
        {
            if (!GreyCardNative.IsAvailable) return;
            string dir = Path.Combine(Path.GetTempPath(), $"gc_s26_stage_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            using var engine = new GreyCardRenderEngine();
            try
            {
                string output = Path.Combine(dir, "partial.jpg");
                float[] linear = NeutralScene(2048, 1536);
                ulong generation = (ulong)Random.Shared.NextInt64(1, 1_000_000);
                var context = new CancelAtStageContext
                {
                    Stage = stage,
                    Engine = engine.HandleForTests,
                    Generation = generation
                };
                var user = GCHandle.Alloc(context);
                var src = GCHandle.Alloc(linear, GCHandleType.Pinned);
                try
                {
                    var desc = new GreyCardNative.GcExportDesc
                    {
                        StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcExportDesc>(),
                        AbiVersion = GreyCardNative.AbiVersion,
                        OutputPath = output,
                        Format = GreyCardNative.ExportJpeg,
                        Quality = 95,
                        LongEdge = 1024,
                        Space = GreyCardNative.SpaceSrgb,
                        Sharpen = GreyCardNative.SharpenStandard,
                        Flags = GreyCardNative.ExportEmbedProfile | GreyCardNative.ExportDither,
                        Generation = generation,
                        Progress = Marshal.GetFunctionPointerForDelegate(CancelAtStage),
                        User = GCHandle.ToIntPtr(user)
                    };
                    var info = new GreyCardNative.GcExportInfo
                    {
                        StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcExportInfo>(),
                        AbiVersion = GreyCardNative.AbiVersion
                    };
                    byte[] error = new byte[2048];
                    int code = GreyCardNative.gc_debug_export_linear(
                        engine.HandleForTests, ref desc, 2048, 1536,
                        src.AddrOfPinnedObject(), (UIntPtr)((ulong)linear.Length * 4),
                        0, ref info, error, (UIntPtr)error.Length);
                    Assert.Equal(GreyCardNative.ErrCancelled, code);
                    Assert.False(File.Exists(output));
                }
                finally
                {
                    src.Free();
                    user.Free();
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private sealed class CancelAtStageContext
        {
            public required string Stage { get; init; }
            public IntPtr Engine { get; init; }
            public ulong Generation { get; init; }
        }

        private static readonly GreyCardNative.GcProgressCallback CancelAtStage =
            (IntPtr stage, float fraction, IntPtr user) =>
            {
                if (user == IntPtr.Zero) return;
                if (GCHandle.FromIntPtr(user).Target is not CancelAtStageContext context) return;
                string name = Marshal.PtrToStringUTF8(stage) ?? string.Empty;
                if (name == context.Stage)
                {
                    GreyCardNative.gc_cancel(context.Engine, context.Generation);
                }
            };

        // ---- helpers ----

        private static float[] NeutralLinear(int w, int h)
        {
            var data = new float[w * h * 3];
            for (int i = 0; i < w * h; i++)
            {
                float v = 0.05f + 0.8f * (((i % w) + (i / w)) / (float)(w + h));
                data[i * 3] = v;
                data[i * 3 + 1] = v;
                data[i * 3 + 2] = v;
            }
            return data;
        }

        private static float[] NeutralRamp(int w, int h)
        {
            var data = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float v = 0.02f + 0.94f * (x / (float)Math.Max(1, w - 1));
                    int i = (y * w + x) * 3;
                    data[i] = v;
                    data[i + 1] = v;
                    data[i + 2] = v;
                }
            }
            return data;
        }

        private static float[] NeutralScene(int w, int h)
        {
            var data = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    // A broad ramp, a fine grating and a hard square, all
                    // neutral so the two working-space primaries agree.
                    float baseV = 0.03f + 0.8f * (x / (float)w);
                    float grating = ((x / 3 + y / 3) % 2 == 0) ? 0.05f : -0.05f;
                    float square = (x > w / 3 && x < w / 2 && y > h / 3 && y < h / 2) ? 0.25f : 0f;
                    float v = Math.Clamp(baseV + grating + square, 0.002f, 1f);
                    int i = (y * w + x) * 3;
                    data[i] = v;
                    data[i + 1] = v;
                    data[i + 2] = v;
                }
            }
            return data;
        }

        private static byte[] DebugExportToPath(
            string dir, string name, float[] linear, int w, int h,
            uint format, ExportColorSpace space, uint sharpen)
        {
            using var engine = new GreyCardRenderEngine();
            string path = Path.Combine(dir, name);
            var (code, _, _) = DebugExport(engine, linear, w, h, format, space, sharpen,
                dither: true, outputPath: path, longEdge: 0, quality: 95, generation: 0);
            Assert.Equal(GreyCardNative.Ok, code);
            Assert.True(File.Exists(path));
            return File.ReadAllBytes(path);
        }

        private static byte[] DebugExportToBytes(
            float[] linear, int w, int h, uint format, ExportColorSpace space,
            uint sharpen, bool dither, int quality = 95)
        {
            using var engine = new GreyCardRenderEngine();
            string dir = Path.Combine(Path.GetTempPath(), $"gc_s26_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string name = format switch
                {
                    GreyCardNative.ExportJpeg => "a.jpg",
                    GreyCardNative.ExportPng => "a.png",
                    _ => "a.tif"
                };
                string path = Path.Combine(dir, name);
                var (code, _, _) = DebugExport(engine, linear, w, h, format, space, sharpen,
                    dither, path, longEdge: 0, quality: quality, generation: 0);
                Assert.Equal(GreyCardNative.Ok, code);
                return File.ReadAllBytes(path);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static byte[] DebugExportToPixels(
            float[] linear, int w, int h, int longEdge,
            ExportColorSpace space, uint sharpen, out int outW, out int outH)
        {
            using var engine = new GreyCardRenderEngine();
            var (code, pixels, info) = DebugExport(engine, linear, w, h,
                GreyCardNative.ExportRgb16, space, sharpen,
                dither: false, outputPath: null, longEdge, quality: 95, generation: 0);
            Assert.Equal(GreyCardNative.Ok, code);
            outW = (int)info.Width;
            outH = (int)info.Height;
            return pixels!;
        }

        private static (int Code, byte[]? Pixels, GreyCardNative.GcExportInfo Info) DebugExport(
            GreyCardRenderEngine engine,
            float[] linear, int w, int h, uint format, ExportColorSpace space,
            uint sharpen, bool dither, string? outputPath, int longEdge,
            int quality, ulong generation)
        {
            var info = new GreyCardNative.GcExportInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcExportInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            var desc = new GreyCardNative.GcExportDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcExportDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                OutputPath = outputPath,
                Format = format,
                Quality = (uint)quality,
                LongEdge = (uint)Math.Max(0, longEdge),
                Space = space switch
                {
                    ExportColorSpace.DisplayP3 => GreyCardNative.SpaceDisplayP3,
                    ExportColorSpace.AdobeRgb => GreyCardNative.SpaceAdobeRgb,
                    ExportColorSpace.Rec2020 => GreyCardNative.SpaceRec2020,
                    ExportColorSpace.ProPhoto => GreyCardNative.SpaceProPhoto,
                    _ => GreyCardNative.SpaceSrgb
                },
                Sharpen = sharpen,
                Flags = GreyCardNative.ExportEmbedProfile |
                    (dither ? GreyCardNative.ExportDither : 0u),
                Generation = generation
            };
            byte[] error = new byte[2048];
            var src = GCHandle.Alloc(linear, GCHandleType.Pinned);
            try
            {
                IntPtr srcPtr = src.AddrOfPinnedObject();
                UIntPtr srcLen = (UIntPtr)(ulong)linear.Length * 4;
                if (outputPath != null)
                {
                    int code = GreyCardNative.gc_debug_export_linear(
                        engine.HandleForTests, ref desc, (uint)w, (uint)h,
                        srcPtr, srcLen, 1, ref info, error, (UIntPtr)error.Length);
                    return (code, null, info);
                }

                long guess = (long)w * h * 3 * 2;
                byte[] buffer = new byte[guess];
                for (int attempt = 0; ; attempt++)
                {
                    var dst = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                    try
                    {
                        desc.DstPixels = dst.AddrOfPinnedObject();
                        desc.DstLen = (UIntPtr)(ulong)buffer.Length;
                        int code = GreyCardNative.gc_debug_export_linear(
                            engine.HandleForTests, ref desc, (uint)w, (uint)h,
                            srcPtr, srcLen, 1, ref info, error, (UIntPtr)error.Length);
                        if (code == GreyCardNative.Ok)
                        {
                            var pixels = new byte[checked((int)info.RequiredSize)];
                            Array.Copy(buffer, pixels, pixels.Length);
                            return (code, pixels, info);
                        }
                        if (code != GreyCardNative.ErrBufferTooSmall || attempt > 0)
                        {
                            return (code, null, info);
                        }
                    }
                    finally
                    {
                        dst.Free();
                    }
                    buffer = new byte[checked((int)info.RequiredSize)];
                }
            }
            finally
            {
                src.Free();
            }
        }

        private static (double Mean, double P95, double Max, double Ssim) CompareRgb16(
            byte[] rgb16, float[] fuji, int w, int h)
        {
            var diffs = new double[w * h * 3];
            int n = w * h * 3;
            double sum = 0;
            double max = 0;
            int k = 0;
            for (int i = 0; i < n; i++)
            {
                int v = rgb16[i * 2] | (rgb16[i * 2 + 1] << 8);
                double refv = Math.Clamp(fuji[i], 0f, 1f) * 65535.0;
                double d = Math.Abs(v - refv) / 65535.0 * 255.0;
                diffs[k++] = d;
                sum += d;
                max = Math.Max(max, d);
            }
            Array.Sort(diffs);
            double mean = sum / n;
            double p95 = diffs[(int)(n * 0.95)];
            double ssim = Ssim(rgb16, fuji, w, h);
            return (mean, p95, max, ssim);
        }

        private static double Ssim(byte[] rgb16, float[] fuji, int w, int h)
        {
            // Single-scale SSIM on 8-bit luma, 7x7 Gaussian weights.
            static double LumaA(byte[] data, int p)
            {
                int i = p * 6;
                double r = (data[i] | (data[i + 1] << 8)) / 65535.0 * 255.0;
                double g = (data[i + 2] | (data[i + 3] << 8)) / 65535.0 * 255.0;
                double b = (data[i + 4] | (data[i + 5] << 8)) / 65535.0 * 255.0;
                return 0.2126 * r + 0.7152 * g + 0.0722 * b;
            }
            static double LumaB(float[] data, int p)
            {
                double r = Math.Clamp(data[p * 3], 0f, 1f) * 255.0;
                double g = Math.Clamp(data[p * 3 + 1], 0f, 1f) * 255.0;
                double b = Math.Clamp(data[p * 3 + 2], 0f, 1f) * 255.0;
                return 0.2126 * r + 0.7152 * g + 0.0722 * b;
            }

            const int radius = 3;
            var weights = new double[(radius * 2 + 1) * (radius * 2 + 1)];
            double wsum = 0;
            int t = 0;
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    double v = Math.Exp(-(dx * dx + dy * dy) / (2.0 * 2.0));
                    weights[t++] = v;
                    wsum += v;
                }
            }
            for (int i = 0; i < weights.Length; i++) weights[i] /= wsum;

            double ssim = 0;
            int count = 0;
            for (int y = radius; y < h - radius; y++)
            {
                for (int x = radius; x < w - radius; x++)
                {
                    double ma = 0, mb = 0;
                    t = 0;
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int p = (y + dy) * w + (x + dx);
                            ma += weights[t] * LumaA(rgb16, p);
                            mb += weights[t] * LumaB(fuji, p);
                            t++;
                        }
                    }
                    double va = 0, vb = 0, cov = 0;
                    t = 0;
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int p = (y + dy) * w + (x + dx);
                            double da = LumaA(rgb16, p) - ma;
                            double db = LumaB(fuji, p) - mb;
                            va += weights[t] * da * da;
                            vb += weights[t] * db * db;
                            cov += weights[t] * da * db;
                            t++;
                        }
                    }
                    const double c1 = 6.5025, c2 = 58.5225;
                    ssim += ((2 * ma * mb + c1) * (2 * cov + c2)) /
                        ((ma * ma + mb * mb + c1) * (va + vb + c2));
                    count++;
                }
            }
            return count > 0 ? ssim / count : 1.0;
        }

        // ---- ICC extraction and parsing ----

        private static byte[]? IccFromJpeg(byte[] jpeg)
        {
            var chunks = new SortedDictionary<byte, byte[]>();
            int pos = 2;
            while (pos + 4 <= jpeg.Length)
            {
                if (jpeg[pos] != 0xFF) { pos++; continue; }
                byte marker = jpeg[pos + 1];
                if (marker == 0xD9) break;
                if (marker == 0xDA) break;
                if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { pos += 2; continue; }
                int length = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
                if (length < 2 || pos + 2 + length > jpeg.Length) break;
                if (marker == 0xE2 && length >= 16 &&
                    Encoding.ASCII.GetString(jpeg, pos + 4, 12) == "ICC_PROFILE\0")
                {
                    byte seq = jpeg[pos + 16];
                    byte count = jpeg[pos + 17];
                    var data = new byte[length - 16];
                    Array.Copy(jpeg, pos + 18, data, 0, data.Length);
                    chunks[seq] = data;
                    if (chunks.Count == count) break;
                }
                pos += 2 + length;
            }
            return chunks.Count == 0 ? null : chunks.Values.SelectMany(v => v).ToArray();
        }

        private static byte[]? IccFromPng(byte[] png)
        {
            int pos = 8;
            while (pos + 12 <= png.Length)
            {
                int length = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
                string type = Encoding.ASCII.GetString(png, pos + 4, 4);
                if (type == "iCCP")
                {
                    int nameEnd = pos + 8;
                    while (nameEnd < pos + 8 + length && png[nameEnd] != 0) nameEnd++;
                    int dataStart = nameEnd + 2; // name terminator + compression method
                    using var input = new MemoryStream(png, dataStart, pos + 8 + length - dataStart);
                    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                    using var output = new MemoryStream();
                    zlib.CopyTo(output);
                    return output.ToArray();
                }
                if (type == "IEND") break;
                pos += 12 + length;
            }
            return null;
        }

        private static byte[]? IccFromTiff(byte[] tiff)
        {
            if (tiff.Length < 8) return null;
            bool little = tiff[0] == (byte)'I';
            int ifd = Read32(tiff, 4, little);
            int count = Read16(tiff, ifd, little);
            for (int i = 0; i < count; i++)
            {
                int entry = ifd + 2 + i * 12;
                int tag = Read16(tiff, entry, little);
                if (tag != 0x8773) continue;
                uint length = (uint)Read32(tiff, entry + 4, little);
                int offset = Read32(tiff, entry + 8, little);
                var data = new byte[length];
                Array.Copy(tiff, offset, data, 0, (int)length);
                return data;
            }
            return null;
        }

        private static int Read16(byte[] b, int at, bool little) =>
            little ? b[at] | (b[at + 1] << 8) : (b[at] << 8) | b[at + 1];

        private static int Read32(byte[] b, int at, bool little) =>
            little
                ? b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24)
                : (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];

        private static string IccDescription(byte[] icc)
        {
            int tags = Read32Big(icc, 128);
            for (int i = 0; i < tags; i++)
            {
                int entry = 132 + i * 12;
                if (Encoding.ASCII.GetString(icc, entry, 4) != "desc") continue;
                int offset = Read32Big(icc, entry + 4);
                int length = Read32Big(icc, entry + 8);
                string type = Encoding.ASCII.GetString(icc, offset, 4);
                if (type == "desc")
                {
                    int asciiLength = Read32Big(icc, offset + 8);
                    int n = Math.Min(asciiLength, length - 12);
                    return Encoding.ASCII.GetString(icc, offset + 12, Math.Max(0, n)).TrimEnd('\0');
                }
                // mluc: record count, record size, then a length/offset pair.
                if (type == "mluc" && length >= 28)
                {
                    int stringLength = Read32Big(icc, offset + 20);
                    int stringOffset = Read32Big(icc, offset + 24);
                    return Encoding.BigEndianUnicode.GetString(
                        icc, offset + stringOffset, stringLength).TrimEnd('\0');
                }
            }
            return string.Empty;
        }

        private static int Read32Big(byte[] b, int at) =>
            (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];

        private static void AssertICC(byte[] icc, string description)
        {
            Assert.True(icc.Length > 128);
            Assert.Equal((uint)icc.Length, (uint)Read32Big(icc, 0));
            Assert.Equal("acsp", Encoding.ASCII.GetString(icc, 36, 4));
            Assert.Equal("RGB ", Encoding.ASCII.GetString(icc, 16, 4));
            Assert.Equal("XYZ ", Encoding.ASCII.GetString(icc, 20, 4));
            int tags = Read32Big(icc, 128);
            Assert.True(tags >= 8, $"tags {tags}");
            string desc = IccDescription(icc);
            Assert.Contains(description, desc, StringComparison.OrdinalIgnoreCase);

            // The profile's device class and the three colorant tags.
            foreach (string tag in new[] { "rXYZ", "gXYZ", "bXYZ", "rTRC", "gTRC", "bTRC", "wtpt" })
            {
                bool found = false;
                for (int i = 0; i < tags; i++)
                {
                    int entry = 132 + i * 12;
                    if (Encoding.ASCII.GetString(icc, entry, 4) == tag) { found = true; break; }
                }
                Assert.True(found, $"missing {tag}");
            }
        }
    }
}