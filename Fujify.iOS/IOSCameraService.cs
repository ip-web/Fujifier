using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AVFoundation;
using CoreFoundation;
using CoreMedia;
using CoreMotion;
using CoreVideo;
using Foundation;
using Fujify.Services.Camera;
using SkiaSharp;
using UIKit;

namespace Fujify.iOS
{
    public sealed class IOSCameraService : NSObject, IMobileCameraService, IAVCaptureVideoDataOutputSampleBufferDelegate, IAVCapturePhotoCaptureDelegate, IAVCaptureFileOutputRecordingDelegate
    {
        private const int JpegBurstMaxFrames = 8;
        private const int BurstPreviewMaxDimension = 2016;

        private readonly DispatchQueue _sessionQueue = new("com.ipweb.fujifier.camera");
        private readonly NSOperationQueue _motionQueue = new() { MaxConcurrentOperationCount = 1 };
        private AVCaptureSession? _session;
        private AVCaptureDevice? _device;
        private AVCaptureDeviceInput? _input;
        private AVCapturePhotoOutput? _photoOutput;
        private AVCaptureVideoDataOutput? _videoOutput;
        private AVCaptureMovieFileOutput? _movieOutput;
        private AVCaptureDeviceInput? _audioInput;

        private readonly object _burstSync = new();
        private TaskCompletionSource<IReadOnlyList<CameraBurstFrame>>? _burstTcs;
        private List<CameraBurstFrame>? _burstFrames;
        private int _burstTargetCount;
        private int _burstCallbacks;
        private bool _burstRestoreExposureMode;
        private AVCaptureExposureMode _burstPreviousExposureMode;
        private bool _burstRestoreWhiteBalanceMode;
        private AVCaptureWhiteBalanceMode _burstPreviousWhiteBalanceMode;

        private readonly CMMotionManager _motionManager = new();
        private bool _levelActive;
        private double _smoothedLevelDeg;
        private int _levelDisplayRotationDeg = -1;
        private long _lastLevelDispatchTicks;

        private bool _isRecordingVideo;
        private bool _videoUsesHighPreset;
        private CMTime? _savedVideoMinFrameDuration;
        private TaskCompletionSource<string?>? _videoStopTcs;

        private MobileCameraCapabilities _capabilities = new();
        private MobileCameraSettings _lastSettings = new();
        private List<AVCaptureDevice> _discoveredDevices = new();
        private byte[]? _bgraFramePool;

        private TaskCompletionSource<CameraCaptureResult>? _captureTcs;
        private string? _capturedJpegPath;
        private string? _capturedDngPath;

        private NSObject? _interruptionObserver;
        private NSObject? _interruptionEndedObserver;
        private volatile bool _isStopping;

        public event Action<byte[], int, int>? PreviewFrameReceived;
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged;
        public event Action<double>? LevelAngleChanged;
        public event Action<string>? SessionLost;
        public event Action<int, int>? PreviewGeometryChanged { add { } remove { } }

        public ICameraViewfinderHost? ViewfinderHost { get; private set; }

        public void SetViewfinderHost(ICameraViewfinderHost? host)
        {
            // iOS preview is the managed CPU path: AVCaptureVideoDataOutput -> DidOutputSampleBuffer ->
            // PreviewFrameReceived, graded by the VM's RealTimeFilmPreviewRenderer. There is no GPU
            // surface to host on this head, so the reference is only kept for API symmetry.
            ViewfinderHost = host;
        }

        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical)
        {
            // No-op on iOS: shader/LUT grading is a GL path (Android GLES viewfinder). The iOS preview
            // is CPU-graded by PhotoCameraViewModel's RealTimeFilmPreviewRenderer before display.
        }

        public async Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
        {
            _isStopping = false;
            var status = AVCaptureDevice.GetAuthorizationStatus(AVAuthorizationMediaType.Video);
            if (status == AVAuthorizationStatus.NotDetermined)
            {
                bool allowed = await AVCaptureDevice.RequestAccessForMediaTypeAsync(AVAuthorizationMediaType.Video);
                if (!allowed)
                {
                    return new MobileCameraCapabilities { IsAvailable = false };
                }
            }
            else if (status != AVAuthorizationStatus.Authorized)
            {
                return new MobileCameraCapabilities { IsAvailable = false };
            }

            var tcs = new TaskCompletionSource<MobileCameraCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sessionQueue.DispatchAsync(() =>
            {
                try
                {
                    DiscoverDevices();
                    if (_discoveredDevices.Count == 0)
                    {
                        tcs.TrySetResult(new MobileCameraCapabilities { IsAvailable = false });
                        return;
                    }

                    AVCaptureDevice target = !string.IsNullOrWhiteSpace(preferredLensId)
                        ? (_discoveredDevices.FirstOrDefault(d => d.UniqueID == preferredLensId) ?? _discoveredDevices[0])
                        : (_discoveredDevices.FirstOrDefault(d => d.Position == AVCaptureDevicePosition.Back) ?? _discoveredDevices[0]);

                    SetupSession(target);
                    StartLevelUpdates();
                    tcs.TrySetResult(_capabilities);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Start error: {ex}");
                    tcs.TrySetResult(new MobileCameraCapabilities { IsAvailable = false });
                }
            });

            var caps = await tcs.Task.ConfigureAwait(false);
            CapabilitiesChanged?.Invoke(caps);
            return caps;
        }

        public async Task StopAsync()
        {
            _isStopping = true;
            await StopVideoRecordingAsync().ConfigureAwait(false);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sessionQueue.DispatchAsync(() =>
            {
                try
                {
                    FinalizeJpegBurst();
                    StopLevelUpdates();
                    RemoveSessionObservers();
                    if (_session != null && _session.Running)
                    {
                        _session.StopRunning();
                    }
                    _session?.Dispose();
                    _session = null;
                    _device = null;
                    _input = null;
                    _photoOutput = null;
                    _videoOutput = null;
                    _movieOutput = null;
                    _audioInput = null;
                }
                catch { }
                tcs.TrySetResult(true);
            });
            await tcs.Task.ConfigureAwait(false);
        }

