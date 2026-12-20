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
    /// V1.4: the GPU viewport ABI. The render test compares the caller's
    /// RGBA8 frame with the CPU preview at the same size on the same
    /// developed picture, and holds the release frame bit-identical
    /// whether or not a viewport was used. Without a usable adapter the
    /// viewport reports so and the tests skip; nothing fails for want of
    /// a GPU.
    /// </summary>
    [Trait("Category", "Slow")]
    public class GreyCardViewportTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardViewportTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static GreyCardNative.GcViewportCaps Capability(uint flags)
        {
            var request = new GreyCardNative.GcViewportCapsRequest
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCapsRequest>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Flags = flags,
                Reserved = 0
            };
            var caps = new GreyCardNative.GcViewportCaps
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCaps>(),
                AbiVersion = GreyCardNative.AbiVersion,
                AdapterName = new byte[128],
                Backend = new byte[32]
            };
            byte[] error = new byte[1024];
            int code = GreyCardNative.gc_viewport_capability(
                ref request, ref caps, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
            Assert.Equal((uint)Marshal.SizeOf<GreyCardNative.GcViewportCaps>(), caps.StructSize);
            return caps;
        }

        private static string Name(byte[] bytes)
        {
            int len = Array.IndexOf(bytes, (byte)0);
            if (len < 0) len = bytes.Length;
            return Encoding.UTF8.GetString(bytes, 0, len);
        }

        [Fact]
        public void CapabilityIsHonestAndTheCpuPathSurvives()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            // Pinned exact versions break on every ABI bump; these assert the actual contract.
            Assert.Equal(GreyCardNative.AbiVersion, GreyCardNative.gc_abi_version());
            Assert.True(GreyCardNative.gc_abi_version() >= 8u);
            var caps = Capability(0);
            _output.WriteLine(
                "viewport: adapter {0} ({1}), limits {2}, shader {3}, textures 2D {4} 3D {5}",
                caps.AdapterPresent, Name(caps.AdapterName), caps.LimitsAdequate,
                caps.ShaderCompiled, caps.MaxTexture2d, caps.MaxTexture3d);
            _output.WriteLine(
                "control split: live 0x{0:X}, frozen 0x{1:X}",
                caps.LiveControls, caps.FrozenControls);
            // The film joined the live groups in S48 Stage 1 (its stage is in pass A).
            Assert.Equal(14, System.Numerics.BitOperations.PopCount(caps.LiveControls));
            Assert.Equal(12, System.Numerics.BitOperations.PopCount(caps.FrozenControls));
            var software = Capability(GreyCardNative.ViewportForceSoftware);
            _output.WriteLine(
                "software adapter: present {0} ({1}, {2}), shader {3}",
                software.AdapterPresent, Name(software.AdapterName),
                Name(software.Backend), software.ShaderCompiled);

            IntPtr viewport = IntPtr.Zero;
            byte[] error = new byte[1024];
            var create = new GreyCardNative.GcViewportCreate
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCreate>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Mode = 0
            };
            int code = GreyCardNative.gc_viewport_create(
                IntPtr.Zero, ref create, out viewport, error, (UIntPtr)error.Length);
            if (caps.AdapterPresent == 0 || caps.ShaderCompiled == 0)
            {
                Assert.Equal(GreyCardNative.ErrNotImplemented, code);
                Assert.False(string.IsNullOrWhiteSpace(GreyCardNative.ErrorText(error)));
                AssertCpuFinishStillWorks();
                _output.WriteLine(
                    "no usable viewport ({0}); create refused with '{1}' and the CPU finish works",
                    caps.AdapterPresent == 0 ? "no adapter" : "shader did not compile",
                    GreyCardNative.ErrorText(error));
            }
            else
            {
                Assert.Equal(GreyCardNative.Ok, code);
                Assert.NotEqual(IntPtr.Zero, viewport);
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>V2: the adapter query initializes the device without
        /// drawing and reports what the host chooses from; the plan picks
        /// the two-pass viewport, the single pass or the CPU finish for
        /// several source sizes, and the software adapter falls back with
        /// a reason instead of failing.</summary>
        [Fact]
        public void TheAdapterAndThePlanChooseThePathBeforeAnyViewport()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            // Pinned exact versions break on every ABI bump; these assert the actual contract.
            Assert.Equal(GreyCardNative.AbiVersion, GreyCardNative.gc_abi_version());
            Assert.True(GreyCardNative.gc_abi_version() >= 8u);
            var queried = GreyCardNative.QueryViewportAdapter();
            Assert.NotNull(queried);
            var adapter = queried!;
            _output.WriteLine(
                "adapter: present {0} '{1}', {2} / {3}, 2D {4} 3D {5}, buffer {6} B, " +
                "uniform binding {7} B, storage {8}, f32 filterable/renderable {9}/{10}, " +
                "f16 renderable/filterable {11}/{12}, limits {13}, shader {14}",
                adapter.Present, adapter.Name, adapter.Backend, adapter.Type,
                adapter.MaxTexture2d, adapter.MaxTexture3d, adapter.MaxBufferSize,
                adapter.MaxUniformBinding, adapter.MaxStorageBuffers,
                adapter.Float32Filterable, adapter.Float32Renderable,
                adapter.Float16Renderable, adapter.Float16Filterable,
                adapter.LimitsAdequate, adapter.ShaderCompiled);
            var swQueried = GreyCardNative.QueryViewportAdapter(GreyCardNative.ViewportForceSoftware);
            Assert.NotNull(swQueried);
            var software = swQueried!;
            _output.WriteLine(
                "software adapter: present {0} '{1}', type {2}, shader {3}",
                software.Present, software.Name, software.Type, software.ShaderCompiled);

            var cases = new (uint Width, uint Height, uint Edge)[]
            {
                (1029, 685, 1600),
                (6000, 4000, 1600),
                (8192, 5464, 1600),
                (8192, 5464, 0),
                (12000, 8000, 3000),
            };
            foreach (var c in cases)
            {
                var planned = GreyCardNative.PlanViewport(c.Width, c.Height, c.Edge);
                Assert.NotNull(planned);
                var plan = planned!;
                _output.WriteLine(
                    "{0}x{1} at edge {2}: mode {3}, display {4}x{5}, intermediate {6} " +
                    "({7} B), reason '{8}'",
                    c.Width, c.Height, c.Edge, plan.Mode, plan.DisplayWidth,
                    plan.DisplayHeight, plan.Intermediate, plan.IntermediateBytes,
                    plan.Reason);
                bool canRun = adapter.Present && adapter.ShaderCompiled &&
                    adapter.LimitsAdequate &&
                    plan.DisplayWidth <= adapter.MaxTexture2d &&
                    plan.DisplayHeight <= adapter.MaxTexture2d;
                Assert.Equal(
                    canRun ? GreyCardNative.GreyCardViewportMode.TwoPass
                        : GreyCardNative.GreyCardViewportMode.Cpu,
                    plan.Mode);
                if (canRun)
                {
                    Assert.NotEqual(
                        GreyCardNative.GreyCardViewportIntermediate.None, plan.Intermediate);
                    Assert.True(
                        plan.IntermediateBytes >=
                            (ulong)plan.DisplayWidth * plan.DisplayHeight * 8);
                }
            }

            var cpuPlanned = GreyCardNative.PlanViewport(
                1029, 685, 1600, GreyCardNative.ViewportForceSoftware);
            Assert.NotNull(cpuPlanned);
            var onCpu = cpuPlanned!;
            _output.WriteLine(
                "software plan: mode {0}, reason '{1}'", onCpu.Mode, onCpu.Reason);
            if (software.Present && software.ShaderCompiled)
            {
                Assert.NotEqual(GreyCardNative.GreyCardViewportMode.Cpu, onCpu.Mode);
            }
            else
            {
                Assert.Equal(GreyCardNative.GreyCardViewportMode.Cpu, onCpu.Mode);
                Assert.False(string.IsNullOrWhiteSpace(onCpu.Reason));
            }
        }

        private void AssertCpuFinishStillWorks()
        {
            var engine = new GreyCardRenderEngine();
            Assert.True(engine.Capabilities.IsAvailable);
            const int w = 16, h = 12;
            var src = new float[w * h * 3];
            for (int i = 0; i < src.Length; i++) src[i] = 0.02f + (i % 37) * 0.002f;
            var desc = new GreyCardNative.GcDebugImageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = w,
                Height = h,
                Format = GreyCardNative.PixelF32RgbLinearWorking
            };
            var info = new GreyCardNative.GcDebugImageInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            var dst = new float[w * h * 3];
            byte[] error = new byte[1024];
            var srcPin = GCHandle.Alloc(src, GCHandleType.Pinned);
            var dstPin = GCHandle.Alloc(dst, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_finish(
                    engine.HandleForTests, ref desc,
                    srcPin.AddrOfPinnedObject(), (UIntPtr)(src.Length * 4),
                    dstPin.AddrOfPinnedObject(), (UIntPtr)(dst.Length * 4),
                    ref info, error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
            }
            finally
            {
                srcPin.Free();
                dstPin.Free();
                engine.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        [Fact]
        public async Task TheViewportIsTheCpuFinishAndTheReleaseFrameIsIdentical()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            var caps = Capability(0);
            if (!TestRequirements.Gpu(_output, "usable viewport adapter", caps.AdapterPresent != 0 && caps.ShaderCompiled != 0)) return;
            string? root = Environment.GetEnvironmentVariable("FUJIFY_ASSET_ROOT");
            if (string.IsNullOrWhiteSpace(root) ||
                !Directory.Exists(Path.Combine(root, "test_files")))
            {
                root = FindRepoRoot();
            }
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            // The official LUT is local-only: the user's installed copy,
            // or the corpus one this workstation keeps for the probe.
            string? lutPath = Environment.GetEnvironmentVariable("FUJIFY_LUT_PATH");
            if (string.IsNullOrWhiteSpace(lutPath) || !File.Exists(lutPath))
            {
                lutPath = new OfficialLutService().ResolveLutFilePath(FilmProfileId.Provia);
            }
            if (!TestRequirements.Fixture(_output, lutPath, "official LUT")) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 1600, DecodeFullResolution: false));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            int width = image.Width;
            int height = image.Height;

            byte[] error = new byte[2048];
            byte[] lutBytes = File.ReadAllBytes(lutPath);
            int code = GreyCardNative.gc_lut_set(
                engine.HandleForTests, (uint)FilmProfileId.Provia, lutBytes,
                (UIntPtr)lutBytes.Length, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);

            var cases = new (string Name, EffectStrength Chrome, EffectStrength Blue, bool Edited)[]
            {
                ("Color Chrome 1.0", EffectStrength.Strong, EffectStrength.Off, false),
                ("FX Blue 1.0", EffectStrength.Off, EffectStrength.Strong, false),
                ("Color Chrome 0.5 + FX Blue 0.5", EffectStrength.Weak, EffectStrength.Weak, false),
                ("edited + Color Chrome 1.0", EffectStrength.Strong, EffectStrength.Off, true),
            };

            RawEditParameters EditOf((string Name, EffectStrength Chrome, EffectStrength Blue, bool Edited) c)
            {
                var e = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Provia,
                    LutStrength = 100f,
                    ColorChrome = c.Chrome,
                    ColorChromeBlue = c.Blue
                };
                if (c.Edited)
                {
                    e.ExposureEv = 0.6f;
                    e.Contrast = 15f;
                    e.Highlights = -30f;
                    e.Saturation = 20f;
                    e.Vignette = -40f;
                }
                return e;
            }

            int SetEdit(RawEditParameters e)
            {
                string json = GreyCardEditMapper.ToJson(
                    e, baseLiftEv: 0f, frameAspect: (float)width / height);
                byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
                return GreyCardNative.gc_edit_set_json(
                    engine.HandleForTests, jsonBytes, (UIntPtr)jsonBytes.Length,
                    error, (UIntPtr)error.Length);
            }

            Assert.Equal(GreyCardNative.Ok, SetEdit(EditOf(cases[0])));
            float[] linear = ReadLinear(engine.HandleForTests, image, width, height);
            byte[] cpuBefore = RenderCpu(engine.HandleForTests, image, width, height);
            _output.WriteLine(
                "X-T4 reduced {0}x{1}, LUT {2}", width, height, Path.GetFileName(lutPath));

            IntPtr viewport = IntPtr.Zero;
            var create = new GreyCardNative.GcViewportCreate
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCreate>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Mode = 2
            };
            code = GreyCardNative.gc_viewport_create(
                engine.HandleForTests, ref create, out viewport, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
            try
            {
                var source = new GreyCardNative.GcViewportSource
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportSource>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Width = (uint)width,
                    Height = (uint)height,
                    Role = 0
                };
                var linearPin = GCHandle.Alloc(linear, GCHandleType.Pinned);
                try
                {
                    code = GreyCardNative.gc_viewport_set_source(
                        viewport, ref source, linearPin.AddrOfPinnedObject(),
                        (UIntPtr)(linear.Length * 4), error, (UIntPtr)error.Length);
                }
                finally
                {
                    linearPin.Free();
                }
                Assert.Equal(GreyCardNative.Ok, code);

                var info = new GreyCardNative.GcViewportInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                foreach (var c in cases)
                {
                    Assert.Equal(GreyCardNative.Ok, SetEdit(EditOf(c)));
                    byte[] cpu = RenderCpu(engine.HandleForTests, image, width, height);
                    var gpu = new byte[width * height * 4];
                    var gpuPin = GCHandle.Alloc(gpu, GCHandleType.Pinned);
                    try
                    {
                        code = GreyCardNative.gc_viewport_render(
                            viewport, engine.HandleForTests, gpuPin.AddrOfPinnedObject(),
                            (UIntPtr)gpu.Length, ref info, error, (UIntPtr)error.Length);
                    }
                    finally
                    {
                        gpuPin.Free();
                    }
                    Assert.Equal(GreyCardNative.Ok, code);
                    Assert.Equal((ulong)(width * height * 4), info.RequiredSize);
                    Assert.Equal(GreyCardNative.ViewportPixelFormatBgra8, info.Format);

                    // The shader writes the bitmap's BGRA order: the frame
                    // is compared to the CPU's BGRA as it is.
                    int max = 0;
                    for (int i = 0; i < gpu.Length; i += 4)
                    {
                        for (int k = 0; k < 3; k++)
                        {
                            max = Math.Max(max, Math.Abs(gpu[i + k] - cpu[i + k]));
                        }
                    }
                    var (mean, _, maxDelta) = ImageMetrics.DeltaE2000WithMax(
                        gpu, cpu, width, height);
                    _output.WriteLine(
                        "X-T4 {0}: dE00 mean {1:F4} max {2:F4}, ch max {3}",
                        c.Name, mean, maxDelta, max);
                    Assert.True(max <= 1, $"{c.Name}: viewport differs by {max} codes");
                }

                var memory = new GreyCardNative.GcViewportMemory
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                Assert.Equal(GreyCardNative.Ok, GreyCardNative.gc_viewport_memory(viewport, ref memory));
                _output.WriteLine(
                    "two-pass viewport memory: source {0} B, intermediate {1} B, target {2} B, " +
                    "LUT {3} B, tables {4} B, total {5} B",
                    memory.SourceBytes, memory.IntermediateBytes, memory.TargetBytes,
                    memory.LutBytes, memory.TransferBytes, memory.TotalBytes);
                Assert.True(memory.LutBytes > 0);
                Assert.True(memory.IntermediateBytes >= memory.SourceBytes);
                Assert.True(memory.TotalBytes >=
                    memory.SourceBytes + memory.IntermediateBytes + memory.TargetBytes);

                Assert.Equal(GreyCardNative.Ok, SetEdit(EditOf(cases[0])));
                byte[] cpuAfter = RenderCpu(engine.HandleForTests, image, width, height);
                Assert.Equal(cpuBefore, cpuAfter);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>V2: the two-pass viewport against the single pass over
        /// view changes and a develop change, with both modes selectable.
        /// The exact-sampling views (a whole-pixel pan, a 2:1 magnified
        /// block) and the develop move agree to one 8-bit code.</summary>
        [Fact]
        public async Task TheTwoPassViewportMatchesTheSinglePassOverTheView()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            var caps = Capability(0);
            if (!TestRequirements.Gpu(_output, "usable viewport adapter", caps.AdapterPresent != 0 && caps.ShaderCompiled != 0)) return;
            var adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !TestRequirements.Gpu(_output, "renderable/filterable 16-bit float intermediate", adapter.Float16Renderable && adapter.Float16Filterable)) return;
            string? root = Environment.GetEnvironmentVariable("FUJIFY_ASSET_ROOT");
            if (string.IsNullOrWhiteSpace(root) ||
                !Directory.Exists(Path.Combine(root, "test_files")))
            {
                root = FindRepoRoot();
            }
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            string? lutPath = Environment.GetEnvironmentVariable("FUJIFY_LUT_PATH");
            if (string.IsNullOrWhiteSpace(lutPath) || !File.Exists(lutPath))
            {
                lutPath = new OfficialLutService().ResolveLutFilePath(FilmProfileId.Provia);
            }
            if (!TestRequirements.Fixture(_output, lutPath, "official LUT")) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 1600, DecodeFullResolution: false));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            int width = image.Width;
            int height = image.Height;
            byte[] error = new byte[2048];
            byte[] lutBytes = File.ReadAllBytes(lutPath);
            Assert.Equal(
                GreyCardNative.Ok,
                GreyCardNative.gc_lut_set(
                    engine.HandleForTests, (uint)FilmProfileId.Provia, lutBytes,
                    (UIntPtr)lutBytes.Length, error, (UIntPtr)error.Length));

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                LutStrength = 100f,
                ColorChrome = EffectStrength.Strong,
                ColorChromeBlue = EffectStrength.Weak
            };
            int SetEdit(RawEditParameters e)
            {
                string json = GreyCardEditMapper.ToJson(
                    e, baseLiftEv: 0f, frameAspect: (float)width / height);
                byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
                return GreyCardNative.gc_edit_set_json(
                    engine.HandleForTests, jsonBytes, (UIntPtr)jsonBytes.Length,
                    error, (UIntPtr)error.Length);
            }
            Assert.Equal(GreyCardNative.Ok, SetEdit(edit));
            float[] linear = ReadLinear(engine.HandleForTests, image, width, height);

            IntPtr Create(uint mode)
            {
                var create = new GreyCardNative.GcViewportCreate
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCreate>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Mode = mode
                };
                int code = GreyCardNative.gc_viewport_create(
                    engine.HandleForTests, ref create, out IntPtr viewport,
                    error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
                Assert.NotEqual(IntPtr.Zero, viewport);
                var source = new GreyCardNative.GcViewportSource
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportSource>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Width = (uint)width,
                    Height = (uint)height,
                    Role = 0
                };
                var pin = GCHandle.Alloc(linear, GCHandleType.Pinned);
                try
                {
                    code = GreyCardNative.gc_viewport_set_source(
                        viewport, ref source, pin.AddrOfPinnedObject(),
                        (UIntPtr)(linear.Length * 4), error, (UIntPtr)error.Length);
                }
                finally
                {
                    pin.Free();
                }
                Assert.Equal(GreyCardNative.Ok, code);
                return viewport;
            }

            byte[] Render(IntPtr viewport, int tw, int th)
            {
                var info = new GreyCardNative.GcViewportInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                var pixels = new byte[tw * th * 4];
                var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    int code = GreyCardNative.gc_viewport_render(
                        viewport, engine.HandleForTests, pin.AddrOfPinnedObject(),
                        (UIntPtr)pixels.Length, ref info, error, (UIntPtr)error.Length);
                    Assert.Equal(GreyCardNative.Ok, code);
                }
                finally
                {
                    pin.Free();
                }
                return pixels;
            }

            void SetView(IntPtr viewport, float zoom, float cx, float cy, uint flags, int tw, int th)
            {
                var view = new GreyCardNative.GcViewportView
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportView>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    TargetWidth = (uint)tw,
                    TargetHeight = (uint)th,
                    Zoom = zoom,
                    CenterX = cx,
                    CenterY = cy,
                    Flags = flags
                };
                int code = GreyCardNative.gc_viewport_set_view(
                    viewport, ref view, error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
            }

            int MaxCode(byte[] a, byte[] b)
            {
                int max = 0;
                for (int i = 0; i < a.Length; i += 4)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        max = Math.Max(max, Math.Abs(a[i + k] - b[i + k]));
                    }
                }
                return max;
            }

            IntPtr single = Create(1);
            IntPtr two = Create(2);
            try
            {
                var singleMemory = new GreyCardNative.GcViewportMemory
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                var twoMemory = new GreyCardNative.GcViewportMemory
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                Assert.Equal(GreyCardNative.Ok,
                    GreyCardNative.gc_viewport_memory(single, ref singleMemory));
                Assert.Equal(GreyCardNative.Ok,
                    GreyCardNative.gc_viewport_memory(two, ref twoMemory));
                _output.WriteLine(
                    "single memory: total {0} B (intermediate {1} B)",
                    singleMemory.TotalBytes, singleMemory.IntermediateBytes);
                _output.WriteLine(
                    "two-pass memory: total {0} B (intermediate {1} B)",
                    twoMemory.TotalBytes, twoMemory.IntermediateBytes);
                Assert.Equal(0UL, singleMemory.IntermediateBytes);
                Assert.True(twoMemory.IntermediateBytes >= twoMemory.SourceBytes);
                Assert.True(twoMemory.TotalBytes > singleMemory.TotalBytes);

                int max = MaxCode(Render(single, width, height), Render(two, width, height));
                _output.WriteLine("base view: two-pass vs single-pass max {0} codes", max);
                Assert.True(max <= 1, $"base view differs by {max} codes");

                SetView(single, 1f, width / 2f + 16f, height / 2f - 12f, 0, width, height);
                SetView(two, 1f, width / 2f + 16f, height / 2f - 12f, 0, width, height);
                max = MaxCode(Render(single, width, height), Render(two, width, height));
                _output.WriteLine("whole-pixel pan: two-pass vs single-pass max {0} codes", max);
                Assert.True(max <= 1, $"pan differs by {max} codes");

                SetView(single, 2f, width / 2f + 5f, height / 2f + 3f,
                    GreyCardNative.ViewportViewBlocks, width, height);
                SetView(two, 2f, width / 2f + 5f, height / 2f + 3f,
                    GreyCardNative.ViewportViewBlocks, width, height);
                max = MaxCode(Render(single, width, height), Render(two, width, height));
                _output.WriteLine("2:1 magnified block: two-pass vs single-pass max {0} codes", max);
                Assert.True(max <= 1, $"zoom differs by {max} codes");

                SetView(single, 1f, width / 2f, height / 2f, 0, width, height);
                SetView(two, 1f, width / 2f, height / 2f, 0, width, height);
                edit.ExposureEv += 0.4f;
                Assert.Equal(GreyCardNative.Ok, SetEdit(edit));
                max = MaxCode(Render(single, width, height), Render(two, width, height));
                _output.WriteLine("exposure +0.4: two-pass vs single-pass max {0} codes", max);
                Assert.True(max <= 1, $"develop change differs by {max} codes");

                // A window smaller than the source: pass A shades the
                // region the window shows, not the whole picture, and
                // still agrees with the single pass. Whole-pixel centers,
                // the exact-sampling gate: a half-pixel one differs by the
                // split's documented composition order, not by the region.
                float cx = MathF.Round(width / 2f);
                float cy = MathF.Round(height / 2f);
                SetView(single, 1f, cx, cy, 0, 800, 600);
                SetView(two, 1f, cx, cy, 0, 800, 600);
                max = MaxCode(Render(single, 800, 600), Render(two, 800, 600));
                _output.WriteLine("window smaller than the source: two-pass vs single-pass max {0} codes", max);
                Assert.True(max <= 1, $"the window differs by {max} codes");

                // A far pan leaves the region pass A shaded: it is drawn again.
                SetView(single, 1f, cx + 420f, cy + 210f, 0, 800, 600);
                SetView(two, 1f, cx + 420f, cy + 210f, 0, 800, 600);
                max = MaxCode(Render(single, 800, 600), Render(two, 800, 600));
                _output.WriteLine("far pan at the window: two-pass vs single-pass max {0} codes", max);
                Assert.True(max <= 1, $"the panned window differs by {max} codes");
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(single);
                GreyCardNative.gc_viewport_destroy(two);
            }
        }

        /// <summary>Stage 3: the shader's final writes carry the host
        /// bitmap's BGRA order (<c>GcViewportInfo.format</c> = 2), proved on
        /// a synthetic red/blue source with no RAW fixture and no official
        /// LUT: the red half of the source lands in the frame's red slot
        /// (byte 2) and the blue half in byte 0. An RGBA frame would put
        /// them the other way round, so this is the channel-order contract
        /// the host's removed CPU swap relied on.</summary>
        [Fact]
        public async Task TheViewportFrameIsTheBitmapBgraOrder()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            var adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !TestRequirements.Gpu(
                    _output, "usable viewport adapter",
                    adapter.Present && adapter.ShaderCompiled)) return;

            await using var engine = new GreyCardRenderEngine();
            Assert.True(engine.Capabilities.IsAvailable);

            const int w = 16, h = 8;
            var source = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    bool red = x < w / 2;
                    source[i] = red ? 0.8f : 0.05f;
                    source[i + 1] = 0.05f;
                    source[i + 2] = red ? 0.05f : 0.8f;
                }
            }

            Assert.Equal(GreyCardNative.Ok, SetSyntheticEdit(engine.HandleForTests,
                new RawEditParameters { FilmProfile = FilmProfileId.Neutral, LutStrength = 0f },
                (float)w / h));
            IntPtr viewport = CreateSyntheticViewport(engine.HandleForTests, mode: 1);
            try
            {
                UploadSyntheticSource(viewport, source, w, h);
                SetSyntheticView(viewport, w, h, 1f, w / 2f, h / 2f, 0);
                var info = new GreyCardNative.GcViewportInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                var frame = new byte[w * h * 4];
                Assert.Equal(GreyCardNative.Ok,
                    RenderSynthetic(viewport, engine.HandleForTests, frame, ref info));
                Assert.Equal((ulong)(w * h * 4), info.RequiredSize);
                // The host bitmap is Bgra8888: the FFI names that order, and
                // the old RGBA order is the one the host now refuses.
                Assert.Equal(GreyCardNative.ViewportPixelFormatBgra8, info.Format);
                Assert.NotEqual(GreyCardNative.ViewportPixelFormatRgba8, info.Format);

                (double Blue, double Red) Mean(int x0, int x1)
                {
                    double blue = 0, red = 0;
                    int n = 0;
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = x0; x < x1; x++)
                        {
                            int i = (y * w + x) * 4;
                            blue += frame[i];
                            red += frame[i + 2];
                            n++;
                        }
                    }
                    return (blue / n, red / n);
                }

                var redSource = Mean(0, w / 2);
                var blueSource = Mean(w / 2, w);
                _output.WriteLine(
                    "red source half: B {0:F1} R {1:F1}; blue source half: B {2:F1} R {3:F1}",
                    redSource.Blue, redSource.Red, blueSource.Blue, blueSource.Red);
                // BGRA in the caller's buffer: byte 0 is blue, byte 2 is red.
                Assert.True(redSource.Red > redSource.Blue + 20,
                    $"a red source wrote R {redSource.Red:F1} vs B {redSource.Blue:F1}");
                Assert.True(blueSource.Blue > blueSource.Red + 20,
                    $"a blue source wrote B {blueSource.Blue:F1} vs R {blueSource.Red:F1}");
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>Stage 3 follow-up: a pass-A redraw keeps the
        /// intermediate it already holds. The vendored Rust test
        /// <c>a_pass_a_redraw_reuses_the_intermediate</c> counts the
        /// allocations; the C# side cannot see the transient, so this pins
        /// what the ABI does expose: the reported intermediate and total GPU
        /// bytes stay flat across pass-A misses instead of accumulating with
        /// every redraw.</summary>
        [Fact]
        public async Task APassARedrawKeepsTheReportedIntermediateStable()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            var adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !TestRequirements.Gpu(
                    _output, "usable two-pass viewport adapter",
                    adapter.Present && adapter.ShaderCompiled &&
                    adapter.Float16Renderable && adapter.Float16Filterable)) return;

            await using var engine = new GreyCardRenderEngine();
            Assert.True(engine.Capabilities.IsAvailable);
            const int w = 128, h = 96;
            var source = new float[w * h * 3];
            for (int i = 0; i < source.Length; i++) source[i] = 0.02f + (i % 61) * 0.01f;

            var edit = new RawEditParameters { FilmProfile = FilmProfileId.Neutral, LutStrength = 0f };
            Assert.Equal(GreyCardNative.Ok,
                SetSyntheticEdit(engine.HandleForTests, edit, (float)w / h));
            IntPtr viewport = CreateSyntheticViewport(engine.HandleForTests, mode: 2);
            try
            {
                UploadSyntheticSource(viewport, source, w, h);
                SetSyntheticView(viewport, w, h, 1f, w / 2f, h / 2f, 0);
                var info = new GreyCardNative.GcViewportInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                var frame = new byte[w * h * 4];
                Assert.Equal(GreyCardNative.Ok,
                    RenderSynthetic(viewport, engine.HandleForTests, frame, ref info));
                GreyCardNative.GcViewportMemory first = QuerySyntheticMemory(viewport);
                Assert.True(first.IntermediateBytes > 0, "the two-pass viewport has no intermediate");
                _output.WriteLine(
                    "intermediate {0} B, total {1} B after the first two-pass frame",
                    first.IntermediateBytes, first.TotalBytes);

                // The report tracks the intermediate itself: a source of
                // another size needs another one, so the flat numbers below
                // are not a constant the query always returns.
                const int halfW = 64, halfH = 48;
                var smaller = new float[halfW * halfH * 3];
                for (int i = 0; i < smaller.Length; i++) smaller[i] = 0.02f + (i % 43) * 0.01f;
                UploadSyntheticSource(viewport, smaller, halfW, halfH);
                SetSyntheticView(viewport, halfW, halfH, 1f, halfW / 2f, halfH / 2f, 0);
                Assert.Equal(GreyCardNative.Ok,
                    RenderSynthetic(viewport, engine.HandleForTests, new byte[halfW * halfH * 4], ref info));
                GreyCardNative.GcViewportMemory resized = QuerySyntheticMemory(viewport);
                Assert.NotEqual(first.IntermediateBytes, resized.IntermediateBytes);

                UploadSyntheticSource(viewport, source, w, h);
                SetSyntheticView(viewport, w, h, 1f, w / 2f, h / 2f, 0);
                Assert.Equal(GreyCardNative.Ok,
                    RenderSynthetic(viewport, engine.HandleForTests, frame, ref info));
                Assert.Equal(first.IntermediateBytes, QuerySyntheticMemory(viewport).IntermediateBytes);

                // Exposure is a look field pass A keeps: each step is a
                // pass-A cache miss and a redraw of the intermediate.
                for (int i = 1; i <= 4; i++)
                {
                    edit.ExposureEv = 0.1f * i;
                    Assert.Equal(GreyCardNative.Ok,
                        SetSyntheticEdit(engine.HandleForTests, edit, (float)w / h));
                    Assert.Equal(GreyCardNative.Ok,
                        RenderSynthetic(viewport, engine.HandleForTests, frame, ref info));
                    GreyCardNative.GcViewportMemory next = QuerySyntheticMemory(viewport);
                    _output.WriteLine(
                        "after pass-A miss {0}: intermediate {1} B, total {2} B",
                        i, next.IntermediateBytes, next.TotalBytes);
                    Assert.Equal(first.IntermediateBytes, next.IntermediateBytes);
                    Assert.Equal(first.TotalBytes, next.TotalBytes);
                }
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        /// <summary>Stage 3: the viewport's frame is the CPU single-pass
        /// preview in the host bitmap's order, on a tiny image. The native
        /// shader writes BGRA, so the two byte arrays compare as they are
        /// (the pre-Stage-3 test had to swap the GPU's channels first).</summary>
        [Fact]
        public async Task TheViewportBgraFrameMatchesTheCpuPreviewOnATinyImage()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            var adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !TestRequirements.Gpu(
                    _output, "usable viewport adapter",
                    adapter.Present && adapter.ShaderCompiled)) return;
            string? root = Environment.GetEnvironmentVariable("FUJIFY_ASSET_ROOT");
            if (string.IsNullOrWhiteSpace(root) ||
                !Directory.Exists(Path.Combine(root, "test_files")))
            {
                root = FindRepoRoot();
            }
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 64, DecodeFullResolution: false));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            int width = image.Width;
            int height = image.Height;

            float[] linear = ReadLinear(engine.HandleForTests, image, width, height);
            byte[] cpu = RenderCpu(engine.HandleForTests, image, width, height);

            IntPtr viewport = CreateSyntheticViewport(engine.HandleForTests, mode: 1);
            try
            {
                UploadSyntheticSource(viewport, linear, width, height);
                SetSyntheticView(viewport, width, height, 1f, width / 2f, height / 2f, 0);
                var info = new GreyCardNative.GcViewportInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                var gpu = new byte[width * height * 4];
                Assert.Equal(GreyCardNative.Ok,
                    RenderSynthetic(viewport, engine.HandleForTests, gpu, ref info));
                Assert.Equal(GreyCardNative.ViewportPixelFormatBgra8, info.Format);

                int max = 0;
                for (int i = 0; i < gpu.Length; i += 4)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        max = Math.Max(max, Math.Abs(gpu[i + k] - cpu[i + k]));
                    }
                }
                var (mean, _, maxDelta) = ImageMetrics.DeltaE2000WithMax(gpu, cpu, width, height);
                _output.WriteLine(
                    "tiny {0}x{1} viewport vs CPU preview: dE00 mean {2:F4} max {3:F4}, ch max {4}",
                    width, height, mean, maxDelta, max);
                Assert.True(max <= 1, $"the viewport differs from the CPU preview by {max} codes");
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        private static int SetSyntheticEdit(
            IntPtr engine, RawEditParameters edit, float frameAspect)
        {
            string json = GreyCardEditMapper.ToJson(edit, baseLiftEv: 0f, frameAspect: frameAspect);
            byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
            byte[] error = new byte[2048];
            return GreyCardNative.gc_edit_set_json(
                engine, jsonBytes, (UIntPtr)jsonBytes.Length,
                error, (UIntPtr)error.Length);
        }

        private static IntPtr CreateSyntheticViewport(IntPtr engine, uint mode)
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

        private static void UploadSyntheticSource(
            IntPtr viewport, float[] rgb, int width, int height)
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

        private static void SetSyntheticView(
            IntPtr viewport, int targetWidth, int targetHeight, float zoom,
            float centerX, float centerY, uint flags)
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

        private static int RenderSynthetic(
            IntPtr viewport, IntPtr engine, byte[] pixels,
            ref GreyCardNative.GcViewportInfo info)
        {
            byte[] error = new byte[2048];
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                return GreyCardNative.gc_viewport_render(
                    viewport, engine, pin.AddrOfPinnedObject(), (UIntPtr)pixels.Length,
                    ref info, error, (UIntPtr)error.Length);
            }
            finally
            {
                pin.Free();
            }
        }

        private static GreyCardNative.GcViewportMemory QuerySyntheticMemory(IntPtr viewport)
        {
            var memory = new GreyCardNative.GcViewportMemory
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            Assert.Equal(GreyCardNative.Ok, GreyCardNative.gc_viewport_memory(viewport, ref memory));
            return memory;
        }

        private static float[] ReadLinear(IntPtr engine, GreyCardOpenImage image, int width, int height)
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
                    (UIntPtr)(pixels.Length * 4), ref info, error, (UIntPtr)error.Length);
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

        private static byte[] RenderCpu(IntPtr engine, GreyCardOpenImage image, int width, int height)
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
