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
using System.Text.Json;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S20 diagnostics only: which camera matrix GreyCard develops the X-T4
    /// with, what Fujify uses, and what a working-space colour matrix
    /// fitted to the chart patches against the embedded JPEG would do. The
    /// app never calls the diagnostic exports; the default Fujify engine is
    /// untouched.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardColorDiagnosticsTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        // sRGB to XYZ D65, the matrix rawler uses in compute_cam_to_srgb.
        private static readonly double[] SrgbToXyzD65 =
        {
            0.4124564, 0.3575761, 0.1804375,
            0.2126729, 0.7151522, 0.0721750,
            0.0193339, 0.1191920, 0.9503041
        };

        public GreyCardColorDiagnosticsTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private sealed record Rendered(
            byte[] Bgra, float[] Linear, int Width, int Height, string ProfileJson);

        [Fact]
        public async Task Xt4_CameraColorLever_IsMeasured()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;
            string rawPath = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(rawPath)) return;

            byte[]? jpeg = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
            if (jpeg == null) return;
            byte[] embedded = GreyCardGroundTruthSupport.DecodeEmbeddedJpeg(
                jpeg, out int width, out int height, out string orientation);

            var luts = new OfficialLutService();
            string? lutPath = luts.ResolveLutFilePath(FilmProfileId.Provia);
            if (lutPath == null)
            {
                _output.WriteLine("S20 PROVIA LUT is not installed; comparison skipped.");
                return;
            }
            byte[] lutBytes = File.ReadAllBytes(lutPath);
            Assert.Equal(
                OfficialLutService.GetSpec(FilmProfileId.Provia)!.Sha256Hex,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(lutBytes)),
                ignoreCase: true);

            int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(rawPath);
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f,
                LutStrength = 100f,
                DynamicRange = dr,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false
            };
            float lift = await ComputeLiftAsync(rawPath, dr);
            byte[] json = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(edit, lift));

            (float[] fujiCamToSrgb, _) = await ReadFujifyMatrixAsync(rawPath);
            double[] fujiXyzToCamera = Invert(Multiply(SrgbToXyzD65, fujiCamToSrgb));

            _output.WriteLine(
                "S20 X-T4 embedded {0}x{1} ({2}), FilmMode PROVIA, DR {3}, base lift {4:F6} EV",
                width, height, orientation, dr, lift);
            _output.WriteLine("S20 Fujify camera->linear sRGB (rawler matrix):");
            ReportMatrix("Fujify camera->linear sRGB", ToDouble(fujiCamToSrgb));

            // (a) GreyCard's own file profile.
            using var a = Render(rawPath, json, lutBytes, null, width, height);
            ReportProfile("a: GreyCard file profile", a.ProfileJson);

            // Fujify picks one D65 matrix and adapts it to D65; GreyCard
            // interpolates the file's D50/StdA pair at the shot's CCT. (b)
            // gives GreyCard exactly the D65 calibration rawler hands
            // Fujify, so the two differ only in that choice.
            double[] fujiD65 = ReadCalibrationMatrix(a.ProfileJson, 21);
            if (fujiD65.Length != 9)
            {
                fujiD65 = fujiXyzToCamera;
                _output.WriteLine("S20 no D65 calibration in the file; using the matrix " +
                                  "reconstructed from Fujify's cam->sRGB.");
            }
            ReportMatrix("Fujify's matrix (single D65 calibration)", fujiD65);

            // (b) Fujify's matrix, supplied through DevelopSettings.profile.
            using var b = Render(rawPath, json, lutBytes, fujiD65, width, height);

            // (c) a colour-only 3x3 fitted to the chart patches through the
            // same finish and the verified PROVIA LUT. Rows sum to one so
            // neutral grey and brightness are not absorbed by the fit.
            double[] correction = FitChartCorrection(a, embedded, width, height);
            _output.WriteLine("S20 fitted working-space correction (rows sum to 1):");
            ReportMatrix("fitted working-space correction L", correction);
            float[] corrected = ApplyMatrix(correction, a.Linear);
            var c = FinishToBgra(a, corrected);

            var embeddedFrame = GreyCardGroundTruthSupport.ToFrame(embedded, width, height);
            var aFrame = GreyCardGroundTruthSupport.ToFrame(a.Bgra, width, height);
            var bFrame = GreyCardGroundTruthSupport.ToFrame(b.Bgra, width, height);
            var cFrame = GreyCardGroundTruthSupport.ToFrame(c, width, height);

            ReportPair("(a) GreyCard profile vs JPEG", aFrame, embeddedFrame);
            ReportPair("(b) Fujify matrix vs JPEG", bFrame, embeddedFrame);
            ReportPair("(c) fitted matrix vs JPEG", cFrame, embeddedFrame);
            ReportPair("(a) vs (b)", aFrame, bFrame);
            ReportPair("(a) vs (c)", aFrame, cFrame);

            ReportPatches("(a)", embedded, a.Bgra, width, height);
            ReportPatches("(b)", embedded, b.Bgra, width, height);
            ReportPatches("(c)", embedded, c, width, height);

            ReportHighlightRamp("(a)", a.Bgra, embedded, width, height);

            Assert.True(a.Bgra.Length == width * height * 4);
            Assert.Equal(width, a.Width);
            Assert.Equal(height, a.Height);
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task OtherBodies_CompareFujifyMatrix(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;
            string rawPath = Path.Combine(root, "test_files", name);
            if (!File.Exists(rawPath)) return;

            byte[]? jpeg = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
            if (jpeg == null) return;
            byte[] embedded = GreyCardGroundTruthSupport.DecodeEmbeddedJpeg(
                jpeg, out int width, out int height, out _);
            if (width < 320 || height < 240) return;

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f,
                LutStrength = 0f
            };
            float lift = await ComputeLiftAsync(rawPath, 100);
            byte[] json = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(edit, lift));
            (float[] fujiCamToSrgb, _) = await ReadFujifyMatrixAsync(rawPath);
            double[] fujiXyzToCamera = Invert(Multiply(SrgbToXyzD65, fujiCamToSrgb));

            using var a = Render(rawPath, json, null, null, width, height);
            double[] fujiD65 = ReadCalibrationMatrix(a.ProfileJson, 21);
            if (fujiD65.Length != 9) fujiD65 = fujiXyzToCamera;
            using var b = Render(rawPath, json, null, fujiD65, width, height);

            var embeddedFrame = GreyCardGroundTruthSupport.ToFrame(embedded, width, height);
            _output.WriteLine("S20 {0} {1}x{2}, neutral, base lift {3:F6}", name, width, height, lift);
            ReportPair(name + " (a) file profile vs JPEG",
                GreyCardGroundTruthSupport.ToFrame(a.Bgra, width, height), embeddedFrame);
            ReportPair(name + " (b) Fujify matrix vs JPEG",
                GreyCardGroundTruthSupport.ToFrame(b.Bgra, width, height), embeddedFrame);
        }

        [Fact]
        public async Task Xt4_HighlightShortfall_IsToneNotExposureAnchor()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;
            string rawPath = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(rawPath)) return;
            byte[]? jpeg = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
            if (jpeg == null) return;
            byte[] embedded = GreyCardGroundTruthSupport.DecodeEmbeddedJpeg(
                jpeg, out int width, out int height, out _);
            var luts = new OfficialLutService();
            string? lutPath = luts.ResolveLutFilePath(FilmProfileId.Provia);
            if (lutPath == null) return;
            byte[] lutBytes = File.ReadAllBytes(lutPath);

            int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(rawPath);
            float lift = await ComputeLiftAsync(rawPath, dr);
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LutStrength = 100f,
                DynamicRange = dr,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false
            };

            foreach (float delta in new[] { 0f, 0.25f, 0.5f })
            {
                byte[] json = Encoding.UTF8.GetBytes(
                    GreyCardEditMapper.ToJson(edit, lift + delta));
                using var r = Render(rawPath, json, lutBytes, null, width, height);
                _output.WriteLine("S20 highlight probe, base lift {0:F2} EV:", lift + delta);
                ReportHighlightRamp("lift+" + delta.ToString("F2"), r.Bgra, embedded, width, height);
            }
            _output.WriteLine(
                "S20 X-T4 metadata DynamicRange {0}; at 100 the Fujify drK term is zero, " +
                "so a DR setting cannot lift these highlights.", dr);
        }

        // ---- rendering -------------------------------------------------

        private sealed class RenderScope : IDisposable
        {
            public IntPtr Engine;
            public IntPtr Image;
            public int Width;
            public int Height;
            public float[] Linear = Array.Empty<float>();
            public byte[] Bgra = Array.Empty<byte>();
            public string ProfileJson = string.Empty;

            public void Dispose()
            {
                if (Image != IntPtr.Zero) GreyCardNative.gc_image_release(Image);
                if (Engine != IntPtr.Zero) GreyCardNative.gc_engine_destroy(Engine);
            }
        }

        private static RenderScope Render(
            string rawPath, byte[] json, byte[]? lutBytes, double[]? xyzToCamera,
            int targetWidth, int targetHeight)
        {
            var scope = new RenderScope();
            try
            {
                var options = new GreyCardNative.GcEngineOptions
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                byte[] error = new byte[4096];
                int code = GreyCardNative.gc_engine_create(
                    ref options, out scope.Engine, error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));

                if (lutBytes != null)
                {
                    Assert.True(
                        GreyCardFujifilmStage.SetLut(
                            scope.Engine, FilmProfileId.Provia, lutBytes, out string? lutError),
                        lutError);
                }
                if (xyzToCamera != null)
                {
                    code = GreyCardNative.gc_debug_profile_set(
                        scope.Engine, xyzToCamera, IntPtr.Zero, 21,
                        error, (UIntPtr)error.Length);
                    Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
                }
                code = GreyCardNative.gc_edit_set_json(
                    scope.Engine, json, (UIntPtr)json.Length, error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));

                var open = new GreyCardNative.GcOpenOptions
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcOpenOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    DecodeFull = 1
                };
                var info = new GreyCardNative.GcImageInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Make = new byte[64],
                    Model = new byte[64]
                };
                code = GreyCardNative.gc_image_open(
                    scope.Engine, rawPath, ref open, out scope.Image, ref info,
                    error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));

                var (lw, lh, linear) = DebugLinear(scope.Engine, scope.Image);
                scope.Linear = ResizeLinear(linear, lw, lh, targetWidth, targetHeight);
                scope.Width = targetWidth;
                scope.Height = targetHeight;
                scope.Bgra = FinishToBgra(scope, scope.Linear);
                scope.ProfileJson = CameraProfileJson(scope.Image);
                return scope;
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        private static (int Width, int Height, float[] Rgb) DebugLinear(IntPtr engine, IntPtr image)
        {
            var desc = new GreyCardNative.GcDebugImageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Format = GreyCardNative.PixelF32RgbLinearWorking,
                Reserved = 1u
            };
            var info = new GreyCardNative.GcDebugImageInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[4096];
            int code = GreyCardNative.gc_debug_linear(
                engine, image, ref desc, IntPtr.Zero, UIntPtr.Zero, ref info,
                error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok && code != GreyCardNative.ErrInvalidArgument)
            {
                throw new InvalidOperationException(GreyCardNative.ErrorText(error));
            }
            float[] dst = new float[checked((int)(info.RequiredSize / 4))];
            var handle = GCHandle.Alloc(dst, GCHandleType.Pinned);
            try
            {
                code = GreyCardNative.gc_debug_linear(
                    engine, image, ref desc, handle.AddrOfPinnedObject(), (UIntPtr)info.RequiredSize,
                    ref info, error, (UIntPtr)error.Length);
                if (code != GreyCardNative.Ok)
                {
                    throw new InvalidOperationException(GreyCardNative.ErrorText(error));
                }
            }
            finally
            {
                handle.Free();
            }
            return ((int)info.Width, (int)info.Height, dst);
        }

        private static string CameraProfileJson(IntPtr image)
        {
            byte[] error = new byte[4096];
            int code = GreyCardNative.gc_debug_camera_profile_json(
                image, IntPtr.Zero, UIntPtr.Zero, out UIntPtr length,
                error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok && code != GreyCardNative.ErrBufferTooSmall)
            {
                return string.Empty;
            }
            var buffer = new byte[(int)length];
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                code = GreyCardNative.gc_debug_camera_profile_json(
                    image, handle.AddrOfPinnedObject(), length, out _,
                    error, (UIntPtr)error.Length);
                if (code != GreyCardNative.Ok) return string.Empty;
            }
            finally
            {
                handle.Free();
            }
            return Encoding.UTF8.GetString(buffer);
        }

        private static byte[] FinishToBgra(RenderScope scope, float[] linear)
        {
            float[] srgb = Finish(scope.Engine, scope.Width, scope.Height, linear);
            var bgra = new byte[scope.Width * scope.Height * 4];
            for (int i = 0, o = 0; i < srgb.Length; i += 3, o += 4)
            {
                bgra[o] = Code(srgb[i + 2]);
                bgra[o + 1] = Code(srgb[i + 1]);
                bgra[o + 2] = Code(srgb[i]);
                bgra[o + 3] = 255;
            }
            return bgra;
        }

        private static float[] Finish(IntPtr engine, int width, int height, float[] linear)
        {
            var desc = new GreyCardNative.GcDebugImageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = (uint)width,
                Height = (uint)height,
                Format = GreyCardNative.PixelF32RgbLinearWorking
            };
            var info = new GreyCardNative.GcDebugImageInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            float[] dst = new float[width * height * 3];
            byte[] error = new byte[4096];
            var srcHandle = GCHandle.Alloc(linear, GCHandleType.Pinned);
            var dstHandle = GCHandle.Alloc(dst, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_finish(
                    engine, ref desc, srcHandle.AddrOfPinnedObject(), (UIntPtr)linear.Length,
                    dstHandle.AddrOfPinnedObject(), (UIntPtr)dst.Length, ref info,
                    error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
            }
            finally
            {
                srcHandle.Free();
                dstHandle.Free();
            }
            return dst;
        }

        private static byte Code(float v) =>
            (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

        // ---- chart fitting ---------------------------------------------

        private double[] FitChartCorrection(
            RenderScope scope, byte[] embedded, int width, int height)
        {
            int patches = GreyCardGroundTruthSupport.PatchX.Length *
                          GreyCardGroundTruthSupport.PatchY.Length;
            var source = new float[patches * 3];
            var target = new ImageMetrics.Lab[patches];
            int n = 0;
            foreach (int y in GreyCardGroundTruthSupport.PatchY)
            {
                foreach (int x in GreyCardGroundTruthSupport.PatchX)
                {
                    SampleLinear(scope.Linear, width, height, x, y, out float r, out float g, out float b);
                    source[n * 3] = r;
                    source[n * 3 + 1] = g;
                    source[n * 3 + 2] = b;
                    var s = GreyCardGroundTruthSupport.SamplePatch(embedded, width, height, x, y);
                    target[n] = new ImageMetrics.Lab(s.L, s.A, s.BStar);
                    n++;
                }
            }

            // Six parameters: each row sums to one (neutral preserved).
            double[] p = { 1, 0, 0, 1, 0, 0 };
            double[] residual = Evaluate(p);
            double cost = Cost(residual);
            double lambda = 1e-3;
            for (int iter = 0; iter < 40 && cost > 1e-6; iter++)
            {
                var j = new double[residual.Length, p.Length];
                const double h = 2e-3;
                for (int k = 0; k < p.Length; k++)
                {
                    double saved = p[k];
                    p[k] = saved + h;
                    double[] plus = Evaluate(p);
                    p[k] = saved - h;
                    double[] minus = Evaluate(p);
                    p[k] = saved;
                    for (int i = 0; i < residual.Length; i++)
                    {
                        j[i, k] = (plus[i] - minus[i]) / (2 * h);
                    }
                }

                var jtj = new double[p.Length, p.Length];
                var jtr = new double[p.Length];
                for (int a = 0; a < p.Length; a++)
                {
                    for (int b = 0; b < p.Length; b++)
                    {
                        double sum = 0;
                        for (int i = 0; i < residual.Length; i++) sum += j[i, a] * j[i, b];
                        jtj[a, b] = sum;
                    }
                    double g = 0;
                    for (int i = 0; i < residual.Length; i++) g += j[i, a] * residual[i];
                    jtr[a] = g;
                }

                double[]? accepted = null;
                double acceptedCost = cost;
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    var system = (double[,])jtj.Clone();
                    for (int d = 0; d < p.Length; d++) system[d, d] += lambda * (1 + jtj[d, d]);
                    double[] step = Solve(system, jtr);
                    var candidate = new double[p.Length];
                    for (int k = 0; k < p.Length; k++) candidate[k] = p[k] - step[k];
                    double[] trial = Evaluate(candidate);
                    double trialCost = Cost(trial);
                    if (trialCost < cost)
                    {
                        accepted = candidate;
                        acceptedCost = trialCost;
                        residual = trial;
                        lambda = Math.Max(1e-7, lambda / 3);
                        break;
                    }
                    lambda *= 5;
                }
                if (accepted == null) break;
                double move = 0;
                for (int k = 0; k < p.Length; k++)
                {
                    move += Math.Abs(accepted[k] - p[k]);
                    p[k] = accepted[k];
                }
                cost = acceptedCost;
                if (move < 1e-7) break;
            }

            _output.WriteLine(
                "S20 fit: {0} chart patches, residual cost {1:E3} (Lab L2)", patches, cost);
            return new[]
            {
                p[0], p[1], 1 - p[0] - p[1],
                p[2], p[3], 1 - p[2] - p[3],
                p[4], p[5], 1 - p[4] - p[5]
            };

            double[] Evaluate(double[] parameters)
            {
                double[] matrix =
                {
                    parameters[0], parameters[1], 1 - parameters[0] - parameters[1],
                    parameters[2], parameters[3], 1 - parameters[2] - parameters[3],
                    parameters[4], parameters[5], 1 - parameters[4] - parameters[5]
                };
                var buffer = new float[patches * 3];
                for (int i = 0; i < patches; i++)
                {
                    Apply3(matrix, source, i * 3, buffer, i * 3);
                }
                float[] finished = FinishSmall(buffer, patches);
                var r = new double[patches * 3];
                for (int i = 0; i < patches; i++)
                {
                    var lab = LabFromSrgbFloat(
                        finished[i * 3], finished[i * 3 + 1], finished[i * 3 + 2]);
                    r[i * 3] = lab.L - target[i].L;
                    r[i * 3 + 1] = lab.A - target[i].A;
                    r[i * 3 + 2] = lab.B - target[i].B;
                }
                return r;
            }

            float[] FinishSmall(float[] buffer, int count) =>
                Finish(scope.Engine, count, 1, buffer);
        }

        private static double Cost(double[] residual)
        {
            double sum = 0;
            foreach (double v in residual) sum += v * v;
            return sum;
        }

        private static ImageMetrics.Lab LabFromSrgbFloat(float r, float g, float b)
        {
            double lr = SrgbToLinear(r);
            double lg = SrgbToLinear(g);
            double lb = SrgbToLinear(b);
            double x = (0.4124564 * lr + 0.3575761 * lg + 0.1804375 * lb) / 0.95047;
            double y = 0.2126729 * lr + 0.7151522 * lg + 0.0721750 * lb;
            double z = (0.0193339 * lr + 0.1191920 * lg + 0.9503041 * lb) / 1.08883;
            double fx = F(x), fy = F(y), fz = F(z);
            return new ImageMetrics.Lab(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));

            static double F(double t)
            {
                const double delta = 6.0 / 29.0;
                return t > delta * delta * delta
                    ? Math.Cbrt(t)
                    : t / (3 * delta * delta) + 4.0 / 29.0;
            }
            static double SrgbToLinear(double c) =>
                c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private static double[] Solve(double[,] a, double[] b)
        {
            int n = b.Length;
            var m = new double[n, n + 1];
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++) m[i, j] = a[i, j];
                m[i, n] = b[i];
            }
            for (int col = 0; col < n; col++)
            {
                int pivot = col;
                for (int row = col + 1; row < n; row++)
                    if (Math.Abs(m[row, col]) > Math.Abs(m[pivot, col])) pivot = row;
                if (Math.Abs(m[pivot, col]) < 1e-12) return new double[n];
                if (pivot != col)
                    for (int j = col; j <= n; j++) (m[col, j], m[pivot, j]) = (m[pivot, j], m[col, j]);
                double d = m[col, col];
                for (int j = col; j <= n; j++) m[col, j] /= d;
                for (int row = 0; row < n; row++)
                {
                    if (row == col) continue;
                    double f = m[row, col];
                    if (f == 0) continue;
                    for (int j = col; j <= n; j++) m[row, j] -= f * m[col, j];
                }
            }
            var x = new double[n];
            for (int i = 0; i < n; i++) x[i] = m[i, n];
            return x;
        }

        // ---- matrix helpers --------------------------------------------

        private static double[] Multiply(double[] a, double[] b)
        {
            var r = new double[9];
            for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                double sum = 0;
                for (int k = 0; k < 3; k++) sum += a[i * 3 + k] * b[k * 3 + j];
                r[i * 3 + j] = sum;
            }
            return r;
        }

        private static double[] Multiply(double[] a, float[] b)
        {
            var bd = new double[9];
            for (int i = 0; i < 9; i++) bd[i] = b[i];
            return Multiply(a, bd);
        }

        private static double[] Invert(double[] m)
        {
            double a = m[0], b = m[1], c = m[2];
            double d = m[3], e = m[4], f = m[5];
            double g = m[6], h = m[7], i = m[8];
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            if (Math.Abs(det) < 1e-12) return new double[9];
            double inv = 1 / det;
            return new[]
            {
                (e * i - f * h) * inv, (c * h - b * i) * inv, (b * f - c * e) * inv,
                (f * g - d * i) * inv, (a * i - c * g) * inv, (c * d - a * f) * inv,
                (d * h - e * g) * inv, (b * g - a * h) * inv, (a * e - b * d) * inv
            };
        }

        private static float[] ApplyMatrix(double[] m, float[] src)
        {
            var dst = new float[src.Length];
            for (int i = 0; i < src.Length; i += 3)
            {
                Apply3(m, src, i, dst, i);
            }
            return dst;
        }

        private static void Apply3(double[] m, float[] src, int i, float[] dst, int o)
        {
            double r = src[i], g = src[i + 1], b = src[i + 2];
            dst[o] = (float)(m[0] * r + m[1] * g + m[2] * b);
            dst[o + 1] = (float)(m[3] * r + m[4] * g + m[5] * b);
            dst[o + 2] = (float)(m[6] * r + m[7] * g + m[8] * b);
        }

        private void ReportMatrix(string label, double[] m)
        {
            _output.WriteLine("S20 {0}:", label);
            _output.WriteLine("  [{0,10:F6} {1,10:F6} {2,10:F6}]", m[0], m[1], m[2]);
            _output.WriteLine("  [{0,10:F6} {1,10:F6} {2,10:F6}]", m[3], m[4], m[5]);
            _output.WriteLine("  [{0,10:F6} {1,10:F6} {2,10:F6}]", m[6], m[7], m[8]);
        }

        private static double[] ToDouble(float[] m)
        {
            var d = new double[m.Length];
            for (int i = 0; i < m.Length; i++) d[i] = m[i];
            return d;
        }

        private static float[] ResizeLinear(float[] src, int sw, int sh, int tw, int th)
        {
            if (sw == tw && sh == th) return (float[])src.Clone();
            var dst = new float[tw * th * 3];
            for (int y = 0; y < th; y++)
            {
                int y0 = y * sh / th;
                int y1 = Math.Max(y0 + 1, (y + 1) * sh / th);
                for (int x = 0; x < tw; x++)
                {
                    int x0 = x * sw / tw;
                    int x1 = Math.Max(x0 + 1, (x + 1) * sw / tw);
                    double r = 0, g = 0, b = 0;
                    int n = 0;
                    for (int yy = y0; yy < y1; yy++)
                    for (int xx = x0; xx < x1; xx++)
                    {
                        int i = (yy * sw + xx) * 3;
                        r += src[i];
                        g += src[i + 1];
                        b += src[i + 2];
                        n++;
                    }
                    int o = (y * tw + x) * 3;
                    dst[o] = (float)(r / n);
                    dst[o + 1] = (float)(g / n);
                    dst[o + 2] = (float)(b / n);
                }
            }
            return dst;
        }

        private static void SampleLinear(
            float[] linear, int width, int height, int cx, int cy,
            out float r, out float g, out float b)
        {
            const int half = 22;
            double sr = 0, sg = 0, sb = 0;
            int n = 0;
            for (int y = Math.Max(0, cy - half); y <= Math.Min(height - 1, cy + half); y++)
            for (int x = Math.Max(0, cx - half); x <= Math.Min(width - 1, cx + half); x++)
            {
                int i = (y * width + x) * 3;
                sr += linear[i];
                sg += linear[i + 1];
                sb += linear[i + 2];
                n++;
            }
            r = (float)(sr / n);
            g = (float)(sg / n);
            b = (float)(sb / n);
        }

        // ---- measurements ----------------------------------------------

        private void ReportPair(
            string label, PreviewFrame a, PreviewFrame b)
        {
            var m = GreyCardGroundTruthSupport.Compare(a, b);
            _output.WriteLine(
                "S20 {0}: dE00 mean {1:F2} p95 {2:F2} p99 {3:F2}; SSIM {4:F4}; " +
                "hue mean {5:F1} deg, >15 {6:P1}",
                label, m.DeltaEMean, m.DeltaEP95, m.DeltaEP99, m.Ssim, m.HueMean, m.HueOver15);
            var chart = GreyCardGroundTruthSupport.CompareRegion(
                a, b, 0.45, 0.24, 0.70, 0.78);
            _output.WriteLine(
                "S20 {0} (chart): dE00 mean {1:F2} p95 {2:F2} p99 {3:F2}; hue mean {4:F1} deg",
                label, chart.DeltaEMean, chart.DeltaEP95, chart.DeltaEP99, chart.HueMean);
        }

        private void ReportPatches(string label, byte[] embedded, byte[] bgra, int width, int height)
        {
            double neutral = 0, chroma = 0;
            int nn = 0, nc = 0;
            for (int row = 0; row < GreyCardGroundTruthSupport.PatchY.Length; row++)
            for (int col = 0; col < GreyCardGroundTruthSupport.PatchX.Length; col++)
            {
                int x = GreyCardGroundTruthSupport.PatchX[col];
                int y = GreyCardGroundTruthSupport.PatchY[row];
                var e = GreyCardGroundTruthSupport.SamplePatch(embedded, width, height, x, y);
                var s = GreyCardGroundTruthSupport.SamplePatch(bgra, width, height, x, y);
                double de = GreyCardGroundTruthSupport.PatchDeltaE(s, e);
                if (col == 3) { neutral += de; nn++; }
                else { chroma += de; nc++; }
            }
            _output.WriteLine(
                "S20 patches {0}: neutral {1:F2} ({2}), chromatic {3:F2} ({4})",
                label, neutral / nn, nn, chroma / nc, nc);
        }

        private void ReportHighlightRamp(
            string label, byte[] bgra, byte[] embedded, int width, int height)
        {
            var parts = new StringBuilder();
            for (int row = 0; row < GreyCardGroundTruthSupport.PatchY.Length; row++)
            {
                int x = GreyCardGroundTruthSupport.PatchX[3];
                int y = GreyCardGroundTruthSupport.PatchY[row];
                var g = GreyCardGroundTruthSupport.SamplePatch(bgra, width, height, x, y);
                var e = GreyCardGroundTruthSupport.SamplePatch(embedded, width, height, x, y);
                parts.AppendFormat("{0:F1}/{1:F1} ", g.L, e.L);
            }
            _output.WriteLine("S20 neutral L* {0} (render/JPEG): {1}", label, parts);
        }

        private void ReportProfile(string label, string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                _output.WriteLine("S20 {0}: profile dump unavailable", label);
                return;
            }
            using var doc = JsonDocument.Parse(json);
            _output.WriteLine("S20 {0}: {1}", label,
                doc.RootElement.TryGetProperty("model", out var model) ? model.GetString() : "?");
            foreach (var c in doc.RootElement.GetProperty("calibrations").EnumerateArray())
            {
                int illuminant = c.GetProperty("illuminant").GetInt32();
                var matrix = new double[9];
                int i = 0;
                foreach (var v in c.GetProperty("color_matrix").EnumerateArray())
                {
                    matrix[i++] = v.GetDouble();
                }
                ReportMatrix($"calibration illuminant {illuminant} (XYZ->camera)", matrix);
                _output.WriteLine("S20   forward matrix present: {0}",
                    c.TryGetProperty("forward_matrix", out var f) &&
                    f.ValueKind != JsonValueKind.Null);
            }
        }

        private static double[] ReadFirstProfileMatrix(string json)
        {
            if (string.IsNullOrEmpty(json)) return Array.Empty<double>();
            using var doc = JsonDocument.Parse(json);
            foreach (var c in doc.RootElement.GetProperty("calibrations").EnumerateArray())
            {
                var m = new double[9];
                int i = 0;
                foreach (var v in c.GetProperty("color_matrix").EnumerateArray())
                {
                    m[i++] = v.GetDouble();
                }
                return m;
            }
            return Array.Empty<double>();
        }

        private static double[] ReadCalibrationMatrix(string json, int illuminant)
        {
            if (string.IsNullOrEmpty(json)) return Array.Empty<double>();
            using var doc = JsonDocument.Parse(json);
            foreach (var c in doc.RootElement.GetProperty("calibrations").EnumerateArray())
            {
                if (c.GetProperty("illuminant").GetInt32() != illuminant) continue;
                var m = new double[9];
                int i = 0;
                foreach (var v in c.GetProperty("color_matrix").EnumerateArray())
                {
                    m[i++] = v.GetDouble();
                }
                return m;
            }
            return Array.Empty<double>();
        }

        // ---- Fujify matrix + lift --------------------------------------

        private static async Task<(float[] CamToSrgb, int Width)> ReadFujifyMatrixAsync(string rawPath)
        {
            var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(rawPath, 1600);
            if (!ok || decoded == null)
            {
                throw new InvalidOperationException(error ?? "decode for the matrix failed");
            }
            return (decoded.CamToSrgb, decoded.Width);
        }

        private static async Task<float> ComputeLiftAsync(string rawPath, int dr)
        {
            var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(rawPath, 1600);
            if (!ok || decoded == null)
            {
                throw new InvalidOperationException(error ?? "decode for the base lift failed");
            }
            var renderer = new RawPhotoRenderEngine();
            return await Task.Run(
                () => renderer.ComputeNormalizedBaseLiftEv(rawPath, decoded, dr));
        }
    }
}