        public async Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<MobileCameraCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sessionQueue.DispatchAsync(() =>
            {
                try
                {
                    var dev = _discoveredDevices.FirstOrDefault(d => d.UniqueID == lensId);
                    if (dev != null)
                    {
                        SetupSession(dev);
                    }
                    tcs.TrySetResult(_capabilities);
                }
                catch
                {
                    tcs.TrySetResult(_capabilities);
                }
            });
            var caps = await tcs.Task.ConfigureAwait(false);
            CapabilitiesChanged?.Invoke(caps);
            return caps;
        }

        public Task<MobileCameraCapabilities> SetZoomAsync(float zoomRatio, CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(_capabilities);
            }

            var tcs = new TaskCompletionSource<MobileCameraCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sessionQueue.DispatchAsync(() =>
            {
                try
                {
                    var device = _device;
                    if (device == null)
                    {
                        tcs.TrySetResult(_capabilities);
                        return;
                    }

                    float minZoom = (float)device.MinAvailableVideoZoomFactor;
                    float maxZoom = MathF.Min((float)device.MaxAvailableVideoZoomFactor, 10f);
                    float clamped = Math.Clamp(zoomRatio, minZoom, maxZoom);
                    if (device.LockForConfiguration(out _))
                    {
                        try
                        {
                            device.VideoZoomFactor = clamped;
                            _capabilities = CloneWithZoom(_capabilities, minZoom, maxZoom, (float)device.VideoZoomFactor);
                        }
                        finally
                        {
                            device.UnlockForConfiguration();
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] SetZoom warning: {ex.Message}");
                }
                tcs.TrySetResult(_capabilities);
            });
            return tcs.Task;
        }

        private static MobileCameraCapabilities CloneWithZoom(MobileCameraCapabilities c, float minZoom, float maxZoom, float currentZoom) => new()
        {
            IsAvailable = c.IsAvailable,
            SupportsManualIso = c.SupportsManualIso,
            MinIso = c.MinIso,
            MaxIso = c.MaxIso,
            SupportsManualShutter = c.SupportsManualShutter,
            MinShutterSeconds = c.MinShutterSeconds,
            MaxShutterSeconds = c.MaxShutterSeconds,
            SupportsVariableAperture = c.SupportsVariableAperture,
            AvailableApertures = c.AvailableApertures,
            CurrentApertureFStop = c.CurrentApertureFStop,
            SupportsExposureCompensation = c.SupportsExposureCompensation,
            MinEvBias = c.MinEvBias,
            MaxEvBias = c.MaxEvBias,
            EvBiasStep = c.EvBiasStep,
            SupportsManualWhiteBalance = c.SupportsManualWhiteBalance,
            SupportsManualFocus = c.SupportsManualFocus,
            MinimumFocusDistanceDiopters = c.MinimumFocusDistanceDiopters,
            SupportsRawCapture = c.SupportsRawCapture,
            SupportsFlash = c.SupportsFlash,
            SupportsLinearTonemap = c.SupportsLinearTonemap,
            SupportsJpegBurst = c.SupportsJpegBurst,
            MaxJpegBurstFrames = c.MaxJpegBurstFrames,
            JpegBurstSourceFormat = c.JpegBurstSourceFormat,
            SupportsStabilization = c.SupportsStabilization,
            Video = c.Video,
            Lenses = c.Lenses,
            ActiveLensId = c.ActiveLensId,
            MinZoomRatio = minZoom,
            MaxZoomRatio = maxZoom,
            CurrentZoomRatio = currentZoom,
            PreviewWidth = c.PreviewWidth,
            PreviewHeight = c.PreviewHeight
        };

        public void ApplySettings(MobileCameraSettings settings)
        {
            _lastSettings = settings;
            _sessionQueue.DispatchAsync(() =>
            {
                if (_device == null) return;
                try
                {
                    if (!_device.LockForConfiguration(out _)) return;

                    if (settings.AutoExposure)
                    {
                        if (_device.IsExposureModeSupported(AVCaptureExposureMode.ContinuousAutoExposure))
                        {
                            _device.ExposureMode = AVCaptureExposureMode.ContinuousAutoExposure;
                        }
                        float ev = Math.Clamp(settings.ExposureCompensationEv, _device.MinExposureTargetBias, _device.MaxExposureTargetBias);
                        _device.SetExposureTargetBias(ev, null);
                    }
                    else if (_device.IsExposureModeSupported(AVCaptureExposureMode.Custom))
                    {
                        var fmt = _device.ActiveFormat;
                        float iso = Math.Clamp((float)settings.Iso, fmt.MinISO, fmt.MaxISO);
                        double durSec = Math.Clamp(settings.ShutterSeconds, fmt.MinExposureDuration.Seconds, fmt.MaxExposureDuration.Seconds);
                        var cmDur = CMTime.FromSeconds(durSec, 1_000_000_000);
                        _device.LockExposure(cmDur, iso, null);
                    }

                    if (settings.AutoWhiteBalance)
                    {
                        if (_device.IsWhiteBalanceModeSupported(AVCaptureWhiteBalanceMode.ContinuousAutoWhiteBalance))
                        {
                            _device.WhiteBalanceMode = AVCaptureWhiteBalanceMode.ContinuousAutoWhiteBalance;
                        }
                    }
                    else if (_device.IsWhiteBalanceModeSupported(AVCaptureWhiteBalanceMode.Locked))
                    {
                        var tt = new AVCaptureWhiteBalanceTemperatureAndTintValues(Math.Clamp(settings.WhiteBalanceKelvin, 2500f, 9500f), 0f);
                        var gains = _device.GetDeviceWhiteBalanceGains(tt);
                        float maxGain = _device.MaxWhiteBalanceGain;
                        gains.RedGain = Math.Clamp(gains.RedGain, 1.0f, maxGain);
                        gains.GreenGain = Math.Clamp(gains.GreenGain, 1.0f, maxGain);
                        gains.BlueGain = Math.Clamp(gains.BlueGain, 1.0f, maxGain);
                        _device.SetWhiteBalanceModeLockedWithDeviceWhiteBalanceGains(gains, null);
                    }

                    _device.UnlockForConfiguration();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] ApplySettings warning: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Plays the OS camera shutter sound without blocking the capture. Uses the system sound
        /// (1108) so no bundled asset is required; failures never affect the photo.
        /// </summary>
        private void PlayShutterSound()
        {
            try
            {
                if (_lastSettings?.ShutterSound == false) return;
                AudioServicesPlaySystemSound(1108);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Shutter sound skipped: {ex.Message}");
            }
        }

        [System.Runtime.InteropServices.DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
        private static extern void AudioServicesPlaySystemSound(uint inSystemSoundID);

        public async Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<CameraCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sessionQueue.DispatchAsync(() =>
            {
                if (_photoOutput == null)
                {
                    tcs.TrySetResult(new CameraCaptureResult(false, ErrorMessage: "Camera session is not running."));
                    return;
                }

                _captureTcs = tcs;
                _capturedJpegPath = null;
                _capturedDngPath = null;

                try
                {
                    AVCapturePhotoSettings photoSettings;
                    var rawFormats = _photoOutput.AvailableRawPhotoPixelFormatTypes;
                    if (captureRaw && rawFormats is { Length: > 0 })
                    {
                        uint rawType = rawFormats[0].UInt32Value;
                        var processedFormat = new NSDictionary<NSString, NSObject>(
                            AVVideo.CodecKey,
                            new NSString("jpeg"));
                        photoSettings = AVCapturePhotoSettings.FromRawPixelFormatType(rawType, processedFormat);
                    }
                    else
                    {
                        photoSettings = AVCapturePhotoSettings.Create();
                    }

                    AVCaptureFlashMode desiredFlashMode = _lastSettings.FlashMode switch
                    {
                        CameraFlashMode.On => AVCaptureFlashMode.On,
                        CameraFlashMode.Auto => AVCaptureFlashMode.Auto,
                        _ => AVCaptureFlashMode.Off
                    };
                    if (_device != null && _device.HasFlash &&
                        _photoOutput.SupportedFlashModes.Contains(desiredFlashMode))
                    {
                        photoSettings.FlashMode = desiredFlashMode;
                    }

                    var conn = _photoOutput.ConnectionFromMediaType(AVMediaTypes.Video.GetConstant()!);
                    ApplyConnectionOrientation(conn);

                    PlayShutterSound();
                    _photoOutput.CapturePhoto(photoSettings, this);
                }
                catch (Exception ex)
                {
                    _captureTcs = null;
                    tcs.TrySetResult(new CameraCaptureResult(false, ErrorMessage: ex.Message));
                }
            });

            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            return await tcs.Task.ConfigureAwait(false);
        }

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
        {
            // Honest not-supported: Apple ProRAW stills are requested through CapturePhotoAsync(captureRaw: true).
            // Multi-frame stacking needs the CameraRawFrame contract fed from Bayer data, which AVFoundation does
            // not expose through this head, so no frames are fabricated here.
            System.Diagnostics.Debug.WriteLine("[Fujify iOS Camera] RAW burst not supported on iOS; returning empty list.");
            return Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());
        }

        public async Task<IReadOnlyList<CameraBurstFrame>> CaptureJpegBurstAsync(int frameCount, CancellationToken ct = default)
        {
            int count = Math.Clamp(frameCount, 1, JpegBurstMaxFrames);
            var tcs = new TaskCompletionSource<IReadOnlyList<CameraBurstFrame>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var startedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            _sessionQueue.DispatchAsync(() =>
            {
                try
                {
                    if (_photoOutput == null || _device == null || _session == null || !_capabilities.SupportsJpegBurst)
                    {
                        startedTcs.TrySetResult(false);
                        return;
                    }

                    lock (_burstSync)
                    {
                        if (_burstTcs != null)
                        {
                            startedTcs.TrySetResult(false);
                            return;
                        }
                        _burstTcs = tcs;
                        _burstFrames = new List<CameraBurstFrame>(count);
                        _burstTargetCount = count;
                    }

                    LockBurstExposureAndWhiteBalance();
                    PlayShutterSound();

                    // Ask for packed BGRA preview photos so each frame arrives as display-referred
                    // pixels; devices that do not list BGRA fall back to Skia-decoding the JPEG.
                    var previewFormat = TryBuildBurstPreviewPhotoFormat();
                    for (int i = 0; i < count; i++)
                    {
                        var settings = AVCapturePhotoSettings.Create();
                        if (previewFormat != null)
                        {
                            settings.PreviewPhotoFormat = previewFormat;
                        }
                        _photoOutput.CapturePhoto(settings, this);
                    }
                    startedTcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] CaptureJpegBurst error: {ex}");
                    FinalizeJpegBurst();
                    startedTcs.TrySetResult(false);
                }
            });

            if (!await startedTcs.Task.ConfigureAwait(false))
            {
                return Array.Empty<CameraBurstFrame>();
            }

            // Never hang the shutter: a missing photo callback returns the frames received so far.
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var reg = timeoutCts.Token.Register(FinalizeJpegBurst);
            return await tcs.Task.ConfigureAwait(false);
        }

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
            => StartVideoRecordingAsync(outputPath, CameraVideoSettings.Default(recordAudio), ct);

        public async Task<bool> StartVideoRecordingAsync(string outputPath, CameraVideoSettings settings, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                return false;
            }

            bool recordAudio = settings.RecordAudio;
            if (recordAudio)
            {
                var audioStatus = AVCaptureDevice.GetAuthorizationStatus(AVAuthorizationMediaType.Audio);
                if (audioStatus == AVAuthorizationStatus.NotDetermined)
                {
                    recordAudio = await AVCaptureDevice.RequestAccessForMediaTypeAsync(AVAuthorizationMediaType.Audio).ConfigureAwait(false);
                }
                else if (audioStatus != AVAuthorizationStatus.Authorized)
                {
                    recordAudio = false;
                }
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sessionQueue.DispatchAsync(() =>
            {
                try
                {
                    if (_session == null || _device == null || _isRecordingVideo)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }

                    string? dir = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    var movie = new AVCaptureMovieFileOutput();
                    NSString preferredPreset = ResolveVideoPreset(settings.Resolution);
                    _session.BeginConfiguration();

                    // AVCaptureMovieFileOutput is not supported by the Photo preset, so the recording
                    // always runs on a video preset (the requested tier, or High as the fallback) and
                    // the Photo preset is restored on stop.
                    if (_session.CanSetSessionPreset(preferredPreset))
                    {
                        _session.SessionPreset = preferredPreset;
                        _videoUsesHighPreset = true;
                    }
                    else if (!_session.CanAddOutput(movie) && _session.CanSetSessionPreset(AVCaptureSession.PresetHigh))
                    {
                        _session.SessionPreset = AVCaptureSession.PresetHigh;
                        _videoUsesHighPreset = true;
                    }

                    bool added = _session.CanAddOutput(movie);
                    if (added)
                    {
                        _session.AddOutput(movie);
                    }

                    if (added && recordAudio)
                    {
                        var audioDevice = AVCaptureDevice.GetDefaultDevice(AVMediaTypes.Audio);
                        if (audioDevice != null)
                        {
                            var audioInput = AVCaptureDeviceInput.FromDevice(audioDevice, out _);
                            if (audioInput != null && _session.CanAddInput(audioInput))
                            {
                                _session.AddInput(audioInput);
                                _audioInput = audioInput;
                            }
                            else
                            {
                                audioInput?.Dispose();
                            }
                        }
                    }

                    _session.CommitConfiguration();

                    if (!added)
                    {
                        RestorePhotoPresetAfterVideo();
                        movie.Dispose();
                        tcs.TrySetResult(false);
                        return;
                    }

                    ApplyRecordingFrameRate(_device, settings.FrameRate);
                    ConfigureMovieOutput(movie, settings);

                    _movieOutput = movie;
                    _videoStopTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    movie.StartRecordingToOutputFile(NSUrl.FromFilename(outputPath), this);
                    _isRecordingVideo = true;
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] StartVideoRecording error: {ex}");
                    _isRecordingVideo = false;
                    _videoStopTcs = null;
                    if (_movieOutput != null || _audioInput != null || _videoUsesHighPreset)
                    {
                        TearDownVideoOutputs();
                    }
                    tcs.TrySetResult(false);
                }
            });
            return await tcs.Task.ConfigureAwait(false);
        }

        private void RestorePhotoPresetAfterVideo()
        {
            if (!_videoUsesHighPreset || _session == null)
            {
                return;
            }

            _videoUsesHighPreset = false;
            if (_session.CanSetSessionPreset(AVCaptureSession.PresetPhoto))
            {
                _session.BeginConfiguration();
                _session.SessionPreset = AVCaptureSession.PresetPhoto;
                _session.CommitConfiguration();
            }
        }

        private static NSString ResolveVideoPreset(string resolution) => resolution switch
        {
            "720p" => AVCaptureSession.Preset1280x720,
            "4K" => AVCaptureSession.Preset3840x2160,
            _ => AVCaptureSession.Preset1920x1080
        };

        /// <summary>
        /// Applies codec, bitrate, frame rate, stabilization and orientation to the movie output's
        /// video connection. Unsupported requests degrade silently to the device defaults: the UI
        /// only offers advertised combinations, so a miss here is a driver quirk, not a dead control.
        /// </summary>
        private static void ConfigureMovieOutput(AVCaptureMovieFileOutput movie, CameraVideoSettings settings)
        {
            try
            {
                var connection = movie.ConnectionFromMediaType(AVMediaTypes.Video.GetConstant()!);
                if (connection == null)
                {
                    return;
                }

                ApplyVideoOrientation(connection, settings.Orientation);

                if (settings.Stabilize && connection.SupportsVideoStabilization)
                {
                    connection.PreferredVideoStabilizationMode = AVCaptureVideoStabilizationMode.Standard;
                }

                NSString? codecKey = settings.Codec == CameraVideoCodec.Hevc
                    ? AVVideoCodecType.Hevc.GetConstant()
                    : AVVideoCodecType.H264.GetConstant();
                if (codecKey == null)
                {
                    return;
                }
                var (presetW, presetH) = CameraVideoSettingsPlanner.ResolveEncodeSize(settings.Resolution, 1920, 1080);
                int bitrate = settings.BitrateBps > 0
                    ? settings.BitrateBps
                    : CameraVideoSettingsPlanner.BitrateBps(presetW, presetH, settings.FrameRate, settings.BitrateQuality);

                var compression = new NSDictionary<NSString, NSObject>(
                    new[] { AVVideo.AverageBitRateKey, AVVideo.ExpectedSourceFrameRateKey },
                    new NSObject[] { NSNumber.FromInt32(bitrate), NSNumber.FromInt32(settings.FrameRate) });
                var outputSettings = new NSDictionary<NSString, NSObject>(
                    new[] { AVVideo.CodecKey, AVVideo.CompressionPropertiesKey },
                    new NSObject[] { codecKey, compression });

                movie.SetOutputSettings(outputSettings, connection);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Video output settings warning: {ex.Message}");
            }
        }

        private static void ApplyVideoOrientation(AVCaptureConnection connection, string orientation)
        {
            if (orientation == "Portrait" || orientation == "Landscape")
            {
                var fixedOrientation = orientation == "Portrait"
                    ? AVCaptureVideoOrientation.Portrait
                    : AVCaptureVideoOrientation.LandscapeRight;
                if (OperatingSystem.IsIOSVersionAtLeast(17))
                {
                    nfloat angle = orientation == "Portrait" ? 90 : 0;
                    if (connection.IsVideoRotationAngleSupported(angle))
                    {
                        connection.VideoRotationAngle = angle;
                    }
                }
                else
                {
#pragma warning disable CA1422
                    if (connection.SupportsVideoOrientation)
                    {
                        connection.VideoOrientation = fixedOrientation;
                    }
#pragma warning restore CA1422
                }
                return;
            }

            ApplyConnectionOrientation(connection);
        }

        private void ApplyRecordingFrameRate(AVCaptureDevice? device, int frameRate)
        {
            if (device == null || frameRate <= 0)
            {
                return;
            }

            try
            {
                if (!device.LockForConfiguration(out _))
                {
                    return;
                }
                try
                {
                    _savedVideoMinFrameDuration = device.ActiveVideoMinFrameDuration;
                    device.ActiveVideoMinFrameDuration = CMTime.FromSeconds(1.0 / frameRate, 1_000_000);
                }
                finally
                {
                    device.UnlockForConfiguration();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Frame rate warning: {ex.Message}");
            }
        }

        private void RestoreRecordingFrameRate()
        {
            var saved = _savedVideoMinFrameDuration;
            _savedVideoMinFrameDuration = null;
            if (saved == null || _device == null)
            {
                return;
            }

            try
            {
                if (!_device.LockForConfiguration(out _))
                {
                    return;
                }
                try
                {
                    if (saved.Value.IsNumeric)
                    {
                        _device.ActiveVideoMinFrameDuration = saved.Value;
                    }
                }
                finally
                {
                    _device.UnlockForConfiguration();
                }
            }
            catch { }
        }

        public async Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
        {
            var beginTcs = new TaskCompletionSource<AVCaptureMovieFileOutput?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sessionQueue.DispatchAsync(() =>
            {
                var movie = _movieOutput;
                if (movie == null || _videoStopTcs == null || !_isRecordingVideo)
                {
                    beginTcs.TrySetResult(null);
                    return;
                }

                _isRecordingVideo = false;
                try
                {
                    if (movie.Recording)
                    {
                        movie.StopRecording();
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] StopRecording warning: {ex.Message}");
                }
                beginTcs.TrySetResult(movie);
            });

            if (await beginTcs.Task.ConfigureAwait(false) == null)
            {
                return null;
            }

            var stopTcs = _videoStopTcs;
            if (stopTcs == null)
            {
                return null;
            }

            // Never hang the shutter if AVFoundation fails to deliver the finish callback.
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            using var reg = timeoutCts.Token.Register(() => stopTcs.TrySetResult(null));
            return await stopTcs.Task.ConfigureAwait(false);
        }

        [Export("captureOutput:didStartRecordingToOutputFileAtURL:fromConnections:")]
        public void DidStartRecording(AVCaptureFileOutput captureOutput, NSUrl outputFileUrl, NSObject[] connections)
        {
            System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Video recording started: {outputFileUrl?.Path}");
        }

        [Export("captureOutput:didFinishRecordingToOutputFileAtURL:fromConnections:error:")]
        public void FinishedRecording(AVCaptureFileOutput captureOutput, NSUrl outputFileUrl, NSObject[] connections, NSError? error)
        {
            string? path = outputFileUrl?.Path;
            bool success = error == null;
            if (error != null)
            {
                // A stopped-by-user recording reports an error with this flag set to true.
                var flag = error.UserInfo?[AVErrorKeys.RecordingSuccessfullyFinished] as NSNumber;
                success = flag?.BoolValue ?? false;
            }

            var stopTcs = _videoStopTcs;
            _videoStopTcs = null;
            _sessionQueue.DispatchAsync(TearDownVideoOutputs);
            stopTcs?.TrySetResult(success && path != null && File.Exists(path) ? path : null);
        }

        private void TearDownVideoOutputs()
        {
            try
            {
                if (_session != null)
                {
                    _session.BeginConfiguration();
                    if (_movieOutput != null)
                    {
                        _session.RemoveOutput(_movieOutput);
                    }
                    if (_audioInput != null)
                    {
                        _session.RemoveInput(_audioInput);
                    }
                    if (_videoUsesHighPreset && _session.CanSetSessionPreset(AVCaptureSession.PresetPhoto))
                    {
                        _session.SessionPreset = AVCaptureSession.PresetPhoto;
                    }
                    _session.CommitConfiguration();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Video teardown warning: {ex.Message}");
            }
            finally
            {
                _videoUsesHighPreset = false;
                RestoreRecordingFrameRate();
                _audioInput?.Dispose();
                _audioInput = null;
                _movieOutput?.Dispose();
                _movieOutput = null;
            }
        }

        /// <summary>
        /// Observes the system taking the session away (phone call, another app claiming the
        /// camera, capture-device being reconfigured). The session object itself is replaced on the
        /// next <see cref="StartAsync"/>, so reopening after an interruption is a normal reopen.
        /// </summary>
        private void AddSessionObservers(AVCaptureSession session)
        {
            RemoveSessionObservers();
            try
            {
                _interruptionObserver = NSNotificationCenter.DefaultCenter.AddObserver(
                    AVCaptureSession.WasInterruptedNotification,
                    OnSessionInterrupted,
                    session);
                _interruptionEndedObserver = NSNotificationCenter.DefaultCenter.AddObserver(
                    AVCaptureSession.InterruptionEndedNotification,
                    OnSessionInterruptionEnded,
                    session);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Interruption observers unavailable: {ex}");
            }
        }

        private void RemoveSessionObservers()
        {
            try
            {
                if (_interruptionObserver != null)
                {
                    NSNotificationCenter.DefaultCenter.RemoveObserver(_interruptionObserver);
                    _interruptionObserver = null;
                }
                if (_interruptionEndedObserver != null)
                {
                    NSNotificationCenter.DefaultCenter.RemoveObserver(_interruptionEndedObserver);
                    _interruptionEndedObserver = null;
                }
            }
            catch { }
        }

        private void OnSessionInterrupted(NSNotification notification)
        {
            if (_isStopping) return;

            int reasonCode = -1;
            try
            {
                if (notification.UserInfo is { } info &&
                    info[AVCaptureSession.InterruptionReasonKey] is NSNumber number)
                {
                    reasonCode = number.Int32Value;
                }
            }
            catch { }

            System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Session interrupted (reason {reasonCode}).");
            try
            {
                SessionLost?.Invoke($"AVCaptureSession interrupted (reason {reasonCode})");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] SessionLost handler failed: {ex}");
            }
        }

        private void OnSessionInterruptionEnded(NSNotification notification)
        {
            System.Diagnostics.Debug.WriteLine("[Fujify iOS Camera] Session interruption ended.");
        }

        private void DiscoverDevices()
        {
            var types = new List<AVCaptureDeviceType>
            {
                AVCaptureDeviceType.BuiltInWideAngleCamera,
                AVCaptureDeviceType.BuiltInUltraWideCamera,
                AVCaptureDeviceType.BuiltInTelephotoCamera
            };

            using var discovery = AVCaptureDeviceDiscoverySession.Create(
                types.ToArray(),
                AVMediaTypes.Video,
                AVCaptureDevicePosition.Unspecified);

            _discoveredDevices = discovery.Devices.ToList();
        }

        private void SetupSession(AVCaptureDevice device)
        {
            if (_session != null && _session.Running)
            {
                _session.StopRunning();
            }

            _session = new AVCaptureSession
            {
                SessionPreset = AVCaptureSession.PresetPhoto
            };
            AddSessionObservers(_session);

            _session.BeginConfiguration();
            _device = device;
            _input = AVCaptureDeviceInput.FromDevice(device, out var err);
            if (_input != null && _session.CanAddInput(_input))
            {
                _session.AddInput(_input);
            }

            _photoOutput = new AVCapturePhotoOutput();
            if (_session.CanAddOutput(_photoOutput))
            {
                _session.AddOutput(_photoOutput);
            }

            _videoOutput = new AVCaptureVideoDataOutput
            {
                AlwaysDiscardsLateVideoFrames = true,
                WeakVideoSettings = new NSDictionary(
                    CVPixelBuffer.PixelFormatTypeKey,
                    NSNumber.FromInt32((int)CVPixelFormatType.CV32BGRA))
            };
            _videoOutput.SetSampleBufferDelegate(this, _sessionQueue);
            if (_session.CanAddOutput(_videoOutput))
            {
                _session.AddOutput(_videoOutput);
            }

            var videoConn = _videoOutput.ConnectionFromMediaType(AVMediaTypes.Video.GetConstant()!);
            if (videoConn != null)
            {
                if (OperatingSystem.IsIOSVersionAtLeast(17))
                {
                    if (videoConn.IsVideoRotationAngleSupported(90)) videoConn.VideoRotationAngle = 90;
                }
                else
                {
#pragma warning disable CA1422
                    if (videoConn.SupportsVideoOrientation) videoConn.VideoOrientation = AVCaptureVideoOrientation.Portrait;
#pragma warning restore CA1422
                }
                if (videoConn.SupportsVideoMirroring && device.Position == AVCaptureDevicePosition.Front)
                {
                    videoConn.VideoMirrored = true;
                }
            }

            _session.CommitConfiguration();
            _session.StartRunning();

            var lensOptions = _discoveredDevices.Select(d =>
            {
                string label = d.Position == AVCaptureDevicePosition.Front
                    ? "Front"
                    : d.DeviceType == AVCaptureDeviceType.BuiltInUltraWideCamera
                        ? "0.5x Ultra"
                        : d.DeviceType == AVCaptureDeviceType.BuiltInTelephotoCamera
                            ? "Tele"
                            : "1x Wide";
                return new CameraLensOption(d.UniqueID, label, d.Position == AVCaptureDevicePosition.Front, 24f, d.LensAperture);
            }).ToList();

            var fmt = device.ActiveFormat;
            _capabilities = new MobileCameraCapabilities
            {
                IsAvailable = true,
                SupportsManualIso = device.IsExposureModeSupported(AVCaptureExposureMode.Custom),
                MinIso = (int)Math.Max(25, fmt.MinISO),
                MaxIso = (int)Math.Max(100, fmt.MaxISO),
                SupportsManualShutter = device.IsExposureModeSupported(AVCaptureExposureMode.Custom),
                MinShutterSeconds = fmt.MinExposureDuration.Seconds > 0 ? fmt.MinExposureDuration.Seconds : 1.0 / 8000.0,
                MaxShutterSeconds = fmt.MaxExposureDuration.Seconds > 0 ? Math.Min(1.0, fmt.MaxExposureDuration.Seconds) : 0.5,
                SupportsVariableAperture = false, // iPhone physical lenses have fixed aperture
                CurrentApertureFStop = device.LensAperture > 0.5f ? device.LensAperture : 1.8f,
                SupportsExposureCompensation = device.MaxExposureTargetBias > device.MinExposureTargetBias,
                MinEvBias = device.MinExposureTargetBias,
                MaxEvBias = device.MaxExposureTargetBias,
                EvBiasStep = 0.25f,
                SupportsManualWhiteBalance = device.IsWhiteBalanceModeSupported(AVCaptureWhiteBalanceMode.Locked),
                SupportsRawCapture = _photoOutput.AvailableRawPhotoPixelFormatTypes is { Length: > 0 },
                SupportsFlash = device.HasFlash,
                SupportsJpegBurst = _photoOutput != null,
                MaxJpegBurstFrames = _photoOutput != null ? JpegBurstMaxFrames : 0,
                JpegBurstSourceFormat = CameraBurstSourceFormat.Bgra8888,
                SupportsStabilization = false,
                Video = BuildVideoCapabilities(device, fmt),
                Lenses = lensOptions,
                ActiveLensId = device.UniqueID,
                MinZoomRatio = (float)device.MinAvailableVideoZoomFactor,
                MaxZoomRatio = MathF.Min((float)device.MaxAvailableVideoZoomFactor, 10f),
                CurrentZoomRatio = (float)device.VideoZoomFactor
            };
            // VideoZoomFactor is active-format dependent; keep the cap at a sane 10x of digital zoom.
        }

        /// <summary>
        /// Derives the video recording matrix from the active device: the largest format dimensions
        /// gate 1080p/4K, the frame-rate ranges gate 60 fps, the movie-output codec list gates HEVC,
        /// and the active format reports whether hardware video stabilization is available.
        /// </summary>
        private static CameraVideoCapabilities BuildVideoCapabilities(AVCaptureDevice device, AVCaptureDeviceFormat activeFormat)
        {
            try
            {
                int maxW = 0;
                int maxH = 0;
                double maxFps = 0;
                foreach (AVCaptureDeviceFormat format in device.Formats)
                {
                    var videoDescription = format.FormatDescription as CMVideoFormatDescription;
                    if (videoDescription != null)
                    {
                        var dims = videoDescription.Dimensions;
                        int w = (int)dims.Width;
                        int h = (int)dims.Height;
                        if ((long)w * h > (long)maxW * maxH)
                        {
                            maxW = w;
                            maxH = h;
                        }
                    }

                    var ranges = format.VideoSupportedFrameRateRanges;
                    if (ranges != null)
                    {
                        foreach (AVFrameRateRange range in ranges)
                        {
                            if (range.MaxFrameRate > maxFps)
                            {
                                maxFps = range.MaxFrameRate;
                            }
                        }
                    }
                }

                if (maxW <= 0 || maxH <= 0)
                {
                    maxW = 1920;
                    maxH = 1080;
                }

                var resolutions = new List<string> { "720p" };
                if (maxW >= 1920 && maxH >= 1080)
                {
                    resolutions.Add("1080p");
                }
                if (maxW >= 3840 && maxH >= 2160)
                {
                    resolutions.Add("4K");
                }

                var frameRates = new List<int> { 30 };
                if (maxFps >= 59.5)
                {
                    frameRates.Add(60);
                }

                bool supportsHevc = false;
                try
                {
                    using var codecProbe = new AVCaptureMovieFileOutput();
                    NSString[]? codecs = codecProbe.AvailableVideoCodecTypes;
                    string? hevcConstant = AVVideoCodecType.Hevc.GetConstant()?.ToString();
                    supportsHevc = codecs != null && hevcConstant != null &&
                                   codecs.Any(c => string.Equals(c?.ToString(), hevcConstant, StringComparison.Ordinal));
                }
                catch { }

                bool supportsStabilization = false;
                try
                {
                    supportsStabilization = activeFormat.IsVideoStabilizationModeSupported(AVCaptureVideoStabilizationMode.Standard);
                }
                catch { }

                bool supportsAudio = false;
                try { supportsAudio = AVCaptureDevice.GetDefaultDevice(AVMediaTypes.Audio) != null; } catch { }

                return new CameraVideoCapabilities
                {
                    IsSupported = true,
                    SupportsAudio = supportsAudio,
                    SupportsHevc = supportsHevc,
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

        [Export("captureOutput:didOutputSampleBuffer:fromConnection:")]
        public void DidOutputSampleBuffer(AVCaptureOutput captureOutput, CMSampleBuffer sampleBuffer, AVCaptureConnection connection)
        {
            try
            {
                using var pixelBuffer = sampleBuffer.GetImageBuffer() as CVPixelBuffer;
                if (pixelBuffer == null) return;

                pixelBuffer.Lock(CVPixelBufferLock.ReadOnly);
                try
                {
                    int srcW = (int)pixelBuffer.Width;
                    int srcH = (int)pixelBuffer.Height;
                    int bpr = (int)pixelBuffer.BytesPerRow;
                    IntPtr baseAddr = pixelBuffer.BaseAddress;

                    // Decimate cleanly down to <= 480px wide for ultra-fast 30 FPS viewfinder grading
                    int step = Math.Max(1, Math.Max(srcW, srcH) / 480);
                    int dstW = srcW / step;
                    int dstH = srcH / step;
                    if (dstW <= 0 || dstH <= 0) return;

                    int needed = dstW * dstH * 4;
                    if (_bgraFramePool == null || _bgraFramePool.Length != needed)
                    {
                        _bgraFramePool = new byte[needed];
                    }

                    if (step == 1 && bpr == srcW * 4)
                    {
                        Marshal.Copy(baseAddr, _bgraFramePool, 0, needed);
                    }
                    else
                    {
                        byte[] rowBuf = new byte[srcW * 4];
                        for (int dy = 0; dy < dstH; dy++)
                        {
                            Marshal.Copy(baseAddr + (dy * step) * bpr, rowBuf, 0, srcW * 4);
                            int outRow = dy * dstW * 4;
                            for (int dx = 0; dx < dstW; dx++)
                            {
                                int sOff = dx * step * 4;
                                int dOff = outRow + dx * 4;
                                _bgraFramePool[dOff] = rowBuf[sOff];
                                _bgraFramePool[dOff + 1] = rowBuf[sOff + 1];
                                _bgraFramePool[dOff + 2] = rowBuf[sOff + 2];
                                _bgraFramePool[dOff + 3] = 255;
                            }
                        }
                    }

                    PreviewFrameReceived?.Invoke(_bgraFramePool, dstW, dstH);
                }
                finally
                {
                    pixelBuffer.Unlock(CVPixelBufferLock.ReadOnly);
                }
            }
            catch { }
        }

        [Export("captureOutput:didFinishProcessingPhoto:error:")]
        public void DidFinishProcessingPhoto(AVCapturePhotoOutput output, AVCapturePhoto photo, NSError? error)
        {
            bool burstActive;
            lock (_burstSync)
            {
                burstActive = _burstTcs != null;
            }
            if (burstActive)
            {
                HandleBurstPhoto(photo, error);
                return;
            }

            if (error != null)
            {
                _captureTcs?.TrySetResult(new CameraCaptureResult(false, ErrorMessage: error.LocalizedDescription));
                return;
            }

            try
            {
                var data = photo.FileDataRepresentation;
                if (data == null) return;

                string dir = Path.Combine(Path.GetTempPath(), "Fujifier_Staging");
                Directory.CreateDirectory(dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");

                if (photo.RawPhoto)
                {
                    string dngPath = Path.Combine(dir, $"cam_cap_{stamp}.dng");
                    File.WriteAllBytes(dngPath, data.ToArray());
                    _capturedDngPath = dngPath;
                }
                else
                {
                    string jpgPath = Path.Combine(dir, $"cam_cap_{stamp}.jpg");
                    File.WriteAllBytes(jpgPath, data.ToArray());
                    _capturedJpegPath = jpgPath;
                }
            }
            catch (Exception ex)
            {
                _captureTcs?.TrySetResult(new CameraCaptureResult(false, ErrorMessage: ex.Message));
            }
        }

        [Export("captureOutput:didFinishCaptureForResolvedSettings:error:")]
        public void DidFinishCapture(AVCapturePhotoOutput output, AVCaptureResolvedPhotoSettings resolvedSettings, NSError? error)
        {
            bool burstActive;
            lock (_burstSync)
            {
                burstActive = _burstTcs != null;
            }
            if (burstActive)
            {
                if (error != null)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Burst photo capture finished with error: {error.LocalizedDescription}");
                    FinalizeJpegBurst();
                }
                return;
            }

            var tcs = _captureTcs;
            _captureTcs = null;
            if (tcs == null) return;

            if (error != null)
            {
                tcs.TrySetResult(new CameraCaptureResult(false, ErrorMessage: error.LocalizedDescription));
                return;
            }

            tcs.TrySetResult(new CameraCaptureResult(
                !string.IsNullOrEmpty(_capturedJpegPath) || !string.IsNullOrEmpty(_capturedDngPath),
                _capturedJpegPath,
                _capturedDngPath));
        }

        private void HandleBurstPhoto(AVCapturePhoto photo, NSError? error)
        {
            if (error != null)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Burst frame error: {error.LocalizedDescription}");
                FinalizeJpegBurst();
                return;
            }

            var frame = TryCopyBurstFrame(photo);
            bool done;
            lock (_burstSync)
            {
                if (_burstTcs == null || _burstFrames == null) return;
                if (frame != null)
                {
                    _burstFrames.Add(frame);
                }
                _burstCallbacks++;
                done = _burstCallbacks >= _burstTargetCount;
            }

            if (done)
            {
                FinalizeJpegBurst();
            }
        }

        private CameraBurstFrame? TryCopyBurstFrame(AVCapturePhoto photo)
        {
            long timestampNs = photo.Timestamp.Seconds > 0
                ? (long)(photo.Timestamp.Seconds * 1_000_000_000.0)
                : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;
            var asShot = BuildBurstAsShot(photo);

            // Primary: the packed BGRA preview pixel buffer requested at burst start.
            var preview = photo.PreviewPixelBuffer;
            if (preview != null)
            {
                int width = (int)preview.Width;
                int height = (int)preview.Height;
                int rowBytes = (int)preview.BytesPerRow;
                IntPtr baseAddress = preview.BaseAddress;
                if (width > 0 && height > 0 && rowBytes >= width * 4 && baseAddress != IntPtr.Zero)
                {
                    var packed = new byte[width * height * 4];
                    preview.Lock(CVPixelBufferLock.ReadOnly);
                    try
                    {
                        if (rowBytes == width * 4)
                        {
                            Marshal.Copy(baseAddress, packed, 0, packed.Length);
                        }
                        else
                        {
                            var row = new byte[width * 4];
                            for (int y = 0; y < height; y++)
                            {
                                Marshal.Copy(baseAddress + y * rowBytes, row, 0, row.Length);
                                Buffer.BlockCopy(row, 0, packed, y * row.Length, row.Length);
                            }
                        }
                    }
                    finally
                    {
                        preview.Unlock(CVPixelBufferLock.ReadOnly);
                    }

                    return new CameraBurstFrame
                    {
                        SourceFormat = CameraBurstSourceFormat.Bgra8888,
                        Width = width,
                        Height = height,
                        Y = new CameraBurstPlane(packed, width * 4, 4),
                        TimestampNs = timestampNs,
                        AsShot = asShot
                    };
                }
            }

            // Fallback: the device did not deliver a BGRA preview photo; decode the
            // processed JPEG at a bounded size instead of fabricating pixels.
            using var jpeg = photo.FileDataRepresentation;
            return jpeg != null ? DecodeBurstJpeg(jpeg.ToArray(), asShot, timestampNs) : null;
        }

        private static CameraBurstFrame? DecodeBurstJpeg(byte[] jpegBytes, CameraBurstAsShot asShot, long timestampNs)
        {
            try
            {
                using var data = SKData.CreateCopy(jpegBytes);
                using var codec = SKCodec.Create(data);
                if (codec == null)
                {
                    return null;
                }

                var source = codec.Info;
                float scale = Math.Min(1f, (float)BurstPreviewMaxDimension / Math.Max(source.Width, source.Height));
                var target = codec.GetScaledDimensions(scale);
                if (target.Width <= 0 || target.Height <= 0)
                {
                    return null;
                }

                var info = new SKImageInfo(target.Width, target.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                using var bitmap = new SKBitmap(info);
                var result = codec.GetPixels(info, bitmap.GetPixels());
                if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput)
                {
                    return null;
                }

                int width = target.Width;
                int height = target.Height;
                var packed = new byte[width * height * 4];
                IntPtr sourcePixels = bitmap.GetPixels();
                int sourceRowBytes = bitmap.RowBytes;
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(sourcePixels + y * sourceRowBytes, packed, y * width * 4, width * 4);
                }
                for (int i = 3; i < packed.Length; i += 4)
                {
                    packed[i] = 255;
                }

                return new CameraBurstFrame
                {
                    SourceFormat = CameraBurstSourceFormat.Bgra8888,
                    Width = width,
                    Height = height,
                    Y = new CameraBurstPlane(packed, width * 4, 4),
                    TimestampNs = timestampNs,
                    AsShot = asShot
                };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Burst JPEG decode warning: {ex.Message}");
                return null;
            }
        }

        private CameraBurstAsShot BuildBurstAsShot(AVCapturePhoto photo)
        {
            int iso = _lastSettings.Iso;
            long exposureNs = (long)(_lastSettings.ShutterSeconds * 1_000_000_000.0);
            float[] neutral = [0.5f, 1f, 0.6f];
            float[] gains = [1f, 1f, 1f, 1f];

            // Exif carries the actual per-frame exposure; iOS exposes no sensor
            // neutral point to third-party apps, so neutral stays best-effort.
            try
            {
                var exif = photo.Properties?.Exif;
                if (exif != null)
                {
                    object? isoValue = exif.ISOSpeedRatings;
                    if (isoValue is NSArray isoArray && isoArray.Count > 0
                        && isoArray.GetItem<NSObject>(0) is NSNumber isoItem)
                    {
                        iso = isoItem.Int32Value;
                    }
                    else if (isoValue is NSNumber isoNumber)
                    {
                        iso = isoNumber.Int32Value;
                    }

                    object? exposureValue = exif.ExposureTime;
                    if (exposureValue is NSNumber exposureNumber && exposureNumber.DoubleValue > 0)
                    {
                        exposureNs = (long)(exposureNumber.DoubleValue * 1_000_000_000.0);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Burst metadata warning: {ex.Message}");
            }

            try
            {
                var device = _device;
                if (device != null)
                {
                    var wbGains = device.DeviceWhiteBalanceGains;
                    float r = wbGains.RedGain;
                    float g = wbGains.GreenGain;
                    float b = wbGains.BlueGain;
                    if (float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b) && r > 0 && g > 0 && b > 0)
                    {
                        // Device gains multiply the sensor to neutral; the neutral
                        // colour is therefore proportional to the inverse gains.
                        gains = [r, g, g, b];
                        float nr = 1f / r;
                        float ng = 1f / g;
                        float nb = 1f / b;
                        float min = MathF.Min(nr, MathF.Min(ng, nb));
                        neutral = [nr / min, ng / min, nb / min];
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Burst white-balance warning: {ex.Message}");
            }

            return new CameraBurstAsShot(iso, exposureNs, neutral, gains);
        }

        private NSDictionary<NSString, NSObject>? TryBuildBurstPreviewPhotoFormat()
        {
            try
            {
                using var probe = AVCapturePhotoSettings.Create();
                var formats = probe.AvailablePreviewPhotoPixelFormatTypes;
                if (formats == null || !formats.Any(f => f.UInt32Value == (uint)CVPixelFormatType.CV32BGRA))
                {
                    return null;
                }

                var keys = new List<NSString> { CVPixelBuffer.PixelFormatTypeKey };
                var values = new List<NSObject> { NSNumber.FromInt32((int)CVPixelFormatType.CV32BGRA) };

                // Bound per-frame memory: the preview photo is a scaled BGRA copy of
                // the processed still, not a second full-resolution photo.
                var dims = (_device?.ActiveFormat.FormatDescription as CMVideoFormatDescription)?.Dimensions;
                if (dims.HasValue && dims.Value.Width > 0 && dims.Value.Height > 0)
                {
                    double scale = Math.Min(1.0, (double)BurstPreviewMaxDimension / Math.Max(dims.Value.Width, dims.Value.Height));
                    int previewWidth = Math.Max(2, ((int)(dims.Value.Width * scale)) & ~1);
                    int previewHeight = Math.Max(2, ((int)(dims.Value.Height * scale)) & ~1);
                    keys.Add(CVPixelBuffer.WidthKey);
                    values.Add(NSNumber.FromInt32(previewWidth));
                    keys.Add(CVPixelBuffer.HeightKey);
                    values.Add(NSNumber.FromInt32(previewHeight));
                }

                return new NSDictionary<NSString, NSObject>(keys.ToArray(), values.ToArray());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Burst preview format unavailable: {ex.Message}");
                return null;
            }
        }

        private void FinalizeJpegBurst()
        {
            TaskCompletionSource<IReadOnlyList<CameraBurstFrame>>? tcs;
            CameraBurstFrame[] frames;
            lock (_burstSync)
            {
                tcs = _burstTcs;
                if (tcs == null)
                {
                    return;
                }
                _burstTcs = null;
                frames = _burstFrames?.ToArray() ?? Array.Empty<CameraBurstFrame>();
                _burstFrames = null;
                _burstTargetCount = 0;
                _burstCallbacks = 0;
            }

            _sessionQueue.DispatchAsync(RestoreBurstExposureAndWhiteBalance);
            tcs.TrySetResult(frames);
        }

        private void LockBurstExposureAndWhiteBalance()
        {
            var device = _device;
            if (device == null || !device.LockForConfiguration(out _))
            {
                return;
            }

            try
            {
                if (device.IsExposureModeSupported(AVCaptureExposureMode.Locked))
                {
                    _burstPreviousExposureMode = device.ExposureMode;
                    _burstRestoreExposureMode = true;
                    device.ExposureMode = AVCaptureExposureMode.Locked;
                }
                if (device.IsWhiteBalanceModeSupported(AVCaptureWhiteBalanceMode.Locked))
                {
                    _burstPreviousWhiteBalanceMode = device.WhiteBalanceMode;
                    _burstRestoreWhiteBalanceMode = true;
                    device.WhiteBalanceMode = AVCaptureWhiteBalanceMode.Locked;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Burst AE/AWB lock warning: {ex.Message}");
            }
            finally
            {
                device.UnlockForConfiguration();
            }
        }

        private void RestoreBurstExposureAndWhiteBalance()
        {
            if (!_burstRestoreExposureMode && !_burstRestoreWhiteBalanceMode)
            {
                return;
            }

            bool restoreExposure = _burstRestoreExposureMode;
            bool restoreWhiteBalance = _burstRestoreWhiteBalanceMode;
            _burstRestoreExposureMode = false;
            _burstRestoreWhiteBalanceMode = false;

            var device = _device;
            if (device == null || !device.LockForConfiguration(out _))
            {
                return;
            }

            try
            {
                if (restoreExposure && device.IsExposureModeSupported(_burstPreviousExposureMode))
                {
                    device.ExposureMode = _burstPreviousExposureMode;
                }
                if (restoreWhiteBalance && device.IsWhiteBalanceModeSupported(_burstPreviousWhiteBalanceMode))
                {
                    device.WhiteBalanceMode = _burstPreviousWhiteBalanceMode;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] Burst AE/AWB restore warning: {ex.Message}");
            }
            finally
            {
                device.UnlockForConfiguration();
            }
        }

        private static void ApplyConnectionOrientation(AVCaptureConnection? conn)
        {
            if (conn == null) return;
            var orientation = GetInterfaceOrientation();
            if (OperatingSystem.IsIOSVersionAtLeast(17))
            {
                nfloat angle = orientation switch
                {
                    UIInterfaceOrientation.LandscapeLeft => 180,
                    UIInterfaceOrientation.LandscapeRight => 0,
                    UIInterfaceOrientation.PortraitUpsideDown => 270,
                    _ => 90
                };
                if (conn.IsVideoRotationAngleSupported(angle))
                {
                    conn.VideoRotationAngle = angle;
                }
            }
            else
            {
#pragma warning disable CA1422
                if (conn.SupportsVideoOrientation)
                {
                    conn.VideoOrientation = orientation switch
                    {
                        UIInterfaceOrientation.LandscapeLeft => AVCaptureVideoOrientation.LandscapeLeft,
                        UIInterfaceOrientation.LandscapeRight => AVCaptureVideoOrientation.LandscapeRight,
                        UIInterfaceOrientation.PortraitUpsideDown => AVCaptureVideoOrientation.PortraitUpsideDown,
                        _ => AVCaptureVideoOrientation.Portrait
                    };
                }
#pragma warning restore CA1422
            }
        }

        private static UIInterfaceOrientation GetInterfaceOrientation()
        {
            if (OperatingSystem.IsIOSVersionAtLeast(16))
            {
                var scene = UIApplication.SharedApplication.ConnectedScenes
                    .OfType<UIWindowScene>()
                    .FirstOrDefault();
                return scene?.EffectiveGeometry.InterfaceOrientation ?? UIInterfaceOrientation.Portrait;
            }

            // UIWindowScene.EffectiveGeometry is iOS 16+; the plist only allows portrait/upside-down
            // single-orientation modes below that.
            return UIInterfaceOrientation.Portrait;
        }

        /// <summary>
        /// Device-to-screen rotation in the same convention as Android's display rotation:
        /// portrait 0, landscape with the phone top to the left 90, upside-down 180, top to the right 270.
        /// </summary>
        private static int GetLevelDisplayRotationDeg() => GetInterfaceOrientation() switch
        {
            UIInterfaceOrientation.LandscapeLeft => 90,
            UIInterfaceOrientation.LandscapeRight => 270,
            UIInterfaceOrientation.PortraitUpsideDown => 180,
            _ => 0
        };

        private void StartLevelUpdates()
        {
            if (_levelActive || !_motionManager.DeviceMotionAvailable)
            {
                return;
            }

            _levelActive = true;
            _motionManager.DeviceMotionUpdateInterval = 1.0 / 30.0;
            _motionManager.StartDeviceMotionUpdates(CMAttitudeReferenceFrame.XArbitraryZVertical, _motionQueue, OnDeviceMotion);
        }

        private void StopLevelUpdates()
        {
            if (!_levelActive)
            {
                return;
            }

            _levelActive = false;
            try
            {
                _motionManager.StopDeviceMotionUpdates();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify iOS Camera] StopDeviceMotionUpdates warning: {ex.Message}");
            }
        }

        private void OnDeviceMotion(CMDeviceMotion? motion, NSError? error)
        {
            if (error != null || motion == null)
            {
                return;
            }

            try
            {
                // Gravity is in g units (1.0 == 9.81 m/s^2). Below ~0.22 g horizontal the device is
                // nearly flat and the horizon is undefined; keep the last emitted angle stable.
                var g = motion.Gravity;
                double horizontal = Math.Sqrt(g.X * g.X + g.Y * g.Y);
                if (horizontal < 0.22)
                {
                    return;
                }

                // CMDeviceMotion.Gravity is the negative of the Android gravity reading, hence -g.X, -g.Y.
                // The level is drawn in display space, so the device-to-screen rotation from the window
                // scene's interface orientation is subtracted exactly like Android's display rotation.
                int displayRotationDeg = GetLevelDisplayRotationDeg();
                double rawDeg = CameraLevelMath.ComputeHorizonAngleDeg(-g.X, -g.Y, displayRotationDeg);

                bool rotationChanged = _levelDisplayRotationDeg != displayRotationDeg;
                _levelDisplayRotationDeg = displayRotationDeg;
                _smoothedLevelDeg = rotationChanged
                    ? rawDeg
                    : CameraLevelMath.NormalizeDeg(_smoothedLevelDeg +
                        CameraLevelMath.ShortestDeltaDeg(_smoothedLevelDeg, rawDeg) * 0.25);

                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                long elapsedMs = (now - _lastLevelDispatchTicks) * 1000 / System.Diagnostics.Stopwatch.Frequency;
                if (elapsedMs < 40)
                {
                    return;
                }
                _lastLevelDispatchTicks = now;
                LevelAngleChanged?.Invoke(Math.Clamp(_smoothedLevelDeg, -180.0, 180.0));
            }
            catch
            {
            }
        }

        public new void Dispose()
        {
            StopLevelUpdates();
            _ = StopAsync();
            _motionManager.Dispose();
            base.Dispose();
        }
    }
}
