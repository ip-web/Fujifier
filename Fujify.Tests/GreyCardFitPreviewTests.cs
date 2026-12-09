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
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S48 follow-up: after the full-resolution upgrade a fit slider tick
    /// must render from the reduced preview open, not from the full open.
    /// The full open has no display picture, so drawing it resized the
    /// whole develop on every tick (seconds on a large RAW).
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardFitPreviewTests
    {
        [Fact]
        public void SliderTick_RendersTheFitPreviewFromTheReducedOpen()
        {
            if (!DngLabNative.IsAvailable) return;
            EnsureAvalonia();
            var seam = new GreyCardSeam();
            var thumb = new FujifySeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                seam,
                thumb);
            vm.IsFullResolutionPreview = true;
            vm.SetViewportPhysicalSize(1600, 1000);

            var path = PathWithExtension();
            if (path == null) return;
            var item = new EditorPhotoItem(path);
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;

            PumpUntil(
                () => seam.FullOpened && vm.PreviewBitmap != null &&
                      ReferenceEquals(GetField(vm, "_activeFullOpenImage"), seam.Full),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(seam.Reduced);
            Assert.NotNull(seam.Full);
            Assert.Same(seam.Reduced, GetField(vm, "_activePreviewOpenImage"));
            Assert.Same(seam.Full, GetField(vm, "_activeFullOpenImage"));
            Assert.Same(seam.Reduced, GetField(vm, "_activeSeamDisplayImage"));
            Assert.Same(seam.Full, GetField(vm, "_activeSeamFullImage"));

            seam.ClearPreviews();
            vm.BeginInteractiveEdit();
            vm.ExposureEv = 0.5f;
            PumpUntil(() => seam.PreviewImages.Count > 0, TimeSpan.FromSeconds(10));

            Assert.NotEmpty(seam.PreviewImages);
            Assert.All(seam.PreviewImages, image => Assert.Same(seam.Reduced, image));
        }

        private static object? GetField(object target, string name)
        {
            var field = target.GetType().GetField(
                name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(name);
            return field.GetValue(target);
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

        private static bool _avaloniaReady;

        private static void EnsureAvalonia()
        {
            if (_avaloniaReady) return;
            _avaloniaReady = true;
            try { Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting(); } catch { }
        }

        private static string? PathWithExtension()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "test_files", "Nikon-Z6.NEF");
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            return null;
        }

        private static ImageMetadata Metadata(int w, int h, bool full) =>
            new(w, h, w, h, full, 1, 0f, 5500f, 0f, false);

        private sealed class GreyCardSeam : IRenderEngine
        {
            private RawEditParameters _edit = new();
            public GreyCardOpenImage? Reduced { get; private set; }
            public GreyCardOpenImage? Full { get; private set; }
            public bool FullOpened { get; private set; }
            public System.Collections.Generic.List<IOpenImage> PreviewImages { get; } = new();

            public RenderEngineKind Kind => RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: true, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default)
            {
                if (options?.DecodeFullResolution == true)
                {
                    Full = new GreyCardOpenImage(IntPtr.Zero, Metadata(4096, 3072, full: true));
                    FullOpened = true;
                    return Task.FromResult<IOpenImage>(Full);
                }
                Reduced = new GreyCardOpenImage(IntPtr.Zero, Metadata(1024, 768, full: false));
                return Task.FromResult<IOpenImage>(Reduced);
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
                PreviewImages.Add(image);
                int w = request.HasTargetSize ? Math.Max(1, request.TargetWidth) : 64;
                int h = request.HasTargetSize ? Math.Max(1, request.TargetHeight) : 48;
                var bgra = new byte[w * h * 4];
                Array.Fill(bgra, (byte)128);
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(new PreviewFrame(
                    bgra, w, h, w * 4, 0, 0, w, h, 1.0, hist, null, request.Generation));
            }

            public void ClearPreviews() => PreviewImages.Clear();

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((512, 384));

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

        private sealed class FujifySeam : IRenderEngine
        {
            private RawEditParameters _edit = new();

            public RenderEngineKind Kind => RenderEngineKind.Fujify;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.Fujify,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: true, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                Task.FromResult<IOpenImage>(new FujifyOpenImage(
                    Raw(400, 300), Raw(200, 150), true, Metadata(400, 300, full: true),
                    sourcePath: null));

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default) => throw new NotSupportedException();

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((200, 150));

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

            private static DecodedLinearRaw Raw(int w, int h) =>
                new(new float[w * h * 3], w, h,
                    [1f, 1f, 1f, 1f],
                    [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                    0f, 1, false);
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