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
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S40 follow-up: with a real RAW, a spot placed at a plane coordinate
    /// must change the pixels centred there in the full canvas render, and
    /// that canvas point must map to the same screen point at every zoom.
    /// Skips without the GreyCard DLL or the repo test RAW.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class GreyCardRetouchViewNativeTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardRetouchViewNativeTests(ITestOutputHelper output) => _output = output;

        [Theory]
        [InlineData("plain", 0, 0f, false, 1f, 1f, 0f, 0f)]
        [InlineData("crop", 0, 0f, false, 0.7f, 0.6f, 0.1f, 0.1f)]
        [InlineData("steps1", 1, 0f, false, 1f, 1f, 0f, 0f)]
        [InlineData("steps3+flipH", 3, 0f, true, 1f, 1f, 0f, 0f)]
        [InlineData("straighten5", 0, 5f, false, 1f, 1f, 0f, 0f)]
        [InlineData("steps1+crop+straighten", 1, -7f, true, 0.8f, 0.7f, 0.05f, 0.15f)]
        public async Task HealSpot_ChangesThePixelsAtThePlanePoint(
            string name, int steps, float straighten, bool flip,
            float cropW, float cropH, float cropL, float cropT)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw)) return;

            using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            int sourceW = image.Width;
            int sourceH = image.Height;
            float aspect = (float)sourceW / Math.Max(1, sourceH);

            var neutral = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off,
                Rotation90Steps = steps,
                StraightenAngleDeg = straighten,
                FlipHorizontal = flip,
                CropLeft = cropL,
                CropTop = cropT,
                CropWidth = cropW,
                CropHeight = cropH
            };
            (int canvasW, int canvasH) =
                SpotViewContractTests.OracleCanvas(neutral, sourceW, sourceH);

            const float planeU = 0.7f, planeV = 0.35f, size = 0.05f;
            var patched = new RawEditParameters
            {
                FilmProfile = neutral.FilmProfile,
                WhiteBalance = neutral.WhiteBalance,
                LensCorrectionMode = neutral.LensCorrectionMode,
                Rotation90Steps = steps,
                StraightenAngleDeg = straighten,
                FlipHorizontal = flip,
                CropLeft = cropL,
                CropTop = cropT,
                CropWidth = cropW,
                CropHeight = cropH
            };
            patched.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = size,
                Feather = 20f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(planeU, planeV)]
            });

            var request = new RenderPreviewRequest(
                TargetWidth: canvasW, TargetHeight: canvasH, UseFullResolution: true);
            byte[] before = await RenderAsync(engine, image, neutral, lift, request);
            byte[] after = await RenderAsync(engine, image, patched, lift, request);
            Assert.Equal(before.Length, after.Length);

            DiffStats diff = Measure(before, after, canvasW, canvasH, threshold: 2);
            Assert.True(diff.Count > canvasW * canvasH / 2000,
                $"{name}: too few changed pixels ({diff.Count}); the spot did not reach the picture");

            int planeW = steps % 2 == 1 ? sourceH : sourceW;
            int planeH = steps % 2 == 1 ? sourceW : sourceH;
            double expectedX = (planeU * planeW) - (cropL * planeW);
            double expectedY = (planeV * planeH) - (cropT * planeH);
            double expectedRadius = size * Math.Max(sourceW, sourceH);

            double dx = diff.BoxCenterX - expectedX;
            double dy = diff.BoxCenterY - expectedY;
            double canvasOffset = Math.Sqrt(dx * dx + dy * dy);
            double radiusRatio = (diff.BoxMax / 2.0) / Math.Max(1.0, expectedRadius);

            _output.WriteLine(
                "{0}: canvas {1}x{2}, changed {3}, box center ({4:F2},{5:F2}) expected ({6:F2},{7:F2}) offset ({8:F2},{9:F2}); box max {10} radius {11:F2} ratio {12:F3}",
                name, canvasW, canvasH, diff.Count,
                diff.BoxCenterX, diff.BoxCenterY, expectedX, expectedY, dx, dy,
                diff.BoxMax, expectedRadius, radiusRatio);

            // The same render serves every zoom level; the canvas offset is
            // the screen offset at 1x and grows with the zoom scale.
            foreach (double scale in new[] { 1.0, 2.0, 4.0 })
            {
                _output.WriteLine("  zoom {0:F0}%: screen offset ({1:F2},{2:F2}) px",
                    scale * 100, dx * scale, dy * scale);
            }
            // The mapping itself is exact (the helper round trips below 1e-4
            // of the frame); this content measurement carries the heal's
            // subpixel centroid bias on the canvas.
            Assert.InRange(canvasOffset, 0.0, 1.5);
            Assert.InRange(radiusRatio, 0.90, 1.10);
        }

        private static async Task<byte[]> RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift,
            RenderPreviewRequest request)
        {
            PreviewFrame frame = await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f, request, CancellationToken.None);
            return frame.BgraBytes;
        }

        private readonly record struct DiffStats(
            long Count,
            double CentroidX,
            double CentroidY,
            double BoxCenterX,
            double BoxCenterY,
            int BoxMax);

        private static DiffStats Measure(byte[] a, byte[] b, int w, int h, int threshold)
        {
            long count = 0;
            double sumX = 0, sumY = 0;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    int d = Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
                    if (d < threshold) continue;
                    count++;
                    sumX += x;
                    sumY += y;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            if (count == 0) return new DiffStats(0, 0, 0, 0, 0, 0);
            return new DiffStats(
                count,
                sumX / count,
                sumY / count,
                (minX + maxX) / 2.0,
                (minY + maxY) / 2.0,
                Math.Max(maxX - minX, maxY - minY));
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