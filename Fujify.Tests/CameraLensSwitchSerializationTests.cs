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
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests;

/// <summary>
/// Front-lens switch serialization at the view-model level. A flip shares the session gate with
/// start/stop/pause/resume, so the platform service never sees a lens switch interleaved with a
/// lifecycle call (the device-close/close race that surfaces as "CameraDevice was already closed").
/// The real Camera2 pipeline and the mirror/orientation composite still need a physical device.
/// </summary>
[Trait("Category", "Fast")]
public sealed class CameraLensSwitchSerializationTests
{
    private const string BackLensId = "0";
    private const string FrontLensId = "1";

    [Fact]
    public async Task Flip_InFlight_BlocksPauseUntoTheSwitchSettles()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();
        Assert.True(fixture.Fake.IsRunning);

        Task flip = fixture.Vm.SwitchLensAsync(FrontLensId);
        await fixture.Fake.SwitchEntered.Task;
        Task pause = fixture.Vm.HandleAppPausedAsync();

        await Task.WhenAll(flip, pause);

        // One lifecycle call at a time: the pause could not stop the camera while the flip held
        // the session gate, and the flip could not reopen a camera the pause had already closed.
        Assert.Equal(1, fixture.Fake.MaxConcurrentCalls);
        Assert.Equal(1, fixture.Fake.SwitchCalls);
        Assert.Equal(1, fixture.Fake.StopCalls);
        Assert.False(fixture.Fake.IsRunning);
    }

    [Fact]
    public async Task Flip_AfterStop_IsIgnoredWithoutTouchingTheService()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();
        await fixture.Vm.StopCameraSessionAsync();
        Assert.Equal(1, fixture.Fake.StopCalls);

        await fixture.Vm.SwitchLensAsync(FrontLensId);

        // A flip queued behind a user stop must not resurrect the pipeline or show a fake failure.
        Assert.Equal(0, fixture.Fake.SwitchCalls);
        Assert.Equal(1, fixture.Fake.StartCalls);
        Assert.Equal(1, fixture.Fake.StopCalls);
        Assert.False(fixture.Fake.IsRunning);
        Assert.False(fixture.Vm.IsToastVisible);
    }

    [Fact]
    public async Task Flip_SelectsRequestedLens_AndReconcilesZoomAndLensRows()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();

        await fixture.Vm.SwitchLensAsync(FrontLensId);

        Assert.Equal(1, fixture.Fake.SwitchCalls);
        Assert.Equal(FrontLensId, fixture.Fake.ActiveLensId);

        var selected = fixture.Vm.Lenses.FirstOrDefault(l => l.IsSelected);
        Assert.NotNull(selected);
        Assert.Equal(FrontLensId, selected!.Id);
        Assert.True(selected.IsFront);

        // The lens hop resets the carried zoom to the front lens total zoom.
        Assert.Equal(1.0f, fixture.Vm.CurrentZoomFactor, 3);
        Assert.False(fixture.Vm.IsToastVisible);
    }

    [Fact]
    public async Task Flip_Unavailable_ShowsOneRealFailureToast()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();
        fixture.Fake.SwitchReturnsUnavailable = true;

        await fixture.Vm.SwitchLensAsync(FrontLensId);

        Assert.True(fixture.Vm.IsToastVisible);
        Assert.Contains("Lens switch failed", fixture.Vm.StatusMessage, StringComparison.Ordinal);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _tempDir;

        public ControllableCameraService Fake { get; }
        public PhotoCameraViewModel Vm { get; }

        public Fixture()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "FujifyCameraLensSwitchTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            Fake = new ControllableCameraService();
            Vm = new PhotoCameraViewModel(
                catalogService: new PhotoCatalogService(Path.Combine(_tempDir, "catalog.json"), persistToDisk: false),
                lutService: new OfficialLutService(_tempDir),
                cameraService: Fake);
        }

        public void Dispose()
        {
            Vm.Dispose();
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class ControllableCameraService : IMobileCameraService
    {
        private readonly object _sync = new();

        public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
        public event Action<double>? LevelAngleChanged { add { } remove { } }
        public event Action<string>? SessionLost { add { } remove { } }
        public event Action<int, int>? PreviewGeometryChanged { add { } remove { } }

        public string ActiveLensId { get; private set; } = BackLensId;
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int SwitchCalls { get; private set; }
        public bool IsRunning { get; private set; }
        public bool SwitchReturnsUnavailable { get; set; }

        public int MaxConcurrentCalls { get; private set; }
        private int _concurrentCalls;

        /// <summary>Completes when a lens switch has entered the fake platform service.</summary>
        public TaskCompletionSource<bool> SwitchEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
        {
            Enter();
            try
            {
                await Task.Delay(5, ct);
                StartCalls++;
                ActiveLensId = string.IsNullOrWhiteSpace(preferredLensId) ? BackLensId : preferredLensId;
                IsRunning = true;
                return BuildCapabilities(ActiveLensId);
            }
            finally
            {
                Exit();
            }
        }

        public async Task StopAsync()
        {
            Enter();
            try
            {
                await Task.Delay(5);
                StopCalls++;
                IsRunning = false;
            }
            finally
            {
                Exit();
            }
        }

        public async Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default)
        {
            Enter();
            try
            {
                SwitchEntered.TrySetResult(true);
                await Task.Delay(50, ct);
                SwitchCalls++;
                ActiveLensId = lensId;
                IsRunning = true;
                return SwitchReturnsUnavailable
                    ? new MobileCameraCapabilities { IsAvailable = false }
                    : BuildCapabilities(lensId);
            }
            finally
            {
                Exit();
            }
        }

        public Task<MobileCameraCapabilities> SetZoomAsync(float zoomRatio, CancellationToken ct = default)
            => Task.FromResult(BuildCapabilities(ActiveLensId));

        public void ApplySettings(MobileCameraSettings settings) { }
        public void SetViewfinderHost(ICameraViewfinderHost? host) { }
        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

        public Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
            => Task.FromResult(new CameraCaptureResult(false, ErrorMessage: "not needed for lens switch tests"));

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public void Dispose() { }

        private void Enter()
        {
            lock (_sync)
            {
                _concurrentCalls++;
                if (_concurrentCalls > MaxConcurrentCalls) MaxConcurrentCalls = _concurrentCalls;
            }
        }

        private void Exit()
        {
            lock (_sync)
            {
                _concurrentCalls--;
            }
        }

        private static MobileCameraCapabilities BuildCapabilities(string activeLensId) => new()
        {
            IsAvailable = true,
            SupportsManualIso = true,
            MinIso = 50,
            MaxIso = 3200,
            SupportsManualShutter = true,
            MinShutterSeconds = 1.0 / 4000.0,
            MaxShutterSeconds = 0.5,
            SupportsRawCapture = true,
            SupportsManualFocus = true,
            SupportsFlash = true,
            Lenses = new[]
            {
                new CameraLensOption(BackLensId, "1x Wide", false, 24f, 1.8f),
                new CameraLensOption(FrontLensId, "Front", true, 24f, 2.2f)
            },
            ActiveLensId = activeLensId,
            MinZoomRatio = 1.0f,
            MaxZoomRatio = 6.0f,
            CurrentZoomRatio = 1.0f
        };
    }
}