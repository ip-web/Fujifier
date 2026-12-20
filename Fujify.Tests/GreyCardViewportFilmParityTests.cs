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
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S48 Stage 1: the linear-light film effects drawn in the GPU viewport's
    /// pass A. A neutral plan (including one the C# mapper calls non-neutral
    /// because its shaping fields moved, but whose amounts are all zero)
    /// must leave the frame bit for bit and hold no glow memory; a
    /// region-limited render must equal the same view drawn from the whole
    /// source with a mask near every ROI edge; the GPU film must match the
    /// CPU finish within the parity tolerance; two overlapping ROI renders at
    /// different pans must agree exactly where they overlap; and
    /// <c>gc_viewport_memory</c> must charge the glow planes while the film
    /// acts and let them go at neutral. The FFI exports no film dispatch
    /// counter, so the native draw/allocation counters are the vendored
    /// crate's unit tests; everything here is what the C ABI exposes.
    /// </summary>
    [Trait("Category", "Slow")]
    public class GreyCardViewportFilmParityTests : IClassFixture<GcAfterClassFixture>
    {
        /// <summary>The parity gate for GPU against the CPU finish: the
        /// documented tolerance of the linear film port (the CPU oracle is
        /// exact, the GPU differs by f16 storage and f32 accumulation).</summary>
        private const int ParityMaxCodes = 2;
        private const double ParityMeanCodes = 0.5;

        private readonly ITestOutputHelper _output;

        public GreyCardViewportFilmParityTests(ITestOutputHelper output) => _output = output;

        /// <summary>Guards the native library and a two-pass viewport adapter:
        /// the film stage lives in pass A and its planes are Rgba16Float, so
        /// the intermediate and the glow need f16 renderability and
        /// filtering.</summary>
        private bool AdapterReady()
        {
            if (!TestRequirements.Native(
                _output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError))
            {
                return false;
            }
            GreyCardNative.GreyCardViewportAdapter? adapter =
                GreyCardNative.QueryViewportAdapter();
            return adapter != null && TestRequirements.Gpu(
                _output, "two-pass viewport adapter with 16-bit float render and filter",
                adapter.Present && adapter.ShaderCompiled &&
                adapter.Float16Renderable && adapter.Float16Filterable);
        }

        // ---- edits -----------------------------------------------------

        private static RawEditParameters BaseEdit() => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            LutStrength = 0f
        };

        private static RawEditParameters HalationEdit()
        {
            var edit = BaseEdit();
            edit.Film.HalationAmount = 100f;
            edit.Film.HalationThreshold = 30f;
            edit.Film.HalationRadius = 100f;
            edit.Film.HalationTint = 20f;
            edit.Film.HalationCore = 30f;
            return edit;
        }

        private static RawEditParameters DiffusionEdit()
        {
            var edit = BaseEdit();
            edit.Film.DiffusionAmount = 100f;
            edit.Film.DiffusionThreshold = 30f;
            edit.Film.DiffusionRadius = 100f;
            edit.Film.DiffusionRolloff = 40f;
            edit.Film.DiffusionMidLift = 30f;
            return edit;
        }

        private static RawEditParameters BothEdit()
        {
            var edit = HalationEdit();
            edit.Film.DiffusionAmount = 100f;
            edit.Film.DiffusionThreshold = 30f;
            edit.Film.DiffusionRadius = 100f;
            edit.Film.DiffusionRolloff = 40f;
            edit.Film.DiffusionMidLift = 30f;
            return edit;
        }

        private static RawEditParameters WbEdit()
        {
            var edit = BaseEdit();
            edit.Film.WbAmount = 100f;
            edit.Film.WbShadow = 80f;
            edit.Film.WbHighlight = -60f;
            return edit;
        }

        // ---- the synthetic picture ------------------------------------

        /// <summary>A smooth gradient with bright spots: the film mask has a
        /// highlight to seed from and the rest of the picture is not flat,
        /// so a shifted or missing glow shows as a code difference.</summary>
        private static float[] Scene(int width, int height, params (int X, int Y, float Gain)[] spots)
        {
            var data = new float[width * height * 3];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float u = (x + 0.5f) / width;
                    float v = (y + 0.5f) / height;
                    float r = 0.02f + 0.10f * u + 0.05f * v;
                    float g = 0.03f + 0.12f * v;
                    float b = 0.02f + 0.08f * (1f - u) * (1f - v);
                    foreach (var spot in spots)
                    {
                        float dx = x - spot.X;
                        float dy = y - spot.Y;
                        float k = MathF.Max(1f - MathF.Sqrt(dx * dx + dy * dy) / 6f, 0f) * spot.Gain;
                        r += k * 0.9f;
                        g += k * 0.8f;
                        b += k * 0.6f;
                    }
                    int i = (y * width + x) * 3;
                    data[i] = r;
                    data[i + 1] = g;
                    data[i + 2] = b;
                }
            }
            return data;
        }

        /// <summary>The GPU source is held in half floats: the CPU oracle is
        /// handed the same rounding so the two implementations are what is
        /// compared.</summary>
        private static float[] HalfRounded(float[] data)
        {
            var rounded = new float[data.Length];
            for (int i = 0; i < data.Length; i++)
            {
                rounded[i] = (float)(Half)data[i];
            }
            return rounded;
        }

        // ---- the viewport ABI ------------------------------------------

        private static int SetEdit(IntPtr engine, RawEditParameters edit, float frameAspect)
        {
            string json = GreyCardEditMapper.ToJson(
                edit, baseLiftEv: 0f, frameAspect: frameAspect);
            byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
            byte[] error = new byte[2048];
            return GreyCardNative.gc_edit_set_json(
                engine, jsonBytes, (UIntPtr)jsonBytes.Length, error, (UIntPtr)error.Length);
        }

        private static IntPtr CreateViewport(IntPtr engine, uint mode)
        {
            byte[] error = new byte[2048];
            var create = new GreyCardNative.GcViewportCreate
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCreate>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Mode = mode
            };
            int code = GreyCardNative.gc_viewport_create(
                engine, ref create, out IntPtr viewport, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
            Assert.NotEqual(IntPtr.Zero, viewport);
            return viewport;
        }

        private static void UploadSource(IntPtr viewport, float[] rgb, int width, int height)
        {
            byte[] error = new byte[2048];
            var source = new GreyCardNative.GcViewportSource
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportSource>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = (uint)width,
                Height = (uint)height,
                Role = 0
            };
            var pin = GCHandle.Alloc(rgb, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_viewport_set_source(
                    viewport, ref source, pin.AddrOfPinnedObject(),
                    (UIntPtr)(rgb.Length * sizeof(float)), error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
            }
            finally
            {
                pin.Free();
            }
        }

        private static void SetView(
            IntPtr viewport, int targetWidth, int targetHeight,
            float zoom, float centerX, float centerY, uint flags = 0)
        {
            byte[] error = new byte[2048];
            var view = new GreyCardNative.GcViewportView
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportView>(),
                AbiVersion = GreyCardNative.AbiVersion,
                TargetWidth = (uint)targetWidth,
                TargetHeight = (uint)targetHeight,
                Zoom = zoom,
                CenterX = centerX,
                CenterY = centerY,
                Flags = flags
            };
            int code = GreyCardNative.gc_viewport_set_view(
                viewport, ref view, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
        }

        private static byte[] Render(IntPtr viewport, IntPtr engine, int targetWidth, int targetHeight)
        {
            byte[] error = new byte[2048];
            var info = new GreyCardNative.GcViewportInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            var pixels = new byte[targetWidth * targetHeight * 4];
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_viewport_render(
                    viewport, engine, pin.AddrOfPinnedObject(), (UIntPtr)pixels.Length,
                    ref info, error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
                Assert.Equal((ulong)pixels.Length, info.RequiredSize);
                Assert.Equal(GreyCardNative.ViewportPixelFormatBgra8, info.Format);
            }
            finally
            {
                pin.Free();
            }
            return pixels;
        }

        private static GreyCardNative.GcViewportMemory Memory(IntPtr viewport)
        {
            var memory = new GreyCardNative.GcViewportMemory
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            Assert.Equal(GreyCardNative.Ok, GreyCardNative.gc_viewport_memory(viewport, ref memory));
            return memory;
        }

        // ---- the CPU finish and the RAW fixture ------------------------

        private static float[] ReadLinear(
            IntPtr engine, GreyCardOpenImage image, int width, int height)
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
            var pixels = new float[width * height * 3];
            byte[] error = new byte[2048];
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_linear(
                    engine, image.Handle, ref desc, pin.AddrOfPinnedObject(),
                    (UIntPtr)(pixels.Length * sizeof(float)), ref info, error,
                    (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
                Assert.Equal((uint)width, info.Width);
                Assert.Equal((uint)height, info.Height);
            }
            finally
            {
                pin.Free();
            }
            return pixels;
        }

        private static byte[] RenderCpu(
            IntPtr engine, GreyCardOpenImage image, int width, int height)
        {
            var desc = new GreyCardNative.GcPreviewDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcPreviewDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                TargetWidth = (uint)width,
                TargetHeight = (uint)height,
                Format = 1
            };
            var info = new GreyCardNative.GcPreviewInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcPreviewInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            var bgra = new byte[width * height * 4];
            byte[] error = new byte[2048];
            var pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_preview(
                    engine, image.Handle, ref desc, pin.AddrOfPinnedObject(),
                    (UIntPtr)bgra.Length, ref info, error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
            }
            finally
            {
                pin.Free();
            }
            return bgra;
        }

        /// <summary>The CPU finish on a linear working picture, in f32 rgb
        /// display values: the oracle the GPU pass A is compared to.</summary>
        private static float[] DebugFinish(IntPtr engine, float[] source, int width, int height)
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
            var dst = new float[width * height * 3];
            byte[] error = new byte[2048];
            var sourcePin = GCHandle.Alloc(source, GCHandleType.Pinned);
            var dstPin = GCHandle.Alloc(dst, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_finish(
                    engine, ref desc, sourcePin.AddrOfPinnedObject(),
                    (UIntPtr)(source.Length * sizeof(float)),
                    dstPin.AddrOfPinnedObject(), (UIntPtr)(dst.Length * sizeof(float)),
                    ref info, error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
                Assert.Equal((uint)width, info.Width);
                Assert.Equal((uint)height, info.Height);
            }
            finally
            {
                sourcePin.Free();
                dstPin.Free();
            }
            return dst;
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

        // ---- comparisons ----------------------------------------------

        /// <summary>The worst channel difference, its mean, and how many
        /// channel samples are more than two codes off, over the rgb channels
        /// of two BGRA frames.</summary>
        private static (int Max, double Mean, int Above2) Worst(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            int max = 0;
            int above2 = 0;
            long sum = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                for (int k = 0; k < 3; k++)
                {
                    int diff = Math.Abs(a[i + k] - b[i + k]);
                    max = Math.Max(max, diff);
                    if (diff > 2) above2++;
                    sum += diff;
                }
            }
            return (max, sum / (a.Length / 4.0 * 3.0), above2);
        }

        /// <summary>The worst channel difference and mean of a window drawn
        /// on its own against the same view drawn into a bigger frame, at the
        /// offset the window sits in it.</summary>
        private static (int Max, double Mean) WorstWindowAt(
            byte[] small, byte[] big, int bigWidth, int offsetX, int offsetY,
            int smallWidth, int smallHeight)
        {
            Assert.Equal(smallWidth * smallHeight * 4, small.Length);
            int max = 0;
            long sum = 0;
            for (int y = 0; y < smallHeight; y++)
            {
                for (int x = 0; x < smallWidth; x++)
                {
                    int si = (y * smallWidth + x) * 4;
                    int bi = ((y + offsetY) * bigWidth + x + offsetX) * 4;
                    for (int k = 0; k < 3; k++)
                    {
                        int diff = Math.Abs(small[si + k] - big[bi + k]);
                        max = Math.Max(max, diff);
                        sum += diff;
                    }
                }
            }
            return (max, sum / (smallWidth * (double)smallHeight * 3.0));
        }

        /// <summary>The worst channel difference and mean over the source
        /// rectangle two window renders both cover.</summary>
        private static (int Max, double Mean) WorstOverlap(
            byte[] a, byte[] b, int width, int height,
            int aX, int aY, int bX, int bY)
        {
            int x0 = Math.Max(aX, bX);
            int y0 = Math.Max(aY, bY);
            int x1 = Math.Min(aX + width, bX + width);
            int y1 = Math.Min(aY + height, bY + height);
            Assert.True(x1 > x0 && y1 > y0, "the two windows do not overlap");
            int max = 0;
            long sum = 0;
            long count = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    int ai = ((y - aY) * width + x - aX) * 4;
                    int bi = ((y - bY) * width + x - bX) * 4;
                    for (int k = 0; k < 3; k++)
                    {
                        int diff = Math.Abs(a[ai + k] - b[bi + k]);
                        max = Math.Max(max, diff);
                        sum += diff;
                        count++;
                    }
                }
            }
            return (max, sum / (double)count);
        }

        /// <summary>The CPU finish's f32 rgb display values against a BGRA
        /// GPU frame, both rounded to 8 bits, with the worst channel
        /// difference, its mean and the samples more than two codes off.</summary>
        private static (int Max, double Mean, int Above2) WorstAgainstFinish(
            float[] cpuRgb, byte[] gpuBgra, int width, int height, int margin = 0)
        {
            Assert.Equal(width * height * 3, cpuRgb.Length);
            Assert.Equal(width * height * 4, gpuBgra.Length);
            int max = 0;
            int above2 = 0;
            long sum = 0;
            long count = 0;
            for (int y = margin; y < height - margin; y++)
            {
                for (int x = margin; x < width - margin; x++)
                {
                    int i = y * width + x;
                    for (int k = 0; k < 3; k++)
                    {
                        int cpu = (int)(Math.Clamp(cpuRgb[i * 3 + k], 0f, 1f) * 255f + 0.5f);
                        // The frame is BGRA, the finish RGB: same channel of
                        // the picture.
                        int gpu = gpuBgra[i * 4 + (k == 0 ? 2 : k == 1 ? 1 : 0)];
                        int diff = Math.Abs(cpu - gpu);
                        max = Math.Max(max, diff);
                        if (diff > 2) above2++;
                        sum += diff;
                        count++;
                    }
                }
            }
            return (max, sum / (double)count, above2);
        }

        /// <summary>The worst few channel samples of the finish comparison,
        /// as text: where they are and what each side read, so a case over
        /// the tolerance reports its exact numbers.</summary>
        private static string WorstSpotsAgainstFinish(
            float[] cpuRgb, byte[] gpuBgra, int width, int height, int limit)
        {
            var spots = new List<(int Diff, int X, int Y, int K, int Cpu, int Gpu)>();
            for (int i = 0; i < width * height; i++)
            {
                for (int k = 0; k < 3; k++)
                {
                    int cpu = (int)(Math.Clamp(cpuRgb[i * 3 + k], 0f, 1f) * 255f + 0.5f);
                    int gpu = gpuBgra[i * 4 + (k == 0 ? 2 : k == 1 ? 1 : 0)];
                    int diff = Math.Abs(cpu - gpu);
                    if (diff > 2)
                    {
                        spots.Add((diff, i % width, i / width, k, cpu, gpu));
                    }
                }
            }
            spots.Sort((a, b) => b.Diff.CompareTo(a.Diff));
            var text = new StringBuilder();
            for (int i = 0; i < Math.Min(limit, spots.Count); i++)
            {
                var s = spots[i];
                if (i > 0) text.Append("; ");
                text.Append('(').Append(s.X).Append(',').Append(s.Y).Append(") ch")
                    .Append(s.K).Append(" cpu ").Append(s.Cpu).Append(" gpu ").Append(s.Gpu)
                    .Append(" d").Append(s.Diff);
            }
            return text.ToString();
        }

        /// <summary>The worst 8-bit channel difference between two f32 rgb
        /// display finishes.</summary>
        private static int MaxFinishCode(float[] a, float[] b)
        {
            Assert.Equal(a.Length, b.Length);
            int max = 0;
            for (int i = 0; i < a.Length; i++)
            {
                int ca = (int)(Math.Clamp(a[i], 0f, 1f) * 255f + 0.5f);
                int cb = (int)(Math.Clamp(b[i], 0f, 1f) * 255f + 0.5f);
                max = Math.Max(max, Math.Abs(ca - cb));
            }
            return max;
        }

        private static int Origin(float center, int size) =>
            (int)MathF.Floor(center - size / 2f);

        // ---- the tests -------------------------------------------------

        /// <summary>
        /// Neutral bypass: a film with every amount at zero - even with every
        /// shaping field moved, which the C# neutral test calls non-neutral
        /// and the native plan calls neutral - draws nothing, holds no glow
        /// memory, and leaves the frame byte for byte. An acting film then
        /// changes the frame and holds memory; back at neutral the planes are
        /// let go and the plain frame returns.
        /// </summary>
        [Fact]
        public async Task TheNeutralFilm_ShouldDrawNothingHoldNoMemoryAndLeaveTheFrameIdentical()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 320, h = 240;
            float[] source = HalfRounded(Scene(w, h, (120, 90, 1f), (240, 160, 0.8f)));
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                UploadSource(viewport, source, w, h);
                SetView(viewport, w, h, 1f, w / 2f, h / 2f);

                var plain = BaseEdit();
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, plain, (float)w / h));
                byte[] plainFrame = Render(viewport, engine.HandleForTests, w, h);
                GreyCardNative.GcViewportMemory plainMemory = Memory(viewport);
                _output.WriteLine(
                    "neutral: film {0} B of {1} B", plainMemory.FilmBytes, plainMemory.TotalBytes);
                Assert.Equal(0UL, plainMemory.FilmBytes);

                // Every amount zero, every shaping field moved: the mapper
                // writes a film block, the native plan is NEUTRAL.
                var shaped = plain.Clone();
                shaped.Film.HalationThreshold = 90f;
                shaped.Film.HalationRadius = 90f;
                shaped.Film.HalationTint = 200f;
                shaped.Film.HalationCore = 90f;
                shaped.Film.DiffusionThreshold = 10f;
                shaped.Film.DiffusionRadius = 90f;
                shaped.Film.DiffusionRolloff = 90f;
                shaped.Film.DiffusionMidLift = 90f;
                shaped.Film.DiffusionReuseHalation = true;
                shaped.Film.WbShadow = 50f;
                shaped.Film.WbHighlight = -50f;
                Assert.False(shaped.Film.IsNeutral);
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, shaped, (float)w / h));
                byte[] shapedFrame = Render(viewport, engine.HandleForTests, w, h);
                GreyCardNative.GcViewportMemory shapedMemory = Memory(viewport);
                _output.WriteLine(
                    "shaped but zero-amount: film {0} B of {1} B",
                    shapedMemory.FilmBytes, shapedMemory.TotalBytes);
                Assert.Equal(plainFrame, shapedFrame);
                Assert.Equal(0UL, shapedMemory.FilmBytes);
                Assert.Equal(plainMemory.TotalBytes, shapedMemory.TotalBytes);

                var active = plain.Clone();
                active.Film.HalationAmount = 100f;
                active.Film.HalationRadius = 100f;
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, active, (float)w / h));
                byte[] activeFrame = Render(viewport, engine.HandleForTests, w, h);
                GreyCardNative.GcViewportMemory activeMemory = Memory(viewport);
                _output.WriteLine(
                    "acting: film {0} B of {1} B", activeMemory.FilmBytes, activeMemory.TotalBytes);
                Assert.True(Worst(plainFrame, activeFrame).Max > 0, "the acting film changed nothing");
                Assert.True(activeMemory.FilmBytes > 0, "the acting film holds no glow planes");

                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, plain, (float)w / h));
                byte[] backFrame = Render(viewport, engine.HandleForTests, w, h);
                Assert.Equal(0UL, Memory(viewport).FilmBytes);
                Assert.Equal(plainFrame, backFrame);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>
        /// Memory accounting: <c>gc_viewport_memory</c> charges four
        /// Rgba16Float glow planes a half-resolution sample (32 bytes) while
        /// the film acts, includes them in the total, reports none for the
        /// pointwise-only crossover, and reports none again at neutral. The
        /// odd source size proves the half-resolution round-up.
        /// </summary>
        [Fact]
        public async Task TheViewportMemory_ShouldChargeTheFilmGlowAndReleaseItAtNeutral()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 321, h = 241;
            int gw = (w + 1) / 2;
            int gh = (h + 1) / 2;
            float[] source = HalfRounded(Scene(w, h, (100, 80, 1f), (220, 170, 0.8f)));
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                UploadSource(viewport, source, w, h);
                SetView(viewport, w, h, 1f, w / 2f, h / 2f);

                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, BaseEdit(), (float)w / h));
                byte[] neutralFrame = Render(viewport, engine.HandleForTests, w, h);
                GreyCardNative.GcViewportMemory neutral = Memory(viewport);
                Assert.Equal(0UL, neutral.FilmBytes);
                Assert.Equal((uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                    neutral.StructSize);
                Assert.Equal(
                    neutral.SourceBytes + neutral.TargetBytes + neutral.LutBytes +
                    neutral.TransferBytes + neutral.IntermediateBytes,
                    neutral.TotalBytes);

                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, HalationEdit(), (float)w / h));
                byte[] halationFrame = Render(viewport, engine.HandleForTests, w, h);
                GreyCardNative.GcViewportMemory halation = Memory(viewport);
                _output.WriteLine(
                    "halation: film {0} B (expected {1}), total {2} B from {3} B",
                    halation.FilmBytes, 32UL * (ulong)gw * (ulong)gh,
                    halation.TotalBytes, neutral.TotalBytes);
                Assert.Equal(32UL * (ulong)gw * (ulong)gh, halation.FilmBytes);
                Assert.Equal(neutral.TotalBytes + halation.FilmBytes, halation.TotalBytes);
                Assert.True(Worst(neutralFrame, halationFrame).Max > 0);

                // The crossover is pointwise: it changes the frame and holds
                // no glow.
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, WbEdit(), (float)w / h));
                byte[] wbFrame = Render(viewport, engine.HandleForTests, w, h);
                GreyCardNative.GcViewportMemory wb = Memory(viewport);
                _output.WriteLine("crossover only: film {0} B", wb.FilmBytes);
                Assert.Equal(0UL, wb.FilmBytes);
                Assert.True(Worst(neutralFrame, wbFrame).Max > 0);

                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, BaseEdit(), (float)w / h));
                _ = Render(viewport, engine.HandleForTests, w, h);
                Assert.Equal(0UL, Memory(viewport).FilmBytes);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>
        /// ROI parity with the mask near each edge: a window drawn on its own
        /// must equal the same view drawn from the whole source when a bright
        /// highlight - the film mask's seed - sits near the window's left,
        /// right, top and bottom edge, at a corner, and just outside it. The
        /// odd window origin proves the half-resolution grid is the full
        /// frame's, not the region's. Radii are at their maximum.
        /// </summary>
        [Fact]
        public async Task TheRegionLimitedFilm_ShouldEqualTheFullSourceWithTheMaskNearEveryRoiEdge()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 640, h = 480;
            const int ww = 320, wh = 240;
            const int cx = 321, cy = 241; // odd origin: 161, 121
            int ox = Origin(cx, ww);
            int oy = Origin(cy, wh);
            var cases = new (string Name, int SpotX, int SpotY)[]
            {
                ("left edge", ox + 6, cy),
                ("right edge", ox + ww - 7, cy),
                ("top edge", cx, oy + 6),
                ("bottom edge", cx, oy + wh - 7),
                ("top-left corner", ox + 6, oy + 6),
                ("just outside left", ox - 4, cy),
                ("just outside bottom-right", ox + ww + 3, oy + wh + 3),
            };
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                int bigW = 2 * (int)MathF.Ceiling(MathF.Max(cx, w - cx)) + 2;
                int bigH = 2 * (int)MathF.Ceiling(MathF.Max(cy, h - cy)) + 2;
                foreach (var c in cases)
                {
                    // A new source invalidates the pass A region cache, so the
                    // window is drawn region-limited for every case (an
                    // earlier case's whole-source glow would otherwise serve
                    // it).
                    UploadSource(viewport, HalfRounded(Scene(w, h, (c.SpotX, c.SpotY, 1f))), w, h);
                    Assert.Equal(GreyCardNative.Ok,
                        SetEdit(engine.HandleForTests, BothEdit(), (float)w / h));

                    SetView(viewport, ww, wh, 1f, cx, cy);
                    byte[] window = Render(viewport, engine.HandleForTests, ww, wh);
                    // The film really acts in this case: the comparison below
                    // is not two identical no-film frames.
                    Assert.True(Memory(viewport).FilmBytes > 0,
                        $"{c.Name}: the film stage holds no glow");
                    SetView(viewport, bigW, bigH, 1f, cx, cy);
                    byte[] full = Render(viewport, engine.HandleForTests, bigW, bigH);

                    var worst = WorstWindowAt(
                        window, full, bigW, (bigW - ww) / 2, (bigH - wh) / 2, ww, wh);
                    _output.WriteLine(
                        "{0}: region-limited vs full source max {1} codes, mean {2:F4}",
                        c.Name, worst.Max, worst.Mean);
                    Assert.True(worst.Max <= ParityMaxCodes,
                        $"{c.Name}: the region differs from the full source by {worst.Max} codes");
                    Assert.True(worst.Mean <= ParityMeanCodes,
                        $"{c.Name}: the region differs by a mean {worst.Mean:F4} codes");
                }
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>
        /// GPU against the CPU finish: the same acting film edit on a
        /// synthetic picture and on the committed RAW sample's developed
        /// picture, both rounded to the half floats the GPU holds and handed
        /// to both paths (<c>gc_debug_finish</c> is the CPU oracle over the
        /// same linear source the viewport uploads), for halation, diffusion,
        /// both and the crossover. Each case must move both paths and stay
        /// within the parity tolerance; a case over it is reported with its
        /// exact numbers and is not loosened. The host's preview path
        /// (<c>gc_preview</c>, which develops in f32) is measured and reported
        /// beside it.
        /// </summary>
        [Fact]
        public async Task TheGpuFilm_ShouldMatchTheCpuFilmFinishWithinTwoCodes()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            var cases = new (string Name, RawEditParameters Edit)[]
            {
                ("halation", HalationEdit()),
                ("diffusion", DiffusionEdit()),
                ("halation+diffusion", BothEdit()),
                ("wb crossover", WbEdit()),
            };
            // A case over the tolerance is recorded and the next one runs:
            // the numbers are reported together and the tolerance is never
            // loosened.
            var overTolerance = new List<string>();
            void Check(string name, (int Max, double Mean, int Above2) worst)
            {
                if (worst.Max > ParityMaxCodes || worst.Mean > ParityMeanCodes)
                {
                    overTolerance.Add(string.Format(
                        "{0}: max {1} codes ({2} samples over 2), mean {3:F4}",
                        name, worst.Max, worst.Above2, worst.Mean));
                }
            }

            // The synthetic corpus: no RAW, the CPU finish on the same source.
            const int w = 256, h = 192;
            float[] synthetic = HalfRounded(Scene(w, h, (80, 60, 1f), (190, 140, 0.8f)));
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                UploadSource(viewport, synthetic, w, h);
                SetView(viewport, w, h, 1f, w / 2f, h / 2f);
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, BaseEdit(), (float)w / h));
                byte[] neutralGpu = Render(viewport, engine.HandleForTests, w, h);
                float[] neutralCpu = DebugFinish(engine.HandleForTests, synthetic, w, h);
                foreach (var c in cases)
                {
                    Assert.Equal(GreyCardNative.Ok,
                        SetEdit(engine.HandleForTests, c.Edit, (float)w / h));
                    float[] cpu = DebugFinish(engine.HandleForTests, synthetic, w, h);
                    byte[] gpu = Render(viewport, engine.HandleForTests, w, h);
                    var worst = WorstAgainstFinish(cpu, gpu, w, h);
                    _output.WriteLine(
                        "synthetic {0}: GPU vs CPU finish max {1} codes ({2} samples over 2), mean {3:F4}",
                        c.Name, worst.Max, worst.Above2, worst.Mean);
                    Assert.True(Worst(neutralGpu, gpu).Max > 0,
                        $"{c.Name}: the GPU film did not change the frame");
                    Assert.True(MaxFinishCode(neutralCpu, cpu) > 0,
                        $"{c.Name}: the CPU film did not change the frame");
                    Check("synthetic " + c.Name, worst);
                }
                Assert.True(overTolerance.Count == 0,
                    "synthetic over the parity tolerance: " + string.Join("; ", overTolerance));
                overTolerance.Clear();
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }

            // The committed RAW sample: its developed picture, rounded to the
            // half floats the GPU holds and handed to both paths, so the
            // comparison is the film stage's and not the develop's storage.
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            using IOpenImage opened = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 1600, DecodeFullResolution: false));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            int rw = image.Width;
            int rh = image.Height;
            _output.WriteLine("RAW {0}x{1}", rw, rh);
            Assert.Equal(GreyCardNative.Ok,
                SetEdit(engine.HandleForTests, BaseEdit(), (float)rw / rh));
            float[] rawSource = HalfRounded(
                ReadLinear(engine.HandleForTests, image, rw, rh));
            IntPtr rawViewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                UploadSource(rawViewport, rawSource, rw, rh);
                SetView(rawViewport, rw, rh, 1f, rw / 2f, rh / 2f);
                byte[] neutralGpu = Render(rawViewport, engine.HandleForTests, rw, rh);
                float[] neutralCpu = DebugFinish(
                    engine.HandleForTests, rawSource, rw, rh);
                foreach (var c in cases)
                {
                    Assert.Equal(GreyCardNative.Ok,
                        SetEdit(engine.HandleForTests, c.Edit, (float)rw / rh));
                    float[] cpu = DebugFinish(engine.HandleForTests, rawSource, rw, rh);
                    byte[] gpu = Render(rawViewport, engine.HandleForTests, rw, rh);
                    var worst = WorstAgainstFinish(cpu, gpu, rw, rh);
                    _output.WriteLine(
                        "RAW {0}: GPU vs CPU finish max {1} codes ({2} samples over 2), mean {3:F4}",
                        c.Name, worst.Max, worst.Above2, worst.Mean);
                    if (worst.Above2 > 0)
                    {
                        _output.WriteLine("  over two: {0}",
                            WorstSpotsAgainstFinish(cpu, gpu, rw, rh, 12));
                        var interior = WorstAgainstFinish(cpu, gpu, rw, rh, margin: 2);
                        _output.WriteLine(
                            "  interior (2 px inset): max {0} codes ({1} samples over 2), mean {2:F4}",
                            interior.Max, interior.Above2, interior.Mean);
                    }
                    Assert.True(Worst(neutralGpu, gpu).Max > 0,
                        $"{c.Name}: the GPU film did not change the frame");
                    Assert.True(MaxFinishCode(neutralCpu, cpu) > 0,
                        $"{c.Name}: the CPU film did not change the frame");
                    Check("RAW " + c.Name, worst);
                }

                // The host's preview path is measured too: gc_preview develops
                // in f32 where the GPU source is f16, a difference that
                // predates the film (the existing viewport test documents one
                // code) and that the glow's threshold can amplify at isolated
                // pixels. Reported with its exact numbers, not gated here.
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, BothEdit(), (float)rw / rh));
                byte[] preview = RenderCpu(engine.HandleForTests, image, rw, rh);
                byte[] filmed = Render(rawViewport, engine.HandleForTests, rw, rh);
                var previewWorst = Worst(preview, filmed);
                _output.WriteLine(
                    "RAW preview path (f32 develop against f16 GPU source): " +
                    "max {0} codes ({1} samples over 2), mean {2:F4}",
                    previewWorst.Max, previewWorst.Above2, previewWorst.Mean);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(rawViewport);
            }

            Assert.True(overTolerance.Count == 0,
                "over the parity tolerance: " + string.Join("; ", overTolerance));
        }

        /// <summary>
        /// The picture's edge is where the glow's kernel edge handling
        /// differs: the CPU applies the box twice, clamping every index
        /// between the passes, while the GPU sums the equivalent tent weights
        /// against a clamped index once. The kernels are equal in the
        /// interior but not at the boundary, so a highlight ON the edge is
        /// the case that shows it. The parity tolerance is asserted as it is
        /// everywhere else; the measured numbers are reported, not loosened.
        /// </summary>
        [Fact]
        public async Task TheFilmGlowAtThePictureEdge_ShouldMatchTheCpuFinish()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 256, h = 192;
            // A highlight on the top edge, where the clamped kernel differs
            // most, and one inside so the frame is not an edge alone.
            float[] source = HalfRounded(Scene(w, h, (128, 0, 1f), (80, 60, 0.8f)));
            var cases = new (string Name, RawEditParameters Edit)[]
            {
                ("halation", HalationEdit()),
                ("diffusion", DiffusionEdit()),
                ("halation+diffusion", BothEdit()),
            };
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                UploadSource(viewport, source, w, h);
                SetView(viewport, w, h, 1f, w / 2f, h / 2f);
                var overTolerance = new List<string>();
                foreach (var c in cases)
                {
                    Assert.Equal(GreyCardNative.Ok,
                        SetEdit(engine.HandleForTests, c.Edit, (float)w / h));
                    float[] cpu = DebugFinish(engine.HandleForTests, source, w, h);
                    byte[] gpu = Render(viewport, engine.HandleForTests, w, h);
                    var worst = WorstAgainstFinish(cpu, gpu, w, h);
                    _output.WriteLine(
                        "edge {0}: GPU vs CPU finish max {1} codes ({2} samples over 2), mean {3:F4}",
                        c.Name, worst.Max, worst.Above2, worst.Mean);
                    if (worst.Max > ParityMaxCodes || worst.Mean > ParityMeanCodes)
                    {
                        overTolerance.Add(string.Format(
                            "{0}: max {1} codes ({2} samples over 2), mean {3:F4}",
                            c.Name, worst.Max, worst.Above2, worst.Mean));
                    }
                }
                Assert.True(overTolerance.Count == 0,
                    "the picture's edge over the parity tolerance: " +
                    string.Join("; ", overTolerance));
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>
        /// Pan stability: two overlapping ROI renders at different pans must
        /// agree exactly (zero codes) where they overlap - the glow's grid is
        /// the full frame's, so a pan neither recomputes it at another offset
        /// nor shifts it. The small pan stays in the cached region; the far
        /// one leaves it and redraws the glow, still overlapping.
        /// </summary>
        [Fact]
        public async Task TwoOverlappingRoiRenders_ShouldAgreeExactlyWhereTheyOverlap()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 640, h = 480;
            const int ww = 320, wh = 240;
            const int cx = 321, cy = 241;
            float[] source = HalfRounded(Scene(w, h, (300, 220, 1f), (340, 260, 0.8f)));
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                UploadSource(viewport, source, w, h);
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, BothEdit(), (float)w / h));

                SetView(viewport, ww, wh, 1f, cx, cy);
                byte[] first = Render(viewport, engine.HandleForTests, ww, wh);
                Assert.True(Memory(viewport).FilmBytes > 0,
                    "the film stage holds no glow, the pans compare nothing");

                // 16 px pan: inside the overscan, so the cached glow serves it.
                SetView(viewport, ww, wh, 1f, cx + 16f, cy - 12f);
                byte[] near = Render(viewport, engine.HandleForTests, ww, wh);
                var small = WorstOverlap(
                    first, near, ww, wh, Origin(cx, ww), Origin(cy, wh),
                    Origin(cx + 16f, ww), Origin(cy - 12f, wh));
                _output.WriteLine("small pan overlap: max {0} codes, mean {1:F4}",
                    small.Max, small.Mean);
                Assert.Equal(0, small.Max);

                // 120 px pan: outside the shaded region, so the glow is drawn
                // again at another region origin - and still overlaps.
                SetView(viewport, ww, wh, 1f, cx + 120f, cy);
                byte[] far = Render(viewport, engine.HandleForTests, ww, wh);
                var redrawn = WorstOverlap(
                    first, far, ww, wh, Origin(cx, ww), Origin(cy, wh),
                    Origin(cx + 120f, ww), Origin(cy, wh));
                _output.WriteLine("far pan overlap: max {0} codes, mean {1:F4}",
                    redrawn.Max, redrawn.Mean);
                Assert.Equal(0, redrawn.Max);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }
    }
}
