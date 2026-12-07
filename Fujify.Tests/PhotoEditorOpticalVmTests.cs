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
    // the compare frame drops the finish. The fake records the edit it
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
        public async Task DynamicRangeSlider_InheritsTheDrStepAndClamps()
        {
            var vm = CreateVm(out RecordingFakeSeam seam, PathWithExtension());

            vm.DynamicRange = 200;
            Assert.Equal(200f, vm.GreyCardDynamicRange);

            vm.GreyCardDynamicRange = 137f;
            Assert.Equal(137f, vm.GreyCardDynamicRange);
            Assert.Equal(137f, vm.SelectedPhoto!.EditParameters.GreyCardDynamicRange);
            Assert.True(await seam.WaitForAsync(
                    r => r.Edit.GreyCardDynamicRange == 137f,
                    TimeSpan.FromSeconds(5)),
                "the continuous Dynamic range slider must reach the engine");

            vm.GreyCardDynamicRange = 50f;
            Assert.Equal(100f, vm.GreyCardDynamicRange);
            vm.GreyCardDynamicRange = 500f;
            Assert.Equal(400f, vm.GreyCardDynamicRange);
        }

        [Fact]
        public void CatalogReset_ClearsBothDynamicRangeFields()
        {
            EditControlDefinition definition =
                EditControlCatalog.Get(EditControlGroup.DynamicRange);
            var edit = new RawEditParameters
            {
                DynamicRange = 400,
                GreyCardDynamicRange = 250f
            };
            Assert.True(definition.IsModified(edit));

            definition.Reset(edit);

            Assert.Equal(100, edit.DynamicRange);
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
            vm.GreyCardDynamicRange = 250f;

            vm.IsComparingOriginal = true;
            Assert.True(await seam.WaitForAsync(
                    r => r.Request.ForceNeutralCompare,
                    TimeSpan.FromSeconds(5)),
                "compare must request the neutral frame");

            RawEditParameters neutral = seam.Last(r => r.Request.ForceNeutralCompare).Edit;
            Assert.Equal(100, neutral.DynamicRange);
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
            new(new float[64 * 64 * 3], 64, 64, new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);

        private sealed record PreviewRecord(RenderPreviewRequest Request, RawEditParameters Edit);

        // A GreyCard-shaped engine that records requests and the edit it
        // would map. The engine neutralises a compare frame, so those
        // requests record the neutral copy.
        private sealed class RecordingFakeSeam : IRenderEngine
        {
            private static readonly MethodInfo NeutralOfMethod =
                typeof(GreyCardRenderEngine).GetMethod("NeutralOf", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(nameof(GreyCardRenderEngine), "NeutralOf");

            private readonly object _gate = new();
            private readonly List<PreviewRecord> _records = new();
            public RenderEngineKind Kind => RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: false, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true)
            {
                Controls = GreyCardEditControls.Controls
            };

            public PreviewRecord Last(Func<PreviewRecord, bool> predicate)
            {
                lock (_gate) { return _records.Last(predicate); }
            }

            public Task<bool> WaitForAsync(Func<PreviewRecord, bool> predicate, TimeSpan timeout)
            {
                DateTime deadline = DateTime.UtcNow + timeout;
                lock (_gate)
                {
                    while (true)
                    {
                        if (_records.Any(predicate)) return Task.FromResult(true);
                        TimeSpan remaining = deadline - DateTime.UtcNow;
                        if (remaining <= TimeSpan.Zero) return Task.FromResult(false);
                        Monitor.Wait(_gate, remaining);
                    }
                }
            }

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                Task.FromResult<IOpenImage>(new FakeOpenImage());

            public void SetEdit(RawEditParameters edit) { }
            public RawEditParameters GetEdit() => new();

            public Task<float> ComputeBaseLiftAsync(string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) => Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                RawEditParameters mapped = request.ForceNeutralCompare ? NeutralOf(edit) : edit.Clone();
                lock (_gate)
                {
                    _records.Add(new PreviewRecord(request, mapped));
                    Monitor.PulseAll(_gate);
                }

                int w = request.HasRoi ? Math.Max(1, request.RoiW) : 16;
                int h = request.HasRoi ? Math.Max(1, request.RoiH) : 16;
                byte[] bgra = new byte[w * h * 4];
                Array.Fill(bgra, request.ForceNeutralCompare ? (byte)17 : (byte)221);
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(new PreviewFrame(
                    bgra, w, h, w * 4,
                    request.HasRoi ? request.RoiX : 0, request.HasRoi ? request.RoiY : 0, w, h,
                    1.0, hist, null, request.Generation));
            }

            private static RawEditParameters NeutralOf(RawEditParameters edit) =>
                (RawEditParameters)(NeutralOfMethod.Invoke(null, new object?[] { edit })
                    ?? throw new InvalidOperationException("NeutralOf returned null."));

            public Task<(int Width, int Height)> GetPreviewSizeAsync(IOpenImage image, RawEditParameters edit, bool useFullResolution, bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((64, 64));

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin, float asShotTint, RenderPreviewRequest request, CancellationToken ct = default) =>
                Task.FromResult<LinearPreviewFrame?>(null);

            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight, CancellationToken ct = default) =>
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
