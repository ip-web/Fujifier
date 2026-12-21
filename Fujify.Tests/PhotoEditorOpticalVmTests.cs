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
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    // The optical effects group on a preview-only seam. The four sliders
    // write the edit fields and clamp to 0..100, undo restores the value
    // before the last gesture, the catalogue reset clears the group and
    // the compare frame drops the finish. The linear-light film effects
    // ride the same seam: the halation slider clamps, marks the edit
    // changed, and the reset command restores every film default. The
    // diffusion controls are the same: five sliders clamped to 0..100, a
    // reuse toggle, and the same reset. The fake records the edit it
    // would map, so none of this needs the native library.
    [Trait("Category", "Fast")]
    public class PhotoEditorOpticalVmTests
    {
        [Fact]
        public async Task Sliders_UpdateTheCurrentEditAndReachTheEngine()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            Assert.True(vm.Controls.OpticalEffectsEnabled);
            Assert.False(string.IsNullOrWhiteSpace(vm.Controls.OpticalEffectsReason));

            vm.HighlightDiffusion = 10f;
            vm.Halation = 20f;
            vm.BleachBypass = 30f;
            vm.Fade = 40f;

            Assert.Equal(10f, vm.HighlightDiffusion);
            Assert.Equal(20f, vm.Halation);
            Assert.Equal(30f, vm.BleachBypass);
            Assert.Equal(40f, vm.Fade);

            RawEditParameters edit = vm.SelectedPhoto!.EditParameters;
            Assert.Equal(10f, edit.HighlightDiffusion);
            Assert.Equal(20f, edit.Halation);
            Assert.Equal(30f, edit.BleachBypass);
            Assert.Equal(40f, edit.Fade);

            Assert.True(await seam.WaitForAsync(
                    r => !r.Request.ForceNeutralCompare &&
                         r.Edit.HighlightDiffusion == 10f &&
                         r.Edit.Halation == 20f &&
                         r.Edit.BleachBypass == 30f &&
                         r.Edit.Fade == 40f,
                    TimeSpan.FromSeconds(5)),
                "the optical sliders must reach the next engine edit");
        }

        [Fact]
        public void Sliders_ClampToTheZeroHundredRange()
        {
            var vm = CreateVm(out _, PathWithExtension());

            AssertClamps(vm,
                static (v, x) => v.HighlightDiffusion = x,
                static v => v.HighlightDiffusion,
                static e => e.HighlightDiffusion);
            AssertClamps(vm,
                static (v, x) => v.Halation = x,
                static v => v.Halation,
                static e => e.Halation);
            AssertClamps(vm,
                static (v, x) => v.BleachBypass = x,
                static v => v.BleachBypass,
                static e => e.BleachBypass);
            AssertClamps(vm,
                static (v, x) => v.Fade = x,
                static v => v.Fade,
                static e => e.Fade);
        }

        [Fact]
        public void FilmHalation_ClampsToTheZeroHundredRange()
        {
            var vm = CreateVm(out _, PathWithExtension());

            vm.FilmHalationAmount = -5f;
            Assert.Equal(0f, vm.FilmHalationAmount);
            Assert.Equal(0f, vm.SelectedPhoto!.EditParameters.Film.HalationAmount);

            vm.FilmHalationAmount = 150f;
            Assert.Equal(100f, vm.FilmHalationAmount);
            Assert.Equal(100f, vm.SelectedPhoto!.EditParameters.Film.HalationAmount);
        }

        [Fact]
        public void FilmHalation_MarksTheEditChanged()
        {
            var vm = CreateVm(out _, PathWithExtension());
            EditControlDefinition definition =
                EditControlCatalog.Get(EditControlGroup.FilmEffects);
            RawEditParameters edit = vm.SelectedPhoto!.EditParameters;
            Assert.False(definition.IsModified(edit));
            Assert.False(vm.CanUndo);

            vm.FilmHalationAmount = 40f;

            Assert.Equal(40f, edit.Film.HalationAmount);
            Assert.True(definition.IsModified(edit));
            Assert.True(vm.CanUndo);
        }

        [Fact]
        public void FilmDiffusion_ClampsToTheZeroHundredRange()
        {
            var vm = CreateVm(out _, PathWithExtension());

            AssertClamps(vm,
                static (v, x) => v.FilmDiffusionAmount = x,
                static v => v.FilmDiffusionAmount,
                static e => e.Film.DiffusionAmount);
            AssertClamps(vm,
                static (v, x) => v.FilmDiffusionThreshold = x,
                static v => v.FilmDiffusionThreshold,
                static e => e.Film.DiffusionThreshold);
            AssertClamps(vm,
                static (v, x) => v.FilmDiffusionRadius = x,
                static v => v.FilmDiffusionRadius,
                static e => e.Film.DiffusionRadius);
            AssertClamps(vm,
                static (v, x) => v.FilmDiffusionRolloff = x,
                static v => v.FilmDiffusionRolloff,
                static e => e.Film.DiffusionRolloff);
            AssertClamps(vm,
                static (v, x) => v.FilmDiffusionMidLift = x,
                static v => v.FilmDiffusionMidLift,
                static e => e.Film.DiffusionMidLift);
        }

        [Fact]
        public void FilmDiffusionReuseHalation_TogglesTheEditField()
        {
            var vm = CreateVm(out _, PathWithExtension());
            Assert.False(vm.FilmDiffusionReuseHalation);
            Assert.False(vm.SelectedPhoto!.EditParameters.Film.DiffusionReuseHalation);

            vm.FilmDiffusionReuseHalation = true;
            Assert.True(vm.FilmDiffusionReuseHalation);
            Assert.True(vm.SelectedPhoto.EditParameters.Film.DiffusionReuseHalation);

            vm.FilmDiffusionReuseHalation = false;
            Assert.False(vm.FilmDiffusionReuseHalation);
            Assert.False(vm.SelectedPhoto.EditParameters.Film.DiffusionReuseHalation);
        }

        [Fact]
        public void FilmWb_ClampsToItsRanges()
        {
            var vm = CreateVm(out _, PathWithExtension());

            AssertClamps(vm,
                static (v, x) => v.FilmWbAmount = x,
                static v => v.FilmWbAmount,
                static e => e.Film.WbAmount);

            // The two tints are signed: -100..100.
            vm.FilmWbShadow = -150f;
            Assert.Equal(-100f, vm.FilmWbShadow);
            Assert.Equal(-100f, vm.SelectedPhoto!.EditParameters.Film.WbShadow);
            vm.FilmWbShadow = 150f;
            Assert.Equal(100f, vm.FilmWbShadow);
            Assert.Equal(100f, vm.SelectedPhoto.EditParameters.Film.WbShadow);

            vm.FilmWbHighlight = -150f;
            Assert.Equal(-100f, vm.FilmWbHighlight);
            Assert.Equal(-100f, vm.SelectedPhoto.EditParameters.Film.WbHighlight);
            vm.FilmWbHighlight = 150f;
            Assert.Equal(100f, vm.FilmWbHighlight);
            Assert.Equal(100f, vm.SelectedPhoto.EditParameters.Film.WbHighlight);
        }

        [Fact]
        public void ResetFilmEffectsCommand_RestoresTheDiffusionDefaults()
        {
            var vm = CreateVm(out _, PathWithExtension());
            vm.FilmDiffusionAmount = 40f;
            vm.FilmDiffusionThreshold = 10f;
            vm.FilmDiffusionRadius = 70f;
            vm.FilmDiffusionRolloff = 30f;
            vm.FilmDiffusionMidLift = 25f;
            vm.FilmDiffusionReuseHalation = true;
            EditControlDefinition definition =
                EditControlCatalog.Get(EditControlGroup.FilmEffects);
            Assert.True(definition.IsModified(vm.SelectedPhoto!.EditParameters));

            vm.ResetFilmEffectsCommand.Execute(null);

            Assert.Equal(0f, vm.FilmDiffusionAmount);
            Assert.Equal(50f, vm.FilmDiffusionThreshold);
            Assert.Equal(50f, vm.FilmDiffusionRadius);
            Assert.Equal(50f, vm.FilmDiffusionRolloff);
            Assert.Equal(0f, vm.FilmDiffusionMidLift);
            Assert.False(vm.FilmDiffusionReuseHalation);
            Assert.False(definition.IsModified(vm.SelectedPhoto.EditParameters));
        }

        [Fact]
        public void ResetFilmEffectsCommand_RestoresEveryFilmDefault()
        {
            var vm = CreateVm(out _, PathWithExtension());
            FilmEffectsSettings film = vm.SelectedPhoto!.EditParameters.Film;
            film.HalationAmount = 60f;
            film.HalationThreshold = 20f;
            film.HalationRadius = 80f;
            film.HalationTint = 200f;
            film.HalationCore = 90f;
            film.DiffusionAmount = 40f;
            film.DiffusionThreshold = 10f;
            film.DiffusionRadius = 70f;
            film.DiffusionRolloff = 30f;
            film.DiffusionMidLift = 25f;
            film.DiffusionReuseHalation = true;
            vm.FilmWbAmount = 55f;
            vm.FilmWbShadow = -20f;
            vm.FilmWbHighlight = 30f;
            EditControlDefinition definition =
                EditControlCatalog.Get(EditControlGroup.FilmEffects);
            Assert.True(definition.IsModified(vm.SelectedPhoto.EditParameters));

            vm.ResetFilmEffectsCommand.Execute(null);

            Assert.Equal(0f, film.HalationAmount);
            Assert.Equal(50f, film.HalationThreshold);
            Assert.Equal(50f, film.HalationRadius);
            Assert.Equal(20f, film.HalationTint);
            Assert.Equal(35f, film.HalationCore);
            Assert.Equal(0f, film.DiffusionAmount);
            Assert.Equal(50f, film.DiffusionThreshold);
            Assert.Equal(50f, film.DiffusionRadius);
            Assert.Equal(50f, film.DiffusionRolloff);
            Assert.Equal(0f, film.DiffusionMidLift);
            Assert.False(film.DiffusionReuseHalation);
            Assert.Equal(0f, film.WbAmount);
            Assert.Equal(0f, film.WbShadow);
            Assert.Equal(0f, film.WbHighlight);
            Assert.True(film.IsNeutral);
            Assert.False(definition.IsModified(vm.SelectedPhoto.EditParameters));
            Assert.Equal(0f, vm.FilmHalationAmount);
            Assert.Equal(0f, vm.FilmWbAmount);
            Assert.Equal(0f, vm.FilmWbShadow);
            Assert.Equal(0f, vm.FilmWbHighlight);
        }

        [Fact]
        public void Undo_RestoresThePreviousOpticalValue()
        {
            var vm = CreateVm(out _, PathWithExtension());
            vm.HighlightDiffusion = 40f;
            // Same-property edits inside the 600 ms window coalesce into
            // one undo entry; drop the group key to model the next
            // separate slider gesture instead of sleeping.
            SetField(vm, "_lastUndoGroupKey", null);
            vm.HighlightDiffusion = 60f;
            Assert.Equal(60f, vm.HighlightDiffusion);
            Assert.True(vm.CanUndo);

            vm.UndoCommand.Execute(null);

            Assert.Equal(40f, vm.HighlightDiffusion);
            Assert.Equal(40f, vm.SelectedPhoto!.EditParameters.HighlightDiffusion);
        }

        [Fact]
        public void CatalogReset_ZeroesEveryOpticalField()
        {
            EditControlDefinition definition =
                EditControlCatalog.Get(EditControlGroup.OpticalEffects);
            var edit = new RawEditParameters
            {
                HighlightDiffusion = 40f,
                Halation = 55f,
                BleachBypass = 70f,
                Fade = 85f
            };
            Assert.True(definition.IsModified(edit));

            definition.Reset(edit);

            Assert.Equal(0f, edit.HighlightDiffusion);
            Assert.Equal(0f, edit.Halation);
            Assert.Equal(0f, edit.BleachBypass);
            Assert.Equal(0f, edit.Fade);
            Assert.False(definition.IsModified(edit));
        }

        [Fact]
        public async Task DynamicRangeSteps_WriteOneSourceOfTruthAndReachTheEngine()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());

            vm.DynamicRange = DynamicRangeChoice.Dr200;
            Assert.True(vm.IsDr200);
            Assert.False(vm.IsDr100);
            Assert.Equal(DynamicRangeChoice.Dr200, vm.SelectedPhoto!.EditParameters.DynamicRange);
            Assert.Null(vm.SelectedPhoto.EditParameters.GreyCardDynamicRange);
            Assert.True(await seam.WaitForAsync(
                    r => r.Edit.DynamicRange == DynamicRangeChoice.Dr200,
                    TimeSpan.FromSeconds(5)),
                "the DR step must reach the engine");

            vm.DynamicRange = DynamicRangeChoice.Dr100;
            Assert.True(vm.IsDr100);
            Assert.Equal(DynamicRangeChoice.Dr100, vm.DynamicRange);
            Assert.Null(vm.SelectedPhoto!.EditParameters.GreyCardDynamicRange);

            // An out-of-set value can only come from code; it is folded to the
            // nearest step instead of being stored as a free value.
            vm.DynamicRange = (DynamicRangeChoice)250;
            Assert.Equal(DynamicRangeChoice.Dr200, vm.DynamicRange);
            Assert.True(vm.IsDr200);
        }

        [Fact]
        public void CatalogReset_ClearsBothDynamicRangeFields()
        {
            EditControlDefinition definition =
                EditControlCatalog.Get(EditControlGroup.DynamicRange);
            var edit = new RawEditParameters
            {
                DynamicRange = DynamicRangeChoice.Dr400,
                GreyCardDynamicRange = 250f
            };
            Assert.True(definition.IsModified(edit));

            definition.Reset(edit);

            Assert.Equal(DynamicRangeChoice.Dr100, edit.DynamicRange);
            Assert.Null(edit.GreyCardDynamicRange);
            Assert.False(definition.IsModified(edit));
        }

        [Fact]
        public async Task CalibrationSliders_ReachTheGreyCardEngine()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            Assert.True(vm.Controls.CalibrationEnabled);

            vm.CalShadowTint = 20f;
            vm.CalRedHue = 15f;
            vm.CalBlueSaturation = -30f;

            RawEditParameters edit = vm.SelectedPhoto!.EditParameters;
            Assert.Equal(20f, edit.Calibration.ShadowTint);
            Assert.Equal(15f, edit.Calibration.RedHue);
            Assert.Equal(-30f, edit.Calibration.BlueSaturation);
            Assert.True(await seam.WaitForAsync(
                    r => r.Edit.Calibration.ShadowTint == 20f &&
                         r.Edit.Calibration.RedHue == 15f &&
                         r.Edit.Calibration.BlueSaturation == -30f,
                    TimeSpan.FromSeconds(5)),
                "the calibration sliders must reach the next engine edit");

            vm.ResetCalibrationCommand.Execute(null);
            Assert.True(edit.Calibration.IsNeutral);
        }

        [Fact]
        public void CatalogReset_ClearsCalibration()
        {
            EditControlDefinition definition =
                EditControlCatalog.Get(EditControlGroup.Calibration);
            var edit = new RawEditParameters();
            edit.Calibration.RedSaturation = 20f;
            Assert.True(definition.IsModified(edit));

            definition.Reset(edit);

            Assert.True(edit.Calibration.IsNeutral);
            Assert.False(definition.IsModified(edit));
        }

        [Fact]
        public async Task Compare_NeutralFrameDropsTheDynamicRangeShoulder()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            vm.DynamicRange = DynamicRangeChoice.Dr400;

            vm.IsComparingOriginal = true;
            Assert.True(await seam.WaitForAsync(
                    r => r.Request.ForceNeutralCompare,
                    TimeSpan.FromSeconds(5)),
                "compare must request the neutral frame");

            RawEditParameters neutral = seam.Last(r => r.Request.ForceNeutralCompare).Edit;
            Assert.Equal(DynamicRangeChoice.Dr100, neutral.DynamicRange);
            Assert.Null(neutral.GreyCardDynamicRange);
        }

        [Fact]
        public async Task Compare_NeutralFrameDropsTheOpticalFinish()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());
            vm.HighlightDiffusion = 15f;
            vm.Halation = 25f;
            vm.BleachBypass = 35f;
            vm.Fade = 45f;

            vm.IsComparingOriginal = true;
            Assert.True(vm.IsComparingOriginal);
            Assert.True(await seam.WaitForAsync(
                    r => r.Request.ForceNeutralCompare,
                    TimeSpan.FromSeconds(5)),
                "compare must request the neutral frame");

            RawEditParameters neutral = seam.Last(r => r.Request.ForceNeutralCompare).Edit;
            Assert.Equal(0f, neutral.HighlightDiffusion);
            Assert.Equal(0f, neutral.Halation);
            Assert.Equal(0f, neutral.BleachBypass);
            Assert.Equal(0f, neutral.Fade);
        }

        private static void AssertClamps(
            PhotoEditorViewModel vm,
            Action<PhotoEditorViewModel, float> set,
            Func<PhotoEditorViewModel, float> get,
            Func<RawEditParameters, float> field)
        {
            set(vm, -5f);
            Assert.Equal(0f, get(vm));
            Assert.Equal(0f, field(vm.SelectedPhoto!.EditParameters));

            set(vm, 150f);
            Assert.Equal(100f, get(vm));
            Assert.Equal(100f, field(vm.SelectedPhoto!.EditParameters));
        }

        private static string PathWithExtension() => Path.Combine(Path.GetTempPath(), $"fujify_optical_{Guid.NewGuid():N}.RAF");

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
