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

namespace Fujify.Tests
{
    /// <summary>
    /// The shared measurement core of the S19/S21/S32/S33 diagnostic stage
    /// exports: the size table, the warm-up, the pinned working buffer and
    /// the working-set sampler. Each Study test keeps only its stage table
    /// and its deterministic fill.
    /// </summary>
    internal static class GreyCardStageTimingSupport
    {
        internal static readonly (string Name, int Width, int Height)[] Sizes =
        {
            ("12 MP", 4000, 3000),
            ("24 MP", 6000, 4000),
            ("45 MP", 8192, 5472)
        };

        internal static void WarmUp(
            uint stage, float amount, float radius, Action<float[], int, int> fill)
        {
            var buffer = new float[320 * 240 * 3];
            fill(buffer, 320, 240);
            RunStage(buffer, 320, 240, stage, amount, radius);
        }

        internal static (double Milliseconds, double PeakDeltaMb) RunStage(
            float[] buffer, int width, int height, uint stage, float amount, float radius = 0f)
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

        internal static void Collect()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
    }
}
