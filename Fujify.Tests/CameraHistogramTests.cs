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
using System.Linq;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The shared BGRA binning and the camera histogram handoff: the editor and the
    /// camera preview use the same 256-bin implementation, strided sampling matches
    /// an independent full-resolution reference, and the UI handoff is rate-limited
    /// and latest-wins. Fast and headless - no camera, no native library.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class CameraHistogramTests : IDisposable
    {
        private const int Bins = HistogramMath.BinCount;

        private readonly string _testDir =
            Path.Combine(Path.GetTempPath(), $"FujifyHistogram_{Guid.NewGuid():N}");

        public CameraHistogramTests()
        {
            Directory.CreateDirectory(_testDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_testDir)) Directory.Delete(_testDir, true);
            }
            catch { }
        }

        [Fact]
        public void Binning_UniformBlackAndClippedFrames_ShouldCountEveryPixel()
        {
            // Uniform mid grey: every channel lands in the same bin; luma 100.5 -> 100.
            var grey = HistogramMath.Build(Uniform(4, 4, b: 100, g: 100, r: 100));
            Assert.Equal(16, grey.R[100]);
            Assert.Equal(16, grey.G[100]);
            Assert.Equal(16, grey.B[100]);
            Assert.Equal(16, grey.Luma[100]);

            // Black frame: everything in bin 0 (alpha is ignored).
            var black = HistogramMath.Build(new byte[4 * 4 * 4]);
            Assert.Equal(16, black.Luma[0]);
            Assert.Equal(16, black.R[0]);
            Assert.Equal(16, black.G[0]);
            Assert.Equal(16, black.B[0]);

            // Clipped frame: 8 pure white + 8 pure black pixels stay in the end bins.
            byte[] clipped = new byte[4 * 4 * 4];
            for (int i = 0; i < 8; i++)
            {
                int at = i * 4;
                clipped[at] = 255;
                clipped[at + 1] = 255;
                clipped[at + 2] = 255;
                clipped[at + 3] = 255;
            }
            var clippedHist = HistogramMath.Build(clipped);
            Assert.Equal(8, clippedHist.Luma[0]);
            Assert.Equal(8, clippedHist.Luma[255]);
            Assert.Equal(8, clippedHist.R[255]);
            Assert.Equal(16, clippedHist.R.Sum());

            // Pure red exercises the Rec.709 weights: 0.2126 * 255 + 0.5 -> 54.
            var red = HistogramMath.Build(Uniform(2, 2, b: 0, g: 0, r: 255));
            Assert.Equal(4, red.R[255]);
            Assert.Equal(4, red.G[0]);
            Assert.Equal(4, red.B[0]);
            Assert.Equal(4, red.Luma[54]);
        }

        [Fact]
        public void Binning_StridedSampling_ShouldMatchAFullResolutionReference()
        {
            const int width = 37;
            const int height = 23;
            const int rowStep = 3;
            const int colStep = 2;
            byte[] frame = Pattern(width, height);

            var luma = new int[Bins];
            var r = new int[Bins];
            var g = new int[Bins];
            var b = new int[Bins];
            HistogramMath.Fill(frame, width, height, width * 4, rowStep, colStep, luma, r, g, b);

            // Independent reference over exactly the sampled coordinates.
            var refLuma = new int[Bins];
            var refR = new int[Bins];
            var refG = new int[Bins];
            var refB = new int[Bins];
            for (int y = 0; y < height; y += rowStep)
            {
                for (int x = 0; x < width; x += colStep)
                {
                    int at = (y * width + x) * 4;
                    byte bb = frame[at];
                    byte gg = frame[at + 1];
                    byte rr = frame[at + 2];
                    refB[bb]++;
                    refG[gg]++;
                    refR[rr]++;
                    refLuma[(int)(0.2126 * rr + 0.7152 * gg + 0.0722 * bb + 0.5)]++;
                }
            }

            Assert.Equal(refLuma, luma);
            Assert.Equal(refR, r);
            Assert.Equal(refG, g);
            Assert.Equal(refB, b);
            Assert.Equal(
                ((width + colStep - 1) / colStep) * ((height + rowStep - 1) / rowStep),
                luma.Sum());

            // A constant frame keeps its distribution under sampling: every sampled
            // pixel lands in the same channel bins, so no bin is biased.
            int samples = ((width + colStep - 1) / colStep) * ((height + rowStep - 1) / rowStep);
            HistogramMath.Fill(
                Uniform(width, height, b: 30, g: 120, r: 200),
                width, height, width * 4, rowStep, colStep, luma, r, g, b);
            Assert.Equal(samples, r[200]);
            Assert.Equal(samples, g[120]);
            Assert.Equal(samples, b[30]);
            Assert.Equal(samples, luma.Sum());

            // Invalid geometry clears instead of keeping the previous frame's bins.
            HistogramMath.Fill(Array.Empty<byte>(), 0, 0, 0, 1, 1, luma, r, g, b);
            Assert.All(luma, v => Assert.Equal(0, v));
            Assert.All(r, v => Assert.Equal(0, v));
        }

        [Fact]
        public void SamplingSteps_ShouldKeepTheSampledLongEdgeNearTheTarget()
        {
            Assert.Equal((1, 1), HistogramMath.SamplingSteps(320, 240));
            Assert.Equal((2, 2), HistogramMath.SamplingSteps(480, 360));
            Assert.Equal((4, 4), HistogramMath.SamplingSteps(1280, 720));
            Assert.Equal((1, 1), HistogramMath.SamplingSteps(100, 80));
            Assert.Equal((1, 1), HistogramMath.SamplingSteps(0, 0));

            // A 4K frame is sampled down to the same budget as a 720p one.
            var (rowStep, colStep) = HistogramMath.SamplingSteps(3840, 2160);
            Assert.Equal(10, rowStep);
            Assert.Equal(10, colStep);
            Assert.Equal(384, 3840 / colStep);
        }

        [Fact]
        public void CameraHistogramMath_BucketedHeights_ShouldFillASpanLikeTheArrayForm()
        {
            var bins = new int[Bins];
            bins[128] = 1000;
            bins[255] = 100_000; // extreme bin ignored for scaling
            double[] expected = CameraHistogramMath.BucketedHeights(bins, 44);

            var span = new double[44];
            CameraHistogramMath.BucketedHeights(bins, span.AsSpan());
            Assert.Equal(expected, span);

            // A reused buffer is fully overwritten, never accumulated.
            span.AsSpan().Fill(1.0);
            CameraHistogramMath.BucketedHeights(null, span.AsSpan());
            Assert.All(span, v => Assert.Equal(0.0, v));
        }

        [Fact]
        public void Publisher_ShouldCapUiUpdatesAtTheConfiguredRate()
        {
            var publisher = new CameraHistogramPublisher();
            var frame = new PreviewHistogram();
            var display = new PreviewHistogram();

            long now = 0;
            int posts = 0;
            int shown = -1;
            for (int i = 0; i < 60; i++)
            {
                SetMarker(frame, i);
                now += 16; // ~60 fps frames
                if (!publisher.TryStore(frame, now)) continue;
                posts++;
                Assert.True(publisher.TryTake(display));
                shown = display.Luma[1];
            }

            // 12.5 Hz over the simulated second: inside the 10-15 Hz cap.
            Assert.InRange(posts, 10, 15);
            // The last frame inside a throttle window is superseded by the next post,
            // so the display trails the newest frame by at most one interval.
            Assert.InRange(shown, 59 - CameraHistogramPublisher.MinIntervalMs / 16 - 1, 59);
        }

        [Fact]
        public void Publisher_ShouldKeepOnlyTheLatestFrame_WhenTheUiFallsBehind()
        {
            var publisher = new CameraHistogramPublisher();
            var frame = new PreviewHistogram();
            var display = new PreviewHistogram();

            SetMarker(frame, 0);
            Assert.True(publisher.TryStore(frame, 0)); // schedules the first post

            // The UI is stuck: 40 newer frames arrive while the post is in flight.
            for (int i = 1; i <= 40; i++)
            {
                SetMarker(frame, i);
                Assert.False(publisher.TryStore(frame, i * 16));
            }

            // One take serves the newest frame, not the frame that scheduled the post.
            Assert.True(publisher.TryTake(display));
            Assert.Equal(40, display.Luma[1]);

            // The slot is released: the next frame can post again.
            SetMarker(frame, 41);
            Assert.True(publisher.TryStore(frame, 41 * 16 + CameraHistogramPublisher.MinIntervalMs));
        }

        [Fact]
        public void Publisher_ShouldRespectTheRateLimit_AfterTheUiCatchesUp()
        {
            var publisher = new CameraHistogramPublisher();
            var frame = new PreviewHistogram();
            var display = new PreviewHistogram();

            SetMarker(frame, 0);
            Assert.True(publisher.TryStore(frame, 1000));
            Assert.True(publisher.TryTake(display));

            SetMarker(frame, 1);
            Assert.False(publisher.TryStore(frame, 1000 + CameraHistogramPublisher.MinIntervalMs - 1));

            SetMarker(frame, 2);
            Assert.True(publisher.TryStore(frame, 1000 + CameraHistogramPublisher.MinIntervalMs));
            Assert.True(publisher.TryTake(display));
            Assert.Equal(2, display.Luma[1]);
        }

        [Fact]
        public void Publisher_ShouldReportWhenTheNextUpdateIsDue()
        {
            var publisher = new CameraHistogramPublisher();
            var frame = new PreviewHistogram();
            var display = new PreviewHistogram();

            Assert.True(publisher.IsUpdateDue(0));
            SetMarker(frame, 0);
            Assert.True(publisher.TryStore(frame, 0));

            // In flight: a second frame must not schedule another post.
            Assert.False(publisher.IsUpdateDue(0));
            Assert.True(publisher.TryTake(display));

            // Capped until the interval elapses.
            Assert.False(publisher.IsUpdateDue(CameraHistogramPublisher.MinIntervalMs - 1));
            Assert.True(publisher.IsUpdateDue(CameraHistogramPublisher.MinIntervalMs));
        }

        [Fact]
        public void Display_ShouldAlternateTwoReusedPointSets_PerChannel()
        {
            var display = new CameraHistogramDisplay();
            var bins = new PreviewHistogram();
            bins.R[128] = 1000;

            var luma0 = display.Luma;
            var red0 = display.Red;
            display.Update(bins);
            Assert.NotSame(luma0, display.Luma);
            Assert.NotSame(red0, display.Red);

            display.Update(bins);
            Assert.Same(luma0, display.Luma);
            Assert.Same(red0, display.Red);
            Assert.Equal(46, display.Luma.Count);
            Assert.Equal(46, display.Red.Count);

            // The peak lands in the bucket that owns bin 128 (bucket 22 of 44).
            int peak = 0;
            for (int i = 1; i < 44; i++)
            {
                if (display.Red[i + 1].Y < display.Red[peak + 1].Y) peak = i;
            }
            Assert.Equal(22, peak);
        }

        [Fact]
        public void ShowHistogramToggle_ShouldPersistThroughCameraSettings()
        {
            string path = Path.Combine(_testDir, "settings.json");
            var settings = new SettingsService(path);
            var vm = new PhotoCameraViewModel(
                catalogService: new PhotoCatalogService(
                    Path.Combine(_testDir, "catalog.json"), persistToDisk: false),
                settingsService: settings,
                lutService: new OfficialLutService(_testDir));

            Assert.False(vm.ShowHistogram);

            vm.ShowHistogram = true;
            Assert.True(settings.Settings.Camera.ShowHistogram);
            settings.FlushPendingSave();
            Assert.True(new SettingsService(path).Settings.Camera.ShowHistogram);

            vm.ShowHistogram = false;
            Assert.False(settings.Settings.Camera.ShowHistogram);
        }

        private static byte[] Uniform(int width, int height, byte b, byte g, byte r)
        {
            var bgra = new byte[width * height * 4];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                bgra[i] = b;
                bgra[i + 1] = g;
                bgra[i + 2] = r;
                bgra[i + 3] = 255;
            }
            return bgra;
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

        private static void SetMarker(PreviewHistogram frame, int marker)
        {
            frame.Clear();
            frame.Luma[1] = marker;
        }
    }
}
