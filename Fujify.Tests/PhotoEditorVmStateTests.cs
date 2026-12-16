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
using System.Reflection;
using System.IO;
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
        private static PhotoEditorViewModel NewVm(string tempDir)
        {
            return new PhotoEditorViewModel(
                new NoopDialogService(),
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
                Assert.Equal(1, photoA.UndoHistory.Count);

                var photoB = vm.Photos[1];
                // A stale redo entry must be dropped by B's first edit.
                photoB.RedoHistory.Push(photoB.EditParameters.Clone());
                vm.SelectedPhoto = photoB;
                Assert.Same(photoB, vm.SelectedPhoto);

                // This is the same group key inside the previous photo's
                // window: B must still get its own pre-edit snapshot.
                vm.ExposureEv = 0.5f;
                Assert.Equal(1, photoB.UndoHistory.Count);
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
    }
}
