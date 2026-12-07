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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S42 timing: a spot edit on a full-resolution GreyCard develop,
    /// through the editor's real render path. Not a gate; research
    /// numbers for the retouch latency work.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardRetouchLatencyTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardRetouchLatencyTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public async Task SpotEdits_TimeThroughTheEditorAndTheEngine()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Canon-5D-Mark-IV.CR2");
            if (!File.Exists(raw)) return;

            using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            int w = image.Width, h = image.Height;
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            _output.WriteLine("{0}: {1}x{2} = {3:F1} MP", Path.GetFileName(raw), w, h, w * h / 1e6);

            RawEditParameters Base(bool sharpen = true)
            {
                var e = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Provia,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    LensCorrectionMode = LensCorrectionMode.Off
                };
                e.GreyCardCaptureSharpenEnabled = sharpen;
                return e;
            }
            var request = new RenderPreviewRequest(
                TargetWidth: w, TargetHeight: h, UseFullResolution: true);

            var plain = Base();
            var spot = Base();
            spot.Spots.Add(Spot(0.4f, 0.4f));
            var noSharpen = spot.Clone();
            noSharpen.GreyCardCaptureSharpenEnabled = false;
            var noise = spot.Clone();
            noise.GreyCardNoiseEnabled = true;
            noise.GreyCardNoiseStrength = 1.5f;
            var clarity = spot.Clone();
            clarity.Clarity = 50f;

            TimeSpan tPlain = await TimeEngine(engine, image, plain, lift, request);
            TimeSpan tPlainAgain = await TimeEngine(engine, image, plain, lift, request);
            TimeSpan tSpot = await TimeEngine(engine, image, spot, lift, request);
            TimeSpan tSpotAgain = await TimeEngine(engine, image, spot, lift, request);
            TimeSpan tNoSharpen = await TimeEngine(engine, image, noSharpen, lift, request);
            TimeSpan tNoise = await TimeEngine(engine, image, noise, lift, request);
            TimeSpan tClarity = await TimeEngine(engine, image, clarity, lift, request);
            _output.WriteLine(
                "engine full canvas: plain cold {0:F0} ms, plain again {1:F0} ms, spot {2:F0} ms, spot again {3:F0} ms",
                tPlain.TotalMilliseconds, tPlainAgain.TotalMilliseconds,
                tSpot.TotalMilliseconds, tSpotAgain.TotalMilliseconds);
            _output.WriteLine(
                "engine phases: retouch ~{0:F0} ms (spot-plain), capture sharpen ~{1:F0} ms (spot-noSharpen), denoise ~{2:F0} ms (noise-spot), local contrast ~{3:F0} ms (clarity-spot)",
                (tSpot - tPlain).TotalMilliseconds, (tSpot - tNoSharpen).TotalMilliseconds,
                (tNoise - tSpot).TotalMilliseconds, (tClarity - tSpot).TotalMilliseconds);

            // S43: one dirty region on its own, against the base the last spot
            // render left cached.
            var regionEdit = spot.Clone();
            regionEdit.Spots.Add(Spot(0.6f, 0.5f));
            // The last engine phases changed the upstream edit; restore
            // the base the spot edit makes before timing its region.
            await TimeEngine(engine, image, spot, lift, request);
            var (rx, ry, rw, rh) = SpotRect(regionEdit.Spots[1], w, h);
            var swRegion = Stopwatch.StartNew();
            byte[]? regionBytes = await engine.RenderRetouchRegionAsync(
                image, regionEdit, lift, 5500f, 0f, rx, ry, rw, rh, CancellationToken.None);
            swRegion.Stop();
            _output.WriteLine(
                "engine dirty region: {0:F0} ms over {1}x{2}{3}",
                swRegion.Elapsed.TotalMilliseconds, rw, rh,
                regionBytes == null ? " (fallback)" : "");

            // The editor's real single-source path, with the same engine
            // and image the app keeps. After SetupWithoutStarting every
            // continuation would post to Avalonia's dispatcher, so this
            // phase is driven synchronously with RunJobs instead of awaits.
            EnsureAvalonia();
            var vm = CreateVm(engine, raw, image, spot.Clone(), w, h);
            var sw = new Stopwatch();

            double Scenario(string name, Action<RawEditParameters> change)
            {
                change(vm.SelectedPhoto!.EditParameters);
                int regionsBefore = engine.RetouchRegionRenders;
                sw.Restart();
                Task render = InvokeRender(vm);
                PumpUntil(() => render.IsCompleted, TimeSpan.FromSeconds(300));
                int regions = engine.RetouchRegionRenders - regionsBefore;
                CancelSettle(vm);
                sw.Stop();
                _output.WriteLine(
                    "{0}: {1:F0} ms ({2}), preview {3}",
                    name, sw.Elapsed.TotalMilliseconds,
                    regions > 0 ? "dirty region" : "whole develop",
                    vm.PreviewBitmap == null ? "null" : $"{vm.PreviewBitmap.PixelSize.Width}x{vm.PreviewBitmap.PixelSize.Height}");
                return sw.Elapsed.TotalMilliseconds;
            }

            double tFirst = Scenario("add first spot", _ => { });
            double tSecond = Scenario("add second spot",
                e => e.Spots.Add(Spot(0.6f, 0.6f)));
            double tMove = Scenario("move second spot",
                e => e.Spots[1].Points = [new MaskStrokePoint(0.65f, 0.55f)]);
            double tOpacity = Scenario("opacity change",
                e => e.Spots[1].Opacity = 60f);
            double tRadius = Scenario("radius change",
                e => e.Spots[1].Size = 0.08f);
            double tToggle = Scenario("toggle heal/clone",
                e => e.Spots[1].Mode = e.Spots[1].Mode == SpotMode.Heal ? SpotMode.Clone : SpotMode.Heal);
            _output.WriteLine(
                "editor total: first {0:F0}, second {1:F0}, move {2:F0}, opacity {3:F0}, radius {4:F0}, toggle {5:F0} ms",
                tFirst, tSecond, tMove, tOpacity, tRadius, tToggle);
        }

        private static async Task<TimeSpan> TimeEngine(
            GreyCardRenderEngine engine, IOpenImage image, RawEditParameters edit,
            float lift, RenderPreviewRequest request)
        {
            var sw = Stopwatch.StartNew();
            await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f, request, CancellationToken.None);
            sw.Stop();
            return sw.Elapsed;
        }

        private static (int X, int Y, int W, int H) SpotRect(
            SpotAdjustment spot, int width, int height)
        {
            float aspect = width / (float)Math.Max(1, height);
            double radius =
                SpotCoordinateMapper.NativeRadiusPixels(spot.Size, aspect, width) + 4.0;
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (MaskStrokePoint point in spot.Points)
            {
                (float nx, float ny) = SpotCoordinateMapper.PlaneToNative(
                    new RawEditParameters(), point.X, point.Y, aspect);
                double px = nx * width;
                double py = ny * width;
                minX = Math.Min(minX, px - radius);
                minY = Math.Min(minY, py - radius);
                maxX = Math.Max(maxX, px + radius);
                maxY = Math.Max(maxY, py + radius);
            }
            int x0 = Math.Clamp((int)Math.Floor(minX), 0, width - 1);
            int y0 = Math.Clamp((int)Math.Floor(minY), 0, height - 1);
            int x1 = Math.Clamp((int)Math.Ceiling(maxX), x0 + 1, width);
            int y1 = Math.Clamp((int)Math.Ceiling(maxY), y0 + 1, height);
            return (x0, y0, x1 - x0, y1 - y0);
        }

        private static SpotAdjustment Spot(float ux, float uy) => new()
        {
            Mode = SpotMode.Heal,
            Size = 0.05f,
            Feather = 35f,
            Opacity = 100f,
            Points = [new MaskStrokePoint(ux, uy)]
        };

        private static void CancelSettle(PhotoEditorViewModel vm)
        {
            var cts = (CancellationTokenSource?)typeof(PhotoEditorViewModel)
                .GetField("_retouchSettleCts", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(vm);
            try { cts?.Cancel(); } catch { }
            if (typeof(PhotoEditorViewModel)
                    .GetField("_retouchSettleTask", BindingFlags.Instance | BindingFlags.NonPublic)?
                    .GetValue(vm) is Task settle)
            {
                PumpUntil(() => settle.IsCompleted, TimeSpan.FromSeconds(30));
            }
        }

        private static PhotoEditorViewModel CreateVm(
            GreyCardRenderEngine seam, string path, IOpenImage image, RawEditParameters edit,
            int w, int h)
        {
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                seam,
                seam);
            var item = new EditorPhotoItem(path);
            item.EditParameters = edit;
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);
            SetField(vm, "_activeDecodedPath", path);
            var fake = new DecodedLinearRaw(
                new float[1], w, h,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);
            SetField(vm, "_activeFullRaw", fake);
            SetField(vm, "_activeDisplayRaw", fake);
            SetField(vm, "_activePreviewRaw", fake);
            SetField(vm, "_activeDecodedRaw", fake);
            SetField(vm, "_isFullResolutionPreview", true);
            SetField(vm, "_activeSeamFullImage", image);
            SetField(vm, "_activeSeamDisplayImage", image);
            (int cw, int ch) = SpotCoordinateMapper.CanvasSize(edit, w, h);
            SetField(vm, "_referencePixelWidth", cw);
            SetField(vm, "_referencePixelHeight", ch);
            return vm;
        }

        private static Task InvokeRender(PhotoEditorViewModel vm)
        {
            var method = typeof(PhotoEditorViewModel).GetMethod(
                "RenderActivePreviewAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException("RenderActivePreviewAsync");
            long gen = (long)typeof(PhotoEditorViewModel)
                .GetField("_renderGeneration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(vm)!;
            return (Task)method.Invoke(vm, new object?[] { gen, false, false })!;
        }

        private static void PumpUntil(Func<bool> condition, TimeSpan timeout)
        {
            var sw = new Stopwatch();
            sw.Start();
            while (!condition() && sw.Elapsed < timeout)
            {
                try { Dispatcher.UIThread.RunJobs(); } catch { }
                Thread.Yield();
            }
            try { Dispatcher.UIThread.RunJobs(); } catch { }
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            var field = typeof(PhotoEditorViewModel).GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(name);
            field.SetValue(vm, value);
        }

        private static bool _avaloniaReady;

        private static void EnsureAvalonia()
        {
            if (_avaloniaReady) return;
            _avaloniaReady = true;
            try { Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting(); } catch { }
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "test_files")) &&
                    File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        private sealed class CountingEngine : IRenderEngine
        {
            private readonly GreyCardRenderEngine _inner;
            private int _renderCount;

            public CountingEngine(GreyCardRenderEngine inner) => _inner = inner;

            public RenderEngineKind Kind => _inner.Kind;
            public RenderEngineCapabilities Capabilities => _inner.Capabilities;
            public int RenderCount => Volatile.Read(ref _renderCount);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                _inner.OpenAsync(path, options, ct);

            public void SetEdit(RawEditParameters edit) => _inner.SetEdit(edit);
            public RawEditParameters GetEdit() => _inner.GetEdit();

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                _inner.ComputeBaseLiftAsync(rawPath, image, fujiDevelopmentDr, ct);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin,
                float asShotTint, RenderPreviewRequest request, CancellationToken ct = default)
            {
                Interlocked.Increment(ref _renderCount);
                return _inner.RenderPreviewAsync(
                    image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                _inner.GetPreviewSizeAsync(image, edit, useFullResolution, applyCrop, applyStraighten, ct);

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin,
                float asShotTint, RenderPreviewRequest request, CancellationToken ct = default) =>
                _inner.RenderDisplayLinearAsync(
                    image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);

            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                _inner.ExportAsync(
                    rawPath, outputPath, edit, settings, fujiDevelopmentDr, overrideBaseLiftEv, progress, ct);

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight,
                CancellationToken ct = default) =>
                _inner.ComputeScopesAsync(bgra, width, height, kind, outWidth, outHeight, ct);

            public void Cancel() => _inner.Cancel();
            public ValueTask DisposeAsync() => _inner.DisposeAsync();
        }

        private sealed class NoopMetadataService : IMetadataService
        {
            public string GetCameraMakeAndModel(string filePath) => "Test Camera";
            public int GetOrientation(string filePath) => 1;
            public ExifData? GetExifData(string filePath) => null;
            public MetadataResult InjectFujifilmMetadata(
                string dngFilePath, string? outputFolder, bool createBackup, bool isOriginallyDng,
                string? customOutputFilePath = null, string targetUniqueCameraModel = "Fujifilm X-T5",
                string? sourceRawFilePath = null) => throw new NotSupportedException();
            public Task<MetadataResult> InjectFujifilmMetadataAsync(
                string dngFilePath, string? outputFolder, bool createBackup, bool isOriginallyDng,
                string? customOutputFilePath = null, string targetUniqueCameraModel = "Fujifilm X-T5",
                string? sourceRawFilePath = null, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public void CleanupTemporaryFiles(string dngFilePath, bool useOutputPath, bool createBackup, bool isOriginallyDng) { }
        }

        private sealed class NoopDialogService : IDialogService
        {
            public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true) => Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(Window? owner, string destinationFilePath) => Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(Window? owner, string title, bool allowMultiple = true) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title) => Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Window? owner) => Task.CompletedTask;
        }
    }
}