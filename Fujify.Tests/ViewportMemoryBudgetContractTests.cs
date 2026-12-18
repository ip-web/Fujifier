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

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4a independent contract tests: the shape of the dynamic budget
    /// (band, CPU share, shared pool, fallback order, no fixed cap) with fake
    /// snapshots only, so they run everywhere.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportMemoryBudgetContractTests
    {
        private const long Gib = 1024L * 1024 * 1024;

        private static ViewportMemorySnapshot Snapshot(
            long gpuBudget, long gpuUsed, long systemAvailable,
            string source = "fake", long gpuTotal = 0) =>
            new(gpuBudget, gpuUsed, systemAvailable, source, gpuTotal);

        private static long Compute(
            ViewportMemorySnapshot snapshot,
            GreyCardNative.GreyCardViewportAdapterType type) =>
            ViewportMemoryBudget.Compute(snapshot, type);

        private static GreyCardNative.GreyCardViewportAdapter Adapter(
            GreyCardNative.GreyCardViewportAdapterType type) =>
            new(true, "Contract GPU", GreyCardNative.GreyCardViewportBackend.Vulkan, type,
                16384, 2048, 1UL << 30, 8, 8, 65536,
                true, true, true, true, true, true);

        [Fact]
        public void TheSharesStayInTheDocumentedValues()
        {
            // The task's 85-90% band, the system share and the "half the adapter
            // is free when usage is unknown" assumption.
            Assert.InRange(ViewportMemoryBudget.GpuAvailableFraction, 0.85, 0.90);
            Assert.Equal(0.25, ViewportMemoryBudget.SystemAvailableFraction);
            Assert.Equal(0.5, ViewportMemoryBudget.UnknownUsageFraction);
        }

        [Fact]
        public void TheBudgetHasNoFixedUpperCap()
        {
            long small = Compute(Snapshot(8 * Gib, 0, 0), GreyCardNative.GreyCardViewportAdapterType.Discrete);
            long large = Compute(Snapshot(128 * Gib, 0, 0), GreyCardNative.GreyCardViewportAdapterType.Discrete);
            // Sixteen times the free adapter memory is sixteen times the budget:
            // nothing clamps it at the old 3 GiB constant.
            Assert.Equal(16 * small, large);
            Assert.True(
                large > ViewportMemoryBudget.Fallback(GreyCardNative.GreyCardViewportAdapterType.Discrete),
                "a large adapter is capped at the old fixed default");
        }

        [Fact]
        public void TheCpuShareIsAddedOnTopOfTheGpuShareForADiscreteAdapter()
        {
            var snapshot = Snapshot(8 * Gib, 1 * Gib, 16 * Gib);
            long gpu = (long)(7.0 * Gib * 0.875);
            long cpu = (long)(16.0 * Gib * 0.25);
            long budget = Compute(snapshot, GreyCardNative.GreyCardViewportAdapterType.Discrete);
            long cpuSide = ViewportMemoryBudget.ComputeCpuSide(
                snapshot, GreyCardNative.GreyCardViewportAdapterType.Discrete);

            Assert.Equal(gpu + cpu, budget);
            Assert.Equal(cpu, cpuSide);
            Assert.Equal(gpu, budget - cpuSide);
        }

        [Fact]
        public void TheIntegratedPoolIsTheSmallerKnownView()
        {
            // An adapter view much larger than the RAM the process may use:
            // the shared pool is the RAM.
            Assert.Equal(
                (long)(8.0 * Gib * 0.875),
                Compute(Snapshot(32 * Gib, 0, 8 * Gib), GreyCardNative.GreyCardViewportAdapterType.Integrated));
            // And the other way around.
            Assert.Equal(
                (long)(7.0 * Gib * 0.875),
                Compute(Snapshot(8 * Gib, 1 * Gib, 16 * Gib), GreyCardNative.GreyCardViewportAdapterType.Integrated));
            // The whole integrated budget is also its CPU side: one pool.
            var shared = Snapshot(32 * Gib, 0, 8 * Gib);
            Assert.Equal(
                Compute(shared, GreyCardNative.GreyCardViewportAdapterType.Integrated),
                ViewportMemoryBudget.ComputeCpuSide(
                    shared, GreyCardNative.GreyCardViewportAdapterType.Integrated));
        }

        [Fact]
        public void TheIntegratedPoolUsesWhicheverViewIsKnown()
        {
            Assert.Equal(
                (long)(8.0 * Gib * 0.875),
                Compute(Snapshot(8 * Gib, 0, 0), GreyCardNative.GreyCardViewportAdapterType.Integrated));
            Assert.Equal(
                (long)(8.0 * Gib * 0.875),
                Compute(Snapshot(0, 0, 8 * Gib), GreyCardNative.GreyCardViewportAdapterType.Integrated));
            Assert.Equal(
                0,
                Compute(ViewportMemorySnapshot.Unknown, GreyCardNative.GreyCardViewportAdapterType.Integrated));
        }

        [Fact]
        public void TheAdapterDescriptionIsOnlyTheSecondChoice()
        {
            // The live budget wins over the adapter's reported size.
            var live = Snapshot(8 * Gib, 1 * Gib, 0, "dxgi", gpuTotal: 12 * Gib);
            Assert.Equal(7 * Gib, ViewportMemoryBudget.GpuAvailable(live));

            // With no live budget, half of the adapter size (usage unknown).
            var descriptionOnly = Snapshot(0, 0, 0, "dxgi-desc", gpuTotal: 12 * Gib);
            Assert.True(descriptionOnly.HasGpuTotal);
            Assert.False(descriptionOnly.HasGpuBudget);
            Assert.Equal(6 * Gib, ViewportMemoryBudget.GpuAvailable(descriptionOnly));

            // Neither: nothing, so the caller falls to the old defaults.
            Assert.Equal(0, ViewportMemoryBudget.GpuAvailable(ViewportMemorySnapshot.Unknown));
        }

        [Fact]
        public void TheGpuAvailabilityIsClampedAndNeverNegative()
        {
            Assert.Equal(0, new ViewportMemorySnapshot(2 * Gib, 3 * Gib, 0, "x").GpuAvailableBytes);
            Assert.Equal(2 * Gib, new ViewportMemorySnapshot(2 * Gib, -1, 0, "x").GpuAvailableBytes);
            Assert.Equal(0, new ViewportMemorySnapshot(0, 4 * Gib, 0, "x").GpuAvailableBytes);
        }

        [Fact]
        public void AnUnclassifiedAdapterUsesTheDiscreteFormula()
        {
            var snapshot = Snapshot(8 * Gib, 1 * Gib, 16 * Gib);
            long discrete = Compute(snapshot, GreyCardNative.GreyCardViewportAdapterType.Discrete);
            Assert.Equal(discrete, Compute(snapshot, GreyCardNative.GreyCardViewportAdapterType.Other));
            Assert.Equal(discrete, Compute(snapshot, GreyCardNative.GreyCardViewportAdapterType.Virtual));
            Assert.Equal(discrete, Compute(snapshot, GreyCardNative.GreyCardViewportAdapterType.Cpu));
        }

        [Fact]
        public void TheFallbackDefaultsAreThePreStage4Constants()
        {
            Assert.Equal(
                1536L * 1024 * 1024,
                ViewportMemoryBudget.Fallback(GreyCardNative.GreyCardViewportAdapterType.Integrated));
            Assert.Equal(
                3L * 1024 * 1024 * 1024,
                ViewportMemoryBudget.Fallback(GreyCardNative.GreyCardViewportAdapterType.Discrete));
            Assert.Equal(
                ViewportMemoryBudget.Fallback(GreyCardNative.GreyCardViewportAdapterType.Discrete),
                ViewportMemoryBudget.Fallback(GreyCardNative.GreyCardViewportAdapterType.Other));
            Assert.Equal(
                0, Compute(ViewportMemorySnapshot.Unknown, GreyCardNative.GreyCardViewportAdapterType.Discrete));
            Assert.Equal(
                0, Compute(ViewportMemorySnapshot.Unknown, GreyCardNative.GreyCardViewportAdapterType.Integrated));
        }

        [Fact]
        public void TheMobileSourceCapsAreNotTouchedByTheDynamicBudget()
        {
            Assert.Equal(26_000_000UL, GreyCardViewportHost.IntegratedSourceCapPixels);
            Assert.Equal(80_000_000UL, GreyCardViewportHost.GeneralSourceCapPixels);
            // The caps only apply on the mobile platforms: a 60 MP source is
            // accepted on desktop whatever adapter type the budget uses.
            Assert.Null(GreyCardViewportHost.SourceLimitRejection(
                9504, 6336, Adapter(GreyCardNative.GreyCardViewportAdapterType.Integrated)));
            Assert.Null(GreyCardViewportHost.SourceLimitRejection(
                9504, 6336, Adapter(GreyCardNative.GreyCardViewportAdapterType.Discrete)));
        }

        [Fact]
        public void TheLinuxDrmReaderIgnoresCardsWithoutNumbers()
        {
            static string VramFile(string card, string name) =>
                System.IO.Path.Combine(System.IO.Path.Combine(card, "device"), name);
            var files = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [VramFile("/drm/card0", "mem_info_vram_total")] = "not a number\n",
                [VramFile("/drm/card1", "mem_info_vram_total")] = "2048\n",
                [VramFile("/drm/card1", "mem_info_vram_used")] = "512\n",
                [VramFile("/drm/card2", "mem_info_vram_total")] = "1024\n",
                [VramFile("/drm/card2", "mem_info_vram_used")] = "1024\n",
            };
            (long budget, long used) = LinuxDrmMemory.FromCards(
                new[] { "/drm/card0", "/drm/card1", "/drm/card2" },
                path => files.TryGetValue(path, out string? text)
                    ? text
                    : throw new System.IO.FileNotFoundException(path));

            // card0 has no numeric total; card2 is smaller than card1, so its
            // used bytes never replace card1's.
            Assert.Equal(2048, budget);
            Assert.Equal(512, used);
        }

        [Fact]
        public void TheLinuxDrmQueryIsEmptyWhenTheDriverRootIsMissing()
        {
            string missing = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"fujify-no-drm-{Guid.NewGuid():N}");
            Assert.Equal(
                (0L, 0L),
                LinuxDrmMemory.Query(missing, _ => throw new InvalidOperationException("must not read")));
        }
    }

    /// <summary>
    /// Stage 4a independent adapter-matching tests: exact name first, then the
    /// longest containment, then the adapter type, then the largest adapter.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportAdapterMatchingContractTests
    {
        private const long Gib = 1024L * 1024 * 1024;
        private const long Mib = 1024L * 1024;

        private static List<(string Name, ulong Luid, long Budget, long Used, long Dedicated)>
            Adapters(params (string Name, ulong Luid, long Budget, long Used, long Dedicated)[] adapters) =>
            new(adapters);

        private static int Choose(
            IReadOnlyList<(string Name, ulong Luid, long Budget, long Used, long Dedicated)> adapters,
            string? adapterName, GreyCardNative.GreyCardViewportAdapterType type) =>
            WindowsVideoMemory.ChooseAdapter(adapters, adapterName, type);

        [Fact]
        public void TheExactNameWinsOverALongerContainingName()
        {
            var adapters = Adapters(
                ("NVIDIA GeForce RTX 4080", 1, 100, 10, 8 * Gib),
                ("NVIDIA GeForce RTX 4080 Laptop GPU", 2, 200, 20, 12 * Gib));
            // Containment alone would prefer the longer second name.
            Assert.Equal(0, Choose(adapters, "NVIDIA GeForce RTX 4080",
                GreyCardNative.GreyCardViewportAdapterType.Discrete));
        }

        [Fact]
        public void TheLongestContainedNameWinsWhenNoNameIsExact()
        {
            var adapters = Adapters(
                ("Radeon RX 7900", 1, 100, 10, 16 * Gib),
                ("Radeon RX 7900 XTX", 2, 200, 20, 24 * Gib));
            Assert.Equal(1, Choose(adapters, "AMD Radeon RX 7900 XTX (RADV NAVI31)",
                GreyCardNative.GreyCardViewportAdapterType.Discrete));
        }

        [Fact]
        public void TheNameMatchIgnoresCaseAndSurroundingWhitespace()
        {
            var adapters = Adapters(
                ("Intel(R) UHD Graphics 630", 1, 100, 10, 128 * Mib),
                ("NVIDIA GeForce RTX 4060", 2, 200, 20, 8 * Gib));
            Assert.Equal(0, Choose(adapters, "  intel(r) uhd graphics 630 ",
                GreyCardNative.GreyCardViewportAdapterType.Integrated));
        }

        [Fact]
        public void TheAdapterTypeDecidesWhenNoNameMatches()
        {
            var adapters = Adapters(
                ("Intel(R) UHD Graphics", 1, 100, 10, 128 * Mib),
                ("NVIDIA GeForce RTX 4060", 2, 900, 100, 8 * Gib),
                ("Microsoft Basic Render Driver", 3, 50, 0, 0));
            Assert.Equal(1, Choose(adapters, "an unknown wgpu name",
                GreyCardNative.GreyCardViewportAdapterType.Discrete));
            Assert.Equal(0, Choose(adapters, "an unknown wgpu name",
                GreyCardNative.GreyCardViewportAdapterType.Integrated));
        }

        [Fact]
        public void TwoAdaptersOfTheRequestedTypeUseTheOneWithMoreDedicatedMemory()
        {
            var adapters = Adapters(
                ("Small Discrete GPU", 1, 100, 10, 4 * Gib),
                ("Big Discrete GPU", 2, 200, 20, 12 * Gib));
            Assert.Equal(1, Choose(adapters, null,
                GreyCardNative.GreyCardViewportAdapterType.Discrete));
        }

        [Fact]
        public void WithoutANameOrAUsableTypeTheLargestDedicatedAdapterIsUsed()
        {
            var adapters = Adapters(
                ("Integrated GPU", 1, 100, 10, 128 * Mib),
                ("Discrete GPU", 2, 200, 20, 8 * Gib));
            Assert.Equal(1, Choose(adapters, null,
                GreyCardNative.GreyCardViewportAdapterType.Other));
            // Virtual is neither integrated nor discrete: same last resort.
            Assert.Equal(1, Choose(adapters, string.Empty,
                GreyCardNative.GreyCardViewportAdapterType.Virtual));
        }

        [Fact]
        public void ASingleAdapterIsUsedWhateverTheNameAndType()
        {
            var adapters = Adapters(("Only GPU", 1, 100, 10, 4 * Gib));
            Assert.Equal(0, Choose(adapters, "something else",
                GreyCardNative.GreyCardViewportAdapterType.Other));
        }
    }
}
