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
using System.IO;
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
    /// S48 Stage 0 Part C: with GreyCard active the open image is a
    /// GreyCardOpenImage. A significant viewport growth used to replace the
    /// preview with a Fujify wrapper, which the GreyCard preview rejects
    /// ("Expected a GreyCard image"). This is that regression: before the
    /// guard the assertion below finds a MemoryOpenImage.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorViewportGreyCardTests
    {
        [Fact]
        public void ViewportGrowthKeepsTheGreyCardOpenImage()
        {
            var vm = CreateVm(out var seam, PathWithExtension());
            vm.SetViewportPhysicalSize(1000, 800);
            vm.SetViewportPhysicalSize(1600, 1200);

            Assert.IsType<GreyCardOpenImage>(GetField(vm, "_activePreviewOpenImage"));
            Assert.IsType<GreyCardOpenImage>(GetField(vm, "_activeFullOpenImage"));
            Assert.IsType<GreyCardOpenImage>(GetField(vm, "_activeSeamDisplayImage"));
        }

        [Fact]
        public void CpuGateReasonsCoverEveryFallbackAndItsStatusText()
        {
            static string? Gate(
                bool greyCard = true, bool compare = false, bool crop = false,
                bool beforeAfter = false, EditorViewportMode mode = EditorViewportMode.Loupe,
                bool maskOverlay = false, bool pointColor = false, bool spots = false,
                bool geometry = true, bool masks = false, bool retouch = false) =>
                PhotoEditorViewModel.CpuGateReason(
                    greyCard, compare, crop, beforeAfter, mode, maskOverlay,
                    pointColor, spots, geometry, masks, retouch);

            Assert.Null(Gate());
            Assert.Equal("GreyCard image required", Gate(greyCard: false));
            Assert.Equal("crop active", Gate(crop: true));
            Assert.Equal("compare original", Gate(compare: true));
            Assert.Equal("before/after view", Gate(beforeAfter: true));
            Assert.Equal("compare view", Gate(mode: EditorViewportMode.Compare));
            Assert.Equal("reference view", Gate(mode: EditorViewportMode.Reference));
            Assert.Equal("survey view", Gate(mode: EditorViewportMode.Survey));
            Assert.Equal("mask overlay", Gate(maskOverlay: true));
            Assert.Equal("point colour preview", Gate(pointColor: true));
            Assert.Equal("spot overlay", Gate(spots: true));
            Assert.Equal("geometry active", Gate(geometry: false));
            Assert.Equal("masks", Gate(masks: true));
            Assert.Equal("retouch or lens blur", Gate(retouch: true));
            Assert.Equal("CPU: crop active", GreyCardViewportHost.CpuStatus(Gate(crop: true)!));
        }

        [Fact]
        public void WholeHostViewMatchesTheCpuPhysicalViewportTarget()
        {
            PhotoEditorViewModel.WholeHostView(
                6000, 4000, 3200, 2000,
                out int width, out int height, out float zoom);
            Assert.Equal(3200, width);
            Assert.Equal(2133, height);
            Assert.Equal(3200f / 6000f, zoom, 5);

            PhotoEditorViewModel.WholeHostView(
                6000, 4000, 0, 0,
                out int fallbackWidth, out int fallbackHeight, out float fallbackZoom);
            Assert.Equal(1600, fallbackWidth);
            Assert.Equal(1067, fallbackHeight);
            Assert.Equal(1600f / 6000f, fallbackZoom, 5);
        }

        private static PhotoEditorViewModel CreateVm(out GreyCardFakeSeam seam, string path)
        {
            seam = new GreyCardFakeSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new MetadataService(),
seam);

            var item = new EditorPhotoItem(path);
            SetField(vm, "_selectedPhoto", item);

            var grey = new GreyCardOpenImage(
                IntPtr.Zero,
                new ImageMetadata(4096, 3072, 512, 384, false, 1, 0f, 5500f, 0f, false));
            SetField(vm, "_activePreviewOpenImage", grey);
            SetField(vm, "_activeFullOpenImage", grey);
            SetField(vm, "_activeSeamDisplayImage", grey);
            SetField(vm, "_activeSeamFullImage", grey);

            var display = TinyRaw(512, 384);
            SetField(vm, "_activeFullRaw", TinyRaw(4096, 3072));
            SetField(vm, "_activeDisplayRaw", display);
            SetField(vm, "_activePreviewRaw", display);
            SetField(vm, "_activeDecodedRaw", display);
            SetField(vm, "_activeDecodedPath", path);
            SetField(vm, "_isFullResolutionPreview", true);
            return vm;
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

        private static string PathWithExtension() =>
            Path.Combine(Path.GetTempPath(), "greycard-viewport-test.arw");

        private static DecodedLinearRaw TinyRaw(int width, int height) =>
            new(
                new float[width * height * 3],
                width,
                height,
                [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f,
                1,
                false);

        private sealed class GreyCardFakeSeam : IRenderEngine
        {
            private RawEditParameters _edit = new();

            public RenderEngineKind Kind { get; } = RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true,
                SupportsRoi: true,
                SupportsDraft: false,
                SupportsCompare: true,
                SupportsMaskOverlay: false,
                SupportsScopes: false,
                SupportsExport: false,
                FallbackReason: null,
                SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                Task.FromResult<IOpenImage>(new GreyCardOpenImage(
                    IntPtr.Zero,
                    new ImageMetadata(4096, 3072, 512, 384, false, 1, 0f, 5500f, 0f, false)));

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr,
                CancellationToken ct = default) => Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image,
                RawEditParameters edit,
                float baseLiftEv,
                float asShotKelvin,
                float asShotTint,
                RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                if (image is not GreyCardOpenImage)
                {
                    throw new ArgumentException("Expected a GreyCard image.", nameof(image));
                }
                var hist = new HistogramData(
                    new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(
                    new PreviewFrame(new byte[64], 4, 4, 16, 0, 0, 4, 4, 1.0, hist));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image,
                RawEditParameters edit,
                bool useFullResolution,
                bool applyCrop,
                bool applyStraighten,
                CancellationToken ct = default) => Task.FromResult((8, 8));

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
                CancellationToken ct = default) => Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra,
                int width,
                int height,
                ScopeKind kind,
                int outWidth,
                int outHeight,
                CancellationToken ct = default) => Task.FromResult<ScopeData?>(null);

            public void Cancel() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class NoopDialogService : IDialogService
        {
            public Task ShowMessageAsync(
                Window? owner, string title, string message, bool isSuccess = true) =>
                Task.CompletedTask;

            public Task<bool> ShowConfirmationAsync(
                Window? owner, string title, string message,
                string? confirmText = null, string? cancelText = null) =>
                Task.FromResult(false);

            public Task<FileConflictResolution> PromptFileConflictAsync(
                Window? owner, string destinationFilePath) =>
                Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));

            public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(
                Window? owner, string title, bool allowMultiple = true) =>
                Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

            public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(
                Window? owner, string title,
                IReadOnlyCollection<string>? supportedExtensions) =>
                Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

            public Task<string?> ShowFolderBrowserDialogAsync(
                Window? owner, string title) => Task.FromResult<string?>(null);

            public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;

            public Task ShowAboutDialogAsync(Window? owner) => Task.CompletedTask;
        }
    }
}
