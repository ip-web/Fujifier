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
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S14 diagnostic: stage and decode isolation between Fujify and
    /// GreyCard. No rendering behavior is asserted; the tests print the
    /// measurements the S14 report cites and fail only on clear
    /// regressions of the finish operator.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardParityDiagnosticsTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardParityDiagnosticsTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task LutFinishStage_AgreesOnPatchesAndRamps()
        {
            if (!GreyCardNative.IsAvailable) return;
            var luts = new OfficialLutService();
            LutCube3D? lut;
            try { lut = luts.LoadLut(FilmProfileId.Provia); }
            catch { return; }
            string? path = luts.ResolveLutFilePath(FilmProfileId.Provia);
            if (lut == null || path == null) return;

            await using var engine = new GreyCardRenderEngine();
            if (!engine.Capabilities.IsAvailable) return;
            Assert.True(GreyCardFujifilmStage.SetLut(
                engine.HandleForTests, FilmProfileId.Provia, File.ReadAllBytes(path), out string? lutError), lutError);

            var (names, scene) = BuildPatchAndRampScene();
            var grey = (float[])scene.Clone();
            Assert.True(GreyCardFujifilmStage.Apply(
                engine.HandleForTests, FilmProfileId.Provia, 1f, false, 0f, grey, out string? error), error);

            double maxCode = 0, sumCode = 0;
            int worst = -1;
            for (int i = 0, p = 0; i < scene.Length; i += 3, p++)
            {
                Rec2020ToLinearSrgb(scene[i], scene[i + 1], scene[i + 2],
                    out float lr, out float lg, out float lb);
                FLog2ColorPipeline.ApplyOfficialLutPixel(lut, lr, lg, lb,
                    out float sr, out float sg, out float sb);

                Rec2020ToLinearSrgb(grey[i], grey[i + 1], grey[i + 2],
                    out float gr, out float gg, out float gb);
                double dr = Math.Abs(FLog2ColorPipeline.LinearToSrgbChannel(gr) - sr) * 255.0;
                double dg = Math.Abs(FLog2ColorPipeline.LinearToSrgbChannel(gg) - sg) * 255.0;
                double db = Math.Abs(FLog2ColorPipeline.LinearToSrgbChannel(gb) - sb) * 255.0;
                double d = Math.Max(dr, Math.Max(dg, db));
                if (d > maxCode) { maxCode = d; worst = p; }
                sumCode += d;
            }

            _output.WriteLine(
                "S14 LUT finish operator: {0} samples, mean {1:F3} code, max {2:F3} code{3}",
                names.Count, sumCode / names.Count, maxCode,
                worst >= 0 ? $" at '{names[Math.Min(worst, names.Count - 1)]}'" : string.Empty);
            Assert.True(maxCode <= 1.5,
                $"GreyCard and Fujify LUT finish operators differ by {maxCode:F3} codes");
        }

        [Fact]
        public async Task WholeFinish_ProviaWithNeutralTone_IsTheSameCurve()
        {
            if (!GreyCardNative.IsAvailable) return;
            var luts = new OfficialLutService();
            LutCube3D? lut;
            try { lut = luts.LoadLut(FilmProfileId.Provia); }
            catch { return; }
            string? path = luts.ResolveLutFilePath(FilmProfileId.Provia);
            if (path == null) return;

            await using var engine = new GreyCardRenderEngine();
            if (!engine.Capabilities.IsAvailable) return;
            Assert.True(GreyCardFujifilmStage.SetLut(
                engine.HandleForTests, FilmProfileId.Provia, File.ReadAllBytes(path), out string? lutError), lutError);

            const int width = 64;
            const int height = 48;
            float[] scene = BuildSyntheticPicture(width, height);
            var edit = BaseFinishEdit();
            engine.SetEdit(edit);

            float[] gc = DebugFinish(engine.HandleForTests, width, height, scene);
            var raw = SyntheticRaw(scene, width, height);
            float[] fuji = new RawPhotoRenderEngine().RenderToDisplaySrgbFloat(
                raw, edit, 0f, 5500f, 0f);

            var (mean, p95, p99) = ImageMetrics.DeltaE2000(ToBgra(fuji), ToBgra(gc), width, height);
            var hue = ImageMetrics.HueRotation(ToBgra(fuji), ToBgra(gc), width, height);
            _output.WriteLine(
                "S14 finish, PROVIA neutral tone: dE2000 mean {0:F2} p95 {1:F2} p99 {2:F2}; hue mean {3:F1} deg, >15 {4:P2}",
                mean, p95, p99, hue.MeanDegrees, hue.ShareOver15);
            Assert.True(mean < 3.0, $"finish paths diverge on the same linear input: dE {mean:F2}");

            var withTone = BaseFinishEdit();
            withTone.Highlights = 10f;
            engine.SetEdit(withTone);
            float[] gcTone = DebugFinish(engine.HandleForTests, width, height, scene);
            float[] fujiTone = new RawPhotoRenderEngine().RenderToDisplaySrgbFloat(
                raw, withTone, 0f, 5500f, 0f);
            var (toneMean, toneP95, toneP99) = ImageMetrics.DeltaE2000(
                ToBgra(fujiTone), ToBgra(gcTone), width, height);
            _output.WriteLine(
                "S14 finish, PROVIA Highlights +10 (unmapped): dE2000 mean {0:F2} p95 {1:F2} p99 {2:F2}",
                toneMean, toneP95, toneP99);
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task RealImage_ProviaToneSensitivity(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            var luts = new OfficialLutService();
            if (luts.ResolveLutFilePath(FilmProfileId.Provia) == null) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var fuji = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            using var fujiImage = await fuji.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            float lift = await fuji.ComputeBaseLiftAsync(raw, fujiImage, 100);

            await using var grey = new GreyCardRenderEngine();
            if (!grey.Capabilities.IsAvailable) return;
            using var greyImage = await grey.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));

            var (tw, th) = TargetOf(fujiImage.Width, fujiImage.Height, 512);
            var fujiReq = new RenderPreviewRequest(
                RoiW: fujiImage.Width, RoiH: fujiImage.Height, TargetWidth: tw, TargetHeight: th);
            var greyReq = new RenderPreviewRequest(
                RoiW: greyImage.Width, RoiH: greyImage.Height, TargetWidth: tw, TargetHeight: th);

            foreach (float highlights in new[] { 0f, 10f })
            {
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Provia,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    ExposureEv = 0f,
                    Highlights = highlights,
                    LutStrength = 100f
                };
                var a = await fuji.RenderPreviewAsync(
                    fujiImage, edit, lift, fujiImage.Metadata.AsShotKelvin, fujiImage.Metadata.AsShotTint, fujiReq);
                var b = await grey.RenderPreviewAsync(
                    greyImage, edit, lift, greyImage.Metadata.AsShotKelvin, greyImage.Metadata.AsShotTint, greyReq);
                var (mean, p95, p99) = ImageMetrics.DeltaE2000(a.BgraBytes, b.BgraBytes, a.Width, a.Height);
                var hue = ImageMetrics.HueRotation(a.BgraBytes, b.BgraBytes, a.Width, a.Height);
                _output.WriteLine(
                    "S14 real PROVIA {0} highlights {1}: dE2000 mean {2:F2} p95 {3:F2} p99 {4:F2}; hue mean {5:F1} deg, >15 {6:P1}",
                    name, highlights, mean, p95, p99, hue.MeanDegrees, hue.ShareOver15);
            }
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        public async Task S16ToneAndColorRespond(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var engine = new GreyCardRenderEngine();
            if (!engine.Capabilities.IsAvailable) return;
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            var (tw, th) = TargetOf(image.Width, image.Height, 512);
            var request = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height, TargetWidth: tw, TargetHeight: th);

            var baseEdit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f
            };
            PreviewFrame Render(RawEditParameters e) => engine.RenderPreviewAsync(
                image, e, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request)
                .GetAwaiter().GetResult();

            var neutral = Render(baseEdit);
            var neutralStats = Stats(neutral);
            _output.WriteLine(
                "S16 base {0}: mean {1:F1}, p10 {2:F1}, p90 {3:F1}, chroma {4:F1}",
                name, neutralStats.Mean, neutralStats.P10, neutralStats.P90, neutralStats.Chroma);

            var controls = new (string Name, Action<RawEditParameters> Set, string Expect)[]
            {
                ("exposure +1", e => e.ExposureEv = 1f, "mean up"),
                ("contrast +50", e => e.Contrast = 50f, "p90-p10 up"),
                ("highlights -80", e => e.Highlights = -80f, "p90 down"),
                ("shadows +80", e => e.Shadows = 80f, "p10 up"),
                ("whites +50", e => e.Whites = 50f, "p90 up"),
                ("blacks -50", e => e.Blacks = -50f, "p10 down"),
                ("saturation +50", e => e.Saturation = 50f, "chroma up"),
                ("vibrance +50", e => e.Vibrance = 50f, "chroma up"),
                ("HSL green sat +80", e => e.ColorMixer.SetBand(3, new HslBandAdjustment(0f, 80f, 0f)), "differs")
            };

            foreach (var (controlName, set, expect) in controls)
            {
                var edit = baseEdit.Clone();
                set(edit);
                var frame = Render(edit);
                var stats = Stats(frame);
                var (meanDe, _, _) = ImageMetrics.DeltaE2000(
                    neutral.BgraBytes, frame.BgraBytes, frame.Width, frame.Height);
                _output.WriteLine(
                    "S16 {0} {1}: mean {2:F1}, p10 {3:F1}, p90 {4:F1}, chroma {5:F1}, dE {6:F2} ({7})",
                    name, controlName, stats.Mean, stats.P10, stats.P90, stats.Chroma, meanDe, expect);

                switch (controlName)
                {
                    case "exposure +1": Assert.True(stats.Mean > neutralStats.Mean + 3); break;
                    case "contrast +50":
                        Assert.True(stats.P90 - stats.P10 > neutralStats.P90 - neutralStats.P10); break;
                    case "highlights -80": Assert.True(stats.P90 < neutralStats.P90 - 1); break;
                    case "shadows +80": Assert.True(stats.P10 > neutralStats.P10 + 1); break;
                    case "whites +50": Assert.True(stats.P90 > neutralStats.P90); break;
                    case "blacks -50": Assert.True(stats.P10 < neutralStats.P10); break;
                    case "saturation +50":
                    case "vibrance +50": Assert.True(stats.Chroma > neutralStats.Chroma); break;
                    default: Assert.True(meanDe > 0.05f); break;
                }
            }
        }

        private static (double Mean, double P10, double P90, double Chroma) Stats(PreviewFrame frame)
        {
            int n = frame.Width * frame.Height;
            var luma = new double[n];
            double chroma = 0;
            for (int p = 0; p < n; p++)
            {
                int i = p * 4;
                double b = frame.BgraBytes[i], g = frame.BgraBytes[i + 1], r = frame.BgraBytes[i + 2];
                luma[p] = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                chroma += Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            }
            Array.Sort(luma);
            return (luma.Average(), luma[(int)(n * 0.10)], luma[(int)(n * 0.90)], chroma / n);
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW", true)]
        [InlineData("Fujifilm-X-T4.RAF", true)]
        [InlineData("Nikon-Z6.NEF", true)]
        public async Task DecodeIsolation_ReducedAndFull(string name, bool compareFull)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string rawPath = Path.Combine(root, "test_files", name);
            if (!File.Exists(rawPath)) return;

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false
            };

            await using var engine = new GreyCardRenderEngine();
            if (!engine.Capabilities.IsAvailable) return;
            engine.SetEdit(edit);

            using var reduced = await engine.OpenAsync(rawPath, new RenderOpenOptions(MaxEdge: 1600));
            var gcReduced = DebugLinear(engine.HandleForTests, ((GreyCardOpenImage)reduced).Handle);
            var (okR, fujiReduced, errorR) = await DngLabNative.DecodeLinearRgbAsync(rawPath, 1600);
            Assert.True(okR && fujiReduced != null, errorR);

            var gcReducedSrgb = Rec2020ToSrgbBgra(gcReduced.Width, gcReduced.Height, gcReduced.Rgb);
            var fujiReducedSrgb = LinearSrgbToBgra(fujiReduced!.Width, fujiReduced.Height, fujiReduced.Pixels);
            var (rCommonW, rCommonH) = ScaleTo(gcReduced.Width, gcReduced.Height, 800);
            var gcReducedSmall = BoxResizeTo(gcReducedSrgb, gcReduced.Width, gcReduced.Height, rCommonW, rCommonH);
            var fujiReducedSmall = BoxResizeTo(fujiReducedSrgb, fujiReduced.Width, fujiReduced.Height, rCommonW, rCommonH);
            var (rMean, rP95, rP99) = ImageMetrics.DeltaE2000(
                fujiReducedSmall, gcReducedSmall, rCommonW, rCommonH);
            var rHue = ImageMetrics.HueRotation(
                fujiReducedSmall, gcReducedSmall, rCommonW, rCommonH);
            _output.WriteLine(
                "S14 decode {0} reduced: GC {1}x{2}, Fujify {3}x{4}; dE2000 mean {5:F2} p95 {6:F2} p99 {7:F2}; hue mean {8:F1} deg, >15 {9:P1}",
                name, gcReduced.Width, gcReduced.Height, fujiReduced.Width, fujiReduced.Height,
                rMean, rP95, rP99, rHue.MeanDegrees, rHue.ShareOver15);

            // White balance: the same camera, AsShot against a daylight
            // target, measured as each engine's own shift.
            var custom = (RawEditParameters)edit.Clone();
            custom.WhiteBalance = WhiteBalancePreset.Custom;
            custom.TemperatureKelvin = 5500f;
            custom.Tint = 0f;
            engine.SetEdit(custom);
            var gcDaylight = DebugLinear(engine.HandleForTests, ((GreyCardOpenImage)reduced).Handle);
            var gcDaylightSrgb = Rec2020ToSrgbBgra(gcDaylight.Width, gcDaylight.Height, gcDaylight.Rgb);
            var gcDaylightSmall = BoxResizeTo(gcDaylightSrgb, gcDaylight.Width, gcDaylight.Height, rCommonW, rCommonH);
            var (wbMean, _, wbP99) = ImageMetrics.DeltaE2000(
                gcReducedSmall, gcDaylightSmall, rCommonW, rCommonH);

            var (asShotK, asShotTint) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(
                fujiReduced.WbCoeffs, fujiReduced.CamToSrgb);
            float[] wbMatrix = WhiteBalanceMath.BuildAdaptationMatrix(
                asShotK, asShotTint, 5500f, 0f);
            float[] fujiDaylight = ApplyMatrix(fujiReduced.Pixels, wbMatrix);
            var fujiDaylightSrgb = LinearSrgbToBgra(fujiReduced.Width, fujiReduced.Height, fujiDaylight);
            var fujiDaylightSmall = BoxResizeTo(fujiDaylightSrgb, fujiReduced.Width, fujiReduced.Height, rCommonW, rCommonH);
            var (fujiWbMean, _, fujiWbP99) = ImageMetrics.DeltaE2000(
                fujiReducedSmall, fujiDaylightSmall, rCommonW, rCommonH);
            var (wbAgreeMean, _, wbAgreeP99) = ImageMetrics.DeltaE2000(
                fujiDaylightSmall, gcDaylightSmall, rCommonW, rCommonH);
            _output.WriteLine(
                "S14 WB {0}: GC AsShot->5500 dE {1:F2} (p99 {2:F2}); Fujify matrix shift dE {3:F2} (p99 {4:F2}); shifted images agree dE {5:F2} (p99 {6:F2})",
                name, wbMean, wbP99, fujiWbMean, fujiWbP99, wbAgreeMean, wbAgreeP99);

            if (!compareFull) return;

            // Full-resolution GreyCard: this is where the decode and the
            // demosaic are the whole frame, not a bin of it.
            using var full = await engine.OpenAsync(rawPath, new RenderOpenOptions(DecodeFullResolution: true));
            engine.SetEdit(edit);
            var gcFull = DebugLinear(engine.HandleForTests, ((GreyCardOpenImage)full).Handle, fullDemosaic: true);
            var (okF, fujiFull, errorF) = await DngLabNative.DecodeLinearRgbAsync(rawPath, 0);
            Assert.True(okF && fujiFull != null, errorF);
            Assert.Equal(gcFull.Width, fujiFull!.Width);
            Assert.Equal(gcFull.Height, fujiFull.Height);

            var gcFullSrgb = Rec2020ToSrgbBgra(gcFull.Width, gcFull.Height, gcFull.Rgb);
            var fujiFullSrgb = LinearSrgbToBgra(fujiFull.Width, fujiFull.Height, fujiFull.Pixels);
            var (fMean, fP95, fP99) = ImageMetrics.DeltaE2000(
                fujiFullSrgb, gcFullSrgb, gcFull.Width, gcFull.Height);
            var fHue = ImageMetrics.HueRotation(
                fujiFullSrgb, gcFullSrgb, gcFull.Width, gcFull.Height);
            _output.WriteLine(
                "S14 decode {0} full {1}x{2}: dE2000 mean {3:F2} p95 {4:F2} p99 {5:F2}; hue mean {6:F1} deg, >15 {7:P1}",
                name, gcFull.Width, gcFull.Height, fMean, fP95, fP99, fHue.MeanDegrees, fHue.ShareOver15);

            // Binning: the full develop boxed down to the reduced size,
            // against the reduced develop. Anything left is the bin's.
            int bw = gcReduced.Width, bh = gcReduced.Height;
            var gcFullAtReduced = BoxResizeTo(gcFullSrgb, gcFull.Width, gcFull.Height, bw, bh);
            var (bMean, _, bP99) = ImageMetrics.DeltaE2000(
                gcFullAtReduced, gcReducedSrgb, bw, bh);
            var bHue = ImageMetrics.HueRotation(
                gcFullAtReduced, gcReducedSrgb, bw, bh);
            _output.WriteLine(
                "S14 binning {0}: full->{1}x{2} vs reduced dE {3:F2} (p99 {4:F2}), hue {5:F1} deg",
                name, bw, bh, bMean, bP99, bHue.MeanDegrees);
        }

        [Fact]
        public async Task ContactSheets_WriteWhenRequested()
        {
            if (Environment.GetEnvironmentVariable("FUJIFY_S14_CONTACT_SHEET") != "1") return;
            if (!GreyCardNative.IsAvailable) return;
            var luts = new OfficialLutService();
            string? lutPath = luts.ResolveLutFilePath(FilmProfileId.Provia);
            if (lutPath == null) return;

            string? root = FindRepoRoot();
            if (root == null) return;
            string outDir = Path.Combine(root, "TestResults", "s14-parity");
            Directory.CreateDirectory(outDir);

            foreach (string name in new[] { "Canon-EOS-D60.CRW", "Fujifilm-X-T4.RAF", "Nikon-Z6.NEF" })
            {
                string rawPath = Path.Combine(root, "test_files", name);
                if (!File.Exists(rawPath)) continue;

                await using var fuji = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
                using var fujiImage = await fuji.OpenAsync(rawPath, new RenderOpenOptions(MaxEdge: 1600));
                float lift = await fuji.ComputeBaseLiftAsync(rawPath, fujiImage, 100);

                await using var grey = new GreyCardRenderEngine();
                if (!grey.Capabilities.IsAvailable) return;
                Assert.True(GreyCardFujifilmStage.SetLut(
                    grey.HandleForTests, FilmProfileId.Provia, File.ReadAllBytes(lutPath), out string? lutError), lutError);
                using var greyImage = await grey.OpenAsync(rawPath, new RenderOpenOptions(MaxEdge: 1600));

                var (tw, th) = TargetOf(fujiImage.Width, fujiImage.Height, 512);
                var fujiReq = new RenderPreviewRequest(
                    RoiW: fujiImage.Width, RoiH: fujiImage.Height, TargetWidth: tw, TargetHeight: th);
                var greyReq = new RenderPreviewRequest(
                    RoiW: greyImage.Width, RoiH: greyImage.Height, TargetWidth: tw, TargetHeight: th);

                var modes = new (string Name, RawEditParameters Edit)[]
                {
                    ("neutral", new RawEditParameters
                    {
                        FilmProfile = FilmProfileId.Neutral,
                        WhiteBalance = WhiteBalancePreset.AsShot,
                        ExposureEv = 0f
                    }),
                    ("PROVIA", new RawEditParameters
                    {
                        FilmProfile = FilmProfileId.Provia,
                        WhiteBalance = WhiteBalancePreset.AsShot,
                        ExposureEv = 0f,
                        Highlights = 10f,
                        LutStrength = 100f
                    })
                };

                var rows = new List<(string Name, PreviewFrame A, PreviewFrame B)>();
                foreach (var (mode, edit) in modes)
                {
                    var a = await fuji.RenderPreviewAsync(
                        fujiImage, edit, lift, fujiImage.Metadata.AsShotKelvin, fujiImage.Metadata.AsShotTint, fujiReq);
                    var b = await grey.RenderPreviewAsync(
                        greyImage, edit, lift, greyImage.Metadata.AsShotKelvin, greyImage.Metadata.AsShotTint, greyReq);
                    rows.Add((mode, a, b));
                    if (mode == "PROVIA")
                    {
                        ReportRegions(name, a, b);
                    }
                }

                WriteSheet(Path.Combine(outDir, Path.GetFileNameWithoutExtension(name) + ".png"), rows);
                _output.WriteLine("S14 contact sheet: {0}", Path.Combine(outDir, Path.GetFileNameWithoutExtension(name) + ".png"));
            }
        }

        private static RawEditParameters BaseFinishEdit() => new()
        {
            FilmProfile = FilmProfileId.Provia,
            WhiteBalance = WhiteBalancePreset.AsShot,
            ExposureEv = 0f,
            LutStrength = 100f,
            DynamicRange = 100,
            NoiseReduction = 0f,
            ColorNoiseReduction = 0f,
            RemoveHotPixels = false
        };

        private static (List<string> Names, float[] Scene) BuildPatchAndRampScene()
        {
            var names = new List<string>();
            var scene = new List<float>();
            (string Name, byte R, byte G, byte B)[] patches =
            {
                ("dark skin", 115, 82, 68), ("light skin", 194, 150, 130),
                ("blue sky", 98, 122, 157), ("foliage", 87, 108, 67),
                ("blue flower", 133, 128, 177), ("bluish green", 103, 189, 170),
                ("orange", 214, 126, 44), ("purplish blue", 80, 91, 166),
                ("moderate red", 193, 90, 99), ("purple", 94, 60, 108),
                ("yellow green", 157, 188, 64), ("orange yellow", 224, 163, 46),
                ("blue", 56, 61, 150), ("green", 70, 148, 73),
                ("red", 175, 54, 60), ("yellow", 231, 199, 31),
                ("magenta", 187, 86, 149), ("cyan", 8, 133, 161),
                ("white", 243, 243, 242), ("neutral 8", 200, 200, 200),
                ("neutral 6.5", 160, 160, 160), ("neutral 5", 122, 122, 121),
                ("neutral 3.5", 85, 85, 85), ("black", 52, 52, 52)
            };
            foreach (var p in patches)
            {
                names.Add(p.Name);
                AddRec2020(scene, Srgb8ToLinear(p.R), Srgb8ToLinear(p.G), Srgb8ToLinear(p.B));
            }
            for (int i = 0; i < 16; i++)
            {
                float v = 0.0015f * MathF.Pow(2f, i * 0.75f);
                names.Add($"gray {v:F3}");
                AddRec2020(scene, v, v, v);
            }
            for (int i = 0; i < 8; i++)
            {
                float v = 1.0f + i * 0.6f;
                names.Add($"red {v:F1}");
                AddRec2020(scene, v, 0.02f * v, 0.02f * v);
                names.Add($"green {v:F1}");
                AddRec2020(scene, 0.02f * v, v, 0.02f * v);
                names.Add($"blue {v:F1}");
                AddRec2020(scene, 0.02f * v, 0.02f * v, v);
            }
            return (names, scene.ToArray());
        }

        private static float[] BuildSyntheticPicture(int width, int height)
        {
            var (_, patches) = BuildPatchAndRampScene();
            var data = new float[width * height * 3];
            int patchCount = patches.Length / 3;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int index;
                    if (y < height * 2 / 3)
                    {
                        int col = Math.Clamp(x * 6 / width, 0, 5);
                        int row = Math.Clamp(y * 4 / (height * 2 / 3), 0, 3);
                        index = row * 6 + col;
                    }
                    else
                    {
                        index = Math.Min(patchCount - 1, 24 + (x * (patchCount - 24) / width));
                        if (index < 24) index = 24 + (index % (patchCount - 24));
                    }
                    int src = index * 3;
                    int dst = (y * width + x) * 3;
                    data[dst] = patches[src];
                    data[dst + 1] = patches[src + 1];
                    data[dst + 2] = patches[src + 2];
                }
            }
            return data;
        }

        private static DecodedLinearRaw SyntheticRaw(float[] rec2020, int width, int height)
        {
            var srgb = new float[rec2020.Length];
            for (int i = 0; i < rec2020.Length; i += 3)
            {
                Rec2020ToLinearSrgb(rec2020[i], rec2020[i + 1], rec2020[i + 2],
                    out srgb[i], out srgb[i + 1], out srgb[i + 2]);
            }
            return new DecodedLinearRaw(
                srgb, width, height,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);
        }

        private float[] DebugFinish(IntPtr engine, int width, int height, float[] scene)
        {
            var desc = new GreyCardNative.GcDebugImageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = (uint)width,
                Height = (uint)height,
                Format = GreyCardNative.PixelF32RgbLinearWorking
            };
            var info = new GreyCardNative.GcDebugImageInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            float[] dst = new float[width * height * 3];
            byte[] error = new byte[1024];
            var srcHandle = GCHandle.Alloc(scene, GCHandleType.Pinned);
            var dstHandle = GCHandle.Alloc(dst, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_finish(
                    engine, ref desc, srcHandle.AddrOfPinnedObject(), (UIntPtr)scene.Length,
                    dstHandle.AddrOfPinnedObject(), (UIntPtr)dst.Length, ref info,
                    error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
            }
            finally
            {
                srcHandle.Free();
                dstHandle.Free();
            }
            return dst;
        }

        private static (int Width, int Height, float[] Rgb) DebugLinear(
            IntPtr engine, IntPtr image, bool fullDemosaic = false)
        {
            var desc = new GreyCardNative.GcDebugImageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Format = GreyCardNative.PixelF32RgbLinearWorking,
                Reserved = fullDemosaic ? 1u : 0u
            };
            var info = new GreyCardNative.GcDebugImageInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[1024];
            int code = GreyCardNative.gc_debug_linear(
                engine, image, ref desc, IntPtr.Zero, UIntPtr.Zero, ref info,
                error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok && code != GreyCardNative.ErrInvalidArgument)
            {
                throw new InvalidOperationException(GreyCardNative.ErrorText(error));
            }
            int floats = checked((int)(info.RequiredSize / 4));
            float[] dst = new float[floats];
            var handle = GCHandle.Alloc(dst, GCHandleType.Pinned);
            try
            {
                code = GreyCardNative.gc_debug_linear(
                    engine, image, ref desc, handle.AddrOfPinnedObject(), (UIntPtr)info.RequiredSize,
                    ref info, error, (UIntPtr)error.Length);
                if (code != GreyCardNative.Ok)
                {
                    throw new InvalidOperationException(GreyCardNative.ErrorText(error));
                }
            }
            finally
            {
                handle.Free();
            }
            return ((int)info.Width, (int)info.Height, dst);
        }

        private static byte[] ToBgra(float[] srgb)
        {
            var bgra = new byte[srgb.Length / 3 * 4];
            for (int i = 0, o = 0; i < srgb.Length; i += 3, o += 4)
            {
                bgra[o] = Code(srgb[i + 2]);
                bgra[o + 1] = Code(srgb[i + 1]);
                bgra[o + 2] = Code(srgb[i]);
                bgra[o + 3] = 255;
            }
            return bgra;
        }

        private static byte Code(float v) =>
            (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

        private static byte[] Rec2020ToSrgbBgra(int width, int height, float[] rec2020)
        {
            var srgb = new float[rec2020.Length];
            for (int i = 0; i < rec2020.Length; i += 3)
            {
                Rec2020ToLinearSrgb(rec2020[i], rec2020[i + 1], rec2020[i + 2],
                    out float r, out float g, out float b);
                srgb[i] = FLog2ColorPipeline.LinearToSrgbChannel(r);
                srgb[i + 1] = FLog2ColorPipeline.LinearToSrgbChannel(g);
                srgb[i + 2] = FLog2ColorPipeline.LinearToSrgbChannel(b);
            }
            return ToBgra(srgb);
        }

        private static byte[] LinearSrgbToBgra(int width, int height, float[] linear)
        {
            var srgb = new float[linear.Length];
            for (int i = 0; i < linear.Length; i += 3)
            {
                srgb[i] = FLog2ColorPipeline.LinearToSrgbChannel(linear[i]);
                srgb[i + 1] = FLog2ColorPipeline.LinearToSrgbChannel(linear[i + 1]);
                srgb[i + 2] = FLog2ColorPipeline.LinearToSrgbChannel(linear[i + 2]);
            }
            return ToBgra(srgb);
        }

        private static float[] ApplyMatrix(float[] rgb, float[] m)
        {
            var output = new float[rgb.Length];
            for (int i = 0; i < rgb.Length; i += 3)
            {
                float r = rgb[i], g = rgb[i + 1], b = rgb[i + 2];
                output[i] = m[0] * r + m[1] * g + m[2] * b;
                output[i + 1] = m[3] * r + m[4] * g + m[5] * b;
                output[i + 2] = m[6] * r + m[7] * g + m[8] * b;
            }
            return output;
        }

        private static (int Width, int Height) ScaleTo(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)),
                    Math.Max(1, (int)Math.Round(height * scale)));
        }

        private static byte[] BoxResizeTo(
            byte[] bgra, int width, int height, int tw, int th)
        {
            var dst = new byte[tw * th * 4];
            for (int y = 0; y < th; y++)
            {
                int y0 = y * height / th;
                int y1 = Math.Max(y0 + 1, (y + 1) * height / th);
                for (int x = 0; x < tw; x++)
                {
                    int x0 = x * width / tw;
                    int x1 = Math.Max(x0 + 1, (x + 1) * width / tw);
                    int sr = 0, sg = 0, sb = 0, n = 0;
                    for (int yy = y0; yy < y1; yy++)
                    for (int xx = x0; xx < x1; xx++)
                    {
                        int i = (yy * width + xx) * 4;
                        sb += bgra[i];
                        sg += bgra[i + 1];
                        sr += bgra[i + 2];
                        n++;
                    }
                    int o = (y * tw + x) * 4;
                    dst[o] = (byte)(sb / n);
                    dst[o + 1] = (byte)(sg / n);
                    dst[o + 2] = (byte)(sr / n);
                    dst[o + 3] = 255;
                }
            }
            return dst;
        }

        private void ReportRegions(string name, PreviewFrame a, PreviewFrame b)
        {
            if (a.Width != b.Width || a.Height != b.Height) return;
            const int grid = 8;
            var rows = new List<(int X, int Y, double De, double Hue, double Luma, double Sat, double Edge)>();
            for (int gy = 0; gy < grid; gy++)
            for (int gx = 0; gx < grid; gx++)
            {
                int x0 = gx * a.Width / grid, x1 = (gx + 1) * a.Width / grid;
                int y0 = gy * a.Height / grid, y1 = (gy + 1) * a.Height / grid;
                double de = 0, hue = 0, luma = 0, sat = 0, edge = 0;
                int n = 0, chromatic = 0;
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int i = (y * a.Width + x) * 4;
                    var ca = PixelLab(a.BgraBytes, i);
                    var cb = PixelLab(b.BgraBytes, i);
                    double chroma = Math.Sqrt(ca.A * ca.A + ca.B * ca.B);
                    de += DeltaE(ca, cb);
                    luma += ca.L;
                    sat += chroma;
                    if (chroma > 5 && Math.Sqrt(cb.A * cb.A + cb.B * cb.B) > 5)
                    {
                        double ha = Math.Atan2(ca.B, ca.A) * 180 / Math.PI;
                        double hb = Math.Atan2(cb.B, cb.A) * 180 / Math.PI;
                        double d = Math.Abs(hb - ha);
                        if (d > 180) d = 360 - d;
                        hue += d;
                        chromatic++;
                    }
                    if (x + 1 < x1)
                    {
                        int j = i + 4;
                        edge += Math.Abs(a.BgraBytes[i] - a.BgraBytes[j])
                              + Math.Abs(a.BgraBytes[i + 1] - a.BgraBytes[j + 1])
                              + Math.Abs(a.BgraBytes[i + 2] - a.BgraBytes[j + 2]);
                    }
                    n++;
                }
                rows.Add((gx, gy, de / n, chromatic > 0 ? hue / chromatic : 0,
                    luma / n, sat / n, edge / n));
            }
            foreach (var r in rows.OrderByDescending(r => r.Hue).Take(3))
            {
                _output.WriteLine(
                    "S14 region {0} PROVIA tile ({1},{2}) x{3}-{4} y{5}-{6}: hue {7:F1} deg, dE {8:F2}, L {9:F0}, chroma {10:F0}, edge {11:F0}",
                    name, r.X, r.Y, r.X * a.Width / grid, (r.X + 1) * a.Width / grid,
                    r.Y * a.Height / grid, (r.Y + 1) * a.Height / grid,
                    r.Hue, r.De, r.Luma, r.Sat, r.Edge);
            }
        }

        private static void WriteSheet(
            string path, List<(string Name, PreviewFrame A, PreviewFrame B)> rows)
        {
            int w = rows[0].A.Width, h = rows[0].A.Height;
            const int pad = 8, header = 24;
            int sheetW = w * 3 + pad * 4;
            int sheetH = rows.Count * (h + header + pad) + pad;
            using var sheet = new SKBitmap(sheetW, sheetH);
            using var canvas = new SKCanvas(sheet);
            canvas.Clear(SKColors.Black);
            using var paint = new SKPaint { Color = SKColors.White };
            using var font = new SKFont { Size = 14 };
            for (int i = 0; i < rows.Count; i++)
            {
                var (name, a, b) = rows[i];
                int y = pad + i * (h + header + pad);
                canvas.DrawText($"Fujify {name}", pad, y + 16, SKTextAlign.Left, font, paint);
                canvas.DrawText($"GreyCard {name}", pad * 2 + w, y + 16, SKTextAlign.Left, font, paint);
                canvas.DrawText($"dE00 {name}", pad * 3 + w * 2, y + 16, SKTextAlign.Left, font, paint);
                canvas.DrawBitmap(ToBitmap(a), new SKPoint(pad, y + header));
                canvas.DrawBitmap(ToBitmap(b), new SKPoint(pad * 2 + w, y + header));
                canvas.DrawBitmap(DifferenceBitmap(a, b), new SKPoint(pad * 3 + w * 2, y + header));
            }
            using var image = SKImage.FromBitmap(sheet);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = File.Create(path);
            data.SaveTo(stream);
        }

        private static SKBitmap ToBitmap(PreviewFrame frame)
        {
            var bitmap = new SKBitmap(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            Marshal.Copy(frame.BgraBytes, 0, bitmap.GetPixels(), frame.BgraBytes.Length);
            return bitmap;
        }

        private static SKBitmap DifferenceBitmap(PreviewFrame a, PreviewFrame b)
        {
            var bitmap = new SKBitmap(a.Width, a.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bytes = new byte[a.Width * a.Height * 4];
            for (int p = 0; p < a.Width * a.Height; p++)
            {
                int i = p * 4;
                double de = DeltaE(PixelLab(a.BgraBytes, i), PixelLab(b.BgraBytes, i));
                double t = Math.Clamp(de / 20.0, 0, 1);
                byte r = (byte)(255 * Math.Clamp(t * 2, 0, 1));
                byte g = (byte)(255 * Math.Clamp(2 - Math.Abs(t * 4 - 2), 0, 1));
                byte bl = (byte)(255 * Math.Clamp(1 - t * 2, 0, 1));
                bytes[i] = bl;
                bytes[i + 1] = g;
                bytes[i + 2] = r;
                bytes[i + 3] = 255;
            }
            Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);
            return bitmap;
        }

        private static (double L, double A, double B) PixelLab(byte[] bgra, int i)
        {
            double r = bgra[i + 2] / 255.0, g = bgra[i + 1] / 255.0, b = bgra[i] / 255.0;
            double rl = r <= 0.04045 ? r / 12.92 : Math.Pow((r + 0.055) / 1.055, 2.4);
            double gl = g <= 0.04045 ? g / 12.92 : Math.Pow((g + 0.055) / 1.055, 2.4);
            double bl = b <= 0.04045 ? b / 12.92 : Math.Pow((b + 0.055) / 1.055, 2.4);
            double x = (0.4124564 * rl + 0.3575761 * gl + 0.1804375 * bl) / 0.95047;
            double y = 0.2126729 * rl + 0.7151522 * gl + 0.0721750 * bl;
            double z = (0.0193339 * rl + 0.1191920 * gl + 0.9503041 * bl) / 1.08883;
            double fx = LabF(x), fy = LabF(y), fz = LabF(z);
            return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
        }

        private static double LabF(double t) =>
            t > 216.0 / 24389.0 ? Math.Pow(t, 1.0 / 3.0) : (841.0 / 108.0) * t + 4.0 / 29.0;

        private static double DeltaE((double L, double A, double B) x, (double L, double A, double B) y)
        {
            const double kL = 1, kC = 1, kH = 1;
            double c1 = Math.Sqrt(x.A * x.A + x.B * x.B), c2 = Math.Sqrt(y.A * y.A + y.B * y.B);
            double cb = (c1 + c2) / 2;
            double g = 0.5 * (1 - Math.Sqrt(Math.Pow(cb, 7) / (Math.Pow(cb, 7) + Math.Pow(25, 7))));
            double a1 = (1 + g) * x.A, a2 = (1 + g) * y.A;
            double c1p = Math.Sqrt(a1 * a1 + x.B * x.B), c2p = Math.Sqrt(a2 * a2 + y.B * y.B);
            double h1 = Math.Atan2(x.B, a1), h2 = Math.Atan2(y.B, a2);
            if (h1 < 0) h1 += 2 * Math.PI;
            if (h2 < 0) h2 += 2 * Math.PI;
            double dh = h2 - h1;
            if (dh > Math.PI) dh -= 2 * Math.PI;
            else if (dh < -Math.PI) dh += 2 * Math.PI;
            double dL = y.L - x.L, dC = c2p - c1p;
            double dH = 2 * Math.Sqrt(c1p * c2p) * Math.Sin(dh / 2);
            double lb = (x.L + y.L) / 2, cbp = (c1p + c2p) / 2;
            double hb = (Math.Abs(h1 - h2) > Math.PI ? (h1 + h2 + 2 * Math.PI) / 2 : (h1 + h2) / 2);
            double t = 1 - 0.17 * Math.Cos(hb - Math.PI / 6) + 0.24 * Math.Cos(2 * hb)
                     + 0.32 * Math.Cos(3 * hb + Math.PI / 30) - 0.20 * Math.Cos(4 * hb - 63 * Math.PI / 180);
            double sl = 1 + 0.015 * Math.Pow(lb - 50, 2) / Math.Sqrt(20 + Math.Pow(lb - 50, 2));
            double sc = 1 + 0.045 * cbp;
            double sh = 1 + 0.015 * cbp * t;
            double rt = -2 * Math.Sqrt(Math.Pow(cbp, 7) / (Math.Pow(cbp, 7) + Math.Pow(25, 7)))
                      * Math.Sin(Math.PI / 3 * Math.Exp(-Math.Pow((hb * 180 / Math.PI - 275) / 25, 2)));
            double l = dL / (kL * sl), c = dC / (kC * sc), h = dH / (kH * sh);
            return Math.Sqrt(l * l + c * c + h * h + rt * c * h);
        }

        private static void AddRec2020(List<float> output, float r, float g, float b)
        {
            output.Add(FLog2ColorPipeline.M00 * r + FLog2ColorPipeline.M01 * g + FLog2ColorPipeline.M02 * b);
            output.Add(FLog2ColorPipeline.M10 * r + FLog2ColorPipeline.M11 * g + FLog2ColorPipeline.M12 * b);
            output.Add(FLog2ColorPipeline.M20 * r + FLog2ColorPipeline.M21 * g + FLog2ColorPipeline.M22 * b);
        }

        private static void Rec2020ToLinearSrgb(float r, float g, float b, out float sr, out float sg, out float sb)
        {
            // Inverse of the F-Gamut matrix, in double, once.
            double[] m =
            {
                0.627403896, 0.329283038, 0.043313066,
                0.069097289, 0.919540395, 0.011362316,
                0.016391439, 0.088013308, 0.895595253
            };
            double det = m[0] * (m[4] * m[8] - m[5] * m[7])
                       - m[1] * (m[3] * m[8] - m[5] * m[6])
                       + m[2] * (m[3] * m[7] - m[4] * m[6]);
            double i00 = (m[4] * m[8] - m[5] * m[7]) / det;
            double i01 = (m[2] * m[7] - m[1] * m[8]) / det;
            double i02 = (m[1] * m[5] - m[2] * m[4]) / det;
            double i10 = (m[5] * m[6] - m[3] * m[8]) / det;
            double i11 = (m[0] * m[8] - m[2] * m[6]) / det;
            double i12 = (m[2] * m[3] - m[0] * m[5]) / det;
            double i20 = (m[3] * m[7] - m[4] * m[6]) / det;
            double i21 = (m[1] * m[6] - m[0] * m[7]) / det;
            double i22 = (m[0] * m[4] - m[1] * m[3]) / det;
            sr = (float)(i00 * r + i01 * g + i02 * b);
            sg = (float)(i10 * r + i11 * g + i12 * b);
            sb = (float)(i20 * r + i21 * g + i22 * b);
        }

        private static float Srgb8ToLinear(byte v)
        {
            float c = v / 255f;
            return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }

        private static (int Width, int Height) TargetOf(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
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