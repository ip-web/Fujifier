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
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System.Reflection;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    // S39: the GreyCard retouch group on a preview-only seam. The fake
    // records each request and the edit the engine would map, so spots,
    // undo/clear, the fill notice and the compare neutral frame are checked.
    [Trait("Category", "Fast")]
    public class PhotoEditorRetouchVmTests
    {
        [Fact]
        public async Task AddedSpot_JoinsTheEdit_AndTheNextPreviewCarriesIt()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            Assert.True(vm.Controls.RetouchEnabled);

            vm.IsSpotMode = true;
            SpotAdjustment spot = vm.StartSpotAtNormalized(0.25f, 0.75f);
            Assert.Single(vm.SelectedPhoto!.EditParameters.Spots);
            Assert.Equal(vm.SpotRadiusNorm, spot.Size, 4);
            Assert.Equal(vm.SpotFeather, spot.Feather);
            Assert.Equal(vm.SpotOpacity, spot.Opacity);
            Assert.Equal(0.25f, spot.Points[0].X, 4);
            Assert.Equal(0.75f, spot.Points[0].Y, 4);

            vm.CommitRetouchInteraction();
            Assert.True(await seam.WaitForAsync(r => r.Edit.Spots.Count == 1, TimeSpan.FromSeconds(5)),
                "the next graded preview must carry the spot");
        }

        [Fact]
        public async Task UndoAndClear_RemoveSpotsFromTheNextEdit()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            vm.StartSpotAtNormalized(0.2f, 0.2f);
            vm.StartSpotAtNormalized(0.6f, 0.6f);
            Assert.Equal(2, vm.SpotsCount);
            vm.CommitRetouchInteraction();
            Assert.True(await seam.WaitForAsync(r => r.Edit.Spots.Count == 2, TimeSpan.FromSeconds(5)),
                "both spots must reach the next edit");

            vm.UndoLastSpotCommand.Execute(null);
            Assert.Equal(1, vm.SpotsCount);
            Assert.True(await seam.WaitForAsync(r => r.Edit.Spots.Count == 1, TimeSpan.FromSeconds(5)),
                "undo must reach the next edit");
            vm.ClearAllSpotsCommand.Execute(null);
            Assert.Equal(0, vm.SpotsCount);
            Assert.True(await seam.WaitForAsync(r => r.Edit.Spots.Count == 0, TimeSpan.FromSeconds(5)),
                "clear must reach the next edit");
        }

        [Fact]
        public async Task FillSpot_IsAdded_AndReachesTheNextEdit()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            vm.ActiveSpotMode = SpotMode.Fill;
            Assert.True(vm.IsSpotFill);

            vm.IsSpotMode = true;
            vm.StartSpotAtNormalized(0.5f, 0.5f);
            vm.CommitRetouchInteraction();
            Assert.True(await seam.WaitForAsync(r => r.Edit.Spots.Count == 1, TimeSpan.FromSeconds(5)),
                "the fill spot must reach the next edit");
            Assert.Equal(SpotMode.Fill, seam.Last(r => r.Edit.Spots.Count == 1).Edit.Spots[0].Mode);
        }

        [Fact]
        public async Task Compare_UsesTheNeutralEdit_CompareOffRestoresTheSpot()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            vm.StartSpotAtNormalized(0.3f, 0.4f);
            vm.SelectedPhoto!.EditParameters.WbShiftRed = 3;

            vm.IsComparingOriginal = true;
            Assert.True(vm.IsComparingOriginal);
            Assert.True(await seam.WaitForAsync(r => r.Request.ForceNeutralCompare, TimeSpan.FromSeconds(5)),
                "compare must request the neutral frame");
            PreviewRecord neutral = seam.Last(r => r.Request.ForceNeutralCompare);
            Assert.Empty(neutral.Edit.Spots);
            Assert.Empty(neutral.Edit.RedEyes);
            Assert.Equal(0, neutral.Edit.WbShiftRed);
            Assert.Equal(0, neutral.Edit.WbShiftBlue);

            // Compare off restores the cached graded frame without a render
            // when one exists; clear it so the spot is sent again.
            SetField(vm, "_cachedGradedBitmap", null);
            vm.IsComparingOriginal = false;
            Assert.True(await seam.WaitForAsync(
                    r => !r.Request.ForceNeutralCompare && r.Edit.Spots.Count == 1,
                    TimeSpan.FromSeconds(5)),
                "compare off must send the spot again");
            Assert.Equal(3, seam.Last(r => !r.Request.ForceNeutralCompare && r.Edit.Spots.Count == 1).Edit.WbShiftRed);
        }

        [Fact]
        public void RedEye_IsSupported_OnTheGreyCardSeam()
        {
            var vm = CreateVm(out _, PathWithExtension());
            Assert.True(vm.SupportsRedEye);

            vm.IsRedEyeMode = true;
            Assert.True(vm.IsRedEyeMode);

            vm.AddRedEyeAtNormalized(0.5f, 0.5f);
            Assert.Equal(1, vm.RedEyesCount);
        }

        [Fact]
        public void SelectingAnotherPhoto_LeavesSpotModeAndTheNewEditClean()
        {
            var vm = CreateVm(out _, PathWithExtension());
            vm.IsSpotMode = true;
            vm.StartSpotAtNormalized(0.4f, 0.4f);
            Assert.True(vm.IsSpotMode);
            Assert.Equal(1, vm.SpotsCount);

            var second = new EditorPhotoItem(PathWithExtension());
            vm.Photos.Add(second);
            vm.SelectedPhoto = second;

            Assert.False(vm.IsSpotMode);
            Assert.Equal(0, vm.SpotsCount);
        }

        [Fact]
        public void ActivatingHealFromEdit_ShowsTheHealCardOnTheFirstClick()
        {
            var vm = CreateVm(out _, PathWithExtension());
            Assert.True(vm.IsEditToolActive);

            var raised = new List<string>();
            vm.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName)) raised.Add(e.PropertyName!);
            };

            vm.ActivateEditorToolCommand.Execute("Heal");

            Assert.True(vm.IsSpotMode);
            Assert.True(vm.IsDesktopSpotCardVisible);
            Assert.Contains(nameof(PhotoEditorViewModel.IsDesktopSpotCardVisible), raised);
            Assert.False(vm.IsEditToolActive);
        }

        [Fact]
        public void ActivatingMaskFromEdit_ShowsTheMaskCardOnTheFirstClick()
        {
            var vm = CreateVm(out _, PathWithExtension());

            var raised = new List<string>();
            vm.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName)) raised.Add(e.PropertyName!);
            };

            vm.ActivateEditorToolCommand.Execute("Mask");

            Assert.True(vm.IsMaskMode);
            Assert.True(vm.IsDesktopMaskCardVisible);
            Assert.Contains(nameof(PhotoEditorViewModel.IsDesktopMaskCardVisible), raised);
            Assert.False(vm.IsDesktopSpotCardVisible);
        }

        [Fact]
        public void SwitchingToolsDirectly_KeepsExactlyOneCardOpen()
        {
            var vm = CreateVm(out _, PathWithExtension());

            vm.IsSpotMode = true;
            vm.IsMaskMode = true;
            Assert.False(vm.IsSpotMode);
            Assert.True(vm.IsDesktopMaskCardVisible);
            Assert.False(vm.IsDesktopSpotCardVisible);

            vm.IsRedEyeMode = true;
            Assert.False(vm.IsMaskMode);
            Assert.True(vm.IsDesktopRedEyeCardVisible);
            Assert.False(vm.IsDesktopMaskCardVisible);

            vm.IsCropMode = true;
            Assert.False(vm.IsRedEyeMode);
            Assert.True(vm.IsDesktopCropCardVisible);
            Assert.False(vm.IsDesktopRedEyeCardVisible);

            vm.ActivateEditorToolCommand.Execute("Edit");
            Assert.False(vm.IsCropMode);
            Assert.True(vm.IsEditToolActive);
            Assert.False(vm.IsDesktopCropCardVisible);
        }

        [Fact]
        public void CropActivatedWhileHealing_ClearsTheHealCard()
        {
            var vm = CreateVm(out _, PathWithExtension());
            vm.IsSpotMode = true;
            Assert.True(vm.IsDesktopSpotCardVisible);

            vm.ActivateEditorToolCommand.Execute("Crop");

            Assert.True(vm.IsCropMode);
            Assert.False(vm.IsSpotMode);
            Assert.True(vm.IsDesktopCropCardVisible);
            Assert.False(vm.IsDesktopSpotCardVisible);
        }

        [Fact]
        public void ToolStripCommand_IsNotGatedBeforeAPhotoLoads()
        {
            // The strip is created with the editor VM, long before a photo
            // arrives; a CanExecute snapshot would keep every button disabled.
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new MetadataService(),
                new RecordingFakeSeam());

            Assert.Null(vm.SelectedPhoto);
            Assert.True(vm.ActivateEditorToolCommand.CanExecute("Crop"));
            Assert.True(vm.ActivateEditorToolCommand.CanExecute("Heal"));
            Assert.True(vm.ActivateEditorToolCommand.CanExecute("Mask"));
            Assert.True(vm.ActivateEditorToolCommand.CanExecute("Edit"));
        }

        // S54: the heal brush slider is a 0..100 position with a quadratic
        // mapping onto 2..500 image pixels, so dust-spot radii are easy to
        // hit at the small end.
        [Fact]
        public void SpotSizeSlider_MapsQuadraticallyOntoTwoToFiveHundredPixels()
        {
            var vm = CreateVm(out _, PathWithExtension());

            Assert.Equal(BrushSizeMapping.MinPixels, BrushSizeMapping.SliderToPixels(0f), 3);
            Assert.Equal(BrushSizeMapping.MaxPixels, BrushSizeMapping.SliderToPixels(100f), 3);
            Assert.Equal(BrushSizeMapping.DefaultPixels, vm.SpotSize, 3);
            Assert.Equal(BrushSizeMapping.DefaultPixels, BrushSizeMapping.SliderToPixels(vm.SpotSizeSlider), 3);
            Assert.Equal(vm.SpotSize * 2f, vm.SpotBrushWidthPx, 3);

            float quarter = BrushSizeMapping.SliderToPixels(25f);
            Assert.True(quarter < BrushSizeMapping.MinPixels +
                (BrushSizeMapping.MaxPixels - BrushSizeMapping.MinPixels) * 0.25f,
                "the mapping must be finer than linear at the small end");
            Assert.True(BrushSizeMapping.SliderToPixels(75f) >
                        BrushSizeMapping.SliderToPixels(25f));

            vm.SpotSizeSlider = -50f;
            Assert.Equal(BrushSizeMapping.MinPixels, vm.SpotSize, 3);
            vm.SpotSizeSlider = 500f;
            Assert.Equal(BrushSizeMapping.MaxPixels, vm.SpotSize, 3);
        }

        [Fact]
        public void SpotPlacement_StoresThePixelRadiusAsAPlaneFraction()
        {
            var vm = CreateVm(out _, PathWithExtension());
            vm.IsSpotMode = true;
            vm.SpotSizeSlider = 100f; // 500 px radius = a 1000 px wide brush

            SpotAdjustment spot = vm.StartSpotAtNormalized(0.5f, 0.5f);

            // The fake source is 64 px wide, so the fraction is the radius
            // over the long edge and the mapper still reads it as a radius.
            Assert.Equal(500f / 64f, spot.Size, 4);
            Assert.Equal(vm.SpotRadiusNorm, spot.Size, 4);
            Assert.Equal(
                vm.SpotSize,
                SpotCoordinateMapper.NativeRadiusPixels(spot.Size, 1f, 64),
                3);
        }

        // S54: the shared right-drag session both brushes use. Press records
        // the start, each move grows/shrinks the slider with the horizontal
        // travel divided by the zoom, release keeps the last value.
        [Fact]
        public void RightDragSession_ResizesTheHealBrushLive()
        {
            var vm = CreateVm(out _, PathWithExtension());
            float startSlider = vm.SpotSizeSlider;
            float startPixels = vm.SpotSize;

            var session = new BrushSizeDrag(startScreenX: 500, startSlider);
            vm.SpotSizeSlider = session.DragTo(
                540, zoom: 1.0,
                BrushSizeMapping.MinSlider, BrushSizeMapping.MaxSlider);
            Assert.Equal(startSlider + 20f, vm.SpotSizeSlider, 3);
            Assert.True(vm.SpotSize > startPixels, "dragging right must grow the brush");

            vm.SpotSizeSlider = session.DragTo(
                480, zoom: 1.0,
                BrushSizeMapping.MinSlider, BrushSizeMapping.MaxSlider);
            Assert.Equal(startSlider - 10f, vm.SpotSizeSlider, 3);
            Assert.True(vm.SpotSize < startPixels, "dragging left must shrink the brush");

            // Far beyond the travel clamps to the new bounds.
            vm.SpotSizeSlider = session.DragTo(
                -5000, zoom: 1.0,
                BrushSizeMapping.MinSlider, BrushSizeMapping.MaxSlider);
            Assert.Equal(BrushSizeMapping.MinPixels, vm.SpotSize, 3);
            vm.SpotSizeSlider = session.DragTo(
                5000, zoom: 1.0,
                BrushSizeMapping.MinSlider, BrushSizeMapping.MaxSlider);
            Assert.Equal(BrushSizeMapping.MaxPixels, vm.SpotSize, 3);
        }

        [Fact]
        public void RightDragSession_ResizesTheMaskBrush()
        {
            var vm = CreateVm(out _, PathWithExtension());
            vm.IsMaskMode = true;
            vm.ActiveMaskTool = MaskComponentType.Brush;
            float start = vm.BrushSize;

            var session = new BrushSizeDrag(startScreenX: 200, start);
            vm.BrushSize = session.DragTo(260, zoom: 1.0, 4f, 100f);
            Assert.Equal(start + 30f, vm.BrushSize, 3);

            vm.BrushSize = session.DragTo(60, zoom: 1.0, 4f, 100f);
            Assert.Equal(4f, vm.BrushSize);

            vm.BrushSize = session.DragTo(5000, zoom: 1.0, 4f, 100f);
            Assert.Equal(100f, vm.BrushSize);
        }

        [Fact]
        public async Task FindDustSpots_RunsAsync_AndCancellationDiscardsTheResult()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            seam.LinearPending = new TaskCompletionSource<LinearPreviewFrame?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            seam.LinearEntered = new ManualResetEventSlim(false);

            var command = Assert.IsAssignableFrom<IAsyncRelayCommand>(vm.FindDustSpotsCommand);
            Task run = command.ExecuteAsync(null);
            Assert.True(seam.LinearEntered.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(run.IsCompleted, "the UI thread must not wait for the render");
            Assert.True(vm.IsRendering);
            Assert.True(seam.LastLinearToken.CanBeCanceled);

            command.Cancel();
            await run;

            Assert.Equal(0, vm.SpotsCount);
            Assert.False(vm.IsRendering);
        }

        [Fact]
        public async Task FindDustSpots_AppliesDetectedSpots_UnlessTheGenerationMoved()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            seam.LinearFrame = DustFrame();
            await ((IAsyncRelayCommand)vm.FindDustSpotsCommand).ExecuteAsync(null);
            Assert.True(vm.SpotsCount > 0);
            Assert.Contains("auto-detected", vm.StatusMessage);

            vm.ClearAllSpotsCommand.Execute(null);
            Assert.Equal(0, vm.SpotsCount);
            seam.LinearPending = new TaskCompletionSource<LinearPreviewFrame?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            seam.LinearEntered = new ManualResetEventSlim(false);
            Task run = ((IAsyncRelayCommand)vm.FindDustSpotsCommand).ExecuteAsync(null);
            Assert.True(seam.LinearEntered.Wait(TimeSpan.FromSeconds(5)));

            // An edit or photo switch while the render runs is a newer
            // generation: the detection must be discarded.
            SetField(vm, "_renderGeneration", 1234L);
            seam.LinearPending.SetResult(DustFrame());
            await run;

            Assert.Equal(0, vm.SpotsCount);
        }

        private static LinearPreviewFrame DustFrame()
        {
            const int size = 64;
            var rgb = new float[size * size * 3];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - size / 2f;
                    float dy = y - size / 2f;
                    float value = dx * dx + dy * dy <= 16f ? 0.08f : 0.55f;
                    int i = (y * size + x) * 3;
                    rgb[i] = value;
                    rgb[i + 1] = value;
                    rgb[i + 2] = value;
                }
            }
            return new LinearPreviewFrame(rgb, size, size);
        }

        private static string PathWithExtension() => Path.Combine(Path.GetTempPath(), $"fujify_retouch_{Guid.NewGuid():N}.RAF");

        private static PhotoEditorViewModel CreateVm(out RecordingFakeSeam seam, string path)
        {
            seam = new RecordingFakeSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new MetadataService(),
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
            new(new float[64 * 64 * 3], 64, 64, new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
    }
}
