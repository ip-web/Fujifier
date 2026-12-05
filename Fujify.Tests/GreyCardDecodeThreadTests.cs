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
using Avalonia.Controls;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The GreyCard engine is a preview-only seam: the view model keeps its
    /// open image but takes linear pixels from the Fujify proxy. The decode
    /// continuation must stay on the UI thread, or the bound lens collection
    /// throws Avalonia's "The calling thread cannot access this object"
    /// error. This test runs the decode on a single-threaded context and
    /// guards the bound collection at the owner thread.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardDecodeThreadTests
    {
        private const string AvaloniaCrossThreadMessage =
            "The calling thread cannot access this object because a different thread owns it.";

        [Fact]
        public async Task GreyCardPreviewOpen_UpdatesBoundCollectionOnUiThread()
        {
            string path = PathWithSupportedExtension();
            var violations = new List<int>();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = new SingleThreadedContext();

            var primary = new FakeSeam(
                RenderEngineKind.GreyCard,
                () => Task.FromResult<IOpenImage>(new FakeOpenImage()));
            var proxyDecode = new FakeSeam(
                RenderEngineKind.Fujify,
                () => Task.Run<IOpenImage>(() => new FujifyOpenImage(
                    TinyDecodedRaw(), TinyDecodedRaw(), false, TinyMetadata(), sourcePath: null)));

            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new FakeMetadataService(),
                primary,
                proxyDecode);

            var uiThread = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(context);
                context.Run();
            })
            {
                IsBackground = true,
                Name = "GreyCardDecodeUI"
            };
            uiThread.Start();

            try
            {
                context.Post(_ =>
                {
                    int owner = Environment.CurrentManagedThreadId;

                    // The UI-bound collection listener: touching the bound
                    // lens list from another thread is exactly what Avalonia
                    // rejects.
                    vm.FilteredLensProfiles.CollectionChanged += (_, _) =>
                    {
                        if (Environment.CurrentManagedThreadId != owner)
                        {
                            violations.Add(Environment.CurrentManagedThreadId);
                            throw new InvalidOperationException(AvaloniaCrossThreadMessage);
                        }
                    };
                    vm.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(PhotoEditorViewModel.IsDecoding) && !vm.IsDecoding)
                        {
                            done.TrySetResult();
                        }
                    };

                    // Stage 2 uses Dispatcher.UIThread.InvokeAsync, which no
                    // headless test pumps; the preview stage is what carries
                    // the GreyCard proxy continuation.
                    vm.IsFullResolutionPreview = false;
                    var item = new EditorPhotoItem(path);
                    vm.Photos.Add(item);
                    vm.SelectedPhoto = item;
                }, null);

                await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
            finally
            {
                context.Post(_ => context.Complete(), null);
                uiThread.Join(TimeSpan.FromSeconds(10));
            }

            Assert.Empty(violations);
            Assert.DoesNotContain("Decode error", vm.StatusMessage, StringComparison.Ordinal);
        }

        private static string PathWithSupportedExtension() =>
            Path.Combine(Path.GetTempPath(), $"fujify_greycard_decode_{Guid.NewGuid():N}.RAF");

        private static ImageMetadata TinyMetadata() =>
            new(2, 2, 2, 2, false, 0, 0f, 5500f, 0f, false);

        private static DecodedLinearRaw TinyDecodedRaw() =>
            new(
                new float[2 * 2 * 3],
                2,
                2,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f,
                0,
                false);

        /// <summary>A message-loop context: callbacks run on one owner thread.</summary>
        private sealed class SingleThreadedContext : SynchronizationContext
        {
            private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

            public override void Post(SendOrPostCallback d, object? state)
            {
                try { _queue.Add((d, state)); } catch (InvalidOperationException) { }
            }

            public void Run()
            {
                foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                {
                    callback(state);
                }
            }

            public void Complete() => _queue.CompleteAdding();
        }

        private sealed class FakeOpenImage : IOpenImage
        {
            public int Width => 2;
            public int Height => 2;
            public ImageMetadata Metadata { get; } = TinyMetadata();
            public void Dispose() { }
        }

        /// <summary>Preview-only seam: opens a non-Fujify image so the view
        /// model takes the Fujify proxy branch.</summary>
        private sealed class FakeSeam : IRenderEngine
        {
            private readonly Func<Task<IOpenImage>> _open;
            private RawEditParameters _edit = new();

            public FakeSeam(RenderEngineKind kind, Func<Task<IOpenImage>> open)
            {
                Kind = kind;
                _open = open;
            }

            public RenderEngineKind Kind { get; }

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true,
                SupportsRoi: false,
                SupportsDraft: false,
                SupportsCompare: false,
                SupportsMaskOverlay: false,
                SupportsScopes: false,
                SupportsExport: false,
                FallbackReason: null,
                SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                _open();

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image,
                RawEditParameters edit,
                float baseLiftEv,
                float asShotKelvin,
                float asShotTint,
                RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                int[] bins = new int[256];
                return Task.FromResult(new PreviewFrame(
                    new byte[4], 1, 1, 4, 0, 0, 1, 1, 1.0,
                    new HistogramData(bins, bins, bins, bins)));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image,
                RawEditParameters edit,
                bool useFullResolution,
                bool applyCrop,
                bool applyStraighten,
                CancellationToken ct = default) =>
                Task.FromResult((2, 2));

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image,
                RawEditParameters edit,
                float baseLiftEv,
                float asShotKelvin,
                float asShotTint,
                RenderPreviewRequest request,
                CancellationToken ct = default) =>
                Task.FromResult<LinearPreviewFrame?>(null);

            public Task ExportAsync(
                string rawPath,
                string outputPath,
                RawEditParameters edit,
                PhotoExportSettings settings,
                int fujiDevelopmentDr = 100,
                float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null,
                CancellationToken ct = default) =>
                Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight,
                CancellationToken ct = default) =>
                Task.FromResult<ScopeData?>(null);

            public void Cancel() { }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class FakeMetadataService : IMetadataService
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
            public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true) =>
                Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) =>
                Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(Window? owner, string destinationFilePath) =>
                Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(Window? owner, string title, bool allowMultiple = true) =>
                Task.FromResult<IReadOnlyList<string>>([]);
            public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions) =>
                Task.FromResult<IReadOnlyList<string>>([]);
            public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title) =>
                Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Window? owner) => Task.CompletedTask;
        }
    }
}