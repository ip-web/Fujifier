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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Graphics;
using Android.Hardware;
using Android.Hardware.Camera2;
using Android.Hardware.Camera2.Params;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Android.Util;
using Android.Views;
using Fujify.Services.Camera;
using Java.Nio;
using Java.Util.Concurrent;
using Size = Android.Util.Size;

namespace Fujify.Android
{
    public sealed class AndroidCameraService : IMobileCameraService
    {
        private readonly MainActivity _activity;
        private readonly CameraManager? _manager;
        private readonly object _sync = new();

        private HandlerThread? _bgThread;
        private Handler? _bgHandler;
        private CameraDevice? _device;
        private CameraCaptureSession? _session;
        private CaptureRequest.Builder? _previewBuilder;
        private readonly RepeatingCaptureCallback _repeatingCaptureCallback;
        private ImageReader? _previewReader;
        private ImageReader? _jpegReader;
        private ImageReader? _rawReader;
        private ImageReader? _jpegBurstReader;

        private string _activeCameraId = string.Empty;
        private string _activeLensId = string.Empty;
        private string? _activePhysicalCameraId;
        private string? _logicalMultiCameraId;
        private float _activeZoomRatio = 1.0f;
        private float _activeTotalZoomRatio = 1.0f;
        private bool _activeIsVirtualIsz;
        private int _sensorOrientation = 90;
        private bool _isFront;
        private CameraCharacteristics? _activeChars;
        private CameraCharacteristics? _physicalChars;
        private MobileCameraCapabilities _capabilities = new();
        private MobileCameraSettings _lastSettings = new();
        private readonly Dictionary<string, (string CameraId, float ZoomRatio, string? PhysicalCameraId, bool IsVirtualIsz)> _lensRoutes = new(StringComparer.Ordinal);
        private readonly HashSet<string> _failedPhysicalOutputProfiles = new(StringComparer.Ordinal);
        private (string LensId, float TotalZoom, float HwZoom)? _pendingZoomOverride;
        private readonly SemaphoreSlim _zoomSwitchLock = new(1, 1);

        /// <summary>
        /// Serializes every operation that opens or closes the Camera2 pipeline (start, stop, lens
        /// switch, including the implicit switch after a new GL surface). Zoom writes take this gate
        /// from inside <see cref="SwitchLensInternalAsync"/> only, never from the other lifecycle
        /// methods, so the lock order stays zoom switch -> session gate and cannot deadlock.
        /// </summary>
        private readonly SemaphoreSlim _sessionGate = new(1, 1);

        /// <summary>
        /// Bumped by every pipeline close. An open that was in flight when the close happened
        /// carries the old value and must not publish (or close) the device of the next session.
        /// </summary>
        private int _openGeneration;

        /// <summary>True between <see cref="StartAsync"/> and <see cref="StopAsync"/>: the session
        /// is wanted by the app. A switch must reopen a stopped/lost pipeline only while wanted.</summary>
        private volatile bool _cameraWanted;

        /// <summary>Lens list/routes of the last full camera enumeration, reused by zoom ticks.</summary>
        private List<CameraLensOption>? _cachedLenses;
        private int _cachedLensesFailedProfileCount = -1;

        /// <summary>Total zoom written by the last successful <see cref="ApplySettings"/>; NaN when unknown.</summary>
        private float _lastAppliedTotalZoom = float.NaN;

        /// <summary>Cancels a deferred zoom write when a newer one supersedes it.</summary>
        private int _zoomApplyGeneration;
        private const int DeferredZoomApplyDelayMs = 150;
        private const float ZoomApplyDeadBandFraction = 0.005f;
        private PreviewListener? _previewListener;
        private StillJpegListener? _jpegListener;
        private StillRawListener? _rawListener;
        private JpegBurstListener? _jpegBurstListener;

        private TaskCompletionSource<CameraCaptureResult>? _captureTcs;
        private FlashPrecaptureWait? _flashPrecaptureWait;
        private const int FlashPrecaptureTimeoutMs = 1500;
        private TotalCaptureResult? _pendingCaptureResult;
        private byte[]? _pendingJpegBytes;
        private MediaActionSound? _shutterClick;
        private Image? _pendingRawImage;
        private bool _expectingRaw;

        private TaskCompletionSource<IReadOnlyList<CameraRawFrame>>? _burstTcs;
        private List<CameraRawFrame>? _burstFrames;
        private int _burstTargetCount;
        private bool _isCapturingBurst;

        private const int JpegBurstMaxFrames = 8;
        private TaskCompletionSource<IReadOnlyList<CameraBurstFrame>>? _jpegBurstTcs;
        private List<JpegBurstFrameData>? _jpegBurstFrames;
        private int _jpegBurstTargetCount;
        private CameraBurstAsShot? _jpegBurstAsShot;
        private CameraBurstSourceFormat _jpegBurstSourceFormat = CameraBurstSourceFormat.Yuv420888;

        private AndroidCameraPreviewGlView? _glView;
        private Surface? _activePreviewTargetSurface;
        private TaskCompletionSource<Surface?>? _glSurfaceTcs;
        private int _gpuPreviewW = 1280;
        private int _gpuPreviewH = 960;
        private AndroidCameraVideoRecorder? _videoRecorder;
        private int? _preferredIspTonemapMode;

        private SensorManager? _sensorManager;
        private Sensor? _gravitySensor;
        private LevelSensorListener? _levelListener;
        private double _smoothedRollDeg;
        private int _levelRotationDeg = -1;
        private long _lastLevelDispatchMs;

        private byte[]? _bgraFramePool;
        private byte[]? _yDataPool;
        private byte[]? _uDataPool;
        private byte[]? _vDataPool;
        private volatile bool _isClosing;
        private volatile bool _sessionLost;
        private int _cachedDisplayRotationDeg;
        private int _liveDisplayRotationDeg;
        private int _previewStreamW;
        private int _previewStreamH;
        private int _cachedDeviceOrientationDeg;
        private bool _hasDeviceOrientationSample;
        private IExecutor? _sessionExecutor;

        public event Action<byte[], int, int>? PreviewFrameReceived;
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged;
        public event Action<double>? LevelAngleChanged;
        public event Action<string>? SessionLost;
        public event Action<int, int>? PreviewGeometryChanged;

        public AndroidCameraService(MainActivity activity)
        {
            _activity = activity;
            _manager = activity.GetSystemService(Context.CameraService) as CameraManager;
            _sensorManager = activity.GetSystemService(Context.SensorService) as SensorManager;
            _gravitySensor = _sensorManager?.GetDefaultSensor(SensorType.Gravity)
                ?? _sensorManager?.GetDefaultSensor(SensorType.Accelerometer);
            _repeatingCaptureCallback = new RepeatingCaptureCallback(this);
        }

        public void SetViewfinderHost(ICameraViewfinderHost? host)
        {
            if (_glView != null)
            {
                _glView.PreviewSurfaceReady -= OnGlPreviewSurfaceReady;
                _glView.PreviewSurfaceDestroyed -= OnGlPreviewSurfaceDestroyed;
            }
            _glView = host as AndroidCameraPreviewGlView;
            if (_glView != null)
            {
                _glView.PreviewSurfaceReady += OnGlPreviewSurfaceReady;
                _glView.PreviewSurfaceDestroyed += OnGlPreviewSurfaceDestroyed;
                _glView.SetDisplayRotation(ReadDisplayRotationDeg());
                if (_glView.PreviewSurface is { IsValid: true } readySurf)
                {
                    _glSurfaceTcs?.TrySetResult(readySurf);
                    OnGlPreviewSurfaceReady(readySurf);
                }
            }
        }

        /// <summary>
        /// Re-applies the live display orientation after the UI rotates. Only the composited
        /// surface rotation and the preview frame geometry the HUD uses are refreshed: the capture
        /// session, its surfaces and the JPEG/DNG orientation cache stay untouched.
        /// </summary>
        public void RefreshDisplayOrientation()
        {
            int displayRotation = ReadDisplayRotationDeg();
            _liveDisplayRotationDeg = displayRotation;
            _glView?.SetDisplayRotation(displayRotation);

            if (_previewStreamW > 0 && _previewStreamH > 0)
            {
                var (displayW, displayH) = ComputeDisplayFrameSize(_previewStreamW, _previewStreamH, displayRotation);
                if (displayW != _gpuPreviewW || displayH != _gpuPreviewH)
                {
                    _gpuPreviewW = displayW;
                    _gpuPreviewH = displayH;
                    PreviewGeometryChanged?.Invoke(displayW, displayH);
                }
            }
        }

        /// <summary>
        /// Frame size of the composited preview in the live display space. The GPU surface frame is
        /// kept in the device's natural orientation (the SurfaceTexture transform rotates the buffer
        /// there); the HUD only needs the aspect the preview ends up covering after the display
        /// rotation, so 90/270 swaps the natural frame.
        /// </summary>
        private static (int Width, int Height) ComputeDisplayFrameSize(int streamWidth, int streamHeight, int displayRotationDeg)
        {
            int w = Math.Max(1, streamWidth);
            int h = Math.Max(1, streamHeight);
            return displayRotationDeg is 90 or 270 ? (h, w) : (w, h);
        }

        /// <summary>
        /// Pushes the preview stream geometry to the GPU viewfinder. The offscreen frame stays in the
        /// device's natural orientation (the producer's SurfaceTexture transform rotates the camera
        /// buffer there), while the display rotation is forwarded separately so the composite can
        /// face the live display. Capabilities report the display-space frame the HUD draws over.
        /// </summary>
        private void ApplyPreviewGeometry(int streamWidth, int streamHeight)
        {
            _previewStreamW = Math.Max(1, streamWidth);
            _previewStreamH = Math.Max(1, streamHeight);
            _liveDisplayRotationDeg = ReadDisplayRotationDeg();

            bool naturalSwapped = _sensorOrientation % 180 != 0;
            int frameW = naturalSwapped ? _previewStreamH : _previewStreamW;
            int frameH = naturalSwapped ? _previewStreamW : _previewStreamH;

            var (displayW, displayH) = ComputeDisplayFrameSize(_previewStreamW, _previewStreamH, _liveDisplayRotationDeg);
            _gpuPreviewW = displayW;
            _gpuPreviewH = displayH;

            _glView?.SetStreamSize(_previewStreamW, _previewStreamH);
            _glView?.SetFrameGeometry(frameW, frameH, _isFront);
            _glView?.SetDisplayRotation(_liveDisplayRotationDeg);
        }

        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical)
        {
            _glView?.UpdateLutAndOpticalParams(rgbCube17, optical);
        }

        public void UpdatePreviewShaderPipeline(CameraGpuPipelinePayload payload)
        {
            _glView?.UpdatePipelinePayload(payload);
        }

        private void OnGlPreviewSurfaceReady(Surface surface)
        {
            _glSurfaceTcs?.TrySetResult(surface);
            if (_cameraWanted && _device != null && !_isClosing && !string.IsNullOrEmpty(_activeLensId) &&
                !ReferenceEquals(_activePreviewTargetSurface, surface))
            {
                _ = Task.Run(async () =>
                {
                    try { await SwitchLensAsync(_activeLensId); } catch { }
                });
            }
        }

        private void OnGlPreviewSurfaceDestroyed()
        {
            _activePreviewTargetSurface = null;
            if (_videoRecorder != null)
            {
                _ = StopVideoRecordingAsync();
            }
        }

        public async Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
        {
            await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                _cameraWanted = true;
                _isClosing = false;
                _sessionLost = false;
                RefreshCachedDisplayRotation();

                bool granted = await _activity.RequestCameraPermissionAsync().ConfigureAwait(false);
                if (!granted || _manager == null)
                {
                    return new MobileCameraCapabilities { IsAvailable = false };
                }

                StartBackgroundThread();
                StartLevelSensor();
                // A new session re-reads the camera topology: lenses can change between sessions and the
                // failed physical-output profiles may have grown since the last enumeration.
                var lenses = GetLenses(forceRefresh: true);
                if (lenses.Count == 0)
                {
                    return new MobileCameraCapabilities { IsAvailable = false };
                }

                string targetId = !string.IsNullOrWhiteSpace(preferredLensId) && lenses.Any(l => l.Id == preferredLensId)
                    ? preferredLensId
                    : (lenses.FirstOrDefault(l => !l.IsFront && l.Label.StartsWith("1x", StringComparison.OrdinalIgnoreCase))?.Id
                       ?? lenses.FirstOrDefault(l => !l.IsFront)?.Id
                       ?? lenses[0].Id);

                await OpenCameraInternalAsync(targetId, lenses, ct).ConfigureAwait(false);

                // A device that closed while opening (OnDisconnected/OnError before or during the open)
                // leaves no session behind: report it as unavailable so the caller can decide to retry
                // instead of showing a frozen preview over a dead device.
                if (_device == null || _session == null)
                {
                    _capabilities = new MobileCameraCapabilities { IsAvailable = false };
                }

                CapabilitiesChanged?.Invoke(_capabilities);
                return _capabilities;
            }
            finally
            {
                _sessionGate.Release();
            }
        }

        public async Task StopAsync()
        {
            await _sessionGate.WaitAsync().ConfigureAwait(false);
            try
            {
                _cameraWanted = false;
                _isClosing = true;
                await StopVideoRecordingAsync().ConfigureAwait(false);
                StopLevelSensor();
                CloseCameraInternal();
                StopBackgroundThread();
            }
            finally
            {
                _sessionGate.Release();
            }
        }

        public async Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default)
        {
            return await SwitchLensInternalAsync(lensId, zoomOverride: null, ct).ConfigureAwait(false);
        }

        public async Task<MobileCameraCapabilities> SetZoomAsync(float targetTotalZoom, CancellationToken ct = default)
        {
            if (_manager == null || _capabilities.Lenses.Count == 0) return _capabilities;

            await _zoomSwitchLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                float minZoom = MathF.Max(0.1f, _capabilities.MinZoomRatio);
                float maxZoom = MathF.Max(minZoom, _capabilities.MaxZoomRatio);
                float clampedTotal = Math.Clamp(targetTotalZoom, minZoom, maxZoom);

                var targetLens = CameraZoomHelper.ResolvePhysicalLensForZoom(
                    _capabilities.Lenses, clampedTotal, _activeLensId);
                if (targetLens == null)
                {
                    return _capabilities;
                }

                bool usesLogicalZoom = !targetLens.IsFront &&
                    !string.IsNullOrEmpty(_logicalMultiCameraId) &&
                    _lensRoutes.TryGetValue(targetLens.Id, out var r) &&
                    string.Equals(r.CameraId, _logicalMultiCameraId, StringComparison.Ordinal) &&
                    string.IsNullOrEmpty(r.PhysicalCameraId);

                var (sensMin, sensMax) = _activeChars != null ? GetZoomRatioRange(_activeChars) : (1.0f, 10.0f);
                if (!usesLogicalZoom && targetLens.IsFront == false)
                {
                    sensMax = MathF.Max(sensMax, maxZoom / MathF.Max(0.1f, targetLens.ZoomRatio));
                }

                float hwZoom = CameraZoomHelper.ComputeHardwareZoomRatioForLens(
                    clampedTotal,
                    targetLens,
                    usesLogicalZoom,
                    minSensorZoom: MathF.Min(1.0f, sensMin),
                    maxSensorZoom: sensMax);

                return await SwitchLensInternalAsync(
                    targetLens.Id,
                    zoomOverride: (targetLens.Id, clampedTotal, hwZoom),
                    ct).ConfigureAwait(false);
            }
            finally
            {
                _zoomSwitchLock.Release();
            }
        }

        private async Task<MobileCameraCapabilities> SwitchLensInternalAsync(
            string lensId,
            (string LensId, float TotalZoom, float HwZoom)? zoomOverride,
            CancellationToken ct)
        {
            if (_manager == null || string.IsNullOrWhiteSpace(lensId)) return _capabilities;

            // Every pipeline open/close shares this gate, so an explicit flip cannot interleave with
            // a start, a stop, or the implicit switch that a new GL surface triggers. A switch that
            // was queued behind a stop must not resurrect a session the app has already closed.
            await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_cameraWanted)
                {
                    Log.Info("FujifierCamera", $"Lens switch '{lensId}' ignored: the camera session is stopped.");
                    return _capabilities;
                }

                return await SwitchLensCoreAsync(lensId, zoomOverride, ct).ConfigureAwait(false);
            }
            finally
            {
                _sessionGate.Release();
            }
        }

        private async Task<MobileCameraCapabilities> SwitchLensCoreAsync(
            string lensId,
            (string LensId, float TotalZoom, float HwZoom)? zoomOverride,
            CancellationToken ct)
        {
            RefreshCachedDisplayRotation();

            var lenses = GetLenses(forceRefresh: false);

            // CameraDevice was closed by a stop/loss (or was never opened): recover by building a
            // fresh pipeline around the requested lens instead of surfacing "already closed".
            if (_device == null || _session == null || _previewBuilder == null || _sessionLost)
            {
                Log.Info("FujifierCamera", $"Lens switch '{lensId}': the session was stopped or lost, reopening from a clean state.");
                _pendingZoomOverride = zoomOverride;
                if (_device != null || _session != null || _previewBuilder != null)
                {
                    _isClosing = true;
                    CloseCameraInternal();
                    await Task.Delay(60, ct).ConfigureAwait(false);
                }
                _isClosing = false;
                _sessionLost = false;
                lenses = GetLenses(forceRefresh: true);
                StartBackgroundThread();
                StartLevelSensor();
                await OpenCameraInternalAsync(lensId, lenses, ct).ConfigureAwait(false);
                if (_device == null || _session == null)
                {
                    _capabilities = new MobileCameraCapabilities { IsAvailable = false };
                }
                CapabilitiesChanged?.Invoke(_capabilities);
                return _capabilities;
            }

            var matchedLens = lenses.FirstOrDefault(l => string.Equals(l.Id, lensId, StringComparison.Ordinal));
            float targetTotalZoom = zoomOverride.HasValue && string.Equals(zoomOverride.Value.LensId, lensId, StringComparison.Ordinal)
                ? zoomOverride.Value.TotalZoom
                : (matchedLens?.ZoomRatio ?? 1.0f);

            // Zoom is carried by the repeating request (CONTROL_ZOOM_RATIO, or ScalerCropRegion on
            // devices without it), never by the output surfaces. A route that is already open on the
            // same camera + physical camera can therefore be reconfigured in place: no device close,
            // no capture-session rebuild, and the GPU viewfinder SurfaceTexture keeps receiving
            // frames. Only a real lens/physical-camera hop still needs a rebuild.
            bool hasRoute = _lensRoutes.TryGetValue(lensId, out var route);
            bool sameCamera = hasRoute && string.Equals(_activeCameraId, route.CameraId, StringComparison.Ordinal);
            bool sameRoute = sameCamera && string.Equals(_activePhysicalCameraId, route.PhysicalCameraId, StringComparison.Ordinal);
            if (hasRoute && sameCamera && !sameRoute &&
                string.Equals(_activeLensId, lensId, StringComparison.Ordinal) &&
                string.IsNullOrEmpty(_activePhysicalCameraId) &&
                !string.IsNullOrEmpty(route.PhysicalCameraId))
            {
                // The session already fell back to the logical camera for this lens after the physical
                // output profile failed once. Re-opening would fail the same way (and loop), so keep
                // the running session and let the zoom land on the logical camera instead.
                sameRoute = true;
            }

            // The single case that must still rebuild while the route matches: the camera is streaming
            // into the YUV ImageReader fallback and a GL viewfinder surface has become available.
            // Camera2 output surfaces can only be swapped by creating a new capture session.
            Surface? readyGpuSurface = _glView?.PreviewSurface;
            bool previewNeedsGpuUpgrade = readyGpuSurface is { IsValid: true } &&
                !ReferenceEquals(_activePreviewTargetSurface, readyGpuSurface);

            if (sameRoute && !previewNeedsGpuUpgrade)
            {
                ApplyZoomInPlace(lensId, route, targetTotalZoom, zoomOverride, lenses);
                return _capabilities;
            }

            _pendingZoomOverride = zoomOverride;
            _isClosing = true;
            CloseCameraInternal();
            await Task.Delay(60, ct).ConfigureAwait(false);
            _isClosing = false;
            StartBackgroundThread();
            await OpenCameraInternalAsync(lensId, lenses, ct).ConfigureAwait(false);
            if (_device == null || _session == null)
            {
                _capabilities = new MobileCameraCapabilities { IsAvailable = false };
            }
            CapabilitiesChanged?.Invoke(_capabilities);
            return _capabilities;
        }

        /// <summary>
        /// Reconfigures the running capture session for a lens route that is already open. Only the
        /// repeating request changes (<see cref="ConfigureBuilder"/> writes the new
        /// <c>CONTROL_ZOOM_RATIO</c> / <c>ScalerCropRegion</c>), so the device, the capture session and
        /// the preview surfaces (including the GL viewfinder SurfaceTexture) are all reused.
        /// Must be called with the session gate held (and, from a zoom write, <see cref="_zoomSwitchLock"/> too).
        /// </summary>
        private void ApplyZoomInPlace(
            string lensId,
            (string CameraId, float ZoomRatio, string? PhysicalCameraId, bool IsVirtualIsz) route,
            float targetTotalZoom,
            (string LensId, float TotalZoom, float HwZoom)? zoomOverride,
            List<CameraLensOption> lenses)
        {
            bool routeFlagsChanged = _activeIsVirtualIsz != route.IsVirtualIsz;

            _activeLensId = lensId;
            _activeZoomRatio = zoomOverride.HasValue && string.Equals(zoomOverride.Value.LensId, lensId, StringComparison.Ordinal)
                ? zoomOverride.Value.HwZoom
                : route.ZoomRatio;
            _activeTotalZoomRatio = targetTotalZoom;
            _activeIsVirtualIsz = route.IsVirtualIsz;
            _capabilities = CloneWithActiveLens(_capabilities, lensId, lenses, _gpuPreviewW, _gpuPreviewH, _activeTotalZoomRatio);

            // A zoom move inside the perceptual dead band does not warrant another SetRepeatingRequest;
            // the trailing apply below makes sure the value the user released on is still written.
            float lastApplied = Volatile.Read(ref _lastAppliedTotalZoom);
            bool zoomMovedEnough = float.IsNaN(lastApplied) ||
                MathF.Abs(targetTotalZoom - lastApplied) >= MathF.Max(ZoomApplyDeadBandFraction, MathF.Abs(lastApplied) * ZoomApplyDeadBandFraction);

            if (routeFlagsChanged || zoomMovedEnough)
            {
                ApplySettings(_lastSettings);
            }
            else
            {
                ScheduleDeferredZoomApply();
            }

            CapabilitiesChanged?.Invoke(_capabilities);
        }

        /// <summary>
        /// Writes the pending (sub-threshold) zoom once the gesture settles, without overriding a newer
        /// request that arrives in the meantime.
        /// </summary>
        private void ScheduleDeferredZoomApply()
        {
            int generation = Interlocked.Increment(ref _zoomApplyGeneration);
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(DeferredZoomApplyDelayMs).ConfigureAwait(false);
                    if (generation != Volatile.Read(ref _zoomApplyGeneration)) return;
                    if (_device == null || _session == null || _previewBuilder == null) return;

                    float lastApplied = Volatile.Read(ref _lastAppliedTotalZoom);
                    if (!float.IsNaN(lastApplied) &&
                        MathF.Abs(_activeTotalZoomRatio - lastApplied) <= MathF.Abs(lastApplied) * ZoomApplyDeadBandFraction)
                    {
                        return;
                    }

                    ApplySettings(_lastSettings);
                }
                catch (Exception ex)
                {
                    Log.Warn("FujifierCamera", $"Deferred zoom apply warning: {ex.Message}");
                }
            });
        }

        public void ApplySettings(MobileCameraSettings settings)
        {
            _lastSettings = settings;
            // A direct apply supersedes any deferred (sub-threshold) zoom write.
            Interlocked.Increment(ref _zoomApplyGeneration);
            lock (_sync)
            {
                if (_device == null || _session == null || _previewBuilder == null || _bgHandler == null)
                    return;

                try
                {
                    ConfigureBuilder(_previewBuilder, settings);
                    _session.SetRepeatingRequest(_previewBuilder.Build(), _repeatingCaptureCallback, _bgHandler);
                    Volatile.Write(ref _lastAppliedTotalZoom, _activeTotalZoomRatio);
                }
                catch (Exception ex)
                {
                    Log.Warn("FujifierCamera", $"ApplySettings warning: {ex.Message}");
                }
            }
        }

        private void PlayShutterSound()
        {
            try
            {
                if (_lastSettings?.ShutterSound == false) return;
                _shutterClick ??= new MediaActionSound();
                _shutterClick.Play(MediaActionSoundType.ShutterClick);
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"Shutter sound skipped: {ex.Message}");
            }
        }

        public async Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
        {
            TaskCompletionSource<CameraCaptureResult> tcs;
            FlashPrecaptureWait? precapture = null;
            lock (_sync)
            {
                if (_device == null || _session == null || _jpegReader == null || _bgHandler == null)
                {
                    return new CameraCaptureResult(false, ErrorMessage: _sessionLost
                        ? "Camera disconnected. Reopen the camera."
                        : "Camera is not active.");
                }

                tcs = new TaskCompletionSource<CameraCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                _captureTcs = tcs;
                _pendingCaptureResult = null;
                _pendingJpegBytes = null;
                _pendingRawImage?.Close();
                _pendingRawImage = null;
                _expectingRaw = captureRaw && _rawReader != null && _capabilities.SupportsRawCapture;

                try
                {
                    bool autoExposureActive = _lastSettings.AutoExposure ||
                        !_capabilities.SupportsManualIso || !_capabilities.SupportsManualShutter;
                    CameraFlashMode flashMode = CameraFlashPolicy.ResolveRequestMode(
                        CameraFlashRequestKind.StillCapture,
                        _lastSettings.FlashMode,
                        autoExposureActive,
                        _capabilities.SupportsFlash);

                    if (CameraFlashPolicy.RequiresPrecapture(CameraFlashRequestKind.StillCapture, flashMode))
                    {
                        precapture = new FlashPrecaptureWait();
                        _flashPrecaptureWait = precapture;
                        if (!TrySubmitFlashPrecaptureLocked(precapture))
                        {
                            // No usable preview target to meter on: skip precapture and take the still
                            // directly (the still request still carries the flash AE mode).
                            _flashPrecaptureWait = null;
                            precapture = null;
                        }
                    }

                    if (precapture == null)
                    {
                        SubmitStillCaptureLocked();
                    }
                    PlayShutterSound();
                }
                catch (Exception ex)
                {
                    _flashPrecaptureWait = null;
                    _captureTcs = null;
                    return new CameraCaptureResult(false, ErrorMessage: ex.Message);
                }
            }

            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            if (precapture != null)
            {
                try
                {
                    await precapture.Completion.Task
                        .WaitAsync(TimeSpan.FromMilliseconds(FlashPrecaptureTimeoutMs), ct)
                        .ConfigureAwait(false);
                }
                catch (System.TimeoutException)
                {
                    Log.Warn("FujifierCamera",
                        $"Flash precapture timed out after {FlashPrecaptureTimeoutMs} ms; capturing anyway.");
                }
                catch (System.OperationCanceledException)
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_flashPrecaptureWait, precapture)) _flashPrecaptureWait = null;
                    }
                    return await tcs.Task.ConfigureAwait(false);
                }

                lock (_sync)
                {
                    if (ReferenceEquals(_flashPrecaptureWait, precapture))
                    {
                        _flashPrecaptureWait = null;
                    }

                    if (_captureTcs == tcs)
                    {
                        try
                        {
                            SubmitStillCaptureLocked();
                        }
                        catch (Exception ex)
                        {
                            OnCaptureFailed(ex.Message);
                        }
                    }
                }
            }

            return await tcs.Task.ConfigureAwait(false);
        }

        /// <summary>Builds and submits the one-shot still request for the capture already armed in
        /// <see cref="_captureTcs"/>. The flash mode lives in the AE mode, never as a repeating
        /// FLASH_MODE_SINGLE request.</summary>
        private void SubmitStillCaptureLocked()
        {
            if (_device == null || _session == null || _jpegReader == null || _bgHandler == null)
            {
                throw new InvalidOperationException("Camera is not active.");
            }

            var captureBuilder = _device.CreateCaptureRequest(CameraTemplate.StillCapture);
            captureBuilder.AddTarget(_jpegReader.Surface!);
            if (_expectingRaw && _rawReader?.Surface != null)
            {
                captureBuilder.AddTarget(_rawReader.Surface);
            }

            ConfigureBuilder(captureBuilder, _lastSettings, requestKind: CameraFlashRequestKind.StillCapture);
            captureBuilder.Set(CaptureRequest.JpegOrientation!, ComputeStillCaptureOrientation());
            _session.Capture(captureBuilder.Build(), new CaptureDoneCallback(this), _bgHandler);
        }

        /// <summary>
        /// Starts the Camera2 AE precapture sequence for a still that can fire the flash. The
        /// repeating preview carries the same flash AE mode (never FLASH_MODE_SINGLE); this
        /// one-shot request adds the precapture trigger. The repeating-result callback completes
        /// <paramref name="wait"/> once AE reports convergence (or flash-required).
        /// </summary>
        private bool TrySubmitFlashPrecaptureLocked(FlashPrecaptureWait wait)
        {
            if (_device == null || _session == null || _bgHandler == null) return false;
            Surface? previewTarget = _activePreviewTargetSurface;
            if (previewTarget == null || !previewTarget.IsValid) return false;

            CaptureRequest.Builder builder = _device.CreateCaptureRequest(CameraTemplate.Preview);
            builder.AddTarget(previewTarget);
            ConfigureBuilder(builder, _lastSettings, requestKind: CameraFlashRequestKind.StillCapture);
            builder.Set(CaptureRequest.ControlAePrecaptureTrigger!, (int)ControlAEPrecaptureTrigger.Start);
            _session.Capture(builder.Build(), new FlashPrecaptureTriggerCallback(this, wait), _bgHandler);
            return true;
        }

        /// <summary>
        /// Repeating-preview result listener. Once the precapture trigger has been processed, AE
        /// reaching CONVERGED / FLASH_REQUIRED / LOCKED (or no reported AE state) releases the
        /// still capture; this mirrors Android's precapture guidance without blocking the camera
        /// thread, and <see cref="FlashPrecaptureTimeoutMs"/> bounds the wait.
        /// </summary>
        private void OnRepeatingCaptureCompleted(TotalCaptureResult result)
        {
            lock (_sync)
            {
                FlashPrecaptureWait? wait = _flashPrecaptureWait;
                if (wait == null || !wait.TriggerProcessed) return;

                int? aeState = ReadAeState(result);
                if (aeState == null ||
                    aeState == (int)ControlAEState.Converged ||
                    aeState == (int)ControlAEState.FlashRequired ||
                    aeState == (int)ControlAEState.Locked)
                {
                    _flashPrecaptureWait = null;
                    wait.Completion.TrySetResult(true);
                }
            }
        }

        private static int? ReadAeState(TotalCaptureResult result)
        {
            try
            {
                if (CaptureResult.ControlAeState != null &&
                    result.Get(CaptureResult.ControlAeState) is Java.Lang.Integer state)
                {
                    return state.IntValue();
                }
            }
            catch { }
            return null;
        }

        private void OnFlashPrecaptureTriggerCompleted(FlashPrecaptureWait wait)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_flashPrecaptureWait, wait)) return;
                wait.TriggerProcessed = true;
            }
        }

        private void OnFlashPrecaptureTriggerFailed(FlashPrecaptureWait wait, string reason)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_flashPrecaptureWait, wait)) return;
                _flashPrecaptureWait = null;
                wait.Completion.TrySetResult(false);
            }
            Log.Warn("FujifierCamera", $"Flash precapture trigger failed: {reason}");
        }

        private static float[]? GetCharFloatArray(CameraCharacteristics chars, CameraCharacteristics.Key? key)
        {
            if (key == null) return null;
            try
            {
                using var obj = chars.Get(key);
                if (obj == null || obj.Handle == IntPtr.Zero) return null;
                return JNIEnv.GetArray<float>(obj.Handle);
            }
            catch
            {
                return null;
            }
        }

        private static int[]? GetCharIntArray(CameraCharacteristics chars, CameraCharacteristics.Key? key)
        {
            if (key == null) return null;
            try
            {
                using var obj = chars.Get(key);
                if (obj == null || obj.Handle == IntPtr.Zero) return null;
                return JNIEnv.GetArray<int>(obj.Handle);
            }
            catch
            {
                return null;
            }
        }

        private void RefreshCachedDisplayRotation()
        {
            _cachedDisplayRotationDeg = ReadDisplayRotationDeg();
        }

        /// <summary>
        /// Reads the display rotation straight from the activity instead of the session cache.
        /// A session opened in portrait and then rotated to landscape must not keep subtracting the
        /// stale portrait rotation from the HUD horizon, nor draw a portrait-sized preview frame.
        /// Capture orientation still reads the session cache so JPEG/DNG output is unchanged.
        /// </summary>
        private int ReadDisplayRotationDeg()
        {
            try
            {
                var display = OperatingSystem.IsAndroidVersionAtLeast(30)
                    ? _activity.Display
                    : _activity.WindowManager?.DefaultDisplay;
                return display?.Rotation switch
                {
                    SurfaceOrientation.Rotation90 => 90,
                    SurfaceOrientation.Rotation180 => 180,
                    SurfaceOrientation.Rotation270 => 270,
                    _ => 0
                };
            }
            catch
            {
                return _cachedDisplayRotationDeg;
            }
        }

        private (int Width, int Height) GetDisplayPixelBounds()
        {
            try
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(30) && _activity.WindowManager?.CurrentWindowMetrics is { } wm)
                {
                    var b = wm.Bounds;
                    if (b.Width() > 0 && b.Height() > 0)
                    {
                        return (b.Width(), b.Height());
                    }
                }
                var dm = _activity.Resources?.DisplayMetrics;
                if (dm != null && dm.WidthPixels > 0 && dm.HeightPixels > 0)
                {
                    return (dm.WidthPixels, dm.HeightPixels);
                }
            }
            catch { }
            return (1920, 1440);
        }

        private static float Compute35mmEquivFocal(CameraCharacteristics chars, float focalMm)
        {
            try
            {
                if (chars.Get(CameraCharacteristics.SensorInfoPhysicalSize) is SizeF physSize &&
                    physSize.Width > 0.1f && physSize.Height > 0.1f)
                {
                    float sensorDiag = MathF.Sqrt(physSize.Width * physSize.Width + physSize.Height * physSize.Height);
                    if (sensorDiag > 0.1f)
                    {
                        return focalMm * (43.266615f / sensorDiag);
                    }
                }
            }
            catch { }
            return focalMm * 5.0f;
        }

        private static long GetPixelArrayArea(CameraCharacteristics chars)
        {
            try
            {
                if (chars.Get(CameraCharacteristics.SensorInfoActiveArraySize) is global::Android.Graphics.Rect active &&
                    active.Width() > 0 && active.Height() > 0)
                {
                    return (long)active.Width() * active.Height();
                }
                if (chars.Get(CameraCharacteristics.SensorInfoPixelArraySize) is Size sz &&
                    sz.Width > 0 && sz.Height > 0)
                {
                    return (long)sz.Width * sz.Height;
                }
            }
            catch { }
            return 0L;
        }

        private static (float MinZoom, float MaxZoom) GetZoomRatioRange(CameraCharacteristics chars)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30) && CameraCharacteristics.ControlZoomRatioRange != null)
            {
                try
                {
                    if (chars.Get(CameraCharacteristics.ControlZoomRatioRange) is global::Android.Util.Range zr)
                    {
                        float lo = (zr.Lower as Java.Lang.Float)?.FloatValue() ?? 1.0f;
                        float hi = (zr.Upper as Java.Lang.Float)?.FloatValue() ?? 1.0f;
                        if (lo > 0.1f && hi >= lo) return (lo, hi);
                    }
                }
                catch { }
            }
            return (1.0f, 1.0f);
        }

        /// <summary>
        /// Lens list for the current session. A full <see cref="EnumerateLenses"/> walks every camera id
        /// (plus the Samsung hidden ids) and each physical camera's characteristics, which is far too
        /// expensive to repeat for every pinch tick, so the result is cached until a physical output
        /// profile fails (which changes the routing) or the caller asks for a refresh.
        /// </summary>
        private List<CameraLensOption> GetLenses(bool forceRefresh)
        {
            if (_cachedLenses != null && !forceRefresh &&
                _cachedLensesFailedProfileCount == _failedPhysicalOutputProfiles.Count)
            {
                return _cachedLenses;
            }

            var lenses = EnumerateLenses();
            _cachedLenses = lenses;
            _cachedLensesFailedProfileCount = _failedPhysicalOutputProfiles.Count;
            return lenses;
        }

        private List<CameraLensOption> EnumerateLenses()
        {
            var result = new List<CameraLensOption>();
            _lensRoutes.Clear();
            if (_manager == null) return result;

            string[] baseIds;
            try
            {
                baseIds = _manager.GetCameraIdList() ?? Array.Empty<string>();
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"GetCameraIdList error: {ex.Message}");
                return result;
            }

            // Probe IDs 0..5 plus Samsung hidden camera IDs (52, 54, 56, 58) adapted from PhotonCamera
            // CameraDiscovery (Apache-2.0, https://github.com/bjzhou/PhotonCamera, pinned tag v1.29.2.3,
            // commit 666fb29acbcd306d5f3fea4eb82c5b3020b41eb); adapted/extended by us with our own
            // camera-characteristics filtering before the IDs are treated as camera candidates.
            var idCandidates = new List<string>(baseIds);
            for (int probe = 0; probe <= 5; probe++)
            {
                string pStr = probe.ToString();
                if (!idCandidates.Contains(pStr, StringComparer.Ordinal)) idCandidates.Add(pStr);
            }
            bool isSamsung = (Build.Manufacturer ?? string.Empty).Contains("samsung", StringComparison.OrdinalIgnoreCase);
            if (isSamsung)
            {
                foreach (int sId in new[] { 52, 54, 56, 58 })
                {
                    string sStr = sId.ToString();
                    if (!idCandidates.Contains(sStr, StringComparer.Ordinal)) idCandidates.Add(sStr);
                }
            }

            var compatible = new List<(string Id, CameraCharacteristics Chars, bool IsFront, float FocalMm, float Equiv35Mm, float Aperture, long Area, int[]? Caps)>();
            foreach (string id in idCandidates)
            {
                try
                {
                    var chars = _manager.GetCameraCharacteristics(id);
                    int[]? caps = GetCharIntArray(chars, CameraCharacteristics.RequestAvailableCapabilities);
                    if (caps != null && caps.Length > 0 && !caps.Contains((int)RequestAvailableCapabilities.BackwardCompatible))
                    {
                        continue;
                    }

                    var map = chars.Get(CameraCharacteristics.ScalerStreamConfigurationMap) as StreamConfigurationMap;
                    var yuvSizes = map?.GetOutputSizes((int)ImageFormatType.Yuv420888);
                    if (yuvSizes == null || yuvSizes.Length == 0)
                    {
                        continue;
                    }

                    int facing = (chars.Get(CameraCharacteristics.LensFacing) as Java.Lang.Integer)?.IntValue() ?? (int)LensFacing.Back;
                    bool isFront = facing == (int)LensFacing.Front;

                    float[]? focals = GetCharFloatArray(chars, CameraCharacteristics.LensInfoAvailableFocalLengths);
                    float focal = focals is { Length: > 0 } ? focals[0] : 4.5f;
                    float[]? apertures = GetCharFloatArray(chars, CameraCharacteristics.LensInfoAvailableApertures);
                    float ap = apertures is { Length: > 0 } ? apertures[0] : 1.8f;
                    float equiv35 = Compute35mmEquivFocal(chars, focal);
                    long area = GetPixelArrayArea(chars);

                    compatible.Add((id, chars, isFront, focal, equiv35, ap, area, caps));
                }
                catch (Exception ex)
                {
                    Log.Warn("FujifierCamera", $"Skipping camera id {id}: {ex.Message}");
                }
            }

            // 1. Back Cameras: prefer primary LogicalMultiCamera + ControlZoomRatio routing so ultra-wide & telephoto work reliably on Samsung/Android HALs
            var backCandidates = compatible.Where(c => !c.IsFront).ToList();
            var coveredPhysicalIds = new HashSet<string>(StringComparer.Ordinal);
            var backLenses = new List<(CameraLensOption Option, float SortZoom)>();

            var primaryLogical = backCandidates.FirstOrDefault(c =>
                OperatingSystem.IsAndroidVersionAtLeast(28) &&
                c.Caps != null &&
                c.Caps.Contains((int)RequestAvailableCapabilities.LogicalMultiCamera) &&
                c.Chars.PhysicalCameraIds.Count > 1);
            _logicalMultiCameraId = primaryLogical.Id;

            float mainEquivReference = primaryLogical.Equiv35Mm > 1f
                ? primaryLogical.Equiv35Mm
                : (backCandidates.Count > 0 ? backCandidates[0].Equiv35Mm : 24f);

            if (!string.IsNullOrEmpty(primaryLogical.Id))
            {
                var (minZoom, maxZoom) = GetZoomRatioRange(primaryLogical.Chars);
                if (OperatingSystem.IsAndroidVersionAtLeast(30) && maxZoom > minZoom + 0.05f)
                {
                    var physInfos = new List<(string PhysId, float FocalMm, float Equiv35Mm, float Aperture, long Area)>();
                    foreach (string physId in primaryLogical.Chars.PhysicalCameraIds)
                    {
                        if (string.IsNullOrWhiteSpace(physId)) continue;
                        coveredPhysicalIds.Add(physId);
                        try
                        {
                            var pChars = _manager.GetCameraCharacteristics(physId);
                            float[]? pFocals = GetCharFloatArray(pChars, CameraCharacteristics.LensInfoAvailableFocalLengths);
                            float pFocal = pFocals is { Length: > 0 } ? pFocals[0] : primaryLogical.FocalMm;
                            float[]? pAps = GetCharFloatArray(pChars, CameraCharacteristics.LensInfoAvailableApertures);
                            float pAp = pAps is { Length: > 0 } ? pAps[0] : primaryLogical.Aperture;
                            float pEquiv = Compute35mmEquivFocal(pChars, pFocal);
                            long pArea = GetPixelArrayArea(pChars);
                            physInfos.Add((physId, pFocal, pEquiv, pAp, pArea));
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("FujifierCamera", $"Physical camera {physId} inspect warning: {ex.Message}");
                        }
                    }

                    if (physInfos.Count > 0)
                    {
                        // Identify the 1x main lens (closest to logical camera's default focal length / ~24mm)
                        var mainPhys = physInfos
                            .OrderBy(p => Math.Abs(p.FocalMm - primaryLogical.FocalMm))
                            .ThenByDescending(p => p.Area)
                            .First();
                        float mainEquiv = Math.Max(1f, mainPhys.Equiv35Mm);
                        mainEquivReference = mainEquiv;

                        // Deduplicate physical lenses with nearly identical FOV (e.g. 50MP vs 12MP binned entries)
                        var distinctPhys = new List<(string PhysId, float FocalMm, float Equiv35Mm, float Aperture, float ZoomRatio)>();
                        foreach (var p in physInfos.OrderBy(x => x.Equiv35Mm))
                        {
                            float rawZoom = p.Equiv35Mm / mainEquiv;
                            if (rawZoom >= 0.85f && rawZoom <= 1.25f) rawZoom = 1.0f;
                            else if (rawZoom < 0.85f) rawZoom = Math.Max(minZoom, MathF.Round(rawZoom, 1));
                            else
                            {
                                float roundedInt = MathF.Round(rawZoom);
                                rawZoom = Math.Abs(rawZoom - roundedInt) <= 0.25f ? roundedInt : MathF.Round(rawZoom, 1);
                                rawZoom = Math.Min(maxZoom, rawZoom);
                            }

                            if (rawZoom < minZoom * 0.90f || rawZoom > maxZoom * 1.05f)
                            {
                                continue;
                            }
                            float clampedZoom = Math.Clamp(rawZoom, minZoom, maxZoom);
                            if (distinctPhys.Any(d => Math.Abs(d.ZoomRatio - clampedZoom) < 0.15f))
                            {
                                continue;
                            }
                            distinctPhys.Add((p.PhysId, p.FocalMm, p.Equiv35Mm, p.Aperture, clampedZoom));
                        }

                        // Ensure 1x main is always present
                        if (!distinctPhys.Any(d => Math.Abs(d.ZoomRatio - 1.0f) < 0.1f))
                        {
                            distinctPhys.Add((primaryLogical.Id, primaryLogical.FocalMm, mainEquiv, primaryLogical.Aperture, 1.0f));
                        }

                        // If ultra-wide minZoom < 0.85 is supported by logical camera even if physical ID wasn't exposed, add 0.6x
                        if (minZoom < 0.85f && !distinctPhys.Any(d => d.ZoomRatio < 0.85f))
                        {
                            float uwZoom = MathF.Round(minZoom, 1);
                            distinctPhys.Add((primaryLogical.Id, primaryLogical.FocalMm * uwZoom, mainEquiv * uwZoom, 2.2f, uwZoom));
                        }

                        foreach (var d in distinctPhys.OrderBy(x => x.ZoomRatio))
                        {
                            string routeId = Math.Abs(d.ZoomRatio - 1.0f) < 0.02f
                                ? primaryLogical.Id
                                : $"{primaryLogical.Id}@z{d.ZoomRatio:0.##}";
                            string label = CameraZoomHelper.FormatLensMultiplierLabel(d.ZoomRatio);
                            string? physicalId = d.ZoomRatio < 0.95f && !string.Equals(d.PhysId, primaryLogical.Id, StringComparison.Ordinal)
                                ? d.PhysId
                                : null;
                            if (physicalId != null && _failedPhysicalOutputProfiles.Contains($"{primaryLogical.Id}|{physicalId}"))
                            {
                                physicalId = null;
                            }
                            float routeZoom = physicalId != null ? 1.0f : d.ZoomRatio;
                            _lensRoutes[routeId] = (primaryLogical.Id, routeZoom, physicalId, false);
                            backLenses.Add((new CameraLensOption(routeId, label, false, d.FocalMm, d.Aperture, IsVirtualIsz: false, ZoomRatio: d.ZoomRatio), d.ZoomRatio));
                        }

                        // Add In-Sensor Zoom (ISZ) 2x virtual lens on high-res main sensor if not already a dedicated ~2x optical lens
                        if (!backLenses.Any(b => Math.Abs(b.SortZoom - 2.0f) < 0.35f) && maxZoom >= 2.0f)
                        {
                            string iszId = $"{primaryLogical.Id}@isz2";
                            _lensRoutes[iszId] = (primaryLogical.Id, 2.0f, null, true);
                            backLenses.Add((new CameraLensOption(iszId, "2x", false, primaryLogical.FocalMm * 2f, primaryLogical.Aperture, IsVirtualIsz: true, ZoomRatio: 2.0f), 2.0f));
                        }

                        coveredPhysicalIds.Add(primaryLogical.Id);
                    }
                }
            }

            // Add any standalone back cameras not already covered by the primary logical multi-camera
            foreach (var c in backCandidates)
            {
                if (coveredPhysicalIds.Contains(c.Id)) continue;
                // Also skip standalone back cameras whose 35mm-equiv FOV matches an already-routed logical zoom lens
                if (backLenses.Count > 0 && backLenses.Any(b => Math.Abs(b.Option.FocalLengthMm - c.FocalMm) < 0.35f && Math.Abs(b.Option.ApertureFStop - c.Aperture) < 0.25f))
                {
                    continue;
                }

                float estZoom = backLenses.Count > 0
                    ? c.Equiv35Mm / Math.Max(1f, mainEquivReference)
                    : 1.0f;
                if (estZoom >= 0.85f && estZoom <= 1.15f)
                {
                    estZoom = 1.0f;
                }
                else if (estZoom > 1.15f)
                {
                    float rInt = MathF.Round(estZoom);
                    estZoom = MathF.Abs(estZoom - rInt) <= 0.25f ? rInt : MathF.Round(estZoom, 1);
                }
                else
                {
                    estZoom = MathF.Round(estZoom, 1);
                }
                string label = CameraZoomHelper.FormatLensMultiplierLabel(estZoom);
                _lensRoutes[c.Id] = (c.Id, 0f, null, false);
                backLenses.Add((new CameraLensOption(c.Id, label, false, c.FocalMm, c.Aperture, IsVirtualIsz: false, ZoomRatio: estZoom), estZoom));
            }

            // Ensure an ISZ 2x option is also offered on single-sensor / standalone main cameras >= 12MP
            if (!backLenses.Any(b => Math.Abs(b.SortZoom - 2.0f) < 0.35f) && backLenses.Count > 0)
            {
                var mainBack = backCandidates.FirstOrDefault(c => c.Id == backLenses[0].Option.Id);
                if (!string.IsNullOrEmpty(mainBack.Id) && mainBack.Area >= 12_000_000L)
                {
                    string iszId = $"{mainBack.Id}@isz2";
                    _lensRoutes[iszId] = (mainBack.Id, 2.0f, null, true);
                    backLenses.Add((new CameraLensOption(iszId, "2x", false, mainBack.FocalMm * 2f, mainBack.Aperture, IsVirtualIsz: true, ZoomRatio: 2.0f), 2.0f));
                }
            }

            foreach (var b in backLenses.OrderBy(x => x.SortZoom))
            {
                result.Add(b.Option);
            }

            // 2. Front Cameras: deduplicate wide vs normal cropped modes of the same sensor (e.g. Samsung front IDs 1 & 3)
            var frontCandidates = compatible.Where(c => c.IsFront).ToList();
            var dedupedFront = new List<(string Id, CameraCharacteristics Chars, bool IsFront, float FocalMm, float Equiv35Mm, float Aperture, long Area, int[]? Caps)>();
            foreach (var fc in frontCandidates.OrderByDescending(f => f.Area).ThenBy(f => GetZoomRatioRange(f.Chars).MinZoom))
            {
                bool sameSensor = dedupedFront.Any(existing =>
                    Math.Abs(existing.FocalMm - fc.FocalMm) < 0.25f &&
                    Math.Abs(existing.Aperture - fc.Aperture) < 0.25f);
                if (!sameSensor)
                {
                    dedupedFront.Add(fc);
                }
            }

            // Keep the primary (highest resolution / widest) front camera first, and label any distinct secondary (e.g. inner UDC) distinctly
            for (int i = 0; i < dedupedFront.Count; i++)
            {
                var fc = dedupedFront[i];
                var (fMinZoom, _) = GetZoomRatioRange(fc.Chars);
                float frontZoom = fMinZoom < 0.95f ? fMinZoom : 0f;
                string label = i == 0 ? "Front" : $"Front {i + 1}";
                _lensRoutes[fc.Id] = (fc.Id, frontZoom, null, false);
                result.Add(new CameraLensOption(fc.Id, label, true, fc.FocalMm, fc.Aperture, IsVirtualIsz: false, ZoomRatio: frontZoom > 0f ? frontZoom : 1.0f));
            }

            return result;
        }

        private async Task OpenCameraInternalAsync(string lensId, List<CameraLensOption> lenses, CancellationToken ct)
        {
            if (_manager == null || _bgHandler == null) return;
            int openGeneration = Volatile.Read(ref _openGeneration);

            var route = _lensRoutes.TryGetValue(lensId, out var r)
                ? r
                : (CameraId: lensId, ZoomRatio: 0f, PhysicalCameraId: (string?)null, IsVirtualIsz: false);

            var matchedLensOpt = lenses.FirstOrDefault(l => string.Equals(l.Id, lensId, StringComparison.Ordinal));
            _activeLensId = lensId;
            _activeCameraId = route.CameraId;
            _activePhysicalCameraId = route.PhysicalCameraId;
            _activeZoomRatio = route.ZoomRatio;
            _activeTotalZoomRatio = matchedLensOpt?.ZoomRatio ?? 1.0f;
            _activeIsVirtualIsz = route.IsVirtualIsz;

            var zoomOv = _pendingZoomOverride;
            _pendingZoomOverride = null;
            if (zoomOv.HasValue && string.Equals(zoomOv.Value.LensId, lensId, StringComparison.Ordinal))
            {
                _activeTotalZoomRatio = zoomOv.Value.TotalZoom;
                _activeZoomRatio = zoomOv.Value.HwZoom;
            }
            _activeChars = _manager.GetCameraCharacteristics(_activeCameraId);
            _physicalChars = _activeChars;
            if (!string.IsNullOrEmpty(_activePhysicalCameraId))
            {
                try { _physicalChars = _manager.GetCameraCharacteristics(_activePhysicalCameraId); } catch { _physicalChars = _activeChars; }
            }
            var capChars = _physicalChars ?? _activeChars;
            _sensorOrientation = (capChars.Get(CameraCharacteristics.SensorOrientation) as Java.Lang.Integer)?.IntValue() ?? 90;
            int facing = (_activeChars.Get(CameraCharacteristics.LensFacing) as Java.Lang.Integer)?.IntValue() ?? (int)LensFacing.Back;
            _isFront = facing == (int)LensFacing.Front;

            _capabilities = BuildCapabilities(lensId, capChars, lenses);

            var map = capChars.Get(CameraCharacteristics.ScalerStreamConfigurationMap) as StreamConfigurationMap
                ?? (_activeChars.Get(CameraCharacteristics.ScalerStreamConfigurationMap) as StreamConfigurationMap);
            var burstConfig = PickJpegBurstConfiguration(map);
            Size jpegSize = PickBestSize(map?.GetOutputSizes((int)ImageFormatType.Jpeg), maxW: 4096, maxH: 3072) ?? new Size(1920, 1080);
            double sensorAspect = jpegSize.Height > 0 ? (double)jpegSize.Width / jpegSize.Height : (4.0 / 3.0);
            if (capChars.Get(CameraCharacteristics.SensorInfoActiveArraySize) is global::Android.Graphics.Rect activeRect &&
                activeRect.Width() > 0 && activeRect.Height() > 0)
            {
                sensorAspect = (double)activeRect.Width() / activeRect.Height();
                var aspectMatchedJpeg = PickBestSizeMatchingAspect(map?.GetOutputSizes((int)ImageFormatType.Jpeg), maxW: 4096, maxH: 3072, targetAspect: sensorAspect);
                if (aspectMatchedJpeg != null) jpegSize = aspectMatchedJpeg;
            }

            // Wait briefly for GL viewfinder SurfaceTexture even if UI host is still attaching/laying out
            Surface? gpuSurface = _glView?.PreviewSurface;
            if (Fujify.Controls.CameraViewfinderPlatformBridge.IsGpuViewfinderSupported && (gpuSurface == null || !gpuSurface.IsValid))
            {
                var tcs = new TaskCompletionSource<Surface?>(TaskCreationOptions.RunContinuationsAsynchronously);
                _glSurfaceTcs = tcs;
                // Re-check in case surface became ready right before assigning _glSurfaceTcs
                var alreadyReady = _glView?.PreviewSurface;
                if (alreadyReady is { IsValid: true })
                {
                    tcs.TrySetResult(alreadyReady);
                }
                var completed = await Task.WhenAny(tcs.Task, Task.Delay(1500, ct)).ConfigureAwait(false);
                if (completed == tcs.Task && tcs.Task.IsCompletedSuccessfully)
                {
                    gpuSurface = tcs.Task.Result;
                }
                else
                {
                    gpuSurface = _glView?.PreviewSurface;
                }
            }
            bool useGpuPreview = gpuSurface != null && gpuSurface.IsValid && _glView != null;

            Size[]? streamPool = useGpuPreview
                ? (map?.GetOutputSizes(Java.Lang.Class.FromType(typeof(SurfaceTexture))) ?? map?.GetOutputSizes((int)ImageFormatType.Yuv420888))
                : map?.GetOutputSizes((int)ImageFormatType.Yuv420888);

            // Cap GPU preview to Camera2 mandatory PREVIEW bounds (<= 1920x1080, i.e. 1440x1080 for 4:3)
            // so concurrent JPEG + RAW_SENSOR + physical-lens streams never exceed HAL limits.
            // The persisted PreviewQuality level only tightens these caps for the preview stream.
            var (maxPreviewW, maxPreviewH) = GetPreviewSizeCaps(useGpuPreview);

            Size previewSize = PickBestSizeMatchingAspect(streamPool, maxW: maxPreviewW, maxH: maxPreviewH, targetAspect: sensorAspect)
                ?? PickBestSize(streamPool, maxW: maxPreviewW, maxH: maxPreviewH)
                ?? new Size(useGpuPreview ? 1440 : 640, useGpuPreview ? 1080 : 480);

            Size? rawSize = _capabilities.SupportsRawCapture ? PickLargestSize(map?.GetOutputSizes((int)ImageFormatType.RawSensor)) : null;

            _jpegListener = new StillJpegListener(this);
            _rawListener = new StillRawListener(this);

            Surface previewTargetSurface;
            if (useGpuPreview && _glView != null && gpuSurface != null)
            {
                ApplyPreviewGeometry(previewSize.Width, previewSize.Height);
                previewTargetSurface = gpuSurface;
            }
            else
            {
                _previewListener = new PreviewListener(this);
                _previewReader = ImageReader.NewInstance(previewSize.Width, previewSize.Height, ImageFormatType.Yuv420888, 4);
                _previewReader.SetOnImageAvailableListener(_previewListener, _bgHandler);
                previewTargetSurface = _previewReader.Surface!;
            }
            _activePreviewTargetSurface = previewTargetSurface;

            _jpegReader = ImageReader.NewInstance(jpegSize.Width, jpegSize.Height, ImageFormatType.Jpeg, 2);
            _jpegReader.SetOnImageAvailableListener(_jpegListener, _bgHandler);

            if (rawSize != null)
            {
                try
                {
                    _rawReader = ImageReader.NewInstance(rawSize.Width, rawSize.Height, ImageFormatType.RawSensor, 4);
                    _rawReader.SetOnImageAvailableListener(_rawListener, _bgHandler);
                }
                catch
                {
                    try
                    {
                        _rawReader = ImageReader.NewInstance(rawSize.Width, rawSize.Height, ImageFormatType.RawSensor, 1);
                        _rawReader.SetOnImageAvailableListener(_rawListener, _bgHandler);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("FujifierCamera", $"RAW ImageReader disabled: {ex.Message}");
                        _rawReader = null;
                        _capabilities = CloneWithoutRaw(_capabilities);
                    }
                }
            }

            if (burstConfig is { } burst)
            {
                try
                {
                    _jpegBurstReader = ImageReader.NewInstance(burst.Size.Width, burst.Size.Height, burst.ImageFormat, JpegBurstMaxFrames);
                    _jpegBurstListener = new JpegBurstListener(this);
                    _jpegBurstReader.SetOnImageAvailableListener(_jpegBurstListener, _bgHandler);
                    _jpegBurstSourceFormat = burst.SourceFormat;
                }
                catch (Exception ex)
                {
                    Log.Warn("FujifierCamera", $"JPEG burst ImageReader disabled: {ex.Message}");
                    try { _jpegBurstReader?.Close(); } catch { }
                    _jpegBurstReader = null;
                    _jpegBurstListener = null;
                    _capabilities = CloneWithoutJpegBurst(_capabilities);
                }
            }

            var openTcs = new TaskCompletionSource<CameraDevice?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _manager.OpenCamera(_activeCameraId, new DeviceStateCallback(openTcs, this), _bgHandler);

            using var reg = ct.Register(() => openTcs.TrySetCanceled(ct));
            CameraDevice? openedDevice = await openTcs.Task.ConfigureAwait(false);

            // A close tore the pipeline down while this open was in flight (session lost, a
            // superseding switch or stop): drop the device this open just produced. Closing it here, instead of
            // through CloseCameraInternal, keeps a stale open from closing the device that the next
            // open has just published.
            if (Volatile.Read(ref _openGeneration) != openGeneration || _isClosing || ct.IsCancellationRequested)
            {
                try { openedDevice?.Close(); } catch { }
                return;
            }
            _device = openedDevice;
            if (_device == null) return;

            // If GL SurfaceTexture finished initializing while CameraDevice was opening, upgrade before creating session
            if (!useGpuPreview && _glView?.PreviewSurface is { IsValid: true } lateSurf)
            {
                useGpuPreview = true;
                try { _previewReader?.Close(); } catch { }
                _previewReader = null;
                _previewListener = null;

                Size[]? gpuPool = map?.GetOutputSizes(Java.Lang.Class.FromType(typeof(SurfaceTexture)))
                    ?? map?.GetOutputSizes((int)ImageFormatType.Yuv420888);
                streamPool = gpuPool;
                var (lateMaxW, lateMaxH) = GetPreviewSizeCaps(gpu: true);
                previewSize = PickBestSizeMatchingAspect(gpuPool, maxW: lateMaxW, maxH: lateMaxH, targetAspect: sensorAspect)
                    ?? PickBestSize(gpuPool, maxW: lateMaxW, maxH: lateMaxH)
                    ?? new Size(1440, 1080);
                ApplyPreviewGeometry(previewSize.Width, previewSize.Height);
                previewTargetSurface = lateSurf;
                _activePreviewTargetSurface = lateSurf;
            }

            var baseSurfaces = new List<Surface> { previewTargetSurface, _jpegReader.Surface! };
            var allSurfaces = new List<Surface>(baseSurfaces);
            if (_rawReader?.Surface != null) allSurfaces.Add(_rawReader.Surface);
            var surfacesWithoutJpegBurst = new List<Surface>(allSurfaces);
            if (_jpegBurstReader?.Surface != null) allSurfaces.Add(_jpegBurstReader.Surface);

            try
            {
                if (_jpegBurstReader != null)
                {
                    try
                    {
                        _session = await CreateCaptureSessionWithFallbackAsync(_device, allSurfaces, _activePhysicalCameraId, ct).ConfigureAwait(false);
                    }
                    catch when (!ct.IsCancellationRequested && !_isClosing)
                    {
                        Log.Warn("FujifierCamera", "Retrying Camera2 capture session without the JPEG burst surface.");
                        try { _jpegBurstReader.Close(); } catch { }
                        _jpegBurstReader = null;
                        _jpegBurstListener = null;
                        _capabilities = CloneWithoutJpegBurst(_capabilities);
                        _session = await CreateCaptureSessionWithFallbackAsync(_device, surfacesWithoutJpegBurst, _activePhysicalCameraId, ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    _session = await CreateCaptureSessionWithFallbackAsync(_device, surfacesWithoutJpegBurst, _activePhysicalCameraId, ct).ConfigureAwait(false);
                }
            }
            catch when (_rawReader != null && !ct.IsCancellationRequested && !_isClosing)
            {
                bool steppedDownPreview = false;
                if (useGpuPreview && _glView != null && (previewSize.Width > 1920 || previewSize.Height > 1080))
                {
                    Size boundedPreview = PickBestSizeMatchingAspect(streamPool, maxW: 1920, maxH: 1080, targetAspect: sensorAspect)
                        ?? PickBestSize(streamPool, maxW: 1920, maxH: 1080)
                        ?? new Size(1440, 1080);
                    if (boundedPreview.Width < previewSize.Width || boundedPreview.Height < previewSize.Height)
                    {
                        previewSize = boundedPreview;
                        ApplyPreviewGeometry(previewSize.Width, previewSize.Height);
                        try
                        {
                            _session = await CreateCaptureSessionWithFallbackAsync(_device, surfacesWithoutJpegBurst, _activePhysicalCameraId, ct).ConfigureAwait(false);
                            steppedDownPreview = _session != null;
                        }
                        catch { steppedDownPreview = false; }
                    }
                }

                if (!steppedDownPreview)
                {
                    Log.Warn("FujifierCamera", "Retrying Camera2 capture session without RAW surface.");
                    try { _rawReader.Close(); } catch { }
                    _rawReader = null;
                    _capabilities = CloneWithoutRaw(_capabilities);
                    try
                    {
                        _session = await CreateCaptureSessionWithFallbackAsync(_device, baseSurfaces, _activePhysicalCameraId, ct).ConfigureAwait(false);
                    }
                    catch when (!string.IsNullOrEmpty(_activePhysicalCameraId) && !ct.IsCancellationRequested && !_isClosing)
                    {
                        Log.Warn("FujifierCamera", $"Retrying Camera2 capture session without physical camera override '{_activePhysicalCameraId}'.");
                        _failedPhysicalOutputProfiles.Add($"{_activeCameraId}|{_activePhysicalCameraId}");
                        _activePhysicalCameraId = null;
                        _physicalChars = _activeChars;
                        if (_activeChars != null)
                        {
                            var (minZoom, _) = GetZoomRatioRange(_activeChars);
                            if (minZoom > 0f && minZoom < 1.0f) _activeZoomRatio = minZoom;
                        }
                        _session = await CreateCaptureSessionWithFallbackAsync(_device, baseSurfaces, null, ct).ConfigureAwait(false);
                    }
                }
            }
            catch when (!string.IsNullOrEmpty(_activePhysicalCameraId) && !ct.IsCancellationRequested && !_isClosing)
            {
                Log.Warn("FujifierCamera", $"Retrying Camera2 capture session without physical camera override '{_activePhysicalCameraId}'.");
                _failedPhysicalOutputProfiles.Add($"{_activeCameraId}|{_activePhysicalCameraId}");
                _activePhysicalCameraId = null;
                _physicalChars = _activeChars;
                if (_activeChars != null)
                {
                    var (minZoom, _) = GetZoomRatioRange(_activeChars);
                    if (minZoom > 0f && minZoom < 1.0f) _activeZoomRatio = minZoom;
                }
                _session = await CreateCaptureSessionWithFallbackAsync(_device, baseSurfaces, null, ct).ConfigureAwait(false);
            }

            if (Volatile.Read(ref _openGeneration) != openGeneration)
            {
                try { _session?.Close(); } catch { }
                _session = null;
                return;
            }

            if (_session != null && _device != null && !_isClosing && !ct.IsCancellationRequested)
            {
                _previewBuilder = _device.CreateCaptureRequest(CameraTemplate.Preview);
                _previewBuilder.AddTarget(previewTargetSurface);
                ConfigureBuilder(_previewBuilder, _lastSettings);
                _session.SetRepeatingRequest(_previewBuilder.Build(), _repeatingCaptureCallback, _bgHandler);
                Interlocked.Increment(ref _zoomApplyGeneration);
                Volatile.Write(ref _lastAppliedTotalZoom, _activeTotalZoomRatio);
                _capabilities = CloneWithActiveLens(
                    _capabilities,
                    _activeLensId,
                    lenses,
                    _gpuPreviewW,
                    _gpuPreviewH,
                    _activeTotalZoomRatio);

                if (_glView?.PreviewSurface is { IsValid: true } newestSurf &&
                    !ReferenceEquals(_activePreviewTargetSurface, newestSurf))
                {
                    _ = Task.Run(async () =>
                    {
                        try { await SwitchLensAsync(_activeLensId); } catch { }
                    });
                }
            }
        }

        private async Task<CameraCaptureSession?> CreateCaptureSessionWithFallbackAsync(
            CameraDevice device,
            List<Surface> surfaces,
            string? physicalCameraId,
            CancellationToken ct)
        {
            var sessionTcs = new TaskCompletionSource<CameraCaptureSession?>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = ct.Register(() => sessionTcs.TrySetCanceled(ct));

            if (OperatingSystem.IsAndroidVersionAtLeast(28))
            {
                var outputs = new JavaList<OutputConfiguration>();
                foreach (var s in surfaces)
                {
                    var cfg = new OutputConfiguration(s);
                    if (!string.IsNullOrEmpty(physicalCameraId))
                    {
                        cfg.SetPhysicalCameraId(physicalCameraId);
                    }
                    outputs.Add(cfg);
                }
                _sessionExecutor ??= Executors.NewSingleThreadExecutor();
                var config = new SessionConfiguration(
                    (int)SessionType.Regular,
                    outputs,
                    _sessionExecutor!,
                    new CaptureSessionCallback(sessionTcs));
                device.CreateCaptureSession(config);
            }
            else
            {
#pragma warning disable CS0618
                device.CreateCaptureSession(surfaces, new CaptureSessionCallback(sessionTcs), _bgHandler);
#pragma warning restore CS0618
            }

            return await sessionTcs.Task.ConfigureAwait(false);
        }

        private static MobileCameraCapabilities CloneWithActiveLens(
            MobileCameraCapabilities src,
            string activeLensId,
            List<CameraLensOption> lenses,
            int? previewW = null,
            int? previewH = null,
            float? currentZoomRatio = null) => new()
        {
            IsAvailable = src.IsAvailable,
            SupportsManualIso = src.SupportsManualIso,
            MinIso = src.MinIso,
            MaxIso = src.MaxIso,
            SupportsManualShutter = src.SupportsManualShutter,
            MinShutterSeconds = src.MinShutterSeconds,
            MaxShutterSeconds = src.MaxShutterSeconds,
            SupportsVariableAperture = src.SupportsVariableAperture,
            AvailableApertures = src.AvailableApertures,
            CurrentApertureFStop = src.CurrentApertureFStop,
            SupportsExposureCompensation = src.SupportsExposureCompensation,
            MinEvBias = src.MinEvBias,
            MaxEvBias = src.MaxEvBias,
            EvBiasStep = src.EvBiasStep,
            SupportsManualWhiteBalance = src.SupportsManualWhiteBalance,
            SupportsManualFocus = src.SupportsManualFocus,
            MinimumFocusDistanceDiopters = src.MinimumFocusDistanceDiopters,
            SupportsRawCapture = src.SupportsRawCapture,
            SupportsFlash = src.SupportsFlash,
            SupportsLinearTonemap = src.SupportsLinearTonemap,
            SupportsJpegBurst = src.SupportsJpegBurst,
            MaxJpegBurstFrames = src.MaxJpegBurstFrames,
            JpegBurstSourceFormat = src.JpegBurstSourceFormat,
            SupportsStabilization = src.SupportsStabilization,
            Video = src.Video,
            Lenses = lenses,
            ActiveLensId = activeLensId,
            MinZoomRatio = src.MinZoomRatio,
            MaxZoomRatio = src.MaxZoomRatio,
            CurrentZoomRatio = currentZoomRatio ?? src.CurrentZoomRatio,
            PreviewWidth = previewW is > 0 ? previewW.Value : src.PreviewWidth,
            PreviewHeight = previewH is > 0 ? previewH.Value : src.PreviewHeight
        };

        private static MobileCameraCapabilities CloneWithoutRaw(MobileCameraCapabilities src) => new()
        {
            IsAvailable = src.IsAvailable,
            SupportsManualIso = src.SupportsManualIso,
            MinIso = src.MinIso,
            MaxIso = src.MaxIso,
            SupportsManualShutter = src.SupportsManualShutter,
            MinShutterSeconds = src.MinShutterSeconds,
            MaxShutterSeconds = src.MaxShutterSeconds,
            SupportsVariableAperture = src.SupportsVariableAperture,
            AvailableApertures = src.AvailableApertures,
            CurrentApertureFStop = src.CurrentApertureFStop,
            SupportsExposureCompensation = src.SupportsExposureCompensation,
            MinEvBias = src.MinEvBias,
            MaxEvBias = src.MaxEvBias,
            EvBiasStep = src.EvBiasStep,
            SupportsManualWhiteBalance = src.SupportsManualWhiteBalance,
            SupportsManualFocus = src.SupportsManualFocus,
            MinimumFocusDistanceDiopters = src.MinimumFocusDistanceDiopters,
            SupportsRawCapture = false,
            SupportsFlash = src.SupportsFlash,
            SupportsLinearTonemap = src.SupportsLinearTonemap,
            SupportsJpegBurst = src.SupportsJpegBurst,
            MaxJpegBurstFrames = src.MaxJpegBurstFrames,
            JpegBurstSourceFormat = src.JpegBurstSourceFormat,
            SupportsStabilization = src.SupportsStabilization,
            Video = src.Video,
            Lenses = src.Lenses,
            ActiveLensId = src.ActiveLensId,
            MinZoomRatio = src.MinZoomRatio,
            MaxZoomRatio = src.MaxZoomRatio,
            CurrentZoomRatio = src.CurrentZoomRatio,
            PreviewWidth = src.PreviewWidth,
            PreviewHeight = src.PreviewHeight
        };

        private static MobileCameraCapabilities CloneWithoutJpegBurst(MobileCameraCapabilities src) => new()
        {
            IsAvailable = src.IsAvailable,
            SupportsManualIso = src.SupportsManualIso,
            MinIso = src.MinIso,
            MaxIso = src.MaxIso,
            SupportsManualShutter = src.SupportsManualShutter,
            MinShutterSeconds = src.MinShutterSeconds,
            MaxShutterSeconds = src.MaxShutterSeconds,
            SupportsVariableAperture = src.SupportsVariableAperture,
            AvailableApertures = src.AvailableApertures,
            CurrentApertureFStop = src.CurrentApertureFStop,
            SupportsExposureCompensation = src.SupportsExposureCompensation,
            MinEvBias = src.MinEvBias,
            MaxEvBias = src.MaxEvBias,
            EvBiasStep = src.EvBiasStep,
            SupportsManualWhiteBalance = src.SupportsManualWhiteBalance,
            SupportsManualFocus = src.SupportsManualFocus,
            MinimumFocusDistanceDiopters = src.MinimumFocusDistanceDiopters,
            SupportsRawCapture = src.SupportsRawCapture,
            SupportsFlash = src.SupportsFlash,
            SupportsLinearTonemap = src.SupportsLinearTonemap,
            SupportsJpegBurst = false,
            MaxJpegBurstFrames = 0,
            JpegBurstSourceFormat = src.JpegBurstSourceFormat,
            SupportsStabilization = src.SupportsStabilization,
            Video = src.Video,
            Lenses = src.Lenses,
            ActiveLensId = src.ActiveLensId,
            MinZoomRatio = src.MinZoomRatio,
            MaxZoomRatio = src.MaxZoomRatio,
            CurrentZoomRatio = src.CurrentZoomRatio,
            PreviewWidth = src.PreviewWidth,
            PreviewHeight = src.PreviewHeight
        };

        private void CloseCameraInternal()
        {
            lock (_sync)
            {
                CancelFlashPrecaptureLocked();
                // Bump the open generation first: an open still awaiting its device callback carries
                // the pre-close value and must drop its own device instead of leaking it into the
                // pipeline the next session is about to build.
                Interlocked.Increment(ref _openGeneration);
                Volatile.Write(ref _lastAppliedTotalZoom, float.NaN);
                try { _session?.StopRepeating(); } catch { }
                try { _session?.Close(); } catch { }
                _session = null;
                try { _device?.Close(); } catch { }
                _device = null;
                try { _previewReader?.Close(); } catch { }
                _previewReader = null;
                try { _jpegReader?.Close(); } catch { }
                _jpegReader = null;
                try { _rawReader?.Close(); } catch { }
                _rawReader = null;
                _pendingRawImage?.Close();
                _pendingRawImage = null;
                try { _jpegBurstReader?.Close(); } catch { }
                _jpegBurstReader = null;
                _jpegBurstListener = null;
                FinalizeJpegBurstLocked();
            }
        }

        /// <summary>
        /// Handles a camera that the platform took away while we were using it (another app grabbed
        /// it, the device disconnected, or a driver error). Releases the stale Camera2 objects so a
        /// later <see cref="StartAsync"/> rebuilds the whole pipeline, and notifies the view model so
        /// it can reopen. Runs on the camera background thread; never for app-initiated closes.
        /// </summary>
        private void HandleDeviceLost(string reason)
        {
            _sessionLost = true;
            _isClosing = true;

            // Resolve an in-flight still capture before tearing the pipeline down: the session
            // callbacks that would normally complete it never arrive once the device is gone.
            try { OnCaptureFailed("Camera disconnected."); } catch { }
            try { FailPendingBurst(); } catch { }

            try { CloseCameraInternal(); } catch { }
            Log.Warn("FujifierCamera", $"Camera session lost: {reason}");
            try
            {
                SessionLost?.Invoke(reason);
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"SessionLost handler failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves an in-flight RAW burst with whatever frames arrived, so a lost device does not
        /// leave the shutter waiting for the burst timeout.
        /// </summary>
        private void FailPendingBurst()
        {
            lock (_sync)
            {
                if (_burstTcs == null) return;

                var tcs = _burstTcs;
                var partial = _burstFrames?.ToArray() ?? Array.Empty<CameraRawFrame>();
                _burstTcs = null;
                _burstFrames = null;
                _isCapturingBurst = false;
                tcs.TrySetResult(partial);
            }
        }

        private MobileCameraCapabilities BuildCapabilities(string id, CameraCharacteristics chars, List<CameraLensOption> lenses)
        {
            int hwLevel = (chars.Get(CameraCharacteristics.InfoSupportedHardwareLevel) as Java.Lang.Integer)?.IntValue() ?? 0;
            bool supportsManualSensor = false;
            bool supportsRaw = false;
            int[]? caps = GetCharIntArray(chars, CameraCharacteristics.RequestAvailableCapabilities);
            if (caps != null)
            {
                supportsManualSensor = caps.Contains((int)RequestAvailableCapabilities.ManualSensor);
                supportsRaw = caps.Contains((int)RequestAvailableCapabilities.Raw);
            }

            global::Android.Util.Range? isoRange = null;
            try { isoRange = chars.Get(CameraCharacteristics.SensorInfoSensitivityRange) as global::Android.Util.Range; } catch { }
            int minIso = (isoRange?.Lower as Java.Lang.Integer)?.IntValue() ?? 50;
            int maxIso = (isoRange?.Upper as Java.Lang.Integer)?.IntValue() ?? 3200;

            global::Android.Util.Range? expRange = null;
            try { expRange = chars.Get(CameraCharacteristics.SensorInfoExposureTimeRange) as global::Android.Util.Range; } catch { }
            long minNs = (expRange?.Lower as Java.Lang.Long)?.LongValue() ?? 125_000L;
            long maxNs = (expRange?.Upper as Java.Lang.Long)?.LongValue() ?? 500_000_000L;

            float[]? apertures = GetCharFloatArray(chars, CameraCharacteristics.LensInfoAvailableApertures);
            global::Android.Util.Range? evRange = null;
            try { evRange = chars.Get(CameraCharacteristics.ControlAeCompensationRange) as global::Android.Util.Range; } catch { }
            Rational? evStepRat = null;
            try { evStepRat = chars.Get(CameraCharacteristics.ControlAeCompensationStep) as Rational; } catch { }
            float evStep = evStepRat != null && evStepRat.Denominator != 0 ? evStepRat.FloatValue() : 0.25f;
            int minStep = (evRange?.Lower as Java.Lang.Integer)?.IntValue() ?? -8;
            int maxStep = (evRange?.Upper as Java.Lang.Integer)?.IntValue() ?? 8;

            bool hasFlash = false;
            try { hasFlash = (chars.Get(CameraCharacteristics.FlashInfoAvailable) as Java.Lang.Boolean)?.BooleanValue() ?? false; } catch { }

            // Hardware video stabilization is usable only when the device advertises ON.
            bool supportsStabilization = false;
            try
            {
                int[]? stabModes = GetCharIntArray(chars, CameraCharacteristics.ControlAvailableVideoStabilizationModes);
                supportsStabilization = stabModes != null
                    && stabModes.Contains((int)global::Android.Hardware.Camera2.ControlVideoStabilizationMode.On);
            }
            catch { supportsStabilization = false; }

            var burstConfig = PickJpegBurstConfiguration(chars.Get(CameraCharacteristics.ScalerStreamConfigurationMap) as StreamConfigurationMap);

            // Keep Camera2 ISP on HighQuality/Fast so vendor ADRC/LTM maintain accurate midtone
            // exposure and shadow lift; overriding ContrastCurve disables ADRC and drops exposure ~2 EV.
            _preferredIspTonemapMode = null;
            try
            {
                int[]? toneModes = GetCharIntArray(chars, CameraCharacteristics.TonemapAvailableToneMapModes);
                if (toneModes != null && CaptureRequest.TonemapMode != null)
                {
                    if (toneModes.Contains((int)TonemapMode.HighQuality))
                    {
                        _preferredIspTonemapMode = (int)TonemapMode.HighQuality;
                    }
                    else if (toneModes.Contains((int)TonemapMode.Fast))
                    {
                        _preferredIspTonemapMode = (int)TonemapMode.Fast;
                    }
                }
            }
            catch
            {
                _preferredIspTonemapMode = null;
            }

            float minFocusDiopters = 0f;
            try { minFocusDiopters = (chars.Get(CameraCharacteristics.LensInfoMinimumFocusDistance) as Java.Lang.Float)?.FloatValue() ?? 0f; } catch { }
            int[]? afModes = GetCharIntArray(chars, CameraCharacteristics.ControlAfAvailableModes);
            bool supportsMf = minFocusDiopters > 0.05f && afModes != null && afModes.Contains((int)ControlAFMode.Off);

            var rearLenses = lenses.Where(l => !l.IsFront && l.ZoomRatio > 0.05f).ToList();
            float minZoomCap = rearLenses.Count > 0 ? rearLenses.Min(l => l.ZoomRatio) : 1.0f;
            float maxZoomCap = rearLenses.Count > 0 ? rearLenses.Max(l => l.ZoomRatio) * 5.0f : 10.0f;
            if (!string.IsNullOrEmpty(_logicalMultiCameraId))
            {
                try
                {
                    var logChars = _manager?.GetCameraCharacteristics(_logicalMultiCameraId);
                    if (logChars != null)
                    {
                        var (lzMin, lzMax) = GetZoomRatioRange(logChars);
                        if (lzMin > 0.1f && lzMin < minZoomCap) minZoomCap = lzMin;
                        if (lzMax > maxZoomCap) maxZoomCap = lzMax;
                    }
                }
                catch { }
            }
            if (_isFront)
            {
                var (fzMin, fzMax) = GetZoomRatioRange(chars);
                minZoomCap = MathF.Min(1.0f, fzMin);
                maxZoomCap = MathF.Max(4.0f, fzMax);
            }

            return new MobileCameraCapabilities
            {
                IsAvailable = true,
                SupportsManualIso = supportsManualSensor && isoRange != null,
                MinIso = minIso,
                MaxIso = maxIso,
                SupportsManualShutter = supportsManualSensor && expRange != null,
                MinShutterSeconds = minNs / 1_000_000_000.0,
                MaxShutterSeconds = maxNs / 1_000_000_000.0,
                SupportsVariableAperture = apertures is { Length: > 1 },
                AvailableApertures = apertures ?? [1.8f],
                CurrentApertureFStop = apertures is { Length: > 0 } ? apertures[0] : 1.8f,
                SupportsExposureCompensation = minStep < maxStep,
                MinEvBias = minStep * evStep,
                MaxEvBias = maxStep * evStep,
                EvBiasStep = evStep,
                SupportsManualWhiteBalance = hwLevel != (int)InfoSupportedHardwareLevel.Legacy,
                SupportsManualFocus = supportsMf,
                MinimumFocusDistanceDiopters = minFocusDiopters,
                SupportsRawCapture = supportsRaw,
                SupportsFlash = hasFlash,
                SupportsLinearTonemap = false,
                SupportsJpegBurst = burstConfig != null,
                MaxJpegBurstFrames = burstConfig != null ? JpegBurstMaxFrames : 0,
                JpegBurstSourceFormat = burstConfig?.SourceFormat ?? CameraBurstSourceFormat.Yuv420888,
                SupportsStabilization = supportsStabilization,
                Video = ProbeVideoCapabilities(_gpuPreviewW, _gpuPreviewH, supportsStabilization),
                Lenses = lenses,
                ActiveLensId = id,
                MinZoomRatio = MathF.Max(0.2f, minZoomCap),
                MaxZoomRatio = Math.Clamp(maxZoomCap, 2.0f, 100.0f),
                CurrentZoomRatio = MathF.Max(0.2f, _activeTotalZoomRatio),
                PreviewWidth = _gpuPreviewW,
                PreviewHeight = _gpuPreviewH
            };
        }

        /// <summary>
        /// Enumerates the video encoder support actually present on the device: which MediaCodec
        /// encoders exist (H.264 / HEVC), which resolution tiers they can encode at the current
        /// preview aspect, and whether 60 fps is reachable. The settings hub only offers these tiers.
        /// </summary>
        private static CameraVideoCapabilities ProbeVideoCapabilities(int previewWidth, int previewHeight, bool supportsStabilization)
        {
            try
            {
                int pw = previewWidth > 0 ? previewWidth : 1920;
                int ph = previewHeight > 0 ? previewHeight : 1080;

                MediaCodecInfo? avc = FindVideoEncoder(MediaFormat.MimetypeVideoAvc, pw, ph);
                MediaCodecInfo? hevc = FindVideoEncoder(MediaFormat.MimetypeVideoHevc, pw, ph);
                MediaCodecInfo? best = avc ?? hevc;
                if (best == null)
                {
                    return new CameraVideoCapabilities { IsSupported = false };
                }

                string mime = ReferenceEquals(best, avc) ? MediaFormat.MimetypeVideoAvc : MediaFormat.MimetypeVideoHevc;
                MediaCodecInfo.VideoCapabilities? videoCaps = null;
                try { videoCaps = best.GetCapabilitiesForType(mime)?.VideoCapabilities; } catch { }

                var resolutions = new List<string>();
                foreach (string tier in CameraVideoSettingsPlanner.Resolutions)
                {
                    var (w, h) = CameraVideoSettingsPlanner.ResolveEncodeSize(tier, pw, ph);
                    bool ok;
                    try { ok = videoCaps == null || videoCaps.IsSizeSupported(w, h); }
                    catch { ok = true; }
                    if (ok) resolutions.Add(tier);
                }

                if (resolutions.Count == 0)
                {
                    resolutions.Add("720p");
                }

                var frameRates = new List<int> { 30 };
                var (maxW, maxH) = CameraVideoSettingsPlanner.ResolveEncodeSize(resolutions[resolutions.Count - 1], pw, ph);
                bool sixty;
                try { sixty = videoCaps != null && videoCaps.AreSizeAndRateSupported(maxW, maxH, 60.0); }
                catch { sixty = false; }
                if (sixty) frameRates.Add(60);

                bool audio = true;
                try { audio = DeviceHasMicrophone(); } catch { audio = true; }

                return new CameraVideoCapabilities
                {
                    IsSupported = true,
                    SupportsAudio = audio,
                    SupportsHevc = hevc != null,
                    SupportsStabilization = supportsStabilization,
                    SupportedResolutions = resolutions,
                    SupportedFrameRates = frameRates
                };
            }
            catch
            {
                return new CameraVideoCapabilities { IsSupported = false };
            }
        }

        private static MediaCodecInfo? FindVideoEncoder(string mime, int width, int height)
        {
            try
            {
                var list = new MediaCodecList(MediaCodecListKind.AllCodecs);
                MediaCodecInfo[]? infos = list.GetCodecInfos();
                if (infos == null)
                {
                    return null;
                }

                foreach (MediaCodecInfo info in infos)
                {
                    if (info == null || !info.IsEncoder) continue;

                    string[]? types = info.GetSupportedTypes();
                    if (types == null || !types.Any(t => string.Equals(t, mime, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    try
                    {
                        var vc = info.GetCapabilitiesForType(mime)?.VideoCapabilities;
                        if (vc != null && !vc.IsSizeSupported(width, height))
                        {
                            continue;
                        }
                    }
                    catch { }

                    return info;
                }
            }
            catch { }
            return null;
        }

        private static bool DeviceHasMicrophone()
        {
            var pm = global::Android.App.Application.Context.PackageManager;
            return pm?.HasSystemFeature(global::Android.Content.PM.PackageManager.FeatureMicrophone) ?? false;
        }

        /// <summary>
        /// Writes the shared preview/still request keys. <paramref name="allowStabilization"/> is
        /// false for the RAW sensor burst, which must stay untouched by video stabilization.
        /// <paramref name="requestKind"/> selects the flash policy: the preview and still requests
        /// encode Auto/On in CONTROL_AE_MODE (ON_AUTO_FLASH / ON_ALWAYS_FLASH) so the flash fires
        /// per still, while both bursts resolve Off. FLASH_MODE_OFF is always written for a
        /// flash-capable camera and FLASH_MODE_SINGLE is never put on the repeating preview.
        /// Manual exposure writes no flash key at all.
        /// </summary>
        private void ConfigureBuilder(
            CaptureRequest.Builder builder,
            MobileCameraSettings s,
            bool allowStabilization = true,
            CameraFlashRequestKind requestKind = CameraFlashRequestKind.Preview)
        {
            if (allowStabilization && s.StabilizeBurst && _capabilities.SupportsStabilization &&
                CaptureRequest.ControlVideoStabilizationMode != null)
            {
                builder.Set(CaptureRequest.ControlVideoStabilizationMode,
                    (int)global::Android.Hardware.Camera2.ControlVideoStabilizationMode.On);
            }

            bool autoExposureActive = s.AutoExposure || !_capabilities.SupportsManualIso || !_capabilities.SupportsManualShutter;
            if (autoExposureActive)
            {
                builder.Set(CaptureRequest.ControlAeMode!, (int)ControlAEMode.On);
                if (_capabilities.SupportsExposureCompensation && _capabilities.EvBiasStep > 0)
                {
                    int steps = (int)Math.Round(Math.Clamp(s.ExposureCompensationEv, _capabilities.MinEvBias, _capabilities.MaxEvBias) / _capabilities.EvBiasStep);
                    builder.Set(CaptureRequest.ControlAeExposureCompensation!, steps);
                }
                if (_capabilities.SupportsFlash)
                {
                    CameraFlashMode flashMode = CameraFlashPolicy.ResolveRequestMode(
                        requestKind, s.FlashMode, autoExposureActive: true, supportsFlash: true);
                    if (flashMode == CameraFlashMode.On)
                    {
                        builder.Set(CaptureRequest.ControlAeMode!, (int)ControlAEMode.OnAlwaysFlash);
                    }
                    else if (flashMode == CameraFlashMode.Auto)
                    {
                        builder.Set(CaptureRequest.ControlAeMode!, (int)ControlAEMode.OnAutoFlash);
                    }

                    // This builder is reused for the repeating preview. Never SINGLE here: for
                    // Auto/On the AE mode above overrides the flash mode; for Off and bursts the
                    // flash is explicitly off. (Writing OFF also clears a stale value on reuse.)
                    builder.Set(CaptureRequest.FlashMode!, (int)FlashMode.Off);
                }
            }
            else
            {
                builder.Set(CaptureRequest.ControlAeMode!, (int)ControlAEMode.Off);
                int iso = Math.Clamp(s.Iso, _capabilities.MinIso, _capabilities.MaxIso);
                long ns = (long)Math.Clamp(s.ShutterSeconds * 1_000_000_000.0,
                    _capabilities.MinShutterSeconds * 1_000_000_000.0,
                    _capabilities.MaxShutterSeconds * 1_000_000_000.0);
                builder.Set(CaptureRequest.SensorSensitivity!, iso);
                builder.Set(CaptureRequest.SensorExposureTime!, ns);
            }

            if (_capabilities.SupportsVariableAperture && CaptureRequest.LensAperture != null)
            {
                builder.Set(CaptureRequest.LensAperture, s.ApertureFStop);
            }

            var focusChars = _physicalChars ?? _activeChars;
            if (focusChars != null)
            {
                int[]? afModes = GetCharIntArray(focusChars, CameraCharacteristics.ControlAfAvailableModes);
                if (!s.AutoFocus && _capabilities.SupportsManualFocus && CaptureRequest.LensFocusDistance != null)
                {
                    builder.Set(CaptureRequest.ControlAfMode!, (int)ControlAFMode.Off);
                    float dist = Math.Clamp(s.FocusDistanceDiopters, 0f, _capabilities.MinimumFocusDistanceDiopters);
                    builder.Set(CaptureRequest.LensFocusDistance, dist);
                }
                else if (afModes != null)
                {
                    if (afModes.Contains((int)ControlAFMode.ContinuousPicture))
                    {
                        builder.Set(CaptureRequest.ControlAfMode!, (int)ControlAFMode.ContinuousPicture);
                    }
                    else if (afModes.Contains((int)ControlAFMode.Auto))
                    {
                        builder.Set(CaptureRequest.ControlAfMode!, (int)ControlAFMode.Auto);
                    }
                }
            }

            if (s.AutoWhiteBalance || !_capabilities.SupportsManualWhiteBalance)
            {
                builder.Set(CaptureRequest.ControlAwbMode!, (int)ControlAwbMode.Auto);
            }
            else
            {
                builder.Set(CaptureRequest.ControlAwbMode!, (int)ControlAwbMode.Off);
                builder.Set(CaptureRequest.ColorCorrectionMode!, (int)ColorCorrectionMode.TransformMatrix);
                float t = (s.WhiteBalanceKelvin - 5500f) / 3500f;
                float rGain = Math.Clamp(1.6f + t * 0.7f, 0.8f, 3.0f);
                float bGain = Math.Clamp(1.6f - t * 0.7f, 0.8f, 3.0f);
                builder.Set(CaptureRequest.ColorCorrectionGains!, new RggbChannelVector(rGain, 1.0f, 1.0f, bGain));
            }

            if (_preferredIspTonemapMode.HasValue && CaptureRequest.TonemapMode != null)
            {
                builder.Set(CaptureRequest.TonemapMode, _preferredIspTonemapMode.Value);
            }

            bool zoomApplied = false;
            if (OperatingSystem.IsAndroidVersionAtLeast(30) &&
                _activeZoomRatio > 0f &&
                _activeChars != null &&
                CaptureRequest.ControlZoomRatio != null)
            {
                var (minZ, maxZ) = GetZoomRatioRange(_activeChars);
                if (maxZ > minZ + 0.02f)
                {
                    float clamped = Math.Clamp(_activeZoomRatio, minZ, maxZ);
                    builder.Set(CaptureRequest.ControlZoomRatio, clamped);
                    zoomApplied = true;
                }
            }

            if (!zoomApplied && (_activeIsVirtualIsz || _activeZoomRatio > 1.02f) && _activeZoomRatio > 1.02f && _activeChars != null &&
                _activeChars.Get(CameraCharacteristics.SensorInfoActiveArraySize) is global::Android.Graphics.Rect sensorRect &&
                CaptureRequest.ScalerCropRegion != null)
            {
                int cw = Math.Max(64, (int)Math.Round(sensorRect.Width() / _activeZoomRatio));
                int ch = Math.Max(64, (int)Math.Round(sensorRect.Height() / _activeZoomRatio));
                int cx = sensorRect.Left + (sensorRect.Width() - cw) / 2;
                int cy = sensorRect.Top + (sensorRect.Height() - ch) / 2;
                builder.Set(CaptureRequest.ScalerCropRegion, new global::Android.Graphics.Rect(cx, cy, cx + cw, cy + ch));
            }
        }

        private int ComputeJpegOrientation()
        {
            int dispRot = _cachedDisplayRotationDeg;
            return _isFront
                ? (_sensorOrientation + dispRot) % 360
                : (_sensorOrientation - dispRot + 360) % 360;
        }

        private int ComputeStillCaptureOrientation()
        {
            int rot = _hasDeviceOrientationSample ? _cachedDeviceOrientationDeg : _cachedDisplayRotationDeg;
            return _isFront
                ? (_sensorOrientation + rot) % 360
                : (_sensorOrientation - rot + 360) % 360;
        }

        private static int DegreesToExifOrientation(int jpegDegrees) => jpegDegrees switch
        {
            90 => 6,
            180 => 3,
            270 => 8,
            _ => 1
        };

        private void OnPreviewImageAvailable(ImageReader reader)
        {
            if (_isClosing) return;

            int srcW = 0, srcH = 0;
            int yStride = 0, uStride = 0, uPixStride = 0, vStride = 0, vPixStride = 0;
            int yLen = 0, uLen = 0, vLen = 0;
            byte[] yData;
            byte[] uData;
            byte[] vData;

            Image? image = null;
            try
            {
                image = reader.AcquireLatestImage();
                if (image == null || _isClosing) return;

                var planes = image.GetPlanes();
                if (planes == null || planes.Length < 3) return;

                srcW = image.Width;
                srcH = image.Height;
                if (srcW <= 0 || srcH <= 0) return;

                var yBuf = planes[0].Buffer;
                var uBuf = planes[1].Buffer;
                var vBuf = planes[2].Buffer;
                if (yBuf == null || uBuf == null || vBuf == null) return;

                yStride = planes[0].RowStride;
                uStride = planes[1].RowStride;
                uPixStride = planes[1].PixelStride;
                vStride = planes[2].RowStride;
                vPixStride = planes[2].PixelStride;

                yBuf.Rewind();
                uBuf.Rewind();
                vBuf.Rewind();

                yLen = yBuf.Remaining();
                uLen = uBuf.Remaining();
                vLen = vBuf.Remaining();
                if (yLen <= 0 || uLen <= 0 || vLen <= 0) return;

                if (_yDataPool == null || _yDataPool.Length < yLen) _yDataPool = new byte[yLen];
                if (_uDataPool == null || _uDataPool.Length < uLen) _uDataPool = new byte[uLen];
                if (_vDataPool == null || _vDataPool.Length < vLen) _vDataPool = new byte[vLen];

                yData = _yDataPool;
                uData = _uDataPool;
                vData = _vDataPool;
                yBuf.Get(yData, 0, yLen);
                uBuf.Get(uData, 0, uLen);
                vBuf.Get(vData, 0, vLen);
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"Preview acquire error: {ex.Message}");
                return;
            }
            finally
            {
                // Explicitly close the Android Image immediately so the ImageReader buffer returns to Camera2 HAL without waiting for GC
                if (image != null)
                {
                    try { image.Close(); } catch { }
                    try { image.Dispose(); } catch { }
                }
            }

            if (_isClosing || srcW <= 0 || srcH <= 0) return;

            try
            {
                RefreshCachedDisplayRotation();
                int rot = ComputeJpegOrientation();
                bool swap = rot == 90 || rot == 270;
                int outW = swap ? srcH : srcW;
                int outH = swap ? srcW : srcH;

                int needed = outW * outH * 4;
                if (_bgraFramePool == null || _bgraFramePool.Length != needed)
                {
                    _bgraFramePool = new byte[needed];
                }
                byte[] dst = _bgraFramePool;

                bool mirrorX = _isFront;
                Parallel.For(0, srcH, sy =>
                {
                    int yRow = sy * yStride;
                    int uRow = (sy >> 1) * uStride;
                    int vRow = (sy >> 1) * vStride;

                    for (int sx = 0; sx < srcW; sx++)
                    {
                        int yIdx = yRow + sx;
                        int yVal = yIdx < yLen ? (yData[yIdx] & 0xFF) : 0;
                        int uvCol = sx >> 1;
                        int uIdx = uRow + uvCol * uPixStride;
                        int vIdx = vRow + uvCol * vPixStride;
                        int uVal = (uIdx >= 0 && uIdx < uLen ? (uData[uIdx] & 0xFF) : 128) - 128;
                        int vVal = (vIdx >= 0 && vIdx < vLen ? (vData[vIdx] & 0xFF) : 128) - 128;

                        int r = yVal + ((359 * vVal) >> 8);
                        int g = yVal - ((88 * uVal + 183 * vVal) >> 8);
                        int b = yVal + ((454 * uVal) >> 8);
                        if (r < 0) r = 0; else if (r > 255) r = 255;
                        if (g < 0) g = 0; else if (g > 255) g = 255;
                        if (b < 0) b = 0; else if (b > 255) b = 255;

                        int dx, dy;
                        if (rot == 90) { dx = srcH - 1 - sy; dy = sx; }
                        else if (rot == 180) { dx = srcW - 1 - sx; dy = srcH - 1 - sy; }
                        else if (rot == 270) { dx = sy; dy = srcW - 1 - sx; }
                        else { dx = sx; dy = sy; }

                        if (mirrorX) dx = outW - 1 - dx;

                        int oIdx = (dy * outW + dx) * 4;
                        if ((uint)(oIdx + 3) < (uint)dst.Length)
                        {
                            dst[oIdx] = (byte)b;
                            dst[oIdx + 1] = (byte)g;
                            dst[oIdx + 2] = (byte)r;
                            dst[oIdx + 3] = 255;
                        }
                    }
                });

                if (!_isClosing)
                {
                    PreviewFrameReceived?.Invoke(dst, outW, outH);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"Preview frame error: {ex.Message}");
            }
        }

        private void OnJpegAvailable(ImageReader reader)
        {
            Image? img = null;
            try
            {
                img = reader.AcquireLatestImage();
                if (img == null) return;
                var buf = img.GetPlanes()?[0].Buffer;
                if (buf == null) return;
                buf.Rewind();
                byte[] bytes = new byte[buf.Remaining()];
                buf.Get(bytes);

                lock (_sync)
                {
                    _pendingJpegBytes = bytes;
                    TryFinalizeCaptureLocked();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"OnJpegAvailable warning: {ex.Message}");
            }
            finally
            {
                if (img != null)
                {
                    try { img.Close(); } catch { }
                    try { img.Dispose(); } catch { }
                }
            }
        }

        private void OnRawAvailable(ImageReader reader)
        {
            try
            {
                var img = reader.AcquireLatestImage();
                if (img == null) return;

                lock (_sync)
                {
                    if (_isCapturingBurst && _burstFrames != null && _burstTcs != null)
                    {
                        try
                        {
                            var unpacked = UnpackRawImage(img, _pendingCaptureResult);
                            if (unpacked != null)
                            {
                                _burstFrames.Add(unpacked);
                            }
                        }
                        finally
                        {
                            img.Close();
                        }

                        if (_burstFrames.Count >= _burstTargetCount)
                        {
                            var tcs = _burstTcs;
                            var resultFrames = (IReadOnlyList<CameraRawFrame>)_burstFrames.ToArray();
                            _burstTcs = null;
                            _burstFrames = null;
                            _isCapturingBurst = false;
                            tcs.TrySetResult(resultFrames);
                        }
                        return;
                    }

                    _pendingRawImage?.Close();
                    _pendingRawImage = img;
                    TryFinalizeCaptureLocked();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"OnRawAvailable warning: {ex.Message}");
            }
        }

        private void OnCaptureCompleted(TotalCaptureResult result)
        {
            lock (_sync)
            {
                _pendingCaptureResult = result;
                TryFinalizeCaptureLocked();
            }
        }

        private void TryFinalizeCaptureLocked()
        {
            if (_captureTcs == null) return;
            if (_pendingJpegBytes == null) return;
            if (_expectingRaw && (_pendingRawImage == null || _pendingCaptureResult == null)) return;

            var tcs = _captureTcs;
            _captureTcs = null;

            try
            {
                string dir = _activity.CacheDir?.AbsolutePath ?? System.IO.Path.GetTempPath();
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                string jpgPath = System.IO.Path.Combine(dir, $"cam_cap_{stamp}.jpg");
                File.WriteAllBytes(jpgPath, _pendingJpegBytes);

                string? dngPath = null;
                var dngChars = _physicalChars ?? _activeChars;
                if (_expectingRaw && _pendingRawImage != null && _pendingCaptureResult != null && dngChars != null)
                {
                    CaptureResult dngResult = _pendingCaptureResult;
                    if (OperatingSystem.IsAndroidVersionAtLeast(28) && !string.IsNullOrEmpty(_activePhysicalCameraId))
                    {
                        try
                        {
#pragma warning disable CA1422
                            if (_pendingCaptureResult.PhysicalCameraResults != null &&
                                _pendingCaptureResult.PhysicalCameraResults.TryGetValue(_activePhysicalCameraId, out var physRes) &&
                                physRes != null)
                            {
                                dngResult = physRes;
                            }
#pragma warning restore CA1422
                        }
                        catch { }
                    }

                    dngPath = System.IO.Path.Combine(dir, $"cam_cap_{stamp}.dng");
                    using var dngCreator = new DngCreator(dngChars, dngResult);
                    dngCreator.SetOrientation((global::Android.Media.Orientation)DegreesToExifOrientation(ComputeStillCaptureOrientation()));
                    using var fs = File.Create(dngPath);
                    dngCreator.WriteImage(fs, _pendingRawImage);
                }

                _pendingRawImage?.Close();
                _pendingRawImage = null;
                _pendingJpegBytes = null;
                _pendingCaptureResult = null;
                tcs.TrySetResult(new CameraCaptureResult(true, jpgPath, dngPath));
            }
            catch (Exception ex)
            {
                _pendingRawImage?.Close();
                _pendingRawImage = null;
                tcs.TrySetResult(new CameraCaptureResult(false, ErrorMessage: ex.Message));
            }
        }

        public async Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
        {
            int count = Math.Clamp(frameCount, 1, 6);
            TaskCompletionSource<IReadOnlyList<CameraRawFrame>> tcs;

            lock (_sync)
            {
                if (_device == null || _session == null || _rawReader?.Surface == null || _bgHandler == null || !_capabilities.SupportsRawCapture)
                {
                    return Array.Empty<CameraRawFrame>();
                }

                tcs = new TaskCompletionSource<IReadOnlyList<CameraRawFrame>>(TaskCreationOptions.RunContinuationsAsynchronously);
                _burstTcs = tcs;
                _burstFrames = new List<CameraRawFrame>(count);
                _burstTargetCount = count;
                _isCapturingBurst = true;
                _pendingCaptureResult = null;

                try
                {
                    var requests = new List<CaptureRequest>(count);
                    for (int i = 0; i < count; i++)
                    {
                        var rb = _device.CreateCaptureRequest(CameraTemplate.StillCapture);
                        rb.AddTarget(_rawReader.Surface);
                        ConfigureBuilder(rb, _lastSettings, allowStabilization: false,
                            requestKind: CameraFlashRequestKind.RawBurst);
                        if (CaptureRequest.ControlAeLock != null) rb.Set(CaptureRequest.ControlAeLock, true);
                        if (CaptureRequest.ControlAwbLock != null) rb.Set(CaptureRequest.ControlAwbLock, true);
                        requests.Add(rb.Build());
                    }
                    _session.CaptureBurst(requests, new CaptureDoneCallback(this), _bgHandler);
                }
                catch (Exception ex)
                {
                    Log.Warn("FujifierCamera", $"CaptureRawBurstAsync error: {ex.Message}");
                    _isCapturingBurst = false;
                    _burstTcs = null;
                    _burstFrames = null;
                    return Array.Empty<CameraRawFrame>();
                }
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var reg = timeoutCts.Token.Register(() =>
            {
                lock (_sync)
                {
                    if (_burstTcs == tcs)
                    {
                        var partial = _burstFrames?.ToArray() ?? Array.Empty<CameraRawFrame>();
                        _burstTcs = null;
                        _burstFrames = null;
                        _isCapturingBurst = false;
                        tcs.TrySetResult(partial);
                    }
                }
            });

            return await tcs.Task.ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<CameraBurstFrame>> CaptureJpegBurstAsync(int frameCount, CancellationToken ct = default)
        {
            int count = Math.Clamp(frameCount, 1, JpegBurstMaxFrames);
            TaskCompletionSource<IReadOnlyList<CameraBurstFrame>> tcs;

            lock (_sync)
            {
                if (_device == null || _session == null || _jpegBurstReader?.Surface == null || _bgHandler == null ||
                    _isClosing || !_capabilities.SupportsJpegBurst || _jpegBurstTcs != null)
                {
                    return Array.Empty<CameraBurstFrame>();
                }

                tcs = new TaskCompletionSource<IReadOnlyList<CameraBurstFrame>>(TaskCreationOptions.RunContinuationsAsynchronously);
                _jpegBurstTcs = tcs;
                _jpegBurstFrames = new List<JpegBurstFrameData>(count);
                _jpegBurstTargetCount = count;
                _jpegBurstAsShot = null;

                var lockChars = _physicalChars ?? _activeChars;
                bool aeLockAvailable = false;
                bool awbLockAvailable = false;
                try { aeLockAvailable = (lockChars?.Get(CameraCharacteristics.ControlAeLockAvailable) as Java.Lang.Boolean)?.BooleanValue() == true; } catch { }
                try { awbLockAvailable = (lockChars?.Get(CameraCharacteristics.ControlAwbLockAvailable) as Java.Lang.Boolean)?.BooleanValue() == true; } catch { }
                // The lock flags only apply while the matching control runs in auto mode.
                bool autoExposure = _lastSettings.AutoExposure || !_capabilities.SupportsManualIso || !_capabilities.SupportsManualShutter;
                bool autoWhiteBalance = _lastSettings.AutoWhiteBalance || !_capabilities.SupportsManualWhiteBalance;

                try
                {
                    var requests = new List<CaptureRequest>(count);
                    for (int i = 0; i < count; i++)
                    {
                        var rb = _device.CreateCaptureRequest(CameraTemplate.StillCapture);
                        rb.AddTarget(_jpegBurstReader.Surface);
                        ConfigureBuilder(rb, _lastSettings, requestKind: CameraFlashRequestKind.JpegBurst);
                        if (autoExposure && aeLockAvailable && CaptureRequest.ControlAeLock != null) rb.Set(CaptureRequest.ControlAeLock, true);
                        if (autoWhiteBalance && awbLockAvailable && CaptureRequest.ControlAwbLock != null) rb.Set(CaptureRequest.ControlAwbLock, true);
                        requests.Add(rb.Build());
                    }
                    _session.CaptureBurst(requests, new JpegBurstDoneCallback(this), _bgHandler);
                    PlayShutterSound();
                }
                catch (Exception ex)
                {
                    Log.Warn("FujifierCamera", $"CaptureJpegBurstAsync error: {ex.Message}");
                    _jpegBurstTcs = null;
                    _jpegBurstFrames = null;
                    return Array.Empty<CameraBurstFrame>();
                }
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var reg = timeoutCts.Token.Register(() => FinalizeJpegBurst(tcs));
            return await tcs.Task.ConfigureAwait(false);
        }

        private void OnJpegBurstImageAvailable(ImageReader reader)
        {
            Image? img = null;
            try
            {
                // AcquireNextImage, not AcquireLatestImage: every frame of the burst must arrive.
                img = reader.AcquireNextImage();
                if (img == null) return;
                var planes = img.GetPlanes();
                if (planes == null || planes.Length < 3) return;

                var data = new JpegBurstFrameData(
                    _jpegBurstSourceFormat,
                    img.Width,
                    img.Height,
                    CopyJpegBurstPlane(planes[0]),
                    CopyJpegBurstPlane(planes[1]),
                    CopyJpegBurstPlane(planes[2]),
                    img.Timestamp);

                lock (_sync)
                {
                    if (_jpegBurstTcs == null || _jpegBurstFrames == null) return;
                    _jpegBurstFrames.Add(data);
                    if (_jpegBurstFrames.Count >= _jpegBurstTargetCount)
                    {
                        FinalizeJpegBurstLocked();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"JPEG burst image warning: {ex.Message}");
            }
            finally
            {
                if (img != null)
                {
                    try { img.Close(); } catch { }
                    try { img.Dispose(); } catch { }
                }
            }
        }

        private static CameraBurstPlane CopyJpegBurstPlane(Image.Plane plane)
        {
            var buf = plane.Buffer;
            if (buf == null) return new CameraBurstPlane(Array.Empty<byte>(), 0, 0);
            buf.Rewind();
            byte[] data = new byte[buf.Remaining()];
            buf.Get(data);
            return new CameraBurstPlane(data, plane.RowStride, plane.PixelStride);
        }

        private void OnJpegBurstCaptureCompleted(TotalCaptureResult result)
        {
            lock (_sync)
            {
                // The first completed request carries the burst-start as-shot state; AE/AWB are locked from then on.
                if (_jpegBurstTcs == null || _jpegBurstAsShot != null) return;
                _jpegBurstAsShot = BuildJpegBurstAsShot(result);
            }
        }

        private CameraBurstAsShot BuildJpegBurstAsShot(TotalCaptureResult res)
        {
            int iso = _lastSettings.Iso;
            long expNs = (long)(_lastSettings.ShutterSeconds * 1_000_000_000.0);
            float[] neutral = [0.5f, 1f, 0.6f];
            float[] gains = [1f, 1f, 1f, 1f];

            try
            {
                if (CaptureResult.SensorSensitivity != null && res.Get(CaptureResult.SensorSensitivity) is Java.Lang.Integer sIso)
                    iso = sIso.IntValue();
            }
            catch { }
            try
            {
                if (CaptureResult.SensorExposureTime != null && res.Get(CaptureResult.SensorExposureTime) is Java.Lang.Long sExp)
                    expNs = sExp.LongValue();
            }
            catch { }
            try
            {
                if (CaptureResult.SensorNeutralColorPoint != null && res.Get(CaptureResult.SensorNeutralColorPoint) is Java.Lang.Object nObj)
                {
                    var rats = JNIEnv.GetArray<Rational>(nObj.Handle);
                    if (rats is { Length: >= 3 })
                    {
                        neutral = [rats[0].FloatValue(), rats[1].FloatValue(), rats[2].FloatValue()];
                    }
                }
            }
            catch { }
            try
            {
                if (CaptureResult.ColorCorrectionGains != null && res.Get(CaptureResult.ColorCorrectionGains) is RggbChannelVector gainsVec)
                {
                    gains = [gainsVec.Red, gainsVec.GreenEven, gainsVec.GreenOdd, gainsVec.Blue];
                }
            }
            catch { }

            return new CameraBurstAsShot(iso, expNs, neutral, gains);
        }

        private void FinalizeJpegBurst(TaskCompletionSource<IReadOnlyList<CameraBurstFrame>> expected)
        {
            lock (_sync)
            {
                if (_jpegBurstTcs == expected) FinalizeJpegBurstLocked();
            }
        }

        private void FinalizeJpegBurstLocked()
        {
            var tcs = _jpegBurstTcs;
            if (tcs == null) return;

            var asShot = _jpegBurstAsShot ?? new CameraBurstAsShot(
                _lastSettings.Iso,
                (long)(_lastSettings.ShutterSeconds * 1_000_000_000.0),
                [0.5f, 1f, 0.6f],
                [1f, 1f, 1f, 1f]);

            var result = _jpegBurstFrames == null
                ? Array.Empty<CameraBurstFrame>()
                : _jpegBurstFrames.Select(f => new CameraBurstFrame
                {
                    SourceFormat = f.Format,
                    Width = f.Width,
                    Height = f.Height,
                    Y = f.Y,
                    U = f.U,
                    V = f.V,
                    TimestampNs = f.TimestampNs,
                    AsShot = asShot
                }).ToArray();

            _jpegBurstTcs = null;
            _jpegBurstFrames = null;
            _jpegBurstAsShot = null;
            tcs.TrySetResult(result);
        }

        private CameraRawFrame? UnpackRawImage(Image img, TotalCaptureResult? res)
        {
            var planes = img.GetPlanes();
            if (planes == null || planes.Length == 0 || planes[0].Buffer == null) return null;

            int w = img.Width;
            int h = img.Height;
            int stride = planes[0].RowStride;
            var buf = planes[0].Buffer!;
            buf.Rewind();

            ushort[] pixels = new ushort[w * h];
            byte[] rowBytes = new byte[w * 2];
            int remaining = buf.Remaining();
            for (int y = 0; y < h; y++)
            {
                int pos = y * stride;
                if (pos + w * 2 > remaining) break;
                buf.Position(pos);
                buf.Get(rowBytes, 0, w * 2);
                System.Buffer.BlockCopy(rowBytes, 0, pixels, y * w * 2, w * 2);
            }

            var chars = _physicalChars ?? _activeChars;
            int cfa = (chars?.Get(CameraCharacteristics.SensorInfoColorFilterArrangement) as Java.Lang.Integer)?.IntValue() ?? 0;
            float whiteLevel = (chars?.Get(CameraCharacteristics.SensorInfoWhiteLevel) as Java.Lang.Integer)?.IntValue() ?? 65535;
            float[] blackLevels = [0f, 0f, 0f, 0f];
            if (chars?.Get(CameraCharacteristics.SensorBlackLevelPattern) is BlackLevelPattern blp)
            {
                for (int i = 0; i < 4; i++) blackLevels[i] = blp.GetOffsetForIndex(i & 1, i >> 1);
            }

            float[] cm1 = [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f];
            if (chars?.Get(CameraCharacteristics.SensorColorTransform1) is ColorSpaceTransform cst)
            {
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        cm1[r * 3 + c] = cst.GetElement(c, r)?.FloatValue() ?? (r == c ? 1f : 0f);
                    }
                }
            }

            float[] asShotNeutral = [0.5f, 1f, 0.6f];
            int iso = _lastSettings.Iso;
            long expNs = (long)(_lastSettings.ShutterSeconds * 1_000_000_000.0);
            if (res != null)
            {
                if (CaptureResult.SensorSensitivity != null && res.Get(CaptureResult.SensorSensitivity) is Java.Lang.Integer sIso)
                    iso = sIso.IntValue();
                if (CaptureResult.SensorExposureTime != null && res.Get(CaptureResult.SensorExposureTime) is Java.Lang.Long sExp)
                    expNs = sExp.LongValue();
                try
                {
                    if (CaptureResult.SensorNeutralColorPoint != null && res.Get(CaptureResult.SensorNeutralColorPoint) is Java.Lang.Object nObj)
                    {
                        var rats = JNIEnv.GetArray<Rational>(nObj.Handle);
                        if (rats is { Length: >= 3 })
                        {
                            asShotNeutral = [rats[0].FloatValue(), rats[1].FloatValue(), rats[2].FloatValue()];
                        }
                    }
                }
                catch { }
            }

            int jpegOrient = ComputeStillCaptureOrientation();
            int exifOrient = jpegOrient switch
            {
                90 => 6,
                180 => 3,
                270 => 8,
                _ => 1
            };

            return new CameraRawFrame
            {
                Pixels = pixels,
                Width = w,
                Height = h,
                CfaPattern = cfa,
                BlackLevels = blackLevels,
                WhiteLevel = whiteLevel,
                ColorMatrix1 = cm1,
                AsShotNeutral = asShotNeutral,
                FocalLengthMm = _capabilities.Lenses.FirstOrDefault(l => l.Id == _activeLensId)?.FocalLengthMm ?? 24f,
                ApertureFStop = _capabilities.CurrentApertureFStop,
                Iso = iso,
                ExposureTimeNs = expNs,
                Orientation = exifOrient,
                Make = Build.Manufacturer ?? "Android",
                Model = Build.Model ?? "Camera2"
            };
        }

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
            => StartVideoRecordingAsync(outputPath, CameraVideoSettings.Default(recordAudio), ct);

        public async Task<bool> StartVideoRecordingAsync(string outputPath, CameraVideoSettings settings, CancellationToken ct = default)
        {
            if (_glView == null) return false;
            bool recordAudio = settings.RecordAudio;
            if (recordAudio)
            {
                recordAudio = await _activity.RequestAudioPermissionAsync().ConfigureAwait(false);
            }

            await StopVideoRecordingAsync(ct).ConfigureAwait(false);

            var rec = new AndroidCameraVideoRecorder(outputPath);
            // Recompute the encoder size against the live display preview aspect so a rotation or
            // lens change between capability snapshots cannot stretch the recording.
            var (vidW, vidH) = CameraVideoSettingsPlanner.ResolveEncodeSize(settings.Resolution, _gpuPreviewW, _gpuPreviewH);
            int bitrateBps = CameraVideoSettingsPlanner.BitrateBps(vidW, vidH, settings.FrameRate, settings.BitrateQuality);
            int rotationHint = CameraVideoSettingsPlanner.ResolveRotationHint(settings.Orientation, ReadDisplayRotationDeg());

            if (!rec.Start(vidW, vidH, settings.Codec, settings.FrameRate, bitrateBps, rotationHint, recordAudio))
            {
                rec.Dispose();
                return false;
            }

            _videoRecorder = rec;
            _glView.AttachVideoRecorder(rec);
            return true;
        }

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
        {
            var rec = _videoRecorder;
            _videoRecorder = null;
            _glView?.AttachVideoRecorder(null);
            if (rec == null) return Task.FromResult<string?>(null);

            string path = rec.OutputPath;
            try
            {
                rec.Stop();
                rec.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn("FujifierCamera", $"StopVideoRecordingAsync warning: {ex.Message}");
            }
            return Task.FromResult<string?>(File.Exists(path) ? path : null);
        }

        private void StartLevelSensor()
        {
            if (_sensorManager == null || _gravitySensor == null || _levelListener != null) return;
            _levelListener = new LevelSensorListener(this);
            _sensorManager.RegisterListener(_levelListener, _gravitySensor, SensorDelay.Ui);
        }

        private void StopLevelSensor()
        {
            if (_sensorManager != null && _levelListener != null)
            {
                try { _sensorManager.UnregisterListener(_levelListener); } catch { }
            }
            _levelListener = null;
        }

        private void OnCaptureFailed(string reason)
        {
            lock (_sync)
            {
                CancelFlashPrecaptureLocked();
                if (_captureTcs != null)
                {
                    var tcs = _captureTcs;
                    _captureTcs = null;
                    _pendingRawImage?.Close();
                    _pendingRawImage = null;
                    _pendingJpegBytes = null;
                    _pendingCaptureResult = null;
                    tcs.TrySetResult(new CameraCaptureResult(false, ErrorMessage: reason));
                }
            }
        }

        /// <summary>Releases a pending precapture wait so the shutter cannot stay blocked when the
        /// session fails or closes.</summary>
        private void CancelFlashPrecaptureLocked()
        {
            FlashPrecaptureWait? wait = _flashPrecaptureWait;
            _flashPrecaptureWait = null;
            wait?.Completion.TrySetResult(false);
        }

        private void OnGravitySample(float gx, float gy, float gz)
        {
            float mag = MathF.Sqrt(gx * gx + gy * gy);
            if (mag < 2.2f) return; // Phone is nearly flat on table; keep last horizon angle stable

            if (mag >= 4.2f)
            {
                // Gravity in Android sensor space: upright portrait=(0,+9.8)->0°, top-left landscape=(+9.8,0)->90°, upside-down=180°, top-right=(-9.8,0)->270°
                double physDeg = Math.Atan2(gx, gy) * (180.0 / Math.PI);
                if (physDeg < 0) physDeg += 360.0;
                int snapped = physDeg switch
                {
                    >= 45.0 and < 135.0 => 90,
                    >= 135.0 and < 225.0 => 180,
                    >= 225.0 and < 315.0 => 270,
                    _ => 0
                };
                _cachedDeviceOrientationDeg = snapped;
                _hasDeviceOrientationSample = true;
            }

            // HUD convention (see CameraLevelMath.ComputeHorizonAngleDeg): the line represents the
            // horizon, not the phone. A clockwise roll (gx < 0) yields a negative angle so the line
            // stays parallel to the real horizon instead of inclining with the device. The display
            // rotation must come from the live display: a session opened in portrait still samples
            // the sensor after the UI rotated, and the stale cache would show the phone tilt as ~90°.
            _liveDisplayRotationDeg = ReadDisplayRotationDeg();
            double rawDeg = CameraLevelMath.ComputeHorizonAngleDeg(gx, gy, _liveDisplayRotationDeg);

            // A display rotation changes the raw angle by a quarter turn. Snap the smoothed value to
            // the compensated reading instead of sliding through 45° of bogus tilt on the way.
            bool rotationChanged = _levelRotationDeg != _liveDisplayRotationDeg;
            _levelRotationDeg = _liveDisplayRotationDeg;
            _smoothedRollDeg = rotationChanged
                ? rawDeg
                : CameraLevelMath.NormalizeDeg(_smoothedRollDeg +
                    CameraLevelMath.ShortestDeltaDeg(_smoothedRollDeg, rawDeg) * 0.25);

            long now = Java.Lang.JavaSystem.CurrentTimeMillis();
            if (now - _lastLevelDispatchMs >= 40)
            {
                _lastLevelDispatchMs = now;
                LevelAngleChanged?.Invoke(_smoothedRollDeg);
            }
        }

        private static (ImageFormatType ImageFormat, CameraBurstSourceFormat SourceFormat, Size Size)? PickJpegBurstConfiguration(StreamConfigurationMap? map)
        {
            if (map == null) return null;
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                var p010 = PickBestSize(map.GetOutputSizes((int)ImageFormatType.YcbcrP010), maxW: 4096, maxH: 3072);
                if (p010 != null) return (ImageFormatType.YcbcrP010, CameraBurstSourceFormat.P010, p010);
            }
            var yuv = PickBestSize(map.GetOutputSizes((int)ImageFormatType.Yuv420888), maxW: 4096, maxH: 3072);
            return yuv != null ? (ImageFormatType.Yuv420888, CameraBurstSourceFormat.Yuv420888, yuv) : null;
        }

        private static Size? PickBestSize(Size[]? sizes, int maxW, int maxH)
        {
            if (sizes == null || sizes.Length == 0) return null;
            return sizes
                .Where(s => s.Width <= maxW && s.Height <= maxH)
                .OrderByDescending(s => s.Width * s.Height)
                .FirstOrDefault() ?? sizes.OrderBy(s => s.Width * s.Height).First();
        }

        /// <summary>
        /// Preview stream bounding box for the persisted PreviewQuality level. "Auto" and "High"
        /// return today's mandatory Camera2 PREVIEW caps; "Balanced"/"Performance" step the
        /// preview stream down. This only sizes the preview output: JPEG, RAW and burst readers
        /// keep their own sizes and stay byte-identical across quality levels.
        /// </summary>
        private (int MaxW, int MaxH) GetPreviewSizeCaps(bool gpu)
        {
            string quality = Fujify.Services.CameraSettings.NormalizePreviewQuality(_lastSettings.PreviewQuality);
            if (gpu)
            {
                return quality switch
                {
                    "Balanced" => (1280, 720),
                    "Performance" => (960, 540),
                    _ => (1920, 1080)
                };
            }

            return quality switch
            {
                "Balanced" => (512, 384),
                "Performance" => (320, 240),
                _ => (640, 480)
            };
        }

        private static Size? PickBestSizeMatchingAspect(Size[]? sizes, int maxW, int maxH, double targetAspect)
        {
            if (sizes == null || sizes.Length == 0) return null;
            var bounded = sizes.Where(s => s.Width <= maxW && s.Height <= maxH && s.Height > 0).ToArray();
            var pool = bounded.Length > 0 ? bounded : sizes.Where(s => s.Height > 0).ToArray();
            if (pool.Length == 0) return null;

            var aspectMatched = pool
                .Where(s => Math.Abs(((double)s.Width / s.Height) - targetAspect) <= 0.04)
                .OrderByDescending(s => s.Width * s.Height)
                .FirstOrDefault();
            if (aspectMatched != null) return aspectMatched;

            return pool
                .OrderBy(s => Math.Abs(((double)s.Width / s.Height) - targetAspect))
                .ThenByDescending(s => s.Width * s.Height)
                .First();
        }

        private static Size? PickLargestSize(Size[]? sizes)
        {
            if (sizes == null || sizes.Length == 0) return null;
            return sizes.OrderByDescending(s => s.Width * s.Height).First();
        }

        private void StartBackgroundThread()
        {
            if (_bgThread != null) return;
            _bgThread = new HandlerThread("FujifierCamera2");
            _bgThread.Start();
            _bgHandler = new Handler(_bgThread.Looper!);
        }

        private void StopBackgroundThread()
        {
            try
            {
                _bgThread?.QuitSafely();
                _bgThread?.Join(500);
            }
            catch { }
            _bgThread = null;
            _bgHandler = null;
        }

        public void Dispose()
        {
            _ = StopAsync();
            try { _shutterClick?.Release(); } catch { }
            _shutterClick = null;
        }

        private sealed class DeviceStateCallback : CameraDevice.StateCallback
        {
            private readonly TaskCompletionSource<CameraDevice?> _tcs;
            private readonly AndroidCameraService _owner;
            public DeviceStateCallback(TaskCompletionSource<CameraDevice?> tcs, AndroidCameraService owner)
            {
                _tcs = tcs;
                _owner = owner;
            }
            public override void OnOpened(CameraDevice camera) => _tcs.TrySetResult(camera);
            public override void OnDisconnected(CameraDevice camera)
            {
                // A device that was already handed to us (open completed) and is now taken away by
                // the platform is a lost session; a close we issued ourselves arrives here only for
                // a stale instance, which must not reset the closing state of a fresh reopen.
                bool liveDevice = ReferenceEquals(_owner._device, camera);
                bool opening = !_tcs.Task.IsCompleted;
                try { camera.Close(); } catch { }
                _tcs.TrySetResult(null);

                if (liveDevice)
                {
                    _owner.HandleDeviceLost("Camera device disconnected");
                }
                else if (opening)
                {
                    _owner._isClosing = true;
                }
            }
            public override void OnError(CameraDevice camera, global::Android.Hardware.Camera2.CameraError error)
            {
                bool liveDevice = ReferenceEquals(_owner._device, camera);
                bool opening = !_tcs.Task.IsCompleted;
                try { camera.Close(); } catch { }

                if (liveDevice)
                {
                    _owner.HandleDeviceLost($"Camera device error: {error}");
                }
                else
                {
                    _owner._isClosing = true;
                    if (opening)
                    {
                        _tcs.TrySetException(new InvalidOperationException($"Camera error: {error}"));
                    }
                }
            }
        }

        private sealed class CaptureSessionCallback : CameraCaptureSession.StateCallback
        {
            private readonly TaskCompletionSource<CameraCaptureSession?> _tcs;
            public CaptureSessionCallback(TaskCompletionSource<CameraCaptureSession?> tcs) => _tcs = tcs;
            public override void OnConfigured(CameraCaptureSession session) => _tcs.TrySetResult(session);
            public override void OnConfigureFailed(CameraCaptureSession session) => _tcs.TrySetException(new InvalidOperationException("Failed to configure camera session."));
        }

        private sealed class PreviewListener : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            private readonly AndroidCameraService _owner;
            public PreviewListener(AndroidCameraService owner) => _owner = owner;
            public void OnImageAvailable(ImageReader? reader) { if (reader != null) _owner.OnPreviewImageAvailable(reader); }
        }

        private sealed class StillJpegListener : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            private readonly AndroidCameraService _owner;
            public StillJpegListener(AndroidCameraService owner) => _owner = owner;
            public void OnImageAvailable(ImageReader? reader) { if (reader != null) _owner.OnJpegAvailable(reader); }
        }

        private sealed class StillRawListener : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            private readonly AndroidCameraService _owner;
            public StillRawListener(AndroidCameraService owner) => _owner = owner;
            public void OnImageAvailable(ImageReader? reader) { if (reader != null) _owner.OnRawAvailable(reader); }
        }

        private sealed class JpegBurstListener : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            private readonly AndroidCameraService _owner;
            public JpegBurstListener(AndroidCameraService owner) => _owner = owner;
            public void OnImageAvailable(ImageReader? reader) { if (reader != null) _owner.OnJpegBurstImageAvailable(reader); }
        }

        private sealed class JpegBurstDoneCallback : CameraCaptureSession.CaptureCallback
        {
            private readonly AndroidCameraService _owner;
            public JpegBurstDoneCallback(AndroidCameraService owner) => _owner = owner;
            public override void OnCaptureCompleted(CameraCaptureSession session, CaptureRequest request, TotalCaptureResult result)
                => _owner.OnJpegBurstCaptureCompleted(result);
            public override void OnCaptureFailed(CameraCaptureSession session, CaptureRequest request, CaptureFailure failure)
                => Log.Warn("FujifierCamera", $"JPEG burst capture failed: {failure.Reason}");
        }

        private sealed record JpegBurstFrameData(
            CameraBurstSourceFormat Format,
            int Width,
            int Height,
            CameraBurstPlane Y,
            CameraBurstPlane U,
            CameraBurstPlane V,
            long TimestampNs);

        private sealed class CaptureDoneCallback : CameraCaptureSession.CaptureCallback
        {
            private readonly AndroidCameraService _owner;
            public CaptureDoneCallback(AndroidCameraService owner) => _owner = owner;
            public override void OnCaptureCompleted(CameraCaptureSession session, CaptureRequest request, TotalCaptureResult result)
                => _owner.OnCaptureCompleted(result);
            public override void OnCaptureFailed(CameraCaptureSession session, CaptureRequest request, CaptureFailure failure)
                => _owner.OnCaptureFailed($"Capture failed: {failure.Reason}");
        }

        private sealed class RepeatingCaptureCallback : CameraCaptureSession.CaptureCallback
        {
            private readonly AndroidCameraService _owner;
            public RepeatingCaptureCallback(AndroidCameraService owner) => _owner = owner;
            public override void OnCaptureCompleted(CameraCaptureSession session, CaptureRequest request, TotalCaptureResult result)
                => _owner.OnRepeatingCaptureCompleted(result);
        }

        private sealed class FlashPrecaptureTriggerCallback : CameraCaptureSession.CaptureCallback
        {
            private readonly AndroidCameraService _owner;
            private readonly FlashPrecaptureWait _wait;
            public FlashPrecaptureTriggerCallback(AndroidCameraService owner, FlashPrecaptureWait wait)
            {
                _owner = owner;
                _wait = wait;
            }
            public override void OnCaptureCompleted(CameraCaptureSession session, CaptureRequest request, TotalCaptureResult result)
                => _owner.OnFlashPrecaptureTriggerCompleted(_wait);
            public override void OnCaptureFailed(CameraCaptureSession session, CaptureRequest request, CaptureFailure failure)
                => _owner.OnFlashPrecaptureTriggerFailed(_wait, failure.Reason.ToString());
        }

        private sealed class FlashPrecaptureWait
        {
            public readonly TaskCompletionSource<bool> Completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            public volatile bool TriggerProcessed;
        }

        private sealed class LevelSensorListener : Java.Lang.Object, ISensorEventListener
        {
            private readonly AndroidCameraService _owner;
            public LevelSensorListener(AndroidCameraService owner) => _owner = owner;
            public void OnAccuracyChanged(Sensor? sensor, SensorStatus accuracy) { }
            public void OnSensorChanged(SensorEvent? e)
            {
                if (e?.Values is { Count: >= 3 })
                {
                    _owner.OnGravitySample(e.Values[0], e.Values[1], e.Values[2]);
                }
            }
        }
    }
}
