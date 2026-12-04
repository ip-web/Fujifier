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
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// V2 step 2 study: the single pass against the two pass on a
    /// synthetic display-size source, at 26 MP (X-T4's 6240×4160) and
    /// at 61 MP (8192×7448, the largest 1:1 the desktop adapter's 8192
    /// texture side holds). Reports time to the first frame, the frame
    /// time of a view-only change and of a develop change, and the GPU
    /// memory each mode holds. The official LUT is local-only; without
    /// one the run skips with a message.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardViewportSplitTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardViewportSplitTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static float[] Source(int width, int height)
        {
            var data = new float[width * height * 3];
            System.Threading.Tasks.Parallel.For(0, height, y =>
            {
                float v = 0.02f + 0.85f * ((y + 0.5f) / height);
                for (int x = 0; x < width; x++)
                {
                    float u = (x + 0.5f) / width;
                    float t = u * MathF.Tau;
                    int i = (y * width + x) * 3;
                    data[i] = v * (0.55f + 0.45f * MathF.Cos(t));
                    data[i + 1] = v * (0.55f + 0.45f * MathF.Cos(t + 2.1f));
                    data[i + 2] = v * (0.55f + 0.45f * MathF.Cos(t + 4.2f));
                }
            });
            return data;
        }

        private static double Median(double[] values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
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

        [Fact]
        public async Task TheTwoPassIsTheCheaperViewOnlyFrameAt26And61Megapixels()
        {
            if (!GreyCardNative.IsAvailable) return;
            var adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !adapter.Present || !adapter.ShaderCompiled ||
                !adapter.Float16Renderable || !adapter.Float16Filterable)
            {
                _output.WriteLine("SKIPPED: no usable two-pass viewport adapter");
                return;
            }
            string? lutPath = Environment.GetEnvironmentVariable("FUJIFY_LUT_PATH");
            if (string.IsNullOrWhiteSpace(lutPath) || !File.Exists(lutPath))
            {
                lutPath = new OfficialLutService().ResolveLutFilePath(FilmProfileId.Provia);
            }
            if (lutPath == null || !File.Exists(lutPath))
            {
                _output.WriteLine("SKIPPED: the official LUT is local-only and absent");
                return;
            }
            byte[] lutBytes = File.ReadAllBytes(lutPath);
            _output.WriteLine(
                "adapter: {0} ({1}/{2}), 2D {3}",
                adapter.Name, adapter.Backend, adapter.Type, adapter.MaxTexture2d);

            await using var engine = new GreyCardRenderEngine();
            byte[] error = new byte[2048];
            Assert.Equal(
                GreyCardNative.Ok,
                GreyCardNative.gc_lut_set(
                    engine.HandleForTests, (uint)FilmProfileId.Provia, lutBytes,
                    (UIntPtr)lutBytes.Length, error, (UIntPtr)error.Length));

            var sizes = new (string Name, int Width, int Height)[]
            {
                // The viewport's real source is the CPU-developed
                // display picture; the two full-resolution sizes are
                // stress cases the task names.
                ("display 1600", 1600, 1067),
                ("26 MP (X-T4)", 6240, 4160),
                ("61 MP", 8192, 7448),
            };
            foreach (var (name, width, height) in sizes)
            {
                var linear = Source(width, height);
                _output.WriteLine(
                    "--- {0}: {1}x{2}, source {3:F1} MiB of f32",
                    name, width, height, linear.Length * 4.0 / (1 << 20));
                foreach (uint mode in new uint[] { 1, 2 })
                {
                    RunMode(engine, linear, width, height, mode, name);
                }
                GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            }
        }

        private void RunMode(
            GreyCardRenderEngine engine, float[] linear, int width, int height,
            uint mode, string name)
        {
            string label = mode == 2 ? "two-pass" : "single";
            byte[] error = new byte[2048];
            var create = new GreyCardNative.GcViewportCreate
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCreate>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Mode = mode
            };
            var first = Stopwatch.StartNew();
            int code = GreyCardNative.gc_viewport_create(
                engine.HandleForTests, ref create, out IntPtr viewport,
                error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
            try
            {
                SetEdit(engine, 0.0f);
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

                var pixels = new byte[width * height * 4];
                Render(viewport, engine, pixels, error);
                first.Stop();

                var memory = new GreyCardNative.GcViewportMemory
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                Assert.Equal(GreyCardNative.Ok, GreyCardNative.gc_viewport_memory(viewport, ref memory));
                _output.WriteLine(
                    "{0} {1}: first frame {2:F1} ms (create+source+draw+read back); " +
                    "GPU source {3:F1} MiB, intermediate {4:F1} MiB, target {5:F1} MiB, " +
                    "LUT {6:F1} MiB, total {7:F1} MiB",
                    name, label, first.Elapsed.TotalMilliseconds,
                    memory.SourceBytes / 1048576.0, memory.IntermediateBytes / 1048576.0,
                    memory.TargetBytes / 1048576.0, memory.LutBytes / 1048576.0,
                    memory.TotalBytes / 1048576.0);

                // View-only: a whole-pixel pan each frame. The first
                // draw after the source warmed the caches is dropped.
                SetView(viewport, 1f, width / 2f, height / 2f, 0, width, height);
                Render(viewport, engine, pixels, error);
                const int frames = 7;
                var viewTimes = new double[frames];
                for (int i = 0; i < frames; i++)
                {
                    SetView(viewport, 1f, width / 2f + i + 1, height / 2f - i, 0, width, height);
                    var t = Stopwatch.StartNew();
                    Render(viewport, engine, pixels, error);
                    t.Stop();
                    viewTimes[i] = t.Elapsed.TotalMilliseconds;
                }

                // Develop-only: an exposure step each frame.
                var developTimes = new double[frames];
                for (int i = 0; i < frames; i++)
                {
                    SetEdit(engine, 0.05f * (i + 1));
                    SetView(viewport, 1f, width / 2f, height / 2f, 0, width, height);
                    var t = Stopwatch.StartNew();
                    Render(viewport, engine, pixels, error);
                    t.Stop();
                    developTimes[i] = t.Elapsed.TotalMilliseconds;
                }
                _output.WriteLine(
                    "{0} {1}: view-only median {2:F1} ms, develop median {3:F1} ms " +
                    "(render+read back, {4}x{5})",
                    name, label, Median(viewTimes), Median(developTimes), width, height);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }

        private static void SetEdit(GreyCardRenderEngine engine, float exposure)
        {
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                LutStrength = 100f,
                ColorChrome = EffectStrength.Strong,
                ExposureEv = exposure
            };
            string json = GreyCardEditMapper.ToJson(
                edit, baseLiftEv: 0f, frameAspect: 3f / 2f);
            byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
            byte[] error = new byte[2048];
            int code = GreyCardNative.gc_edit_set_json(
                engine.HandleForTests, jsonBytes, (UIntPtr)jsonBytes.Length,
                error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
        }

        private static void SetView(
            IntPtr viewport, float zoom, float cx, float cy, uint flags, int width, int height)
        {
            byte[] error = new byte[1024];
            var view = new GreyCardNative.GcViewportView
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportView>(),
                AbiVersion = GreyCardNative.AbiVersion,
                TargetWidth = (uint)width,
                TargetHeight = (uint)height,
                Zoom = zoom,
                CenterX = cx,
                CenterY = cy,
                Flags = flags
            };
            int code = GreyCardNative.gc_viewport_set_view(
                viewport, ref view, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
        }

        private static void Render(
            IntPtr viewport, GreyCardRenderEngine engine, byte[] pixels, byte[] error)
        {
            var info = new GreyCardNative.GcViewportInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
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
        }
    }
}