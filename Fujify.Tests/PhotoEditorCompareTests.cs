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
using System.Reflection;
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
    /// S34: the before/after compare on a preview-only engine. A GreyCard
    /// shaped seam records the requests so the compare can be checked
    /// without the native library: the neutral frame must come from the
    /// normal preview/region path, carry ForceNeutralCompare, and leave the
    /// graded state alone.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorCompareTests
    {
        [Fact]
        public async Task CompareOn_DrawsNeutralFrame_CompareOff_DrawsEditedFrame()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());

            vm.IsComparingOriginal = true;
            Assert.True(await seam.WaitForAsync(r => r.ForceNeutralCompare, TimeSpan.FromSeconds(5)),
                "compare on must request a neutral render");
            Assert.True(vm.IsComparingOriginal);

            vm.IsComparingOriginal = false;
            Assert.True(await seam.WaitForAsync(r => !r.ForceNeutralCompare, TimeSpan.FromSeconds(5)),
                "compare off must request the graded render");
            Assert.False(vm.IsComparingOriginal);
        }

        [Fact]
        public async Task CompareOnWhileZoomed_RequestsNeutralRegion()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            vm.SetViewportRoi(0, 0, 16, 16);
            vm.Zoom100Command.Execute(null);

            Assert.True(await seam.WaitForAsync(r => r.HasRoi && !r.ForceNeutralCompare, TimeSpan.FromSeconds(5)),
                "zooming in must request a graded region");

            vm.IsComparingOriginal = true;
            Assert.True(await seam.WaitForAsync(r => r.HasRoi && r.ForceNeutralCompare, TimeSpan.FromSeconds(5)),
                "compare while zoomed must request the neutral region");
            RenderPreviewRequest request = seam.Last(r => r.HasRoi && r.ForceNeutralCompare);
            Assert.True(request.RoiW > 0 && request.RoiH > 0);
        }

        [Fact]
        public async Task CompareDuringSliderDrag_StaysNeutral_ThenOffShowsEdited()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            vm.IsComparingOriginal = true;
            Assert.True(await seam.WaitForAsync(r => r.ForceNeutralCompare, TimeSpan.FromSeconds(5)));
            int neutralBefore = seam.Count(r => r.ForceNeutralCompare);

            SetField(vm, "_isExplicitSliderDrag", true);
            vm.ExposureEv = 0.7f;
            Assert.True(await seam.WaitForAsync(
                    r => r.ForceNeutralCompare && seam.Count(x => x.ForceNeutralCompare) > neutralBefore,
                    TimeSpan.FromSeconds(5)),
                "an edit while comparing must stay on the neutral frame");
            SetField(vm, "_isExplicitSliderDrag", false);

            vm.IsComparingOriginal = false;
            Assert.True(await seam.WaitForAsync(r => !r.ForceNeutralCompare, TimeSpan.FromSeconds(5)),
                "compare off must return the edited frame");
            Assert.False(vm.IsComparingOriginal);
        }

        [Fact]
        public async Task ChangingPhotoWhileComparing_ResetsCompare()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            vm.IsComparingOriginal = true;
            Assert.True(await seam.WaitForAsync(r => r.ForceNeutralCompare, TimeSpan.FromSeconds(5)));

            var second = new EditorPhotoItem(PathWithExtension());
            vm.Photos.Add(second);
            vm.SelectedPhoto = second;

            Assert.False(vm.IsComparingOriginal);
        }

        private static string PathWithExtension() =>
            Path.Combine(Path.GetTempPath(), $"fujify_compare_{Guid.NewGuid():N}.RAF");

        private static PhotoEditorViewModel CreateVm(out RecordingFakeSeam seam, string path)
        {
            seam = new RecordingFakeSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new MetadataService(),
                seam,
                seam);

            var item = new EditorPhotoItem(path);
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);

            var raw = TinyRaw();
            SetField(vm, "_activeFullRaw", raw);
            SetField(vm, "_activeDisplayRaw", raw);
            SetField(vm, "_activePreviewRaw", raw);
            SetField(vm, "_activeDecodedRaw", raw);
            SetField(vm, "_activeDecodedPath", path);
            SetField(vm, "_isFullResolutionPreview", true);
            SetField(vm, "_activeSeamFullImage", new FakeOpenImage());
            SetField(vm, "_activeSeamDisplayImage", new FakeOpenImage());
            return vm;
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            var field = typeof(PhotoEditorViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(name);
            field.SetValue(vm, value);
        }

        private static DecodedLinearRaw TinyRaw() =>
            new(
                new float[64 * 64 * 3],
                64,
                64,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f,
                1,
                false);

        /// <summary>A GreyCard-shaped engine that records preview requests
        /// and returns a flat frame whose pixels name the state.</summary>
        private sealed class RecordingFakeSeam : IRenderEngine
        {
            private readonly object _gate = new();
            private readonly List<RenderPreviewRequest> _requests = new();
            private RawEditParameters _edit = new();

            public RenderEngineKind Kind { get; } = RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true,
                SupportsRoi: true,
                SupportsDraft: true,
                SupportsCompare: true,
                SupportsMaskOverlay: false,
                SupportsScopes: false,
                SupportsExport: false,
                FallbackReason: null,
                SupportsPreview: true);

            public int Count(Func<RenderPreviewRequest, bool> predicate)
            {
                lock (_gate)
                {
                    return _requests.Count(predicate);
                }
            }

            public RenderPreviewRequest Last(Func<RenderPreviewRequest, bool> predicate)
            {
                lock (_gate)
                {
                    return _requests.Last(predicate);
                }
            }

            public Task<bool> WaitForAsync(Func<RenderPreviewRequest, bool> predicate, TimeSpan timeout)
            {
                DateTime deadline = DateTime.UtcNow + timeout;
                lock (_gate)
                {
                    while (true)
                    {
                        if (_requests.Any(predicate)) return Task.FromResult(true);
                        TimeSpan remaining = deadline - DateTime.UtcNow;
                        if (remaining <= TimeSpan.Zero) return Task.FromResult(false);
                        Monitor.Wait(_gate, remaining);
                    }
                }
            }

            public Task<IOpenImage> OpenAsync(string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                Task.FromResult<IOpenImage>(new FakeOpenImage());

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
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
                ct.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    _requests.Add(request);
                    Monitor.PulseAll(_gate);
                }

                int w = request.HasRoi ? Math.Max(1, request.RoiW) : 16;
                int h = request.HasRoi ? Math.Max(1, request.RoiH) : 16;
                byte level = request.ForceNeutralCompare ? (byte)17 : (byte)221;
                byte[] bgra = new byte[w * h * 4];
                Array.Fill(bgra, level);
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(new PreviewFrame(
                    bgra, w, h, w * 4,
                    request.HasRoi ? request.RoiX : 0,
                    request.HasRoi ? request.RoiY : 0,
                    request.HasRoi ? w : 16,
                    request.HasRoi ? h : 16,
                    1.0, hist, null, request.Generation));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image,
                RawEditParameters edit,
                bool useFullResolution,
                bool applyCrop,
                bool applyStraighten,
                CancellationToken ct = default) =>
                Task.FromResult((64, 64));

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
                byte[] bgra,
                int width,
                int height,
                ScopeKind kind,
                int outWidth,
                int outHeight,
                CancellationToken ct = default) =>
                Task.FromResult<ScopeData?>(null);

            public void Cancel() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class FakeOpenImage : IOpenImage
        {
            public int Width => 64;
            public int Height => 64;
            public ImageMetadata Metadata => new(64, 64, 64, 64, false, 0, 0f, 5500f, 0f, false);
            public void Dispose() { }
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