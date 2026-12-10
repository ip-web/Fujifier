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
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 1b: with GreyCard active the film-simulation thumbnails render
    /// on the GreyCard engine, not through the Fujify thumbnail adapter.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorStage1bThumbnailTests
    {
        [Fact]
        public void GreyCardThumbnails_RenderDistinctOnGreyCardWithoutFujifyAdapter()
        {
            EnsureAvalonia();
            var grey = new GreyCardSeam();
            var thumb = new CountingThumbSeam();
            var vm = CreateVm(grey, thumb);

            vm.IsFilmBrowserExpanded = true;

            var expected = vm.FilmOptions
                .Where(o => !o.IsSectionHeader && (!o.RequiresOfficialLut || o.IsInstalled))
                .ToList();
            Assert.True(expected.Count >= 2, "expected at least two renderable film profiles");

            var sw = Stopwatch.StartNew();
            PumpUntil(() => expected.All(o => o.ThumbnailPreview != null), TimeSpan.FromSeconds(30));
            sw.Stop();

            Assert.All(expected, o =>
            {
                Assert.NotNull(o.ThumbnailPreview);
                Assert.True(o.ThumbnailPreview!.PixelSize.Width > 0);
                Assert.True(o.ThumbnailPreview.PixelSize.Height > 0);
            });

            Assert.Equal(expected.Count, grey.RenderCalls);
            Assert.Equal(0, thumb.OpenCalls);
            Assert.Equal(0, thumb.RenderCalls);
            Assert.Null(GetField(vm, "_thumbRenderEngine"));

            if (expected.Count >= 2)
            {
                byte[] first = ReadBitmap(expected[0].ThumbnailPreview!);
                byte[] second = ReadBitmap(expected[1].ThumbnailPreview!);
                Assert.False(first.SequenceEqual(second), "film thumbnails must differ per profile");
            }
        }

        [Fact]
        public void GreyCardThumbnails_CancelCleanlyOnImageSwitch()
        {
            EnsureAvalonia();
            var grey = new BlockingGreyCardSeam();
            var thumb = new CountingThumbSeam();
            var vm = CreateVm(grey, thumb);

            vm.IsFilmBrowserExpanded = true;
            PumpUntil(() => grey.Entered, TimeSpan.FromSeconds(10));
            Assert.True(grey.Entered);

            var clear = typeof(PhotoEditorViewModel).GetMethod(
                "ClearFilmThumbnailPreviews", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(clear);
            clear!.Invoke(vm, null);

            PumpUntil(
                () => GetField(vm, "_thumbCts") == null &&
                      vm.FilmOptions.All(o => o.ThumbnailPreview == null),
                TimeSpan.FromSeconds(10));

            Assert.Null(GetField(vm, "_thumbCts"));
            Assert.All(vm.FilmOptions, o => Assert.Null(o.ThumbnailPreview));
            Assert.Equal(0, thumb.OpenCalls);
            Assert.Equal(0, thumb.RenderCalls);
        }

        private static PhotoEditorViewModel CreateVm(
            IRenderEngine grey, IRenderEngine thumb)
        {
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                grey,
                thumb);
            var item = new EditorPhotoItem(Path.Combine(Path.GetTempPath(), "stage1b.nrw"));
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);
            SetField(vm, "_activeDecodedPath", item.FilePath);
            var raw = new DecodedLinearRaw(
                new float[16 * 12 * 3], 16, 12,
                [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f, 1, false);
            SetField(vm, "_activePreviewRaw", raw);
            SetField(vm, "_activeDecodedRaw", raw);
            SetField(vm, "_activeDisplayRaw", raw);
            return vm;
        }

        private static byte[] ReadBitmap(WriteableBitmap bitmap)
        {
            using var fb = bitmap.Lock();
            int rowBytes = fb.Size.Width * 4;
            var bytes = new byte[rowBytes * fb.Size.Height];
            for (int y = 0; y < fb.Size.Height; y++)
            {
                Marshal.Copy(fb.Address + y * fb.RowBytes, bytes, y * rowBytes, rowBytes);
            }
            return bytes;
        }

        private static object? GetField(object target, string name)
        {
            var field = target.GetType().GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(name);
            return field.GetValue(target);
        }

        private static void SetField(object target, string name, object? value)
        {
            var field = target.GetType().GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(name);
            field.SetValue(target, value);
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

        private static ImageMetadata Metadata(int w, int h, bool full) =>
            new(w, h, w, h, full, 1, 0f, 5500f, 0f, false);

        private sealed class GreyCardSeam : IRenderEngine
        {
            private RawEditParameters _edit = new();
            public int OpenCalls { get; private set; }
            public int RenderCalls { get; private set; }

            public RenderEngineKind Kind => RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: true, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default)
            {
                OpenCalls++;
                int edge = options?.MaxEdge ?? 112;
                if (edge <= 0 || edge > 4032) edge = 1600;
                int w = Math.Min(4032, edge);
                int h = Math.Max(1, (int)Math.Round(w * (double)2688 / 4032));
                return Task.FromResult<IOpenImage>(
                    new GreyCardOpenImage(IntPtr.Zero, Metadata(w, h, full: false)));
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
                RenderCalls++;
                int w = request.HasTargetSize ? Math.Max(1, request.TargetWidth) : Math.Max(1, image.Width);
                int h = request.HasTargetSize ? Math.Max(1, request.TargetHeight) : Math.Max(1, image.Height);
                byte marker = (byte)((int)edit.FilmProfile * 37 + (edit.CustomLutId?.Length ?? 0) + 11);
                var bgra = new byte[w * h * 4];
                for (int i = 0; i < bgra.Length; i += 4)
                {
                    bgra[i] = marker;
                    bgra[i + 1] = (byte)(marker + 1);
                    bgra[i + 2] = (byte)(marker + 2);
                    bgra[i + 3] = 255;
                }
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(new PreviewFrame(
                    bgra, w, h, w * 4, 0, 0, w, h, 1.0, hist, null, request.Generation));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((image.Width, image.Height));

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

        private sealed class BlockingGreyCardSeam : IRenderEngine
        {
            private RawEditParameters _edit = new();
            public volatile bool Entered;
            public int OpenCalls { get; private set; }
            public int RenderCalls { get; private set; }

            public RenderEngineKind Kind => RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: true, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default)
            {
                OpenCalls++;
                return Task.FromResult<IOpenImage>(
                    new GreyCardOpenImage(IntPtr.Zero, Metadata(112, 75, full: false)));
            }

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                Task.FromResult(0f);

            public async Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                RenderCalls++;
                Entered = true;
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("unreachable");
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((image.Width, image.Height));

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

        private sealed class CountingThumbSeam : IRenderEngine
        {
            private RawEditParameters _edit = new();
            public int OpenCalls { get; private set; }
            public int RenderCalls { get; private set; }

            public RenderEngineKind Kind => RenderEngineKind.Fujify;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.Fujify,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: true, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default)
            {
                OpenCalls++;
                throw new InvalidOperationException("thumb rail must not open");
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
                RenderCalls++;
                throw new InvalidOperationException("thumb rail must not render");
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((1, 1));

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

        private sealed class NoopMetadataService : IMetadataService
        {
            public string GetCameraMakeAndModel(string filePath) => "Nikon Z6";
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
            public void CleanupTemporaryFiles(
                string dngFilePath, bool useOutputPath, bool createBackup, bool isOriginallyDng) { }
        }

        private sealed class NoopDialogService : IDialogService
        {
            public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true) =>
                Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(
                Window? owner, string title, string message, string? confirmText = null,
                string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(
                Window? owner, string destinationFilePath) =>
                Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(
                Window? owner, string title, bool allowMultiple = true) =>
                Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(
                Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions) =>
                Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title) =>
                Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Window? owner) => Task.CompletedTask;
        }
    }
}