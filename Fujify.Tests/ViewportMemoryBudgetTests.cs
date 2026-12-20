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
        public void TheMobileSharedPoolIsHalfTheIntegratedBudget()
        {
            var snapshot = Snapshot(8 * Gib, 1 * Gib, 16 * Gib);
            Assert.Equal(0.5, ViewportMemoryBudget.MobileSharedPoolFraction);
            // CPU and GPU share one pool on a phone: half of the smaller view.
            long mobile = ViewportMemoryBudget.Compute(
                snapshot, GreyCardNative.GreyCardViewportAdapterType.Integrated,
                mobile: true);
            Assert.Equal((long)(7.0 * Gib * 0.5), mobile);
            // One known view is still the pool.
            Assert.Equal(
                (long)(8.0 * Gib * 0.5),
                ViewportMemoryBudget.Compute(
                    Snapshot(0, 0, 8 * Gib),
                    GreyCardNative.GreyCardViewportAdapterType.Integrated,
                    mobile: true));
            // The whole shared budget is the CPU side too.
            Assert.Equal(
                mobile,
                ViewportMemoryBudget.ComputeCpuSide(
                    snapshot, GreyCardNative.GreyCardViewportAdapterType.Integrated,
                    mobile: true));
        }

        [Fact]
        public void TheMobileDiscreteBudgetHalvesOnlyTheGpuShare()
        {
            var snapshot = Snapshot(8 * Gib, 1 * Gib, 16 * Gib);
            long mobile = ViewportMemoryBudget.Compute(
                snapshot, GreyCardNative.GreyCardViewportAdapterType.Discrete,
                mobile: true);
            Assert.Equal((long)(7.0 * Gib * 0.5 + 16.0 * Gib * 0.25), mobile);
            // The CPU-side source cache keeps the desktop share: it holds the
            // developed sources, not the adapter's memory.
            Assert.Equal(
                (long)(16.0 * Gib * 0.25),
                ViewportMemoryBudget.ComputeCpuSide(
                    snapshot, GreyCardNative.GreyCardViewportAdapterType.Discrete,
                    mobile: true));
        }

        [Fact]
        public void TheDesktopBudgetIsByteIdenticalWithoutTheMobileFlag()
        {
            var snapshot = Snapshot(8 * Gib, 1 * Gib, 16 * Gib);
            foreach (GreyCardNative.GreyCardViewportAdapterType type in new[]
                     {
                         GreyCardNative.GreyCardViewportAdapterType.Integrated,
                         GreyCardNative.GreyCardViewportAdapterType.Discrete
                     })
            {
                Assert.Equal(
                    ViewportMemoryBudget.Compute(snapshot, type),
                    ViewportMemoryBudget.Compute(snapshot, type, mobile: false));
                Assert.Equal(
                    ViewportMemoryBudget.ComputeCpuSide(snapshot, type),
                    ViewportMemoryBudget.ComputeCpuSide(snapshot, type, mobile: false));
            }
            // The exact Stage 4 numbers are unchanged.
            Assert.Equal(
                (long)(7.0 * Gib * 0.875 + 16.0 * Gib * 0.25),
                ViewportMemoryBudget.Compute(
                    snapshot, GreyCardNative.GreyCardViewportAdapterType.Discrete));
            Assert.Equal(
                (long)(7.0 * Gib * 0.875),
                ViewportMemoryBudget.Compute(
                    snapshot, GreyCardNative.GreyCardViewportAdapterType.Integrated));
        }

        [Fact]
        public void TheMobileBudgetUsesTheSameFallbackWhenNothingIsKnown()
        {
            Assert.Equal(
                0,
                ViewportMemoryBudget.Compute(
                    ViewportMemorySnapshot.Unknown,
                    GreyCardNative.GreyCardViewportAdapterType.Integrated, mobile: true));
            Assert.Equal(
                0,
                ViewportMemoryBudget.Compute(
                    ViewportMemorySnapshot.Unknown,
                    GreyCardNative.GreyCardViewportAdapterType.Discrete, mobile: true));
            Assert.Equal(
                1536L * 1024 * 1024,
                ViewportMemoryBudget.Fallback(
                    GreyCardNative.GreyCardViewportAdapterType.Integrated));
            Assert.Equal(
                3 * Gib,
                ViewportMemoryBudget.Fallback(
                    GreyCardNative.GreyCardViewportAdapterType.Discrete));
        }

        [Fact]
        public void ParseMemAvailableShouldReadTheKernelKilobytes()
        {
            string memInfo = string.Join("\n", new[]
            {
                "MemTotal:       12288000 kB",
                "MemFree:          512000 kB",
                "MemAvailable:    6144000 kB",
                "Buffers:          128000 kB",
                "Cached:          3000000 kB",
                "SwapCached:            0 kB",
                "Active:          5000000 kB",
                "Inactive:        4000000 kB",
                "SwapTotal:       2097152 kB",
                "SwapFree:        2097152 kB",
            });
            // kB is 1024 bytes, and the other lines are ignored.
            Assert.Equal(6144000L * 1024, AndroidMemory.ParseMemAvailable(memInfo));
            Assert.Equal("/proc/meminfo", AndroidMemory.MemInfoPath);
        }

        [Fact]
        public void ParseMemAvailableShouldAnswerZeroWhenTheLineIsMissing()
        {
            Assert.Equal(0, AndroidMemory.ParseMemAvailable(
                "MemTotal: 1024 kB\nMemFree: 512 kB\n"));
            Assert.Equal(0, AndroidMemory.ParseMemAvailable(null));
            Assert.Equal(0, AndroidMemory.ParseMemAvailable(string.Empty));
        }

        [Theory]
        [InlineData("MemAvailable:\n")]
        [InlineData("MemAvailable: not-a-number kB\n")]
        [InlineData("MemAvailable: -1024 kB\n")]
        [InlineData("MemAvailable: 0 kB\n")]
        public void ParseMemAvailableShouldRejectMalformedOrNonPositiveValues(string memInfo)
        {
            Assert.Equal(0, AndroidMemory.ParseMemAvailable(memInfo));
        }

        [Theory]
        [InlineData("MemAvailable: 9223372036854775807 kB\n")]  // long.MaxValue kB
        [InlineData("MemAvailable: 9007199254740992 kB\n")]     // one past long.MaxValue / 1024
        [InlineData("MemAvailable: 99999999999999999999 kB\n")] // does not parse
        public void ParseMemAvailableShouldNotWrapAHugeValueToAPositiveByteCount(
            string memInfo)
        {
            Assert.Equal(0, AndroidMemory.ParseMemAvailable(memInfo));
        }

        [Fact]
        public void ParseMemAvailableShouldKeepTheLargestNonOverflowingValue()
        {
            // long.MaxValue / 1024 kB still fits in a long of bytes.
            Assert.Equal(
                (long.MaxValue / 1024) * 1024,
                AndroidMemory.ParseMemAvailable("MemAvailable: 9007199254740991 kB\n"));
        }

        [Fact]
        public void ParseMemAvailableShouldTolerateAMissingUnitAndCarriageReturns()
        {
            Assert.Equal(
                2048L * 1024,
                AndroidMemory.ParseMemAvailable("MemAvailable: 2048\r\n"));
        }

        [Fact]
        public void AvailableBytesShouldReadThroughTheDelegateAndSwallowIoErrors()
        {
            Assert.Equal(
                4096L * 1024,
                AndroidMemory.AvailableBytes(path =>
                {
                    Assert.Equal("/proc/meminfo", path);
                    return "MemAvailable: 4096 kB\n";
                }));
            Assert.Equal(
                0,
                AndroidMemory.AvailableBytes(
                    _ => throw new System.IO.IOException("denied")));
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
