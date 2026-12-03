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
using System.Security.Cryptography;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S17: the in-camera JPEG is the ground truth. The X-T4 frame is the
    /// only Fujifilm RAW in the corpus; its embedded preview is identified
    /// through the Fuji FilmMode tag, the matching official LUT is verified
    /// by SHA-256, and both engines render the same RAF at the embedded
    /// JPEG's size. Metrics use a fixed central mask that excludes the
    /// lens-corrected edges. No rendering behavior is asserted.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardGroundTruthTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardGroundTruthTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task Xt4EmbeddedJpeg_IsTheGroundTruth()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;
            string rawPath = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(rawPath)) return;

            byte[]? jpeg = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
            Assert.NotNull(jpeg);
            var embedded = GreyCardGroundTruthSupport.DecodeEmbeddedJpeg(
                jpeg!, out int width, out int height, out string orientation);

            ushort? filmMode = GreyCardGroundTruthSupport.TryReadFujiFilmMode(rawPath);
            FilmProfileId? profile = profileFromFilmMode(filmMode);
            _output.WriteLine(
                "S17 X-T4 embedded {0}x{1} (EXIF origin {2}), FilmMode 0x{3:X4} -> {4}",
                width, height, orientation, filmMode ?? 0, profile?.ToString() ?? "unknown");
            if (profile == null) return;

            var luts = new OfficialLutService();
            string? lutPath = luts.ResolveLutFilePath(profile.Value);
            if (lutPath == null)
            {
                _output.WriteLine("S17 matching official LUT is not installed; comparison skipped.");
                return;
            }
            byte[] lutBytes = File.ReadAllBytes(lutPath);
            string hash = Convert.ToHexString(SHA256.HashData(lutBytes)).ToLowerInvariant();
            var spec = OfficialLutService.GetSpec(profile.Value);
            Assert.NotNull(spec);
            Assert.Equal(spec!.Sha256Hex, hash, ignoreCase: true);
            Assert.NotNull(luts.LoadLut(profile.Value));
            _output.WriteLine(
                "S17 LUT {0} sha256 {1} verified against the official spec",
                Path.GetFileName(lutPath), hash);

            int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(rawPath);
            var edit = new RawEditParameters
            {
                FilmProfile = profile.Value,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f,
                LutStrength = 100f,
                DynamicRange = dr,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false
            };

            var fuji = await GreyCardGroundTruthSupport.RenderFujifyAsync(
                rawPath, edit, width, height);
            var grey = await GreyCardGroundTruthSupport.RenderGreyCardAsync(
                rawPath, edit, width, height, fullResolution: true);

            _output.WriteLine(
                "S17 render at embedded size: Fujify {0}x{1} in {2:F0} ms (lift {3:F6}); " +
                "GreyCard {4}x{5} in {6:F0} ms (lift {7:F6})",
                fuji.Frame.Width, fuji.Frame.Height, fuji.Milliseconds, fuji.BaseLift,
                grey.Frame.Width, grey.Frame.Height, grey.Milliseconds, grey.BaseLift);
            Assert.Equal(width, fuji.Frame.Width);
            Assert.Equal(height, fuji.Frame.Height);
            Assert.Equal(width, grey.Frame.Width);
            Assert.Equal(height, grey.Frame.Height);
            Assert.True(Math.Abs(fuji.BaseLift - grey.BaseLift) < 0.01f,
                $"base lifts differ: {fuji.BaseLift:F6} vs {grey.BaseLift:F6}");

            var embeddedFrame = GreyCardGroundTruthSupport.ToFrame(embedded, width, height);
            var fujiVsEmbedded = GreyCardGroundTruthSupport.Compare(fuji.Frame, embeddedFrame);
            var greyVsEmbedded = GreyCardGroundTruthSupport.Compare(grey.Frame, embeddedFrame);
            var fujiVsGrey = GreyCardGroundTruthSupport.Compare(fuji.Frame, grey.Frame);

            Report("Fujify vs embedded", fujiVsEmbedded);
            Report("GreyCard vs embedded", greyVsEmbedded);
            Report("Fujify vs GreyCard", fujiVsGrey);

            var fujiVsEmbedded20 = GreyCardGroundTruthSupport.Compare(
                fuji.Frame, embeddedFrame, marginPercent: 20);
            var greyVsEmbedded20 = GreyCardGroundTruthSupport.Compare(
                grey.Frame, embeddedFrame, marginPercent: 20);
            var fujiVsGrey20 = GreyCardGroundTruthSupport.Compare(
                grey.Frame, fuji.Frame, marginPercent: 20);
            Report("Fujify vs embedded, margin 20", fujiVsEmbedded20);
            Report("GreyCard vs embedded, margin 20", greyVsEmbedded20);
            Report("Fujify vs GreyCard, margin 20", fujiVsGrey20);

            // Fixed chart-only rectangle: removes background texture and the
            // lens-corrected border, leaving the ColorChecker patches.
            const double cardLeft = 0.45, cardTop = 0.24, cardRight = 0.70, cardBottom = 0.78;
            Report("Fujify vs embedded, chart region",
                GreyCardGroundTruthSupport.CompareRegion(
                    fuji.Frame, embeddedFrame, cardLeft, cardTop, cardRight, cardBottom));
            Report("GreyCard vs embedded, chart region",
                GreyCardGroundTruthSupport.CompareRegion(
                    grey.Frame, embeddedFrame, cardLeft, cardTop, cardRight, cardBottom));
            Report("Fujify vs GreyCard, chart region",
                GreyCardGroundTruthSupport.CompareRegion(
                    grey.Frame, fuji.Frame, cardLeft, cardTop, cardRight, cardBottom));

            ReportPatches(embedded, fuji.Frame.BgraBytes, grey.Frame.BgraBytes, width, height);

            if (Environment.GetEnvironmentVariable("FUJIFY_S17_SHEET") == "1")
            {
                WriteSheet(root, embedded, fuji.Frame.BgraBytes, grey.Frame.BgraBytes, width, height);
            }

            Assert.True(fujiVsEmbedded.DeltaEMean < 35,
                $"Fujify is not aligned with the embedded JPEG: dE {fujiVsEmbedded.DeltaEMean:F2}");
            Assert.True(greyVsEmbedded.DeltaEMean < 35,
                $"GreyCard is not aligned with the embedded JPEG: dE {greyVsEmbedded.DeltaEMean:F2}");
        }

        private void Report(string label, GreyCardGroundTruthSupport.MaskedMetrics m)
        {
            _output.WriteLine(
                "S17 {0}: dE00 mean {1:F2} p95 {2:F2} p99 {3:F2}; SSIM {4:F4}; " +
                "hue mean {5:F1} deg, >15 deg {6:P1}; crushed {7:P2}/{8:P2}, clipped {9:P2}/{10:P2}",
                label, m.DeltaEMean, m.DeltaEP95, m.DeltaEP99, m.Ssim,
                m.HueMean, m.HueOver15, m.CrushedA, m.CrushedB, m.ClippedA, m.ClippedB);
        }

        private void ReportPatches(
            byte[] embedded, byte[] fuji, byte[] grey, int width, int height)
        {
            double fujiNeutral = 0, greyNeutral = 0;
            double fujiColor = 0, greyColor = 0;
            int neutralCount = 0, colorCount = 0;

            for (int row = 0; row < GreyCardGroundTruthSupport.PatchY.Length; row++)
            {
                int y = GreyCardGroundTruthSupport.PatchY[row];
                for (int col = 0; col < GreyCardGroundTruthSupport.PatchX.Length; col++)
                {
                    int x = GreyCardGroundTruthSupport.PatchX[col];
                    var e = GreyCardGroundTruthSupport.SamplePatch(embedded, width, height, x, y);
                    var f = GreyCardGroundTruthSupport.SamplePatch(fuji, width, height, x, y);
                    var g = GreyCardGroundTruthSupport.SamplePatch(grey, width, height, x, y);
                    double fe = GreyCardGroundTruthSupport.PatchDeltaE(f, e);
                    double ge = GreyCardGroundTruthSupport.PatchDeltaE(g, e);

                    if (col == 3)
                    {
                        fujiNeutral += fe;
                        greyNeutral += ge;
                        neutralCount++;
                        _output.WriteLine(
                            "S17 neutral row {0} ({1},{2}): E RGB {3:F0}/{4:F0}/{5:F0} L {6:F1} a {7:F1} b {8:F1} | " +
                            "F L {9:F1} a {10:F1} b {11:F1} dE {12:F2} | " +
                            "G L {13:F1} a {14:F1} b {15:F1} dE {16:F2}",
                            row, x, y, e.R, e.G, e.B, e.L, e.A, e.BStar,
                            f.L, f.A, f.BStar, fe, g.L, g.A, g.BStar, ge);
                    }
                    else
                    {
                        fujiColor += fe;
                        greyColor += ge;
                        colorCount++;
                    }
                }
            }

            _output.WriteLine(
                "S17 patch aggregate: neutral ({0}) Fujify dE {1:F2}, GreyCard dE {2:F2}; " +
                "chromatic ({3}) Fujify dE {4:F2}, GreyCard dE {5:F2}",
                neutralCount, fujiNeutral / neutralCount, greyNeutral / neutralCount,
                colorCount, fujiColor / colorCount, greyColor / colorCount);
        }

        private static void WriteSheet(
            string root, byte[] embedded, byte[] fuji, byte[] grey, int width, int height)
        {
            var (sw, sh) = GreyCardGroundTruthSupport.ScaleTo(width, height, 1104);
            string dir = Path.Combine(root, "TestResults", "s17-ground-truth");
            GreyCardGroundTruthSupport.SavePng(
                Path.Combine(dir, "xt4-embedded.png"),
                GreyCardGroundTruthSupport.BoxResizeTo(embedded, width, height, sw, sh), sw, sh);
            GreyCardGroundTruthSupport.SavePng(
                Path.Combine(dir, "xt4-fujify.png"),
                GreyCardGroundTruthSupport.BoxResizeTo(fuji, width, height, sw, sh), sw, sh);
            GreyCardGroundTruthSupport.SavePng(
                Path.Combine(dir, "xt4-greycard.png"),
                GreyCardGroundTruthSupport.BoxResizeTo(grey, width, height, sw, sh), sw, sh);
        }

        private static FilmProfileId? profileFromFilmMode(ushort? mode) => mode switch
        {
            0x0000 => FilmProfileId.Provia,
            0x0130 => FilmProfileId.Velvia,
            0x0300 => FilmProfileId.Velvia,
            0x0400 => FilmProfileId.ProNegStd,
            0x0600 => FilmProfileId.ClassicChrome,
            0x0700 => FilmProfileId.ClassicNegative,
            0x0800 => FilmProfileId.Eterna,
            0x0900 => FilmProfileId.EternaBleachBypass,
            0x0A00 => FilmProfileId.Acros,
            _ => null
        };
    }
}