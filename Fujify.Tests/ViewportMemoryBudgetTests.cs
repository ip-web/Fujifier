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
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4a: the dynamic viewport budget maths and the adapter matching,
    /// with fake memory numbers, plus a smoke test of the real probe on this
    /// machine (the numbers are printed, not asserted).
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportMemoryBudgetTests
    {
        private const long Gib = 1024L * 1024 * 1024;
        private readonly ITestOutputHelper _output;

        public ViewportMemoryBudgetTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static ViewportMemorySnapshot Snapshot(
            long gpuBudget, long gpuUsed, long systemAvailable, string source = "fake") =>
            new(gpuBudget, gpuUsed, systemAvailable, source);

        [Fact]
        public void TheDiscreteBudgetIsTheGpuSharePlusTheCpuShare()
        {
            long budget = ViewportMemoryBudget.Compute(
                Snapshot(8 * Gib, 1 * Gib, 16 * Gib),
                GreyCardNative.GreyCardViewportAdapterType.Discrete);

            // 87.5% of the 7 GiB the adapter has free, plus 25% of the 16 GiB
            // system RAM for the developed sources.
            long expected = (long)(7.0 * Gib * 0.875 + 16.0 * Gib * 0.25);
            Assert.Equal(expected, budget);
            Assert.Equal(
                (long)(16.0 * Gib * 0.25),
                ViewportMemoryBudget.ComputeCpuSide(
                    Snapshot(8 * Gib, 1 * Gib, 16 * Gib),
                    GreyCardNative.GreyCardViewportAdapterType.Discrete));
        }

        [Fact]
        public void TheIntegratedBudgetUsesTheSharedPoolOnce()
        {
            long budget = ViewportMemoryBudget.Compute(
                Snapshot(8 * Gib, 1 * Gib, 16 * Gib),
                GreyCardNative.GreyCardViewportAdapterType.Integrated);

            // GPU and CPU share RAM: the smaller of the two views of the pool,
            // counted once.
            Assert.Equal((long)(7.0 * Gib * 0.875), budget);
            Assert.Equal(
                budget,
                ViewportMemoryBudget.ComputeCpuSide(
                    Snapshot(8 * Gib, 1 * Gib, 16 * Gib),
                    GreyCardNative.GreyCardViewportAdapterType.Integrated));
        }

        [Fact]
        public void AnAlreadyOverCommittedAdapterStillLeavesTheCpuShare()
        {
            // CurrentUsage above Budget clamps the GPU part to zero instead of
            // going negative.
            long budget = ViewportMemoryBudget.Compute(
                Snapshot(2 * Gib, 3 * Gib, 8 * Gib),
                GreyCardNative.GreyCardViewportAdapterType.Discrete);
            Assert.Equal((long)(8.0 * Gib * 0.25), budget);
            Assert.Equal(0, new ViewportMemorySnapshot(2 * Gib, 3 * Gib, 0, "x").GpuAvailableBytes);
        }

        [Fact]
        public void AnUnknownGpuFallsBackToTheSystemPartOnly()
        {
            long budget = ViewportMemoryBudget.Compute(
                Snapshot(0, 0, 12 * Gib),
                GreyCardNative.GreyCardViewportAdapterType.Discrete);
            Assert.Equal((long)(12.0 * Gib * 0.25), budget);
        }

        [Fact]
        public void TheAdapterSizeIsUsedWhenTheLiveBudgetIsNotReported()
        {
            // Some drivers answer QueryVideoMemoryInfo with zeros for a
            // process without DXGI allocations; the adapter's own size is
            // then the only GPU number, taken at half (usage unknown).
            var snapshot = new ViewportMemorySnapshot(
                0, 0, 16 * Gib, "dxgi-desc", GpuTotalBytes: 12 * Gib);
            long budget = ViewportMemoryBudget.Compute(
                snapshot, GreyCardNative.GreyCardViewportAdapterType.Discrete);
            Assert.Equal(
                (long)(12.0 * Gib * 0.5 * 0.875 + 16.0 * Gib * 0.25), budget);
            // A live budget always wins over the adapter size.
            var live = snapshot with { GpuBudgetBytes = 8 * Gib, GpuUsedBytes = 1 * Gib };
            Assert.Equal(7 * Gib, ViewportMemoryBudget.GpuAvailable(live));
        }

        [Fact]
        public void NothingKnownComputesNoDynamicBudget()
        {
            Assert.Equal(
                0,
                ViewportMemoryBudget.Compute(
                    ViewportMemorySnapshot.Unknown,
                    GreyCardNative.GreyCardViewportAdapterType.Discrete));
            // The host then keeps the pre-Stage-4 defaults as the last resort.
            Assert.Equal(
                3 * Gib, ViewportMemoryBudget.Fallback(
                    GreyCardNative.GreyCardViewportAdapterType.Discrete));
            Assert.Equal(
                1536L * 1024 * 1024, ViewportMemoryBudget.Fallback(
                    GreyCardNative.GreyCardViewportAdapterType.Integrated));
        }

        [Fact]
        public void TheAdapterWithTheExactNameWins()
        {
            var adapters = new List<(string Name, ulong Luid, long Budget, long Used, long Dedicated)>
            {
                ("Intel(R) UHD Graphics 630", 1, 100, 10, 128L * 1024 * 1024),
                ("NVIDIA GeForce RTX 4080 Laptop GPU", 2, 900, 100, 12 * Gib),
            };
            Assert.Equal(
                1,
                WindowsVideoMemory.ChooseAdapter(
                    adapters, "NVIDIA GeForce RTX 4080 Laptop GPU",
                    GreyCardNative.GreyCardViewportAdapterType.Discrete));
        }

        [Fact]
        public void APartialNameStillMatchesByContainment()
        {
            var adapters = new List<(string Name, ulong Luid, long Budget, long Used, long Dedicated)>
            {
                ("AMD Radeon RX 6800 XT", 1, 100, 10, 16 * Gib),
                ("Microsoft Basic Render Driver", 2, 50, 0, 0),
            };
            Assert.Equal(
                0,
                WindowsVideoMemory.ChooseAdapter(
                    adapters, "AMD Radeon RX 6800 XT (RADV NAVI21)",
                    GreyCardNative.GreyCardViewportAdapterType.Discrete));
        }

        [Fact]
        public void TheAdapterTypeBreaksATieWhenTheNameDoesNotMatch()
        {
            var adapters = new List<(string Name, ulong Luid, long Budget, long Used, long Dedicated)>
            {
                ("Intel(R) Iris Xe Graphics", 1, 100, 10, 128L * 1024 * 1024),
                ("NVIDIA GeForce RTX 4050 Laptop GPU", 2, 900, 100, 6 * Gib),
            };
            Assert.Equal(
                0,
                WindowsVideoMemory.ChooseAdapter(
                    adapters, "an unknown wgpu name",
                    GreyCardNative.GreyCardViewportAdapterType.Integrated));
            Assert.Equal(
                1,
                WindowsVideoMemory.ChooseAdapter(
                    adapters, "an unknown wgpu name",
                    GreyCardNative.GreyCardViewportAdapterType.Discrete));
        }

        [Fact]
        public void AContainmentMatchThatAgreesWithTheTypeBeatsALongerOne()
        {
            // Both names contain the reported one. The longer adapter is
            // integrated, the shorter is discrete: the type must decide.
            var adapters = new List<(string Name, ulong Luid, long Budget, long Used, long Dedicated)>
            {
                ("Vendor Graphics A", 1, 100, 10, 8 * Gib),
                ("Vendor Graphics Integrated", 2, 100, 10, 128L * 1024 * 1024),
            };
            Assert.Equal(
                0,
                WindowsVideoMemory.ChooseAdapter(
                    adapters, "Vendor Graphics",
                    GreyCardNative.GreyCardViewportAdapterType.Discrete));
            Assert.Equal(
                1,
                WindowsVideoMemory.ChooseAdapter(
                    adapters, "Vendor Graphics",
                    GreyCardNative.GreyCardViewportAdapterType.Integrated));
            // An unclassified adapter keeps the longest-name rule.
            Assert.Equal(
                1,
                WindowsVideoMemory.ChooseAdapter(
                    adapters, "Vendor Graphics",
                    GreyCardNative.GreyCardViewportAdapterType.Other));
        }

        [Fact]
        public void OneAdapterIsUsedWhateverTheName()
        {
            var adapters = new List<(string Name, ulong Luid, long Budget, long Used, long Dedicated)>
            {
                ("Only GPU", 1, 100, 10, 4 * Gib),
            };
            Assert.Equal(
                0,
                WindowsVideoMemory.ChooseAdapter(
                    adapters, "something else",
                    GreyCardNative.GreyCardViewportAdapterType.Other));
        }

        [Fact]
        public void TheLinuxDrmReaderTakesTheLargestCard()
        {
            static string VramFile(string card, string name) =>
                System.IO.Path.Combine(System.IO.Path.Combine(card, "device"), name);
            var files = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [VramFile("/drm/card0", "mem_info_vram_total")] = "1073741824\n",
                [VramFile("/drm/card0", "mem_info_vram_used")] = "268435456\n",
                [VramFile("/drm/card1", "mem_info_vram_total")] = "8589934592\n",
                [VramFile("/drm/card1", "mem_info_vram_used")] = "1073741824\n",
            };
            (long budget, long used) = LinuxDrmMemory.FromCards(
                new[] { "/drm/card0", "/drm/card1" },
                path => files.TryGetValue(path, out string? text)
                    ? text
                    : throw new System.IO.FileNotFoundException(path));
            Assert.Equal(8 * Gib, budget);
            Assert.Equal(1 * Gib, used);
        }

        [Fact]
        public void TheRealProbeAnswersOnThisMachine()
        {
            var probe = new ViewportMemoryProbe();
            ViewportMemorySnapshot snapshot = probe.Query(
                "NVIDIA GeForce RTX 4080 Laptop GPU",
                GreyCardNative.GreyCardViewportBackend.Vulkan,
                GreyCardNative.GreyCardViewportAdapterType.Discrete);
            _output.WriteLine(snapshot.Describe());
            if (OperatingSystem.IsWindows())
            {
                // DXGI exists on every supported Windows; a machine with only
                // a software adapter reports no GPU budget and the system
                // number is still there, so only the latter is required.
                Assert.True(snapshot.SystemAvailableBytes > 0);
                if (snapshot.HasGpuBudget)
                {
                    Assert.True(snapshot.GpuBudgetBytes >= snapshot.GpuUsedBytes);
                }
            }
        }
    }
}
