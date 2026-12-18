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
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static Fujify.Services.PhotoEditor.GreyCardNative;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Stage 4a: the Windows adapter memory query. DXGI's
    /// <c>IDXGIAdapter3::QueryVideoMemoryInfo</c> reports this process's
    /// budget and current usage for a memory segment; the adapter is
    /// matched to the one the viewport reports by description (the FFI
    /// exposes the wgpu adapter name, backend and type, not a LUID), with
    /// the adapter type as the tie-breaker. The system number is
    /// <c>GlobalMemoryStatusEx</c>'s available physical memory.
    ///
    /// Every call is best effort: a missing dxgi.dll, an old adapter, a
    /// refused COM call or a mismatched adapter answers unknown (0), and
    /// the caller falls back to the fixed defaults.
    /// </summary>
    internal static class WindowsVideoMemory
    {
        internal readonly record struct Result(
            long Budget,
            long Used,
            string? AdapterName,
            ulong Luid,
            long DedicatedVideoMemory,
            int AdapterCount,
            int QueryHr = 0)
        {
            public static readonly Result Unknown = new(0, 0, null, 0, 0, 0);
            public bool Found => Budget > 0;
        }

        private const int CoInitMultithreaded = 0;
        private const int DxgiAdapterFlagSoftware = 2;
        private const int DxgiMemorySegmentGroupLocal = 0;
        private const int RpcChangedMode = unchecked((int)0x80010106);

        internal static Result Query(
            string? adapterName, GreyCardViewportAdapterType adapterType)
        {
            if (!OperatingSystem.IsWindows()) return Result.Unknown;
            int coInit = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded);
            bool uninitialize = coInit >= 0;
            if (coInit < 0 && coInit != RpcChangedMode)
            {
                Debug.WriteLine(
                    $"[WindowsVideoMemory] COM init failed (0x{coInit:X8}); no adapter query.");
                return Result.Unknown;
            }
            try
            {
                return QueryCore(adapterName, adapterType);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowsVideoMemory] adapter query failed: {ex.Message}");
                return Result.Unknown;
            }
            finally
            {
                if (uninitialize) CoUninitialize();
            }
        }

        [SupportedOSPlatform("windows")]
        private static Result QueryCore(
            string? adapterName, GreyCardViewportAdapterType adapterType)
        {
            var adapters = new List<(string Name, ulong Luid, long Budget, long Used, long Dedicated)>();
            var queryHrs = new List<int>();
            Guid iid = IidFactory1;
            IDXGIFactory1? factory = null;
            try
            {
                int hr = CreateDXGIFactory1(ref iid, out factory);
                if (hr < 0 || factory == null)
                {
                    Debug.WriteLine(
                        $"[WindowsVideoMemory] CreateDXGIFactory1 failed (0x{hr:X8}).");
                    return Result.Unknown;
                }

                for (uint index = 0; ; index++)
                {
                    IDXGIAdapter3? adapter = null;
                    try
                    {
                        int adapterHr = factory.EnumAdapters1(index, out adapter);
                        if (adapterHr != 0 || adapter == null) break;
                        var desc = new DxgiAdapterDesc1 { Description = string.Empty };
                        if (adapter.GetDesc1(ref desc) != 0) continue;
                        if ((desc.Flags & DxgiAdapterFlagSoftware) != 0) continue;
                        long budget = 0;
                        long used = 0;
                        int queryHr = 0;
                        var info = new DxgiQueryVideoMemoryInfo();
                        queryHr = adapter.QueryVideoMemoryInfo(
                            0, DxgiMemorySegmentGroupLocal, ref info);
                        if (queryHr == 0)
                        {
                            budget = ToLong(info.Budget);
                            used = ToLong(info.CurrentUsage);
                        }
                        else
                        {
                            Debug.WriteLine(
                                $"[WindowsVideoMemory] QueryVideoMemoryInfo failed (0x{queryHr:X8}).");
                        }
                        ulong luid = ((ulong)(uint)desc.AdapterLuid.HighPart << 32) |
                            desc.AdapterLuid.LowPart;
                        adapters.Add((
                            desc.Description ?? string.Empty, luid, budget, used,
                            ToLong(desc.DedicatedVideoMemory)));
                        queryHrs.Add(queryHr);
                    }
                    finally
                    {
                        if (adapter != null) Marshal.ReleaseComObject(adapter);
                    }
                }
            }
            finally
            {
                if (factory != null) Marshal.ReleaseComObject(factory);
            }

            if (adapters.Count == 0) return Result.Unknown;
            int chosen = ChooseAdapter(adapters, adapterName, adapterType);
            var match = adapters[chosen];
            Debug.WriteLine(
                $"[WindowsVideoMemory] adapter '{match.Name}' of {adapters.Count}: " +
                $"budget {Megabytes(match.Budget)} MiB, used {Megabytes(match.Used)} MiB " +
                $"(asked for '{adapterName}' {adapterType})");
            return new Result(
                match.Budget, match.Used, match.Name, match.Luid, match.Dedicated,
                adapters.Count, queryHrs[chosen]);
        }

        /// <summary>Picks the adapter the viewport runs on. The FFI name is
        /// the wgpu adapter name, which is the DXGI description on the
        /// vendors that matter; a name that only partly matches (Intel adds
        /// the model number) still matches by containment. With no name
        /// match the reported adapter type decides between a dedicated and
        /// a shared adapter, and only an unambiguous candidate is used: a
        /// wrong adapter would be worse than no budget at all.</summary>
        internal static int ChooseAdapter(
            IReadOnlyList<(string Name, ulong Luid, long Budget, long Used, long Dedicated)> adapters,
            string? adapterName, GreyCardViewportAdapterType adapterType)
        {
            if (adapters.Count == 1) return 0;
            if (!string.IsNullOrWhiteSpace(adapterName))
            {
                string wanted = adapterName.Trim();
                for (int i = 0; i < adapters.Count; i++)
                {
                    if (string.Equals(adapters[i].Name, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
                int best = -1;
                int bestLength = 0;
                bool bestAgrees = false;
                bool typeKnown = adapterType is
                    GreyCardViewportAdapterType.Discrete or GreyCardViewportAdapterType.Integrated;
                bool wantsDiscrete = adapterType == GreyCardViewportAdapterType.Discrete;
                for (int i = 0; i < adapters.Count; i++)
                {
                    string name = adapters[i].Name;
                    if (name.Length == 0) continue;
                    bool matches =
                        name.Contains(wanted, StringComparison.OrdinalIgnoreCase) ||
                        wanted.Contains(name, StringComparison.OrdinalIgnoreCase);
                    if (!matches) continue;
                    // The adapter type the FFI reported must agree with the
                    // DXGI adapter's dedicated memory: a short name can match
                    // both the iGPU and a longer-named discrete adapter of
                    // the same vendor, and the wrong one would be a wrong
                    // budget. An agreeing candidate always beats a longer
                    // disagreeing one.
                    bool agrees = !typeKnown ||
                        (adapters[i].Dedicated > 256L * 1024 * 1024) == wantsDiscrete;
                    if (best < 0 || (agrees && !bestAgrees) ||
                        (agrees == bestAgrees && name.Length > bestLength))
                    {
                        best = i;
                        bestLength = name.Length;
                        bestAgrees = agrees;
                    }
                }
                // An agreeing candidate was already preferred; with none, the
                // longest name is still the best name evidence there is.
                if (best >= 0) return best;
            }

            bool discrete = adapterType == GreyCardViewportAdapterType.Discrete;
            bool integrated = adapterType == GreyCardViewportAdapterType.Integrated;
            if (discrete || integrated)
            {
                int candidate = -1;
                for (int i = 0; i < adapters.Count; i++)
                {
                    bool adapterIsDiscrete = adapters[i].Dedicated > 256L * 1024 * 1024;
                    if (adapterIsDiscrete != discrete) continue;
                    if (candidate >= 0)
                    {
                        // Two adapters of the same kind: only the larger
                        // memory one is worth guessing.
                        return adapters[candidate].Dedicated >= adapters[i].Dedicated
                            ? candidate
                            : i;
                    }
                    candidate = i;
                }
                if (candidate >= 0) return candidate;
            }

            // Last resort: the adapter with the largest dedicated memory.
            int largest = 0;
            for (int i = 1; i < adapters.Count; i++)
            {
                if (adapters[i].Dedicated > adapters[largest].Dedicated) largest = i;
            }
            return largest;
        }

        private static long ToLong(ulong value) =>
            value > long.MaxValue ? long.MaxValue : (long)value;

        private static long ToLong(nuint value) => ToLong((ulong)value);

        private static string Megabytes(long bytes) => bytes <= 0
            ? "?"
            : (bytes / (1024.0 * 1024.0)).ToString("F0", CultureInfo.InvariantCulture);

        // ---- system memory ------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

        /// <summary>The physical memory the OS says is available now
        /// (Windows); 0 elsewhere or on failure.</summary>
        internal static long AvailablePhysicalBytes()
        {
            if (!OperatingSystem.IsWindows()) return 0;
            try
            {
                var status = new MemoryStatusEx
                {
                    Length = (uint)Marshal.SizeOf<MemoryStatusEx>()
                };
                if (!GlobalMemoryStatusEx(ref status)) return 0;
                return status.AvailPhys > long.MaxValue ? long.MaxValue : (long)status.AvailPhys;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowsVideoMemory] GlobalMemoryStatusEx failed: {ex.Message}");
                return 0;
            }
        }

        // ---- COM ----------------------------------------------------------
        //
        // The interfaces are declared flat, with every method from
        // IUnknown's successors down to the one used, in vtable order. That
        // is deliberate: a [ComImport] interface that relies on interface
        // inheritance for its slots is what an access violation looks like
        // when the layout differs, and these calls must never be able to
        // corrupt the process.

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoUninitialize();

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(
            ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

        private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

        [StructLayout(LayoutKind.Sequential)]
        private struct DxgiLuid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DxgiAdapterDesc1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public nuint DedicatedVideoMemory;
            public nuint DedicatedSystemMemory;
            public nuint SharedSystemMemory;
            public DxgiLuid AdapterLuid;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DxgiQueryVideoMemoryInfo
        {
            public ulong Budget;
            public ulong CurrentUsage;
            public ulong AvailableReservation;
            public ulong CanReserve;
        }

        /// <summary>IDXGIObject + IDXGIFactory + IDXGIFactory1, flat.</summary>
        [ComImport]
        [Guid("770aae78-f26f-4dba-a829-253c83d1b387")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            // IDXGIObject
            [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr data);
            [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr unknown);
            [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr data);
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
            // IDXGIFactory
            [PreserveSig] int EnumAdapters(uint adapter, out IntPtr dxgiAdapter);
            [PreserveSig] int MakeWindowAssociation(IntPtr windowHandle, uint flags);
            [PreserveSig] int GetWindowAssociation(out IntPtr windowHandle);
            [PreserveSig] int CreateSwapChain(IntPtr device, IntPtr desc, out IntPtr swapChain);
            [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr dxgiAdapter);
            // IDXGIFactory1
            [PreserveSig] int EnumAdapters1(uint adapter, out IDXGIAdapter3 dxgiAdapter);
            [PreserveSig] int IsCurrent();
        }

        /// <summary>IDXGIObject + IDXGIAdapter + IDXGIAdapter1 + IDXGIAdapter2
        /// + IDXGIAdapter3, flat.</summary>
        [ComImport]
        [Guid("645967a4-1392-4310-a798-8053ce3e93fd")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter3
        {
            // IDXGIObject
            [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr data);
            [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr unknown);
            [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr data);
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
            // IDXGIAdapter
            [PreserveSig] int EnumOutputs(uint output, out IntPtr dxgiOutput);
            [PreserveSig] int GetDesc(IntPtr desc);
            [PreserveSig] int CheckInterfaceSupport(ref Guid interfaceName, out long umdVersion);
            // IDXGIAdapter1
            [PreserveSig] int GetDesc1(ref DxgiAdapterDesc1 desc);
            // IDXGIAdapter2
            [PreserveSig] int GetDesc2(IntPtr desc);
            // IDXGIAdapter3
            [PreserveSig] int RegisterHardwareContentProtectionTeardownStatusEvent(
                IntPtr hEvent, out uint cookie);
            [PreserveSig] int QueryVideoMemoryInfo(
                uint nodeIndex, int memorySegmentGroup, ref DxgiQueryVideoMemoryInfo videoMemoryInfo);
            [PreserveSig] int SetVideoMemoryReservation(
                uint nodeIndex, int memorySegmentGroup, ulong reservation);
            [PreserveSig] int RegisterVideoMemoryBudgetChangeNotificationEvent(
                IntPtr hEvent, out uint cookie);
            [PreserveSig] int UnregisterVideoMemoryBudgetChangeNotification(uint cookie);
        }
    }
}
