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
using System.Text.Json;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S24 diagnostics only: fits a working-space 3×3 camera matrix on real
    /// scene pixels through the unchanged finish and the frame's official
    /// LUT, then validates it leave-one-scene-out and leave-one-body-out
    /// against the in-camera JPEG. Coefficients are written only to the
    /// git-ignored TestResults/s24; the app never reads them.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardColorFitTests : IClassFixture<GcAfterClassFixture>
    {
        private const int LongEdge = 900;
        private const double HuberDelta = 8.0;
        private const double Regularization = 0.35;
        private const int FitPixelsPerFrame = 2200;

        private readonly ITestOutputHelper _output;

        public GreyCardColorFitTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private sealed class FrameData : IDisposable
        {
            public GreyCardDatasetSupport.SampleFrame Frame = null!;
            public GreyCardDatasetSupport.Scope A = null!;
            public GreyCardDatasetSupport.Scope B = null!;
            public float[] LinearA = Array.Empty<float>();
            public float[] LinearB = Array.Empty<float>();
            public byte[] Jpeg = Array.Empty<byte>();
            public int[] Mask = Array.Empty<int>();
            public int[] Central80 = Array.Empty<int>();
            public int[] FitPixels = Array.Empty<int>();
            public GreyCardDatasetSupport.Registration Reg;
            public float Lift;
            public int Width;
            public int Height;
            public bool UsedD65;

            public void Dispose()
            {
                A.Dispose();
                B.Dispose();
            }
        }

        private sealed record FitFrame(
            IntPtr Engine, int Count, float[] Source,
            double[] TargetL, double[] TargetA, double[] TargetB);

        private sealed record FitResult(double[] Matrix, double Gain, double Cost, int Iterations);

        [Fact]
        public async Task HeldOut_ColorFit_IsValidated()
        {
            string? samples = GreyCardDatasetSupport.FindSamplesRoot();
            string? lutDir = samples == null ? null : GreyCardDatasetSupport.FindLutPack(samples);
            if (samples == null || lutDir == null)
            {
                _output.WriteLine("S24 no samples or LUT pack; fit skipped.");
                return;
            }
            if (!GreyCardNative.IsAvailable)
            {
                _output.WriteLine("S24 GreyCard native library is unavailable; fit skipped.");
                return;
            }

            var frames = GreyCardDatasetSupport.Discover(samples, lutDir)
                .Where(f => f.IsReference).ToList();
            if (frames.Count < 2)
            {
                _output.WriteLine("S24 fewer than two reference frames; fit skipped.");
                return;
            }

            string outDir = Path.Combine(RepoRoot(), "TestResults", "s24");
            Directory.CreateDirectory(outDir);

            var data = new List<FrameData>();
            try
            {
                foreach (var frame in frames) data.Add(await LoadAsync(frame));

                _output.WriteLine("S24 loaded {0} reference frames at long edge {1}",
                    data.Count, LongEdge);
                _output.WriteLine(
                    "S24 note: candidate (b) is the file's own single D65 calibration " +
                    "(illuminant 21, else 17, else the first) read from a full open; the " +
                    "reduced develops drop the frame, so it is read separately.");
                foreach (var f in data)
                {
                    _output.WriteLine(
                        "S24 {0,-16} {1,-6} {2,-20} K={3:F0} d65={4} mask={5} fit={6} " +
                        "NCC={7:F4} scale={8:F4} shift=({9:F1},{10:F1})",
                        f.Frame.Stem, f.Frame.Body, f.Frame.Film, f.A.Info.AsShotKelvin,
                        f.UsedD65 ? "file" : "fallback", f.Mask.Length, f.FitPixels.Length,
                        f.Reg.Ncc, f.Reg.ScaleX, f.Reg.ShiftX, f.Reg.ShiftY);
                }

                var report = new StringBuilder();
                report.AppendLine("split,train,test,candidate,de_mean,de_p95,hue_mean," +
                                  "low_chroma,high_chroma,ci_low,ci_high," +
                                  "central80_a,central80_b,central80_c,central80_d");

                foreach (var (trainBody, testBody) in new[] { ("X100F", "X-T4"), ("X-T4", "X100F") })
                {
                    var train = data.Where(d => d.Frame.Body == trainBody).ToList();
                    var test = data.Where(d => d.Frame.Body == testBody).ToList();
                    if (train.Count == 0 || test.Count == 0) continue;
                    RunSplit(report, "body-out", train, test, withGain: true);
                }

                foreach (var body in data.Select(d => d.Frame.Body).Distinct())
                {
                    var group = data.Where(d => d.Frame.Body == body).ToList();
                    foreach (var heldOut in group)
                    {
                        var train = group.Where(d => d != heldOut).ToList();
                        if (train.Count == 0) continue;
                        RunSplit(report, "scene-out", train, new List<FrameData> { heldOut },
                            withGain: false);
                    }
                }

                var finalBase = Fit(data, withGain: false);
                var finalGain = Fit(data, withGain: true);
                WriteCoefficients(outDir, finalBase, finalGain, data);
                _output.WriteLine(
                    "S24 all-frame fits written to the ignored {0} (not a validation result).",
                    Path.Combine("TestResults", "s24", "coefficients.json"));

                File.WriteAllText(Path.Combine(outDir, "heldout.csv"), report.ToString());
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

            var a = await GreyCardDatasetSupport.OpenAsync(frame, lift, maxEdge: 2600, tw, th);
            // A reduced open drops the frame, so the file's own
            // calibrations are read from one full open with no develop.
            string fileProfile = GreyCardDatasetSupport.ReadFileProfileJson(frame.RawPath);
            double[]? d65 = GreyCardDatasetSupport.ReadCalibration(fileProfile, 21)
                ?? GreyCardDatasetSupport.ReadCalibration(fileProfile, 17)
                ?? GreyCardDatasetSupport.ReadFirstCalibration(fileProfile);
            bool usedD65 = d65 != null;
            if (d65 == null)
            {
                var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(frame.RawPath, 1600);
                if (!ok || decoded == null)
                {
                    throw new InvalidOperationException(error ?? "decode for the Fujify matrix failed");
                }
                d65 = GreyCardDatasetSupport.FujifyXyzToCamera(decoded.CamToSrgb);
            }
            var b = await GreyCardDatasetSupport.OpenAsync(frame, lift, maxEdge: 2600, tw, th, d65);

            byte[] ra = GreyCardDatasetSupport.SrgbFloatToBgra(
                GreyCardDatasetSupport.Finish(a.Engine, a.Linear, tw, th), tw, th);
            var reg = GreyCardDatasetSupport.EstimateRegistration(ra, target, tw, th, 260);

            var linearA = GreyCardDatasetSupport.RemapLinear(a.Linear, tw, th, reg);
            var linearB = GreyCardDatasetSupport.RemapLinear(b.Linear, tw, th, reg);
            a.ReleaseDevelop();
            b.ReleaseDevelop();

            var mask = GreyCardDatasetSupport.BuildMask(
                target, linearA, tw, th, borderFraction: 0.15, stride: 2,
                gradientLimit: 6f, clipHigh: 0.93f);

            return new FrameData
            {
                Frame = frame, A = a, B = b, LinearA = linearA, LinearB = linearB,
                Jpeg = target, Mask = mask, FitPixels = Subsample(mask, FitPixelsPerFrame),
                Central80 = GreyCardDatasetSupport.BuildCentralMask(tw, th, 0.10, 2),
                Reg = reg, Lift = lift, Width = tw, Height = th, UsedD65 = usedD65
            };
        }

        private static int[] Subsample(int[] pixels, int wanted)
        {
            if (pixels.Length <= wanted) return pixels;
            double step = pixels.Length / (double)wanted;
            var result = new int[wanted];
            for (int i = 0; i < wanted; i++) result[i] = pixels[(int)(i * step)];
            return result;
        }

        private void RunSplit(
            StringBuilder report, string kind,
            List<FrameData> train, List<FrameData> test, bool withGain)
        {
            string trainNames = string.Join("+", train.Select(t => t.Frame.Stem));
            var fit = Fit(train, withGain: false);
            FitResult? gainFit = withGain ? Fit(train, withGain: true) : null;
            _output.WriteLine("S24 {0}: train {1} -> test {2}", kind, trainNames,
                string.Join("+", test.Select(t => t.Frame.Stem)));

            foreach (var frame in test)
            {
                float[] a = GreyCardDatasetSupport.Finish(
                    frame.A.Engine, frame.LinearA, frame.Width, frame.Height);
                float[] b = GreyCardDatasetSupport.Finish(
                    frame.B.Engine, frame.LinearB, frame.Width, frame.Height);
                float[] c = GreyCardDatasetSupport.Finish(
                    frame.A.Engine,
                    GreyCardDatasetSupport.ApplyMatrix(fit.Matrix, frame.LinearA),
                    frame.Width, frame.Height);

                byte[] aB = Blur(a, frame);
                byte[] bB = Blur(b, frame);
                byte[] cB = Blur(c, frame);
                byte[] jpeg = GreyCardDatasetSupport.BlurBgra(
                    frame.Jpeg, frame.Width, frame.Height, 2);

                var m = GreyCardDatasetSupport.Measure(aB, jpeg, frame.Mask);
                var mb = GreyCardDatasetSupport.Measure(bB, jpeg, frame.Mask);
                var mc = GreyCardDatasetSupport.Measure(cB, jpeg, frame.Mask);
                var ciC = GreyCardDatasetSupport.BootstrapDifference(
                    cB, aB, jpeg, frame.Width, frame.Mask);
                var ciB = GreyCardDatasetSupport.BootstrapDifference(
                    bB, aB, jpeg, frame.Width, frame.Mask);
                double c80a = GreyCardDatasetSupport.Measure(aB, jpeg, frame.Central80).DeltaEMean;
                double c80b = GreyCardDatasetSupport.Measure(bB, jpeg, frame.Central80).DeltaEMean;
                double c80c = GreyCardDatasetSupport.Measure(cB, jpeg, frame.Central80).DeltaEMean;
                double c80d = double.NaN;
                report.AppendLine(Row(kind, trainNames, frame, "a-file-profile", m,
                    double.NaN, double.NaN, c80a, c80b, c80c, c80d));
                report.AppendLine(Row(kind, trainNames, frame, "b-file-d65", mb,
                    ciB.Low, ciB.High, c80a, c80b, c80c, c80d));
                report.AppendLine(Row(kind, trainNames, frame, "c-matrix", mc,
                    ciC.Low, ciC.High, c80a, c80b, c80c, c80d));

                string gainText = "";
                var md = mc;
                var ciD = ciC;
                if (gainFit != null)
                {
                    float[] d = GreyCardDatasetSupport.Finish(
                        frame.A.Engine,
                        GreyCardDatasetSupport.ApplyGain(
                            GreyCardDatasetSupport.ApplyMatrix(gainFit.Matrix, frame.LinearA),
                            gainFit.Gain),
                        frame.Width, frame.Height);
                    byte[] dB = Blur(d, frame);
                    md = GreyCardDatasetSupport.Measure(dB, jpeg, frame.Mask);
                    ciD = GreyCardDatasetSupport.BootstrapDifference(
                        dB, aB, jpeg, frame.Width, frame.Mask);
                    c80d = GreyCardDatasetSupport.Measure(dB, jpeg, frame.Central80).DeltaEMean;
                    report.AppendLine(Row(kind, trainNames, frame, "d-matrix-gain", md,
                        ciD.Low, ciD.High, c80a, c80b, c80c, c80d));
                    gainText = string.Format(CultureInfo.InvariantCulture,
                        "  d-gain {0:F3} de {1:F2} (ci {2:+0.00;-0.00}..{3:+0.00;-0.00})",
                        gainFit.Gain, md.DeltaEMean, ciD.Low, ciD.High);
                }

                _output.WriteLine(
                    "S24 {0,-16} a {1,6:F2}  b {2,6:F2} (ci {3:+0.00;-0.00}..{4:+0.00;-0.00})  c {5,6:F2} " +
                    "(ci {6:+0.00;-0.00}..{7:+0.00;-0.00})  improve {8:+0.00;-0.00}{9}",
                    frame.Frame.Stem, m.DeltaEMean, mb.DeltaEMean, ciB.Low, ciB.High,
                    mc.DeltaEMean, ciC.Low, ciC.High, m.DeltaEMean - mc.DeltaEMean, gainText);
                _output.WriteLine(
                    "S24 {0,-16}   c p95 {1:F2} hue {2:F1} low-chroma {3:F2} high-chroma {4:F2}" +
                    "  central80 a {5:F2} b {6:F2} c {7:F2} d {8:F2}",
                    frame.Frame.Stem, mc.DeltaEP95, mc.HueMean, mc.NeutralMean, mc.ChromaticMean,
                    c80a, c80b, c80c, c80d);
            }
        }

        private static byte[] Blur(float[] srgb, FrameData frame) =>
            GreyCardDatasetSupport.BlurBgra(
                GreyCardDatasetSupport.SrgbFloatToBgra(srgb, frame.Width, frame.Height),
                frame.Width, frame.Height, 2);

        private static string Row(
            string kind, string train, FrameData frame, string candidate,
            GreyCardDatasetSupport.HeldOut m, double ciLow, double ciHigh,
            double c80a, double c80b, double c80c, double c80d) =>
            string.Join(",", kind, Q(train), frame.Frame.Stem, candidate,
                F(m.DeltaEMean), F(m.DeltaEP95), F(m.HueMean), F(m.NeutralMean), F(m.ChromaticMean),
                double.IsNaN(ciLow) ? "" : F(ciLow), double.IsNaN(ciHigh) ? "" : F(ciHigh),
                F(c80a), F(c80b), F(c80c), double.IsNaN(c80d) ? "" : F(c80d));

        private static string F(double v) => v.ToString("F4", CultureInfo.InvariantCulture);

        private static string Q(string v) => v.Contains(',') ? "\"" + v + "\"" : v;

        // ---- fit --------------------------------------------------------

        private FitResult Fit(List<FrameData> frames, bool withGain)
        {
            var fitFrames = frames.Select(ToFitFrame).ToList();
            int parameterCount = withGain ? 7 : 6;
            var p = new double[parameterCount];
            p[0] = 1;
            p[3] = 1;
            double[] identity = (double[])p.Clone();

            double[] residual = Evaluate(p);
            double cost = Cost(residual);
            double lambda = 1e-3;
            int iteration = 0;
            for (; iteration < 14 && cost > 1e-7; iteration++)
            {
                var j = new double[residual.Length, parameterCount];
                const double h = 1e-3;
                for (int k = 0; k < parameterCount; k++)
                {
                    double saved = p[k];
                    p[k] = saved + h;
                    double[] plus = Evaluate(p);
                    p[k] = saved - h;
                    double[] minus = Evaluate(p);
                    p[k] = saved;
                    for (int i = 0; i < residual.Length; i++)
                    {
                        j[i, k] = (plus[i] - minus[i]) / (2 * h);
                    }
                }

                var jtj = new double[parameterCount, parameterCount];
                var jtr = new double[parameterCount];
                for (int a = 0; a < parameterCount; a++)
                {
                    for (int b = 0; b < parameterCount; b++)
                    {
                        double sum = 0;
                        for (int i = 0; i < residual.Length; i++) sum += j[i, a] * j[i, b];
                        jtj[a, b] = sum;
                    }
                    double g = 0;
                    for (int i = 0; i < residual.Length; i++) g += j[i, a] * residual[i];
                    jtr[a] = g;
                }

                double[]? accepted = null;
                double acceptedCost = cost;
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    var system = (double[,])jtj.Clone();
                    for (int d = 0; d < parameterCount; d++) system[d, d] += lambda * (1 + jtj[d, d]);
                    double[] step = Solve(system, jtr);
                    var candidate = new double[parameterCount];
                    for (int k = 0; k < parameterCount; k++) candidate[k] = p[k] - step[k];
                    double[] trial = Evaluate(candidate);
                    double trialCost = Cost(trial);
                    if (trialCost < cost)
                    {
                        accepted = candidate;
                        acceptedCost = trialCost;
                        residual = trial;
                        lambda = Math.Max(1e-7, lambda / 3);
                        break;
                    }
                    lambda *= 5;
                }
                if (accepted == null) break;
                double move = 0;
                for (int k = 0; k < parameterCount; k++)
                {
                    move += Math.Abs(accepted[k] - p[k]);
                    p[k] = accepted[k];
                }
                cost = acceptedCost;
                if (move < 1e-6) break;
            }

            double gain = withGain ? Math.Exp(Math.Clamp(p[6], -1.0, 1.0)) : 1.0;
            var matrix = new[]
            {
                p[0], p[1], 1 - p[0] - p[1],
                p[2], p[3], 1 - p[2] - p[3],
                p[4], p[5], 1 - p[4] - p[5]
            };
            return new FitResult(matrix, gain, cost, iteration);

            double[] Evaluate(double[] q)
            {
                var m = new[]
                {
                    q[0], q[1], 1 - q[0] - q[1],
                    q[2], q[3], 1 - q[2] - q[3],
                    q[4], q[5], 1 - q[4] - q[5]
                };
                double g = withGain ? Math.Exp(Math.Clamp(q[6], -1.0, 1.0)) : 1.0;
                var list = new List<double>(fitFrames.Sum(f => f.Count) + parameterCount);
                foreach (var f in fitFrames)
                {
                    var buffer = new float[f.Source.Length];
                    for (int i = 0; i < f.Count; i++)
                    {
                        double r = f.Source[i * 3], gg = f.Source[i * 3 + 1], bb = f.Source[i * 3 + 2];
                        buffer[i * 3] = (float)((m[0] * r + m[1] * gg + m[2] * bb) * g);
                        buffer[i * 3 + 1] = (float)((m[3] * r + m[4] * gg + m[5] * bb) * g);
                        buffer[i * 3 + 2] = (float)((m[6] * r + m[7] * gg + m[8] * bb) * g);
                    }
                    float[] srgb = GreyCardDatasetSupport.Finish(f.Engine, buffer, f.Count, 1);
                    for (int i = 0; i < f.Count; i++)
                    {
                        var lab = GreyCardDatasetSupport.LabFromSrgbFloat(
                            srgb[i * 3], srgb[i * 3 + 1], srgb[i * 3 + 2]);
                        double de = ImageMetrics.DeltaE(
                            lab, new ImageMetrics.Lab(f.TargetL[i], f.TargetA[i], f.TargetB[i]));
                        list.Add(de <= HuberDelta
                            ? de
                            : Math.Sqrt(2 * HuberDelta * de - HuberDelta * HuberDelta));
                    }
                }
                for (int k = 0; k < parameterCount; k++)
                {
                    list.Add(Regularization * (q[k] - identity[k]));
                }
                return list.ToArray();
            }
        }

        private static FitFrame ToFitFrame(FrameData f)
        {
            int n = f.FitPixels.Length;
            var source = new float[n * 3];
            var tl = new double[n];
            var ta = new double[n];
            var tb = new double[n];
            for (int i = 0; i < n; i++)
            {
                int p = f.FitPixels[i];
                source[i * 3] = f.LinearA[p * 3];
                source[i * 3 + 1] = f.LinearA[p * 3 + 1];
                source[i * 3 + 2] = f.LinearA[p * 3 + 2];
                int j = p * 4;
                var lab = ImageMetrics.ToLab(f.Jpeg[j + 2], f.Jpeg[j + 1], f.Jpeg[j]);
                tl[i] = lab.L;
                ta[i] = lab.A;
                tb[i] = lab.B;
            }
            return new FitFrame(f.A.Engine, n, source, tl, ta, tb);
        }

        private static double Cost(double[] r)
        {
            double sum = 0;
            foreach (double v in r) sum += v * v;
            return sum;
        }

        private static double[] Solve(double[,] a, double[] b)
        {
            int n = b.Length;
            var m = new double[n, n + 1];
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++) m[i, j] = a[i, j];
                m[i, n] = b[i];
            }
            for (int col = 0; col < n; col++)
            {
                int pivot = col;
                for (int row = col + 1; row < n; row++)
                    if (Math.Abs(m[row, col]) > Math.Abs(m[pivot, col])) pivot = row;
                if (Math.Abs(m[pivot, col]) < 1e-12) return new double[n];
                if (pivot != col)
                    for (int j = col; j <= n; j++) (m[col, j], m[pivot, j]) = (m[pivot, j], m[col, j]);
                double d = m[col, col];
                for (int j = col; j <= n; j++) m[col, j] /= d;
                for (int row = 0; row < n; row++)
                {
                    if (row == col) continue;
                    double f = m[row, col];
                    if (f == 0) continue;
                    for (int j = col; j <= n; j++) m[row, j] -= f * m[col, j];
                }
            }
            var x = new double[n];
            for (int i = 0; i < n; i++) x[i] = m[i, n];
            return x;
        }

        private static void WriteCoefficients(
            string outDir, FitResult matrixFit, FitResult gainFit, List<FrameData> data)
        {
            using var stream = File.Create(Path.Combine(outDir, "coefficients.json"));
            using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
            json.WriteStartObject();
            json.WriteString("note", "S24 fitted data; git-ignored; not for redistribution");
            json.WriteStartArray("frames");
            foreach (var f in data)
            {
                json.WriteStartObject();
                json.WriteString("stem", f.Frame.Stem);
                json.WriteString("body", f.Frame.Body);
                json.WriteString("film", f.Frame.Film.ToString());
                json.WriteNumber("kelvin", f.A.Info.AsShotKelvin);
                json.WriteBoolean("used_file_d65", f.UsedD65);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            WriteMatrix(json, "matrix_rows_sum_one", matrixFit.Matrix);
            json.WriteNumber("matrix_gain", matrixFit.Gain);
            WriteMatrix(json, "matrix_gain_rows_sum_one", gainFit.Matrix);
            json.WriteNumber("gain", gainFit.Gain);
            json.WriteEndObject();
        }

        private static void WriteMatrix(Utf8JsonWriter json, string name, double[] m)
        {
            json.WriteStartArray(name);
            foreach (double v in m) json.WriteNumberValue(v);
            json.WriteEndArray();
        }

        private static string RepoRoot() =>
            GreyCardGroundTruthSupport.FindRepoRoot()
            ?? throw new InvalidOperationException("repository root not found");
    }
}