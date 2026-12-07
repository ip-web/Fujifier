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
using Fujify.Services.Camera;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraBurstContractTests
{
    [Fact]
    public void Capabilities_DefaultToUnsupportedJpegBurst()
    {
        var caps = new MobileCameraCapabilities();

        Assert.False(caps.SupportsJpegBurst);
        Assert.Equal(0, caps.MaxJpegBurstFrames);
        Assert.Equal(CameraBurstSourceFormat.Yuv420888, caps.JpegBurstSourceFormat);
    }

    [Fact]
    public async Task UnsupportedService_DefaultNoOp_ReturnsEmptyBurst()
    {
        using IMobileCameraService service = new UnsupportedMobileCameraService();

        IReadOnlyList<CameraBurstFrame> frames = await service.CaptureJpegBurstAsync(6);

        Assert.NotNull(frames);
        Assert.Empty(frames);
    }

    [Fact]
    public async Task FakeService_BurstCapabilityAndFrames_RoundTripContract()
    {
        using var service = new BurstFakeCameraService();

        var caps = await service.StartAsync();

        Assert.True(caps.SupportsJpegBurst);
        Assert.Equal(8, caps.MaxJpegBurstFrames);
        Assert.Equal(CameraBurstSourceFormat.P010, caps.JpegBurstSourceFormat);

        var frames = await service.CaptureJpegBurstAsync(6);

        var frame = Assert.Single(frames);
        Assert.Equal(CameraBurstSourceFormat.P010, frame.SourceFormat);
        Assert.Equal(4000, frame.Width);
        Assert.Equal(3000, frame.Height);
        Assert.Equal(8000, frame.Y.RowStride);
        Assert.Equal(2, frame.Y.PixelStride);
        Assert.Equal(16, frame.Y.Data.Length);
        Assert.Equal(1234L, frame.TimestampNs);
        Assert.NotNull(frame.AsShot);
        Assert.Equal(400, frame.AsShot!.Iso);
        Assert.Equal(8_000_000L, frame.AsShot.ExposureTimeNs);
        Assert.Equal(1.25f, frame.AsShot.NeutralRgb[0]);
        Assert.Equal(0.9f, frame.AsShot.ColorCorrectionGains[3]);
    }

    private sealed class BurstFakeCameraService : IMobileCameraService
    {
        public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
        public event Action<double>? LevelAngleChanged { add { } remove { } }
        public event Action<string>? SessionLost { add { } remove { } }

        public void SetViewfinderHost(ICameraViewfinderHost? host) { }
        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

        public Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
            => Task.FromResult(new MobileCameraCapabilities
            {
                IsAvailable = true,
                SupportsJpegBurst = true,
                MaxJpegBurstFrames = 8,
                JpegBurstSourceFormat = CameraBurstSourceFormat.P010
            });

        public Task StopAsync() => Task.CompletedTask;
        public Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default) => StartAsync(lensId, ct);
        public void ApplySettings(MobileCameraSettings settings) { }

        public Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
            => Task.FromResult(new CameraCaptureResult(false, ErrorMessage: "fake"));

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());

        public Task<IReadOnlyList<CameraBurstFrame>> CaptureJpegBurstAsync(int frameCount, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CameraBurstFrame>>(new[]
            {
                new CameraBurstFrame
                {
                    SourceFormat = CameraBurstSourceFormat.P010,
                    Width = 4000,
                    Height = 3000,
                    Y = new CameraBurstPlane(new byte[16], RowStride: 8000, PixelStride: 2),
                    U = new CameraBurstPlane(new byte[8], RowStride: 4000, PixelStride: 2),
                    V = new CameraBurstPlane(new byte[8], RowStride: 4000, PixelStride: 2),
                    TimestampNs = 1234L,
                    AsShot = new CameraBurstAsShot(
                        Iso: 400,
                        ExposureTimeNs: 8_000_000L,
                        NeutralRgb: new[] { 1.25f, 1f, 0.75f },
                        ColorCorrectionGains: new[] { 1.1f, 1f, 1f, 0.9f })
                }
            });

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public void Dispose() { }
    }
}