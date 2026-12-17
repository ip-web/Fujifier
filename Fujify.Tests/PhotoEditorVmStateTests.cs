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
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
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
        static PhotoEditorVmStateTests()
        {
            // WriteableBitmap needs Avalonia's platform render interface.
            // Initialise it once, on the first thread that reaches this
            // class, before any other test can initialise the dispatcher
            // from a pool thread.
            if (Avalonia.Application.Current == null)
            {
                Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting();
            }
        }

        private static PhotoEditorViewModel NewVm(
            string tempDir, IDialogService? dialog = null, IRenderEngine? seam = null)
        {
            if (seam != null)
            {
                return new PhotoEditorViewModel(
                    dialog ?? new NoopDialogService(),
                    new ThumbnailService(),
                    new NoopMetadataService(),
                    seam,
                    catalogService: new PhotoCatalogService(
                        Path.Combine(tempDir, "editor-catalog.json"), persistToDisk: false));
            }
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

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            typeof(PhotoEditorViewModel)
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(vm, value);
        }

        private static object? Invoke(PhotoEditorViewModel vm, string name)
        {
            var method = typeof(PhotoEditorViewModel).GetMethod(
                name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(name);
            return method.Invoke(vm, null);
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

        private static int FirstPixel(WriteableBitmap bitmap)
        {
            using var fb = bitmap.Lock();
            return Marshal.ReadByte(fb.Address, 0);
        }

        private static void EnsureAvalonia()
        {
            if (Avalonia.Application.Current == null)
            {
                Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting();
            }
            // The test awaits tasks without pumping the dispatcher.
            SynchronizationContext.SetSynchronizationContext(null);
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

        [Fact]
        public void BuildExportSettings_UltraHdrForcesFullResolutionSrgbWithoutLosingUserChoices()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_exporthdr_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                vm.ExportFormat = PhotoExportFormat.Jpeg;
                vm.ExportLongEdge = 2048;
                vm.SelectedExportColorSpace = ExportColorSpace.DisplayP3;
                vm.ExportUltraHdr = true;

                // Ultra HDR is full-resolution sRGB only: the settings handed to
                // the engine must satisfy that even though the controls are hidden.
                var hdr = (PhotoExportSettings)Invoke(vm, "BuildExportSettings")!;
                Assert.True(hdr.UltraHdr);
                Assert.Equal(0, hdr.LongEdge);
                Assert.Equal(ExportColorSpace.Srgb, hdr.ColorSpace);
                // The user's preserved choices survive for after Ultra HDR.
                Assert.Equal(2048, vm.ExportLongEdge);
                Assert.Equal(ExportColorSpace.DisplayP3, vm.SelectedExportColorSpace);

                vm.ExportUltraHdr = false;
                var plain = (PhotoExportSettings)Invoke(vm, "BuildExportSettings")!;
                Assert.False(plain.UltraHdr);
                Assert.Equal(2048, plain.LongEdge);
                Assert.Equal(ExportColorSpace.DisplayP3, plain.ColorSpace);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ExportUltraHdr_IsGatedByFormatAndKeepsSizeAndColorSpace()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_hdr_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                vm.ExportFormat = PhotoExportFormat.Jpeg;
                vm.ExportLongEdge = 2048;
                vm.SelectedExportColorSpace = ExportColorSpace.DisplayP3;

                // Enabling Ultra HDR no longer discards the user's size/color choices.
                vm.ExportUltraHdr = true;
                Assert.True(vm.ExportUltraHdr);
                Assert.True(vm.CanExportUltraHdr);
                Assert.True(vm.IsUltraHdrEffective);
                Assert.Equal(2048, vm.ExportLongEdge);
                Assert.Equal(ExportColorSpace.DisplayP3, vm.SelectedExportColorSpace);

                // TIFF cannot carry the gainmap: the option turns off, settings stay.
                vm.ExportFormat = PhotoExportFormat.Tiff;
                Assert.False(vm.ExportUltraHdr);
                Assert.False(vm.CanExportUltraHdr);
                Assert.False(vm.IsUltraHdrEffective);
                Assert.Equal(2048, vm.ExportLongEdge);
                Assert.Equal(ExportColorSpace.DisplayP3, vm.SelectedExportColorSpace);

                // It cannot be turned back on until a JPEG format is selected.
                vm.ExportUltraHdr = true;
                Assert.False(vm.ExportUltraHdr);

                vm.ExportFormat = PhotoExportFormat.Jpeg;
                Assert.False(vm.ExportUltraHdr); // switching back does not silently re-enable it
                Assert.True(vm.CanExportUltraHdr);
                Assert.Equal(2048, vm.ExportLongEdge);
                Assert.Equal(ExportColorSpace.DisplayP3, vm.SelectedExportColorSpace);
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

                int sharpnessChanges = 0;
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PhotoEditorViewModel.FujiSharpnessStep)) sharpnessChanges++;
                };

                // Negative steps are unsupported: the value clamps to 0 and the
                // bound control must be told so it snaps back instead of showing -2.
                vm.FujiSharpnessStep = -2;
                Assert.Equal(0, vm.FujiSharpnessStep);
                Assert.Equal(0f, vm.Sharpness);
                Assert.Equal(1, sharpnessChanges);
                vm.FujiSharpnessStep = 9;
                Assert.Equal(4, vm.FujiSharpnessStep);
                Assert.Equal(80f, vm.Sharpness);
                Assert.Equal(2, sharpnessChanges);
                vm.FujiSharpnessStep = 9; // already clamped at 4: still re-raises the clamped value
                Assert.Equal(4, vm.FujiSharpnessStep);
                Assert.Equal(3, sharpnessChanges);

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
        public void FullResolutionPreviewToggleOff_SwitchesDisplayRawReferenceAndDimensions()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_fullres_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                SelectWithoutDecode(vm, new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF")));

                var preview = TinyRaw(); // 64x64
                var full = new DecodedLinearRaw(
                    new float[128 * 96 * 3], 128, 96,
                    new[] { 1f, 1f, 1f, 1f },
                    new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                    0f, 1, false);
                SetField(vm, "_activePreviewRaw", preview);
                SetField(vm, "_activeDisplayRaw", full);
                SetField(vm, "_activeFullRaw", full);
                SetField(vm, "_activeDecodedRaw", full);
                SetField(vm, "_referencePixelWidth", 128);
                SetField(vm, "_referencePixelHeight", 96);
                SetField(vm, "_imageDimensionsText", "128×96 px");
                SetField(vm, "_roiPreviewBitmap", new WriteableBitmap(
                    new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque));
                using var roiCts = new CancellationTokenSource();
                SetField(vm, "_zoomRoiRefreshCts", roiCts);

                // The full-resolution upgrade landed, then the user turns it off:
                // the display source, reference canvas and dimensions become the proxy.
                vm.IsFullResolutionPreview = false;
                Assert.Same(preview, InvokeGetEffectiveDisplayRaw(vm));
                Assert.Equal(64, vm.ReferencePixelWidth);
                Assert.Equal(64, vm.ReferencePixelHeight);
                Assert.Contains("(Proxy)", vm.ImageDimensionsText);
                Assert.Null(vm.RoiPreviewBitmap);
                // The queued full-resolution region refresh is cancelled, not just
                // its bitmap cleared, so it cannot reappear after the toggle.
                Assert.True(roiCts.IsCancellationRequested);

                vm.IsFullResolutionPreview = true;
                Assert.Same(full, InvokeGetEffectiveDisplayRaw(vm));
                Assert.Equal(128, vm.ReferencePixelWidth);
                Assert.Equal(96, vm.ReferencePixelHeight);
                Assert.Equal("128×96 px", vm.ImageDimensionsText);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static object? InvokeGetEffectiveDisplayRaw(PhotoEditorViewModel vm)
        {
            var method = typeof(PhotoEditorViewModel).GetMethod(
                "GetEffectiveDisplayRaw", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException("GetEffectiveDisplayRaw");
            return method.Invoke(vm, null);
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
        public void DeletingTheFirstMaskComponent_PromotesTheNextOneToAdd_AndUndoRestores()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_maskpromote_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                SelectWithoutDecode(vm, new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF")));
                vm.CreateMaskWithComponent(MaskComponentType.RadialGradient, MaskBooleanOp.Add, initializeDefaults: true);
                vm.CreateMaskWithComponent(MaskComponentType.LinearGradient, MaskBooleanOp.Subtract, initializeDefaults: true);

                Assert.Single(vm.Masks);
                Assert.Equal(2, vm.SelectedMask!.Model.Components.Count);
                Assert.Equal(MaskBooleanOp.Add, vm.SelectedMask.Model.Components[0].Operation);
                Assert.Equal(MaskBooleanOp.Subtract, vm.SelectedMask.Model.Components[1].Operation);

                // A leading Subtract has no base: deleting the first Add promotes
                // the survivor so the mask still starts with an additive component.
                vm.DeleteMaskComponentCommand.Execute(vm.ActiveMaskComponents[0]);

                Assert.Single(vm.Masks);
                Assert.Single(vm.SelectedMask!.Model.Components);
                Assert.Equal(MaskBooleanOp.Add, vm.SelectedMask.Model.Components[0].Operation);
                Assert.Equal(MaskBooleanOp.Add, vm.ActiveMaskComponents[0].Model.Operation);

                vm.UndoCommand.Execute(null);
                Assert.Equal(2, vm.SelectedMask!.Model.Components.Count);
                Assert.Equal(MaskBooleanOp.Add, vm.SelectedMask.Model.Components[0].Operation);
                Assert.Equal(MaskBooleanOp.Subtract, vm.SelectedMask.Model.Components[1].Operation);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RenamingMaskAndComponent_CoalescesTypingIntoOneUndoStep()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_rename_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                string rawPath = WriteEmptyFile(tempDir, "a.NEF");
                SelectWithoutDecode(vm, new EditorPhotoItem(rawPath));
                vm.CreateMaskWithComponent(MaskComponentType.RadialGradient, MaskBooleanOp.Add, initializeDefaults: true);
                vm.SelectedMask!.Model.Name = "Mask A";
                vm.SelectedMaskComponent!.Model.Name = "Comp A";
                vm.SelectedMask.RefreshSummary();
                vm.SelectedMaskComponent.RefreshLabels();

                int undoBefore = vm.SelectedPhoto!.UndoHistory.Count;

                // One typing burst, one undo step.
                vm.SelectedMaskName = "Mask A1";
                vm.SelectedMaskName = "Mask A12";
                vm.SelectedMaskName = "Mask A123";
                Assert.Equal("Mask A123", vm.SelectedMask!.Model.Name);
                Assert.Equal(undoBefore + 1, vm.SelectedPhoto.UndoHistory.Count);
                Assert.True(vm.CatalogService.TryGetParameters(rawPath, out var cataloged));
                Assert.Equal("Mask A123", cataloged!.Masks[0].Name);

                vm.SelectedComponentName = "Comp A1";
                vm.SelectedComponentName = "Comp A12";
                Assert.Equal("Comp A12", vm.SelectedMaskComponent!.Model.Name);
                Assert.Equal(undoBefore + 2, vm.SelectedPhoto.UndoHistory.Count);

                vm.UndoCommand.Execute(null);
                Assert.Equal("Comp A", vm.SelectedMaskComponent!.Model.Name);
                Assert.Equal("Mask A123", vm.SelectedMask!.Model.Name);
                vm.UndoCommand.Execute(null);
                Assert.Equal("Mask A", vm.SelectedMask!.Model.Name);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RenamingTwoDifferentMasks_DoesNotCoalesceIntoOneUndoStep()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_rename2_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = NewVm(tempDir);
                SelectWithoutDecode(vm, new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF")));
                vm.CreateMaskWithComponent(MaskComponentType.RadialGradient, MaskBooleanOp.Add, initializeDefaults: true);
                vm.CreateMaskWithComponent(MaskComponentType.LinearGradient, MaskBooleanOp.Add, initializeDefaults: true);
                MaskItemViewModel first = vm.Masks[0];
                MaskItemViewModel second = vm.Masks[1];
                first.Model.Name = "First";
                second.Model.Name = "Second";
                int undoBefore = vm.SelectedPhoto!.UndoHistory.Count;

                // Rapid renames of different entities must each keep their own step.
                vm.SelectMaskItemCommand.Execute(first);
                vm.SelectedMaskName = "First renamed";
                vm.SelectMaskItemCommand.Execute(second);
                vm.SelectedMaskName = "Second renamed";
                Assert.Equal(undoBefore + 2, vm.SelectedPhoto.UndoHistory.Count);

                vm.UndoCommand.Execute(null);
                Assert.Equal("Second", vm.Masks.Single(m => m.Id == second.Id).Model.Name);
                vm.UndoCommand.Execute(null);
                Assert.Equal("First", vm.Masks.Single(m => m.Id == first.Id).Model.Name);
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

        [Fact]
        public async Task DeselectingTheLastPhoto_CancelsTheInFlightDecode()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_decode_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var engine = new GatedOpenEngine();
                var vm = NewVm(tempDir, seam: engine);
                var item = new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF"));
                vm.Photos.Add(item);
                vm.SelectedPhoto = item;
                Assert.True(engine.OpenEntered.Wait(TimeSpan.FromSeconds(10)),
                    "the decode never reached the render seam");
                Assert.True(vm.IsDecoding);

                vm.SelectedPhoto = null;

                Assert.True(engine.CancellationObserved.Wait(TimeSpan.FromSeconds(5)),
                    "deselecting must cancel the in-flight decode token");
                var decodeTask = (Task)typeof(PhotoEditorViewModel)
                    .GetField("_decodeTask", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(vm)!;
                await decodeTask.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(vm.IsDecoding);
                Assert.Null(vm.SelectedPhoto);
                Assert.Null(vm.PreviewBitmap);
                Assert.Null(typeof(PhotoEditorViewModel)
                    .GetField("_activeDecodedRaw", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(vm));
                Assert.Null(typeof(PhotoEditorViewModel)
                    .GetField("_activeDecodedPath", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(vm));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task StaleBeforeRender_DoesNotReplaceANewerPane()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_before_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                EnsureAvalonia();
                using var inline = new InlineUiDispatch();
                var engine = new GatedPreviewEngine();
                var vm = NewVm(tempDir, seam: engine);
                var item = new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF"));
                vm.Photos.Add(item);
                SelectWithoutDecode(vm, item);
                var raw = TinyRaw();
                SetField(vm, "_activePreviewRaw", raw);
                SetField(vm, "_activeDecodedRaw", raw);
                SetField(vm, "_activeFullRaw", raw);
                SetField(vm, "_activeDecodedPath", item.FilePath);

                var ensure = typeof(PhotoEditorViewModel).GetMethod(
                    "EnsureBeforeBitmapAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var first = (Task)ensure.Invoke(vm, null)!;
                Assert.True(engine.FirstNeutralEntered.Wait(TimeSpan.FromSeconds(10)));

                // The second request bumps the pane generation while the
                // first render is still in flight.
                var second = (Task)ensure.Invoke(vm, null)!;
                await second.WaitAsync(TimeSpan.FromSeconds(10));
                var newer = vm.BeforePreviewBitmap;
                Assert.NotNull(newer);
                int newerPixel = FirstPixel(newer!);

                engine.ReleaseFirst.TrySetResult();
                await first.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Same(newer, vm.BeforePreviewBitmap);
                Assert.Equal(newerPixel, FirstPixel(vm.BeforePreviewBitmap!));

                // A photo switch clears the before pane immediately.
                var other = new EditorPhotoItem(WriteEmptyFile(tempDir, "b.NEF"));
                vm.Photos.Add(other);
                vm.SelectedPhoto = other;
                Assert.Null(vm.BeforePreviewBitmap);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task CompareRenderFailure_IsCaughtAndReported()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_compare_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var inline = new InlineUiDispatch();
                var engine = new GatedPreviewEngine(greyCard: false) { ThrowOnNextNeutral = true };
                var vm = NewVm(tempDir, seam: engine);
                var item = new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF"));
                vm.Photos.Add(item);
                SelectWithoutDecode(vm, item);
                var raw = TinyRaw();
                SetField(vm, "_activePreviewRaw", raw);
                SetField(vm, "_activeDecodedRaw", raw);
                SetField(vm, "_activeFullRaw", raw);
                SetField(vm, "_activeDecodedPath", item.FilePath);

                var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PhotoEditorViewModel.StatusMessage) &&
                        vm.StatusMessage.StartsWith("Compare failed", StringComparison.Ordinal))
                    {
                        reported.TrySetResult();
                    }
                };

                vm.IsComparingOriginal = true;
                await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsComparingOriginal);
                Assert.StartsWith("Compare failed", vm.StatusMessage);
                Assert.False(vm.IsRendering);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task LateInteractiveDraft_DoesNotOverwriteTheSettledPreview()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vmstate_draft_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                EnsureAvalonia();
                using var inline = new InlineUiDispatch();
                var engine = new GatedPreviewEngine { GateInteractiveDraft = true };
                var vm = NewVm(tempDir, seam: engine);
                var item = new EditorPhotoItem(WriteEmptyFile(tempDir, "a.NEF"));
                vm.Photos.Add(item);
                SelectWithoutDecode(vm, item);
                var raw = TinyRaw();
                SetField(vm, "_activePreviewRaw", raw);
                SetField(vm, "_activeDecodedRaw", raw);
                SetField(vm, "_activeDisplayRaw", raw);
                SetField(vm, "_activeFullRaw", raw);
                SetField(vm, "_activeDecodedPath", item.FilePath);

                vm.BeginInteractiveEdit();
                vm.ExposureEv = 1f;
                Assert.True(engine.FirstInteractiveDraftEntered.Wait(TimeSpan.FromSeconds(10)),
                    "the interactive draft render never started");

                vm.EndInteractiveEdit();
                var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PhotoEditorViewModel.PreviewBitmap) && vm.PreviewBitmap != null)
                    {
                        settled.TrySetResult();
                    }
                };

                // Settle now instead of waiting for the debounce timer.
                var schedule = typeof(PhotoEditorViewModel).GetMethod(
                    "ScheduleRender", BindingFlags.Instance | BindingFlags.NonPublic, null,
                    new[] { typeof(bool), typeof(bool), typeof(bool) }, null)!;
                schedule.Invoke(vm, new object[] { true, true, false });
                await settled.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var settleBitmap = vm.PreviewBitmap;
                Assert.NotNull(settleBitmap);
                Assert.Equal(221, FirstPixel(settleBitmap!));

                // Let the older draft frame finish and give its loop time to
                // run its checks; it must not replace the settled preview.
                engine.ReleaseInteractiveFirst.TrySetResult();
                bool stopped = SpinWait.SpinUntil(() =>
                {
                    bool running = (bool)typeof(PhotoEditorViewModel)
                        .GetField("_interactiveDraftRunning", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(vm)!;
                    return !running;
                }, TimeSpan.FromSeconds(10));
                Assert.True(stopped);
                Assert.Same(settleBitmap, vm.PreviewBitmap);
                Assert.Equal(221, FirstPixel(vm.PreviewBitmap!));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        /// <summary>
        /// RenderPreviewAsync (neutral compare requests only) can hold the
        /// first call until the test releases it; later calls answer at once
        /// with a different flat colour.
        /// </summary>
        private sealed class GatedPreviewEngine : IRenderEngine
        {
            private readonly RecordingFakeSeam _inner = new();
            private readonly TaskCompletionSource _releaseFirst =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _releaseInteractiveFirst =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly bool _greyCard;
            private int _neutralCalls;
            private int _interactiveDraftCalls;

            public GatedPreviewEngine(bool greyCard = true)
            {
                _greyCard = greyCard;
            }

            public ManualResetEventSlim FirstNeutralEntered { get; } = new(false);
            public ManualResetEventSlim FirstInteractiveDraftEntered { get; } = new(false);
            public TaskCompletionSource ReleaseFirst => _releaseFirst;
            public TaskCompletionSource ReleaseInteractiveFirst => _releaseInteractiveFirst;
            public bool ThrowOnNextNeutral { get; set; }
            public bool GateInteractiveDraft { get; set; }

            public RenderEngineKind Kind => _greyCard ? _inner.Kind : RenderEngineKind.Fujify;
            public RenderEngineCapabilities Capabilities => _greyCard
                ? _inner.Capabilities
                : new RenderEngineCapabilities(
                    RenderEngineKind.Fujify,
                    IsAvailable: true, SupportsRoi: true, SupportsDraft: true,
                    SupportsCompare: true, SupportsMaskOverlay: false, SupportsScopes: false,
                    SupportsExport: false, FallbackReason: null, SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                _inner.OpenAsync(path, options, ct);
            public void SetEdit(RawEditParameters edit) => _inner.SetEdit(edit);
            public RawEditParameters GetEdit() => _inner.GetEdit();
            public Task<float> ComputeBaseLiftAsync(string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                _inner.ComputeBaseLiftAsync(rawPath, image, fujiDevelopmentDr, ct);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                if (!request.ForceNeutralCompare)
                {
                    if (GateInteractiveDraft && request.IsInteractiveDraft)
                    {
                        int draftCall = Interlocked.Increment(ref _interactiveDraftCalls);
                        if (draftCall == 1)
                        {
                            FirstInteractiveDraftEntered.Set();
                            return WaitForInteractiveReleaseAsync((byte)99, request);
                        }
                        return Task.FromResult(FlatFrame((byte)222, request));
                    }
                    return _inner.RenderPreviewAsync(
                        image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);
                }

                if (ThrowOnNextNeutral)
                {
                    ThrowOnNextNeutral = false;
                    return Task.FromException<PreviewFrame>(
                        new InvalidOperationException("compare render failed"));
                }

                int call = Interlocked.Increment(ref _neutralCalls);
                if (call == 1)
                {
                    FirstNeutralEntered.Set();
                    return WaitForReleaseAsync((byte)11, request);
                }
                return Task.FromResult(FlatFrame((byte)(20 + call), request));
            }

            private async Task<PreviewFrame> WaitForReleaseAsync(byte level, RenderPreviewRequest request)
            {
                await _releaseFirst.Task;
                return FlatFrame(level, request);
            }

            private async Task<PreviewFrame> WaitForInteractiveReleaseAsync(byte level, RenderPreviewRequest request)
            {
                await _releaseInteractiveFirst.Task;
                return FlatFrame(level, request);
            }

            private static PreviewFrame FlatFrame(byte level, RenderPreviewRequest request)
            {
                byte[] bgra = new byte[16 * 16 * 4];
                Array.Fill(bgra, level);
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return new PreviewFrame(
                    bgra, 16, 16, 64, 0, 0, 16, 16, 1.0, hist, null, request.Generation);
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, CancellationToken ct = default) =>
                _inner.GetPreviewSizeAsync(image, edit, useFullResolution, applyCrop, ct);
            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default) =>
                _inner.RenderDisplayLinearAsync(image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);
            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                _inner.ExportAsync(rawPath, outputPath, edit, settings, fujiDevelopmentDr, overrideBaseLiftEv, progress, ct);
            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind,
                int outWidth, int outHeight, CancellationToken ct = default) =>
                _inner.ComputeScopesAsync(bgra, width, height, kind, outWidth, outHeight, ct);
            public void Cancel() => _inner.Cancel();
            public ValueTask DisposeAsync() => _inner.DisposeAsync();
        }

        /// <summary>OpenAsync waits until its token is cancelled.</summary>
        private sealed class GatedOpenEngine : IRenderEngine
        {
            private readonly RecordingFakeSeam _inner = new();
            private readonly TaskCompletionSource<IOpenImage> _open =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public ManualResetEventSlim OpenEntered { get; } = new(false);
            public ManualResetEventSlim CancellationObserved { get; } = new(false);

            public RenderEngineKind Kind => _inner.Kind;
            public RenderEngineCapabilities Capabilities => _inner.Capabilities;

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default)
            {
                OpenEntered.Set();
                ct.Register(() =>
                {
                    CancellationObserved.Set();
                    _open.TrySetCanceled(ct);
                });
                return _open.Task;
            }

            public void SetEdit(RawEditParameters edit) => _inner.SetEdit(edit);
            public RawEditParameters GetEdit() => _inner.GetEdit();
            public Task<float> ComputeBaseLiftAsync(string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                _inner.ComputeBaseLiftAsync(rawPath, image, fujiDevelopmentDr, ct);
            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default) =>
                _inner.RenderPreviewAsync(image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);
            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, CancellationToken ct = default) =>
                _inner.GetPreviewSizeAsync(image, edit, useFullResolution, applyCrop, ct);
            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default) =>
                _inner.RenderDisplayLinearAsync(image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);
            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                _inner.ExportAsync(rawPath, outputPath, edit, settings, fujiDevelopmentDr, overrideBaseLiftEv, progress, ct);
            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind,
                int outWidth, int outHeight, CancellationToken ct = default) =>
                _inner.ComputeScopesAsync(bgra, width, height, kind, outWidth, outHeight, ct);
            public void Cancel() => _inner.Cancel();
            public ValueTask DisposeAsync() => _inner.DisposeAsync();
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
