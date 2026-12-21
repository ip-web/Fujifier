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
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The macOS available-memory source: libSystem's <c>sysctlbyname</c>
    /// (page size and physical RAM) plus <c>host_statistics64</c> with
    /// <c>HOST_VM_INFO64</c>. Available memory is the free and inactive page
    /// count times the page size (the kernel's <c>free_count</c> already
    /// includes speculative pages): the same "what can a new allocation take"
    /// view the Android source reads from <c>MemAvailable</c>, and the right
    /// one for the shared CPU/GPU pool of an integrated (Metal) adapter.
    ///
    /// Every native call is best effort: a failed sysctl, a refused Mach
    /// call, an unexpected struct size or a zero answer returns 0 and the
    /// caller keeps its <see cref="GC.GetGCMemoryInfo"/> fallback. The
    /// marshaling only runs behind <see cref="OperatingSystem.IsMacOS"/>;
    /// the arithmetic is a separate pure helper so it is testable on any OS.
    /// </summary>
    internal static class MacOsMemory
    {
        private const string LibraryName = "libSystem.B.dylib";
        private const int HostVmInfo64 = 4;
        // HOST_VM_INFO64_REV2_COUNT: sizeof(vm_statistics64_data_t) in
        // integer_t units on current XNU (40). REV1 (the struct before
        // swapped_count) is offsetof(swapped_count)/4 = 38, and REV0 stops
        // before decompressions at 24. The caller always offers the rev2
        // capacity; the kernel fills only what fits and reports the revision
        // it wrote.
        internal const uint VmStatistics64Count = 40;
        internal const uint VmStatistics64Rev1Count = 38;
        private const int KernSuccess = 0;

        /// <summary>For the tests: the managed struct must be exactly the
        /// rev2 size the kernel writes (40 integer_t = 160 bytes).</summary>
        internal static int NativeStructSize => Marshal.SizeOf<VmStatistics64>();

        // mach_host_self returns a send right to the host port. The port is
        // valid for the process lifetime, so it is taken once and kept; Lazy
        // also keeps the native call from running on a non-Apple OS, where
        // only the pure helper is used.
        private static readonly Lazy<uint> _hostPort = new(mach_host_self);

        /// <summary>The macOS answer in bytes, or 0 when a call failed or
        /// the kernel reported nothing.</summary>
        [SupportedOSPlatform("macos")]
        internal static long AvailableBytes()
        {
            try
            {
                ulong pageSize = SysctlUInt64("hw.pagesize");
                if (pageSize == 0) return 0;

                var statistics = default(VmStatistics64);
                uint count = VmStatistics64Count;
                int result = host_statistics64(
                    _hostPort.Value, HostVmInfo64, ref statistics, ref count);
                // An older kernel stops at rev1 (38) and the current one
                // writes rev2 (40); both only fill fields this struct models.
                // Any other count is a layout this code does not describe, so
                // answer nothing instead of reading a field at the wrong
                // offset.
                if (result != KernSuccess ||
                    (count != VmStatistics64Rev1Count && count != VmStatistics64Count))
                {
                    return 0;
                }

                long available = AvailableBytes(
                    pageSize, statistics.FreeCount, statistics.InactiveCount);
                if (available <= 0) return 0;

                // hw.memsize is the physical total: a page count can never
                // describe more memory than the machine has. It only clamps,
                // so a failed query must not discard a valid page answer.
                ulong physical = SysctlUInt64("hw.memsize");
                if (physical > 0 && physical <= long.MaxValue &&
                    (ulong)available > physical)
                {
                    return (long)physical;
                }
                return available;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MacOsMemory] host statistics failed: {ex.Message}");
                return 0;
            }
        }

        /// <summary>The pure part: free and inactive pages are what a new
        /// allocation can claim, so their byte total is the available
        /// memory. Speculative pages are not added: <c>vm_stats</c> already
        /// folded them into <c>free_count</c>. Saturates at
        /// <see cref="long.MaxValue"/> instead of overflowing on absurd
        /// inputs.</summary>
        internal static long AvailableBytes(
            ulong pageSize, uint free, uint inactive)
        {
            ulong pages = (ulong)free + inactive;
            if (pageSize == 0 || pages == 0) return 0;
            if (pages > (ulong)long.MaxValue / pageSize) return long.MaxValue;
            return (long)(pages * pageSize);
        }

        /// <summary>One sysctl as an unsigned integer. The kernel writes 4
        /// bytes for some names (hw.pagesize is an int) and 8 for others
        /// (hw.memsize is a uint64); the value starts at 0 and a little-endian
        /// write leaves the upper bytes zero, so both sizes read correctly.
        /// Any other returned size is refused.</summary>
        [SupportedOSPlatform("macos")]
        private static ulong SysctlUInt64(string name)
        {
            ulong value = 0;
            nuint size = sizeof(ulong);
            int result = sysctlbyname(name, ref value, ref size, IntPtr.Zero, 0);
            if (result != 0) return 0;
            if (size != sizeof(uint) && size != sizeof(ulong)) return 0;
            return value;
        }

        // Mirrors vm_statistics64_data_t from <mach/vm_statistics.h>; the
        // field order and types are the ABI, so do not reorder them. Rev2
        // appends swapped_count to the rev1 struct; a rev1 kernel writes
        // every field before it and reports 38.
        [StructLayout(LayoutKind.Sequential)]
        private struct VmStatistics64
        {
            public uint FreeCount;
            public uint ActiveCount;
            public uint InactiveCount;
            public uint WireCount;
            public ulong ZeroFillCount;
            public ulong Reactivations;
            public ulong Pageins;
            public ulong Pageouts;
            public ulong Faults;
            public ulong CowFaults;
            public ulong Lookups;
            public ulong Hits;
            public ulong Purges;
            public uint PurgeableCount;
            public uint SpeculativeCount;
            public ulong Decompressions;
            public ulong Compressions;
            public ulong Swapins;
            public ulong Swapouts;
            public uint CompressorPageCount;
            public uint ThrottledCount;
            public uint ExternalPageCount;
            public uint InternalPageCount;
            public ulong TotalUncompressedPagesInCompressor;
            public ulong SwappedCount;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sysctlbyname(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            ref ulong oldp, ref nuint oldlenp, IntPtr newp, nuint newlen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint mach_host_self();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int host_statistics64(
            uint host, int flavor, ref VmStatistics64 info, ref uint infoCount);
    }
}
