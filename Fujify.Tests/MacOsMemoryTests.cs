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
using System.Reflection;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The pure arithmetic and the XNU ABI constants behind the macOS
    /// host-memory source. The native sysctl/host_statistics64 path is
    /// macOS-only and is never called here, so these tests run on every OS,
    /// Windows included.
    /// </summary>
    [Trait("Category", "Fast")]
    public class MacOsMemoryTests
    {
        [Fact]
        public void AvailableBytes_ShouldCountFreeAndInactivePages()
        {
            // Apple Silicon uses 16 KiB pages: 1000 free + 500 inactive.
            Assert.Equal(
                1500L * 16384,
                MacOsMemory.AvailableBytes(16384, 1000, 500));
            // Intel Macs use 4 KiB pages.
            Assert.Equal(
                (4096L + 2048L) * 4096,
                MacOsMemory.AvailableBytes(4096, 4096, 2048));
            // One page of each kind is the plain sum.
            Assert.Equal(
                2L * 16384,
                MacOsMemory.AvailableBytes(16384, 1, 1));
        }

        [Fact]
        public void AvailableBytes_ShouldCountSpeculativePagesOnlyThroughFree()
        {
            // XNU's vm_stats folds speculative pages into free_count (the
            // xnu header says so explicitly), so the helper takes free and
            // inactive only: a speculative page arrives inside free and is
            // counted once, never added a second time.
            Assert.Equal(100L * 16384, MacOsMemory.AvailableBytes(16384, 100, 0));
            // There is no speculative parameter to pass it to.
            Assert.Null(typeof(MacOsMemory).GetMethod(
                "AvailableBytes",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                new[] { typeof(ulong), typeof(uint), typeof(uint), typeof(uint) },
                null));
        }

        [Fact]
        public void AvailableBytes_ShouldAnswerZeroWithoutAPageSizeOrPages()
        {
            // A missing page size cannot be multiplied, whatever the pages.
            Assert.Equal(
                0,
                MacOsMemory.AvailableBytes(0, uint.MaxValue, uint.MaxValue));
            Assert.Equal(0, MacOsMemory.AvailableBytes(16384, 0, 0));
            Assert.Equal(0, MacOsMemory.AvailableBytes(0, 0, 0));
        }

        [Fact]
        public void AvailableBytes_ShouldSaturateAtLongMaxValueInsteadOfOverflowing()
        {
            // A page size past long.MaxValue cannot be multiplied by any page.
            Assert.Equal(
                long.MaxValue,
                MacOsMemory.AvailableBytes(ulong.MaxValue, 1, 0));
            // Two uint.MaxValue page counts on a 1 TiB page size overflow.
            Assert.Equal(
                long.MaxValue,
                MacOsMemory.AvailableBytes(1UL << 40, uint.MaxValue, uint.MaxValue));

            // Exactly at the boundary the product still fits in a long...
            const ulong pageSize = 1UL << 31;
            long boundary = MacOsMemory.AvailableBytes(pageSize, uint.MaxValue, 0);
            Assert.Equal((long)((ulong)uint.MaxValue * pageSize), boundary);
            Assert.True(boundary < long.MaxValue);
            // ...one page more saturates.
            Assert.Equal(
                long.MaxValue,
                MacOsMemory.AvailableBytes(pageSize, uint.MaxValue, 1));
        }

        [Fact]
        public void TheHostStatisticsAbi_ShouldBeXnuRev2()
        {
            // HOST_VM_INFO64_REV2_COUNT is sizeof(vm_statistics64_data_t)
            // in integer_t units.
            Assert.Equal(40u, MacOsMemory.VmStatistics64Count);
            // Rev1 stops before swapped_count: offsetof(swapped_count) / 4.
            Assert.Equal(38u, MacOsMemory.VmStatistics64Rev1Count);
            // The managed struct is exactly the rev2 size the kernel writes.
            Assert.Equal(
                (int)MacOsMemory.VmStatistics64Count * 4,
                MacOsMemory.NativeStructSize);
            Assert.Equal(160, MacOsMemory.NativeStructSize);
        }
    }
}
