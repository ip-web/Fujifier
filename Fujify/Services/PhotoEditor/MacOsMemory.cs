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
    /// <c>HOST_VM_INFO64</c>. Available memory is the free, inactive and
    /// speculative page count times the page size: the same "what can a new
    /// allocation take" view the Android source reads from <c>MemAvailable</c>,
    /// and the right one for the shared CPU/GPU pool of an integrated (Metal)
    /// adapter.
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
        private const uint VmStatistics64Count = 38;
        private const int KernSuccess = 0;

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
                ulong physical = SysctlUInt64("hw.memsize");
                if (pageSize == 0 || physical == 0) return 0;

                var statistics = default(VmStatistics64);
                uint count = VmStatistics64Count;
                int result = host_statistics64(
                    _hostPort.Value, HostVmInfo64, ref statistics, ref count);
                // A count other than the one asked for means the kernel's
                // struct does not match this layout: the tail fields would be
                // uninitialized, so answer nothing instead of guessing.
                if (result != KernSuccess || count != VmStatistics64Count) return 0;

                long available = AvailableBytes(
                    pageSize, statistics.FreeCount, statistics.InactiveCount,
                    statistics.SpeculativeCount);
                // hw.memsize is the physical total: a page count can never
                // describe more memory than the machine has.
                if (physical <= long.MaxValue && (ulong)available > physical)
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

        /// <summary>The pure part: free, inactive and speculative pages are
        /// what a new allocation can claim, so their byte total is the
        /// available memory. Saturates at <see cref="long.MaxValue"/> instead
        /// of overflowing on absurd inputs.</summary>
        internal static long AvailableBytes(
            ulong pageSize, uint free, uint inactive, uint speculative)
        {
            ulong pages = (ulong)free + inactive + speculative;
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
        // field order and types are the ABI, so do not reorder them.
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
        }

        [DllImport(LibraryName)]
        private static extern int sysctlbyname(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            ref ulong oldp, ref nuint oldlenp, IntPtr newp, nuint newlen);

        [DllImport(LibraryName)]
        private static extern uint mach_host_self();

        [DllImport(LibraryName)]
        private static extern int host_statistics64(
            uint host, int flavor, ref VmStatistics64 info, ref uint infoCount);
    }
}
