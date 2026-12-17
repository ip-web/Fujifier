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
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S26 measurements: the export rail's time and peak working-set
    /// delta at 12, 24 and 45 MP for Full, 4096 and 2048, over a
    /// synthetic linear picture (no RAW decode). Gated by
    /// FUJIFY_S26_TIMING=1. The reported peak includes the caller's
    /// 12-byte-a-pixel source picture and the 16-bit output.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardExportTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardExportTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void TimeAndPeakWorkingSet()
        {
            if (Environment.GetEnvironmentVariable("FUJIFY_S26_TIMING") != "1") return;
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            var sizes = new (string Name, int W, int H)[]
            {
                ("12 MP", 4000, 3000),
                ("24 MP", 6000, 4000),
                ("45 MP", 8192, 5472)
            };
            foreach (var (name, w, h) in sizes)
            {
                float[] linear = Synthetic(w, h);
                foreach (int edge in new[] { 0, 4096, 2048 })
                {
                    using var engine = new GreyCardRenderEngine();
                    var (code, ms, peak) = Run(engine, linear, w, h, edge);
                    Assert.Equal(GreyCardNative.Ok, code);
                    _output.WriteLine(
                        "{0} {1,4} {2,3}MP: {3,8:F0} ms, peak WS delta {4,7:F0} MB " +
                        "(source {5:F0} MB)",
                        name, edge == 0 ? "Full" : edge.ToString(), w * h / 1_000_000,
                        ms, peak / (1024.0 * 1024.0), linear.Length * 4.0 / (1024 * 1024));
                }
            }
        }

        private static (int Code, double Ms, long Peak) Run(
            GreyCardRenderEngine engine, float[] linear, int w, int h, int edge)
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
                Format = GreyCardNative.ExportRgb16,
                Quality = 95,
                LongEdge = (uint)edge,
                Space = GreyCardNative.SpaceSrgb,
                Sharpen = GreyCardNative.SharpenStandard,
                Flags = GreyCardNative.ExportEmbedProfile | GreyCardNative.ExportDither
            };
            byte[] error = new byte[2048];
            long baseline = Process.GetCurrentProcess().WorkingSet64;
            long peak = baseline;
            using var stop = new ManualResetEventSlim();
            var sampler = new Thread(() =>
            {
                while (!stop.IsSet)
                {
                    long now = Process.GetCurrentProcess().WorkingSet64;
                    if (now > peak) peak = now;
                    Thread.Sleep(5);
                }
            })
            { IsBackground = true };
            sampler.Start();
            var watch = Stopwatch.StartNew();
            int code;
            var src = GCHandle.Alloc(linear, GCHandleType.Pinned);
            try
            {
                var (tw, th) = ExportResampler.TargetSize(w, h, edge);
                byte[] buffer = new byte[(long)tw * th * 3 * 2];
                var dst = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                try
                {
                    desc.DstPixels = dst.AddrOfPinnedObject();
                    desc.DstLen = (UIntPtr)(ulong)buffer.Length;
                    code = GreyCardNative.gc_debug_export_linear(
                        engine.HandleForTests, ref desc, (uint)w, (uint)h,
                        src.AddrOfPinnedObject(), (UIntPtr)((ulong)linear.Length * 4),
                        1, ref info, error, (UIntPtr)error.Length);
                }
                finally
                {
                    dst.Free();
                }
            }
            finally
            {
                src.Free();
            }
            watch.Stop();
            stop.Set();
            sampler.Join();
            return (code, watch.Elapsed.TotalMilliseconds, peak - baseline);
        }

        private static float[] Synthetic(int w, int h)
        {
            var data = new float[checked((int)((long)w * h * 3))];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float v = 0.03f + 0.75f * (x / (float)w);
                    float grating = ((x / 3 + y / 3) % 2 == 0) ? 0.04f : -0.04f;
                    int i = (y * w + x) * 3;
                    data[i] = v;
                    data[i + 1] = v + grating * 0.5f;
                    data[i + 2] = v - grating * 0.5f;
                }
            }
            return data;
        }
    }
}