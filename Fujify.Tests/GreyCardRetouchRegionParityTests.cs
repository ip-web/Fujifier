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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S43: the dirty-region update against the whole develop. Every
    /// spot edit the editor makes, on a real RAW, within the stated
    /// tolerance: two 8-bit codes per channel.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardRetouchRegionParityTests : IClassFixture<GcAfterClassFixture>
    {
        private const float Tolerance = 2f;

        private readonly ITestOutputHelper _output;

        public GreyCardRetouchRegionParityTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public async Task EverySpotEditUpdatesOnlyItsDirtyRegion()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            using var cacheEngine = new GreyCardRenderEngine();
            using IOpenImage cacheImage = await cacheEngine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            int w = cacheImage.Width, h = cacheImage.Height;
            float lift = await cacheEngine.ComputeBaseLiftAsync(raw, cacheImage, 100);
            RawEditParameters first = OneSpot(0.4f, 0.42f, SpotMode.Heal, 0.03f);
            await RenderFullAsync(cacheEngine, cacheImage, first, lift);

            using var referenceEngine = new GreyCardRenderEngine();
            using IOpenImage reference = await referenceEngine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            _output.WriteLine(
                "{0}: {1}x{2}, tolerance {3} codes", Path.GetFileName(raw), w, h, Tolerance);

            RawEditParameters second = first.Clone();
            second.Spots.Add(Spot(0.6f, 0.5f, SpotMode.Heal, 0.03f));
            RawEditParameters moved = second.Clone();
            moved.Spots[1].Points[0] = new MaskStrokePoint(0.63f, 0.53f);
            RawEditParameters resized = second.Clone();
            resized.Spots[1].Size = 0.045f;
            RawEditParameters translucent = second.Clone();
            translucent.Spots[1].Opacity = 55f;
            RawEditParameters toggled = second.Clone();
            toggled.Spots[1].Mode = SpotMode.Clone;
            RawEditParameters deleted = second.Clone();
            deleted.Spots.RemoveAt(1);
            RawEditParameters overlapped = second.Clone();
            overlapped.Spots.Add(Spot(0.66f, 0.54f, SpotMode.Clone, 0.03f));
            overlapped.Spots[2].SourceOffsetX = -0.05f;
            overlapped.Spots[2].SourceOffsetY = -0.03f;
            RawEditParameters edge = second.Clone();
            edge.Spots.Add(Spot(0.01f, 0.65f, SpotMode.Heal, 0.03f));

            await Check("add", cacheEngine, cacheImage, referenceEngine, reference,
                second, second.Spots[1], w, h, lift);
            await Check("move", cacheEngine, cacheImage, referenceEngine, reference,
                moved, moved.Spots[1], w, h, lift, second.Spots[1]);
            await Check("resize", cacheEngine, cacheImage, referenceEngine, reference,
                resized, resized.Spots[1], w, h, lift, second.Spots[1]);
            await Check("opacity", cacheEngine, cacheImage, referenceEngine, reference,
                translucent, translucent.Spots[1], w, h, lift, second.Spots[1]);
            await Check("toggle heal/clone", cacheEngine, cacheImage, referenceEngine, reference,
                toggled, toggled.Spots[1], w, h, lift, second.Spots[1]);
            await Check("delete", cacheEngine, cacheImage, referenceEngine, reference,
                deleted, second.Spots[1], w, h, lift);
            await Check("two overlapping", cacheEngine, cacheImage, referenceEngine, reference,
                overlapped, overlapped.Spots[2], w, h, lift, overlapped.Spots[1]);
            await Check("edge", cacheEngine, cacheImage, referenceEngine, reference,
                edge, edge.Spots[2], w, h, lift);
        }

        [Fact]
        public async Task TheRegionRailRefusesEachFallbackCase()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            int w = image.Width, h = image.Height;
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            RawEditParameters first = OneSpot(0.4f, 0.42f, SpotMode.Heal, 0.03f);
            await RenderFullAsync(engine, image, first, lift);
            (int X, int Y, int W, int H) rect = SpotRect(first.Spots[0], w, h);

            RawEditParameters Geom() { var e = first.Clone(); e.Rotation90Steps = 1; return e; }
            RawEditParameters Glow() { var e = first.Clone(); e.HighlightDiffusion = 40f; return e; }
            RawEditParameters Haze() { var e = first.Clone(); e.Clarity = 0f; e.Dehaze = 50f; return e; }
            RawEditParameters Marks() { var e = first.Clone(); e.Masks.Add(AllMask()); return e; }
            RawEditParameters Upstream() { var e = first.Clone(); e.ExposureEv = 0.5f; return e; }

            Assert.Null(await RegionOrNull(engine, image, Geom(), lift, rect));
            Assert.Null(await RegionOrNull(engine, image, Glow(), lift, rect));
            Assert.Null(await RegionOrNull(engine, image, Haze(), lift, rect));
            Assert.Null(await RegionOrNull(engine, image, Upstream(), lift, rect));

            // Masks reach the engine through a full render, as the editor
            // sends them; then the rail must refuse.
            await RenderFullAsync(engine, image, Marks(), lift);
            Assert.Null(await RegionOrNull(engine, image, Marks(), lift, rect));
            engine.ClearMasks();

            using var fresh = new GreyCardRenderEngine();
            using IOpenImage uncached = await fresh.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            float freshLift = await fresh.ComputeBaseLiftAsync(raw, uncached, 100);
            Assert.Null(await RegionOrNull(fresh, uncached, first, freshLift, rect));
            _output.WriteLine("fallbacks: geometry, glow, dehaze, masks, upstream and no base refused");
        }

        [Fact]
        public async Task ARedEyeEditServesItsRegionAndMasksRefuseIt()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            int w = image.Width, h = image.Height;
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off
            };
            // A pet eye darkens its whole disc, so the test does not
            // depend on a red pupil in the sample frame.
            edit.RedEyes.Add(new RedEyeCorrection
            {
                CenterX = 0.5f,
                CenterY = 0.5f,
                RadiusX = 0.06f,
                RadiusY = 0.05f,
                PupilSize = 50f,
                Darken = 65f,
                IsPetEye = true,
                AddCatchlight = true
            });
            (int X, int Y, int W, int H) rect = EyeRect(edit, edit.RedEyes[0], w, h);
            byte[] expected = await RenderFullAsync(engine, image, edit, lift);
            byte[]? region = await RegionOrNull(engine, image, edit, lift, rect);
            Assert.NotNull(region);
            float worst = WorstWithin(expected, region!, rect, w);
            _output.WriteLine("red-eye region: max {0:F1} codes over {1}x{2}", worst, rect.W, rect.H);
            Assert.True(worst <= Tolerance, $"red-eye region differs by {worst:F1}");

            var masked = edit.Clone();
            masked.Masks.Add(AllMask());
            await RenderFullAsync(engine, image, masked, lift);
            Assert.Null(await RegionOrNull(engine, image, masked, lift, rect));
            engine.ClearMasks();
        }

        [Fact]
        public async Task AFillSpotServesItsRegionAtTheCentreAndAnEdge()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            int w = image.Width, h = image.Height;
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var baseEdit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off
            };

            var centre = baseEdit.Clone();
            centre.Spots.Add(FillSpot(0.5f, 0.5f, 0.06f));
            await FillRegionMatches("centre", engine, image, centre, centre.Spots[0], w, h, lift);

            var edge = centre.Clone();
            edge.Spots.Add(FillSpot(0.03f, 0.55f, 0.02f));
            await FillRegionMatches("edge", engine, image, edge, edge.Spots[1], w, h, lift);

            // A fill whose box passes the region's share falls back.
            var big = baseEdit.Clone();
            big.Spots.Add(FillSpot(0.5f, 0.5f, 0.2f));
            (int X, int Y, int W, int H) bigRect = SpotRect(big.Spots[0], w, h);
            Assert.Null(await RegionOrNull(engine, image, big, lift, bigRect));
        }

        private async Task FillRegionMatches(
            string name, GreyCardRenderEngine engine, IOpenImage image,
            RawEditParameters edit, SpotAdjustment spot, int w, int h, float lift)
        {
            (int X, int Y, int W, int H) rect = SpotRect(spot, w, h);
            byte[] expected = await RenderFullAsync(engine, image, edit, lift);
            byte[]? region = await RegionOrNull(engine, image, edit, lift, rect);
            Assert.NotNull(region);
            float worst = WorstWithin(expected, region!, rect, w);
            _output.WriteLine("fill {0}: max {1:F1} codes over {2}x{3}", name, worst, rect.W, rect.H);
            Assert.True(worst <= Tolerance, $"fill {name}: region differs by {worst:F1}");
        }

        private static SpotAdjustment FillSpot(float ux, float uy, float size) => new()
        {
            Mode = SpotMode.Fill,
            Size = size,
            Feather = 35f,
            Opacity = 100f,
            Points = [new MaskStrokePoint(ux, uy)]
        };

        private static float WorstWithin(
            byte[] full, byte[] region, (int X, int Y, int W, int H) rect, int width)
        {
            float worst = 0f;
            for (int row = 0; row < rect.H; row++)
            {
                for (int col = 0; col < rect.W; col++)
                {
                    int f = ((rect.Y + row) * width + rect.X + col) * 4;
                    int r = (row * rect.W + col) * 4;
                    for (int c = 0; c < 3; c++)
                    {
                        worst = Math.Max(worst, Math.Abs(full[f + c] - region[r + c]));
                    }
                }
            }
            return worst;
        }

        private static (int X, int Y, int W, int H) EyeRect(
            RawEditParameters edit, RedEyeCorrection eye, int width, int height)
        {
            float aspect = width / (float)Math.Max(1, height);
            (float nx, float ny) = SpotCoordinateMapper.PlaneToNative(
                edit, eye.CenterX, eye.CenterY, aspect);
            double rx = SpotCoordinateMapper.NativeRadiusPixels(eye.RadiusX, aspect, width);
            double ry = SpotCoordinateMapper.NativeRadiusPixels(eye.RadiusY, aspect, width);
            double r = Math.Max(rx, ry);
            double finalR = Math.Max(1.5, r * 1.15);
            double reach = Math.Max(
                1.4,
                Math.Max(Math.Abs(eye.CatchlightOffsetX), Math.Abs(eye.CatchlightOffsetY)) + 0.22);
            double half = r + finalR * reach + 4.0;
            double px = nx * width, py = ny * width;
            int x0 = Math.Clamp((int)Math.Floor(px - half), 0, width - 1);
            int y0 = Math.Clamp((int)Math.Floor(py - half), 0, height - 1);
            int x1 = Math.Clamp((int)Math.Ceiling(px + half), x0 + 1, width);
            int y1 = Math.Clamp((int)Math.Ceiling(py + half), y0 + 1, height);
            return (x0, y0, x1 - x0, y1 - y0);
        }

        private async Task Check(
            string name,
            GreyCardRenderEngine cacheEngine, IOpenImage cacheImage,
            GreyCardRenderEngine referenceEngine, IOpenImage reference,
            RawEditParameters edit, SpotAdjustment changed, int w, int h, float lift,
            SpotAdjustment? previous = null)
        {
            (int X, int Y, int W, int H) rect = SpotRect(changed, w, h);
            if (previous != null)
            {
                rect = Union(rect, SpotRect(previous, w, h));
            }
            byte[] expected = await RenderFullAsync(referenceEngine, reference, edit, lift);
            byte[]? region = await RegionOrNull(cacheEngine, cacheImage, edit, lift, rect);
            Assert.NotNull(region);
            float worst = 0f;
            for (int row = 0; row < rect.H; row++)
            {
                for (int col = 0; col < rect.W; col++)
                {
                    int f = ((rect.Y + row) * w + rect.X + col) * 4;
                    int r = (row * rect.W + col) * 4;
                    for (int c = 0; c < 3; c++)
                    {
                        worst = Math.Max(worst, Math.Abs(expected[f + c] - region![r + c]));
                    }
                }
            }
            _output.WriteLine("{0}: max {1:F1} codes over {2}x{3}", name, worst, rect.W, rect.H);
            Assert.True(worst <= Tolerance, $"{name}: region differs by {worst:F1}");
        }

        private static Task<byte[]?> RegionOrNull(
            GreyCardRenderEngine engine, IOpenImage image, RawEditParameters edit,
            float lift, (int X, int Y, int W, int H) rect) =>
            engine.RenderRetouchRegionAsync(
                image, edit, lift, 5500f, 0f, rect.X, rect.Y, rect.W, rect.H,
                CancellationToken.None);

        private static async Task<byte[]> RenderFullAsync(
            GreyCardRenderEngine engine, IOpenImage image, RawEditParameters edit, float lift)
        {
            PreviewFrame frame = await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f,
                new RenderPreviewRequest(
                    TargetWidth: image.Width, TargetHeight: image.Height),
                CancellationToken.None);
            return frame.BgraBytes;
        }

        private static RawEditParameters OneSpot(
            float ux, float uy, SpotMode mode, float size)
        {
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off
            };
            edit.Spots.Add(Spot(ux, uy, mode, size));
            return edit;
        }

        private static SpotAdjustment Spot(float ux, float uy, SpotMode mode, float size) => new()
        {
            Mode = mode,
            Size = size,
            Feather = 35f,
            Opacity = 100f,
            Points = [new MaskStrokePoint(ux, uy)]
        };

        private static (int X, int Y, int W, int H) SpotRect(
            SpotAdjustment spot, int width, int height)
        {
            float aspect = width / (float)Math.Max(1, height);
            double radius =
                SpotCoordinateMapper.NativeRadiusPixels(spot.Size, aspect, width) + 4.0;
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (MaskStrokePoint point in spot.Points)
            {
                (float nx, float ny) = SpotCoordinateMapper.PlaneToNative(
                    new RawEditParameters(), point.X, point.Y, aspect);
                double px = nx * width;
                double py = ny * width;
                minX = Math.Min(minX, px - radius);
                minY = Math.Min(minY, py - radius);
                maxX = Math.Max(maxX, px + radius);
                maxY = Math.Max(maxY, py + radius);
            }
            int x0 = Math.Clamp((int)Math.Floor(minX), 0, width - 1);
            int y0 = Math.Clamp((int)Math.Floor(minY), 0, height - 1);
            int x1 = Math.Clamp((int)Math.Ceiling(maxX), x0 + 1, width);
            int y1 = Math.Clamp((int)Math.Ceiling(maxY), y0 + 1, height);
            return (x0, y0, x1 - x0, y1 - y0);
        }

        private static (int X, int Y, int W, int H) Union(
            (int X, int Y, int W, int H) a, (int X, int Y, int W, int H) b)
        {
            int x0 = Math.Min(a.X, b.X);
            int y0 = Math.Min(a.Y, b.Y);
            int x1 = Math.Max(a.X + a.W, b.X + b.W);
            int y1 = Math.Max(a.Y + a.H, b.Y + b.H);
            return (x0, y0, x1 - x0, y1 - y0);
        }

        private static ImageMask AllMask()
        {
            var mask = new ImageMask
            {
                IsEnabled = true,
                Components =
                [
                    new MaskComponent
                    {
                        Type = MaskComponentType.RadialGradient,
                        CenterX = 0.5f,
                        CenterY = 0.5f,
                        RadiusX = 0.4f,
                        RadiusY = 0.4f,
                        IsEnabled = true
                    }
                ]
            };
            mask.Adjustments.ExposureEv = 0.3f;
            return mask;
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
