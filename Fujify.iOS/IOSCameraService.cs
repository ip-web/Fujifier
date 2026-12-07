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
using UIKit;

namespace Fujify.iOS
{
    public sealed class IOSCameraService : NSObject, IMobileCameraService, IAVCaptureVideoDataOutputSampleBufferDelegate, IAVCapturePhotoCaptureDelegate, IAVCaptureFileOutputRecordingDelegate
    {
        private readonly DispatchQueue _sessionQueue = new("com.ipweb.fujifier.camera");
        private readonly NSOperationQueue _motionQueue = new() { MaxConcurrentOperationCount = 1 };
        private AVCaptureSession? _session;
        private AVCaptureDevice? _device;
        private AVCaptureDeviceInput? _input;
        private AVCapturePhotoOutput? _photoOutput;
        private AVCaptureVideoDataOutput? _videoOutput;
        private AVCaptureMovieFileOutput? _movieOutput;
        private AVCaptureDeviceInput? _audioInput;

        private readonly CMMotionManager _motionManager = new();
        private bool _levelActive;
        private double _smoothedLevelDeg;
        private long _lastLevelDispatchTicks;

        private bool _isRecordingVideo;
        private bool _videoUsesHighPreset;
        private TaskCompletionSource<string?>? _videoStopTcs;

        private MobileCameraCapabilities _capabilities = new();
        private MobileCameraSettings _lastSettings = new();
        private List<AVCaptureDevice> _discoveredDevices = new();
        private byte[]? _bgraFramePool;

        private TaskCompletionSource<CameraCaptureResult>? _captureTcs;
        private string? _capturedJpegPath;
        private string? _capturedDngPath;

        public event Action<byte[], int, int>? PreviewFrameReceived;
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged;
        public event Action<double>? LevelAngleChanged;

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
            await StopVideoRecordingAsync().ConfigureAwait(false);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sessionQueue.DispatchAsync(() =>
            {
                try
                {
                    StopLevelUpdates();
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

                    if (_device != null && _device.HasFlash && _photoOutput.SupportedFlashModes.Contains(AVCaptureFlashMode.On))
                    {
                        photoSettings.FlashMode = _lastSettings.FlashEnabled ? AVCaptureFlashMode.On : AVCaptureFlashMode.Off;
                    }

                    var conn = _photoOutput.ConnectionFromMediaType(AVMediaTypes.Video.GetConstant()!);
                    ApplyConnectionOrientation(conn);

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
            // Multi-frame stacking needs the YUV/P010 CameraBurstFrame contract, which AVFoundation does not
            // expose through this head, so no frames are fabricated here.
            System.Diagnostics.Debug.WriteLine("[Fujify iOS Camera] RAW burst not supported on iOS; returning empty list.");
            return Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());
        }

        public async Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                return false;
            }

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
                    _session.BeginConfiguration();

                    // AVCaptureMovieFileOutput is not supported by the Photo preset; drop to High for the
                    // recording and restore Photo on stop.
                    if (!_session.CanAddOutput(movie) && _session.CanSetSessionPreset(AVCaptureSession.PresetHigh))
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

                    ApplyConnectionOrientation(movie.ConnectionFromMediaType(AVMediaTypes.Video.GetConstant()!));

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
                _audioInput?.Dispose();
                _audioInput = null;
                _movieOutput?.Dispose();
                _movieOutput = null;
            }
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
                Lenses = lensOptions,
                ActiveLensId = device.UniqueID,
                MinZoomRatio = (float)device.MinAvailableVideoZoomFactor,
                MaxZoomRatio = MathF.Min((float)device.MaxAvailableVideoZoomFactor, 10f),
                CurrentZoomRatio = (float)device.VideoZoomFactor
            };
            // VideoZoomFactor is active-format dependent; keep the cap at a sane 10x of digital zoom.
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

                double rawDeg = Math.Atan2(-g.X, -g.Y) * (180.0 / Math.PI);
                if (rawDeg < -180.0)
                {
                    rawDeg += 360.0;
                }
                else if (rawDeg > 180.0)
                {
                    rawDeg -= 360.0;
                }

                double diff = rawDeg - _smoothedLevelDeg;
                if (diff > 180.0)
                {
                    diff -= 360.0;
                }
                else if (diff < -180.0)
                {
                    diff += 360.0;
                }
                _smoothedLevelDeg += diff * 0.25;
                if (_smoothedLevelDeg < -180.0)
                {
                    _smoothedLevelDeg += 360.0;
                }
                else if (_smoothedLevelDeg > 180.0)
                {
                    _smoothedLevelDeg -= 360.0;
                }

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
