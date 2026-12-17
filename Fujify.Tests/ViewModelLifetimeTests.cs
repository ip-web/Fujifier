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
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// IR-005 / H2B-002 / H2-002 / A1-014: the editor and shell view models
    /// own their engine, tasks, images and static roots, and teardown is
    /// idempotent.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewModelLifetimeTests
    {
        private sealed class CountingOpenImage : IOpenImage
        {
            public int DisposeCount { get; private set; }
            public int Width => 64;
            public int Height => 64;
            public ImageMetadata Metadata => new(64, 64, 64, 64, false, 0, 0f, 5500f, 0f, false);
            public void Dispose() => DisposeCount++;
        }

        public ViewModelLifetimeTests()
        {
            AvaloniaTestHost.EnsureInitialized();
        }

        private static PhotoEditorViewModel NewEditor(IRenderEngine? seam = null)
        {
            return new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                renderEngineSeam: seam ?? new RecordingFakeSeam(),
                catalogService: new PhotoCatalogService(persistToDisk: false));
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            typeof(PhotoEditorViewModel)
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(vm, value);
        }

        [Fact]
        public async Task PhotoEditorViewModel_DisposeAsync_IsIdempotentAndDisposesTheInjectedEngineOnce()
        {
            var seam = new RecordingFakeSeam();
            await using var vm = NewEditor(seam);

            await vm.DisposeAsync();
            await vm.DisposeAsync();

            Assert.True(vm.IsDisposed);
            Assert.Equal(1, seam.DisposeCalls);
        }

        [Fact]
        public async Task PhotoEditorViewModel_InternalConstructor_UsesTheInjectedSeam()
        {
            var seam = new RecordingFakeSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                seam,
                catalogService: new PhotoCatalogService(persistToDisk: false));

            object? used = typeof(PhotoEditorViewModel)
                .GetField("_renderEngineSeam", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(vm);
            Assert.Same(seam, used);

            await vm.DisposeAsync();
            Assert.Equal(1, seam.DisposeCalls);
        }

        [Fact]
        public async Task PhotoEditorViewModel_DisposeAsync_CancelsOwnedWorkAndDrainsItsTasks()
        {
            var vm = NewEditor();
            var renderCts = new CancellationTokenSource();
            var settleCts = new CancellationTokenSource();
            var lutCts = new CancellationTokenSource();
            var draftCts = new CancellationTokenSource();
            var draftDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var draftRegistration = draftCts.Token.Register(() => draftDone.TrySetResult());

            SetField(vm, "_renderCts", renderCts);
            SetField(vm, "_settleRefineCts", settleCts);
            SetField(vm, "_lutPrewarmCts", lutCts);
            SetField(vm, "_interactiveDraftCts", draftCts);
            SetField(vm, "_interactiveDraftTask", draftDone.Task);

            await vm.DisposeAsync();

            Assert.True(renderCts.IsCancellationRequested);
            Assert.True(settleCts.IsCancellationRequested);
            Assert.True(lutCts.IsCancellationRequested);
            Assert.True(draftCts.IsCancellationRequested);
            Assert.True(draftDone.Task.IsCompleted);

            renderCts.Dispose();
            settleCts.Dispose();
            draftCts.Dispose();
        }

        [Fact]
        public async Task PhotoEditorViewModel_DisposeAsync_ReleasesOpenImagesAndPhotoItems()
        {
            var vm = NewEditor();
            var image = new CountingOpenImage();
            SetField(vm, "_activeSeamFullImage", image);
            // The same image can sit in several slots: release it once.
            SetField(vm, "_activeFullOpenImage", image);
            var item = new EditorPhotoItem("C:\\fake\\photo.RAF");
            vm.Photos.Add(item);

            await vm.DisposeAsync();

            Assert.Equal(1, image.DisposeCount);
            Assert.Empty(vm.Photos);
            Assert.True(item.ThumbnailLoadCts.IsCancellationRequested);
            item.Dispose();
        }

        [Fact]
        public async Task PhotoEditorViewModel_Disposed_IgnoresFurtherOpenRequests()
        {
            var vm = NewEditor();
            string path = Path.Combine(Path.GetTempPath(), $"fujify-disposed-{Guid.NewGuid():N}.RAF");
            File.WriteAllBytes(path, Array.Empty<byte>());
            try
            {
                await vm.DisposeAsync();

                vm.OpenPaths(new[] { path }, selectFirst: true);

                Assert.Empty(vm.Photos);
                Assert.Null(vm.SelectedPhoto);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task MainViewModel_DisposeAsync_ClearsTheStaticInstanceAndDetachesEvents()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            Assert.Same(vm, MainViewModel.Instance);

            int languageNotifications = 0;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.Loc)) languageNotifications++;
            };

            try
            {
                LocalizationManager.Instance.SetLanguage("fr");
                Assert.True(languageNotifications > 0);

                await vm.DisposeAsync();

                Assert.Null(MainViewModel.Instance);
                Assert.True(vm.PhotoEditor.IsDisposed);
                int afterDispose = languageNotifications;
                // A late re-attach from a view that is still unloading must
                // not resubscribe the disposed shell.
                vm.AttachEvents();
                LocalizationManager.Instance.SetLanguage("de");
                Assert.Equal(afterDispose, languageNotifications);

                // A second dispose joins the same teardown.
                await vm.DisposeAsync();
            }
            finally
            {
                LocalizationManager.Instance.SetLanguage("en");
            }
        }

        [Fact]
        public async Task MainViewModel_DisposedInstance_IsCollectableAfterTheStaticIsCleared()
        {
            WeakReference weak = await CreateDisposedMainViewModelAsync();

            for (int i = 0; i < 8 && weak.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.False(weak.IsAlive, "the shell must not stay rooted after disposal");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task<WeakReference> CreateDisposedMainViewModelAsync()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            var weak = new WeakReference(vm);
            await vm.DisposeAsync();
            return weak;
        }
    }
}
