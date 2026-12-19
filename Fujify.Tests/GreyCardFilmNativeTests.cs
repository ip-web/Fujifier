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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.IO;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S48/S49: the GreyCard linear-light film stage. A default film
    /// section must leave the default render untouched, the halation and
    /// diffusion amounts must change the picture and grow monotonically, a
    /// wider radius must spread the halo further, the core must take the
    /// source back down, diffusion must stay under the frame's peak and
    /// must not crush black, a 100 % ROI tile must equal the crop of the
    /// full render (the stage is whole-frame) for both effects, and the
    /// neutral compare must ignore it. Skips without the native library
    /// or a test RAW.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class GreyCardFilmNativeTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardFilmNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task ExplicitNeutralFilmEqualsTheDefaultRender()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var explicitNeutral = BaseEdit();
            explicitNeutral.Film = new FilmEffectsSettings
            {
                HalationAmount = 0f,
                HalationThreshold = 50f,
                HalationRadius = 50f,
                HalationTint = 20f,
                HalationCore = 35f,
                DiffusionAmount = 0f,
                DiffusionThreshold = 50f,
                DiffusionRadius = 50f,
                DiffusionRolloff = 50f,
                DiffusionMidLift = 0f,
                DiffusionReuseHalation = false,
                WbAmount = 0f,
                WbShadow = 0f,
                WbHighlight = 0f
            };
            var defaults = BaseEdit();

            byte[] withExplicitNeutral;
            byte[] withDefaults;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                withExplicitNeutral = await RenderAsync(engine, image, explicitNeutral, lift);
            }
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                withDefaults = await RenderAsync(engine, image, defaults, lift);
            }
            Assert.Equal(withDefaults, withExplicitNeutral);
        }

        [Fact]
        public async Task HalationAt100ChangesTheRender()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var halation = BaseEdit();
            halation.Film.HalationAmount = 100f;

            byte[] neutralFrame;
            byte[] halationFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                halationFrame = await RenderAsync(engine, image, halation, lift);
            }
            Assert.NotEqual(neutralFrame, halationFrame);
        }

        [Fact]
        public async Task HalationIsMonotonicInAmount()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var half = BaseEdit();
            half.Film.HalationAmount = 50f;
            var full = BaseEdit();
            full.Film.HalationAmount = 100f;

            byte[] neutralFrame;
            byte[] halfFrame;
            byte[] fullFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                halfFrame = await RenderAsync(engine, image, half, lift);
                fullFrame = await RenderAsync(engine, image, full, lift);
            }

            double at50 = MeanAbsDiff(neutralFrame, halfFrame);
            double at100 = MeanAbsDiff(neutralFrame, fullFrame);
            _output.WriteLine(
                $"mean |difference| from neutral: 50 -> {at50:0.####}, 100 -> {at100:0.####}");
            Assert.True(at50 > 0,
                $"halation at 50 must change the render, mean |difference| was {at50:0.###}");
            Assert.True(at100 > at50,
                $"the mean |difference| from neutral must grow with the amount: " +
                $"50 -> {at50:0.###}, 100 -> {at100:0.###}");
        }

        [Fact]
        public async Task DiffusionAt100ChangesTheRender()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var diffusion = BaseEdit();
            diffusion.Film.DiffusionAmount = 100f;

            byte[] neutralFrame;
            byte[] diffusionFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                diffusionFrame = await RenderAsync(engine, image, diffusion, lift);
            }
            Assert.NotEqual(neutralFrame, diffusionFrame);
        }

        [Fact]
        public async Task DiffusionIsMonotonicInAmount()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var half = BaseEdit();
            half.Film.DiffusionAmount = 50f;
            var full = BaseEdit();
            full.Film.DiffusionAmount = 100f;

            byte[] neutralFrame;
            byte[] halfFrame;
            byte[] fullFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                halfFrame = await RenderAsync(engine, image, half, lift);
                fullFrame = await RenderAsync(engine, image, full, lift);
            }

            double at50 = MeanAbsDiff(neutralFrame, halfFrame);
            double at100 = MeanAbsDiff(neutralFrame, fullFrame);
            _output.WriteLine(
                $"mean |difference| from neutral: 50 -> {at50:0.####}, 100 -> {at100:0.####}");
            Assert.True(at50 > 0,
                $"diffusion at 50 must change the render, mean |difference| was {at50:0.###}");
            Assert.True(at100 > at50,
                $"the mean |difference| from neutral must grow with the amount: " +
                $"50 -> {at50:0.###}, 100 -> {at100:0.###}");
        }

        [Fact]
        public async Task DiffusionNeverExceedsTheFramePeak()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            // A steep tone curve makes the frame's peak and its blacks
            // meaningful: the diffusion's clamp is at the picture's peak.
            var neutral = HighContrastEdit();
            var diffusion = HighContrastEdit();
            diffusion.Film.DiffusionAmount = 100f;

            byte[] neutralFrame;
            byte[] diffusionFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                diffusionFrame = await RenderAsync(engine, image, diffusion, lift);
            }
            Assert.NotEqual(neutralFrame, diffusionFrame);

            int[] neutralMax = ChannelMax(neutralFrame);
            int[] diffusionMax = ChannelMax(diffusionFrame);
            _output.WriteLine(
                $"channel max (B,G,R) neutral {neutralMax[0]},{neutralMax[1]},{neutralMax[2]} " +
                $"diffusion {diffusionMax[0]},{diffusionMax[1]},{diffusionMax[2]}");
            for (int c = 0; c < 3; c++)
            {
                Assert.True(diffusionMax[c] <= neutralMax[c] + 1,
                    $"diffusion must not exceed the frame peak: channel {c} reached " +
                    $"{diffusionMax[c]}, the neutral render's max was {neutralMax[c]}");
            }
        }

        [Fact]
        public async Task DiffusionDoesNotCrushBlacks()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var diffusion = BaseEdit();
            diffusion.Film.DiffusionAmount = 100f;

            int width;
            int height;
            byte[] neutralFrame;
            byte[] diffusionFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                width = image.Width;
                height = image.Height;
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                diffusionFrame = await RenderAsync(engine, image, diffusion, lift);
            }
            Assert.NotEqual(neutralFrame, diffusionFrame);

            int pixels = width * height;
            var luma = new double[pixels];
            for (int i = 0; i < pixels; i++) luma[i] = LumaAt(neutralFrame, i);
            var order = new int[pixels];
            for (int i = 0; i < pixels; i++) order[i] = i;
            Array.Sort(order, (a, b) => luma[a].CompareTo(luma[b]));

            int take = Math.Max(1, pixels / 100);
            double minDelta = double.MaxValue;
            double sumDelta = 0;
            for (int k = 0; k < take; k++)
            {
                int i = order[k];
                double delta = LumaAt(diffusionFrame, i) - luma[i];
                minDelta = Math.Min(minDelta, delta);
                sumDelta += delta;
            }
            double meanDelta = sumDelta / take;
            _output.WriteLine(
                $"darkest 1 % ({take} px): mean luma delta {meanDelta:0.###}, min {minDelta:0.###}");
            Assert.True(minDelta >= -1,
                $"diffusion must never darken the darkest neutral pixels: " +
                $"the worst lost {-minDelta:0.##} luma");
            Assert.True(meanDelta >= 0,
                $"diffusion must not darken the darkest 1 % on average: mean delta {meanDelta:0.###}");
        }

        [Fact]
        public async Task HalationRadiusWidensTheHalo()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var narrow = BaseEdit();
            narrow.Film.HalationAmount = 100f;
            narrow.Film.HalationRadius = 10f;
            var wide = BaseEdit();
            wide.Film.HalationAmount = 100f;
            wide.Film.HalationRadius = 100f;

            byte[] neutralFrame;
            byte[] narrowFrame;
            byte[] wideFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                // 320 px would clamp both radii to the same one-pixel half-res
                // blur: the native kernel is ((0.25 + radius) * short / 400)
                // clamped to 1..8. A 1600 px long edge separates them.
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 1600));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                narrowFrame = await RenderAsync(engine, image, narrow, lift);
                wideFrame = await RenderAsync(engine, image, wide, lift);
            }

            double narrowDiff = TotalAbsDiff(neutralFrame, narrowFrame);
            double wideDiff = TotalAbsDiff(neutralFrame, wideFrame);
            _output.WriteLine(
                $"total |difference| from neutral: radius 10 -> {narrowDiff:0}, radius 100 -> {wideDiff:0}");
            Assert.True(narrowDiff > 0,
                $"radius 10 must change the render, total |difference| was {narrowDiff:0}");
            Assert.True(wideDiff > narrowDiff,
                $"a wider radius must change more of the picture: " +
                $"radius 10 -> {narrowDiff:0}, radius 100 -> {wideDiff:0}");
        }

        [Fact]
        public async Task CoreSuppressionTakesTheCentreDown()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var open = BaseEdit();
            open.Film.HalationAmount = 100f;
            open.Film.HalationCore = 0f;
            var held = BaseEdit();
            held.Film.HalationAmount = 100f;
            held.Film.HalationCore = 100f;

            int width;
            int height;
            byte[] neutralFrame;
            byte[] openFrame;
            byte[] heldFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                width = image.Width;
                height = image.Height;
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                openFrame = await RenderAsync(engine, image, open, lift);
                heldFrame = await RenderAsync(engine, image, held, lift);
            }

            (int x, int y) = BrightestPixel(neutralFrame, width, height);
            const int window = 2;
            double centreOpen = MeanLuma(openFrame, width, height, x, y, window);
            double centreHeld = MeanLuma(heldFrame, width, height, x, y, window);
            _output.WriteLine(
                $"mean luma around brightest ({x},{y}): core 0 -> {centreOpen:0.###}, core 100 -> {centreHeld:0.###}");
            Assert.True(centreHeld < centreOpen,
                $"the core must take the brightest region down: " +
                $"core 100 -> {centreHeld:0.##}, core 0 -> {centreOpen:0.##} " +
                $"around ({x},{y})");
        }

        [Fact]
        public async Task RoiEqualsCropOfFull()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edit = BaseEdit();
            edit.Film.HalationAmount = 100f;
            edit.Film.HalationRadius = 100f;

            byte[] expected;
            byte[] tile;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                byte[] full = await RenderAsync(engine, image, edit, lift);
                int roiX = image.Width / 4;
                int roiY = image.Height / 4;
                int roiW = Math.Max(2, image.Width / 2);
                int roiH = Math.Max(2, image.Height / 2);
                expected = Crop(full, image.Width, roiX, roiY, roiW, roiH);
                tile = await RenderAsync(
                    engine, image, edit, lift,
                    new RenderPreviewRequest(
                        TargetWidth: roiW,
                        TargetHeight: roiH,
                        RoiX: roiX,
                        RoiY: roiY,
                        RoiW: roiW,
                        RoiH: roiH));
            }
            Assert.Equal(expected, tile);
        }

        [Fact]
        public async Task DiffusionRoiEqualsCropOfFull()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edit = BaseEdit();
            edit.Film.DiffusionAmount = 100f;
            edit.Film.DiffusionReuseHalation = true;

            byte[] expected;
            byte[] tile;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                byte[] full = await RenderAsync(engine, image, edit, lift);
                int roiX = image.Width / 4;
                int roiY = image.Height / 4;
                int roiW = Math.Max(2, image.Width / 2);
                int roiH = Math.Max(2, image.Height / 2);
                expected = Crop(full, image.Width, roiX, roiY, roiW, roiH);
                tile = await RenderAsync(
                    engine, image, edit, lift,
                    new RenderPreviewRequest(
                        TargetWidth: roiW,
                        TargetHeight: roiH,
                        RoiX: roiX,
                        RoiY: roiY,
                        RoiW: roiW,
                        RoiH: roiH));
            }
            Assert.Equal(expected, tile);
        }

        [Fact]
        public async Task WbCrossoverChangesTheRender()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var wb = BaseEdit();
            wb.Film.WbAmount = 100f;
            wb.Film.WbShadow = 80f;
            wb.Film.WbHighlight = -60f;

            byte[] neutralFrame;
            byte[] wbFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                wbFrame = await RenderAsync(engine, image, wb, lift);
            }
            Assert.NotEqual(neutralFrame, wbFrame);
        }

        [Fact]
        public async Task WbCrossoverComposesWithTheGlobalWhiteBalance()
        {
            // The crossover is a diagonal gain in linear light, so it
            // multiplies with the develop's white balance: it must neither
            // replace it nor be replaced by it. All four renders differ.
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var plain = BaseEdit();
            var globalWb = BaseEdit();
            globalWb.WhiteBalance = WhiteBalancePreset.Custom;
            globalWb.TemperatureKelvin = 7000f;
            var crossover = BaseEdit();
            crossover.Film.WbAmount = 60f;
            crossover.Film.WbShadow = 40f;
            crossover.Film.WbHighlight = 30f;
            var both = BaseEdit();
            both.WhiteBalance = WhiteBalancePreset.Custom;
            both.TemperatureKelvin = 7000f;
            both.Film.WbAmount = 60f;
            both.Film.WbShadow = 40f;
            both.Film.WbHighlight = 30f;

            string[] names = { "plain", "global WB", "crossover", "both" };
            var frames = new byte[names.Length][];
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                frames[0] = await RenderAsync(engine, image, plain, lift);
                frames[1] = await RenderAsync(engine, image, globalWb, lift);
                frames[2] = await RenderAsync(engine, image, crossover, lift);
                frames[3] = await RenderAsync(engine, image, both, lift);
            }

            for (int a = 0; a < frames.Length; a++)
            {
                for (int b = a + 1; b < frames.Length; b++)
                {
                    double diff = TotalAbsDiff(frames[a], frames[b]);
                    _output.WriteLine($"{names[a]} vs {names[b]}: total |difference| {diff:0}");
                    Assert.True(diff > 0,
                        $"{names[a]} and {names[b]} must differ: the crossover " +
                        $"neither replaces the global white balance nor is replaced by it");
                }
            }
        }

        [Fact]
        public async Task WbCrossoverWarmsHighlightsAndCoolsShadows()
        {
            // A positive tint warms its end (red up, blue down) and a
            // negative one cools it, so warming the highlights and cooling
            // the shadows is highlight + and shadow -. The frame is high
            // contrast so both ends are populated; its shadows are lifted
            // because the crossover holds black exactly, so a crushed black
            // end would have nothing to show. The comparison is the
            // aggregate mean over the extreme 5 % of the pixels.
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = HighContrastEdit();
            neutral.Shadows = 100f;
            neutral.Blacks = 0f;
            var wb = neutral.Clone();
            wb.Film.WbAmount = 100f;
            wb.Film.WbShadow = -60f;
            wb.Film.WbHighlight = 60f;

            int width;
            int height;
            byte[] neutralFrame;
            byte[] wbFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                width = image.Width;
                height = image.Height;
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                wbFrame = await RenderAsync(engine, image, wb, lift);
            }
            Assert.NotEqual(neutralFrame, wbFrame);

            int pixels = width * height;
            var luma = new double[pixels];
            for (int i = 0; i < pixels; i++) luma[i] = LumaAt(neutralFrame, i);
            var order = new int[pixels];
            for (int i = 0; i < pixels; i++) order[i] = i;
            Array.Sort(order, (a, b) => luma[a].CompareTo(luma[b]));

            int take = Math.Max(1, pixels * 5 / 100);
            double darkNeutral = MeanRedMinusBlue(neutralFrame, order, 0, take);
            double darkWb = MeanRedMinusBlue(wbFrame, order, 0, take);
            double brightNeutral = MeanRedMinusBlue(neutralFrame, order, pixels - take, take);
            double brightWb = MeanRedMinusBlue(wbFrame, order, pixels - take, take);
            _output.WriteLine(
                $"mean R-B of the darkest 5 % ({take} px): neutral {darkNeutral:0.###} -> {darkWb:0.###}; " +
                $"brightest 5 %: neutral {brightNeutral:0.###} -> {brightWb:0.###}");

            Assert.True(brightWb - brightNeutral > 0,
                $"the highlight tint must warm the brightest 5 %: " +
                $"R-B {brightNeutral:0.###} -> {brightWb:0.###}");
            Assert.True(darkWb - darkNeutral < 0,
                $"the shadow tint must cool the darkest 5 %: " +
                $"R-B {darkNeutral:0.###} -> {darkWb:0.###}");
        }

        [Fact]
        public async Task WbCrossoverRoiEqualsCropOfFull()
        {
            // The crossover is pointwise: unlike the glow it does not force
            // the whole-frame path, so a ROI tile is the crop of the full one.
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edit = BaseEdit();
            edit.Film.WbAmount = 100f;
            edit.Film.WbShadow = 100f;
            edit.Film.WbHighlight = -100f;

            byte[] expected;
            byte[] tile;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                byte[] full = await RenderAsync(engine, image, edit, lift);
                int roiX = image.Width / 4;
                int roiY = image.Height / 4;
                int roiW = Math.Max(2, image.Width / 2);
                int roiH = Math.Max(2, image.Height / 2);
                expected = Crop(full, image.Width, roiX, roiY, roiW, roiH);
                tile = await RenderAsync(
                    engine, image, edit, lift,
                    new RenderPreviewRequest(
                        TargetWidth: roiW,
                        TargetHeight: roiH,
                        RoiX: roiX,
                        RoiY: roiY,
                        RoiW: roiW,
                        RoiH: roiH));
            }
            Assert.Equal(expected, tile);
        }

        [Fact]
        public async Task DiffusionWithReuseAndHalationActiveStillChangesTheRender()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var reuse = BaseEdit();
            reuse.Film.HalationAmount = 80f;
            reuse.Film.DiffusionAmount = 100f;
            reuse.Film.DiffusionReuseHalation = true;

            byte[] neutralFrame;
            byte[] reuseFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                reuseFrame = await RenderAsync(engine, image, reuse, lift);
            }
            Assert.NotEqual(neutralFrame, reuseFrame);
        }

        [Fact]
        public async Task CompareIsUnaffected()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var neutral = BaseEdit();
            var film = BaseEdit();
            film.Film.HalationAmount = 100f;
            film.Film.HalationRadius = 80f;
            film.Film.DiffusionAmount = 60f;
            film.Film.WbAmount = 40f;
            film.Film.WbShadow = -20f;
            film.Film.WbHighlight = 25f;

            byte[] neutralCompare;
            byte[] filmCompare;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                var compare = new RenderPreviewRequest(
                    TargetWidth: image.Width,
                    TargetHeight: image.Height,
                    ForceNeutralCompare: true);
                neutralCompare = await RenderAsync(engine, image, neutral, lift, compare);
                filmCompare = await RenderAsync(engine, image, film, lift, compare);
            }
            Assert.Equal(neutralCompare, filmCompare);
        }

        private static RawEditParameters BaseEdit() => new()
        {
            FilmProfile = FilmProfileId.Provia,
            WhiteBalance = WhiteBalancePreset.AsShot
        };

        /// <summary>A steep tone curve, so the frame has real highlights
        /// and blacks for the diffusion's peak clamp and black guard.</summary>
        private static RawEditParameters HighContrastEdit()
        {
            var edit = BaseEdit();
            edit.Contrast = 100f;
            edit.Highlights = -100f;
            edit.Shadows = -100f;
            edit.Whites = 100f;
            edit.Blacks = -100f;
            return edit;
        }

        private static async Task<byte[]> RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift)
        {
            return await RenderAsync(
                engine, image, edit, lift,
                new RenderPreviewRequest(
                    TargetWidth: image.Width,
                    TargetHeight: image.Height));
        }

        private static async Task<byte[]> RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift,
            RenderPreviewRequest request)
        {
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f, request);
            return frame.BgraBytes;
        }

        private static byte[] Crop(byte[] bgra, int width, int x, int y, int w, int h)
        {
            var output = new byte[w * h * 4];
            for (int row = 0; row < h; row++)
            {
                Buffer.BlockCopy(bgra, ((y + row) * width + x) * 4, output, row * w * 4, w * 4);
            }
            return output;
        }

        /// <summary>The mean absolute BGRA difference, alpha ignored.</summary>
        private static double MeanAbsDiff(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            double sum = 0;
            long count = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                sum += Math.Abs(a[i] - b[i]) +
                       Math.Abs(a[i + 1] - b[i + 1]) +
                       Math.Abs(a[i + 2] - b[i + 2]);
                count += 3;
            }
            return sum / count;
        }

        /// <summary>The total absolute BGRA difference, alpha ignored.</summary>
        private static double TotalAbsDiff(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            double sum = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                sum += Math.Abs(a[i] - b[i]) +
                       Math.Abs(a[i + 1] - b[i + 1]) +
                       Math.Abs(a[i + 2] - b[i + 2]);
            }
            return sum;
        }

        private static (int X, int Y) BrightestPixel(byte[] bgra, int width, int height)
        {
            int bestX = 0, bestY = 0;
            double best = -1;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int o = (y * width + x) * 4;
                    double luma = 0.114 * bgra[o] + 0.587 * bgra[o + 1] + 0.299 * bgra[o + 2];
                    if (luma > best)
                    {
                        best = luma;
                        bestX = x;
                        bestY = y;
                    }
                }
            }
            return (bestX, bestY);
        }

        private static double MeanLuma(
            byte[] bgra, int width, int height, int x, int y, int window)
        {
            double sum = 0;
            int count = 0;
            for (int dy = -window; dy <= window; dy++)
            {
                for (int dx = -window; dx <= window; dx++)
                {
                    int px = x + dx;
                    int py = y + dy;
                    if (px < 0 || py < 0 || px >= width || py >= height) continue;
                    int o = (py * width + px) * 4;
                    sum += 0.114 * bgra[o] + 0.587 * bgra[o + 1] + 0.299 * bgra[o + 2];
                    count++;
                }
            }
            return sum / Math.Max(1, count);
        }

        /// <summary>The luma of one BGRA pixel.</summary>
        private static double LumaAt(byte[] bgra, int pixel)
        {
            int o = pixel * 4;
            return 0.114 * bgra[o] + 0.587 * bgra[o + 1] + 0.299 * bgra[o + 2];
        }

        /// <summary>The mean red minus blue of a run of BGRA pixels.</summary>
        private static double MeanRedMinusBlue(byte[] bgra, int[] order, int start, int count)
        {
            double sum = 0;
            for (int k = start; k < start + count; k++)
            {
                int o = order[k] * 4;
                sum += bgra[o + 2] - bgra[o];
            }
            return sum / count;
        }

        /// <summary>The largest value of each BGRA color channel, B, G, R.</summary>
        private static int[] ChannelMax(byte[] bgra)
        {
            var max = new int[3];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                for (int c = 0; c < 3; c++)
                {
                    if (bgra[i + c] > max[c]) max[c] = bgra[i + c];
                }
            }
            return max;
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
