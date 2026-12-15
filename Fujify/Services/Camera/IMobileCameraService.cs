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
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.Camera
{
    public enum FrameGridMode
    {
        Off,
        RuleOfThirds,
        GoldenRatio,
        Crosshair,
        Diagonal
    }

    public readonly record struct OpticalShaderParams(
        float BleachBypass,
        float HighlightDiffusion,
        float Halation,
        float Fade,
        float GrainAmount,
        float Flash = 0f,
        float SrgbSharpness = 0f,
        float SoftLight = 0f);

    public sealed record CameraLensOption(
        string Id,
        string Label,
        bool IsFront,
        float FocalLengthMm,
        float ApertureFStop,
        bool IsVirtualIsz = false,
        float ZoomRatio = 1.0f);

    public sealed class CameraRawFrame
    {
        public ushort[] Pixels { get; init; } = Array.Empty<ushort>();
        public int Width { get; init; }
        public int Height { get; init; }
        public int CfaPattern { get; init; } // 0=RGGB, 1=GRBG, 2=GBRG, 3=BGGR
        public float[] BlackLevels { get; init; } = [0f, 0f, 0f, 0f];
        public float WhiteLevel { get; init; } = 65535f;
        public float[] ColorMatrix1 { get; init; } = [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f];
        public float[] AsShotNeutral { get; init; } = [0.5f, 1f, 0.6f];
        public float FocalLengthMm { get; init; } = 24f;
        public float ApertureFStop { get; init; } = 1.8f;
        public int Iso { get; init; } = 100;
        public long ExposureTimeNs { get; init; } = 10_000_000;
        public int Orientation { get; init; } = 1;
        public string Make { get; init; } = "Fujifier";
        public string Model { get; init; } = "Mobile RAW";
    }

    /// <summary>Source pixel format of a JPEG-burst frame delivered by <see cref="IMobileCameraService.CaptureJpegBurstAsync"/>.</summary>
    public enum CameraBurstSourceFormat
    {
        Yuv420888,
        P010,

        /// <summary>
        /// Packed 8-bit BGRA, already display-referred sRGB. Delivered in a single plane with
        /// pixel stride 4 (see <see cref="CameraBurstFrame.Y"/>); no YUV matrix is applied.
        /// </summary>
        Bgra8888
    }

    /// <summary>One image plane copied into managed memory, with the strides needed to interpret it.</summary>
    public sealed record CameraBurstPlane(byte[] Data, int RowStride, int PixelStride);

    /// <summary>As-shot white-balance/exposure snapshot captured at burst start, consumed by later grading.</summary>
    public sealed record CameraBurstAsShot(
        int Iso,
        long ExposureTimeNs,
        float[] NeutralRgb,
        float[] ColorCorrectionGains);

    /// <summary>
    /// One burst frame. For <see cref="CameraBurstSourceFormat.Yuv420888"/> and
    /// <see cref="CameraBurstSourceFormat.P010"/> the Y/U/V fields are the three YUV planes.
    /// For <see cref="CameraBurstSourceFormat.Bgra8888"/> the frame is a single plane: the packed
    /// BGRA bytes live in <see cref="Y"/> with <c>PixelStride = 4</c> and
    /// <c>RowStride &gt;= Width * 4</c>; <see cref="U"/> and <see cref="V"/> stay empty.
    /// </summary>
    public sealed class CameraBurstFrame
    {
        public CameraBurstSourceFormat SourceFormat { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public CameraBurstPlane Y { get; init; } = new(Array.Empty<byte>(), 0, 0);
        public CameraBurstPlane U { get; init; } = new(Array.Empty<byte>(), 0, 0);
        public CameraBurstPlane V { get; init; } = new(Array.Empty<byte>(), 0, 0);
        public long TimestampNs { get; init; }
        public CameraBurstAsShot? AsShot { get; init; }
    }

    public sealed class MobileCameraCapabilities
    {
        public bool IsAvailable { get; init; } = true;
        public bool SupportsManualIso { get; init; }
        public int MinIso { get; init; } = 50;
        public int MaxIso { get; init; } = 3200;

        public bool SupportsManualShutter { get; init; }
        public double MinShutterSeconds { get; init; } = 1.0 / 4000.0;
        public double MaxShutterSeconds { get; init; } = 0.5;

        public bool SupportsVariableAperture { get; init; }
        public float[] AvailableApertures { get; init; } = [];
        public float CurrentApertureFStop { get; init; } = 1.8f;

        public bool SupportsExposureCompensation { get; init; } = true;
        public float MinEvBias { get; init; } = -2.0f;
        public float MaxEvBias { get; init; } = 2.0f;
        public float EvBiasStep { get; init; } = 0.25f;

        public bool SupportsManualWhiteBalance { get; init; }
        public bool SupportsManualFocus { get; init; }
        public float MinimumFocusDistanceDiopters { get; init; }
        public bool SupportsRawCapture { get; init; }
        public bool SupportsFlash { get; init; }
        public bool SupportsLinearTonemap { get; init; }

        public bool SupportsJpegBurst { get; init; }
        public int MaxJpegBurstFrames { get; init; }
        public CameraBurstSourceFormat JpegBurstSourceFormat { get; init; } = CameraBurstSourceFormat.Yuv420888;

        /// <summary>
        /// True when the platform can apply hardware video stabilization to the preview and the
        /// JPEG/JPEG-burst requests. RAW sensor output is never stabilized. Android answers this
        /// from <c>CameraCharacteristics.ControlAvailableVideoStabilizationModes</c>; iOS reports
        /// false because its BGRA burst comes from the photo output, which has no stabilization
        /// control.
        /// </summary>
        public bool SupportsStabilization { get; init; }

        /// <summary>
        /// Video recording capabilities. The settings hub shows only the resolutions, codecs and
        /// frame rates advertised here; a head that does not support video leaves it unsupported.
        /// </summary>
        public CameraVideoCapabilities Video { get; init; } = new();

        public IReadOnlyList<CameraLensOption> Lenses { get; init; } = Array.Empty<CameraLensOption>();
        public string ActiveLensId { get; init; } = string.Empty;
        public float MinZoomRatio { get; init; } = 1.0f;
        public float MaxZoomRatio { get; init; } = 10.0f;
        public float CurrentZoomRatio { get; init; } = 1.0f;
        public int PreviewWidth { get; init; }
        public int PreviewHeight { get; init; }
    }

    /// <summary>Three-way still-capture flash mode shared by the camera heads.</summary>
    public enum CameraFlashMode
    {
        Off,
        Auto,
        On
    }

    public sealed class MobileCameraSettings
    {
        public bool AutoExposure { get; set; } = true;
        public int Iso { get; set; } = 200;
        public double ShutterSeconds { get; set; } = 1.0 / 125.0;
        public float ApertureFStop { get; set; } = 1.8f;
        public float ExposureCompensationEv { get; set; } = 0f;
        public bool AutoWhiteBalance { get; set; } = true;
        public float WhiteBalanceKelvin { get; set; } = 5500f;
        public bool AutoFocus { get; set; } = true;
        public float FocusDistanceDiopters { get; set; } = 0f;
        public CameraFlashMode FlashMode { get; set; } = CameraFlashMode.Off;
        public bool CaptureRawDng { get; set; }
        public string? LensId { get; set; }

        /// <summary>Preview quality level ("Auto","High","Balanced","Performance"); see
        /// <see cref="Fujify.Services.CameraSettings.PreviewQualities"/>. Preview only: it changes
        /// the preview stream/frame size, never the still capture outputs.</summary>
        public string PreviewQuality { get; set; } = "Auto";

        /// <summary>Apply hardware video stabilization to the burst/still JPEG requests when the
        /// platform advertises it. Preview and JPEG only; RAW output is untouched.</summary>
        public bool StabilizeBurst { get; set; }

        /// <summary>Play the OS capture sound on shutter press (still and burst start). The
        /// platform plays it fire-and-forget so capture latency is unchanged.</summary>
        public bool ShutterSound { get; set; } = true;
    }

    public sealed record CameraCaptureResult(
        bool Success,
        string? JpegPath = null,
        string? RawDngPath = null,
        string? ErrorMessage = null);

    public interface ICameraViewfinderHost
    {
        bool IsGpuSurfaceReady { get; }
        void UpdateLutAndOpticalParams(float[] rgbCube17, OpticalShaderParams optical);
        void SetFrameGeometry(int frameWidth, int frameHeight, bool mirrorHorizontal);
        void SetStreamSize(int streamWidth, int streamHeight) { }

        /// <summary>
        /// Centre-crops the live preview framing to the capture aspect (long edge / short edge).
        /// Zero keeps the default full-frame framing. Geometry only: the composite offscreen
        /// frame, the video recorder and the saved JPEG/DNG are untouched by this call.
        /// </summary>
        void SetAspectRatio(double longOverShort) { }
        void RequestDestroySurface();
    }

    public interface IMobileCameraService : IDisposable
    {
        event Action<byte[], int, int>? PreviewFrameReceived;
        event Action<MobileCameraCapabilities>? CapabilitiesChanged;
        event Action<double>? LevelAngleChanged;

        /// <summary>
        /// Raised when the platform took the camera away without an app-initiated stop
        /// (device disconnected, camera error, iOS session interruption). The reason is a
        /// short diagnostic string; the view model debounces it and reopens the session.
        /// Never raised for closes triggered by <see cref="StopAsync"/> or a lens switch.
        /// </summary>
        event Action<string>? SessionLost;

        /// <summary>
        /// Raised when the display space preview frame changes size (a UI rotation swapped the
        /// portrait/landscape frame) so the HUD framing overlay follows the live viewfinder aspect.
        /// </summary>
        event Action<int, int>? PreviewGeometryChanged { add { } remove { } }

        void SetViewfinderHost(ICameraViewfinderHost? host);
        void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical);
        void UpdatePreviewShaderPipeline(CameraGpuPipelinePayload payload) { }

        /// <summary>
        /// Re-applies the platform display orientation after the UI rotates. Implementations must not
        /// rebuild the capture session: only the preview composite rotation and frame geometry change.
        /// </summary>
        void RefreshDisplayOrientation() { }

        Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default);
        Task StopAsync();
        Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default);
        Task<MobileCameraCapabilities> SetZoomAsync(float zoomRatio, CancellationToken ct = default) => Task.FromResult(new MobileCameraCapabilities { IsAvailable = false });
        void ApplySettings(MobileCameraSettings settings);
        Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default);
        Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default);
        Task<IReadOnlyList<CameraBurstFrame>> CaptureJpegBurstAsync(int frameCount, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CameraBurstFrame>>(Array.Empty<CameraBurstFrame>());
        Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default);

        /// <summary>
        /// Starts a recording with an explicit video plan (resolution, codec, frame rate, bitrate,
        /// stabilization, orientation). Heads that implement it override this overload; the default
        /// forwards to the audio-only overload so simple fakes keep working.
        /// </summary>
        Task<bool> StartVideoRecordingAsync(string outputPath, CameraVideoSettings settings, CancellationToken ct = default)
            => StartVideoRecordingAsync(outputPath, settings.RecordAudio, ct);

        Task<string?> StopVideoRecordingAsync(CancellationToken ct = default);
    }

    /// <summary>A camera output handed to the platform share sheet.</summary>
    public sealed record CameraShareFile(string FilePath, string MimeType, string DisplayName);

    public static class MobileCameraServiceRegistry
    {
        /// <summary>
        /// Registered by Fujify.Android or Fujify.iOS at startup to provide hardware Camera2 / AVFoundation access.
        /// </summary>
        public static Func<IMobileCameraService>? PlatformFactory { get; set; }

        /// <summary>
        /// Optional platform hook to save/register captured photos or videos into the device Photo Library / Gallery.
        /// </summary>
        public static Action<string>? PlatformSaveToGalleryCallback { get; set; }

        /// <summary>
        /// Optional platform hook to share a camera output through the system share sheet.
        /// When null, the camera gallery hides its Share action.
        /// </summary>
        public static Action<CameraShareFile>? PlatformShareFileCallback { get; set; }

        /// <summary>
        /// Optional platform hook to share several camera outputs at once (multi-select share).
        /// When null, the gallery hides multi-select Share while single-item share may stay available.
        /// </summary>
        public static Action<IReadOnlyList<CameraShareFile>>? PlatformShareFilesCallback { get; set; }

        public static IMobileCameraService CreateService() =>
            PlatformFactory?.Invoke() ?? new UnsupportedMobileCameraService();
    }

    internal sealed class UnsupportedMobileCameraService : IMobileCameraService
    {
        public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
        public event Action<double>? LevelAngleChanged { add { } remove { } }
        public event Action<string>? SessionLost { add { } remove { } }
        public event Action<int, int>? PreviewGeometryChanged { add { } remove { } }

        public void SetViewfinderHost(ICameraViewfinderHost? host) { }
        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

        public Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
        {
            return Task.FromResult(new MobileCameraCapabilities { IsAvailable = false });
        }

        public Task StopAsync() => Task.CompletedTask;

        public Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default)
        {
            return Task.FromResult(new MobileCameraCapabilities { IsAvailable = false });
        }

        public void ApplySettings(MobileCameraSettings settings) { }

        public Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
        {
            return Task.FromResult(new CameraCaptureResult(false, ErrorMessage: "Camera capture is available on Android and iPhone."));
        }

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());
        }

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
        {
            return Task.FromResult(false);
        }

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
        {
            return Task.FromResult<string?>(null);
        }

        public void Dispose() { }
    }
}
