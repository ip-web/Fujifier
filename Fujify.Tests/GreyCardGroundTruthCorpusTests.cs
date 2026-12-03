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
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S17 information only: cameras with no Fujifilm film simulation. Their
    /// embedded JPEG is the manufacturer's own rendering, so both engines
    /// are compared in Neutral at a common 800 px long edge. This is not a
    /// film-simulation ground truth and no rendering behavior is asserted.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardGroundTruthCorpusTests : IClassFixture<GcAfterClassFixture>
    {
        private static readonly string[] Names =
        {
            "Canon-5D-Mark-IV.CR2",
            "Canon-EOS-D60.CRW",
            "Canon-EOS-R.CR3",
            "DJI-Mavic-3-Pro.DNG",
            "Nikon-Coolpix-P1000.NRW",
            "Nikon-Z6.NEF",
            "OM-System-OM-1.ORF",
            "Panasonic-G9.RW2",
            "Ricoh-GR-III.DNG",
            "Sony-DSC-F828.SRF",
            "Sony-DSC-R1.SR2",
            "Sony-a7III.ARW"
        };

        private readonly ITestOutputHelper _output;

        public GreyCardGroundTruthCorpusTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task NonFujiCameras_WithEmbeddedPreview_ReportOnly()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;

            foreach (string name in Names)
            {
                string rawPath = Path.Combine(root, "test_files", name);
                if (!File.Exists(rawPath)) continue;
                try
                {
                    await ReportOne(name, rawPath);
                }
                catch (Exception ex)
                {
                    _output.WriteLine("S17 corpus {0}: skipped ({1})", name, ex.Message);
                }
            }
        }

        private async Task ReportOne(string name, string rawPath)
        {
            byte[]? jpeg = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
            if (jpeg == null)
            {
                _output.WriteLine("S17 corpus {0}: no embedded JPEG extracted", name);
                return;
            }
            var preview = GreyCardGroundTruthSupport.DecodeEmbeddedJpeg(
                jpeg, out int pw, out int ph, out string origin);
            if (Math.Max(pw, ph) < 320)
            {
                _output.WriteLine(
                    "S17 corpus {0}: embedded preview {1}x{2} ({3}) is too small to compare",
                    name, pw, ph, origin);
                return;
            }

            var (tw, th) = GreyCardGroundTruthSupport.ScaleTo(
                pw, ph, Math.Min(800, Math.Max(pw, ph)));
            byte[] previewCommon = GreyCardGroundTruthSupport.BoxResizeTo(
                preview, pw, ph, tw, th);

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f,
                DynamicRange = 100,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false
            };

            var fuji = await GreyCardGroundTruthSupport.RenderFujifyReducedAsync(
                rawPath, edit, maxEdge: 1600, targetWidth: tw, targetHeight: th);
            var grey = await GreyCardGroundTruthSupport.RenderGreyCardAsync(
                rawPath, edit, targetWidth: tw, targetHeight: th, fullResolution: false);

            var previewFrame = GreyCardGroundTruthSupport.ToFrame(previewCommon, tw, th);
            var fujiVsPreview = GreyCardGroundTruthSupport.Compare(fuji.Frame, previewFrame);
            var greyVsPreview = GreyCardGroundTruthSupport.Compare(grey.Frame, previewFrame);
            var fujiVsGrey = GreyCardGroundTruthSupport.Compare(fuji.Frame, grey.Frame);

            _output.WriteLine(
                "S17 corpus {0}: preview {1}x{2} ({3}) -> common {4}x{5}; " +
                "Fujify dE {6:F2}/{7:F2}/{8:F2} SSIM {9:F4} hue {10:F1}; " +
                "GreyCard dE {11:F2}/{12:F2}/{13:F2} SSIM {14:F4} hue {15:F1}; " +
                "Fujify-vs-GreyCard dE {16:F2} SSIM {17:F4}",
                name, pw, ph, origin, tw, th,
                fujiVsPreview.DeltaEMean, fujiVsPreview.DeltaEP95, fujiVsPreview.DeltaEP99,
                fujiVsPreview.Ssim, fujiVsPreview.HueMean,
                greyVsPreview.DeltaEMean, greyVsPreview.DeltaEP95, greyVsPreview.DeltaEP99,
                greyVsPreview.Ssim, greyVsPreview.HueMean,
                fujiVsGrey.DeltaEMean, fujiVsGrey.Ssim);
        }
    }
}