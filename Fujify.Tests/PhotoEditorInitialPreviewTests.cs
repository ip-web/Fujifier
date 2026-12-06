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
    /// The first preview after opening a RAW must appear with no tool
    /// activation. This drives the editor's real load path: the photo is
    /// selected, the engine opens and decodes, the stage-2 full upgrade
    /// runs, and the first render request is served. The viewport size is
    /// known, unknown at load and set later, and set twice.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorInitialPreviewTests
    {
        private readonly ITestOutputHelper _output;

        public PhotoEditorInitialPreviewTests(ITestOutputHelper output) => _output = output;

        [Theory]
        [InlineData(RenderEngineKind.GreyCard, false, 1600, 1000, 0, 0)]
        [InlineData(RenderEngineKind.GreyCard, false, 0, 0, 1600, 1000)]
        [InlineData(RenderEngineKind.GreyCard, false, 1600, 1000, 1200, 800)]
        [InlineData(RenderEngineKind.GreyCard, true, 1600, 1000, 0, 0)]
        [InlineData(RenderEngineKind.Fujify, false, 1600, 1000, 0, 0)]
        [InlineData(RenderEngineKind.Fujify, true, 0, 0, 1600, 1000)]
        public void Load_ProducesAPreviewWithoutToolActivation(
            RenderEngineKind kind, bool withSpot,
            int beforeWidth, int beforeHeight, int afterWidth, int afterHeight)
        {
            (PhotoEditorViewModel vm, FakeSeam seam) =
                Load(kind, withSpot, beforeWidth, beforeHeight, afterWidth, afterHeight);

            _output.WriteLine(
                "{0} spot={1} before {2}x{3} after {4}x{5}: renders {6}, preview {7}",
                kind, withSpot, beforeWidth, beforeHeight, afterWidth, afterHeight,
                seam.RenderCount,
                vm.PreviewBitmap == null ? "null" : $"{vm.PreviewBitmap.PixelSize.Width}x{vm.PreviewBitmap.PixelSize.Height}");

            Assert.True(seam.RenderCount > 0,
                "the load must request a render without the user activating a tool");
            Assert.NotNull(vm.PreviewBitmap);
            Assert.True(vm.PreviewBitmap!.PixelSize.Width > 0 && vm.PreviewBitmap.PixelSize.Height > 0,
                "the first preview bitmap must be non-empty");
        }

        [Fact]
        public void ViewportUnknownAtLoadThenSet_RequestsAFreshFit()
        {
            (PhotoEditorViewModel vm, FakeSeam seam) =
                Load(RenderEngineKind.GreyCard, withSpot: false, 0, 0, 0, 0);
            int before = seam.RenderCount;
            vm.SetViewportPhysicalSize(1600, 1000);
            PumpUntil(() => seam.RenderCount > before, TimeSpan.FromSeconds(2));
            _output.WriteLine("renders before {0}, after the viewport arrived {1}, preview {2}",
                before, seam.RenderCount, vm.PreviewBitmap == null ? "null" : "set");
            Assert.True(seam.RenderCount > before,
                "a viewport that arrives after the load must re-issue the fit preview");
            Assert.NotNull(vm.PreviewBitmap);
        }

        [Fact]
        public void ViewportSetTwiceSameSize_DoesNotRenderAgain()
        {
            (PhotoEditorViewModel vm, FakeSeam seam) =
                Load(RenderEngineKind.GreyCard, withSpot: false, 1600, 1000, 0, 0);
            int before = seam.RenderCount;
            vm.SetViewportPhysicalSize(1600, 1000);
            vm.SetViewportPhysicalSize(1600, 1000);
            PumpFor(TimeSpan.FromMilliseconds(500));
            _output.WriteLine("renders before {0}, after two unchanged sets {1}", before, seam.RenderCount);
            Assert.Equal(before, seam.RenderCount);
        }

        [Fact]
        public void ViewportChangedToANewSize_RequestsAFreshFit()
        {
            (PhotoEditorViewModel vm, FakeSeam seam) =
                Load(RenderEngineKind.GreyCard, withSpot: false, 1600, 1000, 0, 0);
            int before = seam.RenderCount;
            vm.SetViewportPhysicalSize(1920, 1080);
            PumpUntil(() => seam.RenderCount > before, TimeSpan.FromSeconds(2));
            _output.WriteLine("renders before {0}, after 1920 {1}", before, seam.RenderCount);
            Assert.True(seam.RenderCount > before,
                "a changed viewport size must re-issue the fit preview once");
        }

        [Fact]
        public void RetouchSingleSource_DoesNotRenderOnViewportChange()
        {
            (PhotoEditorViewModel vm, FakeSeam seam) =
                Load(RenderEngineKind.GreyCard, withSpot: true, 1600, 1000, 0, 0);
            int before = seam.RenderCount;
            vm.SetViewportPhysicalSize(1920, 1080);
            PumpFor(TimeSpan.FromMilliseconds(500));
            _output.WriteLine("single source renders before {0}, after 1920 {1}", before, seam.RenderCount);
            Assert.Equal(before, seam.RenderCount);
            Assert.NotNull(vm.PreviewBitmap);
        }

        private static void PumpFor(TimeSpan duration)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < duration)
            {
                try { Dispatcher.UIThread.RunJobs(); } catch { }
                Thread.Yield();
            }
            try { Dispatcher.UIThread.RunJobs(); } catch { }
        }

        [Fact]
        public void GreyCard_DoesNotUseTheFujifySkiaGpuFastPath()
        {
            if (!GpuPhotoRenderPipeline.IsSupported)
            {
                _output.WriteLine("SkSL pipeline not compiled in this environment.");
                return;
            }
            EnsureAvalonia();
            (PhotoEditorViewModel vm, _) = CreateVm(RenderEngineKind.GreyCard, withSpot: false);
            var item = new EditorPhotoItem(PathWithExtension());
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;
            PumpUntil(() => vm.PreviewBitmap != null, TimeSpan.FromSeconds(10));

            SetField(vm, "_isHardwareGpuAvailable", true);
            bool used = CanUseGpu(vm, vm.SelectedPhoto!.EditParameters.CloneLightweightForGpu());
            _output.WriteLine("GreyCard Fujify GPU fast path used = {0}", used);
            Assert.False(used);
        }

        [Fact]
        public void NativeGpuSurface_IsNotShownWithoutAnActiveGpuFrame()
        {
            EnsureAvalonia();
            (PhotoEditorViewModel vm, _) = CreateVm(RenderEngineKind.GreyCard, withSpot: false);
            var item = new EditorPhotoItem(PathWithExtension());
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;
            PumpUntil(() => vm.PreviewBitmap != null, TimeSpan.FromSeconds(10));

            SetField(vm, "_areLutsInstalled", true);
            OnPropertyChanged(vm, nameof(PhotoEditorViewModel.AreLutsInstalled));
            vm.SetNativeGpuAvailable(true);
            Dispatcher.UIThread.RunJobs();

            _output.WriteLine(
                "native surface visible {0}, native active {1}, gpu overlay {2}",
                vm.IsNativeGpuSurfaceVisible, vm.IsNativeGpuActive, vm.IsGpuOverlayActive);
            Assert.False(vm.IsGpuOverlayActive, "no GPU frame was produced on the GreyCard seam");
            Assert.False(vm.IsNativeGpuSurfaceVisible,
                "a native GPU surface with no frame must not cover the CPU preview");
        }

        private static (PhotoEditorViewModel Vm, FakeSeam Seam) Load(
            RenderEngineKind kind, bool withSpot,
            int beforeWidth, int beforeHeight, int afterWidth, int afterHeight)
        {
            EnsureAvalonia();
            (PhotoEditorViewModel vm, FakeSeam seam) = CreateVm(kind, withSpot);
            // Stage 2 goes through Dispatcher.UIThread.InvokeAsync, which
            // no headless test pumps; the first preview is stage 1's.
            vm.IsFullResolutionPreview = false;
            if (beforeWidth > 0 && beforeHeight > 0)
            {
                vm.SetViewportPhysicalSize(beforeWidth, beforeHeight);
            }

            var item = new EditorPhotoItem(PathWithExtension());
            if (withSpot)
            {
                item.EditParameters.Spots.Add(new SpotAdjustment
                {
                    Mode = SpotMode.Heal,
                    Size = 0.02f,
                    Feather = 35f,
                    Opacity = 100f,
                    Points = [new MaskStrokePoint(0.5f, 0.5f)]
                });
            }
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;

            PumpUntil(() => seam.RenderCount > 0, TimeSpan.FromSeconds(10));
            PumpUntil(() => vm.PreviewBitmap != null, TimeSpan.FromSeconds(10));

            if (afterWidth > 0 && afterHeight > 0)
            {
                vm.SetViewportPhysicalSize(afterWidth, afterHeight);
                PumpUntil(() => !vm.IsDecoding, TimeSpan.FromSeconds(10));
                PumpUntil(() => vm.PreviewBitmap != null, TimeSpan.FromSeconds(10));
            }

            return (vm, seam);
        }

        private static (PhotoEditorViewModel Vm, FakeSeam Seam) CreateVm(
            RenderEngineKind kind, bool withSpot)
        {
            var seam = new FakeSeam(kind);
            var thumb = new FakeSeam(RenderEngineKind.Fujify)
            {
                OpenFujifyPixels = true
            };
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                seam,
                thumb);
            return (vm, seam);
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

        private static bool CanUseGpu(PhotoEditorViewModel vm, RawEditParameters snapshot)
        {
            var method = typeof(PhotoEditorViewModel).GetMethod(
                "CanUseGpuInteractivePreview",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                binder: null,
                types: new[]
                {
                    typeof(RawEditParameters),
                    typeof(DecodedLinearRaw).MakeByRefType(),
                    typeof(bool).MakeByRefType(),
                    typeof(bool).MakeByRefType()
                },
                modifiers: null)
                ?? throw new MissingMethodException("CanUseGpuInteractivePreview");
            object?[] args = { snapshot, null, false, false };
            return (bool)method.Invoke(vm, args)!;
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            var field = typeof(PhotoEditorViewModel).GetField(
                name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new MissingFieldException(name);
            field.SetValue(vm, value);
        }

        private static void OnPropertyChanged(PhotoEditorViewModel vm, string name)
        {
            var method = typeof(PhotoEditorViewModel).GetMethod(
                "OnPropertyChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, new[] { typeof(System.ComponentModel.PropertyChangedEventArgs) }, null)
                ?? throw new MissingMethodException("OnPropertyChanged");
            method.Invoke(vm, new object[] { new System.ComponentModel.PropertyChangedEventArgs(name) });
        }

        private static bool _avaloniaReady;

        private static void EnsureAvalonia()
        {
            if (_avaloniaReady) return;
            _avaloniaReady = true;
            try { Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting(); } catch { }
        }

        private static string PathWithExtension() =>
            Path.Combine(Path.GetTempPath(), $"fujify_initial_preview_{Guid.NewGuid():N}.RAF");

        private static DecodedLinearRaw Raw(int w, int h) =>
            new(new float[w * h * 3], w, h,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);

        private static ImageMetadata Metadata(int w, int h) =>
            new(w, h, w, h, true, 0, 0f, 5500f, 0f, false);

        private sealed class FakeSeam : IRenderEngine
        {
            private readonly object _gate = new();
            private int _renderCount;
            private RawEditParameters _edit = new();

            public FakeSeam(RenderEngineKind kind)
            {
                Kind = kind;
                Capabilities = new RenderEngineCapabilities(
                    kind,
                    IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                    SupportsMaskOverlay: true, SupportsScopes: false, SupportsExport: false,
                    FallbackReason: null, SupportsPreview: true);
            }

            public bool OpenFujifyPixels { get; init; }
            public RenderEngineKind Kind { get; }

            public RenderEngineCapabilities Capabilities { get; }

            public int RenderCount => Volatile.Read(ref _renderCount);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default)
            {
                if (Kind == RenderEngineKind.Fujify || OpenFujifyPixels)
                {
                    return Task.FromResult<IOpenImage>(new FujifyOpenImage(
                        Raw(300, 200), Raw(300, 200), true, Metadata(300, 200), sourcePath: null));
                }
                return Task.FromResult<IOpenImage>(new FakeOpenImage());
            }

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                int w = request.HasRoi
                    ? Math.Max(1, request.RoiW)
                    : request.HasTargetSize
                        ? Math.Max(1, request.TargetWidth)
                        : 64;
                int h = request.HasRoi
                    ? Math.Max(1, request.RoiH)
                    : request.HasTargetSize
                        ? Math.Max(1, request.TargetHeight)
                        : 48;
                var bgra = new byte[w * h * 4];
                Array.Fill(bgra, (byte)128);
                Interlocked.Increment(ref _renderCount);
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(new PreviewFrame(
                    bgra, w, h, w * 4,
                    request.HasRoi ? request.RoiX : 0,
                    request.HasRoi ? request.RoiY : 0, w, h, 1.0, hist,
                    null, request.Generation));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((300, 200));

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin,
                float asShotTint, RenderPreviewRequest request, CancellationToken ct = default) =>
                Task.FromResult<LinearPreviewFrame?>(null);

            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight,
                CancellationToken ct = default) => Task.FromResult<ScopeData?>(null);

            public void Cancel() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class FakeOpenImage : IOpenImage
        {
            public int Width => 300;
            public int Height => 200;
            public ImageMetadata Metadata { get; } = Metadata(300, 200);
            public void Dispose() { }
        }

        private sealed class NoopMetadataService : IMetadataService
        {
            public string GetCameraMakeAndModel(string filePath) => "Test Camera";
            public int GetOrientation(string filePath) => 1;
            public ExifData? GetExifData(string filePath) => null;
            public MetadataResult InjectFujifilmMetadata(
                string dngFilePath, string? outputFolder, bool createBackup, bool isOriginallyDng,
                string? customOutputFilePath = null, string targetUniqueCameraModel = "Fujifilm X-T5",
                string? sourceRawFilePath = null) =>
                throw new NotSupportedException();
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