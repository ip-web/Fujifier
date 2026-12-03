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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using SkiaSharp;

namespace Fujify.Tests
{
    /// <summary>
    /// S23–S25 diagnostics only: sample-pair discovery, a reduced GreyCard
    /// develop with a per-frame LUT, the unchanged finish over caller-owned
    /// linear data, JPEG decoding on the same grid, registration and
    /// masked metrics. No app path calls any of this.
    /// </summary>
    internal static class GreyCardDatasetSupport
    {
        internal sealed record SampleFrame(
            string Stem,
            string RawPath,
            string JpegPath,
            string Body,
            ushort FilmMode,
            FilmProfileId Film,
            string? JpegSoftware,
            string? Exclusion,
            string? LutPath,
            bool LutVerified,
            bool ApproximateLut)
        {
            public bool IsReference => Exclusion == null;
        }

        internal sealed record TagSet(
            int Iso, double ExposureSeconds, double FNumber, double ExposureComp,
            ushort FilmMode, int DevelopmentDynamicRange, ushort DynamicRangeSetting,
            int? AutoDynamicRange, int NoiseReduction, int Clarity, int Saturation,
            int HighlightTone, int ShadowTone, int GrainRoughness, int GrainSize,
            int ColorChromeEffect, int ColorChromeFfxBlue, int WhiteBalance, int WbShiftRed,
            int WbShiftBlue, int LensModulationOptimizer, ushort Orientation);

        // ---- discovery --------------------------------------------------

        internal static string? FindSamplesRoot()
        {
            string? env = Environment.GetEnvironmentVariable("FUJIFY_SAMPLES_DIR");
            if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
            {
                return env;
            }
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return null;
            string local = Path.Combine(root, "fuji_samples");
            return Directory.Exists(local) ? local : null;
        }

        internal static string? FindLutPack(string samplesRoot)
        {
            foreach (string dir in Directory.EnumerateDirectories(
                         samplesRoot, "gfx-eterna-55-3d-lut-v110", SearchOption.AllDirectories))
            {
                string candidate = Path.Combine(dir, "65Grid", "F-Log2");
                if (Directory.Exists(candidate)) return candidate;
            }
            return null;
        }

        internal static FilmProfileId MapFilmMode(ushort mode) => mode switch
        {
            0x0000 => FilmProfileId.Provia,
            0x0120 => FilmProfileId.Astia,
            0x0200 => FilmProfileId.Velvia,
            0x0300 => FilmProfileId.ClassicNegative,
            0x0500 => FilmProfileId.ProNegStd,
            0x0600 => FilmProfileId.ClassicChrome,
            0x0700 => FilmProfileId.ProNegStd,
            0x0900 => FilmProfileId.EternaBleachBypass,
            0x0a00 => FilmProfileId.Eterna,
            _ => FilmProfileId.Neutral
        };

        internal static bool IsCameraJpeg(string? software) =>
            software != null && software.StartsWith("Digital Camera", StringComparison.OrdinalIgnoreCase);

        internal static IReadOnlyList<SampleFrame> Discover(string samplesRoot, string? lutDir)
        {
            var service = lutDir == null ? null : new OfficialLutService(lutDir);
            var frames = new List<SampleFrame>();
            string[] jpegs = Directory.EnumerateFiles(samplesRoot, "*.jpg", SearchOption.TopDirectoryOnly).ToArray();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in Directory.EnumerateFiles(samplesRoot, "*.raf", SearchOption.TopDirectoryOnly))
            {
                string stem = Path.GetFileNameWithoutExtension(raw);
                string jpeg = jpegs.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p)
                    .Equals(stem, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
                if (jpeg.Length == 0)
                {
                    // One sample pair has a transposed letter in the JPEG
                    // name ("classic-chorme"); a distance-2 match pairs it
                    // without silently accepting an unrelated file.
                    jpeg = jpegs.Where(p => !used.Contains(p)).FirstOrDefault(p =>
                        NameDistance(Path.GetFileNameWithoutExtension(p), stem) <= 2) ?? string.Empty;
                }
                if (jpeg.Length == 0 || !File.Exists(jpeg)) continue;
                used.Add(jpeg);

                ushort filmMode = GreyCardGroundTruthSupport.TryReadFujiFilmMode(raw) ?? 0;
                FilmProfileId film = MapFilmMode(filmMode);
                int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(raw);
                ushort drSetting = TryReadMakerTag(raw, 0x1402) ?? 1;
                int? autoDr = TryReadMakerTag(raw, 0x140b);
                string? software = TryReadJpegIfd0Ascii(jpeg, 0x0131);
                int nr = NormalizeNoiseReduction(TryReadMakerTag(raw, 0x100b) ?? 256);

                string? lutPath = null;
                bool verified = false;
                if (service != null && film != FilmProfileId.Neutral)
                {
                    lutPath = service.ResolveLutFilePath(film);
                    if (lutPath != null)
                    {
                        try { service.LoadLut(film); verified = true; }
                        catch { verified = false; }
                    }
                }

                var reasons = new List<string>();
                if (!IsCameraJpeg(software)) reasons.Add("jpeg-not-camera-original");
                if (drSetting == 0 && (autoDr ?? 0) > 100) reasons.Add($"dr-auto-{autoDr}");
                if (dr > 100) reasons.Add($"dr-{dr}");
                if (nr != 0) reasons.Add($"nr-{nr}");
                if (film == FilmProfileId.Neutral) reasons.Add("no-lut-for-film");
                if (lutPath == null) reasons.Add("lut-missing");
                else if (!verified) reasons.Add("lut-hash-mismatch");

                frames.Add(new SampleFrame(
                    stem, raw, jpeg,
                    TryReadBody(raw) ?? "?",
                    filmMode, film, software,
                    reasons.Count == 0 ? null : string.Join(",", reasons),
                    lutPath, verified,
                    ApproximateLut: film == FilmProfileId.EternaBleachBypass));
            }
            return frames.OrderBy(f => f.Stem, StringComparer.Ordinal).ToList();
        }

