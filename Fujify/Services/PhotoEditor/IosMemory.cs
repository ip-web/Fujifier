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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The iOS process-available memory source:
    /// <c>os_proc_available_memory()</c> from the system C library
    /// (<c>&lt;os/proc.h&gt;</c>). It reports the bytes the process may still
    /// allocate before jetsam kills it: the headroom under the process's
    /// active-limit, not the device's total RAM and not the free RAM of
    /// other apps. It answers 0 in an app extension (extensions have no
    /// jetsam limit of their own), which the caller treats as unknown and
    /// falls back to <see cref="GC.GetGCMemoryInfo"/> through
    /// <see cref="ViewportMemoryProbe.SystemAvailableBytes"/>.
    ///
    /// It is the only honest iOS pool figure this core can read: Metal's
    /// heap size needs Metal bindings the core does not carry, and the
    /// adapter's reported limits are per allocation. The symbol and the
    /// library name below are UNVERIFIED on a device: the P/Invoke is
    /// declared for <c>libSystem.B.dylib</c> (where <c>&lt;os/proc.h&gt;</c>
    /// is exported) but no run in this repo has loaded it on iOS hardware
    /// yet. The proof is the viewport host log line "viewport memory
    /// budget ... from os-proc-available" in
    /// <see cref="GreyCardViewportHost"/> during an editor session with a
    /// RAW open, or a device log showing the <c>os-proc-available</c>
    /// source; the iOS native self-test does not call this code.
    /// </summary>
    internal static class IosMemory
    {
        /// <summary>The system C library every iOS process already links.
        /// UNVERIFIED on device (see the type comment).</summary>
        internal const string LibraryName = "libSystem.B.dylib";

        internal const string EntryPoint = "os_proc_available_memory";

        [DllImport(
            LibraryName, EntryPoint = EntryPoint,
            CallingConvention = CallingConvention.Cdecl)]
        private static extern UIntPtr os_proc_available_memory();

        /// <summary>The process's remaining headroom before jetsam, or 0
        /// outside iOS and on any failure (a missing library or symbol, a
        /// marshaling error): the caller keeps its GC fallback. The native
        /// query runs at most once per call.</summary>
        internal static long AvailableBytes()
        {
            if (!OperatingSystem.IsIOS()) return 0;
            return AvailableBytes(() => os_proc_available_memory());
        }

        /// <summary>The pure part of <see cref="AvailableBytes()"/>:
        /// clamps the native answer and turns any failure into 0. A test on
        /// Windows passes its own delegate, so the P/Invoke is never
        /// touched.</summary>
        internal static long AvailableBytes(Func<UIntPtr> query)
        {
            if (query == null) return 0;
            try
            {
                return Clamp(query());
            }
            catch (Exception ex)
            {
                // DllNotFoundException / EntryPointNotFoundException when
                // the platform lacks the symbol, or any other native
                // failure: unknown is 0, never a throw into the viewport.
                Debug.WriteLine($"[IosMemory] {EntryPoint} failed: {ex.Message}");
                return 0;
            }
        }

        /// <summary>The iOS memory snapshot from the two figures: the
        /// process's own headroom wins when the native query answered, and
        /// the GC figure is the fallback (source <c>system</c>) when it did
        /// not. Pure, so a Windows test pins both sources;
        /// <see cref="ViewportMemoryProbe.Query"/> passes the queried
        /// values.</summary>
        internal static ViewportMemorySnapshot Snapshot(
            long processAvailable, long systemAvailable) =>
            processAvailable > 0
                ? new ViewportMemorySnapshot(
                    0, 0, processAvailable, "os-proc-available")
                : new ViewportMemorySnapshot(0, 0, systemAvailable, "system");

        /// <summary>A native byte count as a non-negative long: 0
        /// (unknown) when it is 0 or does not fit, since a size past
        /// <see cref="long.MaxValue"/> cannot be a real process headroom and
        /// must not become a negative budget.</summary>
        internal static long Clamp(UIntPtr available)
        {
            ulong value = available;
            return value == 0 || value > long.MaxValue ? 0 : (long)value;
        }
    }
}
