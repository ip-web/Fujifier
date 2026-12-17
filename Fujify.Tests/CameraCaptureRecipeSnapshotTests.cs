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
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests;

/// <summary>
/// A queued still is graded with the recipe snapshot taken at the shutter press, never with a
/// newer look that a live preview bake publishes while the capture job is decoding/applying.
/// </summary>
[Trait("Category", "Fast")]
public sealed class CameraCaptureRecipeSnapshotTests
{
    [Fact]
    public async Task QueuedCapture_KeepsItsSnapshotLook_WhenPreviewRebakesBeforeApply()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"FujifyCaptureSnapshot_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fake = new JpegCameraService(tempDir);
            using var vm = new PhotoCameraViewModel(
                catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                lutService: new OfficialLutService(Path.Combine(tempDir, "luts")),
                cameraService: fake);
            try
            {
                await vm.StartCameraSessionAsync();
                Assert.True(vm.IsFujifierEngine);

                // Baseline capture graded with recipe A (the snapshot look).
                vm.SelectFilmProfile(FilmProfileId.Velvia);
                vm.Contrast = 60f;
                vm.Saturation = 30f;
                await vm.CapturePhotoAsync();
                string? baselinePath = vm.LastCapturedPhotoPath;
                Assert.False(string.IsNullOrWhiteSpace(baselinePath));
                byte[] baseline = File.ReadAllBytes(baselinePath!);

                var previewRenderer = (RealTimeFilmPreviewRenderer)typeof(PhotoCameraViewModel)
                    .GetField("_previewRenderer", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(vm)!;
                var differentRecipe = new RawEditParameters { FilmProfile = FilmProfileId.Neutral };

                int hookCalls = 0;
                RealTimeFilmPreviewRenderer.OnCompositeCubePublishedForTests = _ =>
                {
                    if (Interlocked.Increment(ref hookCalls) != 1) return;
                    // A live recipe edit lands right after the capture's snapshot bake and before
                    // its decode/apply step. A shared preview renderer would grade the capture with
                    // this newer cube and produce a different file.
                    previewRenderer.RebuildCompositeLut(differentRecipe);
                };
                try
                {
                    await vm.CapturePhotoAsync();
                }
                finally
                {
                    RealTimeFilmPreviewRenderer.OnCompositeCubePublishedForTests = null;
                }

                Assert.True(hookCalls >= 2, "the interleaved preview bake should have run");
                string? secondPath = vm.LastCapturedPhotoPath;
                Assert.False(string.IsNullOrWhiteSpace(secondPath));
                Assert.NotEqual(baselinePath, secondPath);
                byte[] second = File.ReadAllBytes(secondPath!);
                Assert.Equal(baseline, second);
            }
            finally
            {
                // In case an assertion failed before the hook was cleared.
                RealTimeFilmPreviewRenderer.OnCompositeCubePublishedForTests = null;
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private sealed class JpegCameraService : IMobileCameraService
    {
        private readonly string _dir;
        private int _shot;

        public JpegCameraService(string dir) => _dir = dir;

        public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
        public event Action<double>? LevelAngleChanged { add { } remove { } }
        public event Action<string>? SessionLost { add { } remove { } }

        public void SetViewfinderHost(ICameraViewfinderHost? host) { }
        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

        public Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default) =>
            Task.FromResult(new MobileCameraCapabilities
            {
                IsAvailable = true,
                SupportsManualIso = true,
                MinIso = 50,
                MaxIso = 3200,
                SupportsManualShutter = true,
                MinShutterSeconds = 1.0 / 4000.0,
                MaxShutterSeconds = 0.5,
                SupportsRawCapture = false,
                Lenses = new[] { new CameraLensOption("0", "1x Wide", false, 24f, 1.8f) },
                ActiveLensId = "0",
                MinZoomRatio = 1f,
                MaxZoomRatio = 6f,
                CurrentZoomRatio = 1f
            });

        public Task StopAsync() => Task.CompletedTask;
        public Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default) => StartAsync(lensId, ct);
        public void ApplySettings(MobileCameraSettings settings) { }

        public Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
        {
            string path = Path.Combine(_dir, $"capture_{Interlocked.Increment(ref _shot)}.jpg");
            using (var bmp = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Opaque))
            {
                for (int y = 0; y < 64; y++)
                {
                    for (int x = 0; x < 64; x++)
                    {
                        bmp.SetPixel(x, y, new SKColor((byte)(40 + x * 2), (byte)(60 + y * 2), (byte)(120 + x), 255));
                    }
                }
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 92);
                using var fs = File.Create(path);
                data.SaveTo(fs);
            }
            return Task.FromResult(new CameraCaptureResult(true, path, null));
        }

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
        public void Dispose() { }
    }
}
