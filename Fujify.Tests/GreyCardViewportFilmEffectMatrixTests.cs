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
    /// S48 Stage 2: an end-to-end parity matrix for the three film effects on
    /// the GPU viewport path against the CPU finish, through the C ABI.
    ///
    /// Every effect - halation, diffusion, both, the diffusion reusing the
    /// halation's mask, and the pointwise white-balance crossover - runs on the
    /// edge-case pictures (black, a single HDR bright point, a step edge, full
    /// white, flat grey and a smooth scene) and each case records its worst and
    /// mean absolute code delta: at most <see cref="ParityMaxCodes"/> on the
    /// worst sample and <see cref="ParityMeanCodes"/> on the mean, never
    /// loosened. Beyond the matrix: a zero-amount film is byte-identical to no
    /// film whatever its shaping fields say; raising an amount never shrinks
    /// the change from neutral and never darkens a pixel for the two glows;
    /// a region-limited render is the full render's crop for each effect
    /// alone; and the reuse path seeds from the halation's mask exactly as the
    /// CPU does, not just "it renders".
    ///
    /// The FFI exports no film dispatch counter, so everything here is pixel
    /// parity: a missing, misplaced or mis-scaled stage shows as a code
    /// difference, while the native draw counters are the vendored crate's
    /// unit tests.
    /// </summary>
    [Trait("Category", "Slow")]
    public class GreyCardViewportFilmEffectMatrixTests : IClassFixture<GcAfterClassFixture>
    {
        /// <summary>The parity gate for GPU against the CPU finish: the
        /// documented tolerance of the linear film port (the CPU oracle is
        /// exact, the GPU differs by f16 storage and f32 accumulation).</summary>
        private const int ParityMaxCodes = 2;
        private const double ParityMeanCodes = 0.5;

        private readonly ITestOutputHelper _output;

        public GreyCardViewportFilmEffectMatrixTests(ITestOutputHelper output) => _output = output;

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

        // ---- the effects ----------------------------------------------

        private static RawEditParameters BaseEdit() => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            LutStrength = 0f
        };

        private static RawEditParameters HalationOnly()
        {
            var edit = BaseEdit();
            edit.Film.HalationAmount = 100f;
            edit.Film.HalationThreshold = 25f;
            edit.Film.HalationRadius = 100f;
            edit.Film.HalationTint = 20f;
            edit.Film.HalationCore = 35f;
            return edit;
        }

        private static RawEditParameters DiffusionOnly()
        {
            var edit = BaseEdit();
            edit.Film.DiffusionAmount = 100f;
            edit.Film.DiffusionThreshold = 30f;
            edit.Film.DiffusionRadius = 100f;
            edit.Film.DiffusionRolloff = 40f;
            edit.Film.DiffusionMidLift = 30f;
            return edit;
        }

        private static RawEditParameters Both()
        {
            var edit = HalationOnly();
            edit.Film.DiffusionAmount = 100f;
            edit.Film.DiffusionThreshold = 30f;
            edit.Film.DiffusionRadius = 100f;
            edit.Film.DiffusionRolloff = 40f;
            edit.Film.DiffusionMidLift = 30f;
            return edit;
        }

        private static RawEditParameters Reuse()
        {
            var edit = Both();
            // The diffusion's own threshold is far from the halation's, so
            // reusing the halation's mask is a different frame from its own.
            edit.Film.DiffusionThreshold = 70f;
            edit.Film.DiffusionReuseHalation = true;
            return edit;
        }

        private static RawEditParameters Wb()
        {
            var edit = BaseEdit();
            edit.Film.WbAmount = 100f;
            edit.Film.WbShadow = 80f;
            edit.Film.WbHighlight = -60f;
            return edit;
        }

        private static (string Name, RawEditParameters Edit)[] Effects() => new[]
        {
            ("halation", HalationOnly()),
            ("diffusion", DiffusionOnly()),
            ("halation+diffusion", Both()),
            ("diffusion reuse", Reuse()),
            ("wb crossover", Wb()),
        };

        // ---- the pictures ---------------------------------------------

        /// <summary>A picture from a per-pixel function.</summary>
        private static float[] Made(
            int width, int height, Func<int, int, (float R, float G, float B)> pixel)
        {
            var data = new float[width * height * 3];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    var (r, g, b) = pixel(x, y);
                    int i = (y * width + x) * 3;
                    data[i] = r;
                    data[i + 1] = g;
                    data[i + 2] = b;
                }
            }
            return data;
        }

        /// <summary>A smooth gradient with bright spots: the film mask has a
        /// highlight to seed from and the rest of the picture is not flat,
        /// so a shifted or missing glow shows as a code difference.</summary>
        private static float[] Scene(
            int width, int height, params (int X, int Y, float Gain)[] spots)
        {
            return Made(width, height, (x, y) =>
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
                return (r, g, b);
            });
        }

        /// <summary>The edge-case pictures each effect is measured on: black
        /// (nothing to glow, and the crossover leaves it), a single bright HDR
        /// point (a halo with no structure), a step edge (the blur across a
        /// discontinuity), full white (the screen has no room and the
        /// diffusion clamps to the picture's peak), flat grey (every screen
        /// result is over the peak) and a smooth scene with a highlight (the
        /// ordinary case).</summary>
        private static List<(string Name, float[] Data)> Corpus(int width, int height)
        {
            return new List<(string Name, float[] Data)>
            {
                ("black", Made(width, height, (_, _) => (0f, 0f, 0f))),
                ("bright point", Made(width, height, (x, y) =>
                    x == width / 2 + 1 && y == height / 3 ? (3f, 2f, 1f) : (0f, 0f, 0f))),
                ("step edge", Made(width, height, (x, _) =>
                    x < width / 2 ? (0.01f, 0.012f, 0.02f) : (0.5f, 0.42f, 0.30f))),
                ("full white", Made(width, height, (_, _) => (1f, 1f, 1f))),
                ("flat grey", Made(width, height, (_, _) => (0.5f, 0.5f, 0.5f))),
                ("scene", Scene(width, height,
                    (width * 3 / 5, height * 2 / 5, 1f), (width / 3, height / 2, 0.8f))),
            };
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

        // ---- the viewport ABI -----------------------------------------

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

        // ---- comparisons ----------------------------------------------

        private static int Code(float value) =>
            (int)(Math.Clamp(value, 0f, 1f) * 255f + 0.5f);

        /// <summary>The worst channel difference and its mean over the rgb
        /// channels of two BGRA frames.</summary>
        private static (int Max, double Mean) Worst(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            int max = 0;
            long sum = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                for (int k = 0; k < 3; k++)
                {
                    int diff = Math.Abs(a[i + k] - b[i + k]);
                    max = Math.Max(max, diff);
                    sum += diff;
                }
            }
            return (max, sum / (a.Length / 4.0 * 3.0));
        }

        /// <summary>The summed absolute code difference over the rgb channels
        /// of two BGRA frames: how far the film moved the picture.</summary>
        private static long TotalDelta(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            long sum = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                for (int k = 0; k < 3; k++)
                {
                    sum += Math.Abs(a[i + k] - b[i + k]);
                }
            }
            return sum;
        }

        /// <summary>The worst 8-bit channel difference between two f32 rgb
        /// display finishes.</summary>
        private static int MaxFinishCode(float[] a, float[] b)
        {
            Assert.Equal(a.Length, b.Length);
            int max = 0;
            for (int i = 0; i < a.Length; i++)
            {
                max = Math.Max(max, Math.Abs(Code(a[i]) - Code(b[i])));
            }
            return max;
        }

        /// <summary>Asserts two f32 finishes are identical, naming the first
        /// sample that differs.</summary>
        private static void AssertFinishEqual(float[] expected, float[] actual)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.True(
                    expected[i] == actual[i],
                    $"finish sample {i}: {actual[i]} against {expected[i]}");
            }
        }

        /// <summary>The CPU finish's f32 rgb display values against a BGRA
        /// GPU frame, both rounded to 8 bits, with the worst channel
        /// difference, its mean and the samples more than two codes off.</summary>
        private static (int Max, double Mean, int Above2) WorstAgainstFinish(
            float[] cpuRgb, byte[] gpuBgra, int width, int height)
        {
            Assert.Equal(width * height * 3, cpuRgb.Length);
            Assert.Equal(width * height * 4, gpuBgra.Length);
            int max = 0;
            int above2 = 0;
            long sum = 0;
            long count = 0;
            for (int i = 0; i < width * height; i++)
            {
                for (int k = 0; k < 3; k++)
                {
                    int cpu = Code(cpuRgb[i * 3 + k]);
                    // The frame is BGRA, the finish RGB: same channel of the
                    // picture.
                    int gpu = gpuBgra[i * 4 + (k == 0 ? 2 : k == 1 ? 1 : 0)];
                    int diff = Math.Abs(cpu - gpu);
                    max = Math.Max(max, diff);
                    if (diff > 2) above2++;
                    sum += diff;
                    count++;
                }
            }
            return (max, sum / (double)count, above2);
        }

        private static int Origin(float center, int size) =>
            (int)MathF.Floor(center - size / 2f);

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

        private static double Luma(float r, float g, float b) =>
            0.2126 * r + 0.7152 * g + 0.0722 * b;

        /// <summary>The most negative per-pixel luma change of the f32 finish:
        /// zero when no pixel darkened.</summary>
        private static double MinLumaDelta(float[] neutral, float[] filmed)
        {
            Assert.Equal(neutral.Length, filmed.Length);
            double min = 0;
            for (int i = 0; i < neutral.Length; i += 3)
            {
                min = Math.Min(min, Luma(filmed[i], filmed[i + 1], filmed[i + 2]) -
                    Luma(neutral[i], neutral[i + 1], neutral[i + 2]));
            }
            return min;
        }

        /// <summary>The most negative per-pixel luma change of a BGRA frame:
        /// zero when no pixel darkened.</summary>
        private static double MinLumaCodeDelta(byte[] neutral, byte[] filmed)
        {
            Assert.Equal(neutral.Length, filmed.Length);
            double min = 0;
            for (int i = 0; i < neutral.Length; i += 4)
            {
                min = Math.Min(min, Luma(filmed[i + 2], filmed[i + 1], filmed[i]) -
                    Luma(neutral[i + 2], neutral[i + 1], neutral[i]));
            }
            return min;
        }

        /// <summary>The most negative per-pixel channel-sum change of the f32
        /// finish: zero when no pixel lost light.</summary>
        private static double MinSumDelta(float[] neutral, float[] filmed)
        {
            Assert.Equal(neutral.Length, filmed.Length);
            double min = 0;
            for (int i = 0; i < neutral.Length; i += 3)
            {
                min = Math.Min(min,
                    filmed[i] + filmed[i + 1] + filmed[i + 2] -
                    neutral[i] - neutral[i + 1] - neutral[i + 2]);
            }
            return min;
        }

        // ---- the tests -------------------------------------------------

        /// <summary>
        /// The parity matrix: each effect on each edge-case picture, GPU frame
        /// against the CPU finish of the same half-rounded source. Every case
        /// records its worst and mean code delta and must stay within the
        /// parity tolerance; the two paths must also agree on whether the
        /// effect moved the frame at all (a black frame is moved by none), so
        /// no case passes on an effect that did nothing. A case over the
        /// tolerance is reported with its exact numbers together and never
        /// loosened.
        /// </summary>
        [Fact]
        public async Task EveryEffectOnEveryEdgeCasePicture_ShouldMatchTheCpuFinishWithinTheParityTolerance()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 128, h = 96;
            var failures = new List<string>();
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                foreach (var picture in Corpus(w, h))
                {
                    float[] source = HalfRounded(picture.Data);
                    UploadSource(viewport, source, w, h);
                    SetView(viewport, w, h, 1f, w / 2f, h / 2f);
                    Assert.Equal(GreyCardNative.Ok,
                        SetEdit(engine.HandleForTests, BaseEdit(), (float)w / h));
                    byte[] neutralGpu = Render(viewport, engine.HandleForTests, w, h);
                    float[] neutralCpu = DebugFinish(engine.HandleForTests, source, w, h);
                    foreach (var effect in Effects())
                    {
                        Assert.Equal(GreyCardNative.Ok,
                            SetEdit(engine.HandleForTests, effect.Edit, (float)w / h));
                        float[] cpu = DebugFinish(engine.HandleForTests, source, w, h);
                        byte[] gpu = Render(viewport, engine.HandleForTests, w, h);
                        var worst = WorstAgainstFinish(cpu, gpu, w, h);
                        _output.WriteLine(
                            "{0,-12} {1,-18} max {2,2} codes ({3,4} samples over 2), mean {4:F4}",
                            picture.Name, effect.Name, worst.Max, worst.Above2, worst.Mean);
                        if (worst.Max > ParityMaxCodes || worst.Mean > ParityMeanCodes)
                        {
                            failures.Add(string.Format(
                                "{0}/{1}: max {2} codes ({3} samples over 2), mean {4:F4}",
                                picture.Name, effect.Name, worst.Max, worst.Above2, worst.Mean));
                        }

                        bool gpuMoved = Worst(neutralGpu, gpu).Max > 0;
                        bool cpuMoved = MaxFinishCode(neutralCpu, cpu) > 0;
                        if (picture.Name == "black")
                        {
                            if (gpuMoved || cpuMoved)
                            {
                                failures.Add(string.Format(
                                    "black/{0}: GPU moved {1}, CPU moved {2}; black must not move",
                                    effect.Name, gpuMoved, cpuMoved));
                            }
                        }
                        else if (gpuMoved != cpuMoved)
                        {
                            failures.Add(string.Format(
                                "{0}/{1}: GPU moved {2}, CPU moved {3}",
                                picture.Name, effect.Name, gpuMoved, cpuMoved));
                        }
                    }
                }
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
            Assert.True(failures.Count == 0,
                "the film effect matrix failed:\n" + string.Join("\n", failures));
        }

        /// <summary>
        /// Neutral is a no-op per effect: a film whose only moved fields are
        /// one effect's shaping fields and whose amounts are all zero is
        /// non-neutral to the C# test (so the mapper writes a film block) but
        /// neutral to the native plan, which returns the pixel unchanged. The
        /// frame must be byte-identical to no film at all, with no glow
        /// memory.
        /// </summary>
        [Fact]
        public async Task EveryEffectAtZeroAmount_ShouldBeThePlainFrameWhateverItsShapingFieldsSay()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 192, h = 144;
            float[] source = HalfRounded(
                Scene(w, h, (w / 2, h / 2, 1f), (w / 3, h / 4, 0.8f)));
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                UploadSource(viewport, source, w, h);
                SetView(viewport, w, h, 1f, w / 2f, h / 2f);
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, BaseEdit(), (float)w / h));
                byte[] plain = Render(viewport, engine.HandleForTests, w, h);
                GreyCardNative.GcViewportMemory plainMemory = Memory(viewport);

                var shaped = new (string Name, FilmEffectsSettings Film)[]
                {
                    ("halation", new FilmEffectsSettings
                    {
                        HalationThreshold = 90f,
                        HalationRadius = 90f,
                        HalationTint = 200f,
                        HalationCore = 90f
                    }),
                    ("diffusion", new FilmEffectsSettings
                    {
                        DiffusionThreshold = 10f,
                        DiffusionRadius = 90f,
                        DiffusionRolloff = 90f,
                        DiffusionMidLift = 90f,
                        DiffusionReuseHalation = true
                    }),
                    ("wb crossover", new FilmEffectsSettings
                    {
                        WbShadow = 50f,
                        WbHighlight = -50f
                    }),
                };
                foreach (var c in shaped)
                {
                    var edit = BaseEdit();
                    edit.Film = c.Film;
                    Assert.False(edit.Film.IsNeutral,
                        $"{c.Name}: moved shaping fields should be non-neutral to the C# test");
                    Assert.Equal(GreyCardNative.Ok,
                        SetEdit(engine.HandleForTests, edit, (float)w / h));
                    byte[] frame = Render(viewport, engine.HandleForTests, w, h);
                    GreyCardNative.GcViewportMemory memory = Memory(viewport);
                    _output.WriteLine(
                        "{0}: zero amount with shaping moved - film {1} B, max {2} codes from plain",
                        c.Name, memory.FilmBytes, Worst(plain, frame).Max);
                    Assert.Equal(plain, frame);
                    Assert.Equal(0UL, memory.FilmBytes);
                    Assert.Equal(plainMemory.TotalBytes, memory.TotalBytes);
                }
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>
        /// The amount is monotone: raising it never shrinks the summed absolute
        /// change from the neutral frame, and for the two glows it never
        /// darkens a pixel. The glows add non-negative kernels and terms in the
        /// working space, where a channel never goes below its input; the
        /// finish after them is white-preserving color transforms and
        /// per-channel monotone curves, so a pixel's luma and channel sum
        /// cannot fall even though the gamut conversion may trade one channel
        /// for another (a warm highlight loses blue while it gains red). The
        /// assertion is on those aggregates: luma and sum of the f32 finish,
        /// and luma of the 8-bit frame within its rounding bound (the luma
        /// weights sum to one, so half a code of rounding a channel is at most
        /// one code of luma between two frames). The crossover rebalances red
        /// against blue, so only its total change is asserted. The last amount
        /// must change more than the first, so the monotonicity is not passing
        /// on a flat sequence.
        /// </summary>
        [Fact]
        public async Task ARaisingAnEffectsAmount_ShouldNeverShrinkItsChangeFromNeutralNorDarkenIt()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 256, h = 192;
            float[] source = HalfRounded(
                Scene(w, h, (w * 3 / 5, h * 2 / 5, 1f), (w / 3, h / 2, 0.8f)));
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            var failures = new List<string>();
            try
            {
                UploadSource(viewport, source, w, h);
                SetView(viewport, w, h, 1f, w / 2f, h / 2f);
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(engine.HandleForTests, BaseEdit(), (float)w / h));
                byte[] neutral = Render(viewport, engine.HandleForTests, w, h);
                float[] neutralCpu = DebugFinish(engine.HandleForTests, source, w, h);

                var families =
                    new (string Name, bool AddsLightOnly, Func<float, RawEditParameters> At)[]
                {
                    ("halation", true, amount =>
                    {
                        var edit = HalationOnly();
                        edit.Film.HalationAmount = amount;
                        return edit;
                    }),
                    ("diffusion", true, amount =>
                    {
                        var edit = DiffusionOnly();
                        edit.Film.DiffusionAmount = amount;
                        return edit;
                    }),
                    ("halation+diffusion", true, amount =>
                    {
                        var edit = Both();
                        edit.Film.HalationAmount = amount;
                        edit.Film.DiffusionAmount = amount;
                        return edit;
                    }),
                    ("diffusion reuse", true, amount =>
                    {
                        var edit = Reuse();
                        edit.Film.HalationAmount = amount;
                        edit.Film.DiffusionAmount = amount;
                        return edit;
                    }),
                    ("wb crossover", false, amount =>
                    {
                        var edit = Wb();
                        edit.Film.WbAmount = amount;
                        return edit;
                    }),
                };
                foreach (var family in families)
                {
                    long previous = -1;
                    var totals = new List<long>();
                    double darkestLumaCode = 0;
                    double darkestLumaFinish = 0;
                    double darkestSumFinish = 0;
                    foreach (float amount in new[] { 25f, 50f, 100f })
                    {
                        Assert.Equal(GreyCardNative.Ok,
                            SetEdit(engine.HandleForTests, family.At(amount), (float)w / h));
                        float[] cpu = DebugFinish(engine.HandleForTests, source, w, h);
                        byte[] gpu = Render(viewport, engine.HandleForTests, w, h);
                        long total = TotalDelta(gpu, neutral);
                        totals.Add(total);
                        if (total < previous)
                        {
                            failures.Add(string.Format(
                                "{0} at {1}: the change fell from {2} to {3} codes",
                                family.Name, amount, previous, total));
                        }
                        previous = total;
                        if (family.AddsLightOnly)
                        {
                            darkestLumaCode = Math.Min(
                                darkestLumaCode, MinLumaCodeDelta(neutral, gpu));
                            darkestLumaFinish = Math.Min(
                                darkestLumaFinish, MinLumaDelta(neutralCpu, cpu));
                            darkestSumFinish = Math.Min(
                                darkestSumFinish, MinSumDelta(neutralCpu, cpu));
                        }
                    }
                    _output.WriteLine(
                        "{0}: total change at 25/50/100 = {1}; darkest luma code {2:F3}, " +
                        "darkest finish luma {3:F6}, darkest finish sum {4:F6}",
                        family.Name, string.Join(", ", totals),
                        darkestLumaCode, darkestLumaFinish, darkestSumFinish);
                    if (totals[^1] <= totals[0])
                    {
                        failures.Add(string.Format(
                            "{0}: the amount does not grow the change ({1} -> {2})",
                            family.Name, totals[0], totals[^1]));
                    }
                    if (family.AddsLightOnly && darkestLumaCode < -1.0)
                    {
                        failures.Add(string.Format(
                            "{0}: a pixel darkened by {1:F2} codes of luma",
                            family.Name, -darkestLumaCode));
                    }
                    if (family.AddsLightOnly && darkestLumaFinish < -1e-6)
                    {
                        failures.Add(string.Format(
                            "{0}: a pixel darkened in the finish by {1:E3} of luma",
                            family.Name, -darkestLumaFinish));
                    }
                    if (family.AddsLightOnly && darkestSumFinish < -1e-5)
                    {
                        failures.Add(string.Format(
                            "{0}: a pixel lost {1:E3} of channel sum in the finish",
                            family.Name, -darkestSumFinish));
                    }
                }
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
            Assert.True(failures.Count == 0, string.Join("; ", failures));
        }

        /// <summary>
        /// ROI parity per effect alone: Stage 1 already holds the two glows
        /// together to the full source with the mask near every ROI edge, so
        /// this isolates each effect - halation, diffusion, the reuse path and
        /// the pointwise crossover - with a highlight near one edge of the
        /// window. A region-limited render must equal the full render's crop
        /// within the parity tolerance; the odd window origin proves the
        /// half-resolution grid is the full frame's, not the region's.
        /// </summary>
        [Fact]
        public async Task TheRegionLimitedRender_ShouldEqualTheFullSourceCropForEachEffectAlone()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 640, h = 480;
            const int ww = 320, wh = 240;
            const int cx = 321, cy = 241; // odd origin: 161, 121
            int ox = Origin(cx, ww);
            int oy = Origin(cy, wh);
            var cases =
                new (string Name, RawEditParameters Edit, int SpotX, int SpotY, bool HoldsGlow)[]
            {
                ("halation at the left edge", HalationOnly(), ox + 6, cy, true),
                ("diffusion at the top edge", DiffusionOnly(), cx, oy + 6, true),
                ("reuse at the bottom-right corner", Reuse(), ox + ww - 7, oy + wh - 7, true),
                ("wb crossover at the top-left corner", Wb(), ox + 6, oy + 6, false),
            };
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                int bigW = 2 * (int)MathF.Ceiling(MathF.Max(cx, w - cx)) + 2;
                int bigH = 2 * (int)MathF.Ceiling(MathF.Max(cy, h - cy)) + 2;
                foreach (var c in cases)
                {
                    // A new source invalidates the pass A region cache, so the
                    // window draws a region for every case (an earlier case's
                    // whole-source glow would otherwise serve it).
                    UploadSource(
                        viewport, HalfRounded(Scene(w, h, (c.SpotX, c.SpotY, 1f))), w, h);
                    Assert.Equal(GreyCardNative.Ok,
                        SetEdit(engine.HandleForTests, c.Edit, (float)w / h));

                    SetView(viewport, ww, wh, 1f, cx, cy);
                    byte[] window = Render(viewport, engine.HandleForTests, ww, wh);
                    if (c.HoldsGlow)
                    {
                        Assert.True(Memory(viewport).FilmBytes > 0,
                            $"{c.Name}: the film stage holds no glow");
                    }
                    else
                    {
                        Assert.Equal(0UL, Memory(viewport).FilmBytes);
                    }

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
        /// The reuse path is the halation's mask, not just "it renders": the
        /// reuse frame differs from the diffusion's own mask when the two
        /// thresholds are far apart, is the CPU finish's, and equals the
        /// own-mask plan when that plan's threshold is the halation's (the CPU
        /// proves it exactly, the GPU within the tolerance). Without an acting
        /// halation the reuse falls back to the diffusion's own mask, again on
        /// both paths. The roll-off is off, since it reads the diffusion
        /// threshold itself and would make the equivalence cases differ for a
        /// reason other than the mask.
        /// </summary>
        [Fact]
        public async Task TheDiffusionReusePath_ShouldSeedFromTheHalationsMaskLikeTheCpu()
        {
            if (!AdapterReady()) return;
            await using var engine = new GreyCardRenderEngine();
            const int w = 161, h = 121;
            float[] source = HalfRounded(Scene(w, h, (w / 2, h / 2, 1f)));
            IntPtr viewport = CreateViewport(engine.HandleForTests, 2);
            try
            {
                UploadSource(viewport, source, w, h);
                SetView(viewport, w, h, 1f, w / 2f, h / 2f);
                float aspect = (float)w / h;

                (float[] Cpu, byte[] Gpu) Draw(RawEditParameters edit)
                {
                    Assert.Equal(GreyCardNative.Ok,
                        SetEdit(engine.HandleForTests, edit, aspect));
                    return (DebugFinish(engine.HandleForTests, source, w, h),
                        Render(viewport, engine.HandleForTests, w, h));
                }

                RawEditParameters Common()
                {
                    var edit = BaseEdit();
                    edit.Film.HalationAmount = 100f;
                    edit.Film.HalationThreshold = 20f;
                    edit.Film.HalationRadius = 80f;
                    edit.Film.HalationCore = 30f;
                    edit.Film.DiffusionAmount = 100f;
                    edit.Film.DiffusionRadius = 80f;
                    edit.Film.DiffusionRolloff = 0f;
                    edit.Film.DiffusionMidLift = 20f;
                    return edit;
                }

                RawEditParameters Own(float threshold)
                {
                    var edit = Common();
                    edit.Film.DiffusionThreshold = threshold;
                    edit.Film.DiffusionReuseHalation = false;
                    return edit;
                }

                RawEditParameters Reuse()
                {
                    var edit = Own(70f);
                    edit.Film.DiffusionReuseHalation = true;
                    return edit;
                }

                var own = Draw(Own(70f));
                var reuse = Draw(Reuse());
                var ownAtHalation = Draw(Own(20f));
                _output.WriteLine("reuse vs own: GPU max {0} codes; CPU max {1} codes",
                    Worst(own.Gpu, reuse.Gpu).Max, MaxFinishCode(own.Cpu, reuse.Cpu));
                Assert.True(Worst(own.Gpu, reuse.Gpu).Max > 0,
                    "the reuse path drew the same frame as the diffusion's own mask");
                Assert.True(MaxFinishCode(own.Cpu, reuse.Cpu) > 0,
                    "the CPU masks agree: the case proves nothing");

                foreach (var c in new (string Name, (float[] Cpu, byte[] Gpu) Frame)[]
                {
                    ("own mask", own),
                    ("reuse halation", reuse),
                })
                {
                    var worst = WorstAgainstFinish(c.Frame.Cpu, c.Frame.Gpu, w, h);
                    _output.WriteLine(
                        "{0}: GPU vs CPU finish max {1} codes, mean {2:F4}",
                        c.Name, worst.Max, worst.Mean);
                    Assert.True(worst.Max <= ParityMaxCodes && worst.Mean <= ParityMeanCodes,
                        $"{c.Name}: max {worst.Max} codes, mean {worst.Mean:F4}");
                }

                AssertFinishEqual(ownAtHalation.Cpu, reuse.Cpu);
                var sameMask = Worst(ownAtHalation.Gpu, reuse.Gpu);
                _output.WriteLine(
                    "reuse vs own at the halation threshold: GPU max {0} codes, mean {1:F4}",
                    sameMask.Max, sameMask.Mean);
                Assert.True(sameMask.Max <= ParityMaxCodes && sameMask.Mean <= ParityMeanCodes,
                    $"the reuse mask is not the halation's: max {sameMask.Max} codes, " +
                    $"mean {sameMask.Mean:F4}");

                var noHalation = Common();
                noHalation.Film.HalationAmount = 0f;
                var ownNoHalation = noHalation.Clone();
                ownNoHalation.Film.DiffusionThreshold = 70f;
                ownNoHalation.Film.DiffusionReuseHalation = false;
                var reuseNoHalation = noHalation.Clone();
                reuseNoHalation.Film.DiffusionThreshold = 70f;
                reuseNoHalation.Film.DiffusionReuseHalation = true;
                var ownNo = Draw(ownNoHalation);
                var reuseNo = Draw(reuseNoHalation);
                AssertFinishEqual(ownNo.Cpu, reuseNo.Cpu);
                var withoutHalation = Worst(ownNo.Gpu, reuseNo.Gpu);
                _output.WriteLine(
                    "without halation: reuse vs own GPU max {0} codes, mean {1:F4}",
                    withoutHalation.Max, withoutHalation.Mean);
                Assert.True(
                    withoutHalation.Max <= ParityMaxCodes &&
                    withoutHalation.Mean <= ParityMeanCodes,
                    $"without halation the reuse is not the own mask: " +
                    $"max {withoutHalation.Max} codes, mean {withoutHalation.Mean:F4}");
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }
    }
}
