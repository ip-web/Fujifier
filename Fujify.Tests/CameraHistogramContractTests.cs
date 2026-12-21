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
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Independent Stage 7 contract for the shared histogram: the editor formula is
    /// reimplemented here from its documentation (never by calling the production
    /// binner) and compared exactly against <see cref="HistogramMath"/>; strided
    /// sampling is checked against a full-resolution reference and against the same
    /// pixels packed into a sub-grid; the camera publisher is driven by a fake frame
    /// source and a fake single-slot UI thread for the rate cap, latest-wins, stuck-UI
    /// and allocation behaviour; the toggle round-trips through an isolated
    /// <see cref="SettingsService"/>; and the camera markup keeps the gated top-bar
    /// overlay with four channel polygons, the existing localization key and no
    /// invented clipping/zebra indicators. Fast and headless - no camera, no native
    /// library, no UI message loop.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class CameraHistogramContractTests
    {
        private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        private const int Bins = HistogramMath.BinCount;

        // ---- 1. Reuse proof: HistogramMath == the documented editor formula ------

        /// <summary>
        /// The editor's pre-Stage-7 formula, reimplemented from the documentation:
        /// packed BGRA, one bin per channel, Rec.709 luma with +0.5 rounding clamped
        /// to 0..255, alpha ignored. Only whole 4-byte pixels are read, so a buffer
        /// whose length is not a multiple of four leaves its trailing 1-3 bytes
        /// unbinned (the old <c>for (i &lt; length; i += 4)</c> loop read past the end
        /// on such a buffer; the shared binner makes the whole-pixel floor explicit).
        /// </summary>
        private static (int[] Luma, int[] R, int[] G, int[] B) EditorFormula(ReadOnlySpan<byte> bgra)
        {
            var luma = new int[Bins];
            var r = new int[Bins];
            var g = new int[Bins];
            var b = new int[Bins];
            for (int i = 0; i + 3 < bgra.Length; i += 4)
            {
                int bb = bgra[i];
                int gg = bgra[i + 1];
                int rr = bgra[i + 2];
                b[bb]++;
                g[gg]++;
                r[rr]++;
                int l = (int)(0.2126 * rr + 0.7152 * gg + 0.0722 * bb + 0.5);
                luma[Math.Clamp(l, 0, Bins - 1)]++;
            }
            return (luma, r, g, b);
        }

        [Fact]
        public void Build_ShouldMatchTheIndependentEditorFormula_OnRandomAndEdgeCaseBuffers()
        {
            foreach (int seed in new[] { 0, 1, 42, 12345 })
            {
                byte[] frame = RandomBgra(pixelCount: 257, seed);
                var expected = EditorFormula(frame);

                HistogramData shared = HistogramMath.Build(frame);
                AssertHistogramEquals(expected, shared);

                // The editor entry point still computes the documented formula. It
                // now delegates to the shared binner, so the independent reference
                // above is what proves the reuse is behaviour-preserving.
                AssertHistogramEquals(expected, GreyCardRenderEngine.BuildHistogram(frame));

                Assert.Equal(257, shared.Luma.Sum());
                Assert.Equal(257, shared.R.Sum());
                Assert.Equal(257, shared.G.Sum());
                Assert.Equal(257, shared.B.Sum());
            }

            // Exhaustive single-channel sweep: every 8-bit value in each channel
            // position exercises the whole luma range and the clamp.
            for (int channel = 0; channel < 3; channel++)
            {
                var sweep = new byte[256 * 4];
                for (int v = 0; v < 256; v++)
                {
                    sweep[v * 4 + channel] = (byte)v;
                    sweep[v * 4 + 3] = 255;
                }
                AssertHistogramEquals(EditorFormula(sweep), HistogramMath.Build(sweep));
            }

            // Single pixel.
            byte[] single = { 17, 34, 51, 68 };
            HistogramData singleHist = HistogramMath.Build(single);
            AssertHistogramEquals(EditorFormula(single), singleHist);
            Assert.Equal(1, singleHist.B[17]);
            Assert.Equal(1, singleHist.G[34]);
            Assert.Equal(1, singleHist.R[51]);
            Assert.Equal(1, singleHist.Luma.Sum());

            // All-black frame with varying alpha: everything lands in bin 0.
            var black = new byte[6 * 4];
            for (int i = 0; i < 6; i++) black[i * 4 + 3] = (byte)(i * 37);
            HistogramData blackHist = HistogramMath.Build(black);
            AssertHistogramEquals(EditorFormula(black), blackHist);
            Assert.Equal(6, blackHist.Luma[0]);
            Assert.Equal(6, blackHist.R[0]);
            Assert.Equal(6, blackHist.G[0]);
            Assert.Equal(6, blackHist.B[0]);

            // All-white frame: luma clamps into the last bin.
            var white = new byte[6 * 4];
            for (int i = 0; i < 6; i++)
            {
                white[i * 4] = 255;
                white[i * 4 + 1] = 255;
                white[i * 4 + 2] = 255;
                white[i * 4 + 3] = (byte)(255 - i * 13);
            }
            HistogramData whiteHist = HistogramMath.Build(white);
            AssertHistogramEquals(EditorFormula(white), whiteHist);
            Assert.Equal(6, whiteHist.Luma[Bins - 1]);
            Assert.Equal(6, whiteHist.R[Bins - 1]);
            Assert.Equal(6, whiteHist.G[Bins - 1]);
            Assert.Equal(6, whiteHist.B[Bins - 1]);
        }

        [Fact]
        public void Build_ShouldIgnoreAlphaAndTrailingBytes_OutsideWholePixels()
        {
            byte[] opaque = RandomBgra(pixelCount: 64, seed: 7);

            byte[] transparent = (byte[])opaque.Clone();
            for (int i = 3; i < transparent.Length; i += 4) transparent[i] = 0;
            AssertSameBins(HistogramMath.Build(opaque), HistogramMath.Build(transparent));

            byte[] randomAlpha = (byte[])opaque.Clone();
            for (int i = 3; i < randomAlpha.Length; i += 4) randomAlpha[i] = (byte)(255 - randomAlpha[i]);
            AssertSameBins(HistogramMath.Build(opaque), HistogramMath.Build(randomAlpha));

            // A non-multiple-of-4 buffer: the trailing 1-3 bytes are ignored
            // (documented handling), so it bins exactly like the whole pixels.
            for (int extra = 1; extra <= 3; extra++)
            {
                byte[] whole = RandomBgra(pixelCount: 9, seed: extra);
                var withTail = new byte[whole.Length + extra];
                whole.CopyTo(withTail, 0);
                for (int i = 0; i < extra; i++) withTail[whole.Length + i] = (byte)(200 + i);

                HistogramData tailHist = HistogramMath.Build(withTail);
                AssertHistogramEquals(EditorFormula(withTail), tailHist);
                AssertSameBins(HistogramMath.Build(whole), tailHist);
                Assert.Equal(9, tailHist.Luma.Sum());
            }
        }

        // ---- 2. Strided sampling ------------------------------------------------

        [Theory]
        [InlineData(1, 1)]
        [InlineData(2, 2)]
        [InlineData(3, 2)]
        [InlineData(2, 3)]
        [InlineData(5, 7)]
        [InlineData(7, 5)]
        [InlineData(16, 16)]
        [InlineData(36, 22)]
        [InlineData(37, 23)]
        [InlineData(100, 100)]
        [InlineData(0, -1)] // clamped to one sample per pixel
        public void StridedFill_ShouldEqualTheIndependentSubGridHistogram_ForEveryStep(int rowStep, int colStep)
        {
            const int width = 37;
            const int height = 23;
            const int stride = width * 4 + 20;
            byte[] tight = Pattern(width, height);
            byte[] padded = PadRows(tight, width, height, stride, padding: 0xAB);

            var luma = new int[Bins];
            var r = new int[Bins];
            var g = new int[Bins];
            var b = new int[Bins];
            HistogramMath.Fill(padded, width, height, stride, rowStep, colStep, luma, r, g, b);

            int rs = Math.Max(1, rowStep);
            int cs = Math.Max(1, colStep);

            // Independent reference over exactly the sampled coordinates of the
            // full-resolution frame; the padding bytes can never leak in.
            var refLuma = new int[Bins];
            var refR = new int[Bins];
            var refG = new int[Bins];
            var refB = new int[Bins];
            var packed = new List<byte>();
            for (int y = 0; y < height; y += rs)
            {
                for (int x = 0; x < width; x += cs)
                {
                    int at = (y * width + x) * 4;
                    byte bb = tight[at];
                    byte gg = tight[at + 1];
                    byte rr = tight[at + 2];
                    refB[bb]++;
                    refG[gg]++;
                    refR[rr]++;
                    int l = (int)(0.2126 * rr + 0.7152 * gg + 0.0722 * bb + 0.5);
                    refLuma[Math.Clamp(l, 0, Bins - 1)]++;
                    packed.Add(bb);
                    packed.Add(gg);
                    packed.Add(rr);
                    packed.Add(tight[at + 3]);
                }
            }

            Assert.Equal(refLuma, luma);
            Assert.Equal(refR, r);
            Assert.Equal(refG, g);
            Assert.Equal(refB, b);

            int sampledWidth = (width + cs - 1) / cs;
            int sampledHeight = (height + rs - 1) / rs;
            Assert.Equal(sampledWidth * sampledHeight, luma.Sum());

            // The very same sampled pixels, packed tightly into a sub-grid, bin
            // identically through the unsampled path (exact equality, no tolerance).
            byte[] subGrid = packed.ToArray();
            var subLuma = new int[Bins];
            var subR = new int[Bins];
            var subG = new int[Bins];
            var subB = new int[Bins];
            HistogramMath.Fill(subGrid, sampledWidth, sampledHeight, sampledWidth * 4, 1, 1,
                subLuma, subR, subG, subB);
            Assert.Equal(refLuma, subLuma);
            Assert.Equal(refR, subR);
            Assert.Equal(refG, subG);
            Assert.Equal(refB, subB);

            // The tight overload is the width*4 stride / step-1 case of the strided one.
            var tightLuma = new int[Bins];
            var tightR = new int[Bins];
            var tightG = new int[Bins];
            var tightB = new int[Bins];
            HistogramMath.Fill(tight, tightLuma, tightR, tightG, tightB);
            var stridedLuma = new int[Bins];
            var stridedR = new int[Bins];
            var stridedG = new int[Bins];
            var stridedB = new int[Bins];
            HistogramMath.Fill(tight, width, height, width * 4, 1, 1, stridedLuma, stridedR, stridedG, stridedB);
            Assert.Equal(tightLuma, stridedLuma);
            Assert.Equal(tightR, stridedR);
            Assert.Equal(tightG, stridedG);
            Assert.Equal(tightB, stridedB);
        }

        [Fact]
        public void StridedFill_ShouldClearTheBins_OnInvalidGeometryOrAShortSource()
        {
            byte[] frame = Pattern(4, 4);
            AssertClearedAfterInvalidFill(Array.Empty<byte>(), 0, 0, 0, 1, 1);
            AssertClearedAfterInvalidFill(frame, 0, 4, 16, 1, 1);
            AssertClearedAfterInvalidFill(frame, 4, -1, 16, 1, 1);
            AssertClearedAfterInvalidFill(frame, -4, 4, 16, 1, 1);
            AssertClearedAfterInvalidFill(frame, 4, 4, 12, 1, 1); // stride shorter than a row
            AssertClearedAfterInvalidFill(frame, 4, 4, 16, 1, 1, sourceLength: 4 * 4 * 4 - 1);
            AssertClearedAfterInvalidFill(frame, 4, 4, 16, 1, 1, binLength: Bins - 1);
        }

        [Fact]
        public void SamplingSteps_ShouldBeMonotonic_AndCapTheLongEdgeNearTheTarget()
        {
            int previousStep = 0;
            for (int longest = 1; longest <= 4096; longest++)
            {
                var (rowStep, colStep) = HistogramMath.SamplingSteps(longest, Math.Max(1, longest / 2));
                Assert.Equal(rowStep, colStep);
                Assert.True(rowStep >= previousStep,
                    $"step shrank at long edge {longest}: {rowStep} < {previousStep}");
                previousStep = rowStep;

                int sampledLongEdge = (longest + rowStep - 1) / rowStep;
                Assert.True(sampledLongEdge <= HistogramMath.DefaultSampledLongEdge,
                    $"long edge {longest} sampled to {sampledLongEdge} > {HistogramMath.DefaultSampledLongEdge}");
                if (longest <= HistogramMath.DefaultSampledLongEdge)
                {
                    Assert.Equal(1, rowStep);
                    Assert.Equal(longest, sampledLongEdge);
                }
                else
                {
                    // The cap is tight: at most the target, more than half of it.
                    Assert.True(sampledLongEdge > HistogramMath.DefaultSampledLongEdge / 2,
                        $"long edge {longest} sampled to only {sampledLongEdge}");
                }
            }

            Assert.Equal((1, 1), HistogramMath.SamplingSteps(320, 240));
            Assert.Equal((10, 10), HistogramMath.SamplingSteps(3840, 2160));
            Assert.Equal((20, 20), HistogramMath.SamplingSteps(7680, 4320));
            // Driven by the long edge only, whichever axis carries it.
            Assert.Equal(HistogramMath.SamplingSteps(3840, 2160), HistogramMath.SamplingSteps(2160, 3840));
            Assert.Equal((1, 1), HistogramMath.SamplingSteps(0, 0));
            // A custom target and its degenerate values.
            Assert.Equal((10, 10), HistogramMath.SamplingSteps(1000, 500, 100));
            Assert.Equal((1, 1), HistogramMath.SamplingSteps(1000, 500, 0));
            Assert.Equal((1, 1), HistogramMath.SamplingSteps(100, 50, 1000));
        }

        // ---- 3. Throttle and latest-wins with a fake frame source ----------------

        /// <summary>Reusable fake preview source: each frame overwrites one buffer
        /// with a new marker in every channel, like the real renderer does.</summary>
        private sealed class FakeFrameSource
        {
            public int Marker { get; private set; }
            public PreviewHistogram Frame { get; } = new();

            public PreviewHistogram Next()
            {
                Marker++;
                Frame.Clear();
                Frame.Luma[1] = Marker;
                Frame.R[2] = Marker;
                Frame.G[3] = Marker;
                Frame.B[4] = Marker;
                return Frame;
            }
        }

        /// <summary>
        /// Single-slot fake UI dispatcher: models Dispatcher.UIThread.Post plus the
        /// UI-side take without a message loop, and can be frozen to model a stuck
        /// UI thread. At most one callback may be queued because the publisher
        /// admits one in-flight post.
        /// </summary>
        private sealed class FakeUiQueue
        {
            private readonly CameraHistogramPublisher _publisher;
            private readonly PreviewHistogram _display = new();

            public FakeUiQueue(CameraHistogramPublisher publisher) => _publisher = publisher;

            public bool IsStuck { get; set; }
            public int Queued { get; private set; }
            public int MaxQueued { get; private set; }
            public int Updates { get; private set; }
            public int ShownLumaMarker { get; private set; }
            public int ShownRedMarker { get; private set; }

            public void Post()
            {
                Queued++;
                MaxQueued = Math.Max(MaxQueued, Queued);
            }

            public bool Pump()
            {
                if (IsStuck || Queued == 0) return false;
                Queued--;
                Assert.True(_publisher.TryTake(_display));
                Updates++;
                ShownLumaMarker = _display.Luma[1];
                ShownRedMarker = _display.R[2];
                return true;
            }
        }

        [Fact]
        public void Publisher_ShouldEmitAtMostOneUpdatePerWindow_WhenFramesArriveFasterThanTheInterval()
        {
            var publisher = new CameraHistogramPublisher();
            var source = new FakeFrameSource();
            var ui = new FakeUiQueue(publisher);
            var updateTimes = new List<long>();

            long now = 0;
            for (int frame = 0; frame < 60; frame++)
            {
                now += 16; // ~60 fps preview frames
                source.Next();
                if (publisher.TryStore(source.Frame, now)) ui.Post();
                if (ui.Pump()) updateTimes.Add(now);
            }

            // 12.5 Hz over the simulated second: inside the 10-15 Hz cap.
            Assert.InRange(ui.Updates, 10, 15);
            Assert.Equal(ui.Updates, updateTimes.Count);
            Assert.Equal(0, ui.Queued);
            Assert.Equal(1, ui.MaxQueued);
            for (int i = 1; i < updateTimes.Count; i++)
            {
                Assert.True(
                    updateTimes[i] - updateTimes[i - 1] >= CameraHistogramPublisher.MinIntervalMs,
                    $"UI updates at {updateTimes[i - 1]} and {updateTimes[i]} ms are closer than " +
                    $"the {CameraHistogramPublisher.MinIntervalMs} ms cap");
            }

            // The newest shown frame trails the source by at most one throttle window.
            Assert.True(
                ui.ShownLumaMarker >= source.Marker - CameraHistogramPublisher.MinIntervalMs / 16 - 1,
                $"showed marker {ui.ShownLumaMarker} of {source.Marker}");
            // All four channels move together through the handoff.
            Assert.Equal(ui.ShownLumaMarker, ui.ShownRedMarker);
        }

        [Fact]
        public void Publisher_ShouldReplaceThePendingFrame_WhileAPostIsInFlight_WithoutGrowingTheQueue()
        {
            var publisher = new CameraHistogramPublisher();
            var source = new FakeFrameSource();
            var ui = new FakeUiQueue(publisher) { IsStuck = true };

            source.Next();
            Assert.True(publisher.TryStore(source.Frame, 0));
            ui.Post();

            // 100 newer frames arrive while the posted callback has not run.
            for (int frame = 0; frame < 100; frame++)
            {
                source.Next();
                Assert.False(publisher.TryStore(source.Frame, (frame + 1) * 8L));
            }

            Assert.Equal(1, ui.Queued);
            Assert.Equal(1, ui.MaxQueued);
            Assert.Equal(0, ui.Updates);

            // One take serves the newest frame, not the one that scheduled the post.
            ui.IsStuck = false;
            Assert.True(ui.Pump());
            Assert.Equal(1, ui.Updates);
            Assert.Equal(source.Marker, ui.ShownLumaMarker);
            Assert.Equal(source.Marker, ui.ShownRedMarker);
            Assert.Equal(0, ui.Queued);

            // The slot is released: the next frame after the interval posts again.
            source.Next();
            Assert.True(publisher.TryStore(source.Frame, 800 + CameraHistogramPublisher.MinIntervalMs));
        }

        [Fact]
        public void Publisher_ShouldShowOnlyTheLatestFrame_AfterAStuckUiIsReleased()
        {
            var publisher = new CameraHistogramPublisher();
            var source = new FakeFrameSource();
            var ui = new FakeUiQueue(publisher) { IsStuck = true };

            long now = 0;
            for (int frame = 0; frame < 125; frame++) // 2 s at 16 ms
            {
                now += 16;
                source.Next();
                if (publisher.TryStore(source.Frame, now)) ui.Post();
            }

            Assert.Equal(1, ui.MaxQueued);
            Assert.Equal(0, ui.Updates);

            ui.IsStuck = false;
            Assert.True(ui.Pump());
            Assert.Equal(1, ui.Updates); // one catch-up update, not one per skipped window
            Assert.Equal(source.Marker, ui.ShownLumaMarker);
            Assert.Equal(0, ui.Queued);

            // No burst after the release: 10 frames in 160 ms cannot all post.
            int postsAfterRelease = 0;
            for (int frame = 0; frame < 10; frame++)
            {
                now += 16;
                source.Next();
                if (publisher.TryStore(source.Frame, now))
                {
                    postsAfterRelease++;
                    ui.Post();
                }
                ui.Pump();
            }
            Assert.InRange(postsAfterRelease, 1, 3);
        }

        [Fact]
        public void Publisher_ShouldNotAllocatePerUpdate_OnceWarm()
        {
            var publisher = new CameraHistogramPublisher();
            var source = new FakeFrameSource();
            var ui = new FakeUiQueue(publisher);
            long now = 0;

            // Warm up the lock, the JIT and the fake harness first.
            for (int i = 0; i < 100; i++)
            {
                now += CameraHistogramPublisher.MinIntervalMs;
                source.Next();
                if (publisher.TryStore(source.Frame, now)) ui.Post();
                ui.Pump();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++)
            {
                now += CameraHistogramPublisher.MinIntervalMs;
                source.Next();
                if (publisher.TryStore(source.Frame, now)) ui.Post();
                ui.Pump();
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            // The publisher copies into the buffers it owns: 2000 updates must stay
            // far below one fresh 4x256-int set (4 KB), let alone one per update.
            Assert.True(allocated < 4096,
                $"publisher allocated {allocated} bytes across 2000 updates");
            Assert.Equal(2100, ui.Updates);
        }

        [Fact]
        public void ViewModelHistogramOverlay_ShouldNotAllocatePerUpdate_OnceWarm()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"FujifyHistogramContract_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(
                        Path.Combine(dir, "catalog.json"), persistToDisk: false),
                    settingsService: new SettingsService(Path.Combine(dir, "settings.json")),
                    lutService: new OfficialLutService(dir));

                var source = new FakeFrameSource();
                int channelRaises = 0;
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != null &&
                        e.PropertyName.StartsWith("Hist", StringComparison.Ordinal))
                    {
                        channelRaises++;
                    }
                };

                // Warm the polygon capacity, the bucket math and the event path.
                for (int i = 0; i < 100; i++) vm.ApplyHistogramToOverlay(source.Next());
                Assert.Equal(46, vm.HistLumaPoints.Count);

                // Double buffering still publishes a different collection reference
                // per update, or the Polygon binding would never invalidate.
                var shown = vm.HistLumaPoints;
                vm.ApplyHistogramToOverlay(source.Next());
                Assert.NotSame(shown, vm.HistLumaPoints);

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 2000; i++) vm.ApplyHistogramToOverlay(source.Next());
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

                // Reused Points, one bucket buffer and cached PropertyChanged args:
                // 2000 overlay updates must not allocate a fresh point set.
                Assert.True(allocated < 1024,
                    $"view-model overlay allocated {allocated} bytes across 2000 updates");
                Assert.Equal(4 * 2101, channelRaises);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // ---- 4. Toggle persistence ---------------------------------------------

        [Fact]
        public void ShowHistogramToggle_ShouldRoundTripThroughSettingsService()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"FujifyHistogramContract_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "settings.json");
                var settings = new SettingsService(path);
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(
                        Path.Combine(dir, "catalog.json"), persistToDisk: false),
                    settingsService: settings,
                    lutService: new OfficialLutService(dir));

                Assert.False(vm.ShowHistogram);
                Assert.False(new SettingsService(path).Settings.Camera.ShowHistogram);

                vm.ToggleHistogramCommand.Execute(null);
                Assert.True(vm.ShowHistogram);
                Assert.True(settings.Settings.Camera.ShowHistogram);
                settings.FlushPendingSave();
                Assert.True(new SettingsService(path).Settings.Camera.ShowHistogram);

                vm.ShowHistogram = false;
                Assert.False(settings.Settings.Camera.ShowHistogram);
                settings.FlushPendingSave();
                Assert.False(new SettingsService(path).Settings.Camera.ShowHistogram);

                // Isolated persistence: the file lives under the temp directory.
                Assert.True(File.Exists(path));
                Assert.StartsWith(dir, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // ---- 5. Structural / AXAML ---------------------------------------------

        [Fact]
        public void CameraHistogramOverlay_ShouldKeepTheGatedTopBarPlacement_AndFourChannelPolygons()
        {
            var doc = LoadCameraViewAxaml();
            var polygons = doc.Descendants()
                .Where(e => e.Name.LocalName == "Polygon" &&
                            ((string?)e.Attribute("Points") ?? "").StartsWith("{Binding Hist", StringComparison.Ordinal))
                .ToList();

            // Four overlaid channels, drawn R, G, B then luma (luma last = on top).
            Assert.Equal(4, polygons.Count);
            Assert.Equal(
                new[] { "HistRedPoints", "HistGreenPoints", "HistBluePoints", "HistLumaPoints" },
                polygons.Select(p => BindingPath((string?)p.Attribute("Points"))).ToArray());

            var panel = polygons[0].Parent;
            Assert.NotNull(panel);
            Assert.Equal("Panel", panel!.Name.LocalName);
            Assert.Equal("88", (string?)panel.Attribute("Width"));
            Assert.Equal("28", (string?)panel.Attribute("Height"));
            Assert.All(polygons, p =>
            {
                Assert.Same(panel, p.Parent);
                Assert.Equal("88", (string?)p.Attribute("Width"));
                Assert.Equal("28", (string?)p.Attribute("Height"));
            });
            Assert.Equal(4, polygons.Select(p => (string?)p.Attribute("Fill")).Distinct().Count());

            var border = polygons[0].Ancestors().First(e => e.Name.LocalName == "Border");
            Assert.Equal("False", (string?)border.Attribute("IsHitTestVisible"));

            var visibility = border.Elements().Single(e => e.Name.LocalName == "Border.IsVisible");
            var multi = visibility.Elements().Single(e => e.Name.LocalName == "MultiBinding");
            Assert.Contains("BoolConverters.And", (string?)multi.Attribute("Converter") ?? "",
                StringComparison.Ordinal);
            Assert.Equal(
                new[] { "ShowHistogram", "HasHistogramData" },
                multi.Elements()
                    .Where(e => e.Name.LocalName == "Binding")
                    .Select(e => (string?)e.Attribute("Path"))
                    .ToArray());

            // It lives in the HUD top bar, not over the framing grid.
            Assert.Contains(border.Ancestors(), e => (string?)e.Attribute(Xaml + "Name") == "CameraHudTopBar");
            Assert.Contains(border.Ancestors(), e => (string?)e.Attribute(Xaml + "Name") == "CameraHudOverlayGrid");
            Assert.DoesNotContain(border.Ancestors(), e => (string?)e.Attribute(Xaml + "Name") == "PreviewOverlayBox");
        }

        [Fact]
        public void CameraHistogramOverlay_ShouldSitInTheSafeAreaHudPadding_AndClearTheExposureAndShutterDecks()
        {
            string text = CameraViewText();
            var doc = XDocument.Parse(text);

            // The HUD host is the safe-area carrier: the head adds the insets to this
            // padding at runtime, and the histogram row is inside it.
            var hudHost = doc.Descendants().Single(e => e.Name.LocalName == "CameraHudRotationHost");
            Assert.Equal("12,8,12,14", (string?)hudHost.Attribute("Padding"));

            var topBar = FindByName(doc, "CameraHudTopBar");
            Assert.Equal("0", (string?)topBar.Attribute("Grid.Row"));
            Assert.Equal("Auto,Auto", (string?)topBar.Attribute("RowDefinitions"));

            var histogramHost = doc.Descendants().Single(e =>
                e.Name.LocalName == "LayoutTransformControl" &&
                e.Descendants().Any(d =>
                    ((string?)d.Attribute("Points") ?? "").Contains("HistLumaPoints", StringComparison.Ordinal)));
            Assert.Same(topBar, histogramHost.Parent);
            Assert.Contains(histogramHost.Ancestors(), e => ReferenceEquals(e, hudHost));
            Assert.Equal("1", (string?)histogramHost.Attribute("Grid.Row"));
            Assert.Equal("3", (string?)histogramHost.Attribute("Grid.ColumnSpan"));
            Assert.Equal("Left", (string?)histogramHost.Attribute("HorizontalAlignment"));

            // The first top-bar row keeps back / format / PRO / Recipe / Options;
            // the histogram is the second Auto row, so it stacks below them.
            var topBarChildren = topBar.Elements()
                .Where(e => e.Name.LocalName == "LayoutTransformControl")
                .ToList();
            Assert.Equal(4, topBarChildren.Count);
            Assert.Single(topBarChildren, e => (string?)e.Attribute("Grid.Row") == "1");
            Assert.All(topBarChildren.Where(e => !ReferenceEquals(e, histogramHost)),
                e => Assert.Null(e.Attribute("Grid.Row")));

            // The histogram border itself carries no negative margin (it cannot be
            // pulled out of the HUD padding).
            var border = histogramHost.Descendants().First(e => e.Name.LocalName == "Border");
            double[] margins = ((string?)border.Attribute("Margin") ?? "")
                .Split(',')
                .Select(part => double.Parse(part, System.Globalization.CultureInfo.InvariantCulture))
                .ToArray();
            Assert.Equal(4, margins.Length);
            Assert.All(margins, m => Assert.True(m >= 0, $"negative margin {m}"));

            // Focus / exposure controls ride in the centre column (HUD row 1, the
            // star row); the histogram is in the top bar (HUD row 0, Auto), so the
            // Auto row takes its own space and the star row gets the remainder.
            var hud = FindByName(doc, "CameraHudOverlayGrid");
            Assert.Equal("Auto,*,Auto,Auto", (string?)hud.Attribute("RowDefinitions"));
            var centreHost = FindByName(doc, "CameraCenterPanelsHost");
            var centreColumn = centreHost.Ancestors().First(e => e.Parent == hud);
            Assert.Equal("1", (string?)centreColumn.Attribute("Grid.Row"));
            Assert.DoesNotContain(histogramHost.Ancestors(), e => ReferenceEquals(e, centreHost));

            var exposureButton = doc.Descendants().First(e =>
                e.Name.LocalName == "Button" &&
                (string?)e.Attribute("Command") == "{Binding ToggleAutoExposureCommand}");
            Assert.Contains(exposureButton.Ancestors(), e => ReferenceEquals(e, centreHost));

            // Shutter deck: HUD row 3 via the hud-shutter style, never an ancestor.
            var shutterDeck = FindByName(doc, "CameraShutterDeck");
            Assert.DoesNotContain(histogramHost.Ancestors(), e => ReferenceEquals(e, shutterDeck));
            var shutterStyle = doc.Descendants().Single(e =>
                e.Name.LocalName == "Style" && (string?)e.Attribute("Selector") == "StackPanel.hud-shutter");
            Assert.Contains(shutterStyle.Elements(), setter =>
                (string?)setter.Attribute("Property") == "Grid.Row" &&
                (string?)setter.Attribute("Value") == "3");

            // Text-level ordering: top bar, then histogram, then the centre column
            // and the shutter deck later in the markup.
            int topBarAt = text.IndexOf("x:Name=\"CameraHudTopBar\"", StringComparison.Ordinal);
            int histogramAt = text.IndexOf("HistLumaPoints", StringComparison.Ordinal);
            int centreAt = text.IndexOf("x:Name=\"CameraCenterPanelsHost\"", StringComparison.Ordinal);
            int deckAt = text.IndexOf("x:Name=\"CameraShutterDeck\"", StringComparison.Ordinal);
            Assert.True(topBarAt >= 0 && topBarAt < histogramAt, "histogram not inside the top-bar region");
            Assert.True(histogramAt < centreAt, "histogram appears after the centre column");
            Assert.True(centreAt < deckAt, "centre column appears after the shutter deck");
        }

        [Fact]
        public void CameraHistogramOptionsTile_ShouldKeepTheLocalizationKey_AndToggleCommand()
        {
            string text = CameraViewText();
            Assert.Contains("{loc:Loc CamOptionsHistogram}", text, StringComparison.Ordinal);

            var doc = XDocument.Parse(text);
            var label = doc.Descendants().Single(e =>
                e.Name.LocalName == "TextBlock" &&
                ((string?)e.Attribute("Text") ?? "").Contains("CamOptionsHistogram", StringComparison.Ordinal));
            var tile = label.Parent;
            Assert.NotNull(tile);
            var toggle = tile!.Elements().Single(e =>
                e.Name.LocalName == "Button" &&
                ((string?)e.Attribute("Command") ?? "").Contains("ToggleHistogramCommand", StringComparison.Ordinal));

            Assert.Contains("cam-pill", ((string?)toggle.Attribute("Classes") ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries));
            Assert.Equal("{Binding ShowHistogram}", (string?)toggle.Attribute("Classes.active"));
            Assert.Contains(toggle.Descendants(), e =>
                e.Name.LocalName == "TextBlock" && (string?)e.Attribute("Text") == "{loc:Loc CamOptionsOn}");

            // The key resolves in the current language instead of falling back to itself.
            string translated = LocalizationManager.Tr("CamOptionsHistogram");
            Assert.False(string.IsNullOrWhiteSpace(translated));
            Assert.NotEqual("CamOptionsHistogram", translated);
        }

        // ---- 6. No invented clipping indicators --------------------------------

        [Fact]
        public void CameraHistogramSurface_ShouldNotInventClippingOrZebraIndicators()
        {
            string cameraText = CameraViewText();
            Assert.DoesNotContain("Clipping", cameraText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Zebra", cameraText, StringComparison.OrdinalIgnoreCase);

            // The editor has none either - the camera matched its surface instead
            // of inventing one.
            string editorText = File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "TestContent", "PhotoEditorView.axaml"));
            Assert.DoesNotContain("Clipping", editorText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Zebra", editorText, StringComparison.OrdinalIgnoreCase);

            // The histogram row itself carries no clipping/zebra element or binding.
            int marker = cameraText.IndexOf("HistLumaPoints", StringComparison.Ordinal);
            Assert.True(marker > 0);
            int blockStart = cameraText.LastIndexOf("<LayoutTransformControl", marker, StringComparison.Ordinal);
            int blockEnd = cameraText.IndexOf("</LayoutTransformControl>", marker, StringComparison.Ordinal);
            Assert.True(blockStart >= 0 && blockEnd > marker);
            string block = cameraText[blockStart..(blockEnd + "</LayoutTransformControl>".Length)];
            Assert.DoesNotContain("Clip", block, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Zebra", block, StringComparison.OrdinalIgnoreCase);

            // No clipping/zebra/overflow members on the histogram types.
            AssertNoIndicatorMembers(typeof(PreviewHistogram));
            AssertNoIndicatorMembers(typeof(CameraHistogramPublisher));
            AssertNoIndicatorMembers(typeof(HistogramMath));
            AssertNoIndicatorMembers(typeof(HistogramData));

            // The four channel bins are the whole preview histogram payload.
            Assert.Equal(
                new[] { "B", "G", "Luma", "R" },
                typeof(PreviewHistogram).GetProperties()
                    .Select(p => p.Name)
                    .OrderBy(n => n, StringComparer.Ordinal)
                    .ToArray());

            // The only histogram-driven overlay properties are the four channel
            // point sets - nothing clipping-related was added to the view model.
            string[] histogramProperties = typeof(PhotoCameraViewModel)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => p.Name)
                .Where(n => n.StartsWith("Hist", StringComparison.Ordinal))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(
                new[] { "HistBluePoints", "HistGreenPoints", "HistLumaPoints", "HistRedPoints" },
                histogramProperties);
        }

        // ---- Helpers -----------------------------------------------------------

        private static void AssertNoIndicatorMembers(Type type)
        {
            foreach (MemberInfo member in type.GetMembers(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                Assert.DoesNotContain("Clip", member.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Zebra", member.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Overflow", member.Name, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static void AssertHistogramEquals(
            (int[] Luma, int[] R, int[] G, int[] B) expected, HistogramData actual)
        {
            Assert.Equal(expected.Luma, actual.Luma);
            Assert.Equal(expected.R, actual.R);
            Assert.Equal(expected.G, actual.G);
            Assert.Equal(expected.B, actual.B);
        }

        private static void AssertSameBins(HistogramData expected, HistogramData actual)
        {
            Assert.Equal(expected.Luma, actual.Luma);
            Assert.Equal(expected.R, actual.R);
            Assert.Equal(expected.G, actual.G);
            Assert.Equal(expected.B, actual.B);
        }

        private static byte[] RandomBgra(int pixelCount, int seed)
        {
            var bgra = new byte[pixelCount * 4];
            new Random(seed).NextBytes(bgra);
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
                    bgra[at] = (byte)((x * 5 + y * 11 + 3) & 0xFF);
                    bgra[at + 1] = (byte)((x * 17 + y * 7 + 29) & 0xFF);
                    bgra[at + 2] = (byte)((x * 13 + y * 19 + 61) & 0xFF);
                    bgra[at + 3] = (byte)((x * 3 + y * 2) & 0xFF);
                }
            }
            return bgra;
        }

        private static byte[] PadRows(byte[] tight, int width, int height, int stride, byte padding)
        {
            Assert.True(stride >= width * 4);
            var padded = new byte[height * stride];
            for (int y = 0; y < height; y++)
            {
                for (int x = width * 4; x < stride; x++) padded[y * stride + x] = padding;
                Buffer.BlockCopy(tight, y * width * 4, padded, y * stride, width * 4);
            }
            return padded;
        }

        private static void AssertClearedAfterInvalidFill(
            byte[] source, int width, int height, int stride, int rowStep, int colStep,
            int? sourceLength = null, int binLength = Bins)
        {
            if (sourceLength.HasValue) Array.Resize(ref source, sourceLength.Value);
            var luma = Filled(binLength);
            var r = Filled(Bins);
            var g = Filled(Bins);
            var b = Filled(Bins);

            HistogramMath.Fill(source, width, height, stride, rowStep, colStep, luma, r, g, b);

            Assert.All(luma, v => Assert.Equal(0, v));
            Assert.All(r, v => Assert.Equal(0, v));
            Assert.All(g, v => Assert.Equal(0, v));
            Assert.All(b, v => Assert.Equal(0, v));
        }

        private static int[] Filled(int length)
        {
            var values = new int[length];
            Array.Fill(values, 1);
            return values;
        }

        private static string CameraViewText() =>
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestContent", "PhotoCameraView.axaml"));

        private static XDocument LoadCameraViewAxaml()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TestContent", "PhotoCameraView.axaml");
            Assert.True(File.Exists(path), $"camera view markup not found at {path}");
            return XDocument.Load(path);
        }

        private static XElement FindByName(XDocument doc, string name) =>
            doc.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name);

        private static string BindingPath(string? binding) =>
            (binding ?? "").Replace("{Binding ", "", StringComparison.Ordinal).TrimEnd('}');
    }
}
