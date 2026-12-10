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
using System.Diagnostics;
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
/// Pinch-zoom coalescing at the view-model level: a dense gesture stream must produce a handful of
/// camera writes (never one per pointer event), the last write must be the value the user released
/// on, and the per-tick capability refresh must stay lightweight (no lens-row rebuild). The device
/// side (Camera2 repeating-request reconfiguration without a session rebuild) still needs hardware.
/// </summary>
[Trait("Category", "Fast")]
public sealed class CameraZoomPumpTests
{
    [Fact]
    public async Task PinchZoom_CoalescesWrites_KeepsLensRow_AndSettlesOnFinalTarget()
    {
        using var fixture = new ZoomFixture(zoomWriteDelayMs: 12);
        await fixture.Vm.StartCameraSessionAsync();

        int lensCount = fixture.Vm.Lenses.Count;
        Assert.True(lensCount > 1, "fixture needs several lenses to detect a lens-row rebuild");
        CameraLensOptionViewModel[] lensItems = fixture.Vm.Lenses.ToArray();
        CameraLensOptionViewModel[] backLensItems = fixture.Vm.BackLenses.ToArray();

        // Direct sentinel for a full capability rebuild: it clears and refills these collections.
        int lensCollectionChanges = 0;
        int backLensCollectionChanges = 0;
        int shutterStopChanges = 0;
        fixture.Vm.Lenses.CollectionChanged += (_, _) => Interlocked.Increment(ref lensCollectionChanges);
        fixture.Vm.BackLenses.CollectionChanged += (_, _) => Interlocked.Increment(ref backLensCollectionChanges);
        fixture.Vm.AvailableShutterStops.CollectionChanged += (_, _) => Interlocked.Increment(ref shutterStopChanges);

        fixture.Vm.BeginPinchZoom();

        int requests = 0;

        // Phase 1: a burst of pointer events (many per camera write), 1x -> 2x.
        for (int i = 1; i <= 150; i++)
        {
            fixture.Vm.RequestPinchZoom(1.0f + i / 150.0f);
            requests++;
            if (i % 10 == 0) await Task.Yield();
        }

        // Phase 2: a slower ramp 2x -> 4x so the interval throttle is exercised too.
        var ramp = Stopwatch.StartNew();
        while (ramp.ElapsedMilliseconds < 220)
        {
            float progress = (float)Math.Min(1.0, ramp.ElapsedMilliseconds / 220.0);
            fixture.Vm.RequestPinchZoom(2.0f + 2.0f * progress);
            requests++;
            await Task.Delay(10);
        }

        // The gesture stops at exactly 4x, then the fingers lift.
        fixture.Vm.RequestPinchZoom(4.0f);
        requests++;
        fixture.Vm.EndPinchZoom();
        await WaitUntilAsync(
            () => Math.Abs(fixture.Fake.LastZoomRequested - 4.0f) < 0.001f,
            3000,
            () => $"requests={requests} writes={fixture.Fake.SetZoomCalls} last={fixture.Fake.LastZoomRequested:0.000} badge={fixture.Vm.CurrentZoomFactor:0.000}");

        // (a) A handful of writes, far below the request count.
        Assert.True(requests >= 100, $"expected a dense gesture stream, got {requests}");
        Assert.True(fixture.Fake.SetZoomCalls >= 2,
            $"expected writes during the gesture, got {fixture.Fake.SetZoomCalls}");
        Assert.True(fixture.Fake.SetZoomCalls < requests / 10,
            $"expected coalesced writes, got {fixture.Fake.SetZoomCalls} for {requests} requests");

        // (b) The last write is the final (clamped) target, and the badge agrees.
        Assert.Equal(4.0f, fixture.Fake.LastZoomRequested, 3);
        await WaitUntilAsync(() => Math.Abs(fixture.Vm.CurrentZoomFactor - 4.0f) < 0.001f, 2000);

        // (c) No full capability rebuild: no collection churn, same lens item instances, same counts.
        Assert.Equal(0, lensCollectionChanges);
        Assert.Equal(0, backLensCollectionChanges);
        Assert.Equal(0, shutterStopChanges);
        Assert.Equal(lensCount, fixture.Vm.Lenses.Count);
        Assert.Equal(lensItems, fixture.Vm.Lenses.ToArray());
        Assert.Equal(backLensItems, fixture.Vm.BackLenses.ToArray());
        Assert.True(lensItems[0].IsSelected, "the active lens selection must survive the gesture");
    }

