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
    /// Slider-tick timing through the preview seam. Five Exposure moves
    /// on GreyCard and one on Fujify; logs wall ms and the native detail
    /// cache counters so a rerun of a detail stage is visible.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardSliderLatencyTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardSliderLatencyTests(ITestOutputHelper output) => _output = output;

        private void Log(string message) => _output.WriteLine(message);

        [Fact]
        public async Task ExposureTicks_TimeThePreviewPath()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(raw)) return;

            using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                GreyCardCaptureSharpenEnabled = true
            };
            var request = new RenderPreviewRequest(
                IsInteractiveDraft: true,
                ViewportWidth: 1600, ViewportHeight: 1067,
                DraftMaxEdge: 880);

            await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                request, CancellationToken.None);
            var warm = engine.GetDetailCacheInfo(image);
            _output.WriteLine(
                "greycard warm: detail bytes {0:N0}, hits {1}, misses {2}, budget {3:N0}",
                warm.Bytes, warm.Hits, warm.Misses, warm.Budget);

            for (int i = 0; i < 5; i++)
            {
                edit.ExposureEv = 0.1f * (i + 1);
                var before = engine.GetDetailCacheInfo(image);
                var sw = Stopwatch.StartNew();
                await engine.RenderPreviewAsync(
                    image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                    request, CancellationToken.None);
                sw.Stop();
                var after = engine.GetDetailCacheInfo(image);
                _output.WriteLine(
                    "greycard tick {0} (EV {1:F1}): {2} ms; detail hit {3} miss {4}",
                    i + 1, edit.ExposureEv, sw.ElapsedMilliseconds,
                    after.Hits - before.Hits, after.Misses - before.Misses);
            }

            var fullRequest = new RenderPreviewRequest(
                ViewportWidth: 1600, ViewportHeight: 1067);
            var full = Stopwatch.StartNew();
            await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                fullRequest, CancellationToken.None);
            full.Stop();
            _output.WriteLine("greycard full display: {0} ms", full.ElapsedMilliseconds);

            await using var fuji = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            using IOpenImage fujiImage = await fuji.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            var fujiEdit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot
            };
            await fuji.RenderPreviewAsync(
                fujiImage, fujiEdit, 0f, fujiImage.Metadata.AsShotKelvin,
                fujiImage.Metadata.AsShotTint, request, CancellationToken.None);
            fujiEdit.ExposureEv = 0.3f;
            var fujiSw = Stopwatch.StartNew();
            await fuji.RenderPreviewAsync(
                fujiImage, fujiEdit, 0f, fujiImage.Metadata.AsShotKelvin,
                fujiImage.Metadata.AsShotTint, request, CancellationToken.None);
            fujiSw.Stop();
            _output.WriteLine("fujify tick (EV 0.3): {0} ms", fujiSw.ElapsedMilliseconds);

            using var fullEngine = new GreyCardRenderEngine();
            using IOpenImage fullImage = await fullEngine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true, DisplayEdge: 1600));
            _output.WriteLine("full open: {0}x{1}", fullImage.Width, fullImage.Height);
            var fullEdit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                GreyCardCaptureSharpenEnabled = true
            };
            await fullEngine.RenderPreviewAsync(
                fullImage, fullEdit, 0f, image.Metadata.AsShotKelvin,
                image.Metadata.AsShotTint, request, CancellationToken.None);
            for (int i = 0; i < 5; i++)
            {
                fullEdit.ExposureEv = 0.1f * (i + 1);
                var before = fullEngine.GetDetailCacheInfo(fullImage);
                var sw = Stopwatch.StartNew();
                await fullEngine.RenderPreviewAsync(
                    fullImage, fullEdit, 0f, image.Metadata.AsShotKelvin,
                    image.Metadata.AsShotTint, request, CancellationToken.None);
                sw.Stop();
                var after = fullEngine.GetDetailCacheInfo(fullImage);
                _output.WriteLine(
                    "full tick {0}: {1} ms; detail hit {2} miss {3}",
                    i + 1, sw.ElapsedMilliseconds,
                    after.Hits - before.Hits, after.Misses - before.Misses);
            }
            fullEdit.GreyCardCaptureSharpenEnabled = false;
            fullEdit.ExposureEv = 0.9f;
            var noSharpen = Stopwatch.StartNew();
            await fullEngine.RenderPreviewAsync(
                fullImage, fullEdit, 0f, image.Metadata.AsShotKelvin,
                image.Metadata.AsShotTint, request, CancellationToken.None);
            noSharpen.Stop();
            _output.WriteLine("full tick, capture sharpen off: {0} ms", noSharpen.ElapsedMilliseconds);
        }

        [Fact]
        public async Task VmExposureDrag_TimeTheInteractivePath()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(raw)) return;

            Log("vm start");
            var grey = new CountingEngine(new GreyCardRenderEngine());
            using IOpenImage image = await grey.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true, DisplayEdge: 1600));
            using IOpenImage displayImage = await grey.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 1600));
            Log("image open " + image.Width + " / display " + displayImage.Width);
            float lift = await grey.ComputeBaseLiftAsync(raw, image, 100);
            Log("lift " + lift);
            EnsureAvalonia();
            Log("avalonia ready");
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                GreyCardCaptureSharpenEnabled = true
            };
            var vm = CreateVm(grey, raw, displayImage, image, edit, lift,
                image.Metadata.AsShotKelvin, image.Metadata.AsShotTint);

            Log("vm created");
            // Warm the display path once so the timing sees slider ticks.
            Task warm = InvokeRender(vm);
            PumpUntil(() => warm.IsCompleted, TimeSpan.FromSeconds(30));
            Log("warm rendered: " + warm.Status);
            if (!warm.IsCompleted) return;
            PumpUntil(() => true, TimeSpan.FromMilliseconds(50));

            vm.BeginInteractiveEdit();
            for (int i = 0; i < 5; i++)
            {
                int before = grey.RenderCount;
                var sw = Stopwatch.StartNew();
                vm.ExposureEv = 0.1f * (i + 1);
                PumpUntil(() => grey.RenderCount > before, TimeSpan.FromSeconds(20));
                PumpUntil(() => true, TimeSpan.FromMilliseconds(30));
                sw.Stop();
                _output.WriteLine(
                    "vm greycard tick {0} (EV {1:F1}): {2} ms; renders {3}; preview {4}",
                    i + 1, vm.ExposureEv, sw.ElapsedMilliseconds,
                    grey.RenderCount - before,
                    vm.PreviewBitmap == null ? "null"
                        : $"{vm.PreviewBitmap.PixelSize.Width}x{vm.PreviewBitmap.PixelSize.Height}");
            }

            await using var fuji = new CountingEngine(
                new FujifyRenderEngineAdapter(new RawPhotoRenderEngine()));
            Task<IOpenImage> fujiOpen = fuji.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 1600));
            PumpUntil(() => fujiOpen.IsCompleted, TimeSpan.FromSeconds(60));
            if (!fujiOpen.IsCompleted) return;
            using IOpenImage fujiImage = await fujiOpen;
            var fujiEdit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot
            };
            var fujiVm = CreateVm(fuji, raw, fujiImage, fujiImage, fujiEdit, 0f,
                fujiImage.Metadata.AsShotKelvin, fujiImage.Metadata.AsShotTint);
            Task fujiWarm = InvokeRender(fujiVm);
            PumpUntil(() => fujiWarm.IsCompleted, TimeSpan.FromSeconds(30));
            Log("fuji warm rendered: " + fujiWarm.Status);
            if (!fujiWarm.IsCompleted) return;
            PumpUntil(() => true, TimeSpan.FromMilliseconds(50));
            fujiVm.BeginInteractiveEdit();
            int fujiBefore = fuji.RenderCount;
            var fujiSw = Stopwatch.StartNew();
            fujiVm.ExposureEv = 0.3f;
            PumpUntil(() => fuji.RenderCount > fujiBefore, TimeSpan.FromSeconds(20));
            PumpUntil(() => true, TimeSpan.FromMilliseconds(30));
            fujiSw.Stop();
            _output.WriteLine(
                "vm fujify tick (EV 0.3): {0} ms; renders {1}; preview {2}",
                fujiSw.ElapsedMilliseconds, fuji.RenderCount - fujiBefore,
                fujiVm.PreviewBitmap == null ? "null"
                    : $"{fujiVm.PreviewBitmap.PixelSize.Width}x{fujiVm.PreviewBitmap.PixelSize.Height}");
        }

        private static PhotoEditorViewModel CreateVm(
            IRenderEngine seam, string path, IOpenImage displayImage, IOpenImage fullImage,
            RawEditParameters edit, float lift, float asShotK, float asShotTint)
        {
            int w = displayImage.Metadata.DisplayWidth > 0
                ? displayImage.Metadata.DisplayWidth : displayImage.Width;
            int h = displayImage.Metadata.DisplayHeight > 0
                ? displayImage.Metadata.DisplayHeight : displayImage.Height;
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                seam,
                seam);
            var item = new EditorPhotoItem(path);
            item.EditParameters = edit;
            item.BaseLiftEv = lift;
            item.AsShotKelvin = asShotK;
            item.AsShotTint = asShotTint;
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);
            SetField(vm, "_activeDecodedPath", path);
            var full = new DecodedLinearRaw(
                new float[1], fullImage.Metadata.Width, fullImage.Metadata.Height,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);
            var display = new DecodedLinearRaw(
                new float[1], w, h,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);
            SetField(vm, "_activeFullRaw", full);
            SetField(vm, "_activeDisplayRaw", display);
            SetField(vm, "_activePreviewRaw", display);
            SetField(vm, "_activeDecodedRaw", full);
            SetField(vm, "_isFullResolutionPreview", true);
            SetField(vm, "_activeSeamFullImage", fullImage);
            SetField(vm, "_activeSeamDisplayImage", displayImage);
            SetField(vm, "_activePreviewOpenImage", displayImage);
            SetField(vm, "_activeFullOpenImage", fullImage);
            SetField(vm, "_referencePixelWidth", w);
            SetField(vm, "_referencePixelHeight", h);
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
            var sw = Stopwatch.StartNew();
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

        private sealed class CountingEngine : IRenderEngine
        {
            private readonly IRenderEngine _inner;
            private int _renderCount;

            public CountingEngine(IRenderEngine inner) => _inner = inner;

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
    }
}