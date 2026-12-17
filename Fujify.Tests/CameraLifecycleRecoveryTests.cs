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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests;

/// <summary>
/// Camera session lifecycle (pause/resume/session-lost) at the view-model level. The platform
/// heads are covered by the same state machine through <see cref="IMobileCameraService.SessionLost"/>;
/// device behaviour (screen lock, another app claiming the camera, rotation, iOS interruptions)
/// still needs a physical device.
/// </summary>
[Trait("Category", "Fast")]
public sealed class CameraLifecycleRecoveryTests : IDisposable
{
    private readonly int _previousDebounceMs;
    private readonly int _previousRetryDelayMs;

    public CameraLifecycleRecoveryTests()
    {
        // Recovery is time-based in production; collapse the waits so the class stays well under 5 s.
        _previousDebounceMs = PhotoCameraViewModel.SessionRecoveryDebounceMs;
        _previousRetryDelayMs = PhotoCameraViewModel.SessionRecoveryRetryDelayMs;
        PhotoCameraViewModel.SessionRecoveryDebounceMs = 1;
        PhotoCameraViewModel.SessionRecoveryRetryDelayMs = 5;
    }

    public void Dispose()
    {
        PhotoCameraViewModel.SessionRecoveryDebounceMs = _previousDebounceMs;
        PhotoCameraViewModel.SessionRecoveryRetryDelayMs = _previousRetryDelayMs;
    }

    [Fact]
    public async Task PauseBeforeSession_IsNoOp()
    {
        using var fixture = new Fixture();

        await fixture.Vm.HandleAppPausedAsync();

        Assert.Equal(0, fixture.Fake.StartCalls);
        Assert.Equal(0, fixture.Fake.StopCalls);
    }

    [Fact]
    public async Task Pause_StopsService_ButKeepsSessionWanted()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();
        Assert.True(fixture.Fake.IsRunning);

        await fixture.Vm.HandleAppPausedAsync();

        Assert.Equal(1, fixture.Fake.StopCalls);
        Assert.False(fixture.Fake.IsRunning);
        Assert.Null(fixture.Vm.ViewfinderBitmap);

        // The pause alone must not resume anything: only an explicit resume reopens the camera.
        await fixture.Vm.SessionRecoveryTaskForTests;
        Assert.Equal(1, fixture.Fake.StartCalls);
    }

    [Fact]
    public async Task Resume_ReopensSameLens_AndReappliesZoomAndSettings()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();

        // In-session user adjustments must survive the pause/resume cycle.
        fixture.Vm.IsAutoExposure = false;
        fixture.Vm.Iso = 800;
        float zoom = fixture.Vm.CurrentZoomFactor;

        await fixture.Vm.HandleAppPausedAsync();
        await fixture.Vm.HandleAppResumedAsync();

        Assert.Equal(2, fixture.Fake.StartCalls);
        Assert.Equal(fixture.Fake.ActiveLensId, fixture.Fake.LastRequestedLensId);
        Assert.Equal(1, fixture.Fake.SetZoomCalls);
        Assert.Equal(zoom, fixture.Fake.LastZoomRequested);
        Assert.NotNull(fixture.Fake.LastSettings);
        Assert.Equal(800, fixture.Fake.LastSettings!.Iso);
        Assert.False(fixture.Fake.LastSettings.AutoExposure);
        Assert.True(fixture.Fake.IsRunning);
    }

    [Fact]
    public async Task SessionLost_RestartsExactlyOnce_WhenNextOpenSucceeds()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();

        fixture.Fake.RaiseSessionLost("Camera device disconnected");

        await fixture.Vm.SessionRecoveryTaskForTests.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, fixture.Fake.StartCalls);
        Assert.Equal(1, fixture.Fake.StopCalls);
        Assert.Equal(1, fixture.Fake.SetZoomCalls);
        Assert.True(fixture.Fake.IsRunning);
        Assert.False(fixture.Vm.IsToastVisible);
    }

    [Fact]
    public async Task SessionLost_RetriesThenGivesUp()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();

        // Every reopen from now on reports "no usable camera", so recovery must exhaust its budget.
        fixture.Fake.UnavailableStartsRemaining = int.MaxValue;
        fixture.Fake.RaiseSessionLost("Camera device error: CameraError");

        int expectedStarts = 1 + PhotoCameraViewModel.SessionRecoveryMaxAttempts;
        await fixture.Vm.SessionRecoveryTaskForTests.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("Camera lost", fixture.Vm.ToastMessage, StringComparison.Ordinal);
        Assert.Equal(expectedStarts, fixture.Fake.StartCalls);
        // Each attempt pre-stops the lost session and the failed open stops again so the service is left closed.
        Assert.Equal(PhotoCameraViewModel.SessionRecoveryMaxAttempts * 2, fixture.Fake.StopCalls);
        Assert.Contains("Camera lost", fixture.Vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StoppedSession_IgnoresResumeAndRecovery()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();
        await fixture.Vm.StopCameraSessionAsync();
        Assert.Equal(1, fixture.Fake.StopCalls);

        await fixture.Vm.HandleAppResumedAsync();
        fixture.Fake.RaiseSessionLost("late disconnect");
        await fixture.Vm.SessionRecoveryTaskForTests;

        Assert.Equal(1, fixture.Fake.StartCalls);
        Assert.Equal(1, fixture.Fake.StopCalls);
        Assert.False(fixture.Fake.IsRunning);
    }

    [Fact]
    public async Task DisposeAsync_StopsSessionThenDisposesService_AndIsIdempotent()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();

        await fixture.Vm.DisposeAsync();

        Assert.False(fixture.Fake.IsRunning);
        Assert.Equal(1, fixture.Fake.StopCalls);
        Assert.Equal(1, fixture.Fake.DisposeCalls);
        var calls = fixture.Fake.Calls.ToArray();
        int lastStop = Array.LastIndexOf(calls, "stop");
        int dispose = Array.IndexOf(calls, "dispose");
        Assert.True(lastStop >= 0 && dispose > lastStop, "the session must be stopped before the service is disposed");

        await fixture.Vm.DisposeAsync();
        await fixture.Vm.DisposeAsync();
        Assert.Equal(1, fixture.Fake.DisposeCalls);
    }

    [Fact]
    public async Task DisposeAsync_DrainsQueuedCaptureWorkBeforeDisposingTheService()
    {
        using var fixture = new Fixture();
        await fixture.Vm.StartCameraSessionAsync();

        var queue = (CaptureProcessingQueue)typeof(PhotoCameraViewModel)
            .GetField("_captureQueue", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(fixture.Vm)!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Enqueue(async () =>
        {
            started.TrySetResult();
            await release.Task;
            fixture.Fake.Calls.Enqueue("job-done");
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        ValueTask dispose = fixture.Vm.DisposeAsync();

        Assert.False(dispose.IsCompleted);
        Assert.Equal(0, fixture.Fake.DisposeCalls);

        release.TrySetResult();
        await dispose.AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, fixture.Fake.DisposeCalls);
        var calls = fixture.Fake.Calls.ToArray();
        Assert.True(
            Array.IndexOf(calls, "job-done") >= 0 &&
            Array.IndexOf(calls, "job-done") < Array.IndexOf(calls, "dispose"),
            "queued work must finish before the service is disposed");
    }

    [Fact]
    public async Task Startup_DisablesShutterAndBlocksCaptureUntilOpenCompletes()
    {
        using var fixture = new Fixture();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Fake.StartGate = gate;

        var startTask = fixture.Vm.StartCameraSessionAsync();

        Assert.True(fixture.Vm.IsStarting);
        Assert.False(fixture.Vm.PrimaryShutterCommand.CanExecute(null));

        await fixture.Vm.CapturePhotoAsync();
        Assert.Equal(0, fixture.Fake.CaptureCalls);

        gate.TrySetResult(true);
        await startTask;

        Assert.False(fixture.Vm.IsStarting);
        Assert.True(fixture.Vm.PrimaryShutterCommand.CanExecute(null));
        Assert.True(fixture.Fake.IsRunning);
    }

    [Fact]
    public async Task FailedInitialOpen_AllowsRetryInSameSession()
    {
        using var fixture = new Fixture();
        fixture.Fake.UnavailableStartsRemaining = 1;

        await fixture.Vm.StartCameraSessionAsync();

        Assert.Equal(1, fixture.Fake.StartCalls);
        Assert.Equal(1, fixture.Fake.StopCalls);
        Assert.False(fixture.Fake.IsRunning);

        await fixture.Vm.StartCameraSessionAsync();

        Assert.Equal(2, fixture.Fake.StartCalls);
        Assert.True(fixture.Fake.IsRunning);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _tempDir;

        public ControllableCameraService Fake { get; }
        public PhotoCameraViewModel Vm { get; }

        public Fixture()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "FujifyCameraLifecycleTests", Guid.NewGuid().ToString("N"));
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
        private const string ActiveLens = "0";

        private readonly object _sync = new();

        public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
        public event Action<double>? LevelAngleChanged { add { } remove { } }
        public event Action<string>? SessionLost;

        public string ActiveLensId => ActiveLens;
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int SetZoomCalls { get; private set; }
        public float LastZoomRequested { get; private set; } = -1f;
        public string? LastRequestedLensId { get; private set; }
        public MobileCameraSettings? LastSettings { get; private set; }
        public bool IsRunning { get; private set; }
        public ConcurrentQueue<string> Calls { get; } = new();
        public int DisposeCalls { get; private set; }
        public TaskCompletionSource<bool>? StartGate { get; set; }
        public int CaptureCalls { get; private set; }

        /// <summary>When positive, that many upcoming <see cref="StartAsync"/> calls report an unusable camera.</summary>
        public int UnavailableStartsRemaining { get; set; }

        public void RaiseSessionLost(string reason) => SessionLost?.Invoke(reason);

        public async Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
        {
            if (StartGate != null) await StartGate.Task;

            lock (_sync)
            {
                StartCalls++;
                Calls.Enqueue("start");
                LastRequestedLensId = preferredLensId;

                bool available = UnavailableStartsRemaining <= 0;
                if (!available && UnavailableStartsRemaining != int.MaxValue)
                {
                    UnavailableStartsRemaining--;
                }

                IsRunning = available;
                return available
                    ? BuildCapabilities(1.0f)
                    : new MobileCameraCapabilities { IsAvailable = false };
            }
        }

        public Task StopAsync()
        {
            lock (_sync)
            {
                StopCalls++;
                Calls.Enqueue("stop");
                IsRunning = false;
            }
            return Task.CompletedTask;
        }

        public Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default)
            => StartAsync(lensId, ct);

        public Task<MobileCameraCapabilities> SetZoomAsync(float zoomRatio, CancellationToken ct = default)
        {
            lock (_sync)
            {
                SetZoomCalls++;
                LastZoomRequested = zoomRatio;
                return Task.FromResult(BuildCapabilities(zoomRatio));
            }
        }

        public void ApplySettings(MobileCameraSettings settings) => LastSettings = settings;
        public void SetViewfinderHost(ICameraViewfinderHost? host) { }
        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

        public Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
        {
            lock (_sync) { CaptureCalls++; }
            return Task.FromResult(new CameraCaptureResult(false, ErrorMessage: "not needed for lifecycle tests"));
        }

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public void Dispose()
        {
            lock (_sync)
            {
                DisposeCalls++;
                Calls.Enqueue("dispose");
            }
        }

        private static MobileCameraCapabilities BuildCapabilities(float zoomRatio) => new()
        {
            IsAvailable = true,
            SupportsManualIso = true,
            MinIso = 50,
            MaxIso = 3200,
            SupportsManualShutter = true,
            MinShutterSeconds = 1.0 / 4000.0,
            MaxShutterSeconds = 0.5,
            SupportsRawCapture = true,
            Lenses = new[] { new CameraLensOption(ActiveLens, "1x Wide", false, 24f, 1.8f) },
            ActiveLensId = ActiveLens,
            MinZoomRatio = 1.0f,
            MaxZoomRatio = 6.0f,
            CurrentZoomRatio = zoomRatio
        };
    }
}
