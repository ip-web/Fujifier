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
using System.Diagnostics;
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
    /// S25 diagnostics only: estimates the transfer between the pipeline's
    /// pre-finish scene luminance and the in-camera JPEG on neutral pixels,
    /// fits a scene-referred highlight shoulder before the finish, and
    /// validates it leave-one-scene-out. Nothing is applied by default.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardShoulderStudyTests : IClassFixture<GcAfterClassFixture>
    {
        private const int LongEdge = 900;
        private const double ShoulderStart = 0.25;
        private const double ShoulderEnd = 0.90;
        private const int Bins = 8;

        private readonly ITestOutputHelper _output;

        public GreyCardShoulderStudyTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private sealed class FrameData : IDisposable
        {
            public GreyCardDatasetSupport.SampleFrame Frame = null!;
            public GreyCardDatasetSupport.Scope Scope = null!;
            public float[] Linear = Array.Empty<float>();
            public byte[] Jpeg = Array.Empty<byte>();
            public byte[] Render = Array.Empty<byte>();
            public int[] Mask = Array.Empty<int>();
            public int[] Neutral = Array.Empty<int>();
            public int Width;
            public int Height;

            public void Dispose() => Scope.Dispose();
        }

        private readonly record struct BinRow(
            int Bin, double Log2Y, int N, double JpegL, double RenderL)
        {
            public double Residual => JpegL - RenderL;
        }

        [Fact]
        public async Task HighlightShoulder_IsEstimatedAndValidated()
        {
            string? samples = GreyCardDatasetSupport.FindSamplesRoot();
            string? lutDir = samples == null ? null : GreyCardDatasetSupport.FindLutPack(samples);
            if (samples == null || lutDir == null || !GreyCardNative.IsAvailable)
            {
                _output.WriteLine("S25 samples, LUT pack or native library unavailable; study skipped.");
                return;
            }
            var frames = GreyCardDatasetSupport.Discover(samples, lutDir)
                .Where(f => f.IsReference).ToList();
            if (frames.Count < 2)
            {
                _output.WriteLine("S25 fewer than two reference frames; study skipped.");
                return;
            }

            string outDir = Path.Combine(RepoRoot(), "TestResults", "s25");
            Directory.CreateDirectory(outDir);

            var data = new List<FrameData>();
            try
            {
                foreach (var frame in frames) data.Add(await LoadAsync(frame));

                var transfer = new StringBuilder();
                transfer.AppendLine("stem,body,film,bin,log2Y,n,jpeg_L,render_L,residual_L");
                _output.WriteLine("S25 pre-finish neutral transfer (render L* vs JPEG L*):");
                foreach (var f in data)
                {
                    _output.WriteLine("S25 {0,-16} {1,-6} {2,-20}",
                        f.Frame.Stem, f.Frame.Body, f.Frame.Film);
                    foreach (var row in Curve(f, f.Linear, f.Render))
                    {
                        transfer.AppendLine(string.Join(",",
                            f.Frame.Stem, Q(f.Frame.Body), f.Frame.Film, row.Bin,
                            F(row.Log2Y), row.N.ToString(CultureInfo.InvariantCulture),
                            F(row.JpegL), F(row.RenderL), F(row.Residual)));
                        _output.WriteLine(
                            "S25   bin {0,2} log2Y {1,6:F2} n {2,5} JPEG L* {3,6:F1} render L* {4,6:F1} gap {5,6:F1}",
                            row.Bin, row.Log2Y, row.N, row.JpegL, row.RenderL, row.Residual);
                    }
                }
                File.WriteAllText(Path.Combine(outDir, "transfer.csv"), transfer.ToString());

                var report = new StringBuilder();
                report.AppendLine("heldout,body,film,k,de_base,de_shoulder,ci_low,ci_high," +
                                  "p95_base,p95_shoulder,hue_base,hue_shoulder," +
                                  "neutral_improvement,top_gap_base,top_gap_shoulder");
                foreach (var heldOut in data)
                {
                    var train = data.Where(d => d != heldOut).ToList();
                    double k = FitShoulder(train);
                    byte[] baseline = GreyCardDatasetSupport.BlurBgra(
                        heldOut.Render, heldOut.Width, heldOut.Height, 2);
                    float[] liftedLinear = (float[])heldOut.Linear.Clone();
                    GreyCardDatasetSupport.ApplyShoulderInPlace(
                        liftedLinear, ShoulderStart, ShoulderEnd, k);
                    float[] lifted = GreyCardDatasetSupport.Finish(
                        heldOut.Scope.Engine, liftedLinear, heldOut.Width, heldOut.Height);
                    byte[] liftedBgra = GreyCardDatasetSupport.BlurBgra(
                        GreyCardDatasetSupport.SrgbFloatToBgra(lifted, heldOut.Width, heldOut.Height),
                        heldOut.Width, heldOut.Height, 2);
                    byte[] jpeg = GreyCardDatasetSupport.BlurBgra(
                        heldOut.Jpeg, heldOut.Width, heldOut.Height, 2);

                    var baseM = GreyCardDatasetSupport.Measure(baseline, jpeg, heldOut.Mask);
                    var liftM = GreyCardDatasetSupport.Measure(liftedBgra, jpeg, heldOut.Mask);
                    var ci = GreyCardDatasetSupport.BootstrapDifference(
                        liftedBgra, baseline, jpeg, heldOut.Width, heldOut.Mask);
                    double gapBase = TopGap(heldOut, Curve(heldOut, heldOut.Linear, heldOut.Render));
                    double gapLift = TopGap(heldOut, Curve(
                        heldOut, liftedLinear,
                        GreyCardDatasetSupport.SrgbFloatToBgra(lifted, heldOut.Width, heldOut.Height)));

                    report.AppendLine(string.Join(",",
                        heldOut.Frame.Stem, Q(heldOut.Frame.Body), heldOut.Frame.Film,
                        F(k), F(baseM.DeltaEMean), F(liftM.DeltaEMean), F(ci.Low), F(ci.High),
                        F(baseM.DeltaEP95), F(liftM.DeltaEP95),
                        F(baseM.HueMean), F(liftM.HueMean),
                        F(baseM.NeutralMean - liftM.NeutralMean), F(gapBase), F(gapLift)));
                    _output.WriteLine(
                        "S25 held out {0,-16} k {1:F3}: dE00 {2:F2} -> {3:F2} (ci {4:+0.00;-0.00}..{5:+0.00;-0.00}), " +
                        "top neutral gap {6:+0.0;-0.0} -> {7:+0.0;-0.0} L*",
                        heldOut.Frame.Stem, k, baseM.DeltaEMean, liftM.DeltaEMean,
                        ci.Low, ci.High, gapBase, gapLift);
                }
                File.WriteAllText(Path.Combine(outDir, "heldout.csv"), report.ToString());

                WriteCost(outDir);
            }
            finally
            {
                foreach (var f in data) f.Dispose();
            }
        }

        private async Task<FrameData> LoadAsync(GreyCardDatasetSupport.SampleFrame frame)
        {
            float lift = await GreyCardDatasetSupport.BaseLiftAsync(frame);
            byte[] jpeg = GreyCardDatasetSupport.DecodeJpegFile(frame.JpegPath, out int jw, out int jh);
            var (tw, th) = GreyCardDatasetSupport.ScaleTo(jw, jh, LongEdge);
            byte[] target = GreyCardDatasetSupport.ResizeBgra(jpeg, jw, jh, tw, th);
            var scope = await GreyCardDatasetSupport.OpenAsync(frame, lift, maxEdge: 2600, tw, th);
            byte[] ra = GreyCardDatasetSupport.SrgbFloatToBgra(
                GreyCardDatasetSupport.Finish(scope.Engine, scope.Linear, tw, th), tw, th);
            var reg = GreyCardDatasetSupport.EstimateRegistration(ra, target, tw, th, 260);
            var linear = GreyCardDatasetSupport.RemapLinear(scope.Linear, tw, th, reg);
            scope.ReleaseDevelop();
            byte[] render = GreyCardDatasetSupport.SrgbFloatToBgra(
                GreyCardDatasetSupport.Finish(scope.Engine, linear, tw, th), tw, th);
            var mask = GreyCardDatasetSupport.BuildMask(
                target, linear, tw, th, borderFraction: 0.15, stride: 2,
                gradientLimit: 6f, clipHigh: 0.96f);
            var neutral = mask.Where(p =>
            {
                int i = p * 4;
                var lab = ImageMetrics.ToLab(target[i + 2], target[i + 1], target[i]);
                double c = Math.Sqrt(lab.A * lab.A + lab.B * lab.B);
                return c < 7 && lab.L > 12 && lab.L < 99;
            }).ToArray();

            return new FrameData
            {
                Frame = frame, Scope = scope, Linear = linear, Jpeg = target, Render = render,
                Mask = mask, Neutral = neutral,
                Width = tw, Height = th
            };
        }

        /// <summary>Neutral pixels binned by pre-finish scene luminance,
        /// with the JPEG and finished-picture L* medians per bin.</summary>
        private static List<BinRow> Curve(FrameData f, float[] linear, byte[] render)
        {
            var values = f.Neutral.Select(p => Log2Y(linear, p)).OrderBy(v => v).ToArray();
            var edges = new double[Bins + 1];
            for (int b = 0; b <= Bins; b++)
            {
                edges[b] = values.Length == 0 ? 0 : values[Math.Min(values.Length - 1,
                    (int)(b * (values.Length - 1) / (double)Bins))];
            }
            var jpegL = new List<double>[Bins];
            var renderL = new List<double>[Bins];
            var counts = new int[Bins];
            for (int b = 0; b < Bins; b++)
            {
                jpegL[b] = new List<double>();
                renderL[b] = new List<double>();
            }
            foreach (int p in f.Neutral)
            {
                double v = Log2Y(linear, p);
                int bin = 0;
                while (bin < Bins - 1 && v > edges[bin + 1]) bin++;
                int j = p * 4;
                jpegL[bin].Add(ImageMetrics.ToLab(f.Jpeg[j + 2], f.Jpeg[j + 1], f.Jpeg[j]).L);
                renderL[bin].Add(ImageMetrics.ToLab(render[j + 2], render[j + 1], render[j]).L);
                counts[bin]++;
            }
            var rows = new List<BinRow>(Bins);
            for (int b = 0; b < Bins; b++)
            {
                if (counts[b] == 0) continue;
                rows.Add(new BinRow(b, (edges[b] + edges[b + 1]) / 2, counts[b],
                    Median(jpegL[b]), Median(renderL[b])));
            }
            return rows;
        }

        private static double TopGap(FrameData f, List<BinRow> rows)
        {
            if (rows.Count == 0) return 0;
            return rows.Skip(Math.Max(0, rows.Count - 2)).Average(r => r.Residual);
        }

        private double FitShoulder(List<FrameData> frames)
        {
            var samples = frames.Select(f =>
            {
                var highlight = f.Neutral
                    .Where(p => Lum(f.Linear, p) > ShoulderStart)
                    .ToArray();
                int[] picked = Subsample(highlight, 1500);
                return new
                {
                    f,
                    pixels = picked,
                    total = highlight.Length,
                    targetL = picked.Select(p =>
                        ImageMetrics.ToLab(f.Jpeg[p * 4 + 2], f.Jpeg[p * 4 + 1], f.Jpeg[p * 4]).L).ToArray()
                };
            }).Where(s => s.pixels.Length > 0).ToList();

            int totalHighlights = samples.Sum(s => s.total);
            _output.WriteLine("S25 shoulder training highlights (scene Y > {0:F2}): {1}",
                ShoulderStart, totalHighlights);
            if (totalHighlights < 200)
            {
                _output.WriteLine("S25 shoulder is not identifiable on these frames; k kept at 0.");
                return 0;
            }

            double Cost(double k)
            {
                double sum = 0;
                int n = 0;
                foreach (var s in samples)
                {
                    var buffer = new float[s.pixels.Length * 3];
                    for (int i = 0; i < s.pixels.Length; i++)
                    {
                        int p = s.pixels[i];
                        double y = Lum(s.f.Linear, p);
                        double g = GreyCardDatasetSupport.ShoulderGain(y, ShoulderStart, ShoulderEnd, k);
                        buffer[i * 3] = (float)(s.f.Linear[p * 3] * g);
                        buffer[i * 3 + 1] = (float)(s.f.Linear[p * 3 + 1] * g);
                        buffer[i * 3 + 2] = (float)(s.f.Linear[p * 3 + 2] * g);
                    }
                    float[] srgb = GreyCardDatasetSupport.Finish(s.f.Scope.Engine, buffer, s.pixels.Length, 1);
                    for (int i = 0; i < s.pixels.Length; i++)
                    {
                        double l = GreyCardDatasetSupport.LabFromSrgbFloat(
                            srgb[i * 3], srgb[i * 3 + 1], srgb[i * 3 + 2]).L;
                        double d = l - s.targetL[i];
                        sum += d * d;
                        n++;
                    }
                }
                return sum / Math.Max(1, n);
            }

            double lo = 0, hi = 3;
            const double phi = 0.6180339887498949;
            double x1 = hi - phi * (hi - lo);
            double x2 = lo + phi * (hi - lo);
            double f1 = Cost(x1), f2 = Cost(x2);
            for (int i = 0; i < 18; i++)
            {
                if (f1 < f2)
                {
                    hi = x2; x2 = x1; f2 = f1;
                    x1 = hi - phi * (hi - lo); f1 = Cost(x1);
                }
                else
                {
                    lo = x1; x1 = x2; f1 = f2;
                    x2 = lo + phi * (hi - lo); f2 = Cost(x2);
                }
            }
            double k = (lo + hi) / 2;
            _output.WriteLine("S25 shoulder fit on {0}: k={1:F4}, cost={2:F3}",
                string.Join("+", frames.Select(f => f.Frame.Stem)), k, Cost(k));
            return k;
        }

        private void WriteCost(string outDir)
        {
            var lines = new StringBuilder();
            lines.AppendLine("megapixels,threads,ms,extra_bytes_out_of_place");
            foreach (int mp in new[] { 12, 24, 45 })
            {
                int n = mp * 1_000_000;
                var buffer = new float[n * 3];
                for (int i = 0; i < buffer.Length; i += 101) buffer[i] = 0.5f;
                var watch = Stopwatch.StartNew();
                GreyCardDatasetSupport.ApplyShoulderInPlace(buffer, ShoulderStart, ShoulderEnd, 0.5);
                watch.Stop();
                lines.AppendLine(string.Join(",",
                    mp, 1, watch.Elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture),
                    (n * 12L).ToString(CultureInfo.InvariantCulture)));
                _output.WriteLine(
                    "S25 shoulder cost {0} MP: {1:F1} ms single-thread; 0 extra bytes in place, {2} MB out of place",
                    mp, watch.Elapsed.TotalMilliseconds, n * 12L / (1024 * 1024));
            }
            File.WriteAllText(Path.Combine(outDir, "cost.csv"), lines.ToString());
        }

        private static int[] Subsample(int[] pixels, int wanted)
        {
            if (pixels.Length <= wanted) return pixels;
            double step = pixels.Length / (double)wanted;
            var result = new int[wanted];
            for (int i = 0; i < wanted; i++) result[i] = pixels[(int)(i * step)];
            return result;
        }

        private static double Lum(float[] linear, int p) =>
            0.2627 * linear[p * 3] + 0.6780 * linear[p * 3 + 1] + 0.0593 * linear[p * 3 + 2];

        private static double Log2Y(float[] linear, int p) => Math.Log2(Math.Max(1e-6, Lum(linear, p)));

        private static double Median(List<double> values)
        {
            values.Sort();
            return values.Count == 0 ? 0 : values[values.Count / 2];
        }

        private static string F(double v) => v.ToString("F4", CultureInfo.InvariantCulture);

        private static string Q(string v) => v.Contains(',') ? "\"" + v + "\"" : v;

        private static string RepoRoot() =>
            GreyCardGroundTruthSupport.FindRepoRoot()
            ?? throw new InvalidOperationException("repository root not found");
    }
}