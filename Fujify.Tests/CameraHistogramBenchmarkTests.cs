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
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Opt-in measurement (not a gate): the cost of the shared BGRA binning and of a
    /// full preview grade with and without the live histogram, on a 720p frame.
    /// Run with: pwsh scripts/run-tests-batched.ps1 -Category Study -Class CameraHistogramBenchmarkTests
    /// </summary>
    [Trait("Category", "Study")]
    public sealed class CameraHistogramBenchmarkTests
    {
        private const int Width = 1280;
        private const int Height = 720;

        private readonly ITestOutputHelper _output;

        public CameraHistogramBenchmarkTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void BinningAndPreviewGrade_WithAndWithoutHistogram()
        {
            byte[] src = Pattern(Width, Height);
            byte[] dst = new byte[Width * Height * 4];
            var histogram = new PreviewHistogram();
            var (rowStep, colStep) = HistogramMath.SamplingSteps(Width, Height);

            // Shared binning alone: one strided pass over the finished frame.
            double fillMs = Measure(() =>
            {
                HistogramMath.Fill(
                    dst, Width, Height, Width * 4, rowStep, colStep,
                    histogram.Luma, histogram.R, histogram.G, histogram.B);
            }, iterations: 200);

            var renderer = new RealTimeFilmPreviewRenderer();
            renderer.RebuildCompositeLut(new RawEditParameters { FilmProfile = FilmProfileId.ClassicChrome });
            renderer.ApplyToPreviewBgra(src, Width, Height, dst); // warm up

            double withoutMs = Measure(
                () => renderer.ApplyToPreviewBgra(src, Width, Height, dst), iterations: 30);
            double withMs = Measure(
                () => renderer.ApplyToPreviewBgra(src, Width, Height, dst, histogram), iterations: 30);

            _output.WriteLine(
                $"frame {Width}x{Height}, sampled {Width / colStep}x{Height / rowStep} " +
                $"(step {rowStep}x{colStep})");
            _output.WriteLine($"HistogramMath.Fill: {fillMs:0.000} ms/pass");
            _output.WriteLine($"preview grade without histogram: {withoutMs:0.000} ms/frame");
            _output.WriteLine($"preview grade with histogram:    {withMs:0.000} ms/frame");
            _output.WriteLine($"delta: {withMs - withoutMs:0.000} ms/frame " +
                $"({(withoutMs > 0 ? (withMs - withoutMs) / withoutMs * 100.0 : 0):0.0}%)");

            Assert.True(fillMs > 0);
            Assert.True(withMs >= withoutMs * 0.9);
        }

        private static double Measure(Action action, int iterations)
        {
            for (int i = 0; i < 3; i++) action(); // warm up
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < iterations; i++) action();
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds / iterations;
        }

        private static byte[] Pattern(int width, int height)
        {
            var bgra = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int at = (y * width + x) * 4;
                    bgra[at] = (byte)((x * 7 + y * 3) & 0xFF);
                    bgra[at + 1] = (byte)((x * 11 + y * 5) & 0xFF);
                    bgra[at + 2] = (byte)((x * 13 + y * 17) & 0xFF);
                    bgra[at + 3] = 255;
                }
            }
            return bgra;
        }
    }
}
