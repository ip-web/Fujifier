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
using System.Runtime.InteropServices;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Part 2 study: the 100 % view of a 9504-wide source on the real device.
    /// It reports the device's 2D texture side, the plan at the full display
    /// size (whether the source would be reduced at all) and the softness of
    /// the drawn 100 % ROI against the CPU finish of the same picture. No
    /// pixel or timing threshold is asserted: the structural assertion is
    /// that a device at or past the source width plans the full display
    /// instead of reducing it; the numbers are for the measurement report.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardViewportDeviceLimitStudyTests : IClassFixture<GcAfterClassFixture>
    {
        private const int Width = 9504;
        private const int Height = 64;
        private const int TargetWidth = 1600;
        private const int TargetHeight = Height;
        private const int CenterX = 4000;
        private const int CenterY = Height / 2;

        private readonly ITestOutputHelper _output;

        public GreyCardViewportDeviceLimitStudyTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>A cheap 9504x64 picture with fine alternation: a reduced
        /// upload loses the alternation, a whole one keeps it.</summary>
        private static float[] Source()
        {
            var rgb = new float[Width * Height * 3];
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int i = (y * Width + x) * 3;
                    float fine = (x & 3) < 2 ? 0.85f : 0.15f;
                    float v = 0.1f + 0.35f * (x / (float)Width) + 0.4f * fine;
                    rgb[i] = v;
                    rgb[i + 1] = v * 0.75f + 0.1f;
                    rgb[i + 2] = v * 0.5f + 0.2f;
                }
            }
            return rgb;
        }

        /// <summary>Mean absolute luma step between horizontal neighbours:
        /// the softness proxy. A picture reduced by two roughly halves it.</summary>
        private static double MeanNeighbourDelta(
            byte[] rgba, int stride, int x0, int width, int height)
        {
            double sum = 0;
            long count = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = x0 + 1; x < x0 + width; x++)
                {
                    int i = (y * stride + x) * 4;
                    int j = i - 4;
                    int a = rgba[i] + rgba[i + 1] + rgba[i + 2];
                    int b = rgba[j] + rgba[j + 1] + rgba[j + 2];
                    sum += Math.Abs(a - b);
                    count++;
                }
            }
            return count == 0 ? 0 : sum / count;
        }

        private static byte[] Quantize(float[] finish, int width, int height)
        {
            var rgba = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
            {
                for (int k = 0; k < 3; k++)
                {
                    float v = finish[i * 3 + k];
                    rgba[i * 4 + k] = (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
                }
                rgba[i * 4 + 3] = 255;
            }
            return rgba;
        }

        [Fact]
        public void The9504WideSourceIsNotReducedOnADeviceAtTheAdapterLimit()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            GreyCardNative.GreyCardViewportAdapter? queried = GreyCardNative.QueryViewportAdapter();
            if (queried == null || !TestRequirements.Gpu(_output, "usable viewport adapter", queried.Present && queried.ShaderCompiled)) return;
            GreyCardNative.GreyCardViewportAdapter adapter = queried;

            GreyCardNative.GreyCardViewportPlan? plannedFull = GreyCardNative.PlanViewport(Width, 6336, 0);
            GreyCardNative.GreyCardViewportPlan? plannedEdge = GreyCardNative.PlanViewport(Width, 6336, 1600);
            Assert.NotNull(plannedFull);
            Assert.NotNull(plannedEdge);
            GreyCardNative.GreyCardViewportPlan full = plannedFull!;
            GreyCardNative.GreyCardViewportPlan edge = plannedEdge!;
            _output.WriteLine(
                "adapter '{0}' {1}/{2}: 2D texture side {3}",
                adapter.Name, adapter.Backend, adapter.Type, adapter.MaxTexture2d);
            _output.WriteLine(
                "9504x6336 full display: mode {0}, display {1}x{2}, intermediate {3} B, reason '{4}'",
                full.Mode, full.DisplayWidth, full.DisplayHeight,
                full.IntermediateBytes, full.Reason);
            _output.WriteLine(
                "9504x6336 at 1600 edge: mode {0}, display {1}x{2}, intermediate {3} B, reason '{4}'",
                edge.Mode, edge.DisplayWidth, edge.DisplayHeight,
                edge.IntermediateBytes, edge.Reason);

            Assert.True(full.DisplayWidth <= adapter.MaxTexture2d);
            Assert.True(full.DisplayHeight <= adapter.MaxTexture2d);
            if (adapter.MaxTexture2d >= Width)
            {
                // The device is at the adapter's limit and the adapter holds the
                // source width: the 100 % display is the source itself, so no
                // whole-factor reduction happens.
                Assert.NotEqual(GreyCardNative.GreyCardViewportMode.Cpu, full.Mode);
                Assert.Equal((uint)Width, full.DisplayWidth);
                Assert.Equal(6336u, full.DisplayHeight);
            }
            else
            {
                _output.WriteLine(
                    "SKIP: the device's {0} 2D side is below the {1} source width; " +
                    "the renderer reduces the upload, so the softness comparison is not at 1:1",
                    adapter.MaxTexture2d, Width);
            }

            var stopwatch = Stopwatch.StartNew();
            float[] source = Source();
            byte[] error = new byte[2048];
            using var engine = new GreyCardRenderEngine();
            IntPtr viewport = IntPtr.Zero;
            var create = new GreyCardNative.GcViewportCreate
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCreate>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Mode = 0
            };
            int code = GreyCardNative.gc_viewport_create(
                engine.HandleForTests, ref create, out viewport, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
            try
            {
                var sourceDesc = new GreyCardNative.GcViewportSource
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportSource>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Width = Width,
                    Height = Height,
                    Role = 0
                };
                var sourcePin = GCHandle.Alloc(source, GCHandleType.Pinned);
                try
                {
                    code = GreyCardNative.gc_viewport_set_source(
                        viewport, ref sourceDesc, sourcePin.AddrOfPinnedObject(),
                        (UIntPtr)(source.Length * sizeof(float)), error, (UIntPtr)error.Length);
                }
                finally
                {
                    sourcePin.Free();
                }
                Assert.Equal(GreyCardNative.Ok, code);

                var view = new GreyCardNative.GcViewportView
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportView>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    TargetWidth = TargetWidth,
                    TargetHeight = TargetHeight,
                    Zoom = 1f,
                    CenterX = CenterX,
                    CenterY = CenterY,
                    Flags = 0
                };
                Assert.Equal(
                    GreyCardNative.Ok,
                    GreyCardNative.gc_viewport_set_view(viewport, ref view, error, (UIntPtr)error.Length));

                var info = new GreyCardNative.GcViewportInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                var frame = new byte[TargetWidth * TargetHeight * 4];
                var framePin = GCHandle.Alloc(frame, GCHandleType.Pinned);
                try
                {
                    code = GreyCardNative.gc_viewport_render(
                        viewport, engine.HandleForTests, framePin.AddrOfPinnedObject(),
                        (UIntPtr)frame.Length, ref info, error, (UIntPtr)error.Length);
                }
                finally
                {
                    framePin.Free();
                }
                Assert.Equal(GreyCardNative.Ok, code);
                Assert.Equal((ulong)frame.Length, info.RequiredSize);
                stopwatch.Stop();

                // The CPU finish of the same picture, so the drawn 100 % ROI
                // has a reference at the source's own resolution.
                var desc = new GreyCardNative.GcDebugImageDesc
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageDesc>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Width = Width,
                    Height = Height,
                    Format = GreyCardNative.PixelF32RgbLinearWorking
                };
                var cpuInfo = new GreyCardNative.GcDebugImageInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                var finish = new float[Width * Height * 3];
                var finishPin = GCHandle.Alloc(finish, GCHandleType.Pinned);
                var inputPin = GCHandle.Alloc(source, GCHandleType.Pinned);
                try
                {
                    code = GreyCardNative.gc_debug_finish(
                        engine.HandleForTests, ref desc, inputPin.AddrOfPinnedObject(),
                        (UIntPtr)(source.Length * sizeof(float)), finishPin.AddrOfPinnedObject(),
                        (UIntPtr)(finish.Length * sizeof(float)), ref cpuInfo, error,
                        (UIntPtr)error.Length);
                }
                finally
                {
                    inputPin.Free();
                    finishPin.Free();
                }
                Assert.Equal(GreyCardNative.Ok, code);
                byte[] cpu = Quantize(finish, Width, Height);

                int roiX = CenterX - TargetWidth / 2;
                int max = 0;
                long sum = 0;
                for (int y = 0; y < TargetHeight; y++)
                {
                    for (int x = 0; x < TargetWidth; x++)
                    {
                        int gpu = (y * TargetWidth + x) * 4;
                        int reference = (y * Width + roiX + x) * 4;
                        for (int k = 0; k < 3; k++)
                        {
                            int delta = Math.Abs(frame[gpu + k] - cpu[reference + k]);
                            max = Math.Max(max, delta);
                            sum += delta;
                        }
                    }
                }
                double mean = sum / (double)(TargetWidth * TargetHeight * 3);
                double gpuGradient = MeanNeighbourDelta(
                    frame, TargetWidth, 0, TargetWidth, TargetHeight);
                double cpuGradient = MeanNeighbourDelta(
                    cpu, Width, roiX, TargetWidth, TargetHeight);
                _output.WriteLine(
                    "100 % ROI {0}x{1} of {2}x{3}: {4:F1} ms, GPU vs CPU finish max {5} codes, " +
                    "mean {6:F3}; neighbour gradient GPU {7:F3}, CPU {8:F3}, ratio {9:F3}",
                    TargetWidth, TargetHeight, Width, Height,
                    stopwatch.Elapsed.TotalMilliseconds, max, mean,
                    gpuGradient, cpuGradient,
                    cpuGradient == 0 ? 0 : gpuGradient / cpuGradient);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(viewport);
            }
        }
    }
}