        internal static string? TryReadBody(string rawPath)
        {
            // The RAF's embedded JPEG carries the IFD0 model.
            byte[]? jpeg = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
            return jpeg == null ? null : TryReadMakerNoteString(jpeg, 0x0110);
        }

        internal static ushort? TryReadMakerTag(string rawPath, ushort tag)
        {
            byte[]? jpeg = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
            return jpeg == null ? null : GreyCardGroundTruthSupport.TryReadMakerNoteTag(jpeg, tag);
        }

        private static int NormalizeNoiseReduction(int raw) =>
            raw == 256 ? 0 : raw > 256 ? raw - 256 : raw;

        private static int NameDistance(string a, string b)
        {
            a = new string(a.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            b = new string(b.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
            }
            return d[a.Length, b.Length];
        }

        // ---- JPEG ------------------------------------------------------

        internal static byte[] DecodeJpegFile(string path, out int width, out int height)
        {
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream)
                ?? throw new InvalidDataException("the JPEG is not decodable");
            var info = new SKImageInfo(
                codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var bitmap = SKBitmap.Decode(codec, info)
                ?? throw new InvalidDataException("the JPEG has no pixels");
            using var oriented = Orient(bitmap, codec.EncodedOrigin);
            width = oriented.Width;
            height = oriented.Height;
            return oriented.Bytes ?? throw new InvalidDataException("the JPEG has no bytes");
        }

        private static SKBitmap Orient(SKBitmap bitmap, SKEncodedOrigin origin)
        {
            if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default) return bitmap.Copy();
            bool swaps = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            int outW = swaps ? bitmap.Height : bitmap.Width;
            int outH = swaps ? bitmap.Width : bitmap.Height;
            var oriented = new SKBitmap(outW, outH, bitmap.ColorType, bitmap.AlphaType);
            using var canvas = new SKCanvas(oriented);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: canvas.Scale(-1f, 1f); canvas.Translate(-bitmap.Width, 0f); break;
                case SKEncodedOrigin.BottomRight: canvas.RotateDegrees(180f, outW * 0.5f, outH * 0.5f); break;
                case SKEncodedOrigin.BottomLeft: canvas.Scale(1f, -1f); canvas.Translate(0f, -bitmap.Height); break;
                case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90f); canvas.Scale(1f, -1f); break;
                case SKEncodedOrigin.RightTop: canvas.Translate(outW, 0f); canvas.RotateDegrees(90f); break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Scale(1f, -1f); canvas.Translate(0f, -outH); canvas.Translate(outW, 0f);
                    canvas.RotateDegrees(90f); break;
                case SKEncodedOrigin.LeftBottom: canvas.Translate(0f, outH); canvas.RotateDegrees(270f); break;
            }
            canvas.DrawBitmap(bitmap, 0f, 0f);
            return oriented;
        }

        internal static (int Width, int Height) ScaleTo(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)),
                    Math.Max(1, (int)Math.Round(height * scale)));
        }

        internal static byte[] ResizeBgra(byte[] src, int sw, int sh, int tw, int th) =>
            GreyCardGroundTruthSupport.BoxResizeTo(src, sw, sh, tw, th);

        // ---- rendering -------------------------------------------------

        internal sealed class Scope : IDisposable
        {
            public IntPtr Engine;
            public IntPtr Image;
            public int Width;
            public int Height;
            public float[] Linear = Array.Empty<float>();
            public string ProfileJson = string.Empty;
            public GreyCardNative.GcImageInfo Info;
            public double DevelopMilliseconds;

            public void Dispose()
            {
                ReleaseDevelop();
                if (Engine != IntPtr.Zero) GreyCardNative.gc_engine_destroy(Engine);
            }

            /// <summary>Frees the developed picture but keeps the engine,
            /// LUT and edit so the finish can still run on caller-owned
            /// linear data.</summary>
            public void ReleaseDevelop()
            {
                if (Image != IntPtr.Zero) GreyCardNative.gc_image_release(Image);
                Image = IntPtr.Zero;
                Linear = Array.Empty<float>();
            }
        }

        /// <summary>
        /// Opens a reduced GreyCard develop (bin 2–4) with AsShot white
        /// balance, the frame's film LUT and, when given, a D65 profile
        /// override. The linear working picture is box-resampled to the
        /// requested grid.
        /// </summary>
        internal static async Task<Scope> OpenAsync(
            SampleFrame frame, float baseLift, int maxEdge, int targetWidth, int targetHeight,
            double[]? profileOverride = null, byte[]? lutOverride = null)
        {
            var scope = new Scope();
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
                Require(code == GreyCardNative.Ok, error);

                byte[] lut = lutOverride ?? File.ReadAllBytes(frame.LutPath!);
                Require(GreyCardFujifilmStage.SetLut(scope.Engine, frame.Film, lut, out string? lutError), lutError);

                if (profileOverride != null)
                {
                    code = GreyCardNative.gc_debug_profile_set(
                        scope.Engine, profileOverride, IntPtr.Zero, 21, error, (UIntPtr)error.Length);
                    Require(code == GreyCardNative.Ok, error);
                }

                var edit = new RawEditParameters
                {
                    FilmProfile = frame.Film,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    ExposureEv = 0f,
                    LutStrength = 100f,
                    DynamicRange = 100,
                    NoiseReduction = 0f,
                    ColorNoiseReduction = 0f,
                    RemoveHotPixels = false
                };
                byte[] json = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(edit, baseLift));
                code = GreyCardNative.gc_edit_set_json(
                    scope.Engine, json, (UIntPtr)json.Length, error, (UIntPtr)error.Length);
                Require(code == GreyCardNative.Ok, error);

                var open = new GreyCardNative.GcOpenOptions
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcOpenOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    MaxEdge = (uint)maxEdge,
                    DecodeFull = 0
                };
                var info = new GreyCardNative.GcImageInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Make = new byte[64],
                    Model = new byte[64]
                };
                var watch = Stopwatch.StartNew();
                code = GreyCardNative.gc_image_open(
                    scope.Engine, frame.RawPath, ref open, out scope.Image, ref info,
                    error, (UIntPtr)error.Length);
                watch.Stop();
                scope.DevelopMilliseconds = watch.Elapsed.TotalMilliseconds;
                Require(code == GreyCardNative.Ok, error);
                scope.Info = info;

                var (lw, lh, linear) = DebugLinear(scope.Engine, scope.Image);
                scope.Linear = ResizeLinear(linear, lw, lh, targetWidth, targetHeight);
                scope.Width = targetWidth;
                scope.Height = targetHeight;
                scope.ProfileJson = CameraProfileJson(scope.Image);
                return scope;
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        internal static async Task<float> BaseLiftAsync(SampleFrame frame)
        {
            var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(frame.RawPath, 1600);
            if (!ok || decoded == null)
            {
                throw new InvalidOperationException(error ?? "decode for the base lift failed");
            }
            var renderer = new RawPhotoRenderEngine();
            return await Task.Run(() => renderer.ComputeNormalizedBaseLiftEv(frame.RawPath, decoded, 100));
        }

        /// <summary>Opens the file for metadata only: no develop, no LUT,
        /// so the as-shot CCT, orientation and sizes come from the engine
        /// that would develop it.</summary>
        internal static GreyCardNative.GcImageInfo OpenMetadata(string rawPath)
        {
            var options = new GreyCardNative.GcEngineOptions
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[4096];
            IntPtr engine = IntPtr.Zero;
            IntPtr image = IntPtr.Zero;
            try
            {
                Require(GreyCardNative.gc_engine_create(ref options, out engine, error, (UIntPtr)error.Length)
                    == GreyCardNative.Ok, error);
                var open = new GreyCardNative.GcOpenOptions
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcOpenOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    MaxEdge = 0,
                    DecodeFull = 0
                };
                var info = new GreyCardNative.GcImageInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Make = new byte[64],
                    Model = new byte[64]
                };
                Require(GreyCardNative.gc_image_open(
                    engine, rawPath, ref open, out image, ref info, error, (UIntPtr)error.Length)
                    == GreyCardNative.Ok, error);
                return info;
            }
            finally
            {
                if (image != IntPtr.Zero) GreyCardNative.gc_image_release(image);
                if (engine != IntPtr.Zero) GreyCardNative.gc_engine_destroy(engine);
            }
        }

        /// <summary>Reads the calibrations a full open exposes. A reduced open
        /// drops the frame and cannot answer this, so the profile is read
        /// once, without a develop, before the reduced opens.</summary>
        internal static string ReadFileProfileJson(string rawPath)
        {
            var options = new GreyCardNative.GcEngineOptions
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[4096];
            IntPtr engine = IntPtr.Zero;
            IntPtr image = IntPtr.Zero;
            try
            {
                Require(GreyCardNative.gc_engine_create(ref options, out engine, error, (UIntPtr)error.Length)
                    == GreyCardNative.Ok, error);
                var open = new GreyCardNative.GcOpenOptions
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcOpenOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    MaxEdge = 0,
                    DecodeFull = 1
                };
                var info = new GreyCardNative.GcImageInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Make = new byte[64],
                    Model = new byte[64]
                };
                Require(GreyCardNative.gc_image_open(
                    engine, rawPath, ref open, out image, ref info, error, (UIntPtr)error.Length)
                    == GreyCardNative.Ok, error);
                return CameraProfileJson(image);
            }
            finally
            {
                if (image != IntPtr.Zero) GreyCardNative.gc_image_release(image);
                if (engine != IntPtr.Zero) GreyCardNative.gc_engine_destroy(engine);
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
                Require(code == GreyCardNative.Ok, error);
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
                image, IntPtr.Zero, UIntPtr.Zero, out UIntPtr length, error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok && code != GreyCardNative.ErrBufferTooSmall) return string.Empty;
            var buffer = new byte[(int)length];
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                code = GreyCardNative.gc_debug_camera_profile_json(
                    image, handle.AddrOfPinnedObject(), length, out _, error, (UIntPtr)error.Length);
                if (code != GreyCardNative.Ok) return string.Empty;
            }
            finally
            {
                handle.Free();
            }
            return Encoding.UTF8.GetString(buffer);
        }

        /// <summary>Finishes caller-owned linear working data with the
        /// engine's current edit, returning sRGB-encoded f32 RGB.</summary>
        internal static float[] Finish(IntPtr engine, float[] linear, int width, int height)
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
                Require(code == GreyCardNative.Ok, error);
            }
            finally
            {
                srcHandle.Free();
                dstHandle.Free();
            }
            return dst;
        }

        internal static byte[] SrgbFloatToBgra(float[] srgb, int width, int height)
        {
            var bgra = new byte[width * height * 4];
            for (int i = 0, o = 0; i < srgb.Length; i += 3, o += 4)
            {
                bgra[o] = Code(srgb[i + 2]);
                bgra[o + 1] = Code(srgb[i + 1]);
                bgra[o + 2] = Code(srgb[i]);
                bgra[o + 3] = 255;
            }
            return bgra;
        }

        private static byte Code(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

        internal static float[] ResizeLinear(float[] src, int sw, int sh, int tw, int th)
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

        // ---- colour matrices -------------------------------------------

        internal static readonly double[] SrgbToXyzD65 =
        {
            0.4124564, 0.3575761, 0.1804375,
            0.2126729, 0.7151522, 0.0721750,
            0.0193339, 0.1191920, 0.9503041
        };

        internal static double[]? ReadCalibration(string profileJson, int illuminant)
        {
            if (string.IsNullOrEmpty(profileJson)) return null;
            using var doc = JsonDocument.Parse(profileJson);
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
            return null;
        }

        internal static double[]? ReadFirstCalibration(string profileJson)
        {
            if (string.IsNullOrEmpty(profileJson)) return null;
            using var doc = JsonDocument.Parse(profileJson);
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
            return null;
        }

        internal static double[] FujifyXyzToCamera(float[] camToSrgb)
        {
            var cam = new double[9];
            for (int i = 0; i < 9; i++) cam[i] = camToSrgb[i];
            return Invert(Multiply(SrgbToXyzD65, cam));
        }

        internal static double[] Multiply(double[] a, double[] b)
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

        internal static double[] Invert(double[] m)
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

        internal static void Apply3(double[] m, float[] src, int i, float[] dst, int o)
        {
            double r = src[i], g = src[i + 1], b = src[i + 2];
            dst[o] = (float)(m[0] * r + m[1] * g + m[2] * b);
            dst[o + 1] = (float)(m[3] * r + m[4] * g + m[5] * b);
            dst[o + 2] = (float)(m[6] * r + m[7] * g + m[8] * b);
        }

        internal static float[] ApplyMatrix(double[] m, float[] src)
        {
            var dst = new float[src.Length];
            for (int i = 0; i < src.Length; i += 3) Apply3(m, src, i, dst, i);
            return dst;
        }

        internal static double[] Identity() => new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };

        /// <summary>Resamples a linear working picture onto the JPEG grid
        /// through the registration transform, bilinear and clamped at the
        /// border.</summary>
        internal static float[] RemapLinear(
            float[] src, int width, int height, Registration r)
        {
            var dst = new float[width * height * 3];
            for (int y = 0; y < height; y++)
            {
                double sy = (y - height * 0.5) / r.ScaleY + height * 0.5 + r.ShiftY;
                for (int x = 0; x < width; x++)
                {
                    double sx = (x - width * 0.5) / r.ScaleX + width * 0.5 + r.ShiftX;
                    int x0 = (int)Math.Floor(sx);
                    int y0 = (int)Math.Floor(sy);
                    double fx = sx - x0;
                    double fy = sy - y0;
                    int x1 = Math.Clamp(x0 + 1, 0, width - 1);
                    int y1 = Math.Clamp(y0 + 1, 0, height - 1);
                    x0 = Math.Clamp(x0, 0, width - 1);
                    y0 = Math.Clamp(y0, 0, height - 1);
                    int i00 = (y0 * width + x0) * 3;
                    int i10 = (y0 * width + x1) * 3;
                    int i01 = (y1 * width + x0) * 3;
                    int i11 = (y1 * width + x1) * 3;
                    int o = (y * width + x) * 3;
                    for (int c = 0; c < 3; c++)
                    {
                        double top = src[i00 + c] * (1 - fx) + src[i10 + c] * fx;
                        double bottom = src[i01 + c] * (1 - fx) + src[i11 + c] * fx;
                        dst[o + c] = (float)(top * (1 - fy) + bottom * fy);
                    }
                }
            }
            return dst;
        }

        internal static float[] ApplyGain(float[] src, double gain)
        {
            var dst = new float[src.Length];
            for (int i = 0; i < src.Length; i++) dst[i] = (float)(src[i] * gain);
            return dst;
        }

        internal static double ShoulderGain(double y, double start, double end, double k)
        {
            double s = Math.Clamp((y - start) / (end - start), 0.0, 1.0);
            return 1.0 + k * s * s;
        }

        /// <summary>A scene-referred highlight gain: each pixel's RGB is
        /// scaled by a gain that rises with its scene luminance, so hue is
        /// preserved and the action happens before the finish.</summary>
        internal static void ApplyShoulderInPlace(float[] buffer, double start, double end, double k)
        {
            for (int i = 0; i < buffer.Length; i += 3)
            {
                double y = 0.2627 * buffer[i] + 0.6780 * buffer[i + 1] + 0.0593 * buffer[i + 2];
                double g = ShoulderGain(y, start, end, k);
                buffer[i] = (float)(buffer[i] * g);
                buffer[i + 1] = (float)(buffer[i + 1] * g);
                buffer[i + 2] = (float)(buffer[i + 2] * g);
            }
        }

        internal static ImageMetrics.Lab LabFromSrgbFloat(float r, float g, float b)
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

        // ---- registration and sampling --------------------------------

        internal readonly record struct Registration(
            double ScaleX, double ScaleY, double ShiftX, double ShiftY, double Ncc);

        /// <summary>
        /// Estimates the scale and shift that map the render onto the JPEG
        /// grid by normalized cross-correlation of a blurred luma pyramid,
        /// coarse then fine. It models the camera's slight crop and lens
        /// auto-scale, not the lens's own distortion.
        /// </summary>
        internal static Registration EstimateRegistration(
            byte[] render, byte[] jpeg, int width, int height, int coarseEdge = 240)
        {
            var (rw, rh) = ScaleTo(width, height, coarseEdge);
            byte[] r = ResizeBgra(render, width, height, rw, rh);
            byte[] j = ResizeBgra(jpeg, width, height, rw, rh);
            float[] lr = Blur(Luma(r, rw, rh), rw, rh);
            float[] lj = Blur(Luma(j, rw, rh), rw, rh);

            double bestScale = 1, bestDx = 0, bestDy = 0, best = double.NegativeInfinity;
            for (double s = 0.94; s <= 1.061; s += 0.01)
            {
                for (int dy = -10; dy <= 10; dy += 2)
                for (int dx = -10; dx <= 10; dx += 2)
                {
                    double ncc = NccSampled(lr, lj, rw, rh, s, dx, dy);
                    if (ncc > best)
                    {
                        best = ncc;
                        bestScale = s;
                        bestDx = dx;
                        bestDy = dy;
                    }
                }
            }
            for (double s = bestScale - 0.008; s <= bestScale + 0.0081; s += 0.002)
            {
                for (int dy = (int)bestDy - 1; dy <= (int)bestDy + 1; dy++)
                for (int dx = (int)bestDx - 1; dx <= (int)bestDx + 1; dx++)
                {
                    double ncc = NccSampled(lr, lj, rw, rh, s, dx, dy);
                    if (ncc > best)
                    {
                        best = ncc;
                        bestScale = s;
                        bestDx = dx;
                        bestDy = dy;
                    }
                }
            }
            // Coarse pixels back to the full grid.
            double k = width / (double)rw;
            return new Registration(bestScale, bestScale, bestDx * k, bestDy * k, best);
        }

        private static float[] Luma(byte[] bgra, int width, int height)
        {
            var l = new float[width * height];
            for (int p = 0; p < width * height; p++)
            {
                int i = p * 4;
                l[p] = (float)(0.2126 * bgra[i + 2] + 0.7152 * bgra[i + 1] + 0.0722 * bgra[i]);
            }
            return l;
        }

        private static float[] Blur(float[] src, int width, int height)
        {
            var dst = new float[src.Length];
            for (int y = 1; y < height - 1; y++)
            for (int x = 1; x < width - 1; x++)
            {
                double sum = 0;
                for (int yy = -1; yy <= 1; yy++)
                for (int xx = -1; xx <= 1; xx++)
                {
                    sum += src[(y + yy) * width + x + xx];
                }
                dst[y * width + x] = (float)(sum / 9.0);
            }
            return dst;
        }

        private static double NccSampled(
            float[] render, float[] jpeg, int width, int height,
            double scale, int dx, int dy)
        {
            double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
            int n = 0;
            int margin = width / 8;
            for (int y = margin; y < height - margin; y += 2)
            for (int x = margin; x < width - margin; x += 2)
            {
                int sx = (int)Math.Round((x - width * 0.5) / scale + width * 0.5 + dx);
                int sy = (int)Math.Round((y - height * 0.5) / scale + height * 0.5 + dy);
                if (sx < 0 || sy < 0 || sx >= width || sy >= height) continue;
                double a = render[sy * width + sx];
                double b = jpeg[y * width + x];
                sa += a; sb += b; saa += a * a; sbb += b * b; sab += a * b; n++;
            }
            if (n < 100) return double.NegativeInfinity;
            double cov = sab - sa * sb / n;
            double va = saa - sa * sa / n;
            double vb = sbb - sb * sb / n;
            return cov / Math.Sqrt(Math.Max(1e-9, va * vb));
        }

        /// <summary>Pixel indices in the JPEG grid whose render sample is
        /// inside the mask: central region, far from a high JPEG gradient,
        /// unclipped, and inside the linear gamut.</summary>
        internal static int[] BuildMask(
            byte[] jpeg, float[] linear, int width, int height,
            double borderFraction = 0.15, int stride = 1,
            float gradientLimit = 6f, float clipHigh = 0.94f)
        {
            int marginX = (int)(width * borderFraction);
            int marginY = (int)(height * borderFraction);
            var grad = GradientMagnitude(jpeg, width, height);
            var list = new List<int>((width * height) / (stride * stride) / 4 + 16);
            for (int y = marginY; y < height - marginY; y += stride)
            for (int x = marginX; x < width - marginX; x += stride)
            {
                int p = y * width + x;
                int i = p * 4;
                int max = Math.Max(jpeg[i], Math.Max(jpeg[i + 1], jpeg[i + 2]));
                int min = Math.Min(jpeg[i], Math.Min(jpeg[i + 1], jpeg[i + 2]));
                if (max > (int)(clipHigh * 255) || max < 6) continue;
                if (grad[p] > gradientLimit) continue;
                int l = p * 3;
                float r = linear[l], g = linear[l + 1], b = linear[l + 2];
                if (r < 0 || g < 0 || b < 0 || r > 1.5f || g > 1.5f || b > 1.5f) continue;
                list.Add(p);
            }
            return list.ToArray();
        }

        internal static float[] GradientMagnitude(byte[] bgra, int width, int height)
        {
            var luma = Luma(bgra, width, height);
            var grad = new float[width * height];
            for (int y = 1; y < height - 1; y++)
            for (int x = 1; x < width - 1; x++)
            {
                int p = y * width + x;
                double gx = luma[p + 1] - luma[p - 1];
                double gy = luma[p + width] - luma[p - width];
                grad[p] = (float)Math.Sqrt(gx * gx + gy * gy);
            }
            return grad;
        }

        /// <summary>Every stride-th pixel of a central window, with no
        /// colour, gradient or clipping exclusion: the S17 central mask,
        /// kept for comparability with earlier steps.</summary>
        internal static int[] BuildCentralMask(
            int width, int height, double marginFraction, int stride)
        {
            int mx = (int)(width * marginFraction);
            int my = (int)(height * marginFraction);
            var list = new List<int>((width * height) / (stride * stride));
            for (int y = my; y < height - my; y += stride)
            for (int x = mx; x < width - mx; x += stride)
            {
                list.Add(y * width + x);
            }
            return list.ToArray();
        }

        /// <summary>Box-blurs BGRA by an odd radius, reducing sharpening
        /// and NR differences between the render and the camera JPEG.</summary>
        internal static byte[] BlurBgra(byte[] src, int width, int height, int radius)
        {
            if (radius <= 0) return (byte[])src.Clone();
            var horizontal = new byte[src.Length];
            var dst = new byte[src.Length];
            int r = radius;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int sr = 0, sg = 0, sb = 0, n = 0;
                for (int k = -r; k <= r; k++)
                {
                    int xx = Math.Clamp(x + k, 0, width - 1);
                    int i = (y * width + xx) * 4;
                    sb += src[i]; sg += src[i + 1]; sr += src[i + 2]; n++;
                }
                int o = (y * width + x) * 4;
                horizontal[o] = (byte)(sb / n);
                horizontal[o + 1] = (byte)(sg / n);
                horizontal[o + 2] = (byte)(sr / n);
                horizontal[o + 3] = 255;
            }
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int sr = 0, sg = 0, sb = 0, n = 0;
                for (int k = -r; k <= r; k++)
                {
                    int yy = Math.Clamp(y + k, 0, height - 1);
                    int i = (yy * width + x) * 4;
                    sb += horizontal[i]; sg += horizontal[i + 1]; sr += horizontal[i + 2]; n++;
                }
                int o = (y * width + x) * 4;
                dst[o] = (byte)(sb / n);
                dst[o + 1] = (byte)(sg / n);
                dst[o + 2] = (byte)(sr / n);
                dst[o + 3] = 255;
            }
            return dst;
        }

        // ---- metrics ---------------------------------------------------

        internal sealed record HeldOut(
            int Count, double DeltaEMean, double DeltaEP95, double HueMean,
            double NeutralMean, double ChromaticMean);

        internal static HeldOut Measure(
            byte[] render, byte[] jpeg, int[] pixels)
        {
            double sum = 0, hue = 0, neutral = 0, chroma = 0;
            int hn = 0, nn = 0, nc = 0;
            var values = new double[pixels.Length];
            for (int k = 0; k < pixels.Length; k++)
            {
                int i = pixels[k] * 4;
                var a = ImageMetrics.ToLab(render[i + 2], render[i + 1], render[i]);
                var b = ImageMetrics.ToLab(jpeg[i + 2], jpeg[i + 1], jpeg[i]);
                double de = ImageMetrics.DeltaE(a, b);
                values[k] = de;
                sum += de;
                double ca = Math.Sqrt(a.A * a.A + a.B * a.B);
                double cb = Math.Sqrt(b.A * b.A + b.B * b.B);
                if (ca > 5 && cb > 5)
                {
                    double ha = Math.Atan2(a.B, a.A);
                    double hb = Math.Atan2(b.B, b.A);
                    double d = Math.Abs(hb - ha);
                    if (d > Math.PI) d = 2 * Math.PI - d;
                    hue += d * 180 / Math.PI;
                    hn++;
                }
                if (cb < 8) { neutral += de; nn++; }
                else { chroma += de; nc++; }
            }
            Array.Sort(values);
            return new HeldOut(
                pixels.Length,
                pixels.Length == 0 ? 0 : sum / pixels.Length,
                Quantile(values, 0.95),
                hn == 0 ? 0 : hue / hn,
                nn == 0 ? 0 : neutral / nn,
                nc == 0 ? 0 : chroma / nc);
        }

        internal static double Quantile(double[] sorted, double q)
        {
            if (sorted.Length == 0) return 0;
            int index = (int)Math.Round(q * (sorted.Length - 1));
            return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
        }

        /// <summary>Block bootstrap of the mean ΔE on the held-out pixels.
        /// Blocks follow the image grid so spatial correlation is not
        /// treated as independent; frame-level uncertainty is not covered
        /// because the sample set is too small for it.</summary>
        internal static (double Low, double High) BootstrapMean(
            byte[] render, byte[] jpeg, int width, int[] pixels, int block = 16, int draws = 200)
        {
            var de = new double[pixels.Length];
            for (int k = 0; k < pixels.Length; k++)
            {
                int i = pixels[k] * 4;
                de[k] = ImageMetrics.DeltaE(
                    ImageMetrics.ToLab(render[i + 2], render[i + 1], render[i]),
                    ImageMetrics.ToLab(jpeg[i + 2], jpeg[i + 1], jpeg[i]));
            }
            var blockMeans = new Dictionary<int, List<double>>();
            for (int k = 0; k < pixels.Length; k++)
            {
                int p = pixels[k];
                int bx = (p % width) / block;
                int by = (p / width) / block;
                int key = bx * 100003 + by;
                if (!blockMeans.TryGetValue(key, out var list))
                {
                    blockMeans[key] = list = new List<double>();
                }
                list.Add(de[k]);
            }
            var keys = blockMeans.Keys.ToArray();
            var means = keys.Select(k => blockMeans[k].Average()).ToArray();
            var sizes = keys.Select(k => blockMeans[k].Count).ToArray();
            var rng = new Random(12345);
            var drawsOut = new double[draws];
            for (int d = 0; d < draws; d++)
            {
                double sum = 0;
                long count = 0;
                for (int b = 0; b < keys.Length; b++)
                {
                    int pick = rng.Next(keys.Length);
                    sum += means[pick] * sizes[pick];
                    count += sizes[pick];
                }
                drawsOut[d] = sum / Math.Max(1, count);
            }
            Array.Sort(drawsOut);
            return (Quantile(drawsOut, 0.025), Quantile(drawsOut, 0.975));
        }

        /// <summary>Block bootstrap of the paired mean ΔE difference between a
