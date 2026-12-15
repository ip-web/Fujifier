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
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using static Fujify.Services.PhotoEditor.GreyCardNative;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>The viewport-rendering preference after the settings and
    /// environment override have been resolved. CPU is the default.</summary>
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
        public static ViewportHostOptions Resolve(AppSettings? settings)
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
                settings?.ViewportRendering ?? ViewportRenderingPreference.Cpu,
                settings?.LegacyViewportTwoPass ?? false);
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
        ulong Generation);

    /// <summary>V3: what one request produced. A superseded or cancelled
    /// request has no frame and must not be shown.</summary>
    internal sealed record ViewportHostResult(
        PreviewFrame? Frame,
        GreyCardViewportMode Mode,
        long ReadbackBytes,
        bool Superseded,
        string? FallbackReason,
        GreyCardViewportBackend Backend = GreyCardViewportBackend.Unknown,
        string? AdapterName = null)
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

        int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
            long readbackBytes, out string error);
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

        public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
            long readbackBytes, out string error)
        {
            var info = new GreyCardNative.GcViewportInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] buffer = new byte[1024];
            var pin = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_viewport_render(
                    viewport, engine, pin.AddrOfPinnedObject(), (UIntPtr)rgba.Length,
                    ref info, buffer, (UIntPtr)buffer.Length);
                width = (int)info.Width;
                height = (int)info.Height;
                error = code == GreyCardNative.Ok ? string.Empty : GreyCardNative.ErrorText(buffer);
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
    }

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
    }

    /// <summary>
    /// V3: the C# host for ABI 7's viewport. It chooses the path from
    /// `gc_viewport_plan` for the current source and view, creates the
    /// viewport in single pass by default, feeds it the engine's
    /// developed display picture once per develop change and draws into
    /// the caller's target through the ABI's read back. One request
    /// renders at a time; a request that arrives while a frame is in
    /// flight replaces the pending one, so only the newest renders. Any
    /// refusal or failure disables the host and the caller keeps the CPU
    /// preview; nothing throws across the host boundary.
    /// </summary>
    internal sealed class GreyCardViewportHost : IDisposable
    {
        private readonly IGreyCardViewportApi _api;
        private readonly IViewportHostEngine _engine;
        private readonly ViewportRenderingPreference _preference;
        private readonly bool _forceTwoPass;
        private readonly object _queueLock = new();
        private readonly object _renderLock = new();
        private readonly System.Collections.Generic.List<string> _notes = new();

        private ViewportHostRequest? _pending;
        private TaskCompletionSource<ViewportHostResult>? _pendingTcs;
        private bool _workerRunning;
        private bool _disposed;
        private bool _suspended;
        private string? _failedReason;

        private IntPtr _viewport;
        private GreyCardViewportMode _mode;
        private uint _sourceWidth;
        private uint _sourceHeight;
        private string? _sourceIdentity;
        private string? _developKey;

        private GreyCardViewportPlan? _lastPlan;
        private uint _planSourceWidth;
        private uint _planSourceHeight;
        private uint _planMaxEdge;
        private GreyCardViewportAdapter? _adapter;
        private bool _adapterQueried;
        private string? _adapterQueryFailure;
        private bool _retryTwoPassForSinglePlan;

        private byte[]? _rgbaScratch;

        private long _submitted;
        private long _rendered;
        private long _coalesced;
        private long _frames;
        private long _created;
        private long _destroyed;

        internal const ulong IntegratedSourceCapPixels = 26_000_000;
        internal const ulong GeneralSourceCapPixels = 80_000_000;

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
            ViewportRenderingPreference preference = ViewportRenderingPreference.Gpu)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _forceTwoPass = preferTwoPass;
            _preference = preference;
        }

        /// <summary>Null when the developer setting is off, when the
        /// seam is not the GreyCard engine, or when its native library
        /// is unavailable. The view model then keeps master's path.</summary>
        public static GreyCardViewportHost? TryCreate(IRenderEngine seam, AppSettings? settings)
        {
            ViewportHostOptions options = ViewportHostOptions.Resolve(settings);
            if (!options.Enabled) return null;

            GreyCardRenderEngine? engine = seam as GreyCardRenderEngine;
            if (engine == null || !engine.Capabilities.IsAvailable) return null;

            return new GreyCardViewportHost(
                new GreyCardViewportApi(), new GreyCardViewportEngine(engine),
                options.ForceTwoPass, options.Preference);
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
            ulong pixels = (ulong)Math.Max(0, sourceWidth) * (ulong)Math.Max(0, sourceHeight);
            ulong cap = adapter.Type == GreyCardViewportAdapterType.Integrated
                ? IntegratedSourceCapPixels
                : GeneralSourceCapPixels;
            if (pixels > cap)
            {
                return $"source {sourceWidth}x{sourceHeight} is past the {cap / 1_000_000} MP adapter source cap";
            }
            uint longEdge = (uint)Math.Max(sourceWidth, sourceHeight);
            if (adapter.MaxTexture2d > 0 && longEdge > adapter.MaxTexture2d)
            {
                return $"source long edge {longEdge} is past the adapter's {adapter.MaxTexture2d} texture side";
            }
            return null;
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

        public long Submitted => Interlocked.Read(ref _submitted);
        public long Rendered => Interlocked.Read(ref _rendered);
        public long Coalesced => Interlocked.Read(ref _coalesced);
        public long Frames => Interlocked.Read(ref _frames);
        public long CreatedViewports => Interlocked.Read(ref _created);
        public long DestroyedViewports => Interlocked.Read(ref _destroyed);
        public GreyCardViewportMode LastMode => _mode;
        public string? FailedReason => _failedReason;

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
                        result = ViewportHostResult.SupersededResult;
                    }
                }
                if (!result.Superseded)
                {
                    Interlocked.Increment(ref _rendered);
                }
                tcs.TrySetResult(result);
                await Task.Yield();
            }
        }

        private ViewportHostResult RenderCore(ViewportHostRequest request)
        {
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
                    "the dynamic-range shoulder, camera calibration or point color acts; the CPU finish renders it");
            }

            lock (_renderLock)
            {
                if (_disposed || _failedReason != null)
                {
                    return ViewportHostResult.Skipped(_disposed ? "the viewport host is disposed" : _failedReason!);
                }
                if (_engine.HasMasks)
                {
                    return ViewportHostResult.Fallback(
                        "masks are active; the CPU preview renders them");
                }

                if (!TryGetAdapter(out GreyCardViewportAdapter? adapter, out string? adapterReason))
                {
                    return Fail(adapterReason ?? "no GPU adapter");
                }
                string? sourceLimit = SourceLimitRejection(
                    request.SourceWidth, request.SourceHeight, adapter!);
                if (sourceLimit != null)
                {
                    return Fail(sourceLimit);
                }

                uint maxEdge = (uint)Math.Max(request.TargetWidth, request.TargetHeight);
                ViewportHostPlanResult planned = EnsurePlan(
                    (uint)request.SourceWidth, (uint)request.SourceHeight, maxEdge);
                if (planned.Choice == null || !planned.Choice.CanRun)
                {
                    return Fail(planned.Choice?.Reason ?? planned.Failure ?? "the viewport plan refused");
                }

                try
                {
                    _engine.PrepareEdit(
                        request.Edit, request.BaseLiftEv,
                        (float)request.SourceWidth / Math.Max(1, request.SourceHeight));
                }
                catch (Exception ex)
                {
                    // A missing LUT or an edit the engine refuses is a
                    // user state, not a broken device: keep the CPU path
                    // for this frame without disabling the host forever.
                    return ViewportHostResult.Fallback($"the viewport edit could not be applied: {ex.Message}");
                }

                string developKey = DevelopKey(request);
                bool sourceChanged =
                    !string.Equals(_sourceIdentity, request.SourceIdentity, StringComparison.Ordinal) ||
                    _sourceWidth != (uint)request.SourceWidth ||
                    _sourceHeight != (uint)request.SourceHeight;
                bool developChanged = sourceChanged ||
                    !string.Equals(_developKey, developKey, StringComparison.Ordinal);

                GreyCardViewportMode wantedMode = planned.Choice.Mode;
                if (_retryTwoPassForSinglePlan &&
                    wantedMode == GreyCardViewportMode.SinglePass &&
                    planned.Choice.TwoPassAvailable)
                {
                    wantedMode = GreyCardViewportMode.TwoPass;
                }

                if (developChanged || _viewport == IntPtr.Zero || _mode != wantedMode)
                {
                    string? error;
                    float[]? linear = _engine.ReadDevelopedWorkingPicture(
                        request.ImageHandle, request.SourceWidth, request.SourceHeight,
                        out int sourceW, out int sourceH, out error);
                    if (linear == null || sourceW <= 0 || sourceH <= 0)
                    {
                        return ViewportHostResult.Fallback(
                            $"the viewport source could not be developed: {error ?? "empty picture"}");
                    }
                    string? actualSourceLimit = SourceLimitRejection(sourceW, sourceH, adapter!);
                    if (actualSourceLimit != null)
                    {
                        return Fail(actualSourceLimit);
                    }

                    bool needCreate = _viewport == IntPtr.Zero ||
                        _mode != wantedMode ||
                        (_sourceWidth != 0 &&
                            (_sourceWidth != (uint)sourceW || _sourceHeight != (uint)sourceH));
                    if (needCreate)
                    {
                        DestroyViewport();
                        bool created = CreateViewport(wantedMode, out string createError);
                        if (!created &&
                            wantedMode == GreyCardViewportMode.SinglePass &&
                            planned.Choice.TwoPassAvailable)
                        {
                            string firstError = createError;
                            created = CreateViewport(GreyCardViewportMode.TwoPass, out createError);
                            if (created)
                            {
                                wantedMode = GreyCardViewportMode.TwoPass;
                                _retryTwoPassForSinglePlan = true;
                            }
                            else
                            {
                                createError = $"{firstError}; {createError}";
                            }
                        }
                        if (!created)
                        {
                            return Fail(createError);
                        }
                    }

                    if (!_api.SetSource(_viewport, linear, sourceW, sourceH, out string sourceError))
                    {
                        DestroyViewport();
                        return Fail($"the viewport source could not be uploaded: {sourceError}");
                    }
                    _sourceIdentity = request.SourceIdentity;
                    _sourceWidth = (uint)sourceW;
                    _sourceHeight = (uint)sourceH;
                    _developKey = developKey;
                }

                if (!_api.SetView(
                        _viewport, request.TargetWidth, request.TargetHeight,
                        request.Zoom, request.CenterX, request.CenterY, out string viewError))
                {
                    DestroyViewport();
                    return Fail($"the viewport view was refused: {viewError}");
                }

                int pixels = checked(request.TargetWidth * request.TargetHeight);
                int bytes = checked(pixels * 4);
                byte[] rgba = _rgbaScratch != null && _rgbaScratch.Length == bytes
                    ? _rgbaScratch
                    : new byte[bytes];
                _rgbaScratch = rgba;
                int code = _api.Render(
                    _viewport, _engine.Handle, rgba,
                    out int width, out int height, bytes, out string renderError);
                if (code != GreyCardNative.Ok)
                {
                    DestroyViewport();
                    string status = GreyCardNative.ViewportFailureText(code);
                    return Fail(status.Length > 0
                        ? $"the viewport stopped: {status}; {renderError}"
                        : $"the viewport render failed: {renderError}");
                }
                if (width <= 0 || height <= 0 || width != request.TargetWidth ||
                    height != request.TargetHeight)
                {
                    DestroyViewport();
                    return Fail("the viewport returned a frame of an unexpected size");
                }

                byte[] bgra = new byte[bytes];
                for (int i = 0; i < bytes; i += 4)
                {
                    bgra[i] = rgba[i + 2];
                    bgra[i + 1] = rgba[i + 1];
                    bgra[i + 2] = rgba[i];
                    bgra[i + 3] = 255;
                }

                Interlocked.Increment(ref _frames);
                return new ViewportHostResult(
                    new PreviewFrame(
                        bgra, width, height, width * 4, 0, 0, width, height, 1.0,
                        GreyCardRenderEngine.BuildHistogram(bgra), null, request.Generation),
                    _mode, bytes, false, null,
                    adapter?.Backend ?? GreyCardViewportBackend.Unknown, adapter?.Name);
            }
        }

        private sealed record ViewportHostPlanResult(ViewportHostChoice? Choice, string? Failure);

        private ViewportHostPlanResult EnsurePlan(uint sourceWidth, uint sourceHeight, uint maxEdge)
        {
            if (_lastPlan != null && _planSourceWidth == sourceWidth &&
                _planSourceHeight == sourceHeight && _planMaxEdge == maxEdge)
            {
                ViewportHostChoice cached = ChoosePath(_lastPlan);
                return new ViewportHostPlanResult(cached, null);
            }

            GreyCardViewportPlan? plan = _api.PlanViewport(sourceWidth, sourceHeight, maxEdge, 0);
            if (plan == null)
            {
                return new ViewportHostPlanResult(null, "the viewport plan is unavailable");
            }
            _lastPlan = plan;
            _planSourceWidth = sourceWidth;
            _planSourceHeight = sourceHeight;
            _planMaxEdge = maxEdge;
            ViewportHostChoice choice = ChoosePath(plan);
            return new ViewportHostPlanResult(choice, null);
        }

        private bool CreateViewport(GreyCardViewportMode mode, out string error)
        {
            int code = _api.Create(_engine.Handle, (uint)mode, out IntPtr viewport, out error);
            if (code != GreyCardNative.Ok || viewport == IntPtr.Zero)
            {
                error = string.IsNullOrWhiteSpace(error)
                    ? $"the viewport could not be created (code {code})"
                    : $"the viewport could not be created: {error}";
                _viewport = IntPtr.Zero;
                return false;
            }
            _viewport = viewport;
            _mode = mode;
            _sourceIdentity = null;
            _developKey = null;
            _sourceWidth = 0;
            _sourceHeight = 0;
            Interlocked.Increment(ref _created);
            return true;
        }

        private void DestroyViewport()
        {
            if (_viewport == IntPtr.Zero) return;
            _api.Destroy(_viewport);
            _viewport = IntPtr.Zero;
            _sourceIdentity = null;
            _developKey = null;
            Interlocked.Increment(ref _destroyed);
        }

        private ViewportHostResult Fail(string reason)
        {
            _failedReason = reason;
            DestroyViewport();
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

        /// <summary>The develop the source holds: white balance, the detail
        /// stages `develop_working` runs, lens correction and geometry.
        /// Finish-only changes keep the uploaded source.</summary>
        internal static string DevelopKey(ViewportHostRequest request)
        {
            RawEditParameters e = request.Edit;
            return string.Create(CultureInfo.InvariantCulture,
                $"{e.WhiteBalance}|{e.TemperatureKelvin:F2}|{e.Tint:F2}|{e.WbShiftRed}|{e.WbShiftBlue}|" +
                $"{e.MonoFilter}|" +
                $"{e.Clarity:F2}|{e.Texture:F2}|{e.Structure:F2}|{e.Dehaze:F2}|{e.Defringe:F2}|" +
                $"{e.NoiseReduction:F2}|{e.NoiseReductionDetail:F2}|{e.NoiseReductionContrast:F2}|" +
                $"{e.ColorNoiseReduction:F2}|{e.ColorNoiseReductionDetail:F2}|{e.ColorNoiseReductionSmoothness:F2}|" +
                $"{e.RemoveHotPixels}|{e.Sharpness:F2}|" +
                $"{e.LensCorrectionMode}|{e.LensProfileMaker}|{e.LensProfileModel}|{e.LensCropFactor:F3}|" +
                $"{e.LensFixDistortion}|{e.LensFixChromaticAberration}|{e.LensFixVignetting}|" +
                $"{e.LensManualDistortion:F2}|{e.LensManualCaRed:F2}|{e.LensManualCaBlue:F2}|{e.LensManualVignette:F2}|" +
                $"{e.Rotation90Steps}|{e.FlipHorizontal}|{e.FlipVertical}|{e.StraightenAngleDeg:F3}|" +
                $"{e.PerspectiveVertical:F2}|{e.PerspectiveHorizontal:F2}|{e.PerspectiveRotate:F2}|" +
                $"{e.PerspectiveAspect:F2}|{e.PerspectiveScale:F2}|{e.PerspectiveOffsetX:F2}|" +
                $"{e.PerspectiveOffsetY:F2}|{e.CropLeft:F4}|{e.CropTop:F4}|{e.CropWidth:F4}|{e.CropHeight:F4}");
        }

        /// <summary>The host refuses a geometry-bearing edit: the source
        /// is baked by the FFI's develop, and the host's view reports the
        /// visible region in the open image's coordinates. Crop, turns,
        /// flips, straighten and perspective stay on the CPU path until
        /// that mapping is exercised.</summary>
        /// <summary>S45/S46: the WGSL view has no Dynamic range shoulder,
/// Camera calibration or Point Color stage. While any acts the host
/// keeps the CPU finish; all are pointwise, so this is a stage-coverage
/// fallback, not a parity compromise.</summary>
internal static bool FinishIsGpuCompatible(RawEditParameters e) =>
    (e.GreyCardDynamicRange ?? (e.DynamicRange > 100 ? e.DynamicRange : 100f)) <= 100f &&
    e.Calibration.IsNeutral &&
    !e.PointColors.Any(p => !p.IsNeutral);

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
            lock (_renderLock)
            {
                DestroyViewport();
            }
        }
    }
}
