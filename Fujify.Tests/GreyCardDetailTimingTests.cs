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
    /// S19 desktop measurement. Gated by FUJIFY_S19_TIMING=1 because the
    /// 45 MP buffers are large; the stage export is diagnostic only and
    /// the app never calls it. Run it in Release for the report.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardDetailTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardDetailTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void Stages_At12And24And45Megapixels()
        {
            if (Environment.GetEnvironmentVariable("FUJIFY_S19_TIMING") != "1") return;
            if (!GreyCardNative.IsAvailable) return;

            (string Name, int Width, int Height)[] sizes =
            {
                ("12 MP", 4000, 3000),
                ("24 MP", 6000, 4000),
                ("45 MP", 8192, 5472)
            };

            (string Name, uint Stage, float Amount, float Radius)[] stages =
            {
                ("copy baseline", GreyCardNative.DebugStageCopy, 0f, 0f),
                ("texture", GreyCardNative.DebugStageTexture, 0.8f, 0f),
                ("clarity", GreyCardNative.DebugStageClarity, 0.8f, 0f),
                ("structure", GreyCardNative.DebugStageStructure, 0.8f, 0f),
                ("defringe", GreyCardNative.DebugStageDefringe, 0.8f, 0f),
                ("denoise", GreyCardNative.DebugStageDenoise, 2.5f, 0f),
                ("output sharpen", GreyCardNative.DebugStageOutputSharpen, 1.5f, 1.2f)
            };

            foreach (var (name, width, height) in sizes)
            {
                var buffer = new float[width * height * 3];
                _output.WriteLine(
                    "S19 timing {0} ({1}x{2}), buffer {3:F1} MB",
                    name, width, height, buffer.Length * sizeof(float) / 1048576.0);

                foreach (var (stageName, stage, amount, radius) in stages)
                {
                    FillScene(buffer, width, height);
                    WarmUp(stage);
                    var (ms, peakDelta) = RunStage(buffer, width, height, stage, amount, radius);
                    _output.WriteLine(
                        "S19 timing {0} {1}: {2:F1} ms, peak working set +{3:F1} MB",
                        name, stageName, ms, peakDelta);
                }
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            }
        }

        private static void WarmUp(uint stage)
        {
            int w = 320, h = 240;
            var buffer = new float[w * h * 3];
            FillScene(buffer, w, h);
            RunStage(buffer, w, h, stage, 1f, 1.2f);
        }

        private static void FillScene(float[] buffer, int width, int height)
        {
            uint seed = 0x9E37_79B9;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 3;
                    seed = seed * 1_664_525 + 1_013_904_223;
                    float noise = ((seed >> 8) / 16_777_215f - 0.5f) * 0.05f;
                    float grating = 0.06f * MathF.Sin(2f * MathF.PI * x / 7f)
                                  + 0.10f * MathF.Sin(2f * MathF.PI * x / 53f);
                    float edge = ((x / 97 + y / 61) % 2 == 0) ? 0.08f : -0.08f;
                    float v = Math.Clamp(0.18f + noise + grating + edge, 0.002f, 0.95f);
                    buffer[i] = v;
                    buffer[i + 1] = v;
                    buffer[i + 2] = v;
                }
            }
        }

        private static (double Milliseconds, double PeakDeltaMb) RunStage(
            float[] buffer, int width, int height, uint stage, float amount, float radius)
        {
            var desc = new GreyCardNative.GcDebugStageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugStageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = (uint)width,
                Height = (uint)height,
                Stage = stage,
                Amount = amount,
                Radius = radius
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