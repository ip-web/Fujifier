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
using System.ComponentModel;
using System.Reflection;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Batch N13 editor view-model state: undo coalescing, selection,
    /// notifications, export extension and mask state. These tests drive the
    /// public view-model surface without a real RAW decode.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorVmStateTests
    {
        private static PhotoEditorViewModel NewVm(string tempDir, IDialogService? dialog = null)
        {
            return new PhotoEditorViewModel(
                dialog ?? new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                catalogService: new PhotoCatalogService(
                    Path.Combine(tempDir, "editor-catalog.json"), persistToDisk: false));
        }

        private static string WriteEmptyFile(string tempDir, string name)
        {
            string path = Path.Combine(tempDir, name);
            File.WriteAllBytes(path, Array.Empty<byte>());
            return path;
        }

        private static void SelectWithoutDecode(PhotoEditorViewModel vm, EditorPhotoItem item)
        {
            vm.Photos.Add(item);
            typeof(PhotoEditorViewModel)
                .GetField("_selectedPhoto", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(vm, item);
        }

        [Fact]
        public void SwitchingPhotos_ResetsUndoCoalescingState_ForTheNewPhoto()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_undo_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string rawA = WriteEmptyFile(tempDir, "a.NEF");
                string rawB = WriteEmptyFile(tempDir, "b.NEF");
                var vm = NewVm(tempDir);
                vm.OpenPaths(new[] { rawA, rawB }, selectFirst: true);
                var photoA = vm.SelectedPhoto!;
                Assert.NotSame(photoA, vm.Photos[1]);

                // A same-named edit on A arms the 600 ms coalescing window.
                vm.ExposureEv = 1f;
                Assert.Single(photoA.UndoHistory);

                var photoB = vm.Photos[1];
                // A stale redo entry must be dropped by B's first edit.
                photoB.RedoHistory.Push(photoB.EditParameters.Clone());
                vm.SelectedPhoto = photoB;
                Assert.Same(photoB, vm.SelectedPhoto);

                // This is the same group key inside the previous photo's
                // window: B must still get its own pre-edit snapshot.
                vm.ExposureEv = 0.5f;
                Assert.Single(photoB.UndoHistory);
                Assert.Empty(photoB.RedoHistory);
                Assert.Equal(1f, photoA.EditParameters.ExposureEv, 3);
                Assert.Equal(0.5f, photoB.EditParameters.ExposureEv, 3);

                vm.UndoCommand.Execute(null);
                Assert.Equal(0f, photoB.EditParameters.ExposureEv, 3);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void SelectingAndDeselectingPhoto_RaisesMobileFloatingHistogram()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_hist_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                vm.IsMobileLayout = true;
                vm.IsMobileHistogramVisible = true;
                Assert.False(vm.ShowMobileFloatingHistogram);

                bool raised = false;
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PhotoEditorViewModel.ShowMobileFloatingHistogram))
                    {
                        raised = true;
                    }
                };

                var item = new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF"));
                vm.Photos.Add(item);
                vm.SelectedPhoto = item;
                Assert.True(raised);
                Assert.True(vm.ShowMobileFloatingHistogram);

                raised = false;
                vm.SelectedPhoto = null;
                Assert.True(raised);
                Assert.False(vm.ShowMobileFloatingHistogram);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RecipesSectionToggle_RefreshesFoldAllState_AndExpandAllReopensIt()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_sections_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                vm.ToggleFoldAllSectionsCommand.Execute(null);
                Assert.False(vm.HasAnySectionExpanded);
                Assert.Equal("Expand", vm.FoldAllButtonLabel);

                var changed = new System.Collections.Generic.List<string>();
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(PhotoEditorViewModel.HasAnySectionExpanded)
                        or nameof(PhotoEditorViewModel.FoldAllButtonLabel))
                    {
                        changed.Add(e.PropertyName);
                    }
                };

                vm.ToggleRecipesSectionCommand.Execute(null);
                Assert.True(vm.IsRecipesSectionExpanded);
                Assert.True(vm.HasAnySectionExpanded);
                Assert.Equal("Fold All", vm.FoldAllButtonLabel);
                Assert.Contains(nameof(PhotoEditorViewModel.HasAnySectionExpanded), changed);
                Assert.Contains(nameof(PhotoEditorViewModel.FoldAllButtonLabel), changed);

                vm.ToggleRecipesSectionCommand.Execute(null);
                Assert.False(vm.HasAnySectionExpanded);
                Assert.Equal("Expand", vm.FoldAllButtonLabel);

                // Fold All -> Expand must reopen the recipes section too.
                vm.ToggleFoldAllSectionsCommand.Execute(null);
                Assert.True(vm.IsRecipesSectionExpanded);
                Assert.True(vm.HasAnySectionExpanded);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void CaptureSharpenAutoSwitches_RaiseTheRowsTheyReveal()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_capture_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                SelectWithoutDecode(vm, new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF")));
                Assert.False(vm.ShowGreyCardCaptureSharpenRadius);
                Assert.False(vm.ShowGreyCardCaptureSharpenThreshold);

                var changed = new System.Collections.Generic.List<string>();
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != null) changed.Add(e.PropertyName);
                };

                vm.GreyCardCaptureSharpenAutoRadius = false;
                Assert.True(vm.ShowGreyCardCaptureSharpenRadius);
                Assert.Contains(nameof(PhotoEditorViewModel.ShowGreyCardCaptureSharpenRadius), changed);

                vm.GreyCardCaptureSharpenAutoThreshold = false;
                Assert.True(vm.ShowGreyCardCaptureSharpenThreshold);
                Assert.Contains(nameof(PhotoEditorViewModel.ShowGreyCardCaptureSharpenThreshold), changed);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Theory]
        [InlineData(PhotoExportFormat.Tiff, ".tif", "tif")]
        [InlineData(PhotoExportFormat.Heic, ".heic", "heic")]
        [InlineData(PhotoExportFormat.Dng, ".dng", "dng")]
        [InlineData(PhotoExportFormat.Png, ".png", "png")]
        [InlineData(PhotoExportFormat.Jpeg, ".jpg", "jpg")]
        public async Task ExportCurrent_UsesTheExportFormatsExtensionAndDialogFilter(
            PhotoExportFormat format, string expectedExtension, string expectedFilter)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_export_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var dialog = new SaveDialogRecorder();
                var vm = NewVm(tempDir, dialog);
                SelectWithoutDecode(vm, new EditorPhotoItem(WriteEmptyFile(tempDir, "shot.NEF")));
                vm.ExportFormat = format;

                await ((IAsyncRelayCommand)vm.ExportCurrentCommand).ExecuteAsync(null);

                Assert.NotNull(dialog.SuggestedFileName);
                Assert.EndsWith(expectedExtension, dialog.SuggestedFileName, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(expectedFilter, dialog.Extension);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void FujiSharpnessAndNoiseReductionSteps_StayInTheParametersRange()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_steps_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                SelectWithoutDecode(vm, new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF")));

                vm.FujiSharpnessStep = -2;
                Assert.Equal(0, vm.FujiSharpnessStep);
                Assert.Equal(0f, vm.Sharpness);
                vm.FujiSharpnessStep = 9;
                Assert.Equal(4, vm.FujiSharpnessStep);
                Assert.Equal(80f, vm.Sharpness);

                vm.FujiNoiseReductionStep = -1;
                Assert.Equal(0, vm.FujiNoiseReductionStep);
                Assert.Equal(0f, vm.NoiseReduction);
                vm.FujiNoiseReductionStep = 9;
                Assert.Equal(4, vm.FujiNoiseReductionStep);
                Assert.Equal(80f, vm.NoiseReduction);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void DeletingTheLastMask_ClearsComponentsAndSelection()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_mask_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                SelectWithoutDecode(vm, new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF")));
                vm.CreateMaskWithComponent(MaskComponentType.RadialGradient, MaskBooleanOp.Add, initializeDefaults: true);
                Assert.Single(vm.Masks);
                Assert.Single(vm.ActiveMaskComponents);
                Assert.NotNull(vm.SelectedMaskComponent);
                Assert.True(vm.HasSelectedMask);

                int invalidations = 0;
                bool hasSelectedMaskRaised = false;
                vm.MaskOverlayInvalidated += () => invalidations++;
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PhotoEditorViewModel.HasSelectedMask)) hasSelectedMaskRaised = true;
                };

                vm.DeleteMaskCommand.Execute(null);

                Assert.Empty(vm.Masks);
                Assert.Empty(vm.ActiveMaskComponents);
                Assert.Null(vm.SelectedMaskComponent);
                Assert.Null(vm.SelectedMask);
                Assert.False(vm.HasSelectedMask);
                Assert.True(hasSelectedMaskRaised);
                Assert.True(invalidations > 0);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void MaskOverlayScale_FollowsTheStraightenFrameFit()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_scale_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                var item = new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF"));
                SelectWithoutDecode(vm, item);
                typeof(PhotoEditorViewModel).GetField("_referencePixelWidth", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, 4000);
                typeof(PhotoEditorViewModel).GetField("_referencePixelHeight", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, 3000);

                vm.StraightenAngleDeg = 18f;
                float aspect = 4000f / 3000f;
                var frame = SpotCoordinateMapper.Frame(item.EditParameters, aspect);
                var (sx, sy) = vm.GetMaskUncropDisplayScale();
                Assert.Equal(aspect / frame.Width, sx, 5);
                Assert.Equal(1.0 / frame.Height, sy, 5);
                Assert.True(sx > 1.02 && sy > 1.02,
                    $"a straightened frame must shrink the overlay radius (got {sx:F3}, {sy:F3})");

                // A pure crop still maps to the reciprocal crop fraction.
                vm.StraightenAngleDeg = 0f;
                item.EditParameters.CropLeft = 0.1f;
                item.EditParameters.CropTop = 0.1f;
                item.EditParameters.CropWidth = 0.5f;
                item.EditParameters.CropHeight = 0.5f;
                (sx, sy) = vm.GetMaskUncropDisplayScale();
                Assert.Equal(2.0, sx, 3);
                Assert.Equal(2.0, sy, 3);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ExceptionDuringUndo_DoesNotLeaveRenderSuppressionStuck()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_suppress_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                SelectWithoutDecode(vm, new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF")));
                vm.ExposureEv = 1f;
                var photo = vm.SelectedPhoto!;
                Assert.Single(photo.UndoHistory);

                // A bound view throwing while the undo batch raises its
                // bindings simulates any exception in the suppressed scope.
                void ThrowOnExposure(object? sender, PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(PhotoEditorViewModel.ExposureEv))
                    {
                        throw new InvalidOperationException("view binding failed");
                    }
                }

                vm.PropertyChanged += ThrowOnExposure;
                try
                {
                    Assert.Throws<InvalidOperationException>(() => vm.UndoCommand.Execute(null));
                }
                finally
                {
                    vm.PropertyChanged -= ThrowOnExposure;
                }

                bool suppressed = (bool)typeof(PhotoEditorViewModel)
                    .GetField("_suppressRender", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(vm)!;
                Assert.False(suppressed);

                // The next edit must record its snapshot and clear the redo
                // stack instead of silently doing neither.
                vm.ExposureEv = 2f;
                Assert.Single(photo.UndoHistory);
                Assert.Empty(photo.RedoHistory);
                Assert.False(vm.CanRedo);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private sealed class SaveDialogRecorder : IDialogService
        {
            private readonly NoopDialogService _inner = new();
            public string? SuggestedFileName { get; private set; }
            public string? Extension { get; private set; }

            public Task<string?> ShowSaveImageDialogAsync(
                Avalonia.Controls.Window? owner, string title, string suggestedFileName,
                string? initialDirectory, string extension)
            {
                SuggestedFileName = suggestedFileName;
                Extension = extension;
                return Task.FromResult<string?>(null);
            }

            public Task ShowMessageAsync(Avalonia.Controls.Window? owner, string title, string message, bool isSuccess = true) =>
                _inner.ShowMessageAsync(owner, title, message, isSuccess);
            public Task<bool> ShowConfirmationAsync(Avalonia.Controls.Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) =>
                _inner.ShowConfirmationAsync(owner, title, message, confirmText, cancelText);
            public Task<FileConflictResolution> PromptFileConflictAsync(Avalonia.Controls.Window? owner, string filePath) =>
                _inner.PromptFileConflictAsync(owner, filePath);
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenFileDialogAsync(Avalonia.Controls.Window? owner, string title, bool allowMultiple = true) =>
                _inner.ShowOpenFileDialogAsync(owner, title, allowMultiple);
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Avalonia.Controls.Window? owner, string title, System.Collections.Generic.IReadOnlyCollection<string>? supportedExtensions) =>
                _inner.ShowOpenFolderFilesDialogAsync(owner, title, supportedExtensions);
            public Task<string?> ShowFolderBrowserDialogAsync(Avalonia.Controls.Window? owner, string title) =>
                _inner.ShowFolderBrowserDialogAsync(owner, title);
            public Task ShowPreferencesDialogAsync(Avalonia.Controls.Window? owner) => _inner.ShowPreferencesDialogAsync(owner);
            public Task ShowAboutDialogAsync(Avalonia.Controls.Window? owner) => _inner.ShowAboutDialogAsync(owner);
            public Task<string?> ShowOpenArchiveDialogAsync(Avalonia.Controls.Window? owner, string title) =>
                _inner.ShowOpenArchiveDialogAsync(owner, title);
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenCustomLutFilesDialogAsync(Avalonia.Controls.Window? owner, string title) =>
                _inner.ShowOpenCustomLutFilesDialogAsync(owner, title);
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenPresetFilesDialogAsync(Avalonia.Controls.Window? owner, string title) =>
                _inner.ShowOpenPresetFilesDialogAsync(owner, title);
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenLcpFilesDialogAsync(Avalonia.Controls.Window? owner, string title) =>
                _inner.ShowOpenLcpFilesDialogAsync(owner, title);
        }
    }
}
