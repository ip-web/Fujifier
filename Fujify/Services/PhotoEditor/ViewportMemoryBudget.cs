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
    /// </code>
    ///
    /// There is no fixed upper cap on desktop: a big GPU gets a big
    /// budget. The mobile source caps (<c>IntegratedSourceCapPixels</c>,
    /// <c>GeneralSourceCapPixels</c>) are unchanged and independent.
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
            GreyCardViewportAdapterType adapterType)
        {
            double gpuAvailable = GpuAvailable(snapshot);
            double systemAvailable = snapshot.HasSystemAvailable
                ? snapshot.SystemAvailableBytes
                : 0;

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
                return pool <= 0 ? 0 : (long)(pool * GpuAvailableFraction);
            }

            double total =
                gpuAvailable * GpuAvailableFraction +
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
            GreyCardViewportAdapterType adapterType)
        {
            if (adapterType == GreyCardViewportAdapterType.Integrated)
            {
                return Compute(snapshot, adapterType);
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
    /// <c>GlobalMemoryStatusEx</c>; elsewhere the available system memory
    /// comes from <see cref="GC.GetGCMemoryInfo"/> and the GPU side from
    /// the platform's best effort (Linux DRM sysfs, nothing on macOS).
    /// </summary>
    internal sealed class ViewportMemoryProbe : IViewportMemoryProbe
    {
        public ViewportMemorySnapshot Query(
            string? adapterName,
            GreyCardViewportBackend backend,
            GreyCardViewportAdapterType adapterType)
        {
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
            if (OperatingSystem.IsLinux())
            {
                (long budget, long used) = LinuxDrmMemory.Query();
                return new ViewportMemorySnapshot(
                    budget, used, systemAvailable,
                    budget > 0 ? "drm-sysfs" : "system", budget);
            }
            // macOS: the Metal heap size is only reachable through Metal
            // bindings this core does not carry. The adapter-reported
            // limits are per allocation, so the system RAM part is the
            // only honest input there.
            return new ViewportMemorySnapshot(0, 0, systemAvailable, "system");
        }

        internal static long SystemAvailableBytes()
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsVideoMemory.AvailablePhysicalBytes();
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
