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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S36: a synthetic identity .cube and a channel-swap cube through the
    /// real GreyCard engine, bound exactly as a custom selection binds in
    /// the editor. Skips without the DLL or the repo RAW.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class GreyCardCustomLutNativeTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardCustomLutNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task IdentityCube_FinishAgreesWithTheSrgbOracle()
        {
            if (!TrySetup(out var fixture)) return;
            using var fixtureScope = fixture;
            await using var engine = fixture.Engine;
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;

            string id = ImportCube(fixture, "identity", IdentityCubeText(5));
            Assert.True(GreyCardCustomLutAdapter.TryBuildNativeCube(
                fixture.Service, id, out byte[] bytes, out CustomLutInputSpace space,
                out _, out string? error), error);
            Assert.Equal(CustomLutInputSpace.Rec709Srgb, space);
            Assert.True(GreyCardFujifilmStage.SetLut(
                engine.HandleForTests, FilmProfileId.Provia, bytes, out string? setError), setError);

            // A custom identity LUT is a no-op in Fujify's Stage B: the
            // display sRGB value it returns is the sRGB encoding of the
            // scene. The GreyCard finish must agree with that oracle.
            var linearSrgb = new (float R, float G, float B)[]
            {
                (0.01f, 0.02f, 0.03f),
                (0.05f, 0.05f, 0.05f),
                (0.12f, 0.30f, 0.08f),
                (0.18f, 0.18f, 0.18f),
                (0.40f, 0.10f, 0.25f),
                (0.50f, 0.50f, 0.50f),
                (0.90f, 0.85f, 0.75f)
            };
            var scene = new float[linearSrgb.Length * 3];
            for (int i = 0; i < linearSrgb.Length; i++)
            {
                FLog2ColorPipeline.LinearSrgbToFGamut(
                    linearSrgb[i].R, linearSrgb[i].G, linearSrgb[i].B,
                    out float fr, out float fg, out float fb);
                scene[i * 3] = fr;
                scene[i * 3 + 1] = fg;
                scene[i * 3 + 2] = fb;
            }

            float[] finished = scene.ToArray();
            Assert.True(GreyCardFujifilmStage.Apply(
                engine.HandleForTests, FilmProfileId.Provia, 1f, preserveHue: false,
                exposureEv: 0f, finished, out string? applyError), applyError);

            int max = 0;
            for (int i = 0; i < linearSrgb.Length; i++)
            {
                GreyCardCustomLutAdapter.WorkingToLinearSrgb(
                    finished[i * 3], finished[i * 3 + 1], finished[i * 3 + 2],
                    out float sr, out float sg, out float sb);
                float rr = FLog2ColorPipeline.LinearToSrgbChannel(sr);
                float rg = FLog2ColorPipeline.LinearToSrgbChannel(sg);
                float rb = FLog2ColorPipeline.LinearToSrgbChannel(sb);
                float er = FLog2ColorPipeline.LinearToSrgbChannel(linearSrgb[i].R);
                float eg = FLog2ColorPipeline.LinearToSrgbChannel(linearSrgb[i].G);
                float eb = FLog2ColorPipeline.LinearToSrgbChannel(linearSrgb[i].B);
                max = Math.Max(max, Code(rr, er));
                max = Math.Max(max, Code(rg, eg));
                max = Math.Max(max, Code(rb, eb));
            }

            _output.WriteLine(
                "S36 identity cube through the finish: max |8-bit diff to the sRGB oracle| = {0}", max);
            Assert.True(max <= 2, $"identity cube changed the LUT stage by {max} codes; the LUT tolerance is 2");
        }

        [Fact]
        public async Task MissingCustomLut_FallsBackToNeutralAndRaisesAMessage()
        {
            if (!TrySetup(out var fixture)) return;
            using var fixtureScope = fixture;
            await using var engine = fixture.Engine;
            using var image = await engine.OpenAsync(
                fixture.RawPath, new RenderOpenOptions(MaxEdge: 1600));
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;

            string? message = null;
            engine.CustomLutError += m => message = m;

            RawEditParameters missing = CustomEdit("does-not-exist");
            RawEditParameters neutral = NeutralEdit();
            var (targetW, targetH) = TargetOf(image.Width, image.Height, 512);
            var request = new RenderPreviewRequest(TargetWidth: targetW, TargetHeight: targetH);

            PreviewFrame fallback = await engine.RenderPreviewAsync(
                image, missing, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            PreviewFrame neutralFrame = await engine.RenderPreviewAsync(
                image, neutral, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);

            Assert.NotNull(message);
            Assert.Contains("Custom LUT 'does-not-exist' was not found", message);
            var (meanDe, _, _) = ImageMetrics.DeltaE2000(
                neutralFrame.BgraBytes, fallback.BgraBytes, fallback.Width, fallback.Height);
            Assert.True(meanDe < 0.5, $"the missing LUT fallback was not neutral (dE {meanDe:F2})");
        }

        [Fact]
        public async Task ChannelSwapCube_ChangesTheRenderClearly()
        {
            if (!TrySetup(out var fixture)) return;
            using var fixtureScope = fixture;
            await using var engine = fixture.Engine;
            using var image = await engine.OpenAsync(
                fixture.RawPath, new RenderOpenOptions(MaxEdge: 1600));
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;

            string id = ImportCube(fixture, "swap",
                CubeText(5, (r, g, b) => (g, b, r)));
            RawEditParameters neutral = NeutralEdit();
            RawEditParameters custom = CustomEdit(id);
            var (targetW, targetH) = TargetOf(image.Width, image.Height, 512);
            var request = new RenderPreviewRequest(TargetWidth: targetW, TargetHeight: targetH);

            PreviewFrame neutralFrame = await engine.RenderPreviewAsync(
                image, neutral, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            PreviewFrame customFrame = await engine.RenderPreviewAsync(
                image, custom, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);

            double mean = MeanChannelDiff(neutralFrame.BgraBytes, customFrame.BgraBytes);
            var (meanDe, _, _) = ImageMetrics.DeltaE2000(
                neutralFrame.BgraBytes, customFrame.BgraBytes, neutralFrame.Width, neutralFrame.Height);
            _output.WriteLine(
                "S36 swap cube vs neutral: mean 8-bit channel diff {0:F2}, dE2000 mean {1:F3}",
                mean, meanDe);
            Assert.True(mean > 8.0, $"the channel-swap cube barely changed the render (mean {mean:F2})");
        }

        [Fact]
        public async Task Roi_MatchesTheFullRenderCrop_WithACustomLut()
        {
            if (!TrySetup(out var fixture)) return;
            using var fixtureScope = fixture;
            await using var engine = fixture.Engine;
            using var image = await engine.OpenAsync(
                fixture.RawPath, new RenderOpenOptions(MaxEdge: 1600));
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;

            string id = ImportCube(fixture, "swap_roi",
                CubeText(5, (r, g, b) => (g, b, r)));
            RawEditParameters custom = CustomEdit(id);
            int w = image.Width;
            int h = image.Height;
            int roiX = w / 4;
            int roiY = h / 4;
            int roiW = Math.Max(2, w / 2);
            int roiH = Math.Max(2, h / 2);

            PreviewFrame whole = await engine.RenderPreviewAsync(
                image, custom, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest(TargetWidth: w, TargetHeight: h));
            PreviewFrame roi = await engine.RenderPreviewAsync(
                image, custom, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest(
                    TargetWidth: roiW, TargetHeight: roiH,
                    RoiX: roiX, RoiY: roiY, RoiW: roiW, RoiH: roiH));

            byte[] expected = Crop(whole.BgraBytes, whole.Width, roiX, roiY, roiW, roiH);
            var (meanDe, p95, maxDe) = ImageMetrics.DeltaE2000(expected, roi.BgraBytes, roiW, roiH);
            _output.WriteLine(
                "S36 custom-LUT ROI vs full crop: dE2000 mean {0:F3} p95 {1:F3} max {2:F3}",
                meanDe, p95, maxDe);
            Assert.True(meanDe < 1.0, $"ROI and the full render crop differ by dE {meanDe:F2}");
        }

        [Fact]
        public async Task CompareFrame_HasNoCustomLut()
        {
            if (!TrySetup(out var fixture)) return;
            using var fixtureScope = fixture;
            await using var engine = fixture.Engine;
            using var image = await engine.OpenAsync(
                fixture.RawPath, new RenderOpenOptions(MaxEdge: 1600));
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;

            string id = ImportCube(fixture, "swap_compare",
                CubeText(5, (r, g, b) => (g, b, r)));
            RawEditParameters custom = CustomEdit(id);
            RawEditParameters neutral = NeutralEdit();
            var (targetW, targetH) = TargetOf(image.Width, image.Height, 512);
            var graded = new RenderPreviewRequest(TargetWidth: targetW, TargetHeight: targetH);
            var compared = graded with { ForceNeutralCompare = true };

            PreviewFrame gradedFrame = await engine.RenderPreviewAsync(
                image, custom, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, graded);
            PreviewFrame neutralFrame = await engine.RenderPreviewAsync(
                image, neutral, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, graded);
            PreviewFrame compareFrame = await engine.RenderPreviewAsync(
                image, custom, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, compared);

            var (compareDe, _, _) = ImageMetrics.DeltaE2000(
                neutralFrame.BgraBytes, compareFrame.BgraBytes, neutralFrame.Width, neutralFrame.Height);
            var (gradedDe, _, _) = ImageMetrics.DeltaE2000(
                gradedFrame.BgraBytes, compareFrame.BgraBytes, gradedFrame.Width, gradedFrame.Height);
            _output.WriteLine(
                "S36 compare vs neutral dE mean {0:F3}; compare vs graded dE mean {1:F3}",
                compareDe, gradedDe);
            Assert.True(compareDe < 1.0, $"the compare frame kept the custom LUT (dE {compareDe:F2})");
            Assert.True(gradedDe > 5.0, $"the graded frame did not apply the custom LUT (dE {gradedDe:F2})");

            // After compare, the graded selection must bind again and match
            // the earlier graded frame.
            PreviewFrame again = await engine.RenderPreviewAsync(
                image, custom, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, graded);
            var (againDe, _, _) = ImageMetrics.DeltaE2000(
                gradedFrame.BgraBytes, again.BgraBytes, gradedFrame.Width, gradedFrame.Height);
            Assert.True(againDe < 0.5, $"the custom LUT was not re-bound after compare (dE {againDe:F2})");
        }

        private sealed class Fixture : IDisposable
        {
            public required GreyCardRenderEngine Engine { get; init; }
            public required OfficialLutService Service { get; init; }
            public required string Root { get; init; }
            public required string RawPath { get; init; }

            public void Dispose()
            {
                Engine.Dispose();
                try { Directory.Delete(Root, true); } catch { }
            }
        }

        private bool TrySetup(out Fixture fixture)
        {
            fixture = null!;
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return false;
            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return false;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw)) return false;

            string temp = Path.Combine(Path.GetTempPath(),
                "fujify_gc_customlut_native_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var service = new OfficialLutService(temp);
            var engine = new GreyCardRenderEngine(lutService: service);
            if (engine.HandleForTests == IntPtr.Zero)
            {
                engine.Dispose();
                try { Directory.Delete(temp, true); } catch { }
                TestRequirements.Native(_output, "GreyCard engine handle", available: false);
                return false;
            }

            fixture = new Fixture
            {
                Engine = engine,
                Service = service,
                Root = temp,
                RawPath = raw
            };
            return true;
        }

        private static string ImportCube(Fixture fixture, string name, string text)
        {
            string source = Path.Combine(fixture.Root, name + ".cube");
            File.WriteAllText(source, text);
            CustomLutSpec spec = fixture.Service.ImportCustomLutFile(source);
            return spec.Id;
        }

        private static RawEditParameters NeutralEdit() => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot,
            ExposureEv = 0f,
            LutStrength = 100f
        };

        private static RawEditParameters CustomEdit(string id)
        {
            RawEditParameters edit = NeutralEdit();
            edit.FilmProfile = FilmProfileId.CustomLut;
            edit.CustomLutId = id;
            return edit;
        }

        private static (int Width, int Height) TargetOf(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)),
                    Math.Max(1, (int)Math.Round(height * scale)));
        }

        private static int Code(float actual, float expected) =>
            Math.Abs((int)Math.Round(actual * 255.0) - (int)Math.Round(expected * 255.0));

        private static double MeanChannelDiff(byte[] a, byte[] b)
        {
            double sum = 0;
            for (int i = 0; i < a.Length; i++)
            {
                sum += Math.Abs(a[i] - b[i]);
            }
            return sum / a.Length;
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

        private static string IdentityCubeText(int size) =>
            CubeText(size, (r, g, b) => (r, g, b));

        private static string CubeText(int size, Func<float, float, float, (float R, float G, float B)> cell)
        {
            var sb = new StringBuilder();
            sb.Append("LUT_3D_SIZE ").Append(size).Append('\n');
            float denom = size - 1;
            for (int b = 0; b < size; b++)
            for (int g = 0; g < size; g++)
            for (int r = 0; r < size; r++)
            {
                var (cr, cg, cb) = cell(r / denom, g / denom, b / denom);
                sb.Append(Format(cr)).Append(' ')
                    .Append(Format(cg)).Append(' ')
                    .Append(Format(cb)).Append('\n');
            }
            return sb.ToString();
        }

        private static string Format(float value) =>
            value.ToString("0.######", CultureInfo.InvariantCulture);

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