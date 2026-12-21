using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using SkiaSharp;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class PhotoEditorTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public PhotoEditorTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "test_files")) &&
                    File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        [Fact]
        public void FLog2Encode_ReferencePoints_MatchFujifilmSpec()
        {
            // Per Fujifilm F-Log2 Data Sheet v1.1:
            // 0% reflection -> 0.092864
            // 18% middle gray -> ~0.391
            // 90% white -> ~0.5571
            float black = FLog2ColorPipeline.EncodeFLog2(0f);
            float gray18 = FLog2ColorPipeline.EncodeFLog2(0.18f);
            float white90 = FLog2ColorPipeline.EncodeFLog2(0.90f);

            Assert.InRange(black, 0.092f, 0.0935f);
            Assert.InRange(gray18, 0.388f, 0.394f);
            Assert.InRange(white90, 0.555f, 0.560f);

            // Continuity around cut point 0.000889
            float below = FLog2ColorPipeline.EncodeFLog2(0.000888f);
            float above = FLog2ColorPipeline.EncodeFLog2(0.000890f);
            Assert.InRange(MathF.Abs(above - below), 0f, 0.001f);
        }

        [Fact]
        public void LinearSrgbToFGamut_PreservesD65WhiteAndPrimaries()
        {
            FLog2ColorPipeline.LinearSrgbToFGamut(1f, 1f, 1f, out float fr, out float fg, out float fb);
            Assert.InRange(fr, 0.99999f, 1.00001f);
            Assert.InRange(fg, 0.99999f, 1.00001f);
            Assert.InRange(fb, 0.99999f, 1.00001f);

            FLog2ColorPipeline.LinearSrgbToFGamut(0f, 0f, 0f, out fr, out fg, out fb);
            Assert.Equal(0f, fr);
            Assert.Equal(0f, fg);
            Assert.Equal(0f, fb);
        }

        [Fact]
        public void TetrahedralLutSampling_IdentityCube_IsExact()
        {
            int n = 65;
            float[] data = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            {
                for (int g = 0; g < n; g++)
                {
                    for (int r = 0; r < n; r++)
                    {
                        int idx = ((b * n + g) * n + r) * 3;
                        data[idx] = r / 64f;
                        data[idx + 1] = g / 64f;
                        data[idx + 2] = b / 64f;
                    }
                }
            }

            var lut = new LutCube3D(n, data);
            FLog2ColorPipeline.SampleTetrahedral(lut, 0.25f, 0.61f, 0.83f, out float or, out float og, out float ob);

            Assert.InRange(or, 0.2499f, 0.2501f);
            Assert.InRange(og, 0.6099f, 0.6101f);
            Assert.InRange(ob, 0.8299f, 0.8301f);
        }

        [Fact]
        public void WhiteBalanceMath_BradfordAdaptation_BehavesConsistently()
        {
            float[] identity = WhiteBalanceMath.BuildAdaptationMatrix(5500f, 0f, 5500f, 0f);
            Assert.Equal(1f, identity[0], 4);
            Assert.Equal(1f, identity[4], 4);
            Assert.Equal(1f, identity[8], 4);

            // Warmer target Kelvin should increase Red gain relative to Blue
            float[] warm = WhiteBalanceMath.BuildAdaptationMatrix(5500f, 0f, 7500f, 0f);
            float warmR = warm[0] + warm[1] + warm[2];
            float warmB = warm[6] + warm[7] + warm[8];
            Assert.True(warmR > warmB, $"Expected warmer R ({warmR}) > B ({warmB})");

            // Cooler target Kelvin should increase Blue gain relative to Red
            float[] cool = WhiteBalanceMath.BuildAdaptationMatrix(5500f, 0f, 3500f, 0f);
            float coolR = cool[0] + cool[1] + cool[2];
            float coolB = cool[6] + cool[7] + cool[8];
            Assert.True(coolB > coolR, $"Expected cooler B ({coolB}) > R ({coolR})");
        }

        [Fact]
        public void OfficialLutService_ParseCube_AndRejectTamperedFile()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lut_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("TITLE \"Test\"");
                sb.AppendLine("LUT_3D_SIZE 65");
                for (int i = 0; i < 65 * 65 * 65; i++)
                {
                    sb.AppendLine("0.5 0.5 0.5");
                }
                byte[] bytes = Encoding.ASCII.GetBytes(sb.ToString());
                var parsed = OfficialLutService.ParseCube(bytes);
                Assert.Equal(65, parsed.Size);
                Assert.Equal(65 * 65 * 65 * 3, parsed.Data.Length);

                // Write tampered provia.cube and ensure SHA-256 verification rejects it
                File.WriteAllBytes(Path.Combine(tempDir, "provia.cube"), bytes);
                var svc = new OfficialLutService(tempDir);
                Assert.Throws<InvalidDataException>(() => svc.LoadLut(FilmProfileId.Provia));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void OfficialLutService_RealInstalledLuts_VerifyIfPresent()
        {
            var svc = new OfficialLutService();
            if (!svc.AreAllOfficialLutsInstalled())
            {
                return;
            }

            foreach (var spec in OfficialLutService.OfficialSpecs)
            {
                var cube = svc.LoadLut(spec.Id);
                Assert.Equal(65, cube.Size);
                Assert.Equal(65 * 65 * 65 * 3, cube.Data.Length);
            }
        }

        [Fact]
        public void OfficialLutService_InstallFromZip_ExtractsVerifiesAndRejectsInvalidArchive()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lut_zip_{Guid.NewGuid():N}");
            string targetDir = Path.Combine(tempDir, "installed");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. Corrupt/incomplete archive must be rejected
                string badZip = Path.Combine(tempDir, "bad.zip");
                using (var archive = ZipFile.Open(badZip, ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("GFX_ETERNA55_FLog2_3D-LUT_Ver110/65grid/Provia.cube");
                    using var s = entry.Open();
                    using var w = new StreamWriter(s, Encoding.ASCII);
                    w.Write("not a valid lut");
                }

                var targetSvc = new OfficialLutService(targetDir);
                Assert.Throws<InvalidDataException>(() => targetSvc.InstallFromZipOrFolder(badZip));

                // 2. If real LUTs are installed locally, round-trip pack them into a Fujifilm-style ZIP and verify installation
                var localSvc = new OfficialLutService();
                if (localSvc.AreAllOfficialLutsInstalled())
                {
                    string goodZip = Path.Combine(tempDir, "GFX_ETERNA55_FLog2_3D-LUT_Ver110.zip");
                    using (var archive = ZipFile.Open(goodZip, ZipArchiveMode.Create))
                    {
                        foreach (var spec in OfficialLutService.OfficialSpecs)
                        {
                            string? resolved = localSvc.ResolveLutFilePath(spec.Id);
                            Assert.NotNull(resolved);
                            var entry = archive.CreateEntry(spec.ArchiveEntryPath);
                            using var src = File.OpenRead(resolved!);
                            using var dst = entry.Open();
                            src.CopyTo(dst);
                        }
                    }

                    string installedPath = targetSvc.InstallFromZipOrFolder(goodZip);
                    Assert.Equal(targetDir, installedPath);
                    Assert.True(targetSvc.AreAllOfficialLutsInstalled());
                    foreach (var spec in OfficialLutService.OfficialSpecs)
                    {
                        var cube = targetSvc.LoadLut(spec.Id);
                        Assert.Equal(65, cube.Size);
                    }
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void MainViewModel_EditorNavigationAndCommands_SwitchModesAndOpenFile()
        {
            Localization.LocalizationManager.Instance.SetLanguage("en");
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vm_nav_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string dummyRaw = Path.Combine(tempDir, "sample.ARW");
                File.WriteAllBytes(dummyRaw, Array.Empty<byte>());

                var settings = new TestSettingsService();
                var vm = new MainViewModel(settingsService: settings);

                Assert.False(vm.IsPhotoEditorActive);
                Assert.NotNull(vm.PhotoEditor);

                vm.SelectEditorModeCommand.Execute(null);
                Assert.True(vm.IsPhotoEditorActive);
                Assert.Contains("F-Log2", vm.HeaderSubtitleText);

                vm.SelectBatchModeCommand.Execute(null);
                Assert.False(vm.IsPhotoEditorActive);

                var fileItem = new FileItem { FilePath = dummyRaw, Status = "Pending" };
                vm.Files.Add(fileItem);
                vm.OpenInPhotoEditorCommand.Execute(fileItem);

                Assert.True(vm.IsPhotoEditorActive);
                Assert.True(vm.PhotoEditor.HasPhotos);
                Assert.Single(vm.PhotoEditor.Photos);
                Assert.Equal(dummyRaw, vm.PhotoEditor.SelectedPhoto?.FilePath);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task PhotoEditorViewModel_RecipeCopyPasteAndReset_WorksInMemory()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_editor_vm_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "shot1.ARW");
                string raw2 = Path.Combine(tempDir, "shot2.RAF");
                File.WriteAllBytes(raw1, Array.Empty<byte>());
                File.WriteAllBytes(raw2, Array.Empty<byte>());

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService());

                vm.OpenPaths([raw1, raw2], selectFirst: true);
                Assert.Equal(2, vm.Photos.Count);
                Assert.NotNull(vm.SelectedPhoto);

                vm.ExposureEv = 1.25f;
                vm.Contrast = 24f;
                vm.Tint = -12f;
                vm.Highlights = -45f;
                vm.DynamicRange = DynamicRangeChoice.Dr200;
                vm.Grain = EffectStrength.Strong;

                vm.CopyRecipeCommand.Execute(null);
                vm.ResetAllCommand.Execute(null);
                Assert.Equal(0f, vm.ExposureEv);
                Assert.Equal(0f, vm.Contrast);
                Assert.Equal(0f, vm.Highlights);
                Assert.Equal(DynamicRangeChoice.Dr100, vm.DynamicRange);
                Assert.Equal(EffectStrength.Off, vm.Grain);

                vm.SelectedPhoto = vm.Photos[1];
                vm.PasteRecipeCommand.Execute(null);
                Assert.Equal(1.25f, vm.ExposureEv, 2);
                Assert.Equal(24f, vm.Contrast, 2);
                Assert.Equal(-12f, vm.Tint, 2);
                Assert.Equal(-45f, vm.Highlights, 2);
                Assert.Equal(DynamicRangeChoice.Dr200, vm.DynamicRange);
                Assert.Equal(EffectStrength.Strong, vm.Grain);

                vm.ToggleCompareCommand.Execute(null);
                Assert.True(vm.IsComparingOriginal);
                Assert.True(vm.IsFitZoom);
                vm.Zoom100Command.Execute(null);
                Assert.False(vm.IsFitZoom);
                Assert.Equal(1.0, vm.ZoomLevel, 3);
                vm.ZoomFitCommand.Execute(null);
                Assert.True(vm.IsFitZoom);
                Assert.True(vm.IsFullResolutionPreview);

                await Task.CompletedTask;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void PhotoEditorViewModel_ModesAndUndoRedoReset_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_modes_undo_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "recipe_test.ARW");
                File.WriteAllBytes(raw1, Array.Empty<byte>());

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService());

                vm.OpenPaths([raw1], selectFirst: true);
                Assert.True(vm.IsFullEditorMode);
                Assert.False(vm.IsFilmRecipeMode);
                Assert.False(vm.CanUndo);
                Assert.False(vm.CanRedo);

                // Switch to Film Recipe mode and verify stepped Fuji controls sync cleanly
                vm.SetEditorModeCommand.Execute("FilmRecipe");
                Assert.True(vm.IsFilmRecipeMode);
                Assert.False(vm.IsFullEditorMode);
                Assert.All(vm.VisibleFilmOptions, opt => Assert.True(opt.RequiresOfficialLut));

                vm.FujiHighlightTone = -1.5; // maps to -37.5 Highlights
                Assert.Equal(-37.5f, vm.Highlights, 1);

                vm.FujiShadowTone = 2.0; // Fuji +2 shadow = deeper shadows (-50 Shadows)
                Assert.Equal(-50f, vm.Shadows, 1);

                vm.WbShiftRed = 3;
                vm.WbShiftBlue = -4;
                Assert.True(vm.CanUndo);

                // Reset All must clear all edits AND be undoable via Undo (Ctrl+Z)
                vm.ResetAllCommand.Execute(null);
                Assert.Equal(0, vm.WbShiftRed);
                Assert.Equal(0, vm.WbShiftBlue);
                Assert.Equal(0f, vm.Highlights);
                Assert.Equal(0f, vm.Shadows);
                Assert.True(vm.CanUndo);

                // Ctrl+Z Undo restores pre-Reset state
                vm.UndoCommand.Execute(null);
                Assert.Equal(3, vm.WbShiftRed);
                Assert.Equal(-4, vm.WbShiftBlue);
                Assert.Equal(-37.5f, vm.Highlights, 1);
                Assert.Equal(-50f, vm.Shadows, 1);
                Assert.True(vm.CanRedo);

                // Redo re-applies Reset
                vm.RedoCommand.Execute(null);
                Assert.Equal(0, vm.WbShiftRed);
                Assert.Equal(0f, vm.Highlights);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void LensfunNative_SearchMatchAndManualCorrection_TransformsPixelsCleanly()
        {
            if (!TestRequirements.Native(_output, "DngLab", DngLabNative.IsAvailable, DngLabNative.LoadError)) return;
            var profiles = DngLabNative.SearchLensfunProfiles("35mm", "Sony");
            Assert.NotEmpty(profiles);

            // Fuzzy camera + lens match from bundled Lensfun database
            var first = profiles[0];
            var match = DngLabNative.MatchLensfunProfile("Sony", "ILCE-7M3", first.Model);
            Assert.True(match.CropFactor >= 0.99f);
            Assert.True(match.Matched);
            Assert.Equal(first.Model, match.LensModel);

            // Uniform gray patch for vignette gain verification without grid interpolation aliasing
            const int w = 64, h = 64;
            var pixels = new float[w * h * 3];
            Array.Fill(pixels, 0.35f);
            var raw = new DecodedLinearRaw(
                pixels, w, h,
                [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f, 1, false);

            var edit = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Manual,
                LensCropFactor = 1.0f,
                LensFocalLengthMm = 35f,
                LensAperture = 2.8f,
                LensManualDistortion = 55f,
                LensManualVignette = 70f,
                LensConstrainCrop = true
            };

            var corrected = RenderSupport.ApplyOpticalLensCorrectionIfEnabled(raw, edit, out _);
            Assert.Equal(w, corrected.Width);
            Assert.Equal(h, corrected.Height);
            Assert.NotSame(raw.Pixels, corrected.Pixels);

            // Corner pixel should be brightened by positive manual vignette compensation while center stays close to baseline
            float cornerBefore = raw.Pixels[0];
            float cornerAfter = corrected.Pixels[0];
            int centerIdx = ((h / 2) * w + (w / 2)) * 3;
            Assert.True(float.IsFinite(cornerAfter) && cornerAfter >= 0f);
            Assert.True(cornerAfter > cornerBefore + 0.05f, $"Expected brightened corner, before={cornerBefore}, after={cornerAfter}");
            Assert.InRange(corrected.Pixels[centerIdx], 0.33f, 0.37f);

            // Auto profile application test
            var autoEdit = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Auto,
                LensProfileMaker = match.LensMaker,
                LensProfileModel = match.LensModel,
                LensCropFactor = match.CropFactor,
                LensFocalLengthMm = 35f,
                LensAperture = 2.8f,
                LensFixDistortion = true,
                LensFixChromaticAberration = true,
                LensFixVignetting = true,
                LensConstrainCrop = true
            };
            var autoCorrected = RenderSupport.ApplyOpticalLensCorrectionIfEnabled(raw, autoEdit, out _);
            Assert.Equal(w, autoCorrected.Width);
            Assert.Equal(h, autoCorrected.Height);
        }

        [Fact]
        public void LensfunNative_UnknownLens_LeavesPixelsAndWarns()
        {
            if (!TestRequirements.Native(_output, "DngLab", DngLabNative.IsAvailable, DngLabNative.LoadError)) return;
            const int w = 32, h = 24;
            var pixels = new float[w * h * 3];
            Array.Fill(pixels, 0.2f);
            var raw = new DecodedLinearRaw(
                pixels, w, h,
                [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f, 1, false);
            var edit = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Auto,
                LensProfileMaker = "No Such Maker",
                LensProfileModel = "Definitely Not A Lens 999mm",
                LensCropFactor = 1.0f,
                LensFocalLengthMm = 35f,
                LensAperture = 2.8f,
                LensFixDistortion = true,
                LensFixChromaticAberration = true,
                LensFixVignetting = true
            };

            var corrected = RenderSupport.ApplyOpticalLensCorrectionIfEnabled(raw, edit, out string? warning);

            Assert.Same(raw, corrected);
            Assert.False(string.IsNullOrWhiteSpace(warning));
        }

        [Fact]
        public void PhotoEditorViewModel_HistogramVisibility_CurveChannels_AndLensModes_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_curve_lens_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "test.ARW");
                File.WriteAllBytes(raw1, Array.Empty<byte>());

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService());

                vm.OpenPaths([raw1], selectFirst: true);

                // Histogram follows Full Editor mode only
                Assert.True(vm.IsFullEditorMode);
                vm.SetEditorModeCommand.Execute("FilmRecipe");
                Assert.False(vm.IsFullEditorMode);
                vm.SetEditorModeCommand.Execute("FullEditor");
                Assert.True(vm.IsFullEditorMode);

                // Tone Curve channel selection, point mutation, Undo, Reset
                Assert.True(vm.IsCurveRgb);
                vm.SetCurveChannelCommand.Execute("Blue");
                Assert.True(vm.IsCurveBlue);
                Assert.False(vm.IsCurveRgb);

                vm.UpdateActiveCurvePoints([new(0f, 0f), new(0.5f, 0.72f), new(1f, 1f)]);
                Assert.Equal(3, vm.ActiveCurvePoints.Count);
                Assert.True(vm.CanUndo);

                vm.ResetCurveCommand.Execute(null);
                Assert.Equal(2, vm.ActiveCurvePoints.Count);

                vm.UndoCommand.Execute(null);
                Assert.Equal(3, vm.ActiveCurvePoints.Count);

                // Lens correction modes & Lensfun search (defaults to Auto)
                Assert.True(vm.IsLensAuto);
                Assert.True(vm.IsLensEnabled);
                vm.SetLensCorrectionModeCommand.Execute("Off");
                Assert.True(vm.IsLensOff);
                Assert.False(vm.IsLensEnabled);
                vm.SetLensCorrectionModeCommand.Execute("Manual");
                Assert.True(vm.IsLensManual);
                Assert.True(vm.IsLensEnabled);

                vm.LensProfileSearchQuery = "Sigma";
                Assert.NotEmpty(vm.FilteredLensProfiles);
                vm.SelectedLensProfile = vm.FilteredLensProfiles[0];
                Assert.Equal(vm.FilteredLensProfiles[0].Model, vm.SelectedPhoto!.EditParameters.LensProfileModel);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void PreferencesEditorTab_CompactViewSetting_SavesAndUpdatesPhotoEditorViewModel()
        {
            Localization.LocalizationManager.Instance.SetLanguage("en");
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_compact_pref_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var settingsService = new SettingsService(settingsPath);
                Assert.False(settingsService.Settings.EditorCompactView);

                var mainVm = new MainViewModel(settingsService: settingsService);
                Assert.False(mainVm.PhotoEditor.IsCompactView);

                var prefVm = new PreferencesViewModel(settingsService);
                Assert.False(prefVm.IsEditorTabSelected);
                prefVm.SelectEditorTabCommand.Execute(null);
                Assert.True(prefVm.IsEditorTabSelected);
                Assert.Equal("Editor", prefVm.CurrentSectionTitle);

                prefVm.EditorCompactView = true;
                prefVm.SaveCommand.Execute(null);

                Assert.True(settingsService.Settings.EditorCompactView);

                // Reloading settings from disk preserves EditorCompactView
                var reloaded = new SettingsService(settingsPath);
                Assert.True(reloaded.Settings.EditorCompactView);

                // MainViewModel.RefreshSettings updates PhotoEditor.IsCompactView immediately
                mainVm.RefreshSettings();
                Assert.True(mainVm.PhotoEditor.IsCompactView);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void SliderDoubleClickDefaultResolver_MapsStandardAndAsShotTags()
        {
            Assert.Equal(0.0, Views.PhotoEditorView.ResolveSliderDefaultValue(null, 4850.0, -7.0));
            Assert.Equal(100.0, Views.PhotoEditorView.ResolveSliderDefaultValue("100", 4850.0, -7.0));
            Assert.Equal(95.0, Views.PhotoEditorView.ResolveSliderDefaultValue("95", 4850.0, -7.0));
            Assert.Equal(4850.0, Views.PhotoEditorView.ResolveSliderDefaultValue("AsShotK", 4850.0, -7.0));
            Assert.Equal(-7.0, Views.PhotoEditorView.ResolveSliderDefaultValue("AsShotTint", 4850.0, -7.0));
        }

        [Fact]
        public void PhotoEditorView_UndoRedoShortcutGuard_LeavesTextInputAndModalsAlone()
        {
            Assert.True(Views.PhotoEditorView.ShouldHandleUndoRedo(isTextInputSource: false, isEditorModalOpen: false));
            Assert.False(Views.PhotoEditorView.ShouldHandleUndoRedo(isTextInputSource: true, isEditorModalOpen: false));
            Assert.False(Views.PhotoEditorView.ShouldHandleUndoRedo(isTextInputSource: false, isEditorModalOpen: true));
            Assert.False(Views.PhotoEditorView.ShouldHandleUndoRedo(isTextInputSource: true, isEditorModalOpen: true));

            Assert.False(Views.PhotoEditorView.IsTextInputSource(null));
            Assert.False(Views.PhotoEditorView.IsTextInputSource("not a visual"));
        }

        [Fact]
        public void PhotoEditorView_PanGesture_IsOwnedByOnePointerAndResets()
        {
            var gesture = new Views.PhotoEditorView.ViewportPanGesture();
            Assert.True(gesture.TryBegin(7, new Avalonia.Point(100, 100), panX: 12.0, panY: -4.0));
            Assert.True(gesture.IsPointerDown);
            Assert.False(gesture.IsPanning);
            Assert.True(gesture.IsActivePointer(7));
            Assert.False(gesture.IsActivePointer(8));

            // Below the 3px drag threshold the gesture is armed but does not pan yet.
            Assert.False(gesture.TryUpdate(7, new Avalonia.Point(102, 101), 3.0, out double panX, out double panY));
            Assert.False(gesture.IsPanning);
            Assert.Equal(12.0, panX);
            Assert.Equal(-4.0, panY);

            // A second finger cannot overwrite the first finger's origin.
            Assert.False(gesture.TryBegin(8, new Avalonia.Point(500, 500), 999.0, 999.0));
            Assert.Equal(7, gesture.PointerId);
            Assert.False(gesture.TryUpdate(8, new Avalonia.Point(600, 600), 3.0, out _, out _));
            Assert.Equal(new Avalonia.Point(100, 100), gesture.StartPoint);

            Assert.True(gesture.TryUpdate(7, new Avalonia.Point(110, 94), 3.0, out panX, out panY));
            Assert.True(gesture.IsPanning);
            Assert.Equal(22.0, panX);
            Assert.Equal(-10.0, panY);

            // Lifting/ending another pointer must not end the active pan.
            Assert.True(gesture.IsPointerDown);
            Assert.False(gesture.End(8));
            Assert.True(gesture.IsPointerDown);

            Assert.True(gesture.End(7));
            Assert.False(gesture.IsPointerDown);
            Assert.False(gesture.IsPanning);
            Assert.Equal(-1, gesture.PointerId);
            Assert.False(gesture.TryUpdate(7, new Avalonia.Point(130, 80), 3.0, out _, out _));

            // A fresh pointer starts a fresh gesture.
            Assert.True(gesture.TryBegin(9, new Avalonia.Point(20, 30), panX: 0.0, panY: 0.0));
            gesture.Reset();
            Assert.False(gesture.IsPointerDown);
            Assert.False(gesture.IsActivePointer(9));
        }

        [Fact]
        public void PhotoEditorView_PanFitAnchorZoomAndRoiMath_WorkCleanly()
        {
            // Fit scale: letterboxed fit, crop-mode padding, and both clamps.
            Assert.Equal(2.45, Views.PhotoEditorView.ComputeFitScale(1000, 800, 400, 300, isCropMode: false), 5);
            Assert.Equal(2.36, Views.PhotoEditorView.ComputeFitScale(1000, 800, 400, 300, isCropMode: true), 5);
            Assert.Equal(0.05, Views.PhotoEditorView.ComputeFitScale(100, 100, 4000, 3000, isCropMode: false), 5);
            Assert.Equal(6.0, Views.PhotoEditorView.ComputeFitScale(1000, 800, 10, 10, isCropMode: false), 5);
            Assert.Equal(1.0, Views.PhotoEditorView.ComputeFitScale(1000, 800, 0, 300, isCropMode: false), 5);

            // B1-003: 100% means one image pixel per device pixel, so the DIP
            // transform scale is the zoom divided by the render scaling.
            Assert.Equal(1.0, Views.PhotoEditorView.ComputeDipScale(1.0, 1.0), 5);
            Assert.Equal(0.5, Views.PhotoEditorView.ComputeDipScale(1.0, 2.0), 5);
            Assert.Equal(2.0, Views.PhotoEditorView.ComputeDipScale(1.0, 0.5), 5);
            Assert.Equal(1.0, Views.PhotoEditorView.ComputeDipScale(2.0, 2.0), 5);
            Assert.Equal(1.0, Views.PhotoEditorView.ComputeDipScale(1.0, double.NaN), 5);
            Assert.Equal(1.0, Views.PhotoEditorView.ComputeZoomLevel(0.5, 2.0), 5);

            // B1-005: the pinch scale is cumulative, so it multiplies the start scale.
            Assert.Equal(1.5, Views.PhotoEditorView.ComputePinchDipScale(1.0, 1.5), 5);
            Assert.Equal(0.75, Views.PhotoEditorView.ComputePinchDipScale(0.5, 1.5), 5);
            Assert.Equal(0.5, Views.PhotoEditorView.ComputePinchDipScale(0.5, double.NaN), 5);

            // Smaller-than-viewport images are centred.
            double panX = 123, panY = -456;
            Views.PhotoEditorView.ClampPanOffset(1000, 800, 400, 300, 1.0, ref panX, ref panY);
            Assert.Equal(300.0, panX, 5);
            Assert.Equal(250.0, panY, 5);

            // Larger images clamp to their edges (never past the viewport).
            panX = 50;
            panY = -500;
            Views.PhotoEditorView.ClampPanOffset(1000, 800, 2000, 1000, 1.0, ref panX, ref panY);
            Assert.Equal(0.0, panX, 5);
            Assert.Equal(-200.0, panY, 5);

            panX = -5000;
            panY = 5000;
            Views.PhotoEditorView.ClampPanOffset(1000, 800, 2000, 1000, 1.0, ref panX, ref panY);
            Assert.Equal(-1000.0, panX, 5);
            Assert.Equal(0.0, panY, 5);

            // Anchor zoom keeps the image point under the anchor fixed.
            double anchorX = 123.5, anchorY = 77.25;
            double oldPanX = -40.0, oldPanY = 12.0, oldScale = 1.5, newScale = 2.75;
            var zoomed = Views.PhotoEditorView.ComputeAnchoredZoomPan(
                anchorX, anchorY, oldPanX, oldPanY, oldScale, newScale);
            Assert.Equal((anchorX - oldPanX) / oldScale, (anchorX - zoomed.PanX) / newScale, 8);
            Assert.Equal((anchorY - oldPanY) / oldScale, (anchorY - zoomed.PanY) / newScale, 8);

            var unchanged = Views.PhotoEditorView.ComputeAnchoredZoomPan(
                anchorX, anchorY, oldPanX, oldPanY, oldScale, oldScale);
            Assert.Equal(oldPanX, unchanged.PanX, 8);
            Assert.Equal(oldPanY, unchanged.PanY, 8);

            var degenerate = Views.PhotoEditorView.ComputeAnchoredZoomPan(
                anchorX, anchorY, oldPanX, oldPanY, 0.0, newScale);
            Assert.Equal(oldPanX, degenerate.PanX, 8);
            Assert.Equal(oldPanY, degenerate.PanY, 8);

            // ROI derivation: pan/zoom window clipped to the image bounds.
            var full = Views.PhotoEditorView.ComputeViewportRoi(1000, 800, 4000, 3000, -100, -100, 1.0);
            Assert.Equal(100, full.X);
            Assert.Equal(100, full.Y);
            Assert.Equal(1000, full.Width);
            Assert.Equal(800, full.Height);

            double fitScale = Views.PhotoEditorView.ComputeFitScale(1000, 800, 400, 300, isCropMode: false);
            double fitPanX = (1000 - 400 * fitScale) * 0.5;
            double fitPanY = (800 - 300 * fitScale) * 0.5;
            var fitted = Views.PhotoEditorView.ComputeViewportRoi(
                1000, 800, 400, 300, fitPanX, fitPanY, fitScale);
            Assert.Equal(0, fitted.X);
            Assert.Equal(0, fitted.Y);
            Assert.Equal(400, fitted.Width);
            Assert.Equal(300, fitted.Height);

            var subset = Views.PhotoEditorView.ComputeViewportRoi(1000, 800, 4000, 3000, -300, -200, 4.0);
            Assert.Equal(75, subset.X);
            Assert.Equal(50, subset.Y);
            Assert.Equal(250, subset.Width);
            Assert.Equal(200, subset.Height);
        }

        [Fact]
        public void ToneCurveControl_SanitizesUnsortedDensePointsAndGuardsDragClamp()
        {
            var normal = new[]
            {
                new ToneCurvePoint(0f, 0f),
                new ToneCurvePoint(0.5f, 0.72f),
                new ToneCurvePoint(1f, 1f)
            };
            var unchanged = Views.ToneCurveControl.SanitizeCurvePoints(normal);
            Assert.Equal(3, unchanged.Count);
            for (int i = 0; i < normal.Length; i++) Assert.Equal(normal[i], unchanged[i]);

            var fallback = Views.ToneCurveControl.SanitizeCurvePoints(null);
            Assert.Equal(2, fallback.Count);
            Assert.Equal(new ToneCurvePoint(0f, 0f), fallback[0]);
            Assert.Equal(new ToneCurvePoint(1f, 1f), fallback[1]);

            var sorted = Views.ToneCurveControl.SanitizeCurvePoints(new[]
            {
                new ToneCurvePoint(1f, 1f),
                new ToneCurvePoint(0.75f, 0.8f),
                new ToneCurvePoint(0f, 0f)
            });
            Assert.Equal(3, sorted.Count);
            Assert.Equal(0f, sorted[0].X);
            Assert.Equal(0.75f, sorted[1].X);
            Assert.Equal(1f, sorted[2].X);

            var cleaned = Views.ToneCurveControl.SanitizeCurvePoints(new[]
            {
                new ToneCurvePoint(0f, 0f),
                new ToneCurvePoint(0.5f, 0.5f),
                new ToneCurvePoint(0.505f, 0.51f),
                new ToneCurvePoint(0.51f, 0.52f),
                new ToneCurvePoint(0.99f, 0.99f),
                new ToneCurvePoint(1f, 1f),
                new ToneCurvePoint(float.NaN, 0.2f)
            });
            Assert.True(cleaned.Count >= 2);
            Assert.Equal(0f, cleaned[0].X);
            Assert.Equal(1f, cleaned[^1].X);
            for (int i = 1; i < cleaned.Count; i++)
            {
                Assert.True(cleaned[i].X - cleaned[i - 1].X >= 0.015f - 1e-5f,
                    $"points {i - 1} and {i} are closer than the minimum spacing");
            }

            // A legacy dense middle point has no room; clamp to the midpoint instead of throwing.
            Assert.False(Views.ToneCurveControl.TryClampToneCurveDragX(0.51f, 0.5f, 0.52f, out float middle));
            Assert.Equal(0.51f, middle, 3);

            Assert.True(Views.ToneCurveControl.TryClampToneCurveDragX(0.6f, 0.5f, 0.8f, out float clamped));
            Assert.Equal(0.6f, clamped, 3);
            Assert.True(Views.ToneCurveControl.TryClampToneCurveDragX(0f, 0.5f, 0.8f, out float lower));
            Assert.Equal(0.515f, lower, 3);
        }

        [Fact]
        public void GlassBlurDrawOp_ComparesEveryRenderField()
        {
            var bounds = new Avalonia.Rect(0, 0, 120, 64);
            var corner = new Avalonia.CornerRadius(16);
            var tint = Avalonia.Media.Color.FromArgb(200, 20, 30, 40);
            var rim = Avalonia.Media.Color.FromArgb(30, 255, 255, 255);

            var baseline = new Fujify.Controls.GlassBlurBackdrop.GlassBlurDrawOp(
                bounds, corner, 20f, 1.35f, tint, rim);
            var equal = new Fujify.Controls.GlassBlurBackdrop.GlassBlurDrawOp(
                bounds, corner, 20f, 1.35f, tint, rim);

            Assert.True(baseline.Equals(equal));
            Assert.True(equal.Equals(baseline));
            Assert.False(baseline.Equals(null));

            Assert.False(baseline.Equals(new Fujify.Controls.GlassBlurBackdrop.GlassBlurDrawOp(
                new Avalonia.Rect(0, 0, 121, 64), corner, 20f, 1.35f, tint, rim)));
            Assert.False(baseline.Equals(new Fujify.Controls.GlassBlurBackdrop.GlassBlurDrawOp(
                bounds, new Avalonia.CornerRadius(17), 20f, 1.35f, tint, rim)));
            Assert.False(baseline.Equals(new Fujify.Controls.GlassBlurBackdrop.GlassBlurDrawOp(
                bounds, corner, 21f, 1.35f, tint, rim)));
            Assert.False(baseline.Equals(new Fujify.Controls.GlassBlurBackdrop.GlassBlurDrawOp(
                bounds, corner, 20f, 1.4f, tint, rim)));
            Assert.False(baseline.Equals(new Fujify.Controls.GlassBlurBackdrop.GlassBlurDrawOp(
                bounds, corner, 20f, 1.35f, Avalonia.Media.Color.FromArgb(201, 20, 30, 40), rim)));
            Assert.False(baseline.Equals(new Fujify.Controls.GlassBlurBackdrop.GlassBlurDrawOp(
                bounds, corner, 20f, 1.35f, tint, Avalonia.Media.Color.FromArgb(31, 255, 255, 255))));
        }

        [Fact]
        public void FilmSimulationDropdownAndMiniatureBrowser_DownsamplesAndSyncsSelection()
        {
            const int srcW = 320, srcH = 200;
            var pixels = new float[srcW * srcH * 3];
            for (int i = 0; i < srcW * srcH; i++)
            {
                pixels[i * 3] = 0.4f;
                pixels[i * 3 + 1] = 0.25f;
                pixels[i * 3 + 2] = 0.1f;
            }
            var srcRaw = new DecodedLinearRaw(
                pixels, srcW, srcH,
                [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f, 1, false);

            var tiny = RenderSupport.DownsampleLinearRaw(srcRaw, maxEdge: 112);
            Assert.Equal(112, tiny.Width);
            Assert.Equal(70, tiny.Height);
            Assert.InRange(tiny.Pixels[0], 0.39f, 0.41f);
            Assert.InRange(tiny.Pixels[1], 0.24f, 0.26f);
            Assert.InRange(tiny.Pixels[2], 0.09f, 0.11f);

            var vm = new PhotoEditorViewModel(
                new TestDialogService(),
                new ThumbnailService(),
                new MetadataService());

            Assert.NotNull(vm.SelectedFilmOption);
            Assert.False(vm.IsFilmBrowserExpanded);

            vm.IsFilmBrowserExpanded = true;
            Assert.True(vm.IsFilmBrowserExpanded);

            var neutralOpt = vm.FilmOptions.First(o => o.Id == FilmProfileId.Neutral);
            vm.SelectedFilmOption = neutralOpt;
            Assert.Equal(FilmProfileId.Neutral, vm.FilmProfile);
            Assert.Equal(FilmProfileId.Neutral, vm.SelectedFilmOption?.Id);

            vm.FilmProfile = FilmProfileId.FLog2Flat;
            Assert.Equal(FilmProfileId.FLog2Flat, vm.SelectedFilmOption?.Id);
        }

        [Fact]
        public void MainViewModel_RemembersLastOpenWorkspace_AcrossRestart()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_last_view_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var settings1 = new SettingsService(settingsPath);
                var vm1 = new MainViewModel(settingsService: settings1);
                Assert.False(vm1.IsPhotoEditorActive);

                // Switch to Editor mode -> persisted as "Editor"
                vm1.SelectEditorModeCommand.Execute(null);
                Assert.True(vm1.IsPhotoEditorActive);
                Assert.Equal("Editor", settings1.Settings.LastWorkspaceMode);

                // Relaunch with fresh SettingsService + MainViewModel -> opens in Editor view
                var settings2 = new SettingsService(settingsPath);
                var vm2 = new MainViewModel(settingsService: settings2);
                Assert.True(vm2.IsPhotoEditorActive);

                // Switch back to Batch/Convert view -> persisted as "Batch"
                vm2.SelectBatchModeCommand.Execute(null);
                Assert.False(vm2.IsPhotoEditorActive);

                var settings3 = new SettingsService(settingsPath);
                var vm3 = new MainViewModel(settingsService: settings3);
                Assert.False(vm3.IsPhotoEditorActive);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void SavedRecipes_SaveApplyPersistAndDelete_WorksLikeLightroomPresets()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_saved_recipes_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                string raw1 = Path.Combine(tempDir, "shot1.ARW");
                string raw2 = Path.Combine(tempDir, "shot2.RAF");
                File.WriteAllBytes(raw1, Array.Empty<byte>());
                File.WriteAllBytes(raw2, Array.Empty<byte>());

                var settings1 = new SettingsService(settingsPath);
                var vm1 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings1);

                vm1.OpenPaths([raw1, raw2], selectFirst: true);
                vm1.ExposureEv = 0.8f;
                vm1.Contrast = 30f;
                vm1.Saturation = -15f;
                vm1.FilmProfile = FilmProfileId.Neutral;

                vm1.ToggleSaveRecipePromptCommand.Execute(null);
                Assert.True(vm1.IsSaveRecipePromptOpen);
                vm1.NewRecipeName = "Muted Mood";
                vm1.ConfirmSaveRecipeCommand.Execute(null);

                Assert.False(vm1.IsSaveRecipePromptOpen);
                // The three seeded film-stock presets plus the saved recipe.
                Assert.Equal(4, vm1.SavedRecipes.Count);
                Assert.Equal("Muted Mood", vm1.SavedRecipes[0].Name);
                Assert.True(vm1.SavedRecipes[0].IsActive);

                // Reload in fresh SettingsService + ViewModel -> saved recipe is persisted
                var settings2 = new SettingsService(settingsPath);
                var vm2 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings2);

                Assert.Equal(4, vm2.SavedRecipes.Count);
                Assert.Equal("Muted Mood", vm2.SavedRecipes[0].Name);

                vm2.OpenPaths([raw2], selectFirst: true);
                vm2.SelectedPhoto!.AsShotKelvin = 4900f;
                vm2.SelectedPhoto!.AsShotTint = 4f;

                // Applying preset updates look, preserves photo's AsShot WB, and supports Undo
                vm2.ApplySavedRecipeCommand.Execute(vm2.SavedRecipes[0]);
                Assert.Equal(0.8f, vm2.ExposureEv, 2);
                Assert.Equal(30f, vm2.Contrast, 2);
                Assert.Equal(-15f, vm2.Saturation, 2);
                Assert.Equal(FilmProfileId.Neutral, vm2.FilmProfile);
                Assert.Equal(4900f, vm2.TemperatureKelvin, 1);
                Assert.True(vm2.CanUndo);

                vm2.UndoCommand.Execute(null);
                Assert.Equal(0f, vm2.ExposureEv, 2);
                Assert.Equal(0f, vm2.Contrast, 2);

                // Deleting preset removes it and persists removal
                vm2.DeleteSavedRecipeCommand.Execute(vm2.SavedRecipes[0]);
                Assert.Equal(3, vm2.SavedRecipes.Count);

                var settings3 = new SettingsService(settingsPath);
                Assert.Equal(3, settings3.Settings.SavedRecipes.Count);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void PhotoCatalogService_AdaptsCrossPlatformPathsAndPersistsEdits()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_catalog_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // Cross-platform default path resolves cleanly for active OS
                string defaultPath = PhotoCatalogService.GetDefaultCatalogFilePath();
                Assert.EndsWith("editor-catalog.json", defaultPath, StringComparison.OrdinalIgnoreCase);

                // Cross-platform path normalization & mount-root stripping
                Assert.Equal("Trips/Japan/DSC0001.ARW",
                    PhotoCatalogService.ExtractVolumeRelativePath(@"D:\Trips\Japan\DSC0001.ARW"));
                Assert.Equal("Trips/Japan/DSC0001.ARW",
                    PhotoCatalogService.ExtractVolumeRelativePath("/Volumes/SDCard/Trips/Japan/DSC0001.ARW"));
                Assert.Equal("Trips/Japan/DSC0001.ARW",
                    PhotoCatalogService.ExtractVolumeRelativePath("/media/alice/SDCard/Trips/Japan/DSC0001.ARW"));
                Assert.Equal("Trips/Japan/DSC0001.ARW",
                    PhotoCatalogService.ExtractVolumeRelativePath("/storage/emulated/0/Trips/Japan/DSC0001.ARW"));

                string userPic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "sample.RAF");
                Assert.Equal("~/Pictures/sample.RAF", PhotoCatalogService.NormalizePortablePath(userPic));

                // Save edits via PhotoEditorViewModel + custom SettingsService -> persisted in editor-catalog.json
                string settingsPath = Path.Combine(tempDir, "settings.json");
                string photoDir = Path.Combine(tempDir, "Shoot2026");
                Directory.CreateDirectory(photoDir);
                string photoPath = Path.Combine(photoDir, "DSC0042.ARW");
                File.WriteAllBytes(photoPath, new byte[128]);

                var settings1 = new SettingsService(settingsPath);
                var vm1 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings1);

                vm1.OpenPaths([photoPath], selectFirst: true);
                vm1.ExposureEv = 1.4f;
                vm1.Contrast = 28f;
                vm1.Saturation = -12f;
                vm1.UpdateActiveCurvePoints([new(0f, 0f), new(0.5f, 0.68f), new(1f, 1f)]);
                vm1.CatalogService.FlushSave();

                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");
                Assert.True(File.Exists(catalogPath));

                // Reopen in fresh ViewModel -> edits auto-restored from catalog
                var settings2 = new SettingsService(settingsPath);
                var vm2 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings2);

                vm2.OpenPaths([photoPath], selectFirst: true);
                Assert.Equal(1.4f, vm2.ExposureEv, 2);
                Assert.Equal(28f, vm2.Contrast, 2);
                Assert.Equal(-12f, vm2.Saturation, 2);
                Assert.Equal(3, vm2.SelectedPhoto!.EditParameters.CurveRgb.Count);
                Assert.True(vm2.SelectedPhoto.HasRestoredFromCatalog);

                // Cross-platform lookup: catalog saved with a Linux/macOS path resolves on Windows by VolumeRelativePath + size
                string crossCatalogPath = Path.Combine(tempDir, "cross-catalog.json");
                File.WriteAllText(crossCatalogPath, """
                {
                  "FormatVersion": 1,
                  "LastPlatform": "macOS",
                  "Entries": [
                    {
                      "PortablePath": "/Volumes/CameraCard/Shoot2026/DSC0042.ARW",
                      "VolumeRelativePath": "Shoot2026/DSC0042.ARW",
                      "FileName": "DSC0042.ARW",
                      "FileSizeBytes": 128,
                      "LastPlatform": "macOS",
                      "EditParameters": {
                        "ExposureEv": -0.75,
                        "Clarity": 22.0
                      }
                    }
                  ]
                }
                """);

                var crossCatalog = new PhotoCatalogService(crossCatalogPath);
                Assert.True(crossCatalog.TryGetParameters(photoPath, out var crossParams));
                Assert.NotNull(crossParams);
                Assert.Equal(-0.75f, crossParams!.ExposureEv, 2);
                Assert.Equal(22f, crossParams.Clarity, 2);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void PhotoCatalogService_IndexPreservesLookupPrecedence()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_catalog_index_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string photoDir = Path.Combine(tempDir, "Shoot");
                Directory.CreateDirectory(photoDir);

                string exactPath = Path.Combine(photoDir, "Exact.ARW");
                string casePath = Path.Combine(photoDir, "Case.ARW");
                string volPath = Path.Combine(photoDir, "Vol.ARW");
                string namePath = Path.Combine(photoDir, "Name.ARW");
                string ambPath = Path.Combine(photoDir, "Amb.ARW");
                string dupPath = Path.Combine(photoDir, "Dup.ARW");
                File.WriteAllBytes(exactPath, new byte[100]);
                File.WriteAllBytes(casePath, new byte[100]);
                File.WriteAllBytes(volPath, new byte[50]);
                File.WriteAllBytes(namePath, new byte[42]);
                File.WriteAllBytes(ambPath, new byte[22]);
                File.WriteAllBytes(dupPath, new byte[7]);

                string exactPortable = PhotoCatalogService.NormalizePortablePath(exactPath);
                string casePortable = PhotoCatalogService.NormalizePortablePath(casePath).ToUpperInvariant();
                string volRel = PhotoCatalogService.ExtractVolumeRelativePath(volPath);
                string ambRel = PhotoCatalogService.ExtractVolumeRelativePath(ambPath);

                var document = new PhotoCatalogDocument
                {
                    LastPlatform = "macOS",
                    Entries =
                    [
                        // Exact portable path wins over every fuzzier match.
                        new CatalogPhotoEntry { PortablePath = exactPortable, EditParameters = new RawEditParameters { ExposureEv = 1f } },
                        new CatalogPhotoEntry { PortablePath = exactPortable.ToUpperInvariant(), EditParameters = new RawEditParameters { ExposureEv = 2f } },
                        new CatalogPhotoEntry { PortablePath = "/elsewhere/Exact.ARW", VolumeRelativePath = PhotoCatalogService.ExtractVolumeRelativePath(exactPath), EditParameters = new RawEditParameters { ExposureEv = 3f } },
                        new CatalogPhotoEntry { PortablePath = "/other/Exact.ARW", VolumeRelativePath = "other/Exact.ARW", FileName = "Exact.ARW", FileSizeBytes = 100, EditParameters = new RawEditParameters { ExposureEv = 4f } },
                        // Case-insensitive portable path when the exact case does not exist.
                        new CatalogPhotoEntry { PortablePath = casePortable, EditParameters = new RawEditParameters { ExposureEv = 5f } },
                        // Volume-relative match before filename+size.
                        new CatalogPhotoEntry { PortablePath = "/elsewhere/Vol.ARW", VolumeRelativePath = volRel, FileName = "Vol.ARW", FileSizeBytes = 50, EditParameters = new RawEditParameters { ExposureEv = 6f } },
                        // Unique filename+size when neither path matches.
                        new CatalogPhotoEntry { PortablePath = "/elsewhere/Name.ARW", VolumeRelativePath = "elsewhere/Name.ARW", FileName = "Name.ARW", FileSizeBytes = 42, EditParameters = new RawEditParameters { ExposureEv = 7f } },
                        // Ambiguous volume-relative path resolves by size.
                        new CatalogPhotoEntry { PortablePath = "/a/Amb.ARW", VolumeRelativePath = ambRel, FileName = "Amb.ARW", FileSizeBytes = 11, EditParameters = new RawEditParameters { ExposureEv = 8f } },
                        new CatalogPhotoEntry { PortablePath = "/b/Amb.ARW", VolumeRelativePath = ambRel, FileName = "Amb.ARW", FileSizeBytes = 22, EditParameters = new RawEditParameters { ExposureEv = 9f } },
                        // Ambiguous filename+size must not match at all.
                        new CatalogPhotoEntry { PortablePath = "/a/Dup.ARW", VolumeRelativePath = "a/Dup.ARW", FileName = "Dup.ARW", FileSizeBytes = 7, EditParameters = new RawEditParameters { ExposureEv = 10f } },
                        new CatalogPhotoEntry { PortablePath = "/b/Dup.ARW", VolumeRelativePath = "b/Dup.ARW", FileName = "Dup.ARW", FileSizeBytes = 7, EditParameters = new RawEditParameters { ExposureEv = 11f } },
                    ]
                };

                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");
                File.WriteAllText(catalogPath, JsonSerializer.Serialize(document));

                var service = new PhotoCatalogService(catalogPath);

                Assert.True(service.TryGetParameters(exactPath, out var exact, 100));
                Assert.Equal(1f, exact!.ExposureEv);

                Assert.True(service.TryGetParameters(casePath, out var caseInsensitive, 100));
                Assert.Equal(5f, caseInsensitive!.ExposureEv);

                Assert.True(service.TryGetParameters(volPath, out var volumeRelative, 50));
                Assert.Equal(6f, volumeRelative!.ExposureEv);

                Assert.True(service.TryGetParameters(namePath, out var byName, 42));
                Assert.Equal(7f, byName!.ExposureEv);

                Assert.True(service.TryGetParameters(ambPath, out var ambiguousVolume, 22));
                Assert.Equal(9f, ambiguousVolume!.ExposureEv);

                Assert.False(service.TryGetParameters(dupPath, out _, 7));

                // Upsert must update the indexes in place, not append a duplicate entry.
                service.UpsertEntry(exactPath, new RawEditParameters { ExposureEv = 12f });
                service.FlushSave();
                var reloaded = new PhotoCatalogService(catalogPath);
                Assert.True(reloaded.TryGetParameters(exactPath, out var updated, 100));
                Assert.Equal(12f, updated!.ExposureEv);
                Assert.True(reloaded.TryGetParameters(volPath, out var volAfterUpsert, 50));
                Assert.Equal(6f, volAfterUpsert!.ExposureEv);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task PhotoCatalogService_DebouncesTheSaveUntilFlush()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_catalog_debounce_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");
                string photoPath = Path.Combine(tempDir, "DSC0100.ARW");
                File.WriteAllBytes(photoPath, new byte[64]);

                var service = new PhotoCatalogService(catalogPath);
                var delayStarted = new TaskCompletionSource<TimeSpan>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationToken capturedToken = default;
                service.SaveDelay = (delay, ct) =>
                {
                    capturedToken = ct;
                    delayStarted.TrySetResult(delay);
                    return Task.Delay(Timeout.Infinite, ct);
                };

                service.UpsertEntry(photoPath, new RawEditParameters { ExposureEv = 2f });

                TimeSpan observed = await delayStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(TimeSpan.FromMilliseconds(1500), observed);
                Assert.False(File.Exists(catalogPath));

                service.FlushSave();

                Assert.True(capturedToken.IsCancellationRequested);
                Assert.True(File.Exists(catalogPath));
                var reloaded = new PhotoCatalogService(catalogPath);
                Assert.True(reloaded.TryGetParameters(photoPath, out var restored));
                Assert.Equal(2f, restored!.ExposureEv);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ToneCurveControl_MeasureOverride_EnforcesSquareAspectRatio()
        {
            var ctrl = new Fujify.Views.ToneCurveControl();
            ctrl.Measure(new Avalonia.Size(264, 500));
            Assert.Equal(264, ctrl.DesiredSize.Width, 1);
            Assert.Equal(264, ctrl.DesiredSize.Height, 1);
        }

        [Fact]
        public void ImageExportEncoders_Tiff16_And_JpegAuthor_WriteExpectedHeadersAndMetadata()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_enc_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. 16-bit RGB TIFF with Author (Artist tag)
                string tiffPath = Path.Combine(tempDir, "sample.tif");
                float[] rgb = new float[]
                {
                    1.0f, 0.0f, 0.0f,  0.0f, 1.0f, 0.0f,
                    0.0f, 0.0f, 1.0f,  0.5f, 0.5f, 0.5f
                };
                ImageExportEncoders.WriteRgb16Tiff(rgb, 2, 2, tiffPath, "Henri Cartier-Bresson");
                Assert.True(File.Exists(tiffPath));
                byte[] tiffBytes = File.ReadAllBytes(tiffPath);
                Assert.True(tiffBytes.Length > 32);
                Assert.Equal((byte)'I', tiffBytes[0]);
                Assert.Equal((byte)'I', tiffBytes[1]);
                Assert.Equal(42, BitConverter.ToUInt16(tiffBytes, 2));
                string asciiContent = System.Text.Encoding.ASCII.GetString(tiffBytes);
                Assert.Contains("Henri Cartier-Bresson", asciiContent);

                // 2. JPEG EXIF Author injection
                using var bmp = new SkiaSharp.SKBitmap(4, 4);
                bmp.Erase(new SkiaSharp.SKColor(120, 180, 90));
                using var img = SkiaSharp.SKImage.FromBitmap(bmp);
                using var encoded = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                byte[] withAuthor = ImageExportEncoders.InjectJpegExifAuthor(encoded.ToArray(), "Vivian Maier");
                Assert.Equal(0xFF, withAuthor[0]);
                Assert.Equal(0xD8, withAuthor[1]);
                Assert.Equal(0xFF, withAuthor[2]);
                Assert.Equal(0xE1, withAuthor[3]);
                string jpegAscii = System.Text.Encoding.ASCII.GetString(withAuthor);
                Assert.Contains("Exif\0\0", jpegAscii);
                Assert.Contains("Vivian Maier", jpegAscii);

                using var decodedBack = SkiaSharp.SKBitmap.Decode(withAuthor);
                Assert.NotNull(decodedBack);
                Assert.Equal(4, decodedBack!.Width);
                Assert.Equal(4, decodedBack.Height);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ImageExportEncoders_EncodeHeic_WritesValidContainerOnWindows()
        {
            if (!TestRequirements.Platform(_output, "Windows", OperatingSystem.IsWindows())) return;

            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_heic_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string heicPath = Path.Combine(tempDir, "sample.heic");
                int w = 16;
                int h = 16;
                byte[] rgba = new byte[w * h * 4];
                for (int i = 0; i < rgba.Length; i += 4)
                {
                    rgba[i] = 200;
                    rgba[i + 1] = 110;
                    rgba[i + 2] = 60;
                    rgba[i + 3] = 255;
                }

                ImageExportEncoders.EncodeHeic(rgba, w, h, 90, heicPath, "Fujifier Author");
                Assert.True(File.Exists(heicPath));
                byte[] bytes = File.ReadAllBytes(heicPath);
                Assert.True(bytes.Length > 32);
                string boxType = System.Text.Encoding.ASCII.GetString(bytes, 4, 4);
                Assert.Equal("ftyp", boxType);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ImageExportEncoders_WicHeicQuality_ChangesTheEncodedSize()
        {
            if (!TestRequirements.Platform(_output, "Windows", OperatingSystem.IsWindows())) return;

            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_wicq_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                const int w = 128, h = 128;
                byte[] rgba = new byte[w * h * 4];
                uint seed = 12345;
                for (int i = 0; i < w * h; i++)
                {
                    seed = seed * 1664525u + 1013904223u;
                    rgba[i * 4] = (byte)(seed >> 24);
                    rgba[i * 4 + 1] = (byte)(seed >> 16);
                    rgba[i * 4 + 2] = (byte)(seed >> 8);
                    rgba[i * 4 + 3] = 255;
                }

                string low = Path.Combine(tempDir, "q50.heic");
                string high = Path.Combine(tempDir, "q100.heic");
                ImageExportEncoders.WicHeifHelper.EncodeRgbaToHeic(rgba, w, h, 50, low);
                ImageExportEncoders.WicHeifHelper.EncodeRgbaToHeic(rgba, w, h, 100, high);

                long lowSize = new FileInfo(low).Length;
                long highSize = new FileInfo(high).Length;
                Assert.True(lowSize > 0 && highSize > 0);
                Assert.True(highSize > lowSize,
                    $"quality 100 ({highSize} bytes) should be larger than quality 50 ({lowSize} bytes)");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ImageExportEncoders_ExternalHeicToolWithLargeStderr_DoesNotHang()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_heic_pipe_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string script = Path.Combine(tempDir, OperatingSystem.IsWindows() ? "fake-heic.ps1" : "fake-heic.sh");
                string outputPath = Path.Combine(tempDir, "out.heic");
                const int stderrBytes = 1024 * 1024;
                if (OperatingSystem.IsWindows())
                {
                    File.WriteAllText(script,
                        "param([string]$Tmp, [string]$Out)\n" +
                        $"[Console]::Error.Write(('w' * {stderrBytes}))\n" +
                        "[Console]::Error.Flush()\n" +
                        "Copy-Item -LiteralPath $Tmp -Destination $Out\n");
                }
                else
                {
                    File.WriteAllText(script,
                        "#!/bin/sh\n" +
                        $"head -c {stderrBytes} /dev/zero | tr '\\0' w >&2\n" +
                        "cp \"$1\" \"$2\"\n");
                }

                byte[] rgba = new byte[8 * 8 * 4];
                Array.Fill(rgba, (byte)200);
                string tool = OperatingSystem.IsWindows() ? "powershell" : "/bin/sh";
                Func<string, string, string> args = OperatingSystem.IsWindows()
                    ? (tmp, output) => $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -Tmp \"{tmp}\" -Out \"{output}\""
                    : (tmp, output) => $"\"{script}\" \"{tmp}\" \"{output}\"";

                // A short timeout turns a blocked pipe into a fast, clear failure.
                var runner = new ProcessRunner(TimeSpan.FromSeconds(30));
                ImageExportEncoders.EncodeViaTempPngAndTool(
                    rgba, 8, 8, outputPath, tool, args, runner);

                Assert.True(File.Exists(outputPath), "the fake tool should have written its output after logging");
                Assert.True(new FileInfo(outputPath).Length > 0);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void EditorExportSettings_PersistInPreferences_AndSyncToPhotoEditorModal()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_expset_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsSvc = new TestSettingsService();
                var prefs = new PreferencesViewModel(settingsSvc, dialogService: new TestDialogService());

                prefs.EditorExportFormat = "Tiff";
                prefs.EditorExportQuality = 88;
                prefs.EditorExportAuthor = "Fan Ho";
                prefs.EditorExportToSameFolder = false;
                prefs.EditorExportFolder = tempDir;
                prefs.EditorPostExportAction = "OpenFolder";
                prefs.SaveCommand.Execute(null);

                Assert.Equal("Tiff", settingsSvc.Settings.EditorExportFormat);
                Assert.Equal(88, settingsSvc.Settings.EditorExportQuality);
                Assert.Equal("Fan Ho", settingsSvc.Settings.EditorExportAuthor);
                Assert.False(settingsSvc.Settings.EditorExportToSameFolder);
                Assert.Equal(tempDir, settingsSvc.Settings.EditorExportFolder);
                Assert.Equal("OpenFolder", settingsSvc.Settings.EditorPostExportAction);

                string catalogPath = Path.Combine(tempDir, "catalog.json");
                var editor = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settingsSvc,
                    catalogService: new PhotoCatalogService(catalogPath, persistToDisk: false));

                Assert.Equal(PhotoExportFormat.Tiff, editor.ExportFormat);
                Assert.True(editor.IsExportFormatTiff);
                Assert.False(editor.IsLossyExportFormat);
                Assert.Equal(88, editor.ExportJpegQuality);
                Assert.Equal("Fan Ho", editor.ExportAuthor);
                Assert.False(editor.ExportToSameFolder);
                Assert.True(editor.IsCustomExportFolder);
                Assert.Equal(tempDir, editor.ExportFolder);
                Assert.Equal(EditorPostExportAction.OpenFolder, editor.PostExportAction);

                editor.SetExportFormatCommand.Execute("Heic");
                Assert.True(editor.IsExportFormatHeic);
                Assert.True(editor.IsLossyExportFormat);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RawEditParameters_DefaultsToAutoLensCorrection()
        {
            var p = new RawEditParameters();
            Assert.Equal(LensCorrectionMode.Auto, p.LensCorrectionMode);

            p.LensCorrectionMode = LensCorrectionMode.Off;
            p.ResetAdjustments();
            Assert.Equal(LensCorrectionMode.Auto, p.LensCorrectionMode);
        }

        [Fact]
        public void EditorExportSubfolder_PersistsAcrossPreferencesAndPhotoEditor()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_subexp_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsSvc = new TestSettingsService();
                var prefs = new PreferencesViewModel(settingsSvc, dialogService: new TestDialogService());

                prefs.EditorExportCreateSubfolder = true;
                prefs.EditorExportSubfolderName = "Developed/2026";
                prefs.SaveCommand.Execute(null);

                Assert.True(settingsSvc.Settings.EditorExportCreateSubfolder);
                Assert.Equal("Developed2026", settingsSvc.Settings.EditorExportSubfolderName);

                var editor = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settingsSvc,
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false));

                Assert.True(editor.ExportCreateSubfolder);
                Assert.Equal("Developed2026", editor.ExportSubfolderName);
                Assert.Contains("Developed2026", editor.ExportPreviousSummary);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ImageGeometryTransform_RotateStraightenAndCrop_PreserveCleanPixels()
        {
            int w = 40;
            int h = 24;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 3;
                    px[idx] = 0.6f;
                    px[idx + 1] = 0.5f;
                    px[idx + 2] = 0.4f;
                }
            }
            var raw = new DecodedLinearRaw(px, w, h, new[] { 1f, 1f, 1f }, new float[9], 0f, 1, false);
            var p = new RawEditParameters
            {
                Rotation90Steps = 1,
                StraightenAngleDeg = 12f,
                CropLeft = 0.25f,
                CropTop = 0.25f,
                CropWidth = 0.5f,
                CropHeight = 0.5f
            };

            var transformed = ImageGeometryTransform.ApplyTransform(raw, p, applyCrop: true);
            // Rotated 90 deg: 40x24 -> 24x40, then cropped 50% -> 12x20
            Assert.Equal(12, transformed.Width);
            Assert.Equal(20, transformed.Height);
            for (int i = 0; i < transformed.Pixels.Length; i += 3)
            {
                Assert.True(transformed.Pixels[i] > 0.55f);
                Assert.True(transformed.Pixels[i + 1] > 0.45f);
                Assert.True(transformed.Pixels[i + 2] > 0.35f);
            }
        }

        [Fact]
        public void PhotoEditorViewModel_CropRatios_CustomRatio_FlipAndRotate_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_crop_vm_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "crop_test.ARW");
                File.WriteAllBytes(raw1, new byte[64]);

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));
                vm.OpenPaths([raw1], selectFirst: true);

                // Select 1:1 on 3:2 canvas -> normalized width shrinks cleanly to ~2/3
                vm.SetCropAspectPresetCommand.Execute("Ratio1x1");
                Assert.True(vm.IsCrop1x1);
                Assert.InRange(vm.CropWidth, 0.64f, 0.69f);
                Assert.Equal(1.0f, vm.CropHeight, 2);

                // Select 16:9 and flip orientation (Portrait 9:16)
                vm.SetCropAspectPresetCommand.Execute("Ratio16x9");
                Assert.True(vm.IsCrop16x9);
                vm.FlipCropAspectCommand.Execute(null);
                Assert.True(vm.IsCropAspectPortrait);

                // Custom 2.39 : 1 cinema aspect ratio
                vm.SetCropAspectPresetCommand.Execute("Custom");
                Assert.True(vm.IsCropCustom);
                vm.CropCustomWidthRatio = 2.39f;
                vm.CropCustomHeightRatio = 1.0f;
                Assert.True(vm.CropHeight < 0.7f);

                // Rotate 90 CW + Straighten + Reset Crop
                vm.RotateRightCommand.Execute(null);
                Assert.Equal(1, vm.SelectedPhoto!.EditParameters.Rotation90Steps);
                vm.StraightenAngleDeg = -7.5f;
                Assert.Equal(-7.5f, vm.StraightenAngleDeg, 2);

                vm.ResetCropCommand.Execute(null);
                Assert.Equal(0, vm.SelectedPhoto!.EditParameters.Rotation90Steps);
                Assert.Equal(0f, vm.StraightenAngleDeg, 2);
                Assert.Equal(1f, vm.CropWidth, 3);
                Assert.Equal(1f, vm.CropHeight, 3);
                Assert.True(vm.IsCropOriginal);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void PhotoEditorView_CornerRotateHitTestingAndLiveAngleUpdate_WorkCleanly()
        {
            // Crop rect [100..900, 100..700] at 1x scale:
            // Exterior corner area outside rect within 54px -> rotate zone
            Assert.True(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(75, 75), 100, 100, 900, 700, 1.0));
            Assert.True(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(922, 82), 100, 100, 900, 700, 1.0));
            Assert.True(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(80, 725), 100, 100, 900, 700, 1.0));
            Assert.True(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(925, 720), 100, 100, 900, 700, 1.0));

            // Inside rect or directly on corner handle or far outside edge midpoint -> NOT rotate zone
            Assert.False(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(150, 150), 100, 100, 900, 700, 1.0));
            Assert.False(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(95, 95), 100, 100, 900, 700, 1.0));
            Assert.False(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(500, 70), 100, 100, 900, 700, 1.0));

            // Angle wrap normalization across -pi/+pi seam
            double wrapped = Fujify.Views.PhotoEditorView.NormalizeAngleDeltaRad(-Math.PI * 1.9);
            Assert.InRange(wrapped, 0.0, Math.PI);

            // Straighten transform can be skipped in live crop mode so rotated out-of-bounds wings stay visible
            var rotTestSrc = new DecodedLinearRaw(new float[16 * 12 * 3], 16, 12, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var rotEdit = new RawEditParameters { StraightenAngleDeg = 12f };
            Assert.Same(rotTestSrc, ImageGeometryTransform.ApplyTransform(rotTestSrc, rotEdit, applyCrop: false, applyStraighten: false));
            Assert.NotSame(rotTestSrc, ImageGeometryTransform.ApplyTransform(rotTestSrc, rotEdit, applyCrop: false, applyStraighten: true));

            // Live straighten angle update & single-step undo
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_rot_vm_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "rot_test.ARW");
                File.WriteAllBytes(raw1, new byte[] { 1, 2, 3 });

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));
                vm.OpenPaths([raw1], selectFirst: true);

                vm.BeginRotateInteraction();
                vm.SetStraightenAngleLive(12.5f);
                vm.SetStraightenAngleLive(60f); // clamped at +45
                Assert.Equal(45f, vm.StraightenAngleDeg, 2);
                vm.CommitRotateInteraction(angleChanged: true);

                Assert.True(vm.CanUndo);
                vm.UndoCommand.Execute(null);
                Assert.Equal(0f, vm.StraightenAngleDeg, 2);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void LutPromptAndSettingsIntegration_MatchInstalledStateCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lut_ui_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.PromptLutSetupIfMissing();
                if (!vm.AreLutsInstalled)
                {
                    Assert.True(vm.IsLutSetupOpen);
                }
                else
                {
                    Assert.False(vm.IsLutSetupOpen);
                }

                var prefs = new PreferencesViewModel(
                    new TestSettingsService(),
                    licenseService: null,
                    updateService: null,
                    dialogService: new TestDialogService());
                Assert.Equal(vm.AreLutsInstalled, prefs.AreLutsInstalled);
                Assert.False(string.IsNullOrWhiteSpace(prefs.LutSetupStatusMessage));
                Assert.False(string.IsNullOrWhiteSpace(prefs.LutStatusBadgeText));
                Assert.NotNull(prefs.InstallLutZipCommand);
                Assert.NotNull(prefs.InstallLutFolderCommand);
                Assert.NotNull(prefs.OpenOfficialLutPageCommand);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void Phase2GeometryCopySyncAndViews_WorkCleanly()
        {
            // 1. Pixel Flip H / V
            var flipPx = new float[4 * 4 * 3];
            // Top-left (0,0) red; Top-right (3,0) blue; Bottom-left (0,3) green
            flipPx[0] = 1f;
            flipPx[(3) * 3 + 2] = 1f;
            flipPx[(3 * 4) * 3 + 1] = 1f;
            var flipRaw = new DecodedLinearRaw(flipPx, 4, 4, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);

            var flippedH = Fujify.Services.PhotoEditor.ImageGeometryTransform.ApplyTransform(
                flipRaw, new RawEditParameters { FlipHorizontal = true }, applyCrop: false);
            Assert.True(flippedH.Pixels[(0 * 4 + 3) * 3] > 0.9f); // TL moved to TR
            Assert.True(flippedH.Pixels[(0 * 4 + 0) * 3 + 2] > 0.9f); // TR moved to TL

            var flippedV = Fujify.Services.PhotoEditor.ImageGeometryTransform.ApplyTransform(
                flipRaw, new RawEditParameters { FlipVertical = true }, applyCrop: false);
            Assert.True(flippedV.Pixels[(3 * 4 + 0) * 3] > 0.9f); // TL moved to BL
            Assert.True(flippedV.Pixels[(0 * 4 + 0) * 3 + 1] > 0.9f); // BL moved to TL

            // 2. Guided Upright Homography + Straighten Warp + ConstrainCropToValidArea
            var gridPx = new float[32 * 32 * 3];
            for (int y = 2; y < 30; y++)
            {
                int xLeft = (int)(6 + (30 - y) * 0.15);
                int xRight = (int)(26 - (30 - y) * 0.15);
                for (int x = xLeft; x <= xRight; x++)
                {
                    int idx = (y * 32 + x) * 3;
                    gridPx[idx] = gridPx[idx + 1] = gridPx[idx + 2] = 0.8f;
                }
            }
            var perspRaw = new DecodedLinearRaw(gridPx, 32, 32, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var guidedParams = new RawEditParameters
            {
                UprightMode = UprightMode.Guided,
                PerspectiveGuides = new List<PerspectiveGuide>
                {
                    new PerspectiveGuide(0.28f, 0.15f, 0.18f, 0.85f),
                    new PerspectiveGuide(0.72f, 0.15f, 0.82f, 0.85f)
                }
            };
            float[] solvedH = Fujify.Services.PhotoEditor.PerspectiveSolver.SolveUprightHomography(
                perspRaw, UprightMode.Guided, guidedParams.PerspectiveGuides);
            Assert.Equal(9, solvedH.Length);
            guidedParams.UprightHomography = solvedH;
            double[] manualPlusSolved = Fujify.Services.PhotoEditor.PerspectiveSolver.ComposeEffectiveHomography(guidedParams);
            Assert.False(Fujify.Services.PhotoEditor.PerspectiveSolver.IsIdentity(manualPlusSolved));

            var warped = Fujify.Services.PhotoEditor.ImageGeometryTransform.ApplyTransform(
                perspRaw, guidedParams, applyCrop: false, applyStraighten: true);
            Assert.Equal(32, warped.Width);
            Assert.Equal(32, warped.Height);

            double[] manualH = Fujify.Services.PhotoEditor.PerspectiveSolver.BuildManualHomography(
                new RawEditParameters { PerspectiveVertical = 35f });
            var constrained = Fujify.Services.PhotoEditor.PerspectiveSolver.ConstrainCropToValidArea(
                manualH, 100, 100, 0f, 0f, 1f, 1f);
            Assert.True(constrained.w < 1f || constrained.h < 1f);
            Assert.True(constrained.w >= 0.15f && constrained.h >= 0.15f);

            // 3. Selective CopySettingsMask + AutoSync + View Modes in ViewModel
            var vm = new PhotoEditorViewModel(new TestDialogService(), new ThumbnailService(), new MetadataService());
            var p1 = new Fujify.ViewModels.EditorPhotoItem("a.raf");
            var p2 = new Fujify.ViewModels.EditorPhotoItem("b.raf");
            p1.EditParameters.ExposureEv = 1.4f;
            p1.EditParameters.Contrast = 28f;
            p1.EditParameters.Saturation = 45f;
            p2.EditParameters.ExposureEv = 0f;
            p2.EditParameters.Saturation = -20f;
            vm.Photos.Add(p1);
            vm.Photos.Add(p2);
            vm.SelectedPhoto = p1;

            var selectiveMask = new Fujify.ViewModels.CopySettingsMask();
            selectiveMask.SetAll(false);
            selectiveMask.Tone = true;
            Fujify.ViewModels.CopySettingsMask.ApplySelectedGroups(p1.EditParameters, p2.EditParameters, selectiveMask);
            Assert.Equal(1.4f, p2.EditParameters.ExposureEv, 3);
            Assert.Equal(28f, p2.EditParameters.Contrast, 3);
            Assert.Equal(-20f, p2.EditParameters.Saturation, 3);

            vm.CopySelection.SetAll(false);
            vm.CopySelection.Tone = true;
            vm.IsAutoSyncEnabled = true;
            vm.ExposureEv = 0.75f;
            Assert.Equal(0.75f, p2.EditParameters.ExposureEv, 3);
            Assert.Equal(-20f, p2.EditParameters.Saturation, 3);

            vm.CycleBeforeAfterModeCommand.Execute(null);
            Assert.Equal(Fujify.ViewModels.BeforeAfterViewMode.SplitWipe, vm.BeforeAfterMode);
            vm.CycleCropOverlayCommand.Execute(null);
            Assert.Equal(Fujify.ViewModels.CropOverlayType.Grid, vm.CropOverlay);
            vm.SetViewportModeCommand.Execute("Compare");
            Assert.Equal(Fujify.ViewModels.EditorViewportMode.Compare, vm.ViewportMode);
            vm.ApplyStraightenLineNormalized(0.1f, 0.5f, 0.9f, 0.5f + 0.05f);
            Assert.True(Math.Abs(vm.StraightenAngleDeg) > 2f);
        }

        [Fact]
        public async Task MobileFilmCamera_PreviewLutExpertControlsAndSavedRecipe_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_cam_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. Saved recipe in catalog + real-time 17^3 composite LUT renderer
                var catalog = new Fujify.Services.PhotoEditor.PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false);
                var settingsSvc = new TestSettingsService();
                var warmRecipe = new Fujify.Services.PhotoEditor.SavedFilmRecipe
                {
                    Name = "Summer Chrome",
                    FilmTag = "CC",
                    Parameters = new Fujify.Services.PhotoEditor.RawEditParameters
                    {
                        FilmProfile = Fujify.Services.PhotoEditor.FilmProfileId.ClassicChrome,
                        WbShiftRed = 4,
                        WbShiftBlue = -3,
                        Contrast = 20,
                        Grain = Fujify.Services.PhotoEditor.EffectStrength.Weak
                    }
                };
                settingsSvc.Settings.SavedRecipes.Add(warmRecipe);

                var fakeCam = new TestMobileCameraService(tempDir);
                using var camVm = new PhotoCameraViewModel(catalogService: catalog, settingsService: settingsSvc, cameraService: fakeCam);
                await camVm.StartCameraSessionAsync();

                Assert.True(camVm.SupportsManualIso);
                Assert.True(camVm.SupportsManualShutter);
                Assert.True(camVm.SupportsVariableAperture);
                Assert.True(camVm.HasSavedRecipes);

                // Select film simulation & apply saved recipe directly in camera
                camVm.SelectFilmProfile(Fujify.Services.PhotoEditor.FilmProfileId.Velvia);
                Assert.Equal(Fujify.Services.PhotoEditor.FilmProfileId.Velvia, camVm.FilmProfile);

                camVm.ApplySavedRecipe(camVm.SavedRecipes[0]);
                Assert.Equal(Fujify.Services.PhotoEditor.FilmProfileId.ClassicChrome, camVm.FilmProfile);
                Assert.Equal(4, camVm.WbShiftRed);
                Assert.Equal(-3, camVm.WbShiftBlue);

                // Switch to Expert manual controls -> pushed cleanly to hardware service
                camVm.IsExpertMode = true;
                camVm.IsAutoExposure = false;
                camVm.Iso = 800;
                camVm.ShutterStopIndex = 0;
                camVm.SelectedApertureFStop = 2.8f;
                Assert.False(fakeCam.LastAppliedSettings.AutoExposure);
                Assert.Equal(800, fakeCam.LastAppliedSettings.Iso);
                Assert.Equal(2.8f, fakeCam.LastAppliedSettings.ApertureFStop, 1);

                // Real-time preview LUT grading on viewfinder frame (Velvia boost vs Neutral)
                var renderer = new Fujify.Services.Camera.RealTimeFilmPreviewRenderer();
                renderer.RebuildCompositeLut(new Fujify.Services.PhotoEditor.RawEditParameters
                {
                    FilmProfile = Fujify.Services.PhotoEditor.FilmProfileId.Velvia
                });
                byte[] srcFrame = new byte[4 * 4 * 4];
                byte[] dstFrame = new byte[4 * 4 * 4];
                for (int i = 0; i < 16; i++)
                {
                    srcFrame[i * 4] = 80;
                    srcFrame[i * 4 + 1] = 100;
                    srcFrame[i * 4 + 2] = 180;
                    srcFrame[i * 4 + 3] = 255;
                }
                var hist = new Fujify.Services.Camera.PreviewHistogram();
                renderer.ApplyToPreviewBgra(srcFrame, 4, 4, dstFrame, hist);
                Assert.NotEqual(srcFrame[2], dstFrame[2]); // graded
                Assert.Equal(16, hist.Luma.Sum());

                // Capture still photo -> develops JPEG with active recipe cleanly
                await camVm.CapturePhotoAsync();
                Assert.False(string.IsNullOrWhiteSpace(camVm.LastCapturedPhotoPath));
                Assert.True(File.Exists(camVm.LastCapturedPhotoPath!));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void WindowBoundsAndFoldableSections_PersistAndRestoreCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_ui_prefs_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var settings1 = new SettingsService(settingsPath);
                settings1.Settings.WindowX = 140;
                settings1.Settings.WindowY = 85;
                settings1.Settings.WindowWidth = 1440;
                settings1.Settings.WindowHeight = 920;
                settings1.Settings.WindowIsMaximized = true;
                settings1.Settings.HasSavedWindowBounds = true;
                settings1.Save();

                var settings2 = new SettingsService(settingsPath);
                Assert.True(settings2.Settings.HasSavedWindowBounds);
                Assert.Equal(140, settings2.Settings.WindowX);
                Assert.Equal(85, settings2.Settings.WindowY);
                Assert.Equal(1440, settings2.Settings.WindowWidth);
                Assert.Equal(920, settings2.Settings.WindowHeight);
                Assert.True(settings2.Settings.WindowIsMaximized);

                // Screen clamping keeps visible multi-monitor coords and re-centers off-screen disconnected monitor coords
                var screens = new (Avalonia.PixelRect WorkingArea, double Scaling)[]
                {
                    (new Avalonia.PixelRect(0, 0, 1920, 1080), 1.0),
                    (new Avalonia.PixelRect(1920, 0, 2560, 1440), 1.0)
                };
                Assert.Null(Fujify.Views.MainWindow.ResolveClampedWindowPosition(new Avalonia.PixelPoint(2100, 120), 1200, 800, screens));
                var clamped = Fujify.Views.MainWindow.ResolveClampedWindowPosition(new Avalonia.PixelPoint(6000, 3000), 1200, 800, screens);
                Assert.NotNull(clamped);
                Assert.Equal(new Avalonia.PixelPoint(360, 140), clamped!.Value);

                // Foldable Lightroom-style inspector, filmstrip, solo accordion & section persistence
                var vm1 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings2);

                Assert.True(vm1.IsFilmstripExpanded);
                Assert.True(vm1.IsWbSectionExpanded);
                Assert.False(vm1.IsHslSectionExpanded);
                Assert.Equal("Fold All", vm1.FoldAllButtonLabel);

                vm1.IsSoloAccordionMode = true;
                vm1.ToggleSectionCommand.Execute(PhotoEditorViewModel.SectionKeys.HslMixer);
                Assert.True(vm1.IsHslSectionExpanded);
                Assert.False(vm1.IsWbSectionExpanded);
                Assert.False(vm1.IsToneSectionExpanded);

                vm1.ToggleFoldAllSectionsCommand.Execute(null);
                Assert.False(vm1.HasAnySectionExpanded);
                Assert.Equal("Expand", vm1.FoldAllButtonLabel);

                vm1.ToggleFoldAllSectionsCommand.Execute(null);
                Assert.True(vm1.HasAnySectionExpanded);
                Assert.True(vm1.IsGradingSectionExpanded);
                Assert.Equal("Fold All", vm1.FoldAllButtonLabel);

                vm1.InspectorWidth = 344.0;
                vm1.ToggleFilmstripCommand.Execute(null);
                Assert.True(vm1.IsInspectorContainerVisible);
                Assert.False(vm1.IsFilmstripExpanded);
                Assert.Equal("▴", vm1.FilmstripFoldGlyph);

                // Fresh ViewModel restores inspector width, folded filmstrip, solo mode & expanded section list from settings.json
                var settings3 = new SettingsService(settingsPath);
                var vm2 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings3);

                Assert.True(vm2.IsInspectorContainerVisible);
                Assert.Equal(344.0, vm2.InspectorWidth, 2);
                Assert.False(vm2.IsFilmstripExpanded);
                Assert.True(vm2.IsSoloAccordionMode);
                Assert.True(vm2.IsGradingSectionExpanded);
                Assert.True(vm2.IsTransformSectionExpanded);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task LightroomMobileLayout_And_CameraFrameResilience_WorkCleanly()
        {
            var vm = new PhotoEditorViewModel(new TestDialogService(), new ThumbnailService(), new MetadataService());
            vm.IsMobileLayout = true;
            Assert.False(vm.IsDesktopLayout);
            Assert.False(vm.IsMobileDrawerOpen);
            Assert.False(vm.IsInspectorContainerVisible);

            // Selecting Color opens drawer cleanly with only color controls visible
            vm.SelectMobileTab("Color");
            Assert.True(vm.IsMobileDrawerOpen);
            Assert.True(vm.IsInspectorContainerVisible);
            Assert.True(vm.IsFullEditorWbVisible);
            Assert.True(vm.IsFullEditorHslMixerVisible);
            Assert.False(vm.IsFullEditorToneVisible);
            Assert.False(vm.IsFullEditorDetailVisible);

            // Tapping active Color tab again folds the drawer out of view for full-screen preview
            vm.SelectMobileTab("Color");
            Assert.False(vm.IsMobileDrawerOpen);
            Assert.False(vm.IsInspectorContainerVisible);

            // Returning to desktop restores full side-by-side layout visibility
            vm.IsMobileLayout = false;
            Assert.True(vm.IsDesktopLayout);
            Assert.True(vm.IsFullEditorToneVisible);
            Assert.True(vm.IsFullEditorDetailVisible);

            // Camera ViewModel handles undersized/invalid frames safely without throwing
            string dir = Path.Combine(Path.GetTempPath(), "fujifier_cam_res_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var mockCam = new TestMobileCameraService(dir);
                using var camVm = new PhotoCameraViewModel(null, null, null, mockCam);
                await camVm.StartCameraSessionAsync();
                // Deliver valid and malformed frames cleanly
                mockCam.RaiseFrame(new byte[4], 64, 64); // undersized - must not throw
                mockCam.RaiseFrame(new byte[4 * 4 * 4], 4, 4);
                await camVm.StopCameraSessionAsync();
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static async Task WaitForAsync(Func<bool> condition)
        {
            for (int i = 0; i < 300; i++)
            {
                if (condition())
                {
                    return;
                }

                await Task.Delay(50);
            }

            Assert.True(condition(), "condition did not become true within 15 s");
        }

        /// <summary>
        /// Subscribes before adding the folder so a fast scan cannot finish
        /// between AddFolderPath and the wait, then waits for IsScanning to
        /// clear with all expected photos visible.
        /// </summary>
        private static async Task<bool> AddFolderAndWaitForScanAsync(
            LibraryViewModel lib, string folder, int expectedCount)
        {
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(LibraryViewModel.IsScanning) &&
                    !lib.IsScanning && lib.FilteredPhotos.Count >= expectedCount)
                {
                    completed.TrySetResult();
                }
            }

            lib.PropertyChanged += OnPropertyChanged;
            try
            {
                bool added = lib.AddFolderPath(folder);
                if (!added) return false;
                if (!lib.IsScanning && lib.FilteredPhotos.Count >= expectedCount)
                {
                    completed.TrySetResult();
                }
                await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return true;
            }
            finally
            {
                lib.PropertyChanged -= OnPropertyChanged;
            }
        }

        private sealed class TestMobileCameraService : Fujify.Services.Camera.IMobileCameraService
        {
            private readonly string _dir;
            private readonly object _opticalSync = new();
            private readonly List<Fujify.Services.Camera.OpticalShaderParams> _opticalUpdates = new();
            public Fujify.Services.Camera.MobileCameraSettings LastAppliedSettings { get; private set; } = new();
            public (float BleachBypass, float HighlightDiffusion, float Halation, float Fade)? ExpectedOptical { get; set; }
            public TaskCompletionSource OpticalMatched { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Fujify.Services.Camera.OpticalShaderParams[] OpticalUpdates
            {
                get { lock (_opticalSync) { return _opticalUpdates.ToArray(); } }
            }
            public event Action<byte[], int, int>? PreviewFrameReceived;
            public event Action<Fujify.Services.Camera.MobileCameraCapabilities>? CapabilitiesChanged;
            public event Action<double>? LevelAngleChanged;
            public event Action<string>? SessionLost { add { } remove { } }

            public TestMobileCameraService(string dir) => _dir = dir;

            public void SetViewfinderHost(Fujify.Services.Camera.ICameraViewfinderHost? host) { }
            public void UpdatePreviewShader(float[] rgbCube17, Fujify.Services.Camera.OpticalShaderParams optical)
            {
                lock (_opticalSync)
                {
                    _opticalUpdates.Add(optical);
                    if (ExpectedOptical is { } expected &&
                        optical.BleachBypass == expected.BleachBypass &&
                        optical.HighlightDiffusion == expected.HighlightDiffusion &&
                        optical.Halation == expected.Halation &&
                        optical.Fade == expected.Fade)
                    {
                        OpticalMatched.TrySetResult();
                    }
                }
            }
            public void RaiseLevel(double angle) => LevelAngleChanged?.Invoke(angle);

            public Task<Fujify.Services.Camera.MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
            {
                var caps = new Fujify.Services.Camera.MobileCameraCapabilities
                {
                    IsAvailable = true,
                    SupportsManualIso = true,
                    MinIso = 50,
                    MaxIso = 3200,
                    SupportsManualShutter = true,
                    MinShutterSeconds = 1.0 / 4000.0,
                    MaxShutterSeconds = 0.5,
                    SupportsVariableAperture = true,
                    AvailableApertures = new[] { 1.8f, 2.8f },
                    CurrentApertureFStop = 1.8f,
                    SupportsManualFocus = true,
                    MinimumFocusDistanceDiopters = 10f,
                    SupportsRawCapture = false,
                    Lenses = new[] { new Fujify.Services.Camera.CameraLensOption("0", "1x Wide", false, 24f, 1.8f) },
                    ActiveLensId = "0"
                };
                CapabilitiesChanged?.Invoke(caps);
                PreviewFrameReceived?.Invoke(new byte[4 * 4 * 4], 4, 4);
                return Task.FromResult(caps);
            }

            public Task StopAsync() => Task.CompletedTask;
            public Task<Fujify.Services.Camera.MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default) => StartAsync(lensId, ct);
            public void ApplySettings(Fujify.Services.Camera.MobileCameraSettings settings) => LastAppliedSettings = settings;
            public void RaiseFrame(byte[] bgra, int w, int h) => PreviewFrameReceived?.Invoke(bgra, w, h);

            public Task<IReadOnlyList<Fujify.Services.Camera.CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
                => Task.FromResult<IReadOnlyList<Fujify.Services.Camera.CameraRawFrame>>(Array.Empty<Fujify.Services.Camera.CameraRawFrame>());

            public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
                => Task.FromResult(false);

            public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
                => Task.FromResult<string?>(null);

            public Task<Fujify.Services.Camera.CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
            {
                string srcJpg = Path.Combine(_dir, "raw_capture.jpg");
                using (var bmp = new SkiaSharp.SKBitmap(16, 16, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque))
                using (var img = SkiaSharp.SKImage.FromBitmap(bmp))
                using (var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90))
                using (var fs = File.Create(srcJpg))
                {
                    data.SaveTo(fs);
                }
                return Task.FromResult(new Fujify.Services.Camera.CameraCaptureResult(true, srcJpg, null));
            }

            public void Dispose() { }
        }

        private sealed class TestSettingsService : ISettingsService
        {
            public AppSettings Settings { get; set; } = new();
            public void Save() { }
            public void Load() { }
        }

        private sealed class CountingThumbnailService : IThumbnailService
        {
            private int _generateCalls;
            public int GenerateCalls => Volatile.Read(ref _generateCalls);
            public TaskCompletionSource FirstThumbnail { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Avalonia.Media.Imaging.Bitmap? GenerateThumbnail(string filePath, int? orientation = null)
            {
                Interlocked.Increment(ref _generateCalls);
                FirstThumbnail.TrySetResult();
                return null;
            }

            public Avalonia.Media.Imaging.Bitmap? GeneratePreview(string filePath, int maxDimension = 2048) => null;

            public Avalonia.Media.Imaging.Bitmap? GetPlaceholderImage() => null;
        }

        /// <summary>
        /// Thumbnail service that parks every decode until the test releases it and records how
        /// many decodes ran at the same time.
        /// </summary>
        private sealed class ConcurrencyTrackingThumbnailService : IThumbnailService
        {
            private readonly int _expectedCalls;
            private readonly ManualResetEventSlim _release = new(false);
            private int _concurrent;
            private int _maxConcurrent;
            private int _completed;

            public ConcurrencyTrackingThumbnailService(int expectedCalls)
            {
                _expectedCalls = expectedCalls;
            }

            public TaskCompletionSource EnteredThree { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource AllCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public int MaxConcurrency => Volatile.Read(ref _maxConcurrent);

            public void Release() => _release.Set();

            public Avalonia.Media.Imaging.Bitmap? GenerateThumbnail(string filePath, int? orientation = null)
            {
                int now = Interlocked.Increment(ref _concurrent);
                int max;
                while (now > (max = Volatile.Read(ref _maxConcurrent)))
                {
                    Interlocked.CompareExchange(ref _maxConcurrent, now, max);
                }
                if (now >= 3) EnteredThree.TrySetResult();

                _release.Wait(TimeSpan.FromSeconds(30));

                Interlocked.Decrement(ref _concurrent);
                if (Interlocked.Increment(ref _completed) == _expectedCalls) AllCompleted.TrySetResult();
                return null;
            }

            public Avalonia.Media.Imaging.Bitmap? GeneratePreview(string filePath, int maxDimension = 2048) => null;

            public Avalonia.Media.Imaging.Bitmap? GetPlaceholderImage() => null;
        }

        private sealed class TestDialogService : IDialogService
        {
            public Task ShowMessageAsync(Avalonia.Controls.Window? owner, string title, string message, bool isSuccess = true) => Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(Avalonia.Controls.Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(Avalonia.Controls.Window? owner, string destinationFilePath) => Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenFileDialogAsync(Avalonia.Controls.Window? owner, string title, bool allowMultiple = true) => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(Array.Empty<string>());
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenCustomLutFilesDialogAsync(Avalonia.Controls.Window? owner, string title) => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(Array.Empty<string>());
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Avalonia.Controls.Window? owner, string title, System.Collections.Generic.IReadOnlyCollection<string>? supportedExtensions) => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Avalonia.Controls.Window? owner, string title) => Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Avalonia.Controls.Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Avalonia.Controls.Window? owner) => Task.CompletedTask;
        }

        [Fact]
        public void FilmstripMultiSelection_CtrlAndShiftClick_SyncSelectedAndExportScopeWorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_multiselect_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string[] paths = Enumerable.Range(1, 5)
                    .Select(i =>
                    {
                        string p = Path.Combine(tempDir, $"IMG_{i:D4}.ARW");
                        File.WriteAllBytes(p, [1, 2, 3]);
                        return p;
                    })
                    .ToArray();

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths(paths, selectFirst: true);
                Assert.Equal(5, vm.Photos.Count);
                Assert.Same(vm.Photos[0], vm.SelectedPhoto);
                Assert.Equal(1, vm.SelectedPhotosCount);
                Assert.False(vm.HasMultiSelection);

                // Shift+Click index 2 -> selects 0, 1, 2 with active = 2
                vm.SelectPhotoFromFilmstrip(vm.Photos[2], ctrlPressed: false, shiftPressed: true);
                Assert.Equal(3, vm.SelectedPhotosCount);
                Assert.True(vm.HasMultiSelection);
                Assert.True(vm.Photos[0].IsSelected && vm.Photos[1].IsSelected && vm.Photos[2].IsSelected);
                Assert.False(vm.Photos[3].IsSelected || vm.Photos[4].IsSelected);
                Assert.Same(vm.Photos[2], vm.SelectedPhoto);
                Assert.True(vm.Photos[2].IsActive);
                Assert.False(vm.Photos[0].IsActive);

                // Shift+Click back to index 1 (anchor remains 0) -> shrinks range to 0, 1
                vm.SelectPhotoFromFilmstrip(vm.Photos[1], ctrlPressed: false, shiftPressed: true);
                Assert.Equal(2, vm.SelectedPhotosCount);
                Assert.True(vm.Photos[0].IsSelected && vm.Photos[1].IsSelected);
                Assert.False(vm.Photos[2].IsSelected);

                // Ctrl+Click index 4 -> adds 4 to selection (0, 1, 4) and makes 4 active
                vm.SelectPhotoFromFilmstrip(vm.Photos[4], ctrlPressed: true, shiftPressed: false);
                Assert.Equal(3, vm.SelectedPhotosCount);
                Assert.True(vm.Photos[0].IsSelected && vm.Photos[1].IsSelected && vm.Photos[4].IsSelected);
                Assert.Same(vm.Photos[4], vm.SelectedPhoto);

                // Ctrl+Click index 1 -> removes 1 from selection (0, 4 remain)
                vm.SelectPhotoFromFilmstrip(vm.Photos[1], ctrlPressed: true, shiftPressed: false);
                Assert.Equal(2, vm.SelectedPhotosCount);
                Assert.False(vm.Photos[1].IsSelected);
                Assert.True(vm.Photos[0].IsSelected && vm.Photos[4].IsSelected);

                // Sync settings while multi-selected (active = 4) -> modifies 0 only, leaves 1, 2, 3 untouched
                vm.SelectedPhoto!.EditParameters.ExposureEv = 1.45f;
                vm.SelectedPhoto.EditParameters.Contrast = 24f;
                vm.SyncToBatchCommand.Execute(null);
                Assert.Equal(1.45f, vm.Photos[0].EditParameters.ExposureEv, 2);
                Assert.Equal(24f, vm.Photos[0].EditParameters.Contrast, 2);
                Assert.Equal(0f, vm.Photos[1].EditParameters.ExposureEv, 2);
                Assert.Equal(0f, vm.Photos[2].EditParameters.ExposureEv, 2);
                Assert.Equal(0f, vm.Photos[3].EditParameters.ExposureEv, 2);

                // Opening Export Modal with multi-selection pre-selects Selected batch scope
                vm.OpenExportModalCommand.Execute(null);
                Assert.Equal(PhotoEditorViewModel.PhotoExportBatchScope.Selected, vm.ExportBatchScope);
                Assert.True(vm.ExportSelectedInBatch);
                vm.CloseExportModalCommand.Execute(null);

                // Clear multi-selection -> single selected only, Export modal falls back to Current
                vm.ClearFilmstripSelectionCommand.Execute(null);
                Assert.Equal(1, vm.SelectedPhotosCount);
                Assert.False(vm.HasMultiSelection);
                vm.OpenExportModalCommand.Execute(null);
                Assert.Equal(PhotoEditorViewModel.PhotoExportBatchScope.Current, vm.ExportBatchScope);
                vm.CloseExportModalCommand.Execute(null);

                // Select All, Pin as Reference, Reset Selected Edits, and Remove Selected
                vm.SelectAllFilmstripCommand.Execute(null);
                Assert.Equal(5, vm.SelectedPhotosCount);
                Assert.Equal("Export Selected (5)...", vm.ContextExportLabel);
                Assert.Equal("Sync Settings to Selected (5)...", vm.ContextSyncSettingsLabel);
                Assert.Equal("Remove Selected (5)", vm.ContextRemoveLabel);

                vm.PinPhotoAsReferenceCommand.Execute(vm.Photos[2]);
                Assert.Same(vm.Photos[2], vm.ReferencePhoto);

                vm.ClearFilmstripSelectionCommand.Execute(null);
                vm.SelectPhotoFromFilmstrip(vm.Photos[0], ctrlPressed: false, shiftPressed: false);
                vm.SelectPhotoFromFilmstrip(vm.Photos[4], ctrlPressed: true, shiftPressed: false);
                Assert.Equal(2, vm.SelectedPhotosCount);

                vm.ResetPhotosEditsCommand.Execute(vm.Photos[0]);
                Assert.Equal(0f, vm.Photos[0].EditParameters.ExposureEv, 2);
                Assert.Equal(0f, vm.Photos[4].EditParameters.ExposureEv, 2);

                vm.RemoveContextPhotosCommand.Execute(vm.Photos[0]);
                Assert.Equal(3, vm.Photos.Count);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void FLog2ColorPipeline_FastExp2_HandlesSubUlpsBelowZeroAndNaNWithoutIndexOutOfRange()
        {
            Assert.InRange(FLog2ColorPipeline.FastExp2(-1e-9f), 0.9999f, 1.0001f);
            Assert.InRange(FLog2ColorPipeline.FastExp2(-1e-30f), 0.9999f, 1.0001f);
            Assert.InRange(FLog2ColorPipeline.FastExp2(-0f), 0.9999f, 1.0001f);
            Assert.InRange(FLog2ColorPipeline.FastExp2(0f), 0.9999f, 1.0001f);
            Assert.Equal(1f, FLog2ColorPipeline.FastExp2(float.NaN), 4);
            Assert.InRange(FLog2ColorPipeline.FastExp2(float.NegativeInfinity), 0f, 1e-6f);
            Assert.InRange(FLog2ColorPipeline.FastExp2(float.PositiveInfinity), 16777000f, 16777300f);
        }

        [Fact]
        public void InspectorSidebar_AlwaysVisibleOnDesktop_AndClampsSavedWidthWithinMinAndMax()
        {
            var settingsSvc = new TestSettingsService();
            settingsSvc.Settings.EditorInspectorExpanded = false; // legacy collapsed flag should no longer hide desktop sidebar
            settingsSvc.Settings.EditorInspectorWidth = 900.0;   // exceeds max

            var vm = new PhotoEditorViewModel(
                new TestDialogService(),
                new ThumbnailService(),
                new MetadataService(),
                settingsService: settingsSvc);

            Assert.True(vm.IsInspectorContainerVisible);
            Assert.Equal(PhotoEditorViewModel.MaxInspectorWidth, vm.InspectorWidth, 2);

            vm.InspectorWidth = 100.0;
            Assert.Equal(PhotoEditorViewModel.MinInspectorWidth, vm.InspectorWidth, 2);
            Assert.Equal(PhotoEditorViewModel.MinInspectorWidth, settingsSvc.Settings.EditorInspectorWidth, 2);

            vm.InspectorWidth = 360.0;
            Assert.Equal(360.0, vm.InspectorWidth, 2);
            Assert.Equal(360.0, settingsSvc.Settings.EditorInspectorWidth, 2);
        }

        [Fact]
        public async Task LibraryCatalog_AddRemoveFolder_MultiSelectAndOpenToConvertOrEditor_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lib_{Guid.NewGuid():N}");
            string subDir = Path.Combine(tempDir, "Day1");
            Directory.CreateDirectory(subDir);
            try
            {
                string f1 = Path.Combine(tempDir, "A_001.RAF");
                string f2 = Path.Combine(tempDir, "B_002.DNG");
                string f3 = Path.Combine(subDir, "C_003.ARW");
                string ignored = Path.Combine(tempDir, "notes.txt");
                File.WriteAllBytes(f1, [1, 2, 3]);
                File.WriteAllBytes(f2, [1, 2, 3]);
                File.WriteAllBytes(f3, [1, 2, 3]);
                File.WriteAllText(ignored, "ignore");

                var settingsSvc = new TestSettingsService();
                var catalogSvc = new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false);
                catalogSvc.UpsertEntry(f2, new RawEditParameters { ExposureEv = 0.7f });

                IReadOnlyList<string>? convertedPaths = null;
                IReadOnlyList<string>? editedPaths = null;

                var lib = new LibraryViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    settingsSvc,
                    catalogSvc,
                    new[] { ".raf", ".dng", ".arw" },
                    ownerResolver: () => null,
                    openInConvert: p => convertedPaths = p,
                    openInEditor: p => editedPaths = p)
                {
                    UiDispatch = static action => action()
                };

                Assert.False(lib.HasCatalogFolders);
                Assert.True(await AddFolderAndWaitForScanAsync(lib, tempDir, expectedCount: 3));
                Assert.True(lib.HasCatalogFolders);
                Assert.Single(settingsSvc.Settings.LibraryFolders);

                Assert.Equal(3, lib.FilteredPhotos.Count);
                Assert.True(lib.FilteredPhotos.First(p => p.FilePath == f2).HasCatalogEdits);

                // Shift+Click selects range [0..1] -> Open to Editor & Convert send those 2 paths
                lib.SelectPhoto(lib.FilteredPhotos[0], ctrlPressed: false, shiftPressed: false);
                lib.SelectPhoto(lib.FilteredPhotos[1], ctrlPressed: false, shiftPressed: true);
                Assert.Equal(2, lib.SelectedPhotosCount);

                lib.OpenSelectedInEditorCommand.Execute(null);
                Assert.NotNull(editedPaths);
                Assert.Equal(2, editedPaths!.Count);

                lib.OpenSelectedInConvertCommand.Execute(null);
                Assert.NotNull(convertedPaths);
                Assert.Equal(2, convertedPaths!.Count);

                // Remove root folder -> catalog is empty again
                var rootNode = lib.FolderRoots.First(r => r.IsRoot);
                lib.RemoveFolderCommand.Execute(rootNode);
                Assert.False(lib.HasCatalogFolders);
                Assert.Empty(lib.FilteredPhotos);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task LibraryCatalog_CancellingScanByRemovingFolder_ResetsIsScanning()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_libscan_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string f1 = Path.Combine(tempDir, "A_001.RAF");
                File.WriteAllBytes(f1, [1, 2, 3]);

                var settingsSvc = new TestSettingsService();
                var catalogSvc = new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false);
                var lib = new LibraryViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    settingsSvc,
                    catalogSvc,
                    new[] { ".raf" },
                    ownerResolver: () => null,
                    openInConvert: _ => { },
                    openInEditor: _ => { });

                var scanFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                lib.UiDispatch = action =>
                {
                    action();
                    scanFinished.TrySetResult();
                };

                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var release = new System.Threading.ManualResetEventSlim(false);
                var previousEnumerator = DialogService.PlatformDirectoryEnumerator;
                DialogService.PlatformDirectoryEnumerator = _ =>
                {
                    entered.TrySetResult();
                    release.Wait(TimeSpan.FromSeconds(30));
                    return null; // keep the real filesystem walk after the gate opens
                };
                try
                {
                    Assert.True(lib.AddFolderPath(tempDir));
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.True(lib.IsScanning);

                    var rootNode = lib.FolderRoots.First(r => r.IsRoot);
                    lib.RemoveFolder(rootNode);

                    // The cancelled scan must not leave the scanning state behind.
                    Assert.False(lib.IsScanning);
                    release.Set();
                    await scanFinished.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.False(lib.IsScanning);
                }
                finally
                {
                    release.Set();
                    DialogService.PlatformDirectoryEnumerator = previousEnumerator;
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task LibrarySearch_DebouncesAndFiltersWithSingleResetNotification()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_libsearch_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                File.WriteAllBytes(Path.Combine(tempDir, "Alpha.RAF"), [1, 2, 3]);
                File.WriteAllBytes(Path.Combine(tempDir, "Beta.RAF"), [1, 2, 3]);

                var settingsSvc = new TestSettingsService();
                var catalogSvc = new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false);
                var lib = new LibraryViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    settingsSvc,
                    catalogSvc,
                    new[] { ".raf" },
                    ownerResolver: () => null,
                    openInConvert: _ => { },
                    openInEditor: _ => { })
                {
                    UiDispatch = static action => action()
                };

                Assert.True(await AddFolderAndWaitForScanAsync(lib, tempDir, expectedCount: 2));

                int resets = 0;
                int perItemChanges = 0;
                var filtered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
                    else perItemChanges++;
                    filtered.TrySetResult();
                }

                lib.FilteredPhotos.CollectionChanged += OnCollectionChanged;
                try
                {
                    // The list is not rebuilt synchronously on the keystroke; it updates after the debounce.
                    lib.SearchText = "Alpha";
                    Assert.Equal(2, lib.FilteredPhotos.Count);

                    await filtered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.Single(lib.FilteredPhotos);
                    Assert.Equal("Alpha.RAF", lib.FilteredPhotos[0].FileName);
                    Assert.Equal(1, resets);
                    Assert.Equal(0, perItemChanges);

                    // A burst of edits only applies the latest query.
                    filtered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    lib.SearchText = "Alpha";
                    lib.SearchText = "Beta";
                    await filtered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.Single(lib.FilteredPhotos);
                    Assert.Equal("Beta.RAF", lib.FilteredPhotos[0].FileName);
                    Assert.Equal(2, resets);
                    Assert.Equal(0, perItemChanges);
                }
                finally
                {
                    lib.FilteredPhotos.CollectionChanged -= OnCollectionChanged;
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task LibraryViewModel_DefersCatalogScanAndThumbnailDecodeUntilOpened()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_liblazy_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                File.WriteAllBytes(Path.Combine(tempDir, "A_001.RAF"), [1, 2, 3]);

                var settingsSvc = new TestSettingsService();
                settingsSvc.Settings.LibraryFolders = new System.Collections.Generic.List<string> { tempDir };
                var thumbs = new CountingThumbnailService();

                var lib = new LibraryViewModel(
                    new TestDialogService(),
                    thumbs,
                    settingsSvc,
                    new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false),
                    new[] { ".raf" },
                    ownerResolver: () => null,
                    openInConvert: _ => { },
                    openInEditor: _ => { })
                {
                    UiDispatch = static action => action()
                };

                // Constructing the app's library must not walk the catalog nor decode a thumbnail.
                Assert.Empty(lib.FolderRoots);
                Assert.Empty(lib.FilteredPhotos);
                Assert.Equal(0, thumbs.GenerateCalls);

                lib.EnsureLoaded();
                await WaitForAsync(() => lib.FilteredPhotos.Count == 1 && !lib.IsScanning);

                // Realizing a grid tile is what requests a decode; a headless catalog scan only
                // builds the item list, so a folder of thousands of RAWs decodes nothing.
                Assert.Equal(0, thumbs.GenerateCalls);

                lib.RequestThumbnail(lib.FilteredPhotos[0]);
                await thumbs.FirstThumbnail.Task.WaitAsync(TimeSpan.FromSeconds(30));

                Assert.Equal(1, thumbs.GenerateCalls);
                Assert.Single(lib.FilteredPhotos);
                Assert.Contains(lib.FolderRoots, n => n.IsAllCatalog);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task PhotoEditorViewModel_OpenPaths_BoundsFilmstripThumbnailConcurrency()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_filmstrip_bound_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                const int photoCount = 200;
                string[] paths = Enumerable.Range(0, photoCount)
                    .Select(i =>
                    {
                        string p = Path.Combine(tempDir, $"IMG_{i:D4}.ARW");
                        File.WriteAllBytes(p, [1, 2, 3]);
                        return p;
                    })
                    .ToArray();

                using var inline = new InlineUiDispatch();
                var thumbs = new ConcurrencyTrackingThumbnailService(expectedCalls: photoCount);
                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    thumbs,
                    new MetadataService(),
                    settingsService: new TestSettingsService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths(paths, selectFirst: false);

                // Wait until the loader really runs several decodes at once, then let them finish.
                await thumbs.EnteredThree.Task.WaitAsync(TimeSpan.FromSeconds(30));
                thumbs.Release();
                await thumbs.AllCompleted.Task.WaitAsync(TimeSpan.FromSeconds(60));

                // Exactly the gate width: opening a 200 photo folder must not start 200 decodes.
                Assert.Equal(3, thumbs.MaxConcurrency);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task LibraryFolderOpenCommand_EnumeratesOffTheCallingThread_AndDispatchesPaths()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_libopen_{Guid.NewGuid():N}");
            string subDir = Path.Combine(tempDir, "Day1");
            Directory.CreateDirectory(subDir);
            try
            {
                string f1 = Path.Combine(tempDir, "A_001.RAF");
                string f2 = Path.Combine(subDir, "B_002.NEF");
                File.WriteAllBytes(f1, [1, 2, 3]);
                File.WriteAllBytes(f2, [1, 2, 3]);

                var settingsSvc = new TestSettingsService();
                var catalogSvc = new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false);
                IReadOnlyList<string>? convertedPaths = null;
                var lib = new LibraryViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    settingsSvc,
                    catalogSvc,
                    new[] { ".raf", ".nef" },
                    ownerResolver: () => null,
                    openInConvert: p => convertedPaths = p,
                    openInEditor: _ => { })
                {
                    UiDispatch = static action => action()
                };

                Assert.True(await AddFolderAndWaitForScanAsync(lib, tempDir, expectedCount: 2));
                var rootNode = lib.FolderRoots.First(r => r.IsRoot);

                int callingThread = Environment.CurrentManagedThreadId;
                int? enumerationThread = null;
                var previousEnumerator = DialogService.PlatformDirectoryEnumerator;
                // Returning null keeps the real filesystem walk but records the thread it runs on.
                DialogService.PlatformDirectoryEnumerator = _ =>
                {
                    enumerationThread ??= Environment.CurrentManagedThreadId;
                    return null;
                };
                try
                {
                    var command = Assert.IsAssignableFrom<CommunityToolkit.Mvvm.Input.IAsyncRelayCommand>(
                        lib.OpenFolderInConvertCommand);
                    await command.ExecuteAsync(rootNode);
                }
                finally
                {
                    DialogService.PlatformDirectoryEnumerator = previousEnumerator;
                }

                Assert.NotNull(convertedPaths);
                Assert.Equal(
                    new[] { f1, f2 }.OrderBy(p => p, StringComparer.OrdinalIgnoreCase),
                    convertedPaths!.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                Assert.NotNull(enumerationThread);
                Assert.NotEqual(callingThread, enumerationThread);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void FujifilmRecipeParser_ParsesStandardOnlineRecipeFormat()
        {
            const string recipe = """
                Film Simulation: Reala Ace
                Dynamic Range: DR400
                Grain Effect: Strong, Small
                Color Chrome Effect: Weak
                Color Chrome FX Blue: Weak
                White Balance: 5500K, -1 Red & -1 Blue
                Highlight: -1
                Shadow: -0.5
                Color: -2
                Sharpness: -1
                High ISO NR: -4
                Clarity: -2
                """;

            var result = FujifilmRecipeParser.Parse(recipe);

            Assert.True(result.Success);
            Assert.Equal(12, result.SettingsAppliedCount);
            Assert.Empty(result.UnrecognizedLines);

            var p = result.Parameters;
            Assert.Equal(FilmProfileId.RealaAce, p.FilmProfile);
            Assert.Equal(DynamicRangeChoice.Dr400, p.DynamicRange);
            Assert.Equal(EffectStrength.Strong, p.Grain);
            Assert.Equal(65f, p.GrainAmount, 1);
            Assert.Equal(GrainSizeOption.Small, p.GrainSize);
            Assert.Equal(EffectStrength.Weak, p.ColorChrome);
            Assert.Equal(EffectStrength.Weak, p.ColorChromeBlue);
            Assert.Equal(WhiteBalancePreset.Custom, p.WhiteBalance);
            Assert.Equal(5500f, p.TemperatureKelvin, 1);
            Assert.Equal(-1, p.WbShiftRed);
            Assert.Equal(-1, p.WbShiftBlue);
            Assert.Equal(-25f, p.Highlights, 1);
            // Fuji Shadow -0.5 lifts shadows (+12.5f in RawEditParameters.Shadows)
            Assert.Equal(12.5f, p.Shadows, 1);
            Assert.Equal(-25f, p.Saturation, 1);
            Assert.Equal(0f, p.Sharpness, 1);
            Assert.Equal(0f, p.NoiseReduction, 1);
            Assert.Equal(-30f, p.Clarity, 1);
        }

        [Fact]
        public void FujifilmRecipeParser_HandlesDiverseFormatsAndOnlineVariants()
        {
            const string messy = """
                **Kodak Tri-X Look**
                - **Film Sim**: Acros+R
                • D Range - 200%
                * Grain Effect = Weak / Large
                WB: Daylight, R:+3 B:-4
                Tone Curve: H−1.5 S+2
                Exposure Compensation: +1/3 to +2/3
                Noise Reduction: +2
                Sharp: +1
                Colour: +3
                Color Chrome = Strong; FX Blue = Off
                ISO: 640-3200
                https://example.com/recipe
                """;

            var result = FujifilmRecipeParser.Parse(messy);

            Assert.True(result.Success);
            Assert.Equal("Kodak Tri-X Look", result.DetectedTitle);
            Assert.Equal(FilmProfileId.Acros, result.Parameters.FilmProfile);
            Assert.Equal(MonoColorFilter.Red, result.Parameters.MonoFilter);
            Assert.Equal(DynamicRangeChoice.Dr200, result.Parameters.DynamicRange);
            Assert.Equal(EffectStrength.Weak, result.Parameters.Grain);
            Assert.Equal(GrainSizeOption.Large, result.Parameters.GrainSize);
            Assert.Equal(WhiteBalancePreset.Daylight, result.Parameters.WhiteBalance);
            Assert.Equal(3, result.Parameters.WbShiftRed);
            Assert.Equal(-4, result.Parameters.WbShiftBlue);
            Assert.Equal(-37.5f, result.Parameters.Highlights, 1);
            Assert.Equal(-50f, result.Parameters.Shadows, 1);
            Assert.InRange(result.Parameters.ExposureEv, 0.45f, 0.55f);
            Assert.Equal(40f, result.Parameters.NoiseReduction, 1);
            Assert.Equal(20f, result.Parameters.Sharpness, 1);
            Assert.Equal(37.5f, result.Parameters.Saturation, 1);
            Assert.Equal(EffectStrength.Strong, result.Parameters.ColorChrome);
            Assert.Equal(EffectStrength.Off, result.Parameters.ColorChromeBlue);
            Assert.Empty(result.UnrecognizedLines);
        }

        [Fact]
        public void FujifilmRecipeParser_ToleratesSpellingMistakesInKeysAndValues()
        {
            const string typos = """
                Film Simualtion: Realla Ace
                Dyamic Range DR 400
                Clor Chrom Efekt: Week
                Grain Efect: Stong, Larg
                Whit Balnce: 5600k, +2 Red -3 Blu
                Heighlight: -1
                Shadw: +1.5
                Clarty: -2
                """;

            var result = FujifilmRecipeParser.Parse(typos);

            Assert.True(result.Success);
            Assert.Equal(8, result.SettingsAppliedCount);
            Assert.Equal(FilmProfileId.RealaAce, result.Parameters.FilmProfile);
            Assert.Equal(DynamicRangeChoice.Dr400, result.Parameters.DynamicRange);
            Assert.Equal(EffectStrength.Weak, result.Parameters.ColorChrome);
            Assert.Equal(EffectStrength.Strong, result.Parameters.Grain);
            Assert.Equal(GrainSizeOption.Large, result.Parameters.GrainSize);
            Assert.Equal(WhiteBalancePreset.Custom, result.Parameters.WhiteBalance);
            Assert.Equal(5600f, result.Parameters.TemperatureKelvin, 1);
            Assert.Equal(2, result.Parameters.WbShiftRed);
            Assert.Equal(-3, result.Parameters.WbShiftBlue);
            Assert.Equal(-25f, result.Parameters.Highlights, 1);
            Assert.Equal(-37.5f, result.Parameters.Shadows, 1);
            Assert.Equal(-30f, result.Parameters.Clarity, 1);
            Assert.Contains(result.MatchedFields, f => f.WasFuzzyMatched);
        }

        [Fact]
        public void PhotoEditorViewModel_ImportPlainTextRecipe_AppliesPreservingCropAndSavesPreset()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_import_txt_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "shot1.RAF");
                File.WriteAllBytes(raw1, [1, 2, 3]);

                var settingsSvc = new TestSettingsService();
                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settingsSvc,
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths([raw1], selectFirst: true);
                vm.SelectedPhoto!.EditParameters.CropLeft = 0.1f;
                vm.SelectedPhoto!.EditParameters.CropWidth = 0.8f;

                vm.ImportRecipeText = """
                    Summer Street Chrome
                    Film Simulation: Classic Chrome
                    Dynamic Range: DR200
                    Grain Effect: Weak, Small
                    White Balance: Auto (Ambience Priority), R:-1 B:+2
                    Highlight: +1
                    Shadow: -0.5
                    Color: +2
                    Clarity: -3
                    """;

                Assert.True(vm.CanApplyImportedTextRecipe);
                Assert.Contains("Classic Chrome", vm.ImportRecipeParseSummary, StringComparison.OrdinalIgnoreCase);

                bool ok = vm.TryApplyPlainTextRecipe(vm.ImportRecipeText, saveAsPreset: true, explicitName: null);
                Assert.True(ok);

                // Preserves framing crop while applying recipe values
                Assert.Equal(0.1f, vm.CropLeft, 2);
                Assert.Equal(0.8f, vm.CropWidth, 2);
                Assert.Equal(DynamicRangeChoice.Dr200, vm.DynamicRange);
                Assert.Equal(EffectStrength.Weak, vm.Grain);
                Assert.Equal(-1, vm.WbShiftRed);
                Assert.Equal(2, vm.WbShiftBlue);
                Assert.Equal(1.0, vm.FujiHighlightTone, 2);
                Assert.Equal(-0.5, vm.FujiShadowTone, 2);
                Assert.Equal(2, vm.FujiColorStep);
                Assert.Equal(-3, vm.FujiClarityStep);

                // Saved preset uses parsed title and persists
                // (the three seeded film-stock presets plus this one)
                Assert.Equal(4, vm.SavedRecipes.Count);
                Assert.Equal("Summer Street Chrome", vm.SavedRecipes[0].Name);
                Assert.Equal(4, settingsSvc.Settings.SavedRecipes.Count);

                // Undo cleanly restores pre-import state
                Assert.True(vm.CanUndo);
                vm.UndoCommand.Execute(null);
                Assert.Equal(DynamicRangeChoice.Dr100, vm.DynamicRange);
                Assert.Equal(EffectStrength.Off, vm.Grain);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void LightroomPresetImporter_ParsesXmpPresetWithCalibrationParametricAndMasks()
        {
            const string xmp = """
                <x:xmpmeta xmlns:x="adobe:ns:meta/">
                 <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                  <rdf:Description rdf:about=""
                    xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
                    crs:ProcessVersion="15.4"
                    crs:CameraProfile="Camera Classic Chrome"
                    crs:Contrast2012="24"
                    crs:Highlights2012="-35"
                    crs:Shadows2012="28"
                    crs:ParametricShadows="12"
                    crs:ParametricDarks="-10"
                    crs:ParametricLights="14"
                    crs:ParametricHighlights="-16"
                    crs:HueAdjustmentOrange="-8"
                    crs:SaturationAdjustmentBlue="-22"
                    crs:ColorGradeShadowHue="210"
                    crs:ColorGradeShadowSat="18"
                    crs:ShadowTint="-15"
                    crs:BlueHue="-45"
                    crs:BlueSaturation="30"
                    crs:GrainAmount="28"
                    crs:GrainSize="35">
                   <crs:Name><rdf:Alt><rdf:li xml:lang="x-default">Cinematic Teal</rdf:li></rdf:Alt></crs:Name>
                   <crs:Group><rdf:Alt><rdf:li xml:lang="x-default">Film Pack</rdf:li></rdf:Alt></crs:Group>
                   <crs:ToneCurvePV2012>
                    <rdf:Seq>
                     <rdf:li>0, 12</rdf:li>
                     <rdf:li>128, 134</rdf:li>
                     <rdf:li>255, 244</rdf:li>
                    </rdf:Seq>
                   </crs:ToneCurvePV2012>
                   <crs:MaskGroupBasedCorrections>
                    <rdf:Seq>
                     <rdf:li crs:What="Correction" crs:CorrectionName="Top Sky" crs:CorrectionActive="true" crs:LocalExposure2012="-0.5">
                      <crs:CorrectionMasks>
                       <rdf:Seq>
                        <rdf:li rdf:parseType="Resource">
                         <rdf:Description crs:What="Mask/Gradient" crs:ZeroX="0.5" crs:ZeroY="0.5" crs:FullX="0.5" crs:FullY="0.0"/>
                        </rdf:li>
                       </rdf:Seq>
                      </crs:CorrectionMasks>
                     </rdf:li>
                    </rdf:Seq>
                   </crs:MaskGroupBasedCorrections>
                  </rdf:Description>
                 </rdf:RDF>
                </x:xmpmeta>
                """;

            var res = LightroomPresetImporter.ImportFromText(xmp, "Fallback");
            Assert.True(res.Success);
            Assert.NotNull(res.Recipe);
            var rec = res.Recipe!;

            Assert.Equal("Cinematic Teal", rec.Name);
            Assert.Equal("Film Pack", rec.GroupName);
            Assert.Equal("XMP", rec.SourceFormat);
            Assert.True(rec.PreservesExposure);
            Assert.True(rec.PreservesWhiteBalance);
            Assert.Equal(FilmProfileId.ClassicChrome, rec.Parameters.FilmProfile);
            Assert.Equal(24f, rec.Parameters.Contrast, 1);
            Assert.Equal(-35f, rec.Parameters.Highlights, 1);
            Assert.Equal(12f, rec.Parameters.ParametricCurve.Shadows, 1);
            Assert.Equal(-16f, rec.Parameters.ParametricCurve.Highlights, 1);
            Assert.Equal(-8f, rec.Parameters.ColorMixer.Orange.Hue, 1);
            Assert.Equal(-22f, rec.Parameters.ColorMixer.Blue.Saturation, 1);
            Assert.Equal(210f, rec.Parameters.ColorGrading.Shadows.Hue, 1);
            Assert.Equal(-15f, rec.Parameters.Calibration.ShadowTint, 1);
            Assert.Equal(-45f, rec.Parameters.Calibration.BlueHue, 1);
            Assert.Equal(30f, rec.Parameters.Calibration.BlueSaturation, 1);
            Assert.Equal(3, rec.Parameters.CurveRgb.Count);
            Assert.Single(rec.Parameters.Masks);
            Assert.Equal(MaskComponentType.LinearGradient, rec.Parameters.Masks[0].Components[0].Type);
        }

        [Fact]
        public void LightroomPresetImporter_ParsesLegacyLrTemplateWithSplitToningAndBwMix()
        {
            const string lrTemplate = """
                s = {
                    id = "abc-123",
                    internalName = "Monochrome Silver",
                    title = "Monochrome Silver",
                    type = "Develop",
                    value = {
                        settings = {
                            ConvertToGrayscale = true,
                            Contrast2012 = 30,
                            GrayMixerRed = 40,
                            GrayMixerOrange = 25,
                            GrayMixerBlue = -55,
                            SplitToningHighlightHue = 45,
                            SplitToningHighlightSaturation = 22,
                            SplitToningShadowHue = 225,
                            SplitToningShadowSaturation = 18,
                            SplitToningBalance = -20,
                            ToneCurvePV2012 = {
                                0, 0,
                                64, 52,
                                192, 208,
                                255, 255
                            },
                        },
                    },
                    version = 0,
                }
                """;

            var res = LightroomPresetImporter.ImportFromText(lrTemplate, "Mono");
            Assert.True(res.Success);
            var rec = res.Recipe!;
            Assert.Equal("LRTEMPLATE", rec.SourceFormat);
            Assert.Equal("Monochrome Silver", rec.Name);
            Assert.True(rec.Parameters.ConvertToGrayscale);
            Assert.Equal(40f, rec.Parameters.GrayscaleMix.Red, 1);
            Assert.Equal(-55f, rec.Parameters.GrayscaleMix.Blue, 1);
            Assert.Equal(225f, rec.Parameters.ColorGrading.Shadows.Hue, 1);
            Assert.Equal(18f, rec.Parameters.ColorGrading.Shadows.Saturation, 1);
            Assert.Equal(45f, rec.Parameters.ColorGrading.Highlights.Hue, 1);
            Assert.Equal(-20f, rec.Parameters.ColorGrading.Balance, 1);
            Assert.Equal(4, rec.Parameters.CurveRgb.Count);
        }

        [Fact]
        public void PhotoEditorViewModel_ImportLightroomZip_PreservesOmittedWbExposureAndSupportsAmountSlider()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lr_zip_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string zipPath = Path.Combine(tempDir, "pack.zip");
                using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("Warm/GoldenFade.xmp");
                    using var writer = new StreamWriter(entry.Open());
                    writer.Write("""
                        <x:xmpmeta xmlns:x="adobe:ns:meta/">
                         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                          <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
                            crs:Contrast2012="20"
                            crs:Vibrance="30"
                            crs:BlueHue="-40"
                            crs:ParametricHighlights="-20">
                           <crs:Name><rdf:Alt><rdf:li>Golden Fade</rdf:li></rdf:Alt></crs:Name>
                          </rdf:Description>
                         </rdf:RDF>
                        </x:xmpmeta>
                        """);
                }

                string rawPath = Path.Combine(tempDir, "test.RAF");
                File.WriteAllBytes(rawPath, [1, 2, 3]);

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths([rawPath], selectFirst: true);
                vm.ExposureEv = 0.75f;
                vm.TemperatureKelvin = 6100f;

                int count = vm.ImportLightroomPresetFiles([zipPath]);
                Assert.Equal(1, count);
                Assert.Single(vm.SavedRecipes);
                Assert.Equal("Warm", vm.SavedRecipes[0].GroupName);

                // Preset omitted Exposure2012 & Temperature -> photo's existing Exposure/WB stay intact!
                Assert.Equal(0.75f, vm.ExposureEv, 2);
                Assert.Equal(6100f, vm.TemperatureKelvin, 1);
                Assert.Equal(20f, vm.Contrast, 1);
                Assert.Equal(30f, vm.Vibrance, 1);
                Assert.Equal(-40f, vm.CalBlueHue, 1);
                Assert.Equal(-20f, vm.ParametricHighlights, 1);

                // Preset Amount slider scales effect dynamically relative to baseline
                Assert.True(vm.HasActiveSavedRecipe);
                Assert.True(vm.IsFullEditorMode);
                Assert.True(vm.IsEditorPresetsPanelVisible);
                Assert.False(vm.IsFilmRecipesPanelVisible);
                Assert.True(vm.HasActiveEditorPreset);
                Assert.Single(vm.EditorPresetsList);
                Assert.Empty(vm.FilmRecipesList);

                vm.ActivePresetAmount = 50.0;
                Assert.Equal(10f, vm.Contrast, 1);
                Assert.Equal(15f, vm.Vibrance, 1);
                Assert.Equal(-20f, vm.CalBlueHue, 1);
                Assert.Equal(0.75f, vm.ExposureEv, 2);

                vm.ActivePresetAmount = 150.0;
                Assert.Equal(30f, vm.Contrast, 1);
                Assert.Equal(45f, vm.Vibrance, 1);

                // Switching to Film Recipe mode hides Presets & Preset Amount and exposes Saved Film Recipes only
                vm.SetEditorModeCommand.Execute("FilmRecipe");
                Assert.True(vm.IsFilmRecipesPanelVisible);
                Assert.False(vm.IsEditorPresetsPanelVisible);
                Assert.False(vm.HasActiveEditorPreset);

                Assert.True(vm.TryApplyPlainTextRecipe("Film Simulation: Classic Chrome\nHighlight: +1", saveAsPreset: true, explicitName: "Fuji Walk"));
                Assert.Single(vm.FilmRecipesList);
                Assert.Single(vm.EditorPresetsList);

            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void DialogService_ResolveAndroidStoragePathString_HandlesPrimaryHomeRawAndSdCard()
        {
            Assert.Equal("/storage/emulated/0/DCIM/Camera", DialogService.ResolveAndroidStoragePathString("primary:DCIM/Camera"));
            Assert.Equal("/storage/emulated/0/Documents/DNGs", DialogService.ResolveAndroidStoragePathString("home:DNGs"));
            Assert.Equal("/storage/emulated/0/Download/Photos", DialogService.ResolveAndroidStoragePathString("raw:/storage/emulated/0/Download/Photos"));
            Assert.Equal("/storage/1234-5678/RAW", DialogService.ResolveAndroidStoragePathString("content://com.android.externalstorage.documents/tree/1234-5678%3ARAW"));
        }

        [Fact]
        public async Task LibraryViewModel_UsesPlatformSafBridge_WhenPosixDirectoryMissing()
        {
            const string virtualRoot = "/saf_virtual/CameraDngs";
            const string virtualSub = "/saf_virtual/CameraDngs/Sub";
            const string file1 = "/saf_virtual/CameraDngs/IMG_001.DNG";
            const string file2 = "/saf_virtual/CameraDngs/Sub/IMG_002.dng";
            string stagedTmp = Path.Combine(Path.GetTempPath(), $"fujify_saf_test_{Guid.NewGuid():N}.dng");
            File.WriteAllBytes(stagedTmp, [1, 2, 3, 4]);

            var prevExists = DialogService.PlatformDirectoryExistsResolver;
            var prevEnum = DialogService.PlatformDirectoryEnumerator;
            var prevMat = DialogService.PlatformFileMaterializer;

            try
            {
                DialogService.PlatformDirectoryExistsResolver = p =>
                    string.Equals(p, virtualRoot, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p, virtualSub, StringComparison.OrdinalIgnoreCase);

                DialogService.PlatformDirectoryEnumerator = p =>
                {
                    if (string.Equals(p, virtualRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        return new[]
                        {
                            new PlatformDirectoryEntry(file1, "IMG_001.DNG", false, 1024 * 1024),
                            new PlatformDirectoryEntry(virtualSub, "Sub", true, 0),
                            new PlatformDirectoryEntry("/saf_virtual/CameraDngs/ignore.jpg", "ignore.jpg", false, 500)
                        };
                    }
                    if (string.Equals(p, virtualSub, StringComparison.OrdinalIgnoreCase))
                    {
                        return new[]
                        {
                            new PlatformDirectoryEntry(file2, "IMG_002.dng", false, 2048 * 1024)
                        };
                    }
                    return null;
                };

                DialogService.PlatformFileMaterializer = _ => stagedTmp;

                var settingsSvc = new TestSettingsService();
                var catalogSvc = new PhotoCatalogService(Path.Combine(Path.GetTempPath(), $"cat_{Guid.NewGuid():N}.json"), persistToDisk: false);
                var tcsEdited = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);

                var lib = new LibraryViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    settingsSvc,
                    catalogSvc,
                    new[] { ".raf", ".dng", ".arw" },
                    ownerResolver: () => null,
                    openInConvert: _ => { },
                    openInEditor: p => tcsEdited.TrySetResult(p))
                {
                    UiDispatch = static action => action()
                };

                Assert.True(await AddFolderAndWaitForScanAsync(lib, virtualRoot, expectedCount: 2));

                Assert.Equal(2, lib.FilteredPhotos.Count);
                Assert.Contains(lib.FilteredPhotos, p => p.FileName == "IMG_001.DNG");
                Assert.Contains(lib.FilteredPhotos, p => p.FileName == "IMG_002.dng");

                lib.OpenSelectedInEditorCommand.Execute(null);
                var resultPaths = await tcsEdited.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(2, resultPaths.Count);
                Assert.All(resultPaths, p => Assert.Equal(stagedTmp, p));
            }
            finally
            {
                DialogService.PlatformDirectoryExistsResolver = prevExists;
                DialogService.PlatformDirectoryEnumerator = prevEnum;
                DialogService.PlatformFileMaterializer = prevMat;
                try { if (File.Exists(stagedTmp)) File.Delete(stagedTmp); } catch { }
            }
        }

        [Fact]
        public void PhotoEditorViewModel_MobileSubmenuDrawer_HidesFilmstripBarToSaveSpace()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_filmbar_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string dng = Path.Combine(tempDir, "test.dng");
                File.WriteAllBytes(dng, [1, 2, 3, 4]);

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: new TestSettingsService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths(new[] { dng }, selectFirst: false);
                Assert.True(vm.HasPhotos);

                // Desktop keeps filmstrip visible regardless of drawer state
                vm.IsMobileLayout = false;
                vm.IsMobileDrawerOpen = false;
                Assert.True(vm.IsFilmstripBarVisible);
                vm.IsMobileDrawerOpen = true;
                Assert.True(vm.IsFilmstripBarVisible);

                // Mobile shows filmstrip when drawer is closed, hides it when submenu opens over it
                vm.IsMobileLayout = true;
                vm.IsMobileDrawerOpen = false;
                Assert.True(vm.IsFilmstripBarVisible);

                vm.SelectMobileTab("Light");
                Assert.True(vm.IsMobileDrawerOpen);
                Assert.False(vm.IsFilmstripBarVisible);

                vm.CloseMobileDrawerCommand.Execute(null);
                Assert.False(vm.IsMobileDrawerOpen);
                Assert.True(vm.IsFilmstripBarVisible);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void UltraHdrJpegEncoder_EncodesValidGainmapAndContainerXmp()
        {
            byte[] primaryJpg;
            byte[] sdrBgra = new byte[32 * 32 * 4];
            for (int i = 0; i < 32 * 32; i++)
            {
                sdrBgra[i * 4] = 200;
                sdrBgra[i * 4 + 1] = 210;
                sdrBgra[i * 4 + 2] = 240;
                sdrBgra[i * 4 + 3] = 255;
            }
            using (var bmp = new SkiaSharp.SKBitmap(32, 32, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque))
            {
                System.Runtime.InteropServices.Marshal.Copy(sdrBgra, 0, bmp.GetPixels(), sdrBgra.Length);
                using var img = SkiaSharp.SKImage.FromBitmap(bmp);
                using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                primaryJpg = data.ToArray();
            }

            byte[] ultraHdr = UltraHdrJpegEncoder.EncodeFromSdrBytes(primaryJpg, sdrBgra, 32, 32, sdrIsBgra: true, highlightBoostEv: 2.5f);
            Assert.True(ultraHdr.Length > primaryJpg.Length + 100);
            Assert.Equal((byte)0xFF, ultraHdr[0]);
            Assert.Equal((byte)0xD8, ultraHdr[1]);
            Assert.Equal((byte)0xFF, ultraHdr[^2]);
            Assert.Equal((byte)0xD9, ultraHdr[^1]);

            string ascii = System.Text.Encoding.ASCII.GetString(ultraHdr);
            Assert.Contains("hdrgm:Version=\"1.0\"", ascii);
            Assert.Contains("Item:Semantic=\"GainMap\"", ascii);
            Assert.Contains("MPF\0", ascii);
        }

        [Fact]
        public void UltraHdrJpegEncoder_GainMapDistinguishesRedFromBlueInBothChannelOrders()
        {
            const int size = 32;
            // Left half pure red, right half pure blue. The editor hands this over as
            // RGBA; the camera hands over the equivalent pixels in BGRA order.
            byte[] mixedRgba = new byte[size * size * 4];
            byte[] mixedBgra = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int i = (y * size + x) * 4;
                    bool red = x < size / 2;
                    mixedRgba[i] = red ? (byte)255 : (byte)0;
                    mixedRgba[i + 1] = 0;
                    mixedRgba[i + 2] = red ? (byte)0 : (byte)255;
                    mixedRgba[i + 3] = 255;
                    mixedBgra[i] = mixedRgba[i + 2];
                    mixedBgra[i + 1] = mixedRgba[i + 1];
                    mixedBgra[i + 2] = mixedRgba[i];
                    mixedBgra[i + 3] = 255;
                }
            }
            byte[] primary = EncodeRgbaJpeg(mixedRgba, size, size);

            var rgba = GainMapHalves(UltraHdrJpegEncoder.EncodeFromSdrBytes(
                primary, mixedRgba, size, size, sdrIsBgra: false));
            var bgra = GainMapHalves(UltraHdrJpegEncoder.EncodeFromSdrBytes(
                primary, mixedBgra, size, size, sdrIsBgra: true));

            // The encoder's highlight-boosted pseudo HDR values the blue half higher
            // than the red half. Reading RGBA as BGRA swaps the halves and flips this.
            Assert.True(rgba.BlueHalf > rgba.RedHalf + 20,
                $"RGBA: red half {rgba.RedHalf:F1}, blue half {rgba.BlueHalf:F1}");
            Assert.True(bgra.BlueHalf > bgra.RedHalf + 20,
                $"BGRA: red half {bgra.RedHalf:F1}, blue half {bgra.BlueHalf:F1}");
            Assert.InRange(Math.Abs(rgba.RedHalf - bgra.RedHalf), 0, 3);
            Assert.InRange(Math.Abs(rgba.BlueHalf - bgra.BlueHalf), 0, 3);
        }

        private static (double RedHalf, double BlueHalf) GainMapHalves(byte[] ultraHdr)
        {
            byte[] gainmap = ParseGainMap(ultraHdr);
            using var decoded = SKBitmap.Decode(gainmap);
            Assert.NotNull(decoded);
            Assert.Equal(32, decoded!.Width);
            Assert.Equal(32, decoded.Height);
            double red = 0, blue = 0;
            int redCount = 0, blueCount = 0;
            for (int y = 0; y < decoded.Height; y++)
            {
                for (int x = 0; x < decoded.Width; x++)
                {
                    double value = decoded.GetPixel(x, y).Red;
                    if (x < 8)
                    {
                        red += value;
                        redCount++;
                    }
                    else if (x >= 24)
                    {
                        blue += value;
                        blueCount++;
                    }
                }
            }
            return (red / redCount, blue / blueCount);
        }

        private static byte[] ParseGainMap(byte[] ultraHdr)
        {
            const string marker = "Item:Semantic=\"GainMap\" Item:Length=\"";
            string ascii = Encoding.ASCII.GetString(ultraHdr);
            int at = ascii.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(at >= 0, "the XMP should declare the gain map length");
            int start = at + marker.Length;
            int end = ascii.IndexOf('"', start);
            Assert.True(end > start, "the gain map length should be a number");
            int length = int.Parse(ascii.Substring(start, end - start));
            Assert.InRange(length, 4, ultraHdr.Length);
            byte[] gainmap = ultraHdr.AsSpan(ultraHdr.Length - length).ToArray();
            Assert.Equal((byte)0xFF, gainmap[0]);
            Assert.Equal((byte)0xD8, gainmap[1]);
            return gainmap;
        }

        private static byte[] EncodeRgbaJpeg(byte[] rgba, int width, int height)
        {
            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());
            using var data = SKData.CreateCopy(rgba);
            using var image = SKImage.FromPixels(info, data, width * 4);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            return encoded.ToArray();
        }

        [Fact]
        public void RawBurstStackerAndDngWriter_StacksBurstAppliesSuperResAndWritesValidDng()
        {
            const int w = 16, h = 16;
            var frames = new List<Fujify.Services.Camera.CameraRawFrame>();
            for (int f = 0; f < 4; f++)
            {
                ushort[] px = new ushort[w * h];
                for (int i = 0; i < px.Length; i++)
                {
                    px[i] = (ushort)(1000 + f * 10);
                }
                frames.Add(new Fujify.Services.Camera.CameraRawFrame
                {
                    Pixels = px,
                    Width = w,
                    Height = h,
                    CfaPattern = 0,
                    BlackLevels = [64f, 64f, 64f, 64f],
                    WhiteLevel = 4095f,
                    Make = "TestCam",
                    Model = "BurstSensor"
                });
            }

            var stacked = Fujify.Services.Camera.RawBurstStackerAndDngWriter.StackBurst(frames, enableSuperResolution: false);
            Assert.Equal(w, stacked.Width);
            Assert.Equal(h, stacked.Height);
            Assert.InRange(stacked.Pixels[0], (ushort)1000, (ushort)1040);

            var sr = Fujify.Services.Camera.RawBurstStackerAndDngWriter.StackBurst(frames, enableSuperResolution: true);
            Assert.Equal(w * 2, sr.Width);
            Assert.Equal(h * 2, sr.Height);

            string tempDng = Path.Combine(Path.GetTempPath(), $"fujify_burst_{Guid.NewGuid():N}.dng");
            try
            {
                Fujify.Services.Camera.RawBurstStackerAndDngWriter.WriteDng(sr, tempDng);
                byte[] dngBytes = File.ReadAllBytes(tempDng);
                Assert.True(dngBytes.Length > sr.Width * sr.Height * 2);
                Assert.Equal((byte)'I', dngBytes[0]);
                Assert.Equal((byte)'I', dngBytes[1]);
                Assert.Equal((ushort)42, BitConverter.ToUInt16(dngBytes, 2));
            }
            finally
            {
                try { if (File.Exists(tempDng)) File.Delete(tempDng); } catch { }
            }
        }

        [Fact]
        public async Task PhotoCameraViewModel_HyperfocalGridBurstAndOpticalShaders_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_cam_adv_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var mockCam = new TestMobileCameraService(tempDir);
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false),
                    cameraService: mockCam);

                await vm.StartCameraSessionAsync();

                // Grid cycling
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.RuleOfThirds, vm.GridMode);
                vm.CycleGridModeCommand.Execute(null);
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.GoldenRatio, vm.GridMode);
                vm.CycleGridModeCommand.Execute(null);
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.Crosshair, vm.GridMode);
                vm.CycleGridModeCommand.Execute(null);
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.Diagonal, vm.GridMode);
                vm.CycleGridModeCommand.Execute(null);
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.Off, vm.GridMode);

                // Hyperfocal calculation & lock
                float hypD = PhotoCameraViewModel.CalculateHyperfocalDiopters(24f, 1.8f);
                Assert.True(hypD > 0f && hypD < 1f);
                vm.SetHyperfocalFocusCommand.Execute(null);
                Assert.True(vm.IsManualFocus);
                Assert.True(vm.IsHyperfocalActive);
                Assert.True(mockCam.LastAppliedSettings.FocusDistanceDiopters > 0f);

                // Burst cycling
                vm.CycleRawBurstModeCommand.Execute(null);
                Assert.Equal(RawBurstStackMode.Stack4x, vm.RawBurstMode);
                vm.CycleRawBurstModeCommand.Execute(null);
                Assert.Equal(RawBurstStackMode.SuperRes2x, vm.RawBurstMode);

                // Optical shader recipe parameters
                mockCam.ExpectedOptical = (0.4f, 0.35f, 0.25f, 0.2f);
                vm.BleachBypass = 40f;
                vm.HighlightDiffusion = 35f;
                vm.Halation = 25f;
                vm.Fade = 20f;
                await mockCam.OpticalMatched.Task.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(40f, vm.BleachBypass);
                Assert.Equal(35f, vm.HighlightDiffusion);
                Assert.Equal(25f, vm.Halation);
                Assert.Equal(20f, vm.Fade);
                Assert.Contains(mockCam.OpticalUpdates, o =>
                    o.BleachBypass == 0.4f &&
                    o.HighlightDiffusion == 0.35f &&
                    o.Halation == 0.25f &&
                    o.Fade == 0.2f);

                var renderer = new Fujify.Services.Camera.RealTimeFilmPreviewRenderer();
                renderer.RebuildCompositeLut(new RawEditParameters
                {
                    FilmProfile = FilmProfileId.ClassicChrome,
                    BleachBypass = 50f,
                    Fade = 30f
                });
                var cube = renderer.GetCompositeCubeCopy();
                Assert.Equal(33, Fujify.Services.Camera.RealTimeFilmPreviewRenderer.CubeSize);
                Assert.Equal(33 * 33 * 33 * 3, cube.Length);
                Assert.True(cube[0] > 0.01f); // Matte Fade lifts pure black (0,0,0)
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
