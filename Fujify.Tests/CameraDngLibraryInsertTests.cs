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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests;

/// <summary>
/// Proves the camera DNG still path hands the finished .dng to the platform gallery callback
/// (which Android/iOS map to MediaStore / Photos with the image/x-adobe-dng mime).
/// </summary>
[Trait("Category", "Fast")]
public sealed class CameraDngLibraryInsertTests
{
    [Fact]
    public async Task SingleDngCapture_InvokesPlatformSaveToGalleryCallback_WithDngPath()
    {
        using var fixture = new DngFixture();

        await fixture.Vm.StartCameraSessionAsync();
        fixture.Vm.SelectFilmProfile(FilmProfileId.Neutral);
        fixture.Vm.CaptureRawDng = true;

        await fixture.Vm.CapturePhotoAsync(deferProcessing: false);

        Assert.True(fixture.Fake.CapturePhotoCalls > 0);
        Assert.Single(fixture.SavedPaths);
        string saved = fixture.SavedPaths.Single();
        Assert.True(saved.EndsWith(".dng", StringComparison.OrdinalIgnoreCase), saved);
        Assert.True(File.Exists(saved), saved);
        Assert.Equal(CameraCaptureKind.Dng, CameraCaptureGalleryService.ClassifyKind(saved));
    }

    private sealed class DngFixture : IDisposable
    {
        private readonly string _tempDir;
        private readonly string _captureDir;
        private readonly Action<string>? _previousGalleryCallback;
        private readonly Func<string>? _previousStagingResolver;

        public DngFakeCameraService Fake { get; }
        public PhotoCameraViewModel Vm { get; }
        public ConcurrentQueue<string> SavedPaths { get; } = new();

        public DngFixture()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "FujifyDngInsertTests", Guid.NewGuid().ToString("N"));
            _captureDir = Path.Combine(_tempDir, "captures");
            Directory.CreateDirectory(_captureDir);

            Fake = new DngFakeCameraService(_captureDir);
            Vm = new PhotoCameraViewModel(
                catalogService: new PhotoCatalogService(Path.Combine(_tempDir, "catalog.json"), persistToDisk: false),
                lutService: new OfficialLutService(Path.Combine(_tempDir, "luts")),
                cameraService: Fake);

            _previousStagingResolver = DialogService.PlatformStagingDirectoryResolver;
            DialogService.PlatformStagingDirectoryResolver = () => _captureDir;

            _previousGalleryCallback = MobileCameraServiceRegistry.PlatformSaveToGalleryCallback;
            MobileCameraServiceRegistry.PlatformSaveToGalleryCallback = path => SavedPaths.Enqueue(path);
        }

        public void Dispose()
        {
            MobileCameraServiceRegistry.PlatformSaveToGalleryCallback = _previousGalleryCallback;
            DialogService.PlatformStagingDirectoryResolver = _previousStagingResolver;
            Vm.Dispose();
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class DngFakeCameraService : IMobileCameraService
    {
        private readonly string _dir;

        public DngFakeCameraService(string dir) => _dir = dir;

        public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
        public event Action<double>? LevelAngleChanged { add { } remove { } }
        public event Action<string>? SessionLost { add { } remove { } }

        public int CapturePhotoCalls { get; private set; }

        public void SetViewfinderHost(ICameraViewfinderHost? host) { }
        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

        public Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
            => Task.FromResult(new MobileCameraCapabilities
            {
                IsAvailable = true,
                SupportsRawCapture = true,
                SupportsJpegBurst = false,
                Lenses = new[] { new CameraLensOption("0", "1x Wide", false, 24f, 1.8f) },
                ActiveLensId = "0",
                PreviewWidth = 1920,
                PreviewHeight = 1080
            });

        public Task StopAsync() => Task.CompletedTask;

        public Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default)
            => StartAsync(lensId, ct);

        public void ApplySettings(MobileCameraSettings settings) { }

        public Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
        {
            CapturePhotoCalls++;
            string dng = Path.Combine(_dir, $"raw_{CapturePhotoCalls}.dng");
            File.WriteAllBytes(dng, new byte[] { 0x49, 0x49, 0x2A, 0x00 });
            return Task.FromResult(new CameraCaptureResult(true, JpegPath: null, RawDngPath: dng));
        }

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public void Dispose() { }
    }
}