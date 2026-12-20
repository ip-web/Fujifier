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
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Diagnostics;
using static Fujify.Services.PhotoEditor.GreyCardNative;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>The OS families the viewport default distinguishes. Windows
    /// (x64 only), Android, iOS and macOS enable the GPU adapter; Linux
    /// keeps the CPU preview.</summary>
    internal enum ViewportPlatformOs
    {
        Windows,
        MacOS,
        Linux,
        Android,
        IOS,
        Other
    }

    internal static class ViewportPlatformDefaults
    {
        public static ViewportPlatformOs CurrentOs()
        {
            if (OperatingSystem.IsWindows()) return ViewportPlatformOs.Windows;
            if (OperatingSystem.IsMacOS()) return ViewportPlatformOs.MacOS;
            if (OperatingSystem.IsAndroid()) return ViewportPlatformOs.Android;
            if (OperatingSystem.IsIOS()) return ViewportPlatformOs.IOS;
            if (OperatingSystem.IsLinux()) return ViewportPlatformOs.Linux;
            return ViewportPlatformOs.Other;
        }

        /// <summary>Android and iOS (any architecture: an iOS device is
        /// arm64, the simulator arm64 or x64), macOS and Windows x64 resolve
        /// a never-chosen preference to Auto: the GPU viewport is the default
        /// where it was measured to help. Windows ARM64/X86 and Linux stay
        /// on the CPU preview. A saved preference and
        /// <see cref="ViewportHostOptions.EnvironmentVariable"/> still win
        /// (<see cref="Resolve"/>).</summary>
        public static ViewportRenderingPreference DefaultPreference(
            ViewportPlatformOs os, Architecture architecture) =>
            os is ViewportPlatformOs.Android or ViewportPlatformOs.IOS ||
            os == ViewportPlatformOs.MacOS ||
            (os == ViewportPlatformOs.Windows && architecture == Architecture.X64)
                ? ViewportRenderingPreference.Auto
                : ViewportRenderingPreference.Cpu;

        public static ViewportRenderingPreference Resolve(
            ViewportRenderingPreference? stored, ViewportPlatformOs os, Architecture architecture) =>
            stored ?? DefaultPreference(os, architecture);

        public static ViewportRenderingPreference CurrentDefault =>
            DefaultPreference(CurrentOs(), RuntimeInformation.ProcessArchitecture);

        /// <summary>Whether the OS is a mobile platform: one shared memory
        /// pool for CPU and GPU, so the budget uses the conservative mobile
        /// share of it (<see cref="ViewportMemoryBudget.MobileSharedPoolFraction"/>).</summary>
        public static bool IsMobileOs(ViewportPlatformOs os) =>
            os is ViewportPlatformOs.Android or ViewportPlatformOs.IOS;
    }

    /// <summary>The viewport-rendering preference after the settings,
    /// platform default and environment override have been resolved.</summary>
    internal sealed record ViewportHostOptions(
        ViewportRenderingPreference Preference,
        bool ForceTwoPass,
        bool FromEnvironment = false)
    {
        public const string EnvironmentVariable = "FUJIFY_VIEWPORT_HOST";

        private static int _invalidEnvironmentLogged;

        public static readonly ViewportHostOptions Off =
            new(ViewportRenderingPreference.Cpu, false);

        public bool Enabled => Preference != ViewportRenderingPreference.Cpu;

        /// <summary>The environment variable wins over the saved setting.
        /// Only the documented values are accepted; an unknown value is
        /// ignored rather than enabling the host.</summary>
        public static ViewportHostOptions Resolve(AppSettings? settings) =>
            Resolve(settings, ViewportPlatformDefaults.CurrentOs(),
                RuntimeInformation.ProcessArchitecture);

        internal static ViewportHostOptions Resolve(
            AppSettings? settings, ViewportPlatformOs os, Architecture architecture)
        {
            string? requested = Environment.GetEnvironmentVariable(EnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(requested))
            {
                string value = requested.Trim();
                if (value.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    return new ViewportHostOptions(ViewportRenderingPreference.Auto, false, true);
                }
                if (value.Equals("gpu", StringComparison.OrdinalIgnoreCase))
                {
                    return new ViewportHostOptions(ViewportRenderingPreference.Gpu, false, true);
                }
                if (value.Equals("two-pass", StringComparison.OrdinalIgnoreCase))
                {
                    return new ViewportHostOptions(ViewportRenderingPreference.Gpu, true, true);
                }
                if (value.Equals("cpu", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("0", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    return new ViewportHostOptions(ViewportRenderingPreference.Cpu, false, true);
                }

                if (Interlocked.Exchange(ref _invalidEnvironmentLogged, 1) == 0)
                {
                    Debug.WriteLine(
                        $"[GreyCardViewportHost] Ignoring invalid {EnvironmentVariable}='{requested}'.");
                }
            }

            return new ViewportHostOptions(
                ViewportPlatformDefaults.Resolve(
                    settings?.ViewportRendering, os, architecture),
                settings?.LegacyViewportTwoPass ?? false);
        }
    }

    /// <summary>Which path draws the film effects: the CPU finish (the
    /// reference implementation), the GPU viewport stage, or auto, which
    /// takes the GPU where that stage covers the effect and the CPU finish
    /// otherwise. Set by the internal <c>FUJIFY_VIEWPORT_FILM</c>
    /// environment variable for the tests; there is no user-facing
    /// setting.</summary>
    internal enum ViewportFilmPreference
    {
        Auto,
        Gpu,
        Cpu
    }

    /// <summary>The film stage's path choice, resolved from
    /// <c>FUJIFY_VIEWPORT_FILM</c> as <see cref="ViewportHostOptions"/>
    /// resolves the viewport's own.</summary>
    internal static class ViewportFilmPath
    {
        public const string EnvironmentVariable = "FUJIFY_VIEWPORT_FILM";

        private static int _invalidEnvironmentLogged;

        /// <summary>The environment's choice, read on every call so a test
        /// process can set it before it renders; auto when unset.</summary>
        public static ViewportFilmPreference Current =>
            Resolve(Environment.GetEnvironmentVariable(EnvironmentVariable));

        /// <summary>Only the documented values are accepted; an unknown one
        /// is ignored rather than forcing a path.</summary>
        internal static ViewportFilmPreference Resolve(string? requested)
        {
            if (string.IsNullOrWhiteSpace(requested))
            {
                return ViewportFilmPreference.Auto;
            }
            string value = requested.Trim();
            if (value.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                return ViewportFilmPreference.Auto;
            }
            if (value.Equals("gpu", StringComparison.OrdinalIgnoreCase))
            {
                return ViewportFilmPreference.Gpu;
            }
            if (value.Equals("cpu", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("0", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                return ViewportFilmPreference.Cpu;
            }
            if (Interlocked.Exchange(ref _invalidEnvironmentLogged, 1) == 0)
            {
                Debug.WriteLine(
                    $"[GreyCardViewportHost] Ignoring invalid {EnvironmentVariable}='{requested}'.");
            }
            return ViewportFilmPreference.Auto;
        }
    }

    /// <summary>Session-scoped viewport safety net. A device lost, a
    /// readback timeout or a create failure on three different images
    /// disables the host for the rest of the session. The per-image latch
    /// inside GreyCardViewportHost still applies before that threshold.</summary>
    internal sealed class ViewportSessionSafety
    {
        internal const int FailureImageLimit = 3;
        internal const string CpuReason =
            "GPU viewport disabled for this session after device lost, readback timeout or create failure on 3 images";

        internal static ViewportSessionSafety Shared { get; } = new();

        private readonly object _gate = new();
        private readonly HashSet<string> _failedImages = new(StringComparer.Ordinal);
        private bool _tripped;
        private bool _logged;

        public bool IsTripped
        {
            get
            {
                lock (_gate) return _tripped;
            }
        }

        /// <summary>Count one image for a qualifying failure. Repeated
        /// failures on the same image do not advance the threshold; the
        /// third distinct image trips the session and logs once.</summary>
        public bool RecordFailure(string imageKey)
        {
            string key = string.IsNullOrEmpty(imageKey) ? "<unknown image>" : imageKey;
            lock (_gate)
            {
                if (_tripped) return true;
                _failedImages.Add(key);
                if (_failedImages.Count < FailureImageLimit) return false;
                _tripped = true;
                if (!_logged)
                {
                    _logged = true;
                    Debug.WriteLine($"[GreyCardViewportHost] {CpuReason}");
                }
                return true;
            }
        }

        internal void ResetForTests()
        {
            lock (_gate)
            {
                _failedImages.Clear();
                _tripped = false;
                _logged = false;
            }
        }
    }

    /// <summary>V3: one host render. The target is the size the frame
    /// must be; zoom is display pixels per source pixel and the center
    /// is the source pixel held in the middle of the target.</summary>
    internal sealed record ViewportHostRequest(
        IntPtr ImageHandle,
        string SourceIdentity,
        int SourceWidth,
        int SourceHeight,
        RawEditParameters Edit,
        float BaseLiftEv,
        int TargetWidth,
        int TargetHeight,
        float Zoom,
        float CenterX,
        float CenterY,
        ulong Generation,
        ViewportHostRole Role = ViewportHostRole.Fit,
        string? ImageKey = null,
        /// <summary>A frame drawn while a slider moves: the caller wants it
        /// as fast as possible and accepts a capped histogram rate. The
        /// settle request that follows the drag is not interactive and gets
        /// the exact histogram.</summary>
        bool Interactive = false);

    /// <summary>V4: the two lazily created viewports an image keeps. The
    /// reduced fit source and the full-resolution ROI source have
    /// different sizes, so each owns its own device and uploaded source.</summary>
    internal enum ViewportHostRole
    {
        Fit = 0,
        Roi = 1
    }

    /// <summary>Stage 4: one resident slot's accounted memory, for the
    /// measurement report. <see cref="GpuBytes"/> is the total
    /// <c>gc_viewport_memory</c> reports (source, target, LUT, transfer, the
    /// two-pass intermediate and the film stage's glow planes).</summary>
    internal readonly record struct ViewportSlotMemory(
        ViewportHostRole Role,
        GreyCardViewportMode Mode,
        string ImageKey,
        int DevelopedWidth,
        int DevelopedHeight,
        long SourceBytes,
        long GpuBytes)
    {
        public long ResidentBytes => SourceBytes + GpuBytes;
    }

    /// <summary>V3: what one request produced. A superseded or cancelled
    /// request has no frame and must not be shown.</summary>
    internal sealed record ViewportHostResult(
        PreviewFrame? Frame,
        GreyCardViewportMode Mode,
        long ReadbackBytes,
        bool Superseded,
        string? FallbackReason,
        GreyCardViewportBackend Backend = GreyCardViewportBackend.Unknown,
        string? AdapterName = null,
        bool Warming = false)
    {
        public string Status => Frame != null
            ? GreyCardViewportHost.GpuStatus(AdapterName, Backend, Mode)
            : string.IsNullOrWhiteSpace(FallbackReason)
                ? string.Empty
                : GreyCardViewportHost.CpuStatus(FallbackReason);

        public static ViewportHostResult Fallback(string reason) =>
            new(null, GreyCardViewportMode.Cpu, 0, false, reason);

        public static readonly ViewportHostResult SupersededResult =
            new(null, GreyCardViewportMode.Cpu, 0, true, null);

        public static readonly ViewportHostResult WarmingResult =
            new(null, GreyCardViewportMode.Cpu, 0, false, "warming GPU viewport", Warming: true);

        public static ViewportHostResult Skipped(string reason) =>
            new(null, GreyCardViewportMode.Cpu, 0, true, reason);
    }

    /// <summary>V3: the path the plan and the developer setting choose
    /// for one source and view before any viewport is created.</summary>
    internal sealed record ViewportHostChoice(
        bool CanRun,
        GreyCardViewportMode Mode,
        string Reason,
        uint SourceWidth,
        uint SourceHeight,
        uint DisplayWidth,
        uint DisplayHeight,
        bool TwoPassAvailable = false)
    {
        public static ViewportHostChoice UseCpu(string reason) =>
            new(false, GreyCardViewportMode.Cpu, reason, 0, 0, 0, 0);
    }

    /// <summary>V3: the ABI 7 calls the host makes, behind an interface
    /// so the path, coalescing and dispose rules are testable without a
    /// GPU.</summary>
    internal interface IGreyCardViewportApi
    {
        GreyCardViewportAdapter? QueryViewportAdapter();

        GreyCardViewportPlan? PlanViewport(uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags);

        int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error);

        void Destroy(IntPtr viewport);

        bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error);

        bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
            float centerX, float centerY, out string error);

        /// <summary>Draws one frame into <paramref name="frame"/>: the native
        /// shader writes the bitmap's BGRA order, so the buffer is the
        /// bitmap's bytes already.</summary>
        int Render(IntPtr viewport, IntPtr engine, byte[] frame, out int width, out int height,
            long readbackBytes, out string error);

        /// <summary>Estimated resident GPU bytes the native viewport
        /// reports; 0 when the adapter does not expose the query.</summary>
        long QueryMemory(IntPtr viewport);
    }

    internal sealed class GreyCardViewportApi : IGreyCardViewportApi
    {
        public GreyCardViewportAdapter? QueryViewportAdapter() =>
            GreyCardNative.QueryViewportAdapter();

        public GreyCardViewportPlan? PlanViewport(uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags) =>
            GreyCardNative.PlanViewport(sourceWidth, sourceHeight, maxEdge, flags);

        public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
        {
            var create = new GreyCardNative.GcViewportCreate
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCreate>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Mode = mode
            };
            byte[] buffer = new byte[1024];
            int code = GreyCardNative.gc_viewport_create(
                engine, ref create, out viewport, buffer, (UIntPtr)buffer.Length);
            error = code == GreyCardNative.Ok ? string.Empty : GreyCardNative.ErrorText(buffer);
            return code;
        }

        public void Destroy(IntPtr viewport)
        {
            if (viewport != IntPtr.Zero) GreyCardNative.gc_viewport_destroy(viewport);
        }

        public bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error)
        {
            var source = new GreyCardNative.GcViewportSource
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportSource>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = (uint)Math.Max(0, width),
                Height = (uint)Math.Max(0, height),
                Role = 0
            };
            byte[] buffer = new byte[1024];
            var pin = GCHandle.Alloc(rgb, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_viewport_set_source(
                    viewport, ref source, pin.AddrOfPinnedObject(),
                    (UIntPtr)(rgb.Length * sizeof(float)), buffer, (UIntPtr)buffer.Length);
                error = code == GreyCardNative.Ok ? string.Empty : GreyCardNative.ErrorText(buffer);
                return code == GreyCardNative.Ok;
            }
            finally
            {
                pin.Free();
            }
        }

        public bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
            float centerX, float centerY, out string error)
        {
            var view = new GreyCardNative.GcViewportView
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportView>(),
                AbiVersion = GreyCardNative.AbiVersion,
                TargetWidth = (uint)Math.Max(1, targetWidth),
                TargetHeight = (uint)Math.Max(1, targetHeight),
                Zoom = zoom,
                CenterX = centerX,
                CenterY = centerY,
                Flags = 0
            };
            byte[] buffer = new byte[1024];
            int code = GreyCardNative.gc_viewport_set_view(
                viewport, ref view, buffer, (UIntPtr)buffer.Length);
            error = code == GreyCardNative.Ok ? string.Empty : GreyCardNative.ErrorText(buffer);
            return code == GreyCardNative.Ok;
        }

        public int Render(IntPtr viewport, IntPtr engine, byte[] frame, out int width, out int height,
            long readbackBytes, out string error)
        {
            var info = new GreyCardNative.GcViewportInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] buffer = new byte[1024];
            var pin = GCHandle.Alloc(frame, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_viewport_render(
                    viewport, engine, pin.AddrOfPinnedObject(), (UIntPtr)frame.Length,
                    ref info, buffer, (UIntPtr)buffer.Length);
                width = (int)info.Width;
                height = (int)info.Height;
                error = code == GreyCardNative.Ok ? string.Empty : GreyCardNative.ErrorText(buffer);
                if (code == GreyCardNative.Ok &&
                    info.Format != GreyCardNative.ViewportPixelFormatBgra8)
                {
                    // The host's bitmap is Bgra8888 and its channel swap is
                    // gone: a native library that still writes RGBA would
                    // show red and blue exchanged, so refuse the frame.
                    error = $"the viewport frame is format {info.Format}, not BGRA8";
                    return GreyCardNative.ErrAbi;
                }
                if (code == GreyCardNative.Ok && info.RequiredSize > (ulong)readbackBytes)
                {
                    error = "the viewport frame is larger than the requested target";
                    return GreyCardNative.ErrBufferTooSmall;
                }
                return code;
            }
            finally
            {
                pin.Free();
            }
        }

        public long QueryMemory(IntPtr viewport)
        {
            if (viewport == IntPtr.Zero) return 0;
            var memory = new GreyCardNative.GcViewportMemory
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            int code = GreyCardNative.gc_viewport_memory(viewport, ref memory);
            if (code != GreyCardNative.Ok)
            {
                // A version-skewed pairing (an older native library without
                // this struct's fields) says so here instead of charging zero
                // silently.
                Debug.WriteLine(
                    $"[GreyCardViewportHost] gc_viewport_memory answered {code}; charging 0 bytes.");
                return 0;
            }
            return (long)memory.TotalBytes;
        }
    }

    internal readonly record struct ViewportFrameOutcome(
        int Code, int Width, int Height, string Error, bool ViewRefused);

    /// <summary>V3: the engine the host develops through and renders
    /// against, behind an interface for the headless tests.</summary>
    internal interface IViewportHostEngine
    {
        IntPtr Handle { get; }

        /// <summary>M2: the viewport does not render masks, so a
        /// non-empty engine mask list keeps every frame on the CPU
        /// preview (whole view and zoomed region alike).</summary>
        bool HasMasks { get; }

        void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect);

        float[]? ReadDevelopedWorkingPicture(
            IntPtr imageHandle, int displayWidth, int displayHeight,
            out int width, out int height, out string? error);

        /// <summary>V4: apply the edit's development state and read the
        /// developed working picture as one engine transaction, so a
        /// background warm and a CPU preview cannot see half of an edit.
        /// The default composes the two calls for the fake engines.</summary>
        float[]? DevelopWorkingPicture(
            RawEditParameters edit, float baseLiftEv, float frameAspect,
            IntPtr imageHandle, int displayWidth, int displayHeight,
            out int width, out int height, out string? error)
        {
            PrepareEdit(edit, baseLiftEv, frameAspect);
            return ReadDevelopedWorkingPicture(
                imageHandle, displayWidth, displayHeight, out width, out height, out error);
        }

        /// <summary>V4: draw one viewport frame as one engine transaction.
        /// The edit upload, the view change and the render read the same
        /// engine state, so they run under the engine's native gate; a CPU
        /// preview or export on the same engine cannot interleave with them
        /// and the frame cannot be drawn for an edit another pass replaced.</summary>
        ViewportFrameOutcome RenderViewportFrame(
            IGreyCardViewportApi api, IntPtr viewport,
            RawEditParameters edit, float baseLiftEv, float frameAspect,
            int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
            byte[] frame, long readbackBytes);
    }

    internal sealed class GreyCardViewportEngine : IViewportHostEngine
    {
        private readonly GreyCardRenderEngine _engine;

        public GreyCardViewportEngine(GreyCardRenderEngine engine) => _engine = engine;

        public IntPtr Handle => _engine.NativeHandle;

        public bool HasMasks => _engine.HasMasks;

        public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect) =>
            _engine.PrepareViewportEdit(edit, baseLiftEv, frameAspect);

        public float[]? ReadDevelopedWorkingPicture(
            IntPtr imageHandle, int displayWidth, int displayHeight,
            out int width, out int height, out string? error) =>
            _engine.ReadDevelopedWorkingPicture(
                imageHandle, displayWidth, displayHeight, out width, out height, out error);

        public float[]? DevelopWorkingPicture(
            RawEditParameters edit, float baseLiftEv, float frameAspect,
            IntPtr imageHandle, int displayWidth, int displayHeight,
            out int width, out int height, out string? error) =>
            _engine.PrepareAndReadDevelopedWorkingPicture(
                edit, baseLiftEv, frameAspect, imageHandle, displayWidth, displayHeight,
                out width, out height, out error);

        public ViewportFrameOutcome RenderViewportFrame(
            IGreyCardViewportApi api, IntPtr viewport,
            RawEditParameters edit, float baseLiftEv, float frameAspect,
            int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
            byte[] frame, long readbackBytes) =>
            _engine.RenderViewportFrame(
                api, viewport, edit, baseLiftEv, frameAspect,
                targetWidth, targetHeight, zoom, centerX, centerY, frame, readbackBytes);
    }

    /// <summary>
    /// V4: the C# host for ABI 7's viewport. Each image keeps up to two
    /// lazily created viewports (a reduced fit source and a full-resolution
    /// ROI source); a warm viewport is drawn with a view-only change. A
    /// source is developed once per DevelopKey; an edit that changes the
    /// development invalidates the cached source and the host returns a
    /// warming result so the caller shows the CPU frame immediately while
    /// the source is re-developed, uploaded and drawn on the next settle
    /// render. A total resident-bytes budget evicts the least recently
    /// used viewport. Any refusal or failure disables the host and the
    /// caller keeps the CPU preview; nothing throws across the host
    /// boundary.
    /// </summary>
    internal sealed class GreyCardViewportHost : IDisposable
    {
        private enum ViewportFailureKind
        {
            None,
            DeviceLost,
            ReadbackTimeout,
            CreateFailed
        }

        private sealed class ViewportSlot
        {
            public ViewportHostRole Role;
            public IntPtr Viewport;
            public GreyCardViewportMode Mode;
            public string ImageKey = string.Empty;
            public string SourceIdentity = string.Empty;
            public int RequestedWidth;
            public int RequestedHeight;
            public int DevelopedWidth;
            public int DevelopedHeight;
            public string DevelopKey = string.Empty;
            public float BaseLiftEv;
            /// <summary>The exact whole factor the uploaded source was reduced
            /// by (1 when it was not): the native reduce maps picture pixel p
            /// to texture position p / factor, so the view's centre and zoom
            /// are remapped by this, not by the rounded size ratio.</summary>
            public int SourceFactor = 1;
            /// <summary>The source has been uploaded to the viewport.
            /// The developed float array is not retained by the slot: the
            /// upload copies it into the GPU texture. When the developed-source
            /// cache keeps that same array, the cache is what charges it to
            /// the budget (<see cref="SourceChargedToCache"/>), so SourceBytes
            /// is only a conservative charge for a source nothing retains.</summary>
            public bool HasSource;
            public long SourceBytes;
            /// <summary>The developed float array is owned by the
            /// developed-source cache: counting it here as well would charge
            /// the same bytes twice and evict viewports earlier than the real
            /// footprint requires.</summary>
            public bool SourceChargedToCache;
            public long GpuBytes;
            public long LastUsed;
        }

        private sealed record WarmWork(ViewportHostRequest Request);

        private sealed record WarmFailure(
            string ImageKey,
            string SourceIdentity,
            int SourceWidth,
            int SourceHeight,
            string DevelopKey,
            float BaseLiftEv,
            string Reason)
        {
            public bool Matches(ViewportHostRequest request, string imageKey, string developKey) =>
                string.Equals(ImageKey, imageKey, StringComparison.Ordinal) &&
                string.Equals(SourceIdentity, request.SourceIdentity, StringComparison.Ordinal) &&
                SourceWidth == request.SourceWidth && SourceHeight == request.SourceHeight &&
                string.Equals(DevelopKey, developKey, StringComparison.Ordinal) &&
                BaseLiftEv == request.BaseLiftEv;
        }

        private readonly IGreyCardViewportApi _api;
        private readonly IViewportHostEngine _engine;
        private readonly ViewportRenderingPreference _preference;
        private readonly ViewportSessionSafety _session;
        private readonly bool _forceTwoPass;
        private readonly long _memoryBudgetOverride;
        private readonly IViewportMemoryProbe? _memoryProbe;
        private readonly ViewportSourceCache? _sourceCache;
        private readonly object _queueLock = new();
        private readonly object _renderLock = new();
        private readonly object _teardownLock = new();
        private readonly object _warmStateLock = new();

        private ViewportHostRequest? _pending;
        private TaskCompletionSource<ViewportHostResult>? _pendingTcs;
        private bool _workerRunning;
        private volatile bool _disposed;
        // Set by Dispose when the render lock is busy: the holder destroys the
        // slots when it finishes instead of making the caller wait.
        private volatile bool _dropRequested;
        private TaskCompletionSource? _teardownTcs;
        // Advisory suspend flag: written under _queueLock, read by the warm
        // loop under _warmStateLock and by WarmLocked without a lock. It is
        // volatile so a suspend is observed promptly; the queued work is
        // cleared under _warmStateLock, and anything already in flight is
        // discarded by the caller's _suspended check after it completes.
        private volatile bool _suspended;
        private volatile string? _failedReason;

        private readonly ViewportSlot?[] _slots = new ViewportSlot?[2];
        private readonly Dictionary<(uint Width, uint Height, uint MaxEdge), ViewportHostPlanResult> _plans = new();
        private readonly Dictionary<int, WarmWork> _warmQueue = new();
        private readonly Dictionary<int, WarmFailure> _warmFailures = new();
        private Task? _warmTask;
        private bool _warmRunning;
        private ViewportHostRequest? _warmInFlight;
        // Bumped by CancelWarm. A warm work item carries the epoch it was
        // started with and stops at the next checkpoint (before the develop,
        // after it, before the upload) when the epoch moved: idle warm must
        // never delay a frame or keep a source the user already left.
        private int _warmEpoch;
        private long _lastUsed;
        private long _evictions;
        private string? _lastEvictionNote;
        private long _residentBytes;
        private long _memoryBudgetBytes;
        private string _memoryBudgetSource = "unresolved";
        private ViewportMemorySnapshot _memorySnapshot = ViewportMemorySnapshot.Unknown;
        private IViewportMemoryProbe? _resolvedMemoryProbe;
        private long _budgetQueries;
        private bool _budgetRefreshPending;
        private long _lastBudgetQueryTicks;
        private long _pressureEvictions;
        private long _allocationRetries;
        private long _allocationRetrySuccesses;
        private string? _lastPressureEvictionNote;
        private bool _budgetResolved;
        // The viewport the last warm or frame produced. It is the last resort
        // for the memory budget, so an oversized slot can stay resident.
        private ViewportHostRole? _lastProducedRole;
        private ViewportHostRole? _oversizedKeepLoggedRole;
        private long _oversizedKeepNotes;
        private string? _lastOversizedKeepNote;

        private GreyCardViewportAdapter? _adapter;
        private bool _adapterQueried;
        private string? _adapterQueryFailure;
        private bool _retryTwoPassForSinglePlan;
        private GreyCardViewportMode _lastMode;

        // Size-keyed frame scratch. The shader writes BGRA straight into the
        // checked-out buffer, so it is the frame the caller reads: no channel
        // swap and no second allocation per frame. The caller returns it with
        // ReleaseFrame once it has copied the frame into its bitmap, and the
        // histogram (when it runs) is made before the buffer goes back.
        private readonly Dictionary<int, byte[]> _frameScratch = new();
        private readonly List<int> _frameScratchOrder = new();
        // The frame buffers currently out of the pool. A release takes one
        // out, so releasing the same frame twice cannot pool a buffer the
        // histogram worker (or a later frame) still holds.
        private readonly HashSet<byte[]> _framesOut = new();
        private readonly object _frameScratchLock = new();
        private const int FrameScratchLimit = 4;

        // The histogram runs off the frame's path: a released frame queues its
        // buffer, one worker computes the newest queued one (latest wins), and
        // the buffer returns to the pool after the bins are made. An
        // interactive frame is skipped while the last one is younger than the
        // cap; the settle request after the drag always makes the exact one.
        internal const int InteractiveHistogramIntervalMs = 100;
        private readonly object _histogramQueueLock = new();
        private HistogramWork? _histogramPending;
        private bool _histogramWorkerRunning;
        private HistogramData? _lastHistogram;
        private long _lastHistogramTicks;
        private static readonly HistogramData EmptyHistogram = new(
            new int[256], new int[256], new int[256], new int[256]);

        /// <summary>Raised on the histogram worker when a released frame's
        /// bins are ready: the bins, the frame's generation and its role.
        /// The frame itself has already been delivered; this updates the
        /// histogram display a frame later, never the frame.</summary>
        public event Action<HistogramData, ulong, ViewportHostRole>? HistogramReady;

        private long _submitted;
        private long _rendered;
        private long _coalesced;
        private long _frames;
        private long _created;
        private long _destroyed;

        /// <summary>The measured mobile source caps the native plan still
        /// applies to an integrated adapter (26 MP; the S22 Ultra measurements
        /// in docs/engine-swap/device). The host no longer refuses a source on
        /// them: a source past the adapter's 2D texture side is reduced
        /// instead (<see cref="ViewportSourceLimit"/>), and the plan keeps its
        /// own safety gate.</summary>
        internal const ulong IntegratedSourceCapPixels = 26_000_000;
        internal const ulong GeneralSourceCapPixels = 80_000_000;
        /// <summary>How often the live memory query may run again after
        /// eviction pressure, so a tight device cannot make every frame
        /// re-enumerate the adapters.</summary>
        internal const int BudgetRefreshMinIntervalMs = 1000;

        internal static string CpuStatus(string reason) => $"CPU: {reason}";

        internal static string GpuStatus(
            string? adapterName, GreyCardViewportBackend backend, GreyCardViewportMode mode)
        {
            string adapter = string.IsNullOrWhiteSpace(adapterName) ? "unknown adapter" : adapterName;
            string backendName = backend switch
            {
                GreyCardViewportBackend.Vulkan => "Vulkan",
                GreyCardViewportBackend.Metal => "Metal",
                GreyCardViewportBackend.Dx12 => "DX12",
                GreyCardViewportBackend.Gl => "GLES",
                GreyCardViewportBackend.BrowserWebGpu => "WebGPU",
                _ => "unknown backend"
            };
            string modeName = mode == GreyCardViewportMode.TwoPass ? "two-pass" : "single-pass";
            return $"GPU: {adapter} · {backendName} · {modeName}";
        }

        public GreyCardViewportHost(
            IGreyCardViewportApi api, IViewportHostEngine engine, bool preferTwoPass,
            ViewportRenderingPreference preference = ViewportRenderingPreference.Gpu,
            long memoryBudgetBytes = 0, ViewportSessionSafety? session = null,
            IViewportMemoryProbe? memoryProbe = null,
            ViewportSourceCache? sourceCache = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _forceTwoPass = preferTwoPass;
            _preference = preference;
            _session = session ?? ViewportSessionSafety.Shared;
            _memoryBudgetOverride = Math.Max(0, memoryBudgetBytes);
            _memoryProbe = memoryProbe;
            _sourceCache = sourceCache;
        }

        /// <summary>Null when the effective preference is CPU, when the
        /// session safety net has tripped, when the seam is not the
        /// GreyCard engine, or when its native library is unavailable.
        /// The view model then keeps the CPU preview.</summary>
        public static GreyCardViewportHost? TryCreate(
            IRenderEngine seam, AppSettings? settings,
            IViewportMemoryProbe? memoryProbe = null,
            ViewportSourceCache? sourceCache = null)
        {
            if (ViewportSessionSafety.Shared.IsTripped) return null;
            ViewportHostOptions options = ViewportHostOptions.Resolve(settings);
            if (!options.Enabled) return null;

            GreyCardRenderEngine? engine = seam as GreyCardRenderEngine;
            if (engine == null || !engine.Capabilities.IsAvailable) return null;

            return new GreyCardViewportHost(
                new GreyCardViewportApi(), new GreyCardViewportEngine(engine),
                options.ForceTwoPass, options.Preference,
                memoryProbe: memoryProbe, sourceCache: sourceCache);
        }

        internal static string? AdapterRejection(
            ViewportRenderingPreference preference, GreyCardViewportAdapter? adapter)
        {
            if (adapter == null || !adapter.Present)
            {
                return "no GPU adapter";
            }
            if (preference != ViewportRenderingPreference.Auto)
            {
                return null;
            }
            return adapter.Type switch
            {
                GreyCardViewportAdapterType.Cpu => "software adapter",
                GreyCardViewportAdapterType.Virtual => "virtual adapter",
                GreyCardViewportAdapterType.Other => "unknown adapter",
                _ => null
            };
        }

        internal static string? SourceLimitRejection(
            int sourceWidth, int sourceHeight, GreyCardViewportAdapter adapter)
        {
            // The source size is not a refusal reason any more, on any
            // platform: a source past the adapter's 2D texture side is
            // reduced proportionally before upload (ViewportSourceLimit) and
            // the GPU still draws it. Only an adapter too small for the
            // viewport itself is refused here.
            string? rejection = ViewportSourceLimit.Rejection(adapter);
            return rejection == null
                ? null
                : $"source {Math.Max(0, sourceWidth)}x{Math.Max(0, sourceHeight)}: {rejection}";
        }

        private bool TryGetAdapter(out GreyCardViewportAdapter? adapter, out string? reason)
        {
            if (!_adapterQueried)
            {
                _adapterQueried = true;
                try
                {
                    _adapter = _api.QueryViewportAdapter();
                }
                catch (Exception ex)
                {
                    _adapterQueryFailure = ex.Message;
                }
            }
            adapter = _adapter;
            if (_adapterQueryFailure != null)
            {
                reason = $"the GPU adapter query failed: {_adapterQueryFailure}";
                return false;
            }
            reason = AdapterRejection(_preference, adapter);
            return reason == null;
        }

        /// <summary>The source size the plan is asked about: the size the
        /// uploaded source will hold after <see cref="ViewportSourceLimit"/>
        /// reduces it to the adapter's 2D texture side. The plan is advisory
        /// (it chooses the mode and reports the display size), and the native
        /// plan applies its own safety cap to integrated mobile adapters, so
        /// asking it about the pre-reduction size would refuse a source the
        /// host can draw (60 MP on a 4096-side phone reduces to 6.7 MP).</summary>
        private static (uint Width, uint Height) PlannedSourceSize(
            ViewportHostRequest request, GreyCardViewportAdapter adapter)
        {
            (int width, int height) = ViewportSourceLimit.ReducedSize(
                request.SourceWidth, request.SourceHeight, adapter.MaxTexture2d);
            return ((uint)Math.Max(1, width), (uint)Math.Max(1, height));
        }

        public long Submitted => Interlocked.Read(ref _submitted);
        public long Rendered => Interlocked.Read(ref _rendered);
        public long Coalesced => Interlocked.Read(ref _coalesced);
        public long Frames => Interlocked.Read(ref _frames);
        public long CreatedViewports => Interlocked.Read(ref _created);
        public long DestroyedViewports => Interlocked.Read(ref _destroyed);
        public GreyCardViewportMode LastMode => _lastMode;
        public string? FailedReason => _failedReason;

        internal long Evictions => Interlocked.Read(ref _evictions);
        internal string? LastEvictionNote => _lastEvictionNote;
        internal long ResidentBytes => Interlocked.Read(ref _residentBytes);
        internal long MemoryBudgetBytes => _memoryBudgetBytes;
        internal string MemoryBudgetSource => _memoryBudgetSource;
        internal ViewportMemorySnapshot MemorySnapshot => _memorySnapshot;
        internal long BudgetQueries => Interlocked.Read(ref _budgetQueries);
        internal bool BudgetRefreshPendingForTests => _budgetRefreshPending;
        internal long PressureEvictions => Interlocked.Read(ref _pressureEvictions);
        internal long AllocationRetries => Interlocked.Read(ref _allocationRetries);
        internal long AllocationRetrySuccesses => Interlocked.Read(ref _allocationRetrySuccesses);
        internal string? LastPressureEvictionNote => _lastPressureEvictionNote;
        internal ViewportSourceCache? SourceCacheForTests => _sourceCache;

        /// <summary>Stage 4: the resident slots' memory numbers.</summary>
        internal ViewportSlotMemory[] SlotMemoryForTests()
        {
            lock (_renderLock)
            {
                var list = new List<ViewportSlotMemory>(_slots.Length);
                for (int i = 0; i < _slots.Length; i++)
                {
                    ViewportSlot? slot = _slots[i];
                    if (slot == null) continue;
                    list.Add(new ViewportSlotMemory(
                        slot.Role, slot.Mode, slot.ImageKey, slot.DevelopedWidth,
                        slot.DevelopedHeight, slot.SourceBytes, slot.GpuBytes));
                }
                return list.ToArray();
            }
        }
        internal long OversizedKeepNotes => Interlocked.Read(ref _oversizedKeepNotes);
        internal string? LastOversizedKeepNote => _lastOversizedKeepNote;

        /// <summary>Completes once every native viewport of this host has been
        /// destroyed. Dispose returns immediately even when a warm or a frame
        /// holds the render lock; the caller awaits this before releasing the
        /// open image the viewport was built from. Already complete before the
        /// first Dispose.</summary>
        public Task TeardownTask
        {
            get
            {
                lock (_teardownLock)
                {
                    return _teardownTcs?.Task ?? Task.CompletedTask;
                }
            }
        }

        internal bool IsViewportWarm(ViewportHostRole role)
        {
            lock (_renderLock)
            {
                ViewportSlot? slot = _slots[(int)role];
                return slot != null && slot.Viewport != IntPtr.Zero && slot.HasSource;
            }
        }

        /// <summary>The background warm task; awaiting it is how tests
        /// synchronize without sleeps. It completes when the queue is
        /// empty.</summary>
        internal Task WaitForWarmAsync()
        {
            lock (_warmStateLock)
            {
                return _warmTask ?? Task.CompletedTask;
            }
        }

        /// <summary>The plan's recommended mode is the default. The
        /// internal two-pass request only runs when the plan offers that
        /// mode. A CPU plan is returned with its reason.</summary>
        public ViewportHostChoice ChoosePath(GreyCardViewportPlan? plan)
        {
            if (plan == null)
            {
                return ViewportHostChoice.UseCpu("the viewport plan is unavailable");
            }
            if (plan.Mode == GreyCardViewportMode.Cpu)
            {
                return ViewportHostChoice.UseCpu(
                    string.IsNullOrWhiteSpace(plan.Reason)
                        ? "the viewport plan chose the CPU finish"
                        : plan.Reason);
            }
            bool twoPassAvailable = plan.Mode == GreyCardViewportMode.TwoPass ||
                plan.Intermediate != GreyCardViewportIntermediate.None;
            if (_forceTwoPass && plan.Mode != GreyCardViewportMode.TwoPass)
            {
                return ViewportHostChoice.UseCpu(
                    "two-pass was requested but the plan does not offer it");
            }

            GreyCardViewportMode mode = plan.Mode;
            string reason = mode == GreyCardViewportMode.TwoPass
                ? "two-pass viewport (plan recommended)"
                : "single-pass viewport (plan recommended)";
            return new ViewportHostChoice(
                true, mode, reason, plan.SourceWidth, plan.SourceHeight,
                plan.DisplayWidth, plan.DisplayHeight, twoPassAvailable);
        }

        /// <summary>Submit a render. Only the newest request renders; a
        /// superseded or cancelled request completes with no frame.</summary>
        public Task<ViewportHostResult> RenderAsync(ViewportHostRequest request, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            Interlocked.Increment(ref _submitted);

            var tcs = new TaskCompletionSource<ViewportHostResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_queueLock)
            {
                if (_disposed)
                {
                    return Task.FromResult(ViewportHostResult.Skipped("the viewport host is disposed"));
                }
                if (_session.IsTripped)
                {
                    return Task.FromResult(
                        ViewportHostResult.Fallback(ViewportSessionSafety.CpuReason));
                }
                if (_suspended)
                {
                    return Task.FromResult(ViewportHostResult.Skipped("the viewport host is suspended"));
                }
                if (_failedReason != null)
                {
                    return Task.FromResult(ViewportHostResult.Fallback(_failedReason));
                }
                if (_engine.HasMasks)
                {
                    if (_pendingTcs != null)
                    {
                        _pending = null;
                        _pendingTcs.TrySetResult(ViewportHostResult.SupersededResult);
                        _pendingTcs = null;
                        Interlocked.Increment(ref _coalesced);
                    }
                    return Task.FromResult(ViewportHostResult.Fallback(
                        "masks are active; the CPU preview renders them"));
                }

                if (_pendingTcs != null)
                {
                    Interlocked.Increment(ref _coalesced);
                    _pendingTcs.TrySetResult(ViewportHostResult.SupersededResult);
                }
                _pending = request;
                _pendingTcs = tcs;
                if (!_workerRunning)
                {
                    _workerRunning = true;
                    _ = Task.Run(WorkerLoop);
                }
            }

            if (ct.CanBeCanceled)
            {
                CancellationTokenRegistration registration = default;
                registration = ct.Register(static state =>
                {
                    var pair = ((GreyCardViewportHost Host, TaskCompletionSource<ViewportHostResult> Tcs))state!;
                    lock (pair.Host._queueLock)
                    {
                        if (ReferenceEquals(pair.Host._pendingTcs, pair.Tcs))
                        {
                            pair.Host._pending = null;
                            pair.Host._pendingTcs = null;
                        }
                    }
                    pair.Tcs.TrySetResult(ViewportHostResult.SupersededResult);
                }, (this, tcs));
                tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
            }

            return tcs.Task;
        }

        /// <summary>Start warming the viewport the last request needed.
        /// The editor calls this after the CPU fallback frame has been
        /// returned, so the CPU path never waits for the background
        /// develop. The queue keeps at most the newest request per role.</summary>
        public void WarmInBackground(ViewportHostRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            lock (_warmStateLock)
            {
                if (_disposed || _failedReason != null || _suspended || _engine.HasMasks ||
                    _session.IsTripped) return;
                int role = (int)NormalizeRole(request.Role);
                _warmQueue[role] = new WarmWork(request);
                if (!_warmRunning)
                {
                    _warmRunning = true;
                    _warmTask = Task.Run(WarmLoop);
                }
            }
        }

        /// <summary>Drop every queued warm and stop the in-flight one at its
        /// next checkpoint. Called on user interaction, a new edit, a
        /// selection change, suspend and dispose: warm is speculative work
        /// and must yield to anything the user asked for. The native develop
        /// already running cannot be interrupted, but it will not upload its
        /// source or start another role once the epoch moved.</summary>
        public void CancelWarm()
        {
            lock (_warmStateLock)
            {
                _warmQueue.Clear();
                _warmEpoch++;
            }
        }

        /// <summary>The current warm epoch; a test can hold it to prove a warm
        /// stopped at a checkpoint.</summary>
        internal int WarmEpoch => Volatile.Read(ref _warmEpoch);

        /// <summary>True while a warm item is queued or the warm loop runs.
        /// Awaiting <see cref="WaitForWarmAsync"/> is how a test synchronizes
        /// without a sleep.</summary>
        internal bool IsWarmActive
        {
            get
            {
                lock (_warmStateLock)
                {
                    return _warmRunning || _warmQueue.Count > 0;
                }
            }
        }

        private void WarmLoop()
        {
            while (true)
            {
                WarmWork? work = null;
                int epoch;
                lock (_warmStateLock)
                {
                    if (_disposed || _failedReason != null || _suspended || _session.IsTripped)
                    {
                        _warmQueue.Clear();
                        _warmRunning = false;
                        _warmTask = null;
                        return;
                    }
                    foreach (int key in _warmQueue.Keys)
                    {
                        work = _warmQueue[key];
                        _warmQueue.Remove(key);
                        break;
                    }
                    if (work == null)
                    {
                        _warmRunning = false;
                        _warmTask = null;
                        return;
                    }
                    epoch = _warmEpoch;
                    _warmInFlight = work.Request;
                }

                bool stop = false;
                lock (_renderLock)
                {
                    try
                    {
                        WarmLocked(work.Request, epoch);
                    }
                    catch (Exception ex)
                    {
                        RecordWarmFailure(
                            work.Request, $"the viewport could not be warmed: {ex.Message}");
                    }
                    finally
                    {
                        lock (_warmStateLock)
                        {
                            if (ReferenceEquals(_warmInFlight, work.Request))
                            {
                                _warmInFlight = null;
                            }
                        }
                        // Dispose could not take the lock while this warm held
                        // it. The slots belong to the lock, so this is the
                        // last place that can destroy them before the image
                        // handle is released.
                        stop = _disposed || _dropRequested;
                        if (stop) DropAllSlotsAndCompleteTeardownLocked();
                    }
                }
                if (stop) return;
            }
        }

        /// <summary>
        /// Whether the warm in flight or queued for this request's role is
        /// developing exactly the source the request needs. Such a warm is
        /// the frame's own warm-up: cancelling it would only repeat the
        /// develop, so a frame waits for it instead.
        /// </summary>
        private bool IsWarmMatching(ViewportHostRequest request)
        {
            ViewportHostRole role = NormalizeRole(request.Role);
            lock (_warmStateLock)
            {
                ViewportHostRequest? candidate =
                    _warmQueue.TryGetValue((int)role, out WarmWork? queued)
                        ? queued.Request
                        : _warmInFlight;
                return candidate != null && SameSource(candidate, request);
            }
        }

        /// <summary>Whether two requests need the same developed source: the
        /// same role, image, source size, base lift and development. The view
        /// is deliberately not part of it (a warm only uploads the source).</summary>
        private static bool SameSource(ViewportHostRequest a, ViewportHostRequest b) =>
            NormalizeRole(a.Role) == NormalizeRole(b.Role) &&
            string.Equals(ImageKeyOf(a), ImageKeyOf(b), StringComparison.Ordinal) &&
            string.Equals(a.SourceIdentity, b.SourceIdentity, StringComparison.Ordinal) &&
            a.SourceWidth == b.SourceWidth &&
            a.SourceHeight == b.SourceHeight &&
            a.BaseLiftEv == b.BaseLiftEv &&
            string.Equals(DevelopKey(a), DevelopKey(b), StringComparison.Ordinal);

        /// <summary>True when the warm that started at
        /// <paramref name="epoch"/> was cancelled meanwhile: an interaction,
        /// a new edit or a newer warm request for the same role superseded
        /// it.</summary>
        private bool IsWarmSuperseded(int epoch, ViewportHostRequest current)
        {
            if (Volatile.Read(ref _warmEpoch) != epoch) return true;
            lock (_warmStateLock)
            {
                // A different warm request for this role is queued; do not
                // upload this slower source, the loop will do the newer one.
                // An identical one is left to finish: aborting would repeat
                // the same develop.
                return _warmQueue.TryGetValue(
                        (int)NormalizeRole(current.Role), out WarmWork? queued) &&
                    !SameSource(queued.Request, current);
            }
        }

        private void WarmLocked(ViewportHostRequest request, int epoch)
        {
            if (_disposed || _failedReason != null || _suspended || _session.IsTripped) return;
            if (_engine.HasMasks) return;
            if (IsWarmSuperseded(epoch, request)) return;
            if (_engine.Handle == IntPtr.Zero)
            {
                RecordWarmFailure(request, "the GreyCard engine is not initialized");
                return;
            }
            if (!FinishIsGpuCompatible(request.Edit))
            {
                RecordWarmFailure(
                    request,
                    "the dynamic-range shoulder, camera calibration, point color or film effects acts; the CPU finish renders it");
                return;
            }
            if (!TryGetAdapter(out GreyCardViewportAdapter? adapter, out string? adapterReason))
            {
                RecordWarmFailure(request, adapterReason ?? "no GPU adapter");
                return;
            }
            string? sourceLimit = SourceLimitRejection(
                request.SourceWidth, request.SourceHeight, adapter!);
            if (sourceLimit != null)
            {
                RecordWarmFailure(request, sourceLimit);
                return;
            }
            uint maxEdge = (uint)Math.Max(request.TargetWidth, request.TargetHeight);
            (uint plannedWidth, uint plannedHeight) = PlannedSourceSize(request, adapter!);
            ViewportHostPlanResult planned = EnsurePlan(
                plannedWidth, plannedHeight, maxEdge);
            if (planned.Choice == null || !planned.Choice.CanRun)
            {
                RecordWarmFailure(
                    request,
                    planned.Choice?.Reason ?? planned.Failure ?? "the viewport plan refused");
                return;
            }
            GreyCardViewportMode wantedMode = planned.Choice.Mode;
            if (_retryTwoPassForSinglePlan &&
                wantedMode == GreyCardViewportMode.SinglePass &&
                planned.Choice.TwoPassAvailable)
            {
                wantedMode = GreyCardViewportMode.TwoPass;
            }

            string developKey = DevelopKey(request);
            string imageKey = ImageKeyOf(request);
            ViewportHostRole role = NormalizeRole(request.Role);
            ViewportSlot? slot = _slots[(int)role];

            if (slot != null && slot.HasSource &&
                slot.BaseLiftEv == request.BaseLiftEv && slot.Mode == wantedMode &&
                string.Equals(slot.ImageKey, imageKey, StringComparison.Ordinal) &&
                string.Equals(slot.SourceIdentity, request.SourceIdentity, StringComparison.Ordinal) &&
                slot.RequestedWidth == request.SourceWidth &&
                slot.RequestedHeight == request.SourceHeight &&
                string.Equals(slot.DevelopKey, developKey, StringComparison.Ordinal))
            {
                return;
            }
            if (slot != null &&
                (!string.Equals(slot.ImageKey, imageKey, StringComparison.Ordinal) ||
                 !string.Equals(slot.SourceIdentity, request.SourceIdentity, StringComparison.Ordinal) ||
                 slot.RequestedWidth != request.SourceWidth ||
                 slot.RequestedHeight != request.SourceHeight ||
                 slot.Mode != wantedMode ||
                 slot.BaseLiftEv != request.BaseLiftEv))
            {
                DropSlotLocked(role);
                slot = null;
            }

            float aspect = (float)request.SourceWidth / Math.Max(1, request.SourceHeight);
            int sourceW = 0, sourceH = 0;
            string? developError = null;
            float[] linear;
            int sourceFactor = 1;
            bool sourceChargedToCache = false;
            // Stage 4c: a source developed for this image before (the previous
            // filmstrip image, a return to this one) is reused instead of
            // re-running the native develop. The cache is bounded by the
            // CPU-side share of the live memory budget.
            string? cacheKey = _sourceCache == null
                ? null
                : ViewportSourceCache.KeyFor(
                    imageKey, request.SourceWidth, request.SourceHeight,
                    request.BaseLiftEv, developKey);
            bool fromCache = false;
            if (cacheKey != null &&
                _sourceCache!.TryGet(
                    cacheKey, out float[] cached, out int cachedW, out int cachedH,
                    out int cachedFactor) &&
                // A cached source larger than this adapter's texture side is
                // not used: the upload would reduce it again and compose two
                // reductions, so it is treated as a miss and developed fresh.
                ViewportSourceLimit.ReductionFactor(
                    cachedW, cachedH, adapter!.MaxTexture2d) <= 1)
            {
                fromCache = true;
                linear = cached;
                sourceW = cachedW;
                sourceH = cachedH;
                // The cached array was already reduced for the adapter that
                // stored it, so the texture holds that reduction even when
                // this adapter could hold the array whole: the view remap
                // must use the stored factor, not this adapter's.
                sourceFactor = Math.Max(1, cachedFactor);
                sourceChargedToCache = true;
            }
            else
            {
                float[]? developed;
                try
                {
                    developed = _engine.DevelopWorkingPicture(
                        request.Edit, request.BaseLiftEv, aspect,
                        request.ImageHandle, request.SourceWidth, request.SourceHeight,
                        out sourceW, out sourceH, out developError);
                }
                catch (Exception ex)
                {
                    RecordWarmFailure(
                        request, $"the viewport edit could not be applied: {ex.Message}");
                    return;
                }
                if (developed == null || sourceW <= 0 || sourceH <= 0)
                {
                    RecordWarmFailure(
                        request,
                        $"the viewport source could not be developed: {developError ?? "empty picture"}");
                    return;
                }
                linear = developed;
            }
            // The adapter's 2D texture side is the source limit: a freshly
            // developed source past it is reduced proportionally (aspect kept,
            // never upscaled) before it is charged and uploaded. The native
            // renderer would reduce the upload with the same whole-factor
            // rule; doing it here first keeps the f32 copy, the halves
            // conversion and the source cache within the device. A cached
            // source has already been reduced (its stored factor is what the
            // texture holds), and one that still exceeds this adapter was not
            // used at all. The view is remapped where it is set, by the exact
            // factor (a position in the picture divided by the factor is the
            // position in the texture), not by the rounded size ratio.
            int reduceFactor = ViewportSourceLimit.ReductionFactor(
                sourceW, sourceH, adapter!.MaxTexture2d);
            if (reduceFactor > 1)
            {
                float[]? reduced = ViewportSourceLimit.ReduceToTextureSide(
                    linear, sourceW, sourceH, adapter.MaxTexture2d,
                    out int reducedWidth, out int reducedHeight);
                if (reduced != null)
                {
                    linear = reduced;
                    sourceW = reducedWidth;
                    sourceH = reducedHeight;
                    sourceFactor = reduceFactor;
                    // The slot now holds its own array, not the cache's.
                    sourceChargedToCache = false;
                }
            }
            // Kept even when the warm is cancelled below: the develop is the
            // expensive step and its result is what a later warm of this
            // image wants.
            if (!fromCache && cacheKey != null)
            {
                sourceChargedToCache =
                    _sourceCache!.Store(
                        cacheKey, imageKey, linear, sourceW, sourceH, sourceFactor);
            }
            // The develop is the long native step and cannot be interrupted,
            // but its result is not uploaded once the warm was cancelled.
            if (IsWarmSuperseded(epoch, request)) return;
            string? actualSourceLimit = SourceLimitRejection(sourceW, sourceH, adapter!);
            if (actualSourceLimit != null)
            {
                Fail(actualSourceLimit);
                return;
            }
            if (_disposed) return;

            if (slot == null || slot.Viewport == IntPtr.Zero)
            {
                if (!CreateSlotLocked(
                        role, wantedMode, planned.Choice, out GreyCardViewportMode actualMode,
                        out string createError))
                {
                    // Stage 4b: a create failure is the allocation failure
                    // this ABI exposes (the native side could not make the
                    // device textures). Free the other resident viewport and
                    // retry once before the per-image latch.
                    if (!EvictLeastRecentlyUsedForAllocationLocked(role))
                    {
                        Fail(createError, request, ViewportFailureKind.CreateFailed);
                        return;
                    }
                    Interlocked.Increment(ref _allocationRetries);
                    if (!CreateSlotLocked(
                            role, wantedMode, planned.Choice,
                            out actualMode, out createError))
                    {
                        Fail(createError, request, ViewportFailureKind.CreateFailed);
                        return;
                    }
                    Interlocked.Increment(ref _allocationRetrySuccesses);
                }
                slot = _slots[(int)role]!;
                wantedMode = actualMode;
            }

            if (!_api.SetSource(slot.Viewport, linear, sourceW, sourceH, out string sourceError))
            {
                // Stage 4b: the upload is the second allocation failure
                // signal (the source texture did not fit). Evict the other
                // viewport and retry the upload once.
                string firstError = sourceError;
                if (!EvictLeastRecentlyUsedForAllocationLocked(role))
                {
                    DropSlotLocked(role);
                    RecordWarmFailure(
                        request,
                        $"the viewport source could not be uploaded: {firstError}");
                    return;
                }
                Interlocked.Increment(ref _allocationRetries);
                if (!_api.SetSource(
                        slot.Viewport, linear, sourceW, sourceH, out sourceError))
                {
                    DropSlotLocked(role);
                    RecordWarmFailure(
                        request,
                        $"the viewport source could not be uploaded: {firstError}; " +
                        $"after eviction: {sourceError}");
                    return;
                }
                Interlocked.Increment(ref _allocationRetrySuccesses);
            }

            slot.ImageKey = imageKey;
            slot.SourceIdentity = request.SourceIdentity;
            slot.RequestedWidth = request.SourceWidth;
            slot.RequestedHeight = request.SourceHeight;
            slot.DevelopedWidth = sourceW;
            slot.DevelopedHeight = sourceH;
            slot.SourceFactor = sourceFactor;
            slot.DevelopKey = developKey;
            slot.BaseLiftEv = request.BaseLiftEv;
            slot.HasSource = true;
            slot.SourceBytes = (long)linear.LongLength * sizeof(float);
            slot.SourceChargedToCache = sourceChargedToCache;
            slot.LastUsed = ++_lastUsed;
            _lastProducedRole = role;
            slot.GpuBytes = _api.QueryMemory(slot.Viewport);
            _lastMode = slot.Mode;
            lock (_warmStateLock)
            {
                _warmFailures.Remove((int)role);
            }
            EnforceBudgetLocked();
        }

        private void RecordWarmFailure(ViewportHostRequest request, string reason)
        {
            int role = (int)NormalizeRole(request.Role);
            lock (_warmStateLock)
            {
                _warmFailures[role] = new WarmFailure(
                    ImageKeyOf(request), request.SourceIdentity, request.SourceWidth,
                    request.SourceHeight, DevelopKey(request), request.BaseLiftEv, reason);
            }
        }

        /// <summary>Stop starting host work and complete queued requests
        /// without a frame. An in-flight frame is discarded. The native
        /// viewport and its device stay alive for the resume.</summary>
        public void Suspend()
        {
            lock (_queueLock)
            {
                _suspended = true;
                if (_pendingTcs != null)
                {
                    _pending = null;
                    _pendingTcs.TrySetResult(ViewportHostResult.SupersededResult);
                    _pendingTcs = null;
                }
            }
            lock (_warmStateLock)
            {
                _warmQueue.Clear();
            }
        }

        public void Resume()
        {
            lock (_queueLock)
            {
                _suspended = false;
            }
        }

        private async Task WorkerLoop()
        {
            while (true)
            {
                ViewportHostRequest? request;
                TaskCompletionSource<ViewportHostResult>? tcs;
                lock (_queueLock)
                {
                    if (_disposed || _pending == null || _pendingTcs == null)
                    {
                        _pending = null;
                        _pendingTcs = null;
                        _workerRunning = false;
                        return;
                    }
                    request = _pending;
                    tcs = _pendingTcs;
                    _pending = null;
                    _pendingTcs = null;
                }

                ViewportHostResult result;
                try
                {
                    result = RenderCore(request);
                }
                catch (Exception ex)
                {
                    result = Fail($"the viewport host failed: {ex.Message}");
                }

                lock (_queueLock)
                {
                    if (_suspended || _disposed)
                    {
                        if (result.Frame != null)
                        {
                            ReturnFrame(
                                result.Frame.Width * result.Frame.Height * 4,
                                result.Frame.BgraBytes);
                        }
                        result = ViewportHostResult.SupersededResult;
                    }
                }
                if (!result.Superseded)
                {
                    Interlocked.Increment(ref _rendered);
                }
                if (!tcs.TrySetResult(result) && result.Frame != null)
                {
                    // The request was cancelled while it rendered: nobody
                    // will read this frame, so its buffer goes back now.
                    ReturnFrame(
                        result.Frame.Width * result.Frame.Height * 4,
                        result.Frame.BgraBytes);
                }
                await Task.Yield();
            }
        }

        /// <summary>One read-back frame whose native draw is done: the BGRA
        /// buffer is owned by the caller until ReleaseFrame returns it.</summary>
        private readonly record struct FrameWork(
            byte[] Buffer,
            int Width,
            int Height,
            int Bytes,
            GreyCardViewportMode Mode,
            GreyCardViewportBackend Backend,
            string? AdapterName,
            ulong Generation,
            bool Interactive,
            ViewportHostRole Role);

        private ViewportHostResult RenderCore(ViewportHostRequest request)
        {
            if (_session.IsTripped)
            {
                return Fail(ViewportSessionSafety.CpuReason);
            }
            if (request.TargetWidth <= 0 || request.TargetHeight <= 0 ||
                request.SourceWidth <= 0 || request.SourceHeight <= 0)
            {
                return ViewportHostResult.Fallback("the viewport request has no size");
            }
            if (!(_engine.Handle != IntPtr.Zero))
            {
                return Fail("the GreyCard engine is not initialized");
            }
            if (_engine.HasMasks)
            {
                return ViewportHostResult.Fallback(
                    "masks are active; the CPU preview renders them");
            }
            if (!FinishIsGpuCompatible(request.Edit))
            {
                return ViewportHostResult.Fallback(
                    "the dynamic-range shoulder, camera calibration, point color or film effects acts; the CPU finish renders it");
            }
            // A background warm owns the engine; answer with the CPU frame
            // now instead of waiting behind its develop.
            if (!Monitor.TryEnter(_renderLock))
            {
                // A frame outranks speculative warm, unless that warm is
                // developing exactly this frame's source: then it is the
                // frame's own warm-up and cancelling it would repeat the
                // develop. Either way the wait stays bounded: the native
                // develop already running cannot be interrupted, so the
                // caller still falls back to its last frame.
                if (!IsWarmMatching(request))
                {
                    CancelWarm();
                }
                if (!Monitor.TryEnter(_renderLock, 50))
                {
                    return ViewportHostResult.WarmingResult;
                }
            }
            ViewportHostResult? early;
            FrameWork? work;
            try
            {
                (early, work) = RenderNativeLocked(request);
                if (_disposed || _dropRequested)
                {
                    DropAllSlotsAndCompleteTeardownLocked();
                }
            }
            finally
            {
                Monitor.Exit(_renderLock);
            }
            // The channel swap and the histogram are CPU work on a frame that
            // is already drawn: they run after the lock so a warm or the next
            // request is never queued behind them.
            return early ?? CompleteFrame(work!.Value);
        }

        /// <summary>Draws one native frame while holding the render lock.
        /// Returns either a result to hand back as is, or the read-back work
        /// the caller finishes after the lock is released.</summary>
        private (ViewportHostResult? Early, FrameWork? Work) RenderNativeLocked(
            ViewportHostRequest request)
        {
            if (_disposed || _failedReason != null)
            {
                return (ViewportHostResult.Skipped(
                    _disposed ? "the viewport host is disposed" : _failedReason!), null);
            }
            if (_session.IsTripped)
            {
                return (Fail(ViewportSessionSafety.CpuReason), null);
            }
            if (_engine.HasMasks)
            {
                return (ViewportHostResult.Fallback(
                    "masks are active; the CPU preview renders them"), null);
            }
            if (!TryGetAdapter(out GreyCardViewportAdapter? adapter, out string? adapterReason))
            {
                return (Fail(adapterReason ?? "no GPU adapter"), null);
            }
            string? sourceLimit = SourceLimitRejection(
                request.SourceWidth, request.SourceHeight, adapter!);
            if (sourceLimit != null)
            {
                return (Fail(sourceLimit), null);
            }

            uint maxEdge = (uint)Math.Max(request.TargetWidth, request.TargetHeight);
            (uint plannedWidth, uint plannedHeight) = PlannedSourceSize(request, adapter!);
            ViewportHostPlanResult planned = EnsurePlan(
                plannedWidth, plannedHeight, maxEdge);
            if (planned.Choice == null || !planned.Choice.CanRun)
            {
                return (Fail(planned.Choice?.Reason ?? planned.Failure ?? "the viewport plan refused"), null);
            }
            GreyCardViewportMode wantedMode = planned.Choice.Mode;
            if (_retryTwoPassForSinglePlan &&
                wantedMode == GreyCardViewportMode.SinglePass &&
                planned.Choice.TwoPassAvailable)
            {
                wantedMode = GreyCardViewportMode.TwoPass;
            }

            string developKey = DevelopKey(request);
            string imageKey = ImageKeyOf(request);
            ViewportHostRole role = NormalizeRole(request.Role);
            ReconcileSlotsLocked(request, imageKey, developKey, role, wantedMode);

            ViewportSlot? slot = _slots[(int)role];
            bool warm = slot != null && slot.Viewport != IntPtr.Zero && slot.HasSource &&
                slot.Mode == wantedMode &&
                string.Equals(slot.ImageKey, imageKey, StringComparison.Ordinal) &&
                string.Equals(slot.SourceIdentity, request.SourceIdentity, StringComparison.Ordinal) &&
                slot.RequestedWidth == request.SourceWidth &&
                slot.RequestedHeight == request.SourceHeight &&
                string.Equals(slot.DevelopKey, developKey, StringComparison.Ordinal) &&
                slot.BaseLiftEv == request.BaseLiftEv;
            if (!warm)
            {
                lock (_warmStateLock)
                {
                    if (_warmFailures.TryGetValue((int)role, out WarmFailure? failure) &&
                        failure.Matches(request, imageKey, developKey))
                    {
                        _warmFailures.Remove((int)role);
                        return (ViewportHostResult.Fallback(failure.Reason), null);
                    }
                }
                return (ViewportHostResult.WarmingResult, null);
            }

            int pixels = checked(request.TargetWidth * request.TargetHeight);
            int bytes = checked(pixels * 4);
            byte[] rgba = CheckoutFrameScratch(bytes);
            // The warm check above proved the slot exists; nothing else can
            // drop it while this pass holds the render lock.
            slot = _slots[(int)role]!;
            // One engine transaction: the edit upload, the view and the
            // render cannot interleave with a CPU preview/export on the
            // same engine.
            ViewportFrameOutcome frame;
            long diagDrawStart = ViewportDiagnostics.Enabled ? Stopwatch.GetTimestamp() : 0;
            try
            {
                // The uploaded source may be reduced below the request's
                // source size to fit the adapter's 2D texture side
                // (ViewportSourceLimit). The native reduce maps picture pixel p
                // to texture position p / factor, so the exact factor stored
                // with the slot remaps the request's view onto the reduced
                // texture as the shader expects: the zoom scales by the factor
                // and the centre divides by it, and the same region stays
                // under the same frame.
                int sourceFactor = slot.SourceFactor > 0 ? slot.SourceFactor : 1;
                frame = _engine.RenderViewportFrame(
                    _api, slot.Viewport, request.Edit, request.BaseLiftEv,
                    (float)request.SourceWidth / Math.Max(1, request.SourceHeight),
                    request.TargetWidth, request.TargetHeight,
                    request.Zoom * sourceFactor,
                    request.CenterX / sourceFactor,
                    request.CenterY / sourceFactor, rgba, bytes);
            }
            catch (Exception ex)
            {
                ReturnFrameScratch(bytes, rgba);
                return (ViewportHostResult.Fallback(
                    $"the viewport edit could not be applied: {ex.Message}"), null);
            }
            if (frame.ViewRefused)
            {
                DropSlotLocked(role);
                ReturnFrameScratch(bytes, rgba);
                return (Fail($"the viewport view was refused: {frame.Error}"), null);
            }
            int code = frame.Code;
            int width = frame.Width;
            int height = frame.Height;
            string renderError = frame.Error;
            if (code != GreyCardNative.Ok)
            {
                DropSlotLocked(role);
                ReturnFrameScratch(bytes, rgba);
                string status = GreyCardNative.ViewportFailureText(code);
                ViewportFailureKind kind = code switch
                {
                    GreyCardNative.ErrViewportDeviceLost => ViewportFailureKind.DeviceLost,
                    GreyCardNative.ErrViewportTimeout => ViewportFailureKind.ReadbackTimeout,
                    _ => ViewportFailureKind.None
                };
                return (Fail(
                    status.Length > 0
                        ? $"the viewport stopped: {status}; {renderError}"
                        : $"the viewport render failed: {renderError}",
                    request, kind), null);
            }
            if (width <= 0 || height <= 0 || width != request.TargetWidth ||
                height != request.TargetHeight)
            {
                DropSlotLocked(role);
                ReturnFrameScratch(bytes, rgba);
                return (Fail("the viewport returned a frame of an unexpected size"), null);
            }

            slot.LastUsed = ++_lastUsed;
            _lastProducedRole = role;
            slot.GpuBytes = _api.QueryMemory(slot.Viewport);
            _lastMode = slot.Mode;
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.GpuDraw(
                    request.Generation,
                    role == ViewportHostRole.Roi ? "roi" : "fit",
                    request.TargetWidth, request.TargetHeight, request.Zoom,
                    request.CenterX, request.CenterY,
                    request.SourceWidth, request.SourceHeight,
                    slot.Mode == GreyCardViewportMode.TwoPass ? "two-pass" : "single-pass",
                    adapter?.Backend.ToString() ?? "unknown",
                    adapter?.Name,
                    ViewportDiagnostics.DurationMs(diagDrawStart, Stopwatch.GetTimestamp()),
                    request.Interactive);
            }
            EnforceBudgetLocked();

            return (null, new FrameWork(
                rgba, width, height, bytes, slot.Mode,
                adapter?.Backend ?? GreyCardViewportBackend.Unknown, adapter?.Name,
                request.Generation, request.Interactive, role));
        }

        /// <summary>The post-render work, outside the render lock: hand the
        /// frame over. The shader already wrote the bitmap's BGRA order, so
        /// nothing is converted; the histogram is the last one made, and this
        /// frame's own arrives from the histogram worker after the caller has
        /// the frame.</summary>
        private ViewportHostResult CompleteFrame(FrameWork work)
        {
            Interlocked.Increment(ref _frames);
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.FrameReady(
                    work.Generation,
                    ViewportDiagPaths.GpuHostFrame,
                    work.Role == ViewportHostRole.Roi ? "roi" : "fit",
                    work.Width, work.Height, work.Bytes, "gpu_host",
                    gpuMode: work.Mode == GreyCardViewportMode.TwoPass ? "two-pass" : "single-pass",
                    backend: work.Backend.ToString(),
                    adapter: work.AdapterName,
                    interactive: work.Interactive);
            }
            return new ViewportHostResult(
                new PreviewFrame(
                    work.Buffer, work.Width, work.Height, work.Width * 4, 0, 0,
                    work.Width, work.Height, 1.0, LastHistogram(), null, work.Generation),
                work.Mode, work.Bytes, false, null, work.Backend, work.AdapterName);
        }

        private HistogramData LastHistogram()
        {
            lock (_histogramQueueLock)
            {
                return _lastHistogram ?? EmptyHistogram;
            }
        }

        /// <summary>The caller has copied a frame's bytes into its bitmap:
        /// the buffer can go back to the pool. Before it does, the frame's
        /// histogram is queued for the worker (latest wins), unless this is
        /// an interactive frame inside the ~10 Hz cap or a settle frame's
        /// exact histogram is still queued - the settle one is what the drag
        /// ends on and is never pushed out by a slider tick.</summary>
        public void ReleaseFrame(PreviewFrame frame, bool interactive, ViewportHostRole role)
        {
            if (frame == null) return;
            int bytes = checked(frame.Width * frame.Height * 4);
            lock (_frameScratchLock)
            {
                if (!_framesOut.Remove(frame.BgraBytes))
                {
                    // Already released: the buffer may belong to the
                    // histogram worker or to a newer frame now.
                    return;
                }
            }
            // No subscriber, no reader of the bins: the frame's histogram
            // would be made for nobody, so the buffer goes straight back.
            if (HistogramReady == null)
            {
                ReturnFrameScratch(bytes, frame.BgraBytes);
                return;
            }
            HistogramWork? replaced = null;
            bool queued = false;
            lock (_histogramQueueLock)
            {
                long now = Environment.TickCount64;
                bool capped = interactive && _lastHistogramTicks != 0 &&
                    now - _lastHistogramTicks < InteractiveHistogramIntervalMs;
                bool behindSettle = interactive && _histogramPending is { Interactive: false };
                if (!capped && !behindSettle)
                {
                    _lastHistogramTicks = now;
                    replaced = _histogramPending;
                    _histogramPending = new HistogramWork(
                        frame.BgraBytes, bytes, frame.Width, frame.Height,
                        frame.Generation, NormalizeRole(role), interactive);
                    queued = true;
                    if (!_histogramWorkerRunning)
                    {
                        _histogramWorkerRunning = true;
                        _ = Task.Run(HistogramLoop);
                    }
                }
            }
            if (replaced != null) ReturnFrameScratch(replaced.Bytes, replaced.Buffer);
            if (!queued) ReturnFrameScratch(bytes, frame.BgraBytes);
        }

        /// <summary>A released frame waiting for its histogram: its buffer is
        /// held until the bins are made, so no render can overwrite it under
        /// the reader.</summary>
        private sealed record HistogramWork(
            byte[] Buffer, int Bytes, int Width, int Height,
            ulong Generation, ViewportHostRole Role, bool Interactive);

        private void HistogramLoop()
        {
            try
            {
                while (true)
                {
                    HistogramWork? work;
                    lock (_histogramQueueLock)
                    {
                        work = _histogramPending;
                        _histogramPending = null;
                        if (work == null)
                        {
                            return;
                        }
                    }
                    try
                    {
                        HistogramData histogram = GreyCardRenderEngine.BuildHistogram(work.Buffer);
                        lock (_histogramQueueLock)
                        {
                            _lastHistogram = histogram;
                        }
                        try
                        {
                            HistogramReady?.Invoke(histogram, work.Generation, work.Role);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine(
                                $"[GreyCardViewportHost] histogram handler failed: {ex.Message}");
                        }
                    }
                    catch (Exception ex)
                    {
                        // One malformed frame must not stop the worker: the
                        // next one still gets its bins.
                        Debug.WriteLine(
                            $"[GreyCardViewportHost] histogram failed: {ex.Message}");
                    }
                    finally
                    {
                        ReturnFrameScratch(work.Bytes, work.Buffer);
                    }
                }
            }
            finally
            {
                // Whatever ended the loop, the flag must not stay set: no
                // later frame would ever get a histogram and its buffer
                // would strand. Work queued in the meantime is handed to a
                // fresh worker.
                bool restart = false;
                lock (_histogramQueueLock)
                {
                    _histogramWorkerRunning = false;
                    if (_histogramPending != null)
                    {
                        _histogramWorkerRunning = true;
                        restart = true;
                    }
                }
                if (restart) _ = Task.Run(HistogramLoop);
            }
        }

        /// <summary>Checks a read-back buffer out for one frame. It stays out
        /// of the pool until the channel swap returns it, so a concurrent
        /// request can never overwrite a frame that is still being read.</summary>
        private byte[] CheckoutFrameScratch(int bytes)
        {
            lock (_frameScratchLock)
            {
                if (_frameScratch.TryGetValue(bytes, out byte[]? buffer))
                {
                    _frameScratch.Remove(bytes);
                    _frameScratchOrder.Remove(bytes);
                    _framesOut.Add(buffer);
                    return buffer;
                }
                byte[] made = new byte[bytes];
                _framesOut.Add(made);
                return made;
            }
        }

        /// <summary>Returns a frame buffer the host itself still owns (a
        /// frame that could not be delivered), forgetting its checkout so a
        /// later release of the same frame is ignored.</summary>
        private void ReturnFrame(int bytes, byte[] buffer)
        {
            lock (_frameScratchLock)
            {
                _framesOut.Remove(buffer);
            }
            ReturnFrameScratch(bytes, buffer);
        }

        /// <summary>Returns a read-back buffer to the size-keyed pool. The
        /// least recently used size is evicted first, so alternating fit/ROI
        /// frames keep both buffers instead of dropping the whole pool.</summary>
        private void ReturnFrameScratch(int bytes, byte[] buffer)
        {
            lock (_frameScratchLock)
            {
                if (_frameScratch.ContainsKey(bytes)) return;
                while (_frameScratchOrder.Count >= FrameScratchLimit)
                {
                    int oldest = _frameScratchOrder[0];
                    _frameScratchOrder.RemoveAt(0);
                    _frameScratch.Remove(oldest);
                }
                _frameScratch[bytes] = buffer;
                _frameScratchOrder.Add(bytes);
            }
        }

        private void ReconcileSlotsLocked(
            ViewportHostRequest request, string imageKey, string developKey,
            ViewportHostRole role, GreyCardViewportMode wantedMode)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                ViewportSlot? slot = _slots[i];
                if (slot == null) continue;
                if (!string.Equals(slot.ImageKey, imageKey, StringComparison.Ordinal))
                {
                    DropSlotLocked((ViewportHostRole)i);
                    continue;
                }
                if ((ViewportHostRole)i == role &&
                    (!string.Equals(slot.SourceIdentity, request.SourceIdentity, StringComparison.Ordinal) ||
                     slot.RequestedWidth != request.SourceWidth ||
                     slot.RequestedHeight != request.SourceHeight ||
                     slot.Mode != wantedMode))
                {
                    DropSlotLocked(role);
                    continue;
                }
                if (!string.Equals(slot.DevelopKey, developKey, StringComparison.Ordinal) ||
                    slot.BaseLiftEv != request.BaseLiftEv)
                {
                    // A development edit invalidates the cached source.
                    // Keep the viewport/device: a same-size warm only has
                    // to upload the newly developed source again.
                    slot.HasSource = false;
                    slot.SourceFactor = 1;
                    slot.SourceBytes = 0;
                    slot.SourceChargedToCache = false;
                    slot.DevelopKey = string.Empty;
                    slot.BaseLiftEv = request.BaseLiftEv;
                }
            }
        }

        private sealed record ViewportHostPlanResult(ViewportHostChoice? Choice, string? Failure);

        private ViewportHostPlanResult EnsurePlan(uint sourceWidth, uint sourceHeight, uint maxEdge)
        {
            var key = (sourceWidth, sourceHeight, maxEdge);
            if (_plans.TryGetValue(key, out ViewportHostPlanResult? cached)) return cached;
            GreyCardViewportPlan? plan = _api.PlanViewport(sourceWidth, sourceHeight, maxEdge, 0);
            if (plan == null)
            {
                return new ViewportHostPlanResult(null, "the viewport plan is unavailable");
            }
            ViewportHostPlanResult result = new(ChoosePath(plan), null);
            _plans[key] = result;
            return result;
        }

        private bool CreateSlotLocked(
            ViewportHostRole role, GreyCardViewportMode wantedMode, ViewportHostChoice choice,
            out GreyCardViewportMode actualMode, out string error)
        {
            actualMode = wantedMode;
            GreyCardViewportMode tryMode = wantedMode;
            int code = _api.Create(_engine.Handle, (uint)tryMode, out IntPtr viewport, out error);
            if (code != GreyCardNative.Ok || viewport == IntPtr.Zero)
            {
                string firstError = string.IsNullOrWhiteSpace(error)
                    ? $"the viewport could not be created (code {code})"
                    : $"the viewport could not be created: {error}";
                if (tryMode == GreyCardViewportMode.SinglePass && choice.TwoPassAvailable)
                {
                    int secondCode = _api.Create(
                        _engine.Handle, (uint)GreyCardViewportMode.TwoPass, out viewport,
                        out string secondError);
                    if (secondCode == GreyCardNative.Ok && viewport != IntPtr.Zero)
                    {
                        tryMode = GreyCardViewportMode.TwoPass;
                        _retryTwoPassForSinglePlan = true;
                        error = string.Empty;
                    }
                    else
                    {
                        string second = string.IsNullOrWhiteSpace(secondError)
                            ? $"the viewport could not be created (code {secondCode})"
                            : $"the viewport could not be created: {secondError}";
                        error = $"{firstError}; {second}";
                        return false;
                    }
                }
                else
                {
                    error = firstError;
                    return false;
                }
            }

            _slots[(int)role] = new ViewportSlot
            {
                Role = role,
                Viewport = viewport,
                Mode = tryMode,
                LastUsed = ++_lastUsed
            };
            Interlocked.Increment(ref _created);
            _lastMode = tryMode;
            actualMode = tryMode;
            return true;
        }

        private void DropSlotLocked(ViewportHostRole role)
        {
            ViewportSlot? slot = _slots[(int)role];
            if (slot == null) return;
            _slots[(int)role] = null;
            if (_lastProducedRole == role) _lastProducedRole = null;
            if (_oversizedKeepLoggedRole == role) _oversizedKeepLoggedRole = null;
            slot.HasSource = false;
            slot.SourceBytes = 0;
            slot.SourceChargedToCache = false;
            if (slot.Viewport != IntPtr.Zero)
            {
                _api.Destroy(slot.Viewport);
                Interlocked.Increment(ref _destroyed);
            }
        }

        private void DropAllSlotsLocked()
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                DropSlotLocked((ViewportHostRole)i);
            }
        }

        /// <summary>
        /// Stage 4b: makes room after an allocation failure by dropping the
        /// least recently used viewport that is not the one being allocated.
        /// Returns whether something was dropped (the caller retries once).
        /// This is not the budget eviction: it runs only when a native
        /// create or source upload already failed.
        /// </summary>
        private bool EvictLeastRecentlyUsedForAllocationLocked(ViewportHostRole keepRole)
        {
            ViewportSlot? victim = null;
            long least = long.MaxValue;
            for (int i = 0; i < _slots.Length; i++)
            {
                ViewportSlot? candidate = _slots[i];
                if (candidate == null || candidate.Role == keepRole) continue;
                if (candidate.LastUsed < least)
                {
                    least = candidate.LastUsed;
                    victim = candidate;
                }
            }
            if (victim == null) return false;
            long bytes = SlotResidentBytes(victim);
            string roleName = victim.Role == ViewportHostRole.Fit ? "fit" : "roi";
            DropSlotLocked(victim.Role);
            Interlocked.Increment(ref _pressureEvictions);
            _lastPressureEvictionNote = string.Create(
                CultureInfo.InvariantCulture,
                $"allocation failed: dropped LRU {roleName} viewport ({bytes / (1024 * 1024)} MiB) " +
                $"to retry once");
            Debug.WriteLine($"[GreyCardViewportHost] {_lastPressureEvictionNote}");
            return true;
        }

        private void DropAllSlotsAndCompleteTeardownLocked()
        {
            try
            {
                DropAllSlotsLocked();
            }
            finally
            {
                CompleteTeardownLocked();
            }
        }

        /// <summary>Completes <see cref="TeardownTask"/> once a dispose that
        /// deferred the drop has run its destroy. Called only while holding
        /// the render lock.</summary>
        private void CompleteTeardownLocked()
        {
            if (!_dropRequested) return;
            _dropRequested = false;
            TaskCompletionSource? teardown;
            lock (_teardownLock)
            {
                teardown = _teardownTcs;
            }
            teardown?.TrySetResult();
        }

        /// <summary>The bytes one slot charges to the budget. A source the
        /// developed-source cache owns is charged there, not here: the cache
        /// bytes are added separately by <see cref="EnforceBudgetLocked"/>.</summary>
        private static long SlotResidentBytes(ViewportSlot slot) =>
            (slot.SourceChargedToCache ? 0 : slot.SourceBytes) + slot.GpuBytes;

        private long TotalResidentBytesLocked()
        {
            long total = 0;
            for (int i = 0; i < _slots.Length; i++)
            {
                ViewportSlot? slot = _slots[i];
                if (slot != null) total += SlotResidentBytes(slot);
            }
            return total;
        }

        private long ResolveBudgetLocked()
        {
            if (_memoryBudgetOverride > 0)
            {
                _memoryBudgetBytes = _memoryBudgetOverride;
                _memoryBudgetSource = "override";
                _budgetResolved = true;
                return _memoryBudgetBytes;
            }
            if (_budgetResolved && !_budgetRefreshPending) return _memoryBudgetBytes;
            long now = Environment.TickCount64;
            if (_budgetResolved && now - _lastBudgetQueryTicks < BudgetRefreshMinIntervalMs)
            {
                return _memoryBudgetBytes;
            }
            _budgetRefreshPending = false;
            _lastBudgetQueryTicks = now;
            // Stage 4a: the budget is what the OS says is available now, not
            // a fixed constant. The query runs once per host lifetime and
            // again after eviction pressure (see EnforceBudgetLocked), never
            // per frame. An adapter type the FFI could not classify falls to
            // the discrete formula (the GPU part plus the system part).
            _memorySnapshot = QueryMemorySnapshot();
            GreyCardViewportAdapterType type =
                _adapter?.Type ?? GreyCardViewportAdapterType.Other;
            // A phone shares one memory pool between CPU and GPU, so the
            // budget takes the conservative mobile share of it instead of the
            // desktop adapter share.
            bool mobile = ViewportPlatformDefaults.IsMobileOs(
                ViewportPlatformDefaults.CurrentOs());
            long computed = ViewportMemoryBudget.Compute(_memorySnapshot, type, mobile);
            if (computed > 0)
            {
                _memoryBudgetBytes = computed;
                _memoryBudgetSource = _memorySnapshot.Source;
            }
            else
            {
                // Nothing queryable (an old OS, a refused adapter, a fake
                // API): the pre-Stage-4 defaults are the last resort.
                _memoryBudgetBytes = ViewportMemoryBudget.Fallback(type);
                _memoryBudgetSource = "fallback";
            }
            // The developed-source cache is the CPU-side share of the same
            // picture; it never claims the GPU part.
            if (_sourceCache != null)
            {
                _sourceCache.BudgetBytes =
                    ViewportMemoryBudget.ComputeCpuSide(_memorySnapshot, type, mobile);
            }
            Interlocked.Increment(ref _budgetQueries);
            _budgetResolved = true;
            AppLog.Info(
                "GreyCardViewportHost",
                $"viewport memory budget {_memoryBudgetBytes / (1024 * 1024)} MiB " +
                $"from {_memoryBudgetSource} ({_memorySnapshot.Describe()})");
            return _memoryBudgetBytes;
        }

        private ViewportMemorySnapshot QueryMemorySnapshot()
        {
            try
            {
                _resolvedMemoryProbe ??= _memoryProbe ?? new ViewportMemoryProbe();
                return _resolvedMemoryProbe.Query(
                    _adapter?.Name,
                    _adapter?.Backend ?? GreyCardViewportBackend.Unknown,
                    _adapter?.Type ?? GreyCardViewportAdapterType.Other);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"[GreyCardViewportHost] memory query failed: {ex.Message}");
                return ViewportMemorySnapshot.Unknown;
            }
        }

        private void EnforceBudgetLocked()
        {
            long budget = ResolveBudgetLocked();
            bool evicted = false;
            long total = TotalResidentBytesLocked() + (_sourceCache?.Bytes ?? 0);
            if (_sourceCache != null)
            {
                // Stage 4c: the neighbour/prefetch sources are the first thing
                // evicted under pressure: a viewport is what the user sees,
                // the cache only makes a later one cheaper.
                while (total > budget && _sourceCache.EvictOldest() > 0)
                {
                    evicted = true;
                    total = TotalResidentBytesLocked() + _sourceCache.Bytes;
                }
            }
            while (total > budget)
            {
                int resident = 0;
                for (int i = 0; i < _slots.Length; i++)
                {
                    if (_slots[i] != null) resident++;
                }
                if (resident <= 1)
                {
                    // One slot alone is over budget. Keeping it is the owner
                    // decision: evicting it here would re-develop the source
                    // on every frame because the next request finds it cold.
                    if (resident == 1) LogOversizedSoleSlotLocked(budget, total);
                    break;
                }
                ViewportSlot? victim = null;
                long least = long.MaxValue;
                for (int i = 0; i < _slots.Length; i++)
                {
                    ViewportSlot? candidate = _slots[i];
                    if (candidate == null) continue;
                    // The slot the last warm or frame produced is the last
                    // resort: evict the other role first (C2-005).
                    if (resident > 1 && _lastProducedRole == candidate.Role) continue;
                    if (candidate.LastUsed < least)
                    {
                        least = candidate.LastUsed;
                        victim = candidate;
                    }
                }
                if (victim == null)
                {
                    break;
                }
                long bytes = SlotResidentBytes(victim);
                string roleName = victim.Role == ViewportHostRole.Fit ? "fit" : "roi";
                DropSlotLocked(victim.Role);
                Interlocked.Increment(ref _evictions);
                evicted = true;
                _lastEvictionNote = string.Create(
                    CultureInfo.InvariantCulture,
                    $"memory budget {budget / (1024 * 1024)} MiB exceeded: dropped LRU {roleName} viewport " +
                    $"({bytes / (1024 * 1024)} MiB, {total / (1024 * 1024)} MiB resident)");
                Debug.WriteLine($"[GreyCardViewportHost] {_lastEvictionNote}");
                total = TotalResidentBytesLocked() + (_sourceCache?.Bytes ?? 0);
            }
            Interlocked.Exchange(ref _residentBytes, TotalResidentBytesLocked());
            if (evicted)
            {
                // The memory picture that forced an eviction is stale: the
                // next enforce re-reads the live budget once (throttled), so
                // a shrinking adapter budget is followed instead of evicting
                // against a number from the host's first frame.
                _budgetRefreshPending = true;
            }
        }

        /// <summary>Records the one oversized slot that was kept as the only
        /// resident. Logged once per kept slot, not once per frame.</summary>
        private void LogOversizedSoleSlotLocked(long budget, long total)
        {
            ViewportSlot? only = null;
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i] == null) continue;
                only = _slots[i];
                break;
            }
            if (only == null || _oversizedKeepLoggedRole == only.Role) return;
            _oversizedKeepLoggedRole = only.Role;
            Interlocked.Increment(ref _oversizedKeepNotes);
            string roleName = only.Role == ViewportHostRole.Fit ? "fit" : "roi";
            _lastOversizedKeepNote = string.Create(
                CultureInfo.InvariantCulture,
                $"kept oversized {roleName} viewport ({SlotResidentBytes(only) / (1024 * 1024)} MiB) " +
                $"as only resident; memory budget {budget / (1024 * 1024)} MiB exceeded " +
                $"({total / (1024 * 1024)} MiB resident)");
            AppLog.Warn("GreyCardViewportHost", _lastOversizedKeepNote);
        }

        private ViewportHostResult Fail(
            string reason, ViewportHostRequest? request = null,
            ViewportFailureKind kind = ViewportFailureKind.None)
        {
            // Fail runs from the worker's exception handler, which is outside
            // the render lock, while the warm loop may be inside WarmLocked
            // using the same slots. The slot table and every native destroy
            // belong to _renderLock, so take it when this call does not
            // already hold it (the normal failure paths are inside it, and
            // Monitor is reentrant).
            bool locked = Monitor.IsEntered(_renderLock);
            if (!locked) Monitor.Enter(_renderLock);
            try
            {
                if (_session.IsTripped)
                {
                    reason = ViewportSessionSafety.CpuReason;
                }
                else if (kind != ViewportFailureKind.None && request != null &&
                         _session.RecordFailure(ImageKeyOf(request)))
                {
                    reason = ViewportSessionSafety.CpuReason;
                }
                _failedReason = reason;
                DropAllSlotsAndCompleteTeardownLocked();
                lock (_warmStateLock)
                {
                    _warmQueue.Clear();
                }
                lock (_queueLock)
                {
                    if (_pendingTcs != null)
                    {
                        _pendingTcs.TrySetResult(ViewportHostResult.Fallback(reason));
                        _pending = null;
                        _pendingTcs = null;
                    }
                }
                return ViewportHostResult.Fallback(reason);
            }
            finally
            {
                if (!locked) Monitor.Exit(_renderLock);
            }
        }

        private static ViewportHostRole NormalizeRole(ViewportHostRole role) =>
            role == ViewportHostRole.Roi ? ViewportHostRole.Roi : ViewportHostRole.Fit;

        private static string ImageKeyOf(ViewportHostRequest request) =>
            string.IsNullOrEmpty(request.ImageKey) ? request.SourceIdentity : request.ImageKey!;

        /// <summary>The develop the source holds: white balance, the detail
        /// stages `develop_working` runs, capture sharpening, noise,
        /// lens correction, geometry and the retouch that acts on it.
        /// Finish-only changes keep the uploaded source.</summary>
        internal static string DevelopKey(ViewportHostRequest request) =>
            ViewportEditKeys.DevelopKey(request.Edit);

        /// <summary>The host refuses a geometry-bearing edit: the source
        /// is baked by the FFI's develop, and the host's view reports the
        /// visible region in the open image's coordinates. Crop, turns,
        /// flips, straighten and perspective stay on the CPU path until
        /// that mapping is exercised.</summary>
        /// <summary>S45/S46: the WGSL view has no Dynamic range shoulder,
        /// Camera calibration or Point Color stage. While any acts the host
        /// keeps the CPU finish; all are pointwise, so this is a stage-coverage
        /// fallback, not a parity compromise.</summary>
        /// <summary>S48 Stage 1: the linear-light film effects now have a
        /// WGSL stage in pass A (the halation and diffusion glows and the
        /// pointwise white-balance crossover), so a non-neutral film may
        /// take the GPU viewport. The CPU finish stays the reference and
        /// the fallback: <c>FUJIFY_VIEWPORT_FILM=cpu</c> keeps every film
        /// edit on it, and auto takes the GPU only for what the stage
        /// covers.</summary>
        internal static bool FinishIsGpuCompatible(RawEditParameters e) =>
            (e.GreyCardDynamicRange ?? (e.DynamicRange > 100 ? e.DynamicRange : 100f)) <= 100f &&
            e.Calibration.IsNeutral &&
            !e.PointColors.Any(p => !p.IsNeutral) &&
            FilmIsGpuCompatible(e.Film) &&
            OpticsAreNeutral(e);

        /// <summary>S41: the optical finish (highlight diffusion, halation,
        /// bleach bypass, fade) exists in the CPU finish only - the WGSL view
        /// has no stage for it - so any of it acting keeps the CPU finish.
        /// The native thresholds are 0.005 on the two glows and 0.001 on
        /// bleach and fade of the 0..1 values the sliders scale to; anything
        /// nonzero here is held to act, which is the conservative side.</summary>
        internal static bool OpticsAreNeutral(RawEditParameters e) =>
            Math.Abs(e.HighlightDiffusion) < 1e-3f &&
            Math.Abs(e.Halation) < 1e-3f &&
            Math.Abs(e.BleachBypass) < 1e-3f &&
            Math.Abs(e.Fade) < 1e-3f;

        /// <summary>Whether the GPU film stage draws this film on the chosen
        /// path: a neutral film needs no stage anywhere, the CPU path never
        /// takes it, and auto takes it where the stage covers every acting
        /// effect.</summary>
        internal static bool FilmIsGpuCompatible(FilmEffectsSettings film) =>
            film.IsNeutral ||
            ViewportFilmPath.Current switch
            {
                ViewportFilmPreference.Cpu => false,
                ViewportFilmPreference.Gpu => true,
                // Every acting film effect has a stage in pass A today: the
                // two glows and the crossover. An effect not ported yet
                // would be named here and kept on the CPU finish.
                _ => true,
            };

        internal static bool GeometryIsIdentity(RawEditParameters e) =>
            e.Rotation90Steps % 4 == 0 &&
            !e.FlipHorizontal && !e.FlipVertical &&
            Math.Abs(e.StraightenAngleDeg) < 1e-3f &&
            Math.Abs(e.PerspectiveVertical) < 1e-3f &&
            Math.Abs(e.PerspectiveHorizontal) < 1e-3f &&
            Math.Abs(e.PerspectiveRotate) < 1e-3f &&
            Math.Abs(e.PerspectiveAspect) < 1e-3f &&
            Math.Abs(e.PerspectiveOffsetX) < 1e-3f &&
            Math.Abs(e.PerspectiveOffsetY) < 1e-3f &&
            !e.HasCrop;

        public void Dispose()
        {
            TaskCompletionSource<ViewportHostResult>? pending;
            lock (_queueLock)
            {
                if (_disposed) return;
                _disposed = true;
                pending = _pendingTcs;
                _pending = null;
                _pendingTcs = null;
            }
            pending?.TrySetResult(ViewportHostResult.Skipped("the viewport host is disposed"));
            lock (_warmStateLock)
            {
                _warmQueue.Clear();
            }

            lock (_teardownLock)
            {
                _dropRequested = true;
                _teardownTcs ??= new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            if (Monitor.TryEnter(_renderLock))
            {
                try
                {
                    DropAllSlotsLocked();
                }
                finally
                {
                    CompleteTeardownLocked();
                    Monitor.Exit(_renderLock);
                }
                return;
            }

            // A warm or a frame holds the lock: it destroys the slots when it
            // finishes (see WarmLoop and RenderCore). This fallback covers a
            // short holder that never reaches those checks, so TeardownTask
            // always completes once the lock is free.
            _ = Task.Run(() =>
            {
                lock (_renderLock)
                {
                    try
                    {
                        DropAllSlotsLocked();
                    }
                    finally
                    {
                        CompleteTeardownLocked();
                    }
                }
            });
        }
    }
}
