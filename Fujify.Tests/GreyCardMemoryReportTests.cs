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
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S30: peak working set of real-RAW exports with every detail stage
    /// acting. Gated by FUJIFY_S30_MEASURE=1; writes
    /// TestResults/s30-memory.csv. A full-resolution preview open holds
    /// a mosaic and, after an ROI, the prepared cache.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardMemoryReportTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardMemoryReportTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task MeasureRealRawExportPeaks()
        {
            if (Environment.GetEnvironmentVariable("FUJIFY_S30_MEASURE") != "1") return;
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            if (!TestRequirements.Platform(_output, "Windows", OperatingSystem.IsWindows())) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;

            var frames = new (string Label, string Path, string Mp)[]
            {
                ("Sony-ILCE-7RM4", Path.Combine(root, "DSC00381.ARW"), "61"),
                ("Fujifilm-X-T4", Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF"), "26")
            };
            string csv = Path.Combine(root, "TestResults", "s30-memory.csv");
            Directory.CreateDirectory(Path.GetDirectoryName(csv)!);
            File.WriteAllText(csv,
                "Frame,MP,Preview,LongEdge,PeakDeltaMB,AbsolutePeakMB,Seconds,PreparedBytes,PreparedHits,PreparedMisses,PreparedEvictions\n");

            foreach (var frame in frames)
            {
                if (!File.Exists(frame.Path)) continue;
                foreach (bool previewOpen in new[] { false, true })
                {
                    foreach (int edge in new[] { 0, 4096, 2048 })
                    {
                        using var engine = new GreyCardRenderEngine();
                        IOpenImage? preview = null;
                        try
                        {
                            if (previewOpen)
                            {
                                preview = await engine.OpenAsync(
                                    frame.Path,
                                    new RenderOpenOptions(MaxEdge: 0, DecodeFullResolution: true));
                                await engine.RenderPreviewAsync(
                                    preview, DetailEdit(), 0f,
                                    preview.Metadata.AsShotKelvin, preview.Metadata.AsShotTint,
                                    new RenderPreviewRequest(
                                        RoiX: 0, RoiY: 0,
                                        RoiW: Math.Min(512, preview.Width),
                                        RoiH: Math.Min(384, preview.Height),
                                        TargetWidth: Math.Min(512, preview.Width),
                                        TargetHeight: Math.Min(384, preview.Height)));
                            }

                            long preparedBytes = 0;
                            ulong hits = 0, misses = 0, evictions = 0;
                            if (preview != null)
                            {
                                var info = engine.GetPreparedCacheInfo(preview);
                                preparedBytes = (long)info.Bytes;
                                hits = info.Hits;
                                misses = info.Misses;
                                evictions = info.Evictions;
                            }

                            TrimWorkingSet();
                            var process = Process.GetCurrentProcess();
                            process.Refresh();
                            long baseline = process.WorkingSet64;
                            long peak = baseline;
                            int stop = 0;
                            var sampler = new Thread(() =>
                            {
                                while (Volatile.Read(ref stop) == 0)
                                {
                                    process.Refresh();
                                    long now = process.WorkingSet64;
                                    if (now > peak) peak = now;
                                    Thread.Sleep(5);
                                }
                            })
                            {
                                IsBackground = true
                            };
                            sampler.Start();
                            var sw = Stopwatch.StartNew();
                            string output = Path.Combine(Path.GetTempPath(),
                                $"gc_s30_{Guid.NewGuid():N}.jpg");
                            try
                            {
                                await engine.ExportAsync(
                                    frame.Path, output, DetailEdit(),
                                    new PhotoExportSettings
                                    {
                                        Format = PhotoExportFormat.Jpeg,
                                        Quality = 90,
                                        LongEdge = edge,
                                        ColorSpace = ExportColorSpace.Srgb,
                                        OutputSharpening = OutputSharpeningLevel.Off
                                    },
                                    fujiDevelopmentDr: 100,
                                    overrideBaseLiftEv: 0f);
                            }
                            finally
                            {
                                sw.Stop();
                                Volatile.Write(ref stop, 1);
                                sampler.Join();
                                try { File.Delete(output); } catch { }
                            }

                            double deltaMb = (peak - baseline) / 1048576.0;
                            double absoluteMb = peak / 1048576.0;
                            string line = string.Join(",",
                                frame.Label, frame.Mp, previewOpen ? "yes" : "no",
                                edge == 0 ? "full" : edge.ToString(),
                                deltaMb.ToString("F1"), absoluteMb.ToString("F1"),
                                sw.Elapsed.TotalSeconds.ToString("F2"),
                                preparedBytes, hits, misses, evictions);
                            File.AppendAllText(csv, line + "\n");
                        }
                        finally
                        {
                            preview?.Dispose();
                        }
                    }
                }
            }
        }

        private static RawEditParameters DetailEdit() => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot,
            ExposureEv = 0f,
            Texture = 60f,
            Clarity = 40f,
            Structure = 30f,
            Defringe = 40f,
            NoiseReduction = 50f,
            SharpenRadius = 1.0f,
            SharpenDetail = 50f,
            SharpenMasking = 25f
        };

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EmptyWorkingSet(IntPtr process);

        private static void TrimWorkingSet()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            EmptyWorkingSet(Process.GetCurrentProcess().Handle);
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
