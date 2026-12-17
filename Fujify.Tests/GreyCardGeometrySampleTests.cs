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
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S32.4: straighten and keystone render through GreyCard's geometry
    /// on D60, X-T4 and Z6, alone and combined with a crop, quarter
    /// turns and a flip. The fitted frame must hold no blank border, and
    /// two Fujify slider sets that name the same canonical transform must
    /// render identically.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardGeometrySampleTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardGeometrySampleTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task GeometryControlsRenderWithoutBlankBorders(string name)
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!TestRequirements.Fixture(_output, raw)) return;

            await using var engine = new GreyCardRenderEngine();
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var (tw, th) = GreyCardGroundTruthSupport.ScaleTo(image.Width, image.Height, 1024);
            var request = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: tw, TargetHeight: th);

            PreviewFrame Render(RawEditParameters edit) => engine.RenderPreviewAsync(
                image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request)
                .GetAwaiter().GetResult();

            var baselineEdit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false
            };
            var baseline = Render(baselineEdit);

            var straighten = baselineEdit.Clone();
            straighten.StraightenAngleDeg = 5f;
            var straightened = Render(straighten);

            var keystone = baselineEdit.Clone();
            keystone.PerspectiveVertical = 40f;
            var keystoned = Render(keystone);

            var combinedA = baselineEdit.Clone();
            combinedA.Rotation90Steps = 2;
            combinedA.FlipHorizontal = true;
            combinedA.CropLeft = 0.15f;
            combinedA.CropTop = 0.15f;
            combinedA.CropWidth = 0.6f;
            combinedA.CropHeight = 0.6f;
            combinedA.StraightenAngleDeg = 4f;
            combinedA.PerspectiveVertical = 25f;
            combinedA.PerspectiveHorizontal = -15f;
            var renderedA = Render(combinedA);

            var combinedB = combinedA.Clone();
            combinedB.Rotation90Steps = 0;
            combinedB.FlipHorizontal = false;
            combinedB.FlipVertical = true;
            var renderedB = Render(combinedB);

            double baselineDiff = Difference(baseline, straightened);
            double keystoneDiff = Difference(baseline, keystoned);
            double combinedDiff = Difference(baseline, renderedA);
            double blank = BlankFraction(renderedA);
            _output.WriteLine(
                "S32 geometry sample {0}: {1}x{2}; straighten {3:F4} mean abs, keystone {4:F4}, combined {5:F4}, blank {6:P2}",
                name, renderedA.Width, renderedA.Height, baselineDiff, keystoneDiff, combinedDiff, blank);

            Assert.Equal(baseline.Width, straightened.Width);
            Assert.Equal(baseline.Height, straightened.Height);
            Assert.Equal(baseline.Width, keystoned.Width);
            Assert.Equal(baseline.Height, keystoned.Height);
            Assert.True(baselineDiff > 0.002,
                $"{name}: a straighten should move the picture ({baselineDiff:F4})");
            Assert.True(keystoneDiff > 0.001,
                $"{name}: a keystone should move the picture ({keystoneDiff:F4})");
            Assert.True(combinedDiff > 0.002,
                $"{name}: the combined transform should move the picture ({combinedDiff:F4})");
            Assert.True(blank < 0.005,
                $"{name}: the fitted frame should hold no blank border ({blank:P2})");
            Assert.True(renderedA.BgraBytes.AsSpan().SequenceEqual(renderedB.BgraBytes),
                $"{name}: two slider sets naming the same canonical transform should render identically");
        }

        private static double Difference(PreviewFrame a, PreviewFrame b)
        {
            if (a.Width != b.Width || a.Height != b.Height) return 1.0;
            byte[] pa = a.BgraBytes, pb = b.BgraBytes;
            double sum = 0;
            int n = 0;
            for (int i = 0; i < pa.Length; i += 4)
            {
                sum += Math.Abs(pa[i] - pb[i]) +
                       Math.Abs(pa[i + 1] - pb[i + 1]) +
                       Math.Abs(pa[i + 2] - pb[i + 2]);
                n += 3;
            }
            return sum / (n * 255.0);
        }

        private static double BlankFraction(PreviewFrame frame)
        {
            byte[] p = frame.BgraBytes;
            int blank = 0;
            for (int i = 0; i < p.Length; i += 4)
            {
                if (p[i] <= 1 && p[i + 1] <= 1 && p[i + 2] <= 1) blank++;
            }
            return blank / (double)(p.Length / 4);
        }
    }
}