/// candidate and a baseline render against the same JPEG. Blocks follow
/// the image grid; frame-level uncertainty is not covered.</summary>
        internal static (double Low, double High) BootstrapDifference(
            byte[] candidate, byte[] baseline, byte[] jpeg, int width, int[] pixels,
            int block = 16, int draws = 200)
        {
            var diff = new double[pixels.Length];
            for (int k = 0; k < pixels.Length; k++)
            {
                int i = pixels[k] * 4;
                var j = ImageMetrics.ToLab(jpeg[i + 2], jpeg[i + 1], jpeg[i]);
                var c = ImageMetrics.ToLab(candidate[i + 2], candidate[i + 1], candidate[i]);
                var b = ImageMetrics.ToLab(baseline[i + 2], baseline[i + 1], baseline[i]);
                diff[k] = ImageMetrics.DeltaE(c, j) - ImageMetrics.DeltaE(b, j);
            }
            var blockMeans = new Dictionary<int, List<double>>();
            for (int k = 0; k < pixels.Length; k++)
            {
                int p = pixels[k];
                int key = ((p % width) / block) * 100003 + (p / width) / block;
                if (!blockMeans.TryGetValue(key, out var list))
                {
                    blockMeans[key] = list = new List<double>();
                }
                list.Add(diff[k]);
            }
            var means = blockMeans.Values.Select(v => v.Average()).ToArray();
            var sizes = blockMeans.Values.Select(v => v.Count).ToArray();
            var rng = new Random(54321);
            var output = new double[draws];
            for (int d = 0; d < draws; d++)
            {
                double sum = 0;
                long count = 0;
                for (int b = 0; b < means.Length; b++)
                {
                    int pick = rng.Next(means.Length);
                    sum += means[pick] * sizes[pick];
                    count += sizes[pick];
                }
                output[d] = sum / Math.Max(1, count);
            }
            Array.Sort(output);
            return (Quantile(output, 0.025), Quantile(output, 0.975));
        }

        internal static void Require(bool condition, byte[]? error)
        {
            if (condition) return;
            throw new InvalidOperationException(
                error == null ? "native call failed" : GreyCardNative.ErrorText(error));
        }

        internal static void Require(bool condition, string? error)
        {
            if (!condition) throw new InvalidOperationException(error ?? "native call failed");
        }

        // ---- EXIF helpers ----------------------------------------------

        internal static string? TryReadJpegIfd0Ascii(string path, ushort tag)
        {
            try
            {
                byte[] data = File.ReadAllBytes(path);
                int tiff = FindTiff(data);
                if (tiff < 0) return null;
                bool little = data[tiff] == (byte)'I';
                uint ifd0 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(tiff + 4, 4));
                return ReadAsciiEntry(data, tiff, ifd0, little, tag);
            }
            catch
            {
                return null;
            }
        }

        private static string? TryReadMakerNoteString(byte[] jpeg, ushort wanted)
        {
            // The model tag lives in IFD0 of the embedded JPEG, not the
            // maker note; go through the TIFF base directly.
            int tiff = FindTiff(jpeg);
            if (tiff < 0) return null;
            bool little = jpeg[tiff] == (byte)'I';
            uint ifd0 = BinaryPrimitives.ReadUInt32LittleEndian(jpeg.AsSpan(tiff + 4, 4));
            return ReadAsciiEntry(jpeg, tiff, ifd0, little, wanted);
        }

        private static int FindTiff(byte[] data)
        {
            for (int i = 0; i + 8 < data.Length; i++)
            {
                if (data[i] == (byte)'I' && data[i + 1] == (byte)'I' && data[i + 2] == 0x2A && data[i + 3] == 0) return i;
                if (data[i] == (byte)'M' && data[i + 1] == (byte)'M' && data[i + 2] == 0 && data[i + 3] == 0x2A) return i;
            }
            return -1;
        }

        private static string? ReadAsciiEntry(
            byte[] data, int tiffBase, uint ifdOffset, bool little, ushort wanted)
        {
            long entry = tiffBase + (long)ifdOffset;
            if (entry + 2 > data.Length) return null;
            ushort count = little
                ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)entry, 2))
                : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)entry, 2));
            long first = entry + 2;
            for (int i = 0; i < count; i++)
            {
                int o = (int)first + i * 12;
                if (o + 12 > data.Length) return null;
                ushort tag = little
                    ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o, 2))
                    : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(o, 2));
                if (tag != wanted) continue;
                ushort type = little
                    ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o + 2, 2))
                    : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(o + 2, 2));
                if (type != 2) return null;
                uint len = little
                    ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(o + 4, 4))
                    : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(o + 4, 4));
                uint value = little
                    ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(o + 8, 4))
                    : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(o + 8, 4));
                int start = len <= 4 ? o + 8 : checked(tiffBase + (int)value);
                if (start < 0 || start + len > data.Length) return null;
                return Encoding.ASCII.GetString(data, start, (int)len).TrimEnd('\0').Trim();
            }
            return null;
        }
    }
}