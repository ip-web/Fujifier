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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4 study only: the memory a 60 MP viewport actually uses on this
    /// machine. Opens the Sony 60 MP RAW at display and full resolution,
    /// warms both host slots, then reports the live DXGI adapter
    /// budget/usage, the system RAM the OS reports, the computed host
    /// budget, each slot's <c>gc_viewport_memory</c> total and the process
    /// working set. No threshold is asserted: the numbers are the report.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardViewportMemoryStudyTests : IClassFixture<GcAfterClassFixture>
    {
        private const int ViewportWidth = 1600;
        private const int ViewportHeight = 1000;

        private readonly ITestOutputHelper _output;

        public GreyCardViewportMemoryStudyTests(ITestOutputHelper output)
        {
            _output = output;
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

        private static double Mib(long bytes) => bytes / (1024.0 * 1024.0);

        private static string F(double value) =>
            value.ToString("F1", CultureInfo.InvariantCulture);

        private static string Quote(string value) =>
            value.Contains(',') ? $"\"{value}\"" : value;

        [Fact]
        public async Task MeasureTheSixtyMegapixelViewportMemory()
        {
            if (!TestRequirements.Native(
                    _output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError))
            {
                return;
            }
            GreyCardNative.GreyCardViewportAdapter? queried =
                GreyCardNative.QueryViewportAdapter();
            if (queried == null ||
                !TestRequirements.Gpu(
                    _output, "usable viewport adapter", queried.Present && queried.ShaderCompiled))
            {
                return;
            }
            GreyCardNative.GreyCardViewportAdapter adapter = queried;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root!, "DSC00381.ARW");
            if (!TestRequirements.Fixture(_output, raw, "DSC00381.ARW")) return;
            try { Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting(); } catch { }
            SynchronizationContext.SetSynchronizationContext(null);

            _output.WriteLine(
                "adapter '{0}' type={1} backend={2}; process {3}; {4}",
                adapter.Name, adapter.Type, adapter.Backend,
                Process.GetCurrentProcess().ProcessName, Environment.Version);

            await using var engine = new GreyCardRenderEngine();
            using var preview = (GreyCardOpenImage)await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 1600));
            using var full = (GreyCardOpenImage)await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true, DisplayEdge: 1600));
            _output.WriteLine(
                "60 MP open: preview {0}x{1}, full display {2}x{3}",
                preview.Metadata.DisplayWidth, preview.Metadata.DisplayHeight,
                full.Metadata.DisplayWidth, full.Metadata.DisplayHeight);

            var edit = new RawEditParameters { FilmProfile = FilmProfileId.Neutral };
            PhotoEditorViewModel.WholeHostView(
                preview.Metadata.DisplayWidth, preview.Metadata.DisplayHeight,
                ViewportWidth, ViewportHeight,
                out int fitW, out int fitH, out float fitZoom);
            int roiW = Math.Min(full.Metadata.DisplayWidth, ViewportWidth);
            int roiH = Math.Max(1, (int)Math.Round(
                roiW * (double)full.Metadata.DisplayHeight /
                Math.Max(1, full.Metadata.DisplayWidth)));

            string identity = raw + "|";
            var fitRequest = new ViewportHostRequest(
                preview.Handle, identity + preview.Handle.ToInt64(),
                preview.Metadata.DisplayWidth, preview.Metadata.DisplayHeight,
                edit, 0f, fitW, fitH, fitZoom,
                preview.Metadata.DisplayWidth / 2f,
                preview.Metadata.DisplayHeight / 2f,
                1, ViewportHostRole.Fit, raw);
            var roiRequest = new ViewportHostRequest(
                full.Handle, identity + full.Handle.ToInt64(),
                full.Metadata.DisplayWidth, full.Metadata.DisplayHeight,
                edit, 0f, roiW, roiH, 1f,
                full.Metadata.DisplayWidth / 2f,
                full.Metadata.DisplayHeight / 2f,
                2, ViewportHostRole.Roi, raw);

            var process = Process.GetCurrentProcess();
            process.Refresh();
            long baselineWorkingSet = process.WorkingSet64;
            long peakWorkingSet = baselineWorkingSet;
            int stop = 0;
            var sampler = new Thread(() =>
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    process.Refresh();
                    long now = process.WorkingSet64;
                    if (now > peakWorkingSet) peakWorkingSet = now;
                    Thread.Sleep(5);
                }
            })
            {
                IsBackground = true,
                Name = "stage4-memory-sampler"
            };
            sampler.Start();

            var rows = new List<string>
            {
                "Fixture,Adapter,AdapterType,Backend,BudgetMiB,UsedMiB,GpuAvailableMiB," +
                "SystemAvailableMiB,HostBudgetMiB,BudgetSource,CacheBudgetMiB,ResidentMiB," +
                "CacheEntries,CacheUsedMiB,CacheHits,CacheMisses," +
                "Slot,Mode,DevelopedW,DevelopedH,SourceMiB,GpuMemoryMiB,SlotResidentMiB," +
                "BaselineWorkingSetMiB,WorkingSetMiB,PeakWorkingSetMiB,PrivateMiB,ManagedMiB"
            };
            try
            {
                var cache = new ViewportSourceCache();
                using var host = new GreyCardViewportHost(
                    new GreyCardViewportApi(), new GreyCardViewportEngine(engine),
                    preferTwoPass: false, ViewportRenderingPreference.Gpu,
                    sourceCache: cache);
                // Warm both slots exactly as the idle warm does.
                for (int round = 0; round < 4; round++)
                {
                    ViewportHostResult fit =
                        await host.RenderAsync(fitRequest, CancellationToken.None);
                    if (!fit.Warming) break;
                    host.WarmInBackground(fitRequest);
                    await host.WaitForWarmAsync();
                }
                for (int round = 0; round < 4; round++)
                {
                    ViewportHostResult roi =
                        await host.RenderAsync(roiRequest, CancellationToken.None);
                    if (!roi.Warming) break;
                    host.WarmInBackground(roiRequest);
                    await host.WaitForWarmAsync();
                }
                ViewportHostResult fitFrame =
                    await host.RenderAsync(fitRequest with { Generation = 3 }, CancellationToken.None);
                ViewportHostResult roiFrame =
                    await host.RenderAsync(roiRequest with { Generation = 4 }, CancellationToken.None);
                Assert.NotNull(fitFrame.Frame);
                Assert.NotNull(roiFrame.Frame);

                process.Refresh();
                long workingSet = process.WorkingSet64;
                long privateBytes = process.PrivateMemorySize64;
                long managed = GC.GetTotalMemory(forceFullCollection: false);
                ViewportMemorySnapshot snapshot = host.MemorySnapshot;
                WindowsVideoMemory.Result dxgi =
                    WindowsVideoMemory.Query(adapter.Name, adapter.Type);

                _output.WriteLine(
                    "DXGI: adapter '{0}' (of {1}, LUID 0x{2:X16}, dedicated {3} MiB); " +
                    "budget {4} MiB, current usage {5} MiB, available {6} MiB",
                    dxgi.AdapterName, dxgi.AdapterCount, dxgi.Luid,
                    Mib(dxgi.DedicatedVideoMemory),
                    Mib(dxgi.Budget), Mib(dxgi.Used),
                    Mib(Math.Max(0, dxgi.Budget - dxgi.Used)));
                _output.WriteLine(
                    "system: {0} MiB available; host budget {1} MiB from '{2}' " +
                    "(CPU-side cache share {3} MiB)",
                    Mib(snapshot.SystemAvailableBytes),
                    Mib(host.MemoryBudgetBytes), host.MemoryBudgetSource,
                    Mib(host.SourceCacheForTests?.BudgetBytes ?? 0));
                _output.WriteLine(
                    "host resident: {0} MiB in {1} slot(s); evictions {2}; " +
                    "allocation retries {3}; working set {4} -> {5} MiB (peak {6} MiB), " +
                    "private {7} MiB, managed {8} MiB; source cache {9} entr(y/ies) " +
                    "{10} MiB (hits {11}, misses {12})",
                    Mib(host.ResidentBytes), host.SlotMemoryForTests().Length,
                    host.Evictions, host.AllocationRetries,
                    Mib(baselineWorkingSet), Mib(workingSet), Mib(peakWorkingSet),
                    Mib(privateBytes), Mib(managed),
                    cache.Count, Mib(cache.Bytes), cache.Hits, cache.Misses);

                foreach (ViewportSlotMemory slot in host.SlotMemoryForTests())
                {
                    _output.WriteLine(
                        "slot {0}: {1} {2}x{3} | source {4} MiB + GPU {5} MiB = {6} MiB",
                        slot.Role, slot.Mode, slot.DevelopedWidth, slot.DevelopedHeight,
                        Mib(slot.SourceBytes), Mib(slot.GpuBytes), Mib(slot.ResidentBytes));
                    rows.Add(string.Join(",",
                        "DSC00381.ARW", Quote(dxgi.AdapterName ?? adapter.Name),
                        adapter.Type.ToString(), adapter.Backend.ToString(),
                        F(Mib(dxgi.Budget)), F(Mib(dxgi.Used)),
                        F(Mib(Math.Max(0, dxgi.Budget - dxgi.Used))),
                        F(Mib(snapshot.SystemAvailableBytes)),
                        F(Mib(host.MemoryBudgetBytes)), host.MemoryBudgetSource,
                        F(Mib(host.SourceCacheForTests?.BudgetBytes ?? 0)),
                        F(Mib(host.ResidentBytes)),
                        cache.Count.ToString(CultureInfo.InvariantCulture),
                        F(Mib(cache.Bytes)),
                        cache.Hits.ToString(CultureInfo.InvariantCulture),
                        cache.Misses.ToString(CultureInfo.InvariantCulture),
                        slot.Role.ToString(), slot.Mode.ToString(),
                        slot.DevelopedWidth.ToString(CultureInfo.InvariantCulture),
                        slot.DevelopedHeight.ToString(CultureInfo.InvariantCulture),
                        F(Mib(slot.SourceBytes)), F(Mib(slot.GpuBytes)),
                        F(Mib(slot.ResidentBytes)),
                        F(Mib(baselineWorkingSet)), F(Mib(workingSet)),
                        F(Mib(peakWorkingSet)), F(Mib(privateBytes)), F(Mib(managed))));
                }
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                sampler.Join();
            }

            string csv = Path.Combine(root!, "TestResults", "stage4-memory.csv");
            Directory.CreateDirectory(Path.GetDirectoryName(csv)!);
            File.WriteAllLines(csv, rows);
            _output.WriteLine("CSV: {0}", csv);
        }
    }
}
