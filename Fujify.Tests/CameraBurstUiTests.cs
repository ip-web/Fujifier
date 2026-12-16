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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraBurstUiTests
{
    [Fact]
    public async Task StartBurst_CapturesJpegBurst_NotStill_AndRegistersGalleryPerFrame()
    {
        using var fixture = new BurstFixture(frames: new[]
        {
            MakeUniformFrame(32, 24, 64, 128, 128),
            MakeUniformFrame(32, 24, 128, 128, 128),
            MakeUniformFrame(32, 24, 200, 128, 128)
        }, maxBurstFrames: 8);

        await fixture.Vm.StartCameraSessionAsync();
        fixture.Vm.SelectFilmProfile(FilmProfileId.Neutral);
        Assert.True(fixture.Vm.SupportsJpegBurst);
        Assert.Equal(6, fixture.Vm.BurstFrameCount);

        await fixture.Vm.StartBurstAsync();
        await WaitUntilAsync(() => fixture.Gallery.Count == 3 && fixture.Vm.LastCapturedPhotoPath != null);

        Assert.Equal(1, fixture.Fake.CaptureJpegBurstCalls);
        Assert.Equal(0, fixture.Fake.CapturePhotoCalls);
        Assert.Equal(6, fixture.Fake.LastBurstRequestedCount);
        Assert.False(fixture.Vm.IsBurstCapturing);

        string[] staged = fixture.Gallery.ToArray();
        Assert.Equal(3, staged.Length);
        Assert.Equal(staged[0], fixture.Vm.LastCapturedPhotoPath);
        for (int i = 0; i < staged.Length; i++)
        {
            Assert.True(File.Exists(staged[i]), staged[i]);
            Assert.EndsWith($"{i + 1:D3}.jpg", staged[i]);
        }

        // Frame order is preserved: graded luma follows the captured Y plane order.
        double first = MeanLuma(staged[0]);
        double mid = MeanLuma(staged[1]);
        double last = MeanLuma(staged[2]);
        Assert.True(first < mid && mid < last,
            $"expected preserved burst order, got {first:0.0}/{mid:0.0}/{last:0.0}");
        Assert.Contains("Saved 3 burst frames", fixture.Vm.StatusMessage);
    }

    [Fact]
    public async Task StartBurst_Finally_DoesNotClearOrDisposeA_CtsOwnedByANewerBurst()
    {
        using var fixture = new BurstFixture(
            frames: new[] { MakeUniformFrame(16, 12, 128, 128, 128) }, maxBurstFrames: 8);
        await fixture.Vm.StartCameraSessionAsync();
        fixture.Vm.SelectFilmProfile(FilmProfileId.Neutral);

        var gate = new TaskCompletionSource<IReadOnlyList<CameraBurstFrame>>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Fake.NextBurstGate = gate;

        var startTask = fixture.Vm.StartBurstAsync();

        var burstCtsField = typeof(PhotoCameraViewModel).GetField(
            "_burstCts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        using var newerBurstCts = new CancellationTokenSource();
        burstCtsField.SetValue(fixture.Vm, newerBurstCts);

        gate.SetResult(Array.Empty<CameraBurstFrame>());
        await startTask;

        Assert.Same(newerBurstCts, burstCtsField.GetValue(fixture.Vm));
        fixture.Vm.StopBurst();
        Assert.True(newerBurstCts.IsCancellationRequested);
    }

    [Fact]
    public async Task BurstFrameCount_ClampsToCapabilityAndHardCap()
    {
        using var fixture = new BurstFixture(frames: new[] { MakeUniformFrame(16, 12, 128, 128, 128) }, maxBurstFrames: 3);
        await fixture.Vm.StartCameraSessionAsync();
        fixture.Vm.SelectFilmProfile(FilmProfileId.Neutral);

        Assert.Equal(3, fixture.Vm.BurstFrameCount);

        fixture.Vm.BurstFrameCount = 10;
        Assert.Equal(3, fixture.Vm.BurstFrameCount);

        fixture.Vm.BurstFrameCount = 0;
        Assert.Equal(1, fixture.Vm.BurstFrameCount);

        fixture.Vm.BurstFrameCount = 2;
        await fixture.Vm.StartBurstAsync();
        await WaitUntilAsync(() => fixture.Gallery.Count >= 1);
        Assert.Equal(2, fixture.Fake.LastBurstRequestedCount);

        using var wide = new BurstFixture(frames: new[] { MakeUniformFrame(16, 12, 128, 128, 128) }, maxBurstFrames: 16);
        await wide.Vm.StartCameraSessionAsync();
        Assert.Equal(6, wide.Vm.BurstFrameCount);
        wide.Vm.BurstFrameCount = 20;
        Assert.Equal(8, wide.Vm.BurstFrameCount);
    }

    [Fact]
    public async Task UnsupportedCapability_HoldIsNoOp_AndNormalStillUnchanged()
    {
        using var fixture = new BurstFixture(frames: new[] { MakeUniformFrame(32, 24, 128, 128, 128) }, maxBurstFrames: 0);
        await fixture.Vm.StartCameraSessionAsync();
        fixture.Vm.SelectFilmProfile(FilmProfileId.Neutral);

        Assert.False(fixture.Vm.SupportsJpegBurst);
        Assert.False(fixture.Vm.StartBurstCommand.CanExecute(null));

        await fixture.Vm.StartBurstAsync();
        Assert.Equal(0, fixture.Fake.CaptureJpegBurstCalls);
        Assert.Empty(fixture.Gallery);

        await fixture.Vm.CapturePhotoAsync(deferProcessing: false);
        Assert.Equal(1, fixture.Fake.CapturePhotoCalls);
        Assert.Equal(0, fixture.Fake.CaptureJpegBurstCalls);
        Assert.Single(fixture.Gallery);
        Assert.Equal(fixture.Gallery.First(), fixture.Vm.LastCapturedPhotoPath);
    }

    [Fact]
    public async Task StartBurst_FreezesRecipeSnapshotForWholeGroup()
    {
        var frames = new[]
        {
            MakeUniformFrame(64, 48, 100, 128, 128),
            MakeUniformFrame(64, 48, 100, 128, 128)
        };

        using var control = new BurstFixture(frames, maxBurstFrames: 8);
        byte[][] baseline = await RunFrozenBurstAsync(control, mutateDuringCapture: _ => { });

        using var mutated = new BurstFixture(frames, maxBurstFrames: 8);
        byte[][] frozen = await RunFrozenBurstAsync(mutated, mutateDuringCapture: vm => vm.Contrast = 100f);

        using var strong = new BurstFixture(frames, maxBurstFrames: 8);
        await strong.Vm.StartCameraSessionAsync();
        strong.Vm.SelectFilmProfile(FilmProfileId.Neutral);
        strong.Vm.Contrast = 100f;
        await strong.Vm.StartBurstAsync();
        await WaitUntilAsync(() => strong.Gallery.Count == 2);
        byte[][] strongBytes = strong.Gallery.Select(File.ReadAllBytes).ToArray();

        Assert.Equal(baseline.Length, frozen.Length);
        for (int i = 0; i < frozen.Length; i++)
        {
            Assert.Equal(baseline[i], frozen[i]);
        }

        // Sensitivity check: a recipe changed before the burst must alter the output.
        Assert.False(baseline[0].SequenceEqual(strongBytes[0]));
    }

    private static async Task<byte[][]> RunFrozenBurstAsync(BurstFixture fixture, Action<PhotoCameraViewModel> mutateDuringCapture)
    {
        await fixture.Vm.StartCameraSessionAsync();
        fixture.Vm.SelectFilmProfile(FilmProfileId.Neutral);
        fixture.Fake.OnBurstCapturing = () => mutateDuringCapture(fixture.Vm);
        await fixture.Vm.StartBurstAsync();
        await WaitUntilAsync(() => fixture.Gallery.Count == 2);
        return fixture.Gallery.Select(File.ReadAllBytes).ToArray();
    }

    private static CameraBurstFrame MakeUniformFrame(int width, int height, byte y, byte u, byte v)
    {
        int cw = (width + 1) / 2;
        int ch = (height + 1) / 2;
        return new CameraBurstFrame
        {
            SourceFormat = CameraBurstSourceFormat.Yuv420888,
            Width = width,
            Height = height,
            Y = new CameraBurstPlane(Fill(width, height, width + 2, y), width + 2, 1),
            U = new CameraBurstPlane(Fill(cw, ch, cw + 2, u), cw + 2, 1),
            V = new CameraBurstPlane(Fill(cw, ch, cw + 2, v), cw + 2, 1)
        };
    }

    private static byte[] Fill(int width, int height, int rowStride, byte value)
    {
        var data = new byte[rowStride * height];
        for (int row = 0; row < height; row++)
        {
            for (int x = 0; x < width; x++) data[row * rowStride + x] = value;
        }
        return data;
    }

    private static double MeanLuma(string path)
    {
        using var codec = SKCodec.Create(path);
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, bitmap.GetPixels()));
        byte[] bgra = bitmap.Bytes;
        double sum = 0;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            sum += 0.0722 * bgra[i] + 0.7152 * bgra[i + 1] + 0.2126 * bgra[i + 2];
        }
        return sum / (bgra.Length / 4);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 20000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                throw new TimeoutException($"Condition was not met within {timeoutMs} ms.");
            }
            await Task.Delay(25);
        }
    }

    private sealed class BurstFixture : IDisposable
    {
        private readonly string _tempDir;
        private readonly Action<string>? _previousGalleryCallback;
        private readonly ConcurrentQueue<string> _cleanupPaths = new();

        public BurstFakeCameraService Fake { get; }
        public PhotoCameraViewModel Vm { get; }
        public ConcurrentQueue<string> Gallery { get; } = new();

        public BurstFixture(CameraBurstFrame[] frames, int maxBurstFrames)
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "FujifyBurstUiTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            var lutService = new OfficialLutService(_tempDir);
            Fake = new BurstFakeCameraService(frames, maxBurstFrames, _tempDir);
            Vm = new PhotoCameraViewModel(
                catalogService: new PhotoCatalogService(Path.Combine(_tempDir, "catalog.json"), persistToDisk: false),
                lutService: lutService,
                cameraService: Fake);

            _previousGalleryCallback = MobileCameraServiceRegistry.PlatformSaveToGalleryCallback;
            MobileCameraServiceRegistry.PlatformSaveToGalleryCallback = path =>
            {
                Gallery.Enqueue(path);
                _cleanupPaths.Enqueue(path);
            };
        }

        public void Dispose()
        {
            MobileCameraServiceRegistry.PlatformSaveToGalleryCallback = _previousGalleryCallback;
            Vm.Dispose();
            while (_cleanupPaths.TryDequeue(out string? path))
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class BurstFakeCameraService : IMobileCameraService
    {
        private readonly CameraBurstFrame[] _frames;
        private readonly int _maxBurstFrames;
        private readonly string _tempDir;

        public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
        public event Action<double>? LevelAngleChanged { add { } remove { } }
        public event Action<string>? SessionLost { add { } remove { } }

        public int CaptureJpegBurstCalls { get; private set; }
        public int CapturePhotoCalls { get; private set; }
        public int LastBurstRequestedCount { get; private set; }
        public Action? OnBurstCapturing { get; set; }
        public TaskCompletionSource<IReadOnlyList<CameraBurstFrame>>? NextBurstGate { get; set; }

        public BurstFakeCameraService(CameraBurstFrame[] frames, int maxBurstFrames, string tempDir)
        {
            _frames = frames;
            _maxBurstFrames = maxBurstFrames;
            _tempDir = tempDir;
        }

        public void SetViewfinderHost(ICameraViewfinderHost? host) { }
        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

        public Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
            => Task.FromResult(new MobileCameraCapabilities
            {
                IsAvailable = true,
                SupportsJpegBurst = _maxBurstFrames > 0,
                MaxJpegBurstFrames = _maxBurstFrames,
                Lenses = new[] { new CameraLensOption("0", "1x Wide", false, 24f, 1.8f) },
                ActiveLensId = "0"
            });

        public Task StopAsync() => Task.CompletedTask;
        public Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default)
            => StartAsync(lensId, ct);
        public void ApplySettings(MobileCameraSettings settings) { }

        public Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
        {
            CapturePhotoCalls++;
            string srcJpeg = Path.Combine(_tempDir, $"still_{CapturePhotoCalls}.jpg");
            using (var bmp = new SKBitmap(16, 16, SKColorType.Bgra8888, SKAlphaType.Opaque))
            using (var img = SKImage.FromBitmap(bmp))
            using (var data = img.Encode(SKEncodedImageFormat.Jpeg, 90))
            using (var fs = File.Create(srcJpeg))
            {
                data.SaveTo(fs);
            }
            return Task.FromResult(new CameraCaptureResult(true, srcJpeg, null));
        }

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());

        public Task<IReadOnlyList<CameraBurstFrame>> CaptureJpegBurstAsync(int frameCount, CancellationToken ct = default)
        {
            CaptureJpegBurstCalls++;
            LastBurstRequestedCount = frameCount;
            OnBurstCapturing?.Invoke();
            ct.ThrowIfCancellationRequested();
            if (NextBurstGate != null)
            {
                var gate = NextBurstGate;
                NextBurstGate = null;
                return gate.Task;
            }
            IReadOnlyList<CameraBurstFrame> selected = _frames.Take(Math.Min(frameCount, _frames.Length)).ToList();
            return Task.FromResult(selected);
        }

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public void Dispose() { }
    }
}
