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
    /// S33: the ACROS filter against the default Fujify engine. The
    /// official ACROS LUT is user-installed and never bundled, so this
    /// study runs only where it is present; the numbers are diagnostics,
    /// not pixel parity.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardFujifilmFilterStudyTests :
        IClassFixture<GcAfterClassFixture>,
        IClassFixture<GreyCardPreviewFixture>
    {
        private readonly ITestOutputHelper _output;
        private readonly GreyCardPreviewFixture _preview;

        public GreyCardFujifilmFilterStudyTests(
            ITestOutputHelper output, GreyCardPreviewFixture preview)
        {
            _output = output;
            _preview = preview;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task AcrosFilterAgainstTheDefaultEngine(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            var service = new OfficialLutService();
            if (service.ResolveLutFilePath(FilmProfileId.Acros) == null) return; // local-only

            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            if (!_preview.Grey.Capabilities.IsAvailable ||
                !_preview.Grey.Capabilities.SupportsPreview) return;
            var opened = await _preview.GetAsync(raw);
            var fuji = opened.Fujify;
            var grey = opened.Grey;
            var fujiImage = opened.FujifyImage;
            var greyImage = opened.GreyImage;
            float lift = opened.BaseLift;

            var (tw, th) = TargetOf(fujiImage.Width, fujiImage.Height, 512);
            var fujiRequest = new RenderPreviewRequest(
                RoiW: fujiImage.Width, RoiH: fujiImage.Height,
                TargetWidth: tw, TargetHeight: th);
            var greyRequest = new RenderPreviewRequest(
                RoiW: greyImage.Width, RoiH: greyImage.Height,
                TargetWidth: tw, TargetHeight: th);

            foreach (MonoColorFilter filter in new[]
                     {
                         MonoColorFilter.None, MonoColorFilter.Yellow,
                         MonoColorFilter.Red, MonoColorFilter.Green
                     })
            {
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Acros,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    ExposureEv = 0f,
                    LutStrength = 100f,
                    MonoFilter = filter
                };
                var a = await fuji.RenderPreviewAsync(
                    fujiImage, edit, lift,
                    fujiImage.Metadata.AsShotKelvin, fujiImage.Metadata.AsShotTint, fujiRequest);
                var b = await grey.RenderPreviewAsync(
                    greyImage, edit, lift,
                    greyImage.Metadata.AsShotKelvin, greyImage.Metadata.AsShotTint, greyRequest);
                if (a.Width != b.Width || a.Height != b.Height)
                {
                    _output.WriteLine("{0} ACROS {1}: size mismatch", name, filter);
                    continue;
                }

                var de = ImageMetrics.DeltaE2000WithMax(
                    a.BgraBytes, b.BgraBytes, a.Width, a.Height);
                var stats = Chroma(b.BgraBytes, a.Width, a.Height);
                _output.WriteLine(
                    "S33 ACROS {0} {1}: dE2000 mean {2:F2} p95 {3:F2} max {4:F2}; " +
                    "GreyCard luma {5:F4}, chroma {6:F4}",
                    name, filter, de.Mean, de.P95, de.Max, stats.Luma, stats.Chroma);

                Assert.True(stats.Chroma < 0.03,
                    $"{name} {filter}: the ACROS LUT should render monochrome ({stats.Chroma:F4})");
            }
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task ColorChromeAgainstTheDefaultEngine(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            var service = new OfficialLutService();
            if (service.ResolveLutFilePath(FilmProfileId.Provia) == null) return; // local-only

            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            if (!_preview.Grey.Capabilities.IsAvailable ||
                !_preview.Grey.Capabilities.SupportsPreview) return;
            var opened = await _preview.GetAsync(raw);
            var fuji = opened.Fujify;
            var grey = opened.Grey;
            var fujiImage = opened.FujifyImage;
            var greyImage = opened.GreyImage;
            float lift = opened.BaseLift;

            var (tw, th) = TargetOf(fujiImage.Width, fujiImage.Height, 512);
            var fujiRequest = new RenderPreviewRequest(
                RoiW: fujiImage.Width, RoiH: fujiImage.Height,
                TargetWidth: tw, TargetHeight: th);
            var greyRequest = new RenderPreviewRequest(
                RoiW: greyImage.Width, RoiH: greyImage.Height,
                TargetWidth: tw, TargetHeight: th);

            var cases = new (string Label, EffectStrength Chrome, EffectStrength Blue)[]
            {
                ("off", EffectStrength.Off, EffectStrength.Off),
                ("chrome 0.5", EffectStrength.Weak, EffectStrength.Off),
                ("chrome 1.0", EffectStrength.Strong, EffectStrength.Off),
                ("fx blue 0.5", EffectStrength.Off, EffectStrength.Weak),
                ("fx blue 1.0", EffectStrength.Off, EffectStrength.Strong)
            };
            foreach (var (label, chrome, blue) in cases)
            {
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Provia,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    ExposureEv = 0f,
                    LutStrength = 100f,
                    ColorChrome = chrome,
                    ColorChromeBlue = blue
                };
                var a = await fuji.RenderPreviewAsync(
                    fujiImage, edit, lift,
                    fujiImage.Metadata.AsShotKelvin, fujiImage.Metadata.AsShotTint, fujiRequest);
                var b = await grey.RenderPreviewAsync(
                    greyImage, edit, lift,
                    greyImage.Metadata.AsShotKelvin, greyImage.Metadata.AsShotTint, greyRequest);
                if (a.Width != b.Width || a.Height != b.Height) continue;

                var de = ImageMetrics.DeltaE2000WithMax(
                    a.BgraBytes, b.BgraBytes, a.Width, a.Height);
                double gcChroma = Chroma(b.BgraBytes, a.Width, a.Height).Chroma;
                double fujiChroma = Chroma(a.BgraBytes, a.Width, a.Height).Chroma;
                _output.WriteLine(
                    "S33 Color Chrome {0} {1}: dE2000 mean {2:F2} p95 {3:F2} max {4:F2}; " +
                    "GreyCard chroma {5:F4}, Fujify chroma {6:F4}",
                    name, label, de.Mean, de.P95, de.Max, gcChroma, fujiChroma);
            }
        }

        private static (double Luma, double Chroma) Chroma(
            byte[] bgra, int width, int height)
        {
            double luma = 0, chroma = 0;
            int n = width * height;
            for (int p = 0; p < n; p++)
            {
                int i = p * 4;
                float r = bgra[i + 2] / 255f;
                float g = bgra[i + 1] / 255f;
                float b = bgra[i] / 255f;
                luma += 0.2126 * r + 0.7152 * g + 0.0722 * b;
                chroma += Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            }
            return (luma / n, chroma / n);
        }

        private static (int Width, int Height) TargetOf(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)),
                Math.Max(1, (int)Math.Round(height * scale)));
        }
    }
}