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
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S42: superseded retouch renders. The native preview ignores the
    /// managed cancellation token, so the editor must not hand the engine
    /// a queue of stale full develops: one render in flight, then only
    /// the latest edit state.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorRetouchRenderQueueTests
    {
        private readonly ITestOutputHelper _output;

        public PhotoEditorRetouchRenderQueueTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public void FiveQuickSpotEdits_ReachTheEngineTwiceAtMost()
        {
            var seam = new GatedEngine();
            PhotoEditorViewModel vm = CreateVm(seam);
            var prior = new WriteableBitmap(
                new PixelSize(4, 4), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
            SetField(vm, "_previewBitmap", prior);

            var tasks = new List<Task>();
            for (int i = 1; i <= 5; i++)
            {
                vm.SelectedPhoto!.EditParameters.Spots.Add(new SpotAdjustment
                {
                    Mode = SpotMode.Heal,
                    Size = 0.02f,
                    Feather = 35f,
                    Opacity = 100f,
                    Points = [new MaskStrokePoint(0.2f + i * 0.1f, 0.3f)]
                });
                SetField(vm, "_renderGeneration", (long)i);
                tasks.Add(InvokeRenderAsync(vm, i));
                // The synchronous part of the call has reached the engine
                // (or the single-flight gate) before it returns its task.
                Assert.Equal(i == 1 ? 1 : 1, seam.MaxConcurrencySeen);
            }

            PumpUntil(() => vm.IsRetouchRefining, TimeSpan.FromSeconds(2));
            Assert.True(vm.IsRetouchRefining, "the editor must say it is refining");
            Assert.Same(prior, vm.PreviewBitmap);
            _output.WriteLine("entries after five quick edits: {0}, max concurrency {1}, refining {2}, preview kept {3}",
                seam.Entries, seam.MaxConcurrencySeen, vm.IsRetouchRefining,
                ReferenceEquals(vm.PreviewBitmap, prior));
            Assert.Equal(1, seam.MaxConcurrencySeen);
            Assert.Equal(1, seam.Entries);
            Assert.Equal(1, seam.WaitingGates);

            seam.ReleaseNext();
            PumpUntil(() => seam.Entries >= 2, TimeSpan.FromSeconds(10));
            Assert.Equal(1, seam.MaxConcurrencySeen);
            Assert.Equal(2, seam.Entries);
            seam.ReleaseNext();
            PumpUntil(() => tasks.TrueForAll(t => t.IsCompleted) && !vm.IsRetouchRefining,
                TimeSpan.FromSeconds(10));
            Assert.True(tasks.TrueForAll(t => t.IsCompleted), "all superseded renders must complete");
            Assert.False(vm.IsRetouchRefining, "the refining indicator must clear");
            Assert.NotNull(vm.PreviewBitmap);
        }

        private static bool _avaloniaReady;

        private static void EnsureAvalonia()
        {
            if (_avaloniaReady) return;
            _avaloniaReady = true;
            try { Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting(); } catch { }
        }

        private static PhotoEditorViewModel CreateVm(GatedEngine seam)
        {
            EnsureAvalonia();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                seam,
                seam);
            string path = Path.Combine(Path.GetTempPath(), $"fujify_queue_{Guid.NewGuid():N}.RAF");
            var item = new EditorPhotoItem(path);
            item.EditParameters.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = 0.02f,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(0.2f, 0.3f)]
            });
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);
            SetField(vm, "_activeDecodedPath", path);
            var fake = new DecodedLinearRaw(
                new float[1], 300, 200,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);
            SetField(vm, "_activeFullRaw", fake);
            SetField(vm, "_activeDisplayRaw", fake);
            SetField(vm, "_activePreviewRaw", fake);
            SetField(vm, "_activeDecodedRaw", fake);
            SetField(vm, "_isFullResolutionPreview", true);
            SetField(vm, "_activeSeamFullImage", new FakeOpenImage());
            SetField(vm, "_activeSeamDisplayImage", new FakeOpenImage());
            SetField(vm, "_referencePixelWidth", 300);
            SetField(vm, "_referencePixelHeight", 200);
            return vm;
        }

        private static Task InvokeRenderAsync(PhotoEditorViewModel vm, long gen)
        {
            var method = typeof(PhotoEditorViewModel).GetMethod(
                "RenderActivePreviewAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException("RenderActivePreviewAsync");
            return (Task)method.Invoke(vm, new object?[] { gen, false, false })!;
        }

        private static void PumpUntil(Func<bool> condition, TimeSpan timeout)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && sw.Elapsed < timeout)
            {
                try { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); } catch { }
                Thread.Yield();
            }
            try { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); } catch { }
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            var field = typeof(PhotoEditorViewModel).GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(name);
            field.SetValue(vm, value);
        }

        private sealed class GatedEngine : IRenderEngine
        {
            private readonly object _gate = new();
            private readonly Queue<TaskCompletionSource<PreviewFrame>> _gates = new();
            private readonly SemaphoreSlim _entries = new(0);
            private int _entriesCount;
            private int _concurrent;
            private int _maxConcurrent;
            private RawEditParameters _edit = new();

            public int Entries => Volatile.Read(ref _entriesCount);
            public int MaxConcurrencySeen => Volatile.Read(ref _maxConcurrent);
            public int WaitingGates { get { lock (_gate) { return _gates.Count; } } }

            public RenderEngineKind Kind => RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: false, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true)
            {
                Controls = GreyCardEditControls.Controls
            };

            public async Task WaitForEntriesAsync(int count, TimeSpan timeout)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (Entries < count && sw.Elapsed < timeout)
                {
                    await _entries.WaitAsync(TimeSpan.FromMilliseconds(200));
                }
            }

            public void ReleaseNext()
            {
                TaskCompletionSource<PreviewFrame> gate;
                lock (_gate)
                {
                    gate = _gates.Dequeue();
                }
                gate.TrySetResult(Frame());
                Interlocked.Decrement(ref _concurrent);
            }

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                Task.FromResult<IOpenImage>(new FakeOpenImage());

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
                // The native preview has no cancellation checks; ignore ct
                // like the real engine and hold the call until the test
                // releases it.
                _ = ct;
                var gate = new TaskCompletionSource<PreviewFrame>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate)
                {
                    _gates.Enqueue(gate);
                }
                Interlocked.Increment(ref _entriesCount);
                int now = Interlocked.Increment(ref _concurrent);
                int max;
                while (now > (max = Volatile.Read(ref _maxConcurrent)))
                {
                    Interlocked.CompareExchange(ref _maxConcurrent, now, max);
                }
                _entries.Release();
                return gate.Task;
            }

            private static PreviewFrame Frame()
            {
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return new PreviewFrame(new byte[8 * 8 * 4], 8, 8, 32, 0, 0, 8, 8, 1.0, hist);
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
            public ImageMetadata Metadata { get; } = new(300, 200, 300, 200, true, 0, 0f, 5500f, 0f, false);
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