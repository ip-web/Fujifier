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
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Part 3: the editor-side invariants the real-time routing relies on.
    /// A drag keeps at most one debounced settle alive (a newer drag or edit
    /// supersedes the older one instead of growing a queue), the drag
    /// bitmap pool reuses its buffers instead of allocating per frame, and a
    /// develop-affecting drag keeps using the CPU draft path. Everything is
    /// deterministic: the settle CTS is inspected directly and the fake seam
    /// signals its render through a monitor, never a sleep.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorViewportSettleTests
    {
        private static string NewTempDir()
        {
            string directory = Path.Combine(
                Path.GetTempPath(), $"fujify_viewport_settle_{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            return directory;
        }

        private static void DeleteTempDir(string directory)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch { }
        }

        private static PhotoEditorViewModel NewVm(string tempDir, IRenderEngine? seam = null)
        {
            return seam == null
                ? new PhotoEditorViewModel(
                    new NoopDialogService(), new ThumbnailService(), new NoopMetadataService(),
                    catalogService: new PhotoCatalogService(
                        Path.Combine(tempDir, "editor-catalog.json"), persistToDisk: false))
                : new PhotoEditorViewModel(
                    new NoopDialogService(), new ThumbnailService(), new NoopMetadataService(),
                    seam,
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
            SetField(vm, "_selectedPhoto", item);
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            typeof(PhotoEditorViewModel)
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(vm, value);
        }

        private static object? GetField(PhotoEditorViewModel vm, string name)
        {
            return typeof(PhotoEditorViewModel)
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(vm);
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

        private static void PrepareDragVm(PhotoEditorViewModel vm, string path)
        {
            var item = new EditorPhotoItem(path);
            SelectWithoutDecode(vm, item);
            var raw = TinyRaw();
            SetField(vm, "_activePreviewRaw", raw);
            SetField(vm, "_activeDecodedRaw", raw);
            SetField(vm, "_activeDisplayRaw", raw);
            SetField(vm, "_activeFullRaw", raw);
            SetField(vm, "_activeDecodedPath", item.FilePath);
            SetField(vm, "_isFullResolutionPreview", false);
        }

        private static CancellationTokenSource? PendingSettle(PhotoEditorViewModel vm) =>
            (CancellationTokenSource?)GetField(vm, "_settleRefineCts");

        [Fact]
        public void BeginInteractiveEditCancelsThePendingSettle()
        {
            string directory = NewTempDir();
            try
            {
                var vm = NewVm(directory);
                SelectWithoutDecode(vm,
                    new EditorPhotoItem(WriteEmptyFile(directory, "a.NEF")));

                vm.BeginInteractiveEdit();
                vm.EndInteractiveEdit();
                CancellationTokenSource? settle = PendingSettle(vm);
                Assert.NotNull(settle);
                Assert.False(settle!.IsCancellationRequested);

                vm.BeginInteractiveEdit();
                Assert.True(settle.IsCancellationRequested);
                Assert.Null(PendingSettle(vm));
            }
            finally
            {
                DeleteTempDir(directory);
            }
        }

        [Fact]
        public void EndInteractiveEditSchedulesExactlyOneSettle()
        {
            string directory = NewTempDir();
            try
            {
                var vm = NewVm(directory);
                SelectWithoutDecode(vm,
                    new EditorPhotoItem(WriteEmptyFile(directory, "a.NEF")));

                vm.EndInteractiveEdit();
                Assert.Null(PendingSettle(vm));

                vm.BeginInteractiveEdit();
                vm.EndInteractiveEdit();
                CancellationTokenSource? first = PendingSettle(vm);
                Assert.NotNull(first);

                // A second End without a new drag must not schedule another
                // settle: the same CTS is still the only pending one.
                vm.EndInteractiveEdit();
                Assert.Same(first, PendingSettle(vm));
                Assert.False(first!.IsCancellationRequested);

                vm.BeginInteractiveEdit();
            }
            finally
            {
                DeleteTempDir(directory);
            }
        }

        [Fact]
        public void RepeatedDragsSupersedeTheEarlierSettle()
        {
            string directory = NewTempDir();
            try
            {
                var vm = NewVm(directory);
                SelectWithoutDecode(vm,
                    new EditorPhotoItem(WriteEmptyFile(directory, "a.NEF")));

                vm.BeginInteractiveEdit();
                vm.EndInteractiveEdit();
                CancellationTokenSource? first = PendingSettle(vm);
                Assert.NotNull(first);

                vm.BeginInteractiveEdit();
                Assert.True(first!.IsCancellationRequested);
                Assert.Null(PendingSettle(vm));

                vm.EndInteractiveEdit();
                CancellationTokenSource? second = PendingSettle(vm);
                Assert.NotNull(second);
                Assert.NotSame(first, second);
                Assert.False(second!.IsCancellationRequested);

                vm.BeginInteractiveEdit();
            }
            finally
            {
                DeleteTempDir(directory);
            }
        }

        [Fact]
        public void TheDragBitmapPoolAlternatesAndReusesBuffers()
        {
            AvaloniaTestHost.EnsureInitialized();
            SynchronizationContext.SetSynchronizationContext(null);
            string directory = NewTempDir();
            try
            {
                var vm = NewVm(directory);
                MethodInfo getOrCreate = typeof(PhotoEditorViewModel).GetMethod(
                    "GetOrCreateDragWriteableBitmap",
                    BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingMethodException(
                        nameof(PhotoEditorViewModel), "GetOrCreateDragWriteableBitmap");

                var small = Rendered(16, 16);
                var first = (Avalonia.Media.Imaging.WriteableBitmap)getOrCreate.Invoke(vm, [small])!;
                var second = (Avalonia.Media.Imaging.WriteableBitmap)getOrCreate.Invoke(vm, [small])!;
                var third = (Avalonia.Media.Imaging.WriteableBitmap)getOrCreate.Invoke(vm, [small])!;

                Assert.NotSame(first, second);
                Assert.Same(first, third);

                // A different size replaces only the slot it lands in; the
                // other slot keeps serving its size.
                var large = Rendered(32, 20);
                var resized = (Avalonia.Media.Imaging.WriteableBitmap)getOrCreate.Invoke(vm, [large])!;
                Assert.NotSame(first, resized);
                Assert.NotSame(second, resized);
                var nextSmall = (Avalonia.Media.Imaging.WriteableBitmap)getOrCreate.Invoke(vm, [small])!;
                Assert.Same(first, nextSmall);
            }
            finally
            {
                DeleteTempDir(directory);
            }
        }

        private static RenderedPhotoResult Rendered(int width, int height) =>
            new(width, height, new byte[width * height * 4],
                new int[256], new int[256], new int[256], new int[256]);

        [Fact]
        public async Task ADevelopAffectingDragStaysOnTheCpuDraftPath()
        {
            AvaloniaTestHost.EnsureInitialized();
            SynchronizationContext.SetSynchronizationContext(null);
            string directory = NewTempDir();
            try
            {
                using var inline = new InlineUiDispatch();
                var seam = new RecordingFakeSeam();
                var vm = NewVm(directory, seam);
                PrepareDragVm(vm, WriteEmptyFile(directory, "a.NEF"));

                vm.BeginInteractiveEdit();
                try
                {
                    vm.Clarity = 20f;
                    bool drafted = await seam.WaitForAsync(
                        record => record.Request.IsInteractiveDraft &&
                            Math.Abs(record.Edit.Clarity - 20f) < 0.01f,
                        TimeSpan.FromSeconds(10));
                    Assert.True(drafted,
                        "the develop-affecting drag never reached the CPU draft render");
                    // No GPU host was involved in the draft.
                    Assert.Null(vm.ViewportHostForTests);
                }
                finally
                {
                    vm.EndInteractiveEdit();
                }
            }
            finally
            {
                DeleteTempDir(directory);
            }
        }

        /// <summary>An edit with both glows and the WB crossover acting, so a
        /// draft can be checked for what it dropped and what it kept.</summary>
        private static void SetFilmWithGlow(PhotoEditorViewModel vm)
        {
            vm.SelectedPhoto!.EditParameters.Film = new FilmEffectsSettings
            {
                HalationAmount = 40f,
                HalationRadius = 60f,
                DiffusionAmount = 20f,
                DiffusionRadius = 45f,
                WbAmount = 15f,
                WbShadow = 10f,
                WbHighlight = -8f
            };
        }

        /// <summary>With no host to draw the frame, a film-spatial drag still
        /// runs the CPU draft, and the draft carries the whole film: both
        /// glows and the crossover. The glow is only skipped when the host
        /// draws the drag through the GPU stage; the CPU draft always renders
        /// the whole film.</summary>
        [Fact]
        public async Task AFilmSpatialDragDraftsWithTheFullFilmWhenTheHostIsUnavailable()
        {
            AvaloniaTestHost.EnsureInitialized();
            SynchronizationContext.SetSynchronizationContext(null);
            string directory = NewTempDir();
            try
            {
                using var inline = new InlineUiDispatch();
                var seam = new RecordingFakeSeam();
                var vm = NewVm(directory, seam);
                PrepareDragVm(vm, WriteEmptyFile(directory, "a.NEF"));
                SetFilmWithGlow(vm);

                vm.BeginInteractiveEdit();
                try
                {
                    vm.FilmHalationAmount = 55f;
                    bool drafted = await seam.WaitForAsync(
                        record => record.Request.IsInteractiveDraft &&
                            Math.Abs(record.Edit.Film.HalationAmount - 55f) < 0.01f,
                        TimeSpan.FromSeconds(10));
                    Assert.True(drafted,
                        "the film-spatial drag never reached the CPU draft render");

                    PreviewRecord draft = seam.Last(record =>
                        record.Request.IsInteractiveDraft &&
                        Math.Abs(record.Edit.Film.HalationAmount - 55f) < 0.01f);
                    // The draft is the drag's edit, glow included.
                    Assert.Equal(55f, draft.Edit.Film.HalationAmount, 3);
                    Assert.Equal(20f, draft.Edit.Film.DiffusionAmount, 3);
                    Assert.Equal(15f, draft.Edit.Film.WbAmount, 3);
                    Assert.Equal(10f, draft.Edit.Film.WbShadow, 3);
                    Assert.Equal(-8f, draft.Edit.Film.WbHighlight, 3);
                    Assert.Equal(60f, draft.Edit.Film.HalationRadius, 3);
                    Assert.Equal(45f, draft.Edit.Film.DiffusionRadius, 3);

                    // The engine caps an interactive draft at 900 px, which
                    // the requested draft size here does not show, so a draft
                    // drawing the glow still asks for the full settle.
                    Task? draftTask = (Task?)GetField(vm, "_interactiveDraftTask");
                    if (draftTask != null)
                    {
                        await draftTask.WaitAsync(TimeSpan.FromSeconds(10));
                    }
                    Assert.True((bool)GetField(vm, "_interactiveNeedsFullSettle")!);

                    // The draft edit is a copy: the photo keeps the same values.
                    Assert.Equal(55f, vm.SelectedPhoto!.EditParameters.Film.HalationAmount, 3);
                    Assert.Equal(20f, vm.SelectedPhoto.EditParameters.Film.DiffusionAmount, 3);
                }
                finally
                {
                    vm.EndInteractiveEdit();
                }
            }
            finally
            {
                DeleteTempDir(directory);
            }
        }

        [Fact]
        public async Task ANonFilmDragKeepsTheExistingGlow()
        {
            AvaloniaTestHost.EnsureInitialized();
            SynchronizationContext.SetSynchronizationContext(null);
            string directory = NewTempDir();
            try
            {
                using var inline = new InlineUiDispatch();
                var seam = new RecordingFakeSeam();
                var vm = NewVm(directory, seam);
                PrepareDragVm(vm, WriteEmptyFile(directory, "a.NEF"));
                SetFilmWithGlow(vm);

                vm.BeginInteractiveEdit();
                try
                {
                    vm.Clarity = 20f;
                    bool drafted = await seam.WaitForAsync(
                        record => record.Request.IsInteractiveDraft &&
                            Math.Abs(record.Edit.Clarity - 20f) < 0.01f,
                        TimeSpan.FromSeconds(10));
                    Assert.True(drafted,
                        "the non-film drag never reached the CPU draft render");

                    PreviewRecord draft = seam.Last(record =>
                        record.Request.IsInteractiveDraft &&
                        Math.Abs(record.Edit.Clarity - 20f) < 0.01f);
                    Assert.Equal(40f, draft.Edit.Film.HalationAmount, 3);
                    Assert.Equal(20f, draft.Edit.Film.DiffusionAmount, 3);
                }
                finally
                {
                    vm.EndInteractiveEdit();
                }
            }
            finally
            {
                DeleteTempDir(directory);
            }
        }

        [Fact]
        public async Task AFilmCrossoverDragDraftsTheWholeFilm()
        {
            AvaloniaTestHost.EnsureInitialized();
            SynchronizationContext.SetSynchronizationContext(null);
            string directory = NewTempDir();
            try
            {
                using var inline = new InlineUiDispatch();
                var seam = new RecordingFakeSeam();
                var vm = NewVm(directory, seam);
                PrepareDragVm(vm, WriteEmptyFile(directory, "a.NEF"));
                SetFilmWithGlow(vm);

                vm.BeginInteractiveEdit();
                try
                {
                    vm.FilmWbAmount = 30f;
                    bool drafted = await seam.WaitForAsync(
                        record => record.Request.IsInteractiveDraft &&
                            Math.Abs(record.Edit.Film.WbAmount - 30f) < 0.01f,
                        TimeSpan.FromSeconds(10));
                    Assert.True(drafted,
                        "the white-balance drag never reached the CPU draft render");

                    PreviewRecord draft = seam.Last(record =>
                        record.Request.IsInteractiveDraft &&
                        Math.Abs(record.Edit.Film.WbAmount - 30f) < 0.01f);
                    Assert.Equal(30f, draft.Edit.Film.WbAmount, 3);
                    Assert.Equal(40f, draft.Edit.Film.HalationAmount, 3);
                    Assert.Equal(20f, draft.Edit.Film.DiffusionAmount, 3);
                }
                finally
                {
                    vm.EndInteractiveEdit();
                }
            }
            finally
            {
                DeleteTempDir(directory);
            }
        }
    }
}
