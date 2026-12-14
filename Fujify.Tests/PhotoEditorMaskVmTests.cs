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
using System.Diagnostics;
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
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S54: the Mask command surface regressed at the S52 cleanup/engine
    /// swap while every model-level mask test kept passing. This drives the
    /// real view-model commands on the real GreyCard seam and a Nikon RAW:
    /// add a brush, linear, radial, luma and colour mask, select one,
    /// remove one, adjust exposure/feather/amount and toggle the overlay.
    /// The seam decorator forwards to the native engine and records what
    /// the engine was actually asked for, so a silently dropped mask, a
    /// stale edit or a missing overlay token fails here.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class PhotoEditorMaskVmTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public PhotoEditorMaskVmTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public async Task MaskCommands_OnTheRealGreyCardSeam_AddSelectAdjustRemove()
        {
            if (!GreyCardNative.IsAvailable || !DngLabNative.IsAvailable)
            {
                _output.WriteLine("GreyCard/DngLab native unavailable; skipped.");
                return;
            }
            string? raw = RawPath("Nikon-Z6.NEF");
            if (raw == null)
            {
                _output.WriteLine("Nikon-Z6.NEF missing; skipped.");
                return;
            }
            var real = new GreyCardRenderEngine();
            await using var seam = new RecordingEngine(real);
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                seam);
            vm.IsFullResolutionPreview = false;

            var item = new EditorPhotoItem(raw);
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;

            SpinUntil(
                () => seam.Any(r => r.Edit.Masks.Count == 0) ||
                      (vm.StatusMessage?.StartsWith("Decode error") ?? false),
                TimeSpan.FromSeconds(120));
            Assert.True(seam.Any(r => r.Edit.Masks.Count == 0),
                $"the initial preview never reached the engine: {vm.StatusMessage} {seam.Diagnose()}");

            Assert.True(vm.Controls.MasksEnabled,
                $"the GreyCard engine must report the Masks group as supported: {vm.Controls.MasksReason}");
            Assert.False(vm.IsMaskMode);

            int overlayInvalidations = 0;
            vm.MaskOverlayInvalidated += () => Interlocked.Increment(ref overlayInvalidations);

            vm.IsMaskMode = true;
            Assert.True(vm.IsMaskMode, "IsMaskMode must switch on when the engine supports masks");
            Assert.True(vm.IsShowingActiveMaskOverlay == false);

            // ---- Brush mask --------------------------------------------------
            vm.SelectMaskToolCommand.Execute("Brush");
            Assert.Equal(MaskComponentType.Brush, vm.ActiveMaskTool);
            vm.StartNewBrushStroke(0.42f, 0.44f);
            vm.StartNewBrushStroke(0.48f, 0.52f);
            vm.CommitMaskInteraction();

            Assert.Single(vm.Masks);
            MaskItemViewModel? brushMask = vm.SelectedMask;
            Assert.NotNull(brushMask);
            Assert.Single(vm.SelectedPhoto!.EditParameters.Masks);
            Assert.Single(brushMask!.Model.Components);
            Assert.Equal(MaskComponentType.Brush, brushMask.Model.Components[0].Type);
            Assert.NotEmpty(brushMask.Model.Components[0].Strokes);
            Assert.True(overlayInvalidations > 0, "adding a brush mask must invalidate the canvas overlay");
            Assert.True(vm.IsShowingActiveMaskOverlay);

            bool brushReachedEngine = SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == brushMask.Id &&
                                    r.Edit.Masks.Count == 1 &&
                                    r.Edit.Masks[0].Components.Any(c => c.Type == MaskComponentType.Brush)),
                TimeSpan.FromSeconds(30));
            Assert.True(brushReachedEngine,
                "the brush mask and its overlay token must reach the next engine preview. " + seam.Diagnose());

            // ---- Linear mask -------------------------------------------------
            vm.SelectMaskToolCommand.Execute("LinearGradient");
            Assert.Equal(MaskComponentType.LinearGradient, vm.ActiveMaskTool);
            MaskComponent linear = vm.CreateMaskWithComponent(
                MaskComponentType.LinearGradient, MaskBooleanOp.Add, initializeDefaults: true);
            linear.StartX = 0.42f;
            linear.StartY = 0.25f;
            linear.EndX = 0.60f;
            linear.EndY = 0.75f;
            vm.CommitMaskInteraction();

            Assert.Equal(2, vm.Masks.Count);
            MaskItemViewModel linearMask = vm.SelectedMask!;
            Assert.Equal(linearMask.Id, vm.Masks[1].Id);
            Assert.Equal(MaskComponentType.LinearGradient, vm.SelectedMaskComponent?.Model.Type);
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == linearMask.Id &&
                                    r.Edit.Masks.Count == 2 &&
                                    r.Edit.Masks[1].Components.Any(c => c.Type == MaskComponentType.LinearGradient)),
                TimeSpan.FromSeconds(30)),
                "the linear mask must reach the next engine preview. " + seam.Diagnose());

            // ---- Radial mask --------------------------------------------------
            vm.SelectMaskToolCommand.Execute("RadialGradient");
            MaskComponent radial = vm.CreateMaskWithComponent(
                MaskComponentType.RadialGradient, MaskBooleanOp.Add, initializeDefaults: true);
            radial.CenterX = 0.62f;
            radial.CenterY = 0.55f;
            radial.RadiusX = 0.22f;
            radial.RadiusY = 0.18f;
            vm.CommitMaskInteraction();

            Assert.Equal(3, vm.Masks.Count);
            MaskItemViewModel radialMask = vm.SelectedMask!;
            Assert.Equal(radialMask.Id, vm.Masks[2].Id);
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == radialMask.Id &&
                                    r.Edit.Masks.Count == 3 &&
                                    r.Edit.Masks[2].Components.Any(c => c.Type == MaskComponentType.RadialGradient)),
                TimeSpan.FromSeconds(30)),
                "the radial mask must reach the next engine preview. " + seam.Diagnose());

            // ---- Luma range mask -----------------------------------------------
            vm.SelectMaskToolCommand.Execute("LuminanceRange");
            Assert.Equal(MaskComponentType.LuminanceRange, vm.ActiveMaskTool);
            vm.CreateOrSelectMaskCommand.Execute("LuminanceRange");
            vm.SelectedComponentLumaMin = 30f;
            vm.SelectedComponentLumaMax = 70f;
            vm.CommitMaskInteraction();

            Assert.Equal(4, vm.Masks.Count);
            MaskItemViewModel lumaMask = vm.SelectedMask!;
            MaskComponent luma = lumaMask.Model.Components[0];
            Assert.Equal(MaskComponentType.LuminanceRange, luma.Type);
            Assert.Equal(0.30f, luma.MinLuma, 3);
            Assert.Equal(0.70f, luma.MaxLuma, 3);
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == lumaMask.Id &&
                                    r.Edit.Masks.Count == 4 &&
                                    r.Edit.Masks[3].Components.Any(c => c.Type == MaskComponentType.LuminanceRange &&
                                                                        MathF.Abs(c.MinLuma - 0.30f) < 0.01f)),
                TimeSpan.FromSeconds(30)),
                "the luma range mask and its window must reach the next engine preview. " + seam.Diagnose());

            // ---- Colour range mask --------------------------------------------
            vm.SelectMaskToolCommand.Execute("ColorRange");
            Assert.Equal(MaskComponentType.ColorRange, vm.ActiveMaskTool);
            vm.CreateOrSelectMaskCommand.Execute("ColorRange");
            vm.SelectedComponentColorHueDeg = 180f;
            vm.SelectedComponentColorRange = 60f;
            vm.CommitMaskInteraction();

            Assert.Equal(5, vm.Masks.Count);
            MaskItemViewModel colorMask = vm.SelectedMask!;
            Assert.Equal(MaskComponentType.ColorRange, colorMask.Model.Components[0].Type);
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == colorMask.Id &&
                                    r.Edit.Masks.Count == 5 &&
                                    r.Edit.Masks[4].Components.Any(c => c.Type == MaskComponentType.ColorRange &&
                                                                        MathF.Abs(c.TargetHue - 0.5f) < 0.01f)),
                TimeSpan.FromSeconds(30)),
                "the colour range mask and its hue must reach the next engine preview. " + seam.Diagnose());

            // ---- Select an earlier mask ---------------------------------------
            vm.SelectMaskItemCommand.Execute(vm.Masks[1]);
            Assert.Equal(linearMask.Id, vm.SelectedMask?.Id);
            Assert.Equal(MaskComponentType.LinearGradient, vm.SelectedMaskComponent?.Model.Type);
            Assert.True(vm.Masks[0].IsSelected == false && vm.Masks[1].IsSelected,
                "the mask row selection must move");

            // ---- Adjust exposure, feather and amount ---------------------------
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == linearMask.Id && r.Edit.Masks.Count == 5),
                TimeSpan.FromSeconds(30)),
                "selecting a mask must re-request its overlay token over the five-mask edit. " + seam.Diagnose());
            ulong? frameBefore = seam.Last(r => r.Request.OverlayMaskId == linearMask.Id &&
                                               r.Edit.Masks.Count == 5)?.FrameHash;

            vm.SelectedMaskExposureEv = 1.5f;
            Assert.Equal(1.5f, vm.SelectedMask!.Model.Adjustments.ExposureEv);
            vm.SelectedComponentFeather = 85f;
            Assert.Equal(85f, vm.SelectedMaskComponent!.Model.Feather);
            vm.SelectedMaskAmount = 130f;
            Assert.Equal(130f, vm.SelectedMask!.Model.Adjustments.Amount);

            // An adjustment hides the overlay so the effect is visible; the
            // edit must still reach the engine with the new values.
            bool adjusted = SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == null &&
                                    r.Edit.Masks.Count == 5 &&
                                    r.Edit.Masks.Any(m => m.Id == linearMask.Id &&
                                                          m.Adjustments.ExposureEv == 1.5f &&
                                                          m.Adjustments.Amount == 130f &&
                                                          m.Components.Any(c => c.Type == MaskComponentType.LinearGradient &&
                                                                                c.Feather == 85f))),
                TimeSpan.FromSeconds(30));
            Assert.True(adjusted,
                "the exposure, feather and amount sliders must reach the engine edit. " + seam.Diagnose());
            ulong? frameAdjustedNoOverlay = seam.Last(
                r => r.Request.OverlayMaskId == null &&
                     r.Edit.Masks.Any(m => m.Id == linearMask.Id && m.Adjustments.ExposureEv == 1.5f))?.FrameHash;

            // ---- Overlay toggle -------------------------------------------------
            vm.ShowMaskOverlay = true;
            Assert.True(vm.IsShowingActiveMaskOverlay);
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == linearMask.Id &&
                                    r.Edit.Masks.Any(m => m.Id == linearMask.Id && m.Adjustments.ExposureEv == 1.5f)),
                TimeSpan.FromSeconds(30)),
                "overlay on must request the selected mask's token with the adjusted edit. " + seam.Diagnose());
            ulong? frameAdjustedOverlay = seam.Last(
                r => r.Request.OverlayMaskId == linearMask.Id &&
                     r.Edit.Masks.Any(m => m.Id == linearMask.Id && m.Adjustments.ExposureEv == 1.5f))?.FrameHash;

            Assert.NotNull(frameBefore);
            Assert.NotNull(frameAdjustedOverlay);
            Assert.NotNull(frameAdjustedNoOverlay);
            Assert.NotEqual(frameBefore, frameAdjustedOverlay);
            Assert.NotEqual(frameAdjustedNoOverlay, frameAdjustedOverlay);

            vm.ShowMaskOverlay = false;
            Assert.False(vm.IsShowingActiveMaskOverlay);
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Request.OverlayMaskId == null &&
                                    r.Edit.Masks.Any(m => m.Id == linearMask.Id && m.Adjustments.ExposureEv == 1.5f)),
                TimeSpan.FromSeconds(30)),
                "overlay off must render the adjusted edit without an overlay token. " + seam.Diagnose());

            // The live drag proxy must reach the real engine; it used to be
            // handed a MemoryOpenImage the GreyCard engine rejects.
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Request.ImageAlreadyTransformed),
                TimeSpan.FromSeconds(10)),
                "the live mask proxy render must reach the real GreyCard engine. " + seam.Diagnose());
            Assert.Null(seam.LastError);

            // ---- Remove the selected linear mask -------------------------------
            vm.DeleteMaskCommand.Execute(linearMask);
            Assert.Equal(4, vm.Masks.Count);
            Assert.Equal(4, vm.SelectedPhoto.EditParameters.Masks.Count);
            Assert.DoesNotContain(vm.Masks, m => m.Id == linearMask.Id);
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Edit.Masks.Count == 4),
                TimeSpan.FromSeconds(30)),
                "removing a mask must reach the next engine preview. " + seam.Diagnose());

            // The Done button in the mask card ends the mode and the overlay.
            vm.ToggleMaskModeCommand.Execute(null);
            Assert.False(vm.IsMaskMode);
            Assert.False(vm.IsShowingActiveMaskOverlay);
        }

        [Fact]
        public async Task HealCommands_OnTheRealGreyCardSeam_AddUndoAndPreviewChanges()
        {
            if (!GreyCardNative.IsAvailable || !DngLabNative.IsAvailable)
            {
                _output.WriteLine("GreyCard/DngLab native unavailable; skipped.");
                return;
            }
            string? raw = RawPath("Nikon-Z6.NEF");
            if (raw == null)
            {
                _output.WriteLine("Nikon-Z6.NEF missing; skipped.");
                return;
            }
            var real = new GreyCardRenderEngine();
            await using var seam = new RecordingEngine(real);
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                seam);
            vm.IsFullResolutionPreview = false;

            var item = new EditorPhotoItem(raw);
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;

            SpinUntil(
                () => seam.Any(r => r.Edit.Spots.Count == 0 && r.Edit.Masks.Count == 0) ||
                      (vm.StatusMessage?.StartsWith("Decode error") ?? false),
                TimeSpan.FromSeconds(120));
            Assert.True(seam.Any(r => r.Edit.Spots.Count == 0 && r.Edit.Masks.Count == 0),
                $"the initial preview never reached the engine: {vm.StatusMessage} {seam.Diagnose()}");

            Assert.True(vm.Controls.RetouchEnabled);
            vm.IsSpotMode = true;
            Assert.True(vm.IsSpotMode);

            ulong? frameBefore = seam.Last(r => r.Edit.Spots.Count == 0)?.FrameHash;

            vm.StartSpotAtNormalized(0.5f, 0.5f);
            vm.CommitRetouchInteraction();
            Assert.Equal(1, vm.SpotsCount);
            Assert.Single(vm.SelectedPhoto.EditParameters.Spots);

            bool spotReachedEngine = SpinUntil(
                () => seam.Any(r => r.Edit.Spots.Count == 1),
                TimeSpan.FromSeconds(30));
            Assert.True(spotReachedEngine,
                "a heal spot must reach the next engine preview. " + seam.Diagnose());

            ulong? frameAfter = seam.Last(r => r.Edit.Spots.Count == 1)?.FrameHash;
            Assert.NotNull(frameBefore);
            Assert.NotNull(frameAfter);
            Assert.NotEqual(frameBefore, frameAfter);

            // Undo the spot and confirm the engine sees the clean edit again.
            long before = seam.Count;
            vm.UndoLastSpotCommand.Execute(null);
            Assert.Equal(0, vm.SpotsCount);
            Assert.True(SpinUntil(
                () => seam.Any(r => r.Edit.Spots.Count == 0 && r.Sequence > before),
                TimeSpan.FromSeconds(30)),
                "undo must send the clean edit again. " + seam.Diagnose());
        }

        private static string? RawPath(string name)
        {
            string? root = FindRepoRoot();
            if (root == null) return null;
            string path = Path.Combine(root, "test_files", name);
            return File.Exists(path) ? path : null;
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

        private static bool SpinUntil(Func<bool> condition, TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (!condition() && sw.Elapsed < timeout)
            {
                Thread.Sleep(10);
            }
            return condition();
        }

        private sealed record PreviewRecord(
            long Sequence,
            RenderPreviewRequest Request,
            RawEditParameters Edit,
            ulong? FrameHash);

        /// <summary>
        /// The real GreyCard engine behind a recorder, so the test can
        /// prove what the view model asked the native engine for while the
        /// native engine still produces every frame.
        /// </summary>
        private sealed class RecordingEngine : IRenderEngine
        {
            private readonly GreyCardRenderEngine _inner;
            private readonly object _gate = new();
            private readonly System.Collections.Generic.List<PreviewRecord> _records = new();
            private long _sequence;
            private int _inFlight;
            private long _entered;
            public volatile string? LastError;

            public RecordingEngine(GreyCardRenderEngine inner) => _inner = inner;

            public RenderEngineKind Kind => _inner.Kind;
            public RenderEngineCapabilities Capabilities => _inner.Capabilities;
            public int Count { get { lock (_gate) { return _records.Count; } } }

            public PreviewRecord? Last(Func<PreviewRecord, bool> predicate)
            {
                lock (_gate) { return _records.LastOrDefault(predicate); }
            }

            public bool Any(Func<PreviewRecord, bool> predicate)
            {
                lock (_gate) { return _records.Any(predicate); }
            }

            public string Diagnose()
            {
                lock (_gate)
                {
                    return $"records={_records.Count}, entered={_entered}, inFlight={_inFlight}, " +
                           $"last error={LastError ?? "none"}, " +
                           $"tail=[{string.Join("; ", _records.TakeLast(4).Select(r =>
                               $"#{r.Sequence} masks={r.Edit.Masks.Count} overlay={r.Request.OverlayMaskId} spots={r.Edit.Spots.Count}"))}]";
                }
            }

            public Task<IOpenImage> OpenAsync(string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                _inner.OpenAsync(path, options, ct);

            public void SetEdit(RawEditParameters edit) => _inner.SetEdit(edit);
            public RawEditParameters GetEdit() => _inner.GetEdit();

            public Task<float> ComputeBaseLiftAsync(string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                _inner.ComputeBaseLiftAsync(rawPath, image, fujiDevelopmentDr, ct);

            public async Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                lock (_gate) { _inFlight++; _entered++; }
                try
                {
                    PreviewFrame frame = await _inner.RenderPreviewAsync(
                        image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct).ConfigureAwait(false);
                    lock (_gate)
                    {
                        _inFlight--;
                        _records.Add(new PreviewRecord(
                            Interlocked.Increment(ref _sequence), request, edit, Hash(frame.BgraBytes)));
                        Monitor.PulseAll(_gate);
                    }
                    return frame;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lock (_gate) { _inFlight--; }
                    LastError = ex.Message;
                    throw;
                }
            }

            private static ulong Hash(byte[] bytes)
            {
                ulong hash = 14695981039346656037UL;
                for (int i = 0; i < bytes.Length; i += 7)
                {
                    hash ^= bytes[i];
                    hash *= 1099511628211UL;
                }
                hash ^= (ulong)bytes.Length;
                return hash;
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                _inner.GetPreviewSizeAsync(image, edit, useFullResolution, applyCrop, applyStraighten, ct);

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin,
                float asShotTint, RenderPreviewRequest request, CancellationToken ct = default) =>
                _inner.RenderDisplayLinearAsync(image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);

            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                _inner.ExportAsync(rawPath, outputPath, edit, settings, fujiDevelopmentDr, overrideBaseLiftEv, progress, ct);

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight,
                CancellationToken ct = default) =>
                _inner.ComputeScopesAsync(bgra, width, height, kind, outWidth, outHeight, ct);

            public void Cancel() => _inner.Cancel();
            public ValueTask DisposeAsync() => _inner.DisposeAsync();
        }

        private sealed class NoopMetadataService : IMetadataService
        {
            public string GetCameraMakeAndModel(string filePath) => "Nikon Z6";
            public int GetOrientation(string filePath) => 1;
            public ExifData? GetExifData(string filePath) => null;
            public MetadataResult InjectFujifilmMetadata(
                string dngFilePath, string? outputFolder, bool createBackup, bool isOriginallyDng,
                string? customOutputFilePath = null, string targetUniqueCameraModel = "Fujifilm X-T5",
                string? sourceRawFilePath = null) => throw new NotSupportedException();
            public Task<MetadataResult> InjectFujifilmMetadataAsync(
                string dngFilePath, string? outputFolder, bool createBackup, bool isOriginallyDng,
                string? customOutputFilePath = null, string targetUniqueCameraModel = "Fujifilm X-T5",
                string? sourceRawFilePath = null, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public void CleanupTemporaryFiles(
                string dngFilePath, bool useOutputPath, bool createBackup, bool isOriginallyDng) { }
        }

        private sealed class NoopDialogService : IDialogService
        {
            public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true) =>
                Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(
                Window? owner, string title, string message, string? confirmText = null,
                string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(
                Window? owner, string destinationFilePath) =>
                Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(
                Window? owner, string title, bool allowMultiple = true) =>
                Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(
                Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions) =>
                Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title) =>
                Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Window? owner) => Task.CompletedTask;
        }
    }
}
