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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S32.4 desktop measurement of the straighten/keystone geometry
    /// stage. Gated by FUJIFY_S32_GEOMETRY_TIMING=1 because the 45 MP
    /// buffers are large; the stage export is diagnostic only.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardGeometryTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardGeometryTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void GeometryStage_At12And24And45Megapixels()
        {
            if (Environment.GetEnvironmentVariable("FUJIFY_S32_GEOMETRY_TIMING") != "1") return;
            if (!GreyCardNative.IsAvailable) return;

            (string Name, int Width, int Height)[] sizes =
            {
                ("12 MP", 4000, 3000),
                ("24 MP", 6000, 4000),
                ("45 MP", 8192, 5472)
            };

            foreach (var (name, width, height) in sizes)
            {
                var buffer = new float[width * height * 3];
                FillWorking(buffer, width, height);
                WarmUp();
                var (ms, peak) = RunStage(buffer, width, height, 5f, 10f);
                _output.WriteLine(
                    "S32 geometry timing {0} ({1}x{2}), buffer {3:F1} MB: {4:F1} ms, peak working set +{5:F1} MB",
                    name, width, height, buffer.Length * sizeof(float) / 1048576.0, ms, peak);
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            }
        }

        private static void WarmUp()
        {
            var buffer = new float[320 * 240 * 3];
            FillWorking(buffer, 320, 240);
            RunStage(buffer, 320, 240, 5f, 10f);
        }

        private static void FillWorking(float[] buffer, int width, int height)
        {
            uint seed = 0x0BAD_F00D;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 3;
                    seed = seed * 1_664_525 + 1_013_904_223;
                    float noise = ((seed >> 8) / 16_777_215f - 0.5f) * 0.03f;
                    float grating = 0.03f * MathF.Sin(2f * MathF.PI * x / 9f);
                    float v = Math.Clamp(0.25f + noise + grating, 0.01f, 0.9f);
                    buffer[i] = v;
                    buffer[i + 1] = v;
                    buffer[i + 2] = v;
                }
            }
        }

        private static (double Milliseconds, double PeakDeltaMb) RunStage(
            float[] buffer, int width, int height, float angle, float vertical)
        {
            var desc = new GreyCardNative.GcDebugStageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugStageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = (uint)width,
                Height = (uint)height,
                Stage = GreyCardNative.DebugStageGeometry,
                Amount = angle,
                Radius = vertical
            };
            byte[] error = new byte[1024];
            long before = Environment.WorkingSet;
            long peak = before;
            using var stop = new CancellationTokenSource();
            Task sampler = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    long ws = Environment.WorkingSet;
                    if (ws > peak) peak = ws;
                    Thread.Sleep(2);
                }
            });

            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            var watch = Stopwatch.StartNew();
            int code;
            try
            {
                code = GreyCardNative.gc_debug_stage(
                    ref desc, handle.AddrOfPinnedObject(), (UIntPtr)buffer.Length,
                    error, (UIntPtr)error.Length);
            }
            finally
            {
                watch.Stop();
                handle.Free();
                stop.Cancel();
                sampler.Wait();
            }

            Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
            return (watch.Elapsed.TotalMilliseconds, (peak - before) / 1048576.0);
        }
    }
}