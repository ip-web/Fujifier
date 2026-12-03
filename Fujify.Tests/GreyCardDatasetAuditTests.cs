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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S23 diagnostics only: inventories the untracked user sample set,
    /// tags each pair valid or excluded, verifies every installed official
    /// LUT by SHA-256, checks that the JPEG and RAF really pair, and
    /// measures residual misregistration on the reference frames. Writes
    /// its tables under the git-ignored TestResults/s23.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardDatasetAuditTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardDatasetAuditTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task SamplePairs_AreInventoriedAndRegistered()
        {
            string? samples = GreyCardDatasetSupport.FindSamplesRoot();
            if (samples == null)
            {
                _output.WriteLine("S23 no fuji_samples directory; audit skipped.");
                return;
            }
            string? lutDir = GreyCardDatasetSupport.FindLutPack(samples);
            if (lutDir == null)
            {
                _output.WriteLine("S23 no official LUT pack under fuji_samples; audit skipped.");
                return;
            }
            if (!GreyCardNative.IsAvailable)
            {
                _output.WriteLine("S23 GreyCard native library is unavailable; develop checks skipped.");
            }

            var frames = GreyCardDatasetSupport.Discover(samples, lutDir);
            Assert.NotEmpty(frames);

            string outDir = Path.Combine(RepoRoot(), "TestResults", "s23");
            Directory.CreateDirectory(outDir);
            var csv = new StringBuilder();
            csv.AppendLine("stem,body,jpeg_software,film_mode,film,exclusion,lut,lut_verified," +
                           "raw_full_w,raw_full_h,as_shot_k,orientation," +
                           "pair_ncc,pair_shift_x,pair_shift_y,pair_scale");

            _output.WriteLine("S23 inventory: {0} pairs, {1} JPEGs, {2} reference frames, LUT pack {3}",
                frames.Count, Directory.GetFiles(samples, "*.jpg").Length,
                frames.Count(f => f.IsReference), Path.GetFileName(Path.GetDirectoryName(lutDir)));

            foreach (var frame in frames)
            {
                GreyCardNative.GcImageInfo info = default;
                string size = "?";
                try
                {
                    info = GreyCardDatasetSupport.OpenMetadata(frame.RawPath);
                    size = $"{info.FullWidth}x{info.FullHeight}";
                }
                catch (Exception ex)
                {
                    _output.WriteLine("S23 {0}: metadata open failed: {1}", frame.Stem, ex.Message);
                }

                var pair = MeasurePairing(frame, out int jpegW, out int jpegH);
                _output.WriteLine(
                    "S23 {0,-16} {1,-6} {2,-24} {3,-18} {4,-8} {5,-7} K={6,-6:F0} " +
                    "raw={7} jpeg={8}x{9} pair NCC={10:F4} shift=({11:F1},{12:F1}) scale={13:F3} {14}",
                    frame.Stem, frame.Body, frame.Film, frame.FilmMode.ToString("X4"),
                    frame.LutVerified ? "lut-ok" : "lut-no",
                    frame.IsReference ? "REF" : "skip", info.AsShotKelvin, size, jpegW, jpegH,
                    pair.Ncc, pair.ShiftX, pair.ShiftY, pair.ScaleX, frame.Exclusion ?? "");

                csv.AppendLine(string.Join(',',
                    frame.Stem,
                    Q(frame.Body),
                    Q(frame.JpegSoftware ?? ""),
                    frame.FilmMode.ToString(CultureInfo.InvariantCulture),
                    frame.Film,
                    Q(frame.Exclusion ?? ""),
                    Q(Path.GetFileName(frame.LutPath ?? "")),
                    frame.LutVerified ? "yes" : "no",
                    info.FullWidth.ToString(CultureInfo.InvariantCulture),
                    info.FullHeight.ToString(CultureInfo.InvariantCulture),
                    info.AsShotKelvin.ToString("F0", CultureInfo.InvariantCulture),
                    info.Orientation.ToString(CultureInfo.InvariantCulture),
                    pair.Ncc.ToString("F4", CultureInfo.InvariantCulture),
                    pair.ShiftX.ToString("F2", CultureInfo.InvariantCulture),
                    pair.ShiftY.ToString("F2", CultureInfo.InvariantCulture),
                    pair.ScaleX.ToString("F4", CultureInfo.InvariantCulture)));
            }

            // Residual misregistration on the reference frames, using the
            // actual reduced develop and the unchanged finish.
            if (GreyCardNative.IsAvailable)
            {
                foreach (var frame in frames.Where(f => f.IsReference))
                {
                    try
                    {
                        await MeasureRenderRegistration(frame);
                    }
                    catch (Exception ex)
                    {
                        _output.WriteLine("S23 {0}: render registration failed: {1}", frame.Stem, ex.Message);
                    }
                }
            }

            File.WriteAllText(Path.Combine(outDir, "dataset.csv"), csv.ToString());

            var byBody = frames.Where(f => f.IsReference).GroupBy(f => f.Body)
                .Select(g => $"{g.Key}: {g.Count()}");
            var byFilm = frames.Where(f => f.IsReference).GroupBy(f => f.Film)
                .Select(g => $"{g.Key}: {g.Count()}");
            _output.WriteLine("S23 reference by body: {0}", string.Join("; ", byBody));
            _output.WriteLine("S23 reference by film: {0}", string.Join("; ", byFilm));
        }

        private readonly record struct Pair(
            double Ncc, double ShiftX, double ShiftY, double ScaleX);

        private static Pair MeasurePairing(
            GreyCardDatasetSupport.SampleFrame frame, out int jpegW, out int jpegH)
        {
            byte[]? embeddedBytes = ThumbnailService.TryExtractEmbeddedJpeg(frame.RawPath);
            if (embeddedBytes == null)
            {
                jpegW = jpegH = 0;
                return new Pair(double.NaN, 0, 0, 1);
            }
            byte[] embedded = GreyCardGroundTruthSupport.DecodeEmbeddedJpeg(
                embeddedBytes, out int ew, out int eh, out _);
            byte[] full = GreyCardDatasetSupport.DecodeJpegFile(frame.JpegPath, out jpegW, out jpegH);
            var (tw, th) = GreyCardDatasetSupport.ScaleTo(ew, eh, 640);
            byte[] a = GreyCardDatasetSupport.ResizeBgra(embedded, ew, eh, tw, th);
            byte[] b = GreyCardDatasetSupport.ResizeBgra(full, jpegW, jpegH, tw, th);
            var reg = GreyCardDatasetSupport.EstimateRegistration(a, b, tw, th, 220);
            return new Pair(reg.Ncc, reg.ShiftX, reg.ShiftY, reg.ScaleX);
        }

        private async Task MeasureRenderRegistration(GreyCardDatasetSupport.SampleFrame frame)
        {
            float lift = await GreyCardDatasetSupport.BaseLiftAsync(frame);
            byte[] jpeg = GreyCardDatasetSupport.DecodeJpegFile(frame.JpegPath, out int jw, out int jh);
            var (tw, th) = GreyCardDatasetSupport.ScaleTo(jw, jh, 800);
            using var scope = await GreyCardDatasetSupport.OpenAsync(
                frame, lift, maxEdge: 1600, tw, th);
            float[] srgb = GreyCardDatasetSupport.Finish(scope.Engine, scope.Linear, tw, th);
            byte[] render = GreyCardDatasetSupport.SrgbFloatToBgra(srgb, tw, th);
            byte[] target = GreyCardDatasetSupport.ResizeBgra(jpeg, jw, jh, tw, th);
            var reg = GreyCardDatasetSupport.EstimateRegistration(render, target, tw, th, 240);
            _output.WriteLine(
                "S23 {0}: render vs JPEG at {1}x{2}, develop {3:F0} ms, NCC {4:F4}, " +
                "shift ({5:F1},{6:F1}) px, scale {7:F4}",
                frame.Stem, tw, th, scope.DevelopMilliseconds, reg.Ncc, reg.ShiftX, reg.ShiftY, reg.ScaleX);
        }

        private static string RepoRoot() =>
            GreyCardGroundTruthSupport.FindRepoRoot()
            ?? throw new InvalidOperationException("repository root not found");

        private static string Q(string value) =>
            value.Contains(',') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}