    [Fact]
    public async Task EndPinchZoom_FlushesTargetInsideTheSendDeadBand()
    {
        using var fixture = new ZoomFixture(zoomWriteDelayMs: 1);
        await fixture.Vm.StartCameraSessionAsync();

        fixture.Vm.BeginPinchZoom();
        fixture.Vm.RequestPinchZoom(3.0f);
        await WaitUntilAsync(() => Math.Abs(fixture.Fake.LastZoomRequested - 3.0f) < 0.001f, 3000);
        int callsAfterFirstWrite = fixture.Fake.SetZoomCalls;

        // +0.5%: below the ~1% send dead band, so only the end-of-gesture flush can deliver it.
        float subtle = 3.0f * 1.005f;
        fixture.Vm.RequestPinchZoom(subtle);
        await Task.Delay(150);
        Assert.Equal(callsAfterFirstWrite, fixture.Fake.SetZoomCalls);

        // (d) Releasing the pinch flushes exactly that value.
        fixture.Vm.EndPinchZoom();
        await WaitUntilAsync(() => Math.Abs(fixture.Fake.LastZoomRequested - subtle) < 0.0005f, 3000);
        Assert.Equal(subtle, fixture.Fake.LastZoomRequested, 3);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, Func<string>? describe = null)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMs)
            {
                throw new TimeoutException(
                    "Timed out waiting for the zoom pump to settle." + (describe != null ? " " + describe() : string.Empty));
            }
            await Task.Delay(10);
        }
    }

    private sealed class ZoomFixture : IDisposable
    {
        private readonly string _tempDir;

        public ZoomFakeCameraService Fake { get; }
        public PhotoCameraViewModel Vm { get; }

        public ZoomFixture(int zoomWriteDelayMs)
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "FujifyCameraZoomPumpTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            Fake = new ZoomFakeCameraService(zoomWriteDelayMs);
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

    /// <summary>
    /// Logical multi-camera fixture: every lens resolves to the same logical camera id, so a zoom
    /// write never changes the active lens.
    /// </summary>
    private sealed class ZoomFakeCameraService : IMobileCameraService
    {
        private const string ActiveLens = "0";

        private readonly object _sync = new();
        private readonly int _zoomWriteDelayMs;

        public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
        public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
        public event Action<double>? LevelAngleChanged { add { } remove { } }
        public event Action<string>? SessionLost { add { } remove { } }

        public int SetZoomCalls { get; private set; }
        public float LastZoomRequested { get; private set; } = -1f;

        public ZoomFakeCameraService(int zoomWriteDelayMs)
        {
            _zoomWriteDelayMs = zoomWriteDelayMs;
        }

        public Task<MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
            => Task.FromResult(BuildCapabilities(1.0f));

        public Task StopAsync() => Task.CompletedTask;

        public Task<MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default)
            => Task.FromResult(BuildCapabilities(1.0f));

        public async Task<MobileCameraCapabilities> SetZoomAsync(float zoomRatio, CancellationToken ct = default)
        {
            // A real Camera2 write is far from free; keep it artificial so the pump has to coalesce.
            await Task.Delay(_zoomWriteDelayMs, ct).ConfigureAwait(false);
            lock (_sync)
            {
                SetZoomCalls++;
                LastZoomRequested = zoomRatio;
            }
            return BuildCapabilities(zoomRatio);
        }

        public void ApplySettings(MobileCameraSettings settings) { }
        public void SetViewfinderHost(ICameraViewfinderHost? host) { }
        public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

        public Task<CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
            => Task.FromResult(new CameraCaptureResult(false, ErrorMessage: "not needed for zoom tests"));

        public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());

        public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public void Dispose() { }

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
            Lenses = new[]
            {
                new CameraLensOption(ActiveLens, "1x", false, 24f, 1.8f, ZoomRatio: 1.0f),
                new CameraLensOption($"{ActiveLens}@z2", "2x", false, 48f, 1.8f, ZoomRatio: 2.0f),
                new CameraLensOption($"{ActiveLens}@z3", "3x", false, 72f, 1.8f, ZoomRatio: 3.0f)
            },
            ActiveLensId = ActiveLens,
            MinZoomRatio = 1.0f,
            MaxZoomRatio = 6.0f,
            CurrentZoomRatio = zoomRatio
        };
    }
}
