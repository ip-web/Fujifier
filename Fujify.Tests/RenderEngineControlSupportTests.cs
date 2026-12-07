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
    /// S18: the capability table is the single source of truth for what
    /// each engine honors. A field the engine does not honor must not
    /// reach the edit it is sent, and switching back must keep every
    /// value and re-enable the control.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Fast")]
    public class RenderEngineControlSupportTests
    {
        // Camera-engine-only recipe fields: never sent to an editor render
        // engine (see RecipeSchemaNoOpTests), so they are outside the editor
        // control catalog.
        private static readonly HashSet<string> CameraOnlyFields = new(StringComparer.Ordinal)
        {
            "Tonality",
            "Flash",
            "Bloom",
            "SoftLight",
            "Dispersion",
            "AddedNoise",
            "LowRes",
            "SrgbSharpness",
            "LutOverdrive",
            "SkinAdjustment"
        };

        [Fact]
        public void CatalogCoversEverySettableEditField()
        {
            var covered = EditControlCatalog.All
                .SelectMany(d => d.Fields)
                .ToHashSet(StringComparer.Ordinal);

            var missing = typeof(RawEditParameters)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite)
                .Select(p => p.Name)
                .Where(name => !covered.Contains(name) && !CameraOnlyFields.Contains(name))
                .ToList();

            Assert.True(missing.Count == 0,
                "RawEditParameters fields missing from the control catalog: " +
                string.Join(", ", missing));
        }

        [Fact]
        public async Task GreyCardReportsOnlyItsMappedGroups()
        {
            if (!GreyCardNative.IsAvailable) return;
            await using var engine = new GreyCardRenderEngine();
            RenderEngineControls controls = engine.Capabilities.Controls;

            Assert.True(controls.UsesNativeDetailControls);

            Assert.True(controls.IsEnabled(EditControlGroup.Light));
            Assert.True(controls.IsEnabled(EditControlGroup.WhiteBalance));
            Assert.True(controls.IsEnabled(EditControlGroup.WbFineShift));
            Assert.True(controls.IsEnabled(EditControlGroup.ColorGlobal));
            Assert.True(controls.IsEnabled(EditControlGroup.FilmSimulation));
            Assert.True(controls.IsEnabled(EditControlGroup.Geometry));
            Assert.True(controls.IsApproximate(EditControlGroup.ColorMixer));
            Assert.True(controls.IsEnabled(EditControlGroup.Detail));
            Assert.True(controls.IsApproximate(EditControlGroup.Defringe));
            Assert.True(controls.IsApproximate(EditControlGroup.Sharpen));
            Assert.True(controls.IsApproximate(EditControlGroup.NoiseReduction));
            Assert.True(controls.IsApproximate(EditControlGroup.Dehaze));
            Assert.True(controls.IsApproximate(EditControlGroup.ColorGrading));
            Assert.True(controls.IsApproximate(EditControlGroup.Grayscale));
            Assert.True(controls.IsApproximate(EditControlGroup.GeometryKeystone));
            Assert.True(controls.IsApproximate(EditControlGroup.ToneCurve));
            Assert.True(controls.IsApproximate(EditControlGroup.Vignette));
            Assert.True(controls.IsApproximate(EditControlGroup.Grain));
            Assert.True(controls.IsApproximate(EditControlGroup.MonoFilter));
            Assert.True(controls.IsApproximate(EditControlGroup.ColorChrome));
            Assert.True(controls.IsApproximate(EditControlGroup.LensCorrection));
            Assert.True(controls.IsApproximate(EditControlGroup.CustomLut));
            Assert.True(controls.IsEnabled(EditControlGroup.Masks));
            Assert.True(controls.IsEnabled(EditControlGroup.Retouch));
            Assert.True(controls.IsEnabled(EditControlGroup.OpticalEffects));
            Assert.True(controls.IsEnabled(EditControlGroup.DynamicRange));
            Assert.True(controls.IsEnabled(EditControlGroup.Calibration));
            Assert.True(controls.IsEnabled(EditControlGroup.PointColor));

            foreach (EditControlGroup group in new[]
                     {
                         EditControlGroup.SharpenDetail,
                         EditControlGroup.NoiseDetail,
                         EditControlGroup.ColorNoise,
                         EditControlGroup.HotPixels,
                         EditControlGroup.GeometryFine,
                         EditControlGroup.LensBlur
                     })
            {
                Assert.False(controls.IsEnabled(group), $"{group} should be unsupported on GreyCard.");
                Assert.False(string.IsNullOrWhiteSpace(controls.Get(group).Reason),
                    $"{group} should report a reason.");
            }
        }

        [Fact]
        public void FujifyReportsEveryGroup()
        {
            var controls = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine())
                .Capabilities.Controls;
            Assert.False(controls.UsesNativeDetailControls);
            foreach (EditControlGroup group in Enum.GetValues<EditControlGroup>())
            {
                Assert.True(controls.IsEnabled(group), $"{group} should be supported on Fujify.");
            }
        }

        [Fact]
        public void UnsupportedGroupsDoNotChangeTheGreyCardEdit()
        {
            string baseline = GreyCardEditMapper.ToJson(NeutralEdit());
            RenderEngineControls grey = GreyCardEditControls.Controls;

            foreach (EditControlDefinition definition in EditControlCatalog.All)
            {
                if (grey.IsEnabled(definition.Group)) continue;

                var edit = NeutralEdit();
                Mutate(definition.Group, edit);

                string mapped = GreyCardEditMapper.ToJson(edit);
                Assert.True(baseline == mapped,
                    $"{definition.Group} changed the edit sent to GreyCard:\n{baseline}\n{mapped}");
            }
        }

        [Fact]
        public void MappedGroupsDoChangeTheGreyCardEdit()
        {
            string baseline = GreyCardEditMapper.ToJson(NeutralEdit());
            RenderEngineControls grey = GreyCardEditControls.Controls;

            foreach (EditControlGroup group in new[]
                     {
                         EditControlGroup.Light,
                         EditControlGroup.WhiteBalance,
                         EditControlGroup.ColorGlobal,
                         EditControlGroup.ColorMixer,
                         EditControlGroup.FilmSimulation,
                         EditControlGroup.CustomLut,
                         EditControlGroup.Geometry,
                         EditControlGroup.DynamicRange,
                         EditControlGroup.Calibration,
                         EditControlGroup.PointColor,
                         EditControlGroup.Detail,
                         EditControlGroup.Defringe,
                         EditControlGroup.Sharpen,
                         EditControlGroup.NoiseReduction,
                         EditControlGroup.Dehaze,
                         EditControlGroup.ColorGrading,
                         EditControlGroup.Grayscale,
                         EditControlGroup.GeometryKeystone,
                         EditControlGroup.ToneCurve,
                         EditControlGroup.Vignette,
                         EditControlGroup.Grain,
                         EditControlGroup.MonoFilter,
                         EditControlGroup.ColorChrome,
                         EditControlGroup.LensCorrection
                     })
            {
                Assert.True(grey.IsEnabled(group), $"{group} should be enabled.");
                var edit = NeutralEdit();
                Mutate(group, edit);
                Assert.True(baseline != GreyCardEditMapper.ToJson(edit),
                    $"{group} should change the edit sent to GreyCard.");
            }
        }

        [Fact]
        public void UnsupportedFieldsAreClearedOnACopyAndKeptInTheOriginal()
        {
            var edit = NeutralEdit();
            edit.SharpenDetail = 70f;
            edit.WbShiftRed = 4;

            RawEditParameters cleared = EditControlCatalog.ClearUnsupported(
                edit, GreyCardEditControls.Controls);

            // The copy has the unsupported values back at their defaults.
            string baseline = GreyCardEditMapper.ToJson(NeutralEdit());
            Assert.Equal(baseline, GreyCardEditMapper.ToJson(cleared, 0f));

            // The caller's edit keeps every value for a switch back.
            Assert.Equal(70f, edit.SharpenDetail);
            Assert.Equal(4, edit.WbShiftRed);

            // Fujify enables the same groups again.
            var fujify = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine())
                .Capabilities.Controls;
            Assert.True(fujify.IsEnabled(EditControlGroup.Detail));
            Assert.True(fujify.IsEnabled(EditControlGroup.DynamicRange));
        }

        [Fact]
        public void MappedSceneControlsKeepTheirValuesOnACopy()
        {
            var edit = NeutralEdit();
            edit.Dehaze = 60f;
            edit.ConvertToGrayscale = true;
            edit.GrayscaleMix.Blue = 40f;
            edit.ColorGrading.Shadows = new GradingWheel(30f, 40f, 0f);
            edit.ColorChrome = EffectStrength.Strong;
            edit.ColorChromeBlue = EffectStrength.Weak;

            RawEditParameters cleared = EditControlCatalog.ClearUnsupported(
                edit, GreyCardEditControls.Controls);

            Assert.Equal(60f, cleared.Dehaze);
            Assert.True(cleared.ConvertToGrayscale);
            Assert.Equal(40f, cleared.GrayscaleMix.Blue);
            Assert.Equal(40f, cleared.ColorGrading.Shadows.Saturation);
            Assert.Equal(EffectStrength.Strong, cleared.ColorChrome);
            Assert.Equal(EffectStrength.Weak, cleared.ColorChromeBlue);
        }

        [Fact]
        public void AcrosFilterOnlyChangesTheEditWithTheAcrosProfile()
        {
            var acros = NeutralEdit();
            acros.FilmProfile = FilmProfileId.Acros;
            acros.MonoFilter = MonoColorFilter.Red;
            Assert.Contains("\"mono_filter\":1", GreyCardEditMapper.ToJson(acros), StringComparison.Ordinal);

            var acrosNoFilter = NeutralEdit();
            acrosNoFilter.FilmProfile = FilmProfileId.Acros;
            Assert.DoesNotContain("mono_filter", GreyCardEditMapper.ToJson(acrosNoFilter), StringComparison.Ordinal);

            var provia = NeutralEdit();
            provia.MonoFilter = MonoColorFilter.Red;
            Assert.DoesNotContain("mono_filter", GreyCardEditMapper.ToJson(provia), StringComparison.Ordinal);
        }

        [Fact]
        public async Task ViewModel_DisablesUnsupportedControlsAndReportsUnappliedValues()
        {
            if (!GreyCardNative.IsAvailable) return;
            string dir = Path.Combine(Path.GetTempPath(), $"fujify_s18_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                var greySettings = new SettingsService(Path.Combine(dir, "grey.json"));
                greySettings.Settings.EditorRenderEngine = "GreyCard";
                var greyVm = new PhotoEditorViewModel(
                    new NoopDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: greySettings);

                Assert.Equal("GreyCard", greyVm.ActiveRenderEngineName);
                Assert.True(greyVm.IsRenderEngineLimited);
                Assert.True(greyVm.Controls.DetailEnabled);
                Assert.True(greyVm.Controls.DetailApproximate);
                Assert.True(greyVm.Controls.UsesNativeDetailControls);
                Assert.True(greyVm.Controls.DefringeEnabled);
                Assert.True(greyVm.Controls.SharpenEnabled);
                Assert.True(greyVm.Controls.NoiseReductionEnabled);
                Assert.False(greyVm.Controls.SharpenDetailEnabled);
                Assert.False(greyVm.Controls.NoiseDetailEnabled);
                Assert.False(greyVm.Controls.ColorNoiseEnabled);
                Assert.False(greyVm.Controls.HotPixelsEnabled);
                Assert.True(greyVm.Controls.DehazeEnabled);
                Assert.True(greyVm.Controls.ColorGradingEnabled);
                Assert.True(greyVm.Controls.GrayscaleEnabled);
                Assert.True(greyVm.Controls.GeometryKeystoneEnabled);
                Assert.True(greyVm.Controls.MonoFilterEnabled);
                Assert.True(greyVm.Controls.ColorChromeEnabled);
                Assert.False(greyVm.Controls.GeometryFineEnabled);
                Assert.True(greyVm.Controls.GrainEnabled);
                Assert.True(greyVm.Controls.IsApproximate(EditControlGroup.ToneCurve));
                Assert.True(greyVm.Controls.IsApproximate(EditControlGroup.Vignette));
                Assert.True(greyVm.Controls.IsApproximate(EditControlGroup.Grain));
                Assert.True(greyVm.Controls.IsApproximate(EditControlGroup.Dehaze));
                Assert.True(greyVm.Controls.IsApproximate(EditControlGroup.ColorGrading));
                Assert.True(greyVm.Controls.IsApproximate(EditControlGroup.Grayscale));
                Assert.True(greyVm.Controls.ColorMixerApproximate);
                Assert.DoesNotContain("Grain", greyVm.EngineLimitationsSummary, StringComparison.Ordinal);
                Assert.DoesNotContain("Tone curve", greyVm.EngineLimitationsSummary, StringComparison.Ordinal);
                Assert.DoesNotContain("Dehaze", greyVm.EngineLimitationsSummary, StringComparison.Ordinal);
                Assert.DoesNotContain("Color grading", greyVm.EngineLimitationsSummary, StringComparison.Ordinal);
                Assert.DoesNotContain("Black & white", greyVm.EngineLimitationsSummary, StringComparison.Ordinal);
                Assert.DoesNotContain("Color Chrome", greyVm.EngineLimitationsSummary, StringComparison.Ordinal);

                string raw = Path.Combine(dir, "shot.ARW");
                File.WriteAllBytes(raw, Array.Empty<byte>());
                greyVm.OpenPaths([raw], selectFirst: true);
                Assert.NotNull(greyVm.SelectedPhoto);
                greyVm.SelectedPhoto!.EditParameters.Texture = 60f;
                greyVm.SelectedPhoto.EditParameters.SharpenDetail = 70f;
                greyVm.SelectedPhoto.EditParameters.Halation = 30f;
                greyVm.RefreshUnappliedControls();

                greyVm.SelectedPhoto.EditParameters.FilmProfile = FilmProfileId.Acros;
                Assert.True(greyVm.MonoFilterAvailable);
                greyVm.SelectedPhoto.EditParameters.FilmProfile = FilmProfileId.Provia;
                Assert.False(greyVm.MonoFilterAvailable);

                Assert.True(greyVm.HasUnappliedControls);
                Assert.DoesNotContain("Texture, clarity & structure", greyVm.UnappliedControlsSummary, StringComparison.Ordinal);
                Assert.Contains("Sharpen detail", greyVm.UnappliedControlsSummary, StringComparison.Ordinal);
                Assert.DoesNotContain("Optical effects", greyVm.UnappliedControlsSummary, StringComparison.Ordinal);

                var fujiSettings = new SettingsService(Path.Combine(dir, "fuji.json"));
                fujiSettings.Settings.EditorRenderEngine = "Fujify";
                var fujiVm = new PhotoEditorViewModel(
                    new NoopDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: fujiSettings);

                Assert.Equal("Fujify", fujiVm.ActiveRenderEngineName);
                Assert.False(fujiVm.IsRenderEngineLimited);
                Assert.False(fujiVm.Controls.UsesNativeDetailControls);
                Assert.True(fujiVm.Controls.DetailEnabled);
                Assert.True(fujiVm.Controls.DynamicRangeEnabled);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task ViewModel_ShowsGreyCardMigrationNotice()
        {
            if (!GreyCardNative.IsAvailable) return;
            string dir = Path.Combine(Path.GetTempPath(), $"fujify_s37_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                var settings = new SettingsService(Path.Combine(dir, "grey.json"));
                settings.Settings.EditorRenderEngine = "GreyCard";
                var vm = new PhotoEditorViewModel(
                    new NoopDialogService(), new ThumbnailService(), new MetadataService(),
                    settingsService: settings);

                string raw = Path.Combine(dir, "shot.ARW");
                File.WriteAllBytes(raw, Array.Empty<byte>());
                vm.OpenPaths(new[] { raw }, selectFirst: true);
                Assert.NotNull(vm.SelectedPhoto);

                vm.SelectedPhoto!.EditParameters.SharpenDetail = 70f;
                vm.SelectedPhoto.EditParameters.Sharpness = 50f;
                vm.SelectedPhoto.EditParameters.NoiseReduction = 30f;
                vm.SelectedPhoto.EditParameters.GrainAmount = 40f;
                vm.RefreshGreyCardMigrationNotice();

                Assert.True(vm.IsGreyCardMigrationNoticeVisible);
                Assert.Contains("SharpenDetail", vm.GreyCardMigrationNoticeText, StringComparison.Ordinal);
                Assert.Contains("Sharpness", vm.GreyCardMigrationNoticeText, StringComparison.Ordinal);
                Assert.Contains("NoiseReduction", vm.GreyCardMigrationNoticeText, StringComparison.Ordinal);
                Assert.Contains("GrainAmount", vm.GreyCardMigrationNoticeText, StringComparison.Ordinal);

                vm.DismissGreyCardMigrationNoticeCommand.Execute(null);
                Assert.True(settings.Settings.EditorGreyCardMigrationNoticeDismissed);
                Assert.False(vm.IsGreyCardMigrationNoticeVisible);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        private static RawEditParameters NeutralEdit() => new()
        {
            FilmProfile = FilmProfileId.Provia,
            LutStrength = 100f
        };

        private static void Mutate(EditControlGroup group, RawEditParameters edit)
        {
            switch (group)
            {
                case EditControlGroup.Light: edit.ExposureEv = 1f; break;
                case EditControlGroup.WhiteBalance:
                    edit.WhiteBalance = WhiteBalancePreset.Custom;
                    edit.TemperatureKelvin = 6500f;
                    edit.Tint = 10f;
                    break;
                case EditControlGroup.ColorGlobal: edit.Saturation = 20f; break;
                case EditControlGroup.ColorMixer:
                    edit.ColorMixer.SetBand(3, new HslBandAdjustment(10f, 20f, 10f));
                    break;
                case EditControlGroup.FilmSimulation: edit.FilmProfile = FilmProfileId.Velvia; break;
                case EditControlGroup.Geometry: edit.Rotation90Steps = 1; break;
                case EditControlGroup.WbFineShift: edit.WbShiftRed = 5; break;
                case EditControlGroup.DynamicRange: edit.DynamicRange = 400; break;
                case EditControlGroup.Detail: edit.Texture = 50f; break;
                case EditControlGroup.Defringe: edit.Defringe = 40f; break;
                case EditControlGroup.Sharpen:
                    edit.GreyCardSharpenAmount = 100f;
                    edit.GreyCardSharpenRadius = 2f;
                    edit.GreyCardSharpenThreshold = 5f;
                    break;
                case EditControlGroup.SharpenDetail: edit.SharpenDetail = 70f; break;
                case EditControlGroup.NoiseReduction:
                    edit.GreyCardNoiseEnabled = true;
                    edit.GreyCardNoiseStrength = 2f;
                    break;
                case EditControlGroup.NoiseDetail: edit.NoiseReductionDetail = 70f; break;
                case EditControlGroup.ColorNoise: edit.ColorNoiseReduction = 70f; break;
                case EditControlGroup.HotPixels: edit.RemoveHotPixels = false; break;
                case EditControlGroup.Dehaze: edit.Dehaze = 50f; break;
                case EditControlGroup.ColorChrome: edit.ColorChrome = EffectStrength.Weak; break;
                case EditControlGroup.ToneCurve:
                    edit.CurveRgb = [new(0f, 0f), new(0.5f, 0.25f), new(1f, 1f)];
                    break;
                case EditControlGroup.PointColor:
                    edit.PointColors.Add(new PointColorTarget { HueShift = 20f });
                    break;
                case EditControlGroup.ColorGrading:
                    edit.ColorGrading.Shadows = new GradingWheel(30f, 0.5f, 0.1f);
                    break;
                case EditControlGroup.Calibration: edit.Calibration.RedSaturation = 20f; break;
                case EditControlGroup.Grayscale: edit.ConvertToGrayscale = true; break;
                case EditControlGroup.CustomLut:
                    edit.FilmProfile = FilmProfileId.CustomLut;
                    edit.CustomLutId = "test";
                    break;
                case EditControlGroup.MonoFilter:
                    edit.FilmProfile = FilmProfileId.Acros;
                    edit.MonoFilter = MonoColorFilter.Red;
                    break;
                case EditControlGroup.Vignette: edit.Vignette = -50f; break;
                case EditControlGroup.Grain:
                    edit.GreyCardGrainAmount = 1f;
                    edit.GreyCardGrainKind = GrainKind.Tabular;
                    break;
                case EditControlGroup.OpticalEffects: edit.Halation = 50f; break;
                case EditControlGroup.GeometryFine: edit.PerspectiveRotate = 5f; break;
                case EditControlGroup.GeometryKeystone: edit.StraightenAngleDeg = 5f; break;
                case EditControlGroup.LensCorrection:
                    edit.LensCorrectionMode = LensCorrectionMode.Manual;
                    edit.LensManualDistortion = 20f;
                    break;
                case EditControlGroup.Masks: edit.Masks.Add(new ImageMask()); break;
                case EditControlGroup.Retouch: edit.Spots.Add(new SpotAdjustment()); break;
                case EditControlGroup.LensBlur: edit.LensBlur.Enabled = true; break;
            }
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