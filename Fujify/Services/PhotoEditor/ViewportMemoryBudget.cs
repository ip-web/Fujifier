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
using static Fujify.Services.PhotoEditor.GreyCardNative;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Stage 4: what the OS says is available for the viewport right now.
    /// The GPU values are 0 when the platform or the adapter cannot be
    /// queried; the budget then falls back (see
    /// <see cref="ViewportMemoryBudget"/>).
    /// </summary>
    internal readonly record struct ViewportMemorySnapshot(
        long GpuBudgetBytes,
        long GpuUsedBytes,
        long SystemAvailableBytes,
        string Source,
        long GpuTotalBytes = 0)
    {
        public bool HasGpuBudget => GpuBudgetBytes > 0;

        /// <summary>The adapter memory the OS still lets this process use:
        /// the DXGI budget minus what the process already holds.</summary>
        public long GpuAvailableBytes =>
            HasGpuBudget ? Math.Max(0, GpuBudgetBytes - Math.Max(0, GpuUsedBytes)) : 0;

        public bool HasSystemAvailable => SystemAvailableBytes > 0;

        /// <summary>The adapter's own reported memory size, used only when
        /// the OS will not answer the live budget query.</summary>
        public bool HasGpuTotal => GpuTotalBytes > 0;

        public static readonly ViewportMemorySnapshot Unknown = new(0, 0, 0, "unavailable");

        public string Describe() => string.Create(
            CultureInfo.InvariantCulture,
            $"{Source}: GPU budget {Mib(GpuBudgetBytes)} MiB, used {Mib(GpuUsedBytes)} MiB, " +
            $"adapter total {Mib(GpuTotalBytes)} MiB, " +
            $"system available {Mib(SystemAvailableBytes)} MiB");

        private static string Mib(long bytes) =>
            bytes <= 0 ? "?" : (bytes / (1024.0 * 1024.0)).ToString("F0", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The OS memory source the viewport budget reads. A test injects fake
    /// numbers; the production implementation is
    /// <see cref="ViewportMemoryProbe"/>.
    /// </summary>
    internal interface IViewportMemoryProbe
    {
        ViewportMemorySnapshot Query(
            string? adapterName,
            GreyCardViewportBackend backend,
            GreyCardViewportAdapterType adapterType);
    }

    /// <summary>
    /// Stage 4a: the dynamic viewport memory budget. The old fixed
    /// constants (1.5 GiB integrated, 3 GiB discrete) are replaced by a
    /// live query:
    ///
    /// <code>
    /// GPU side  = 87.5% of (adapter budget - current process usage)
    /// CPU side  = 25% of the available system RAM (the developed float
    ///             sources and the cached ones live in managed memory)
    /// discrete  : budget = GPU side + CPU side
    /// integrated: GPU and CPU share the same RAM, so
    ///             budget = 87.5% of min(GPU available, system available)
    /// mobile    : the same formulas with 50% in place of 87.5%: a phone's
    ///             CPU and GPU share one pool, and the rest of the app,
    ///             the OS and the other processes need the majority of it
    /// </code>
    ///
    /// There is no fixed upper cap on desktop: a big GPU gets a big
    /// budget. The mobile source caps (<c>IntegratedSourceCapPixels</c>,
    /// <c>GeneralSourceCapPixels</c>) are no longer applied by the host: the
    /// adapter's 2D texture side is the source limit and oversized sources
    /// are reduced (<see cref="ViewportSourceLimit"/>), while only the native
    /// plan keeps its own integrated-mobile safety cap.
    /// When neither number is known (an old OS, a refused query) the old
    /// fixed defaults remain the last resort so behaviour never regresses
    /// silently.
    /// </summary>
    internal static class ViewportMemoryBudget
    {
        /// <summary>Share of the adapter's free memory the viewport may
        /// claim. The task's 85-90% band; the rest is left to the driver,
        /// the compositor and the rest of the process.</summary>
        internal const double GpuAvailableFraction = 0.875;

        /// <summary>The share of the shared CPU/GPU pool the viewport may
        /// claim on a mobile device (Android and iOS). A phone has one pool
        /// for everything and no separate VRAM: the engine's base image and
        /// L* plane, the RAW decode, the preview bitmaps, the OS and the
        /// other apps all live in it, so half is the conservative share (the
        /// desktop 87.5% assumes a dedicated adapter budget the OS already
        /// isolated). The adapter-side reduction is what makes half
        /// workable: one viewport source for a 60 MP RAW on an 8192-limit
        /// adapter is ~180 MB (4752x3168 float RGB, a factor-2 box
        /// reduction), not the 722 MB of the full float source. It is a
        /// fraction, not a cap: it scales with what the device reports
        /// available, and the budget is a ceiling on the evictable slots and
        /// the source cache, not an allocation the viewport always takes.</summary>
        internal const double MobileSharedPoolFraction = 0.5;

        /// <summary>Tunable: the share of available system RAM the CPU-side
        /// viewport copies may claim (one developed 60 MP float source is
        /// ~722 MB, and the source cache keeps several). The task fixed only
        /// the 85-90% GPU band; this fraction is a conservative choice with
        /// its rationale: the editor's own decode, the engine's working
        /// buffers and the preview bitmaps live in the remaining 75%, and a
        /// cache that grew into them would trade viewport smoothness for GC
        /// pressure. It is a fraction, not a cap: it scales with the
        /// machine, and changing this constant is the one place to tune it.</summary>
        internal const double SystemAvailableFraction = 0.25;

        /// <summary>When the OS reports the adapter's size but not its live
        /// budget, the viewport assumes half of the adapter is free: the
        /// other half covers the compositor, the rest of the editor and any
        /// other application, none of which the adapter size tells us.</summary>
        internal const double UnknownUsageFraction = 0.5;

        /// <summary>The pre-Stage-4 defaults, kept only when nothing can
        /// be queried.</summary>
        internal const long FallbackIntegratedBytes = 1536L * 1024 * 1024;
        internal const long FallbackDiscreteBytes = 3L * 1024 * 1024 * 1024;

        internal static long Compute(
            ViewportMemorySnapshot snapshot,
            GreyCardViewportAdapterType adapterType,
            bool mobile = false)
        {
            double gpuAvailable = GpuAvailable(snapshot);
            double systemAvailable = snapshot.HasSystemAvailable
                ? snapshot.SystemAvailableBytes
                : 0;
            double gpuFraction = mobile ? MobileSharedPoolFraction : GpuAvailableFraction;

            if (adapterType == GreyCardViewportAdapterType.Integrated)
            {
                // The adapter's memory is the system RAM: one pool, so the
                // smaller of the two known views is the pool.
                double pool;
                if (gpuAvailable > 0 && systemAvailable > 0)
                {
                    pool = Math.Min(gpuAvailable, systemAvailable);
                }
                else
                {
                    pool = Math.Max(gpuAvailable, systemAvailable);
                }
                return pool <= 0 ? 0 : (long)(pool * gpuFraction);
            }

            double total =
                gpuAvailable * gpuFraction +
                systemAvailable * SystemAvailableFraction;
            return total <= 0 ? 0 : (long)total;
        }

        /// <summary>The adapter memory the viewport may claim: the live
        /// budget minus usage when the OS answers, half of the adapter's
        /// reported size when only that is known, 0 otherwise.</summary>
        internal static long GpuAvailable(ViewportMemorySnapshot snapshot)
        {
            if (snapshot.HasGpuBudget) return snapshot.GpuAvailableBytes;
            if (snapshot.HasGpuTotal)
            {
                return (long)(snapshot.GpuTotalBytes * UnknownUsageFraction);
            }
            return 0;
        }

        /// <summary>The CPU-side share for the developed-source cache:
        /// the system RAM part on a discrete adapter, the whole shared pool
        /// on an integrated one.</summary>
        internal static long ComputeCpuSide(
            ViewportMemorySnapshot snapshot,
            GreyCardViewportAdapterType adapterType,
            bool mobile = false)
        {
            if (adapterType == GreyCardViewportAdapterType.Integrated)
            {
                return Compute(snapshot, adapterType, mobile);
            }
            return snapshot.HasSystemAvailable
                ? (long)(snapshot.SystemAvailableBytes * SystemAvailableFraction)
                : 0;
        }

        internal static long Fallback(GreyCardViewportAdapterType adapterType) =>
            adapterType == GreyCardViewportAdapterType.Integrated
                ? FallbackIntegratedBytes
                : FallbackDiscreteBytes;
    }

    /// <summary>
    /// Stage 4a: the production memory source. Windows reads the DXGI
    /// adapter budget (matched to the adapter the viewport reports) and
    /// <c>GlobalMemoryStatusEx</c>; Android reads <c>/proc/meminfo</c>'s
    /// <c>MemAvailable</c> (the kernel's own estimate of what a new
    /// allocation can take, the right number for a shared phone pool);
    /// iOS reads <c>os_proc_available_memory</c> (the process's headroom
    /// before jetsam, see <see cref="IosMemory"/>); macOS reads libSystem's
    /// host VM statistics (free and inactive pages times the page size, the
    /// same view of the shared pool - speculative pages are already counted
    /// in free); elsewhere the available system memory comes from
    /// <see cref="GC.GetGCMemoryInfo"/>. The GPU side is the platform's best
    /// effort: DXGI on Windows, DRM sysfs on Linux, and nothing on Android,
    /// iOS or macOS, where no per-process budget is reachable without GPU
    /// bindings.
    /// </summary>
    internal sealed class ViewportMemoryProbe : IViewportMemoryProbe
    {
        public ViewportMemorySnapshot Query(
            string? adapterName,
            GreyCardViewportBackend backend,
            GreyCardViewportAdapterType adapterType)
        {
            // iOS: os_proc_available_memory is the process's own headroom
            // before jetsam, the only honest pool figure here (see
            // IosMemory). It is queried once per Query; 0 (an app extension,
            // a missing symbol) keeps the GC figure as the fallback.
            if (OperatingSystem.IsIOS())
            {
                long processAvailable = IosMemory.AvailableBytes();
                return IosMemory.Snapshot(processAvailable, SystemAvailableBytes());
            }
            long systemAvailable = SystemAvailableBytes();
            if (OperatingSystem.IsWindows())
            {
                WindowsVideoMemory.Result result =
                    WindowsVideoMemory.Query(adapterName, adapterType);
                return new ViewportMemorySnapshot(
                    result.Budget, result.Used, systemAvailable,
                    result.Found
                        ? "dxgi"
                        : result.DedicatedVideoMemory > 0 ? "dxgi-desc" : "system",
                    result.DedicatedVideoMemory);
            }
            if (OperatingSystem.IsAndroid())
            {
                // A phone has no adapter budget query: one shared pool, and
                // the kernel's MemAvailable is the honest view of it.
                long memAvailable = AndroidMemory.AvailableBytes(File.ReadAllText);
                return memAvailable > 0
                    ? new ViewportMemorySnapshot(0, 0, memAvailable, "meminfo")
                    : new ViewportMemorySnapshot(0, 0, SystemAvailableBytes(), "system");
            }
            if (OperatingSystem.IsLinux())
            {
                (long budget, long used) = LinuxDrmMemory.Query();
                return new ViewportMemorySnapshot(
                    budget, used, systemAvailable,
                    budget > 0 ? "drm-sysfs" : "system", budget);
            }
            if (OperatingSystem.IsMacOS())
            {
                // Metal has no per-process budget query a non-Metal process
                // can use; the host's own VM statistics are the honest view
                // of the shared CPU/GPU pool.
                long hostAvailable = MacOsMemory.AvailableBytes();
                if (hostAvailable > 0)
                {
                    return new ViewportMemorySnapshot(0, 0, hostAvailable, "host-statistics");
                }
            }
            // macOS (only when the host statistics failed): Metal's
            // recommendedMaxWorkingSetSize is reachable only through Metal
            // bindings this core does not carry, and it is not a
            // per-allocation budget anyway. The GPU fields stay 0, so
            // ViewportMemoryBudget.Compute gives an integrated (Metal)
            // adapter 87.5% of the available system pool.
            return new ViewportMemorySnapshot(0, 0, systemAvailable, "system");
        }

        internal static long SystemAvailableBytes()
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsVideoMemory.AvailablePhysicalBytes();
            }
            if (OperatingSystem.IsAndroid())
            {
                long memAvailable = AndroidMemory.AvailableBytes(File.ReadAllText);
                if (memAvailable > 0) return memAvailable;
            }
            try
            {
                GCMemoryInfo info = GC.GetGCMemoryInfo();
                return Math.Max(0, info.TotalAvailableMemoryBytes);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ViewportMemoryProbe] GC memory info failed: {ex.Message}");
                return 0;
            }
        }
    }

    /// <summary>
    /// The Android available-memory source: <c>/proc/meminfo</c>'s
    /// <c>MemAvailable</c> line (kB, 1024 bytes each), the kernel's estimate
    /// of memory a new allocation can use without swapping. It is read
    /// through a delegate so the parser is testable without the device; a
    /// missing or malformed line answers 0 and the caller falls back to
    /// <see cref="GC.GetGCMemoryInfo"/>.
    /// </summary>
    internal static class AndroidMemory
    {
        internal const string MemInfoPath = "/proc/meminfo";

        internal static long ParseMemAvailable(string? memInfo)
        {
            if (string.IsNullOrEmpty(memInfo)) return 0;
            foreach (string line in memInfo.Split('\n'))
            {
                if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                {
                    continue;
                }
                string rest = line["MemAvailable:".Length..].Trim();
                // "123456 kB": the number is the first field, whatever the
                // padding between the two.
                string[] fields = rest.Split(
                    (char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                string number = fields.Length > 0 ? fields[0] : rest;
                if (!long.TryParse(
                        number, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out long kilobytes) || kilobytes <= 0)
                {
                    return 0;
                }
                // The kernel prints kB: 1024 bytes, not 1000.
                return kilobytes > long.MaxValue / 1024
                    ? 0
                    : kilobytes * 1024;
            }
            return 0;
        }

        internal static long AvailableBytes(Func<string, string> read)
        {
            try
            {
                return ParseMemAvailable(read(MemInfoPath));
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Debug.WriteLine($"[AndroidMemory] {MemInfoPath} is unreadable: {ex.Message}");
                return 0;
            }
        }
    }

    /// <summary>
    /// Stage 4a: best-effort Linux adapter memory from the DRM sysfs the
    /// amdgpu driver exposes (<c>mem_info_vram_total</c> /
    /// <c>mem_info_vram_used</c>). Other drivers expose nothing comparable
    /// without an external tool, so the query answers unknown and the
    /// budget uses the system RAM part.
    /// </summary>
    internal static class LinuxDrmMemory
    {
        internal const string DrmRoot = "/sys/class/drm";

        internal static (long Budget, long Used) Query() =>
            Query(DrmRoot, File.ReadAllText);

        internal static (long Budget, long Used) Query(
            string drmRoot, Func<string, string> read)
        {
            try
            {
                if (!Directory.Exists(drmRoot)) return (0, 0);
                return FromCards(Directory.GetDirectories(drmRoot, "card[0-9]*"), read);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LinuxDrmMemory] query failed: {ex.Message}");
                return (0, 0);
            }
        }

        /// <summary>The pure part: the largest card's VRAM total and its used
        /// bytes. A driver without the files answers 0 for that card.</summary>
        internal static (long Budget, long Used) FromCards(
            IEnumerable<string> cardDirectories, Func<string, string> read)
        {
            long total = 0;
            long used = 0;
            foreach (string card in cardDirectories)
            {
                string device = Path.Combine(card, "device");
                long cardTotal = ReadLong(Path.Combine(device, "mem_info_vram_total"), read);
                if (cardTotal <= total) continue;
                total = cardTotal;
                used = ReadLong(Path.Combine(device, "mem_info_vram_used"), read);
            }
            return (total, used);
        }

        private static long ReadLong(string path, Func<string, string> read)
        {
            try
            {
                string text = read(path).Trim();
                return long.TryParse(
                    text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
                    ? Math.Max(0, value)
                    : 0;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return 0;
            }
        }
    }
}
