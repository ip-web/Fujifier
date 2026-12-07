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
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S43: a spot edit goes through the dirty-region rail, and the
    /// shown bitmap changes only inside the rectangle the region
    /// composited.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class PhotoEditorRetouchRegionVmTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public PhotoEditorRetouchRegionVmTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public void MovingASpotChangesOnlyTheDirtyRectOfTheSameBitmap()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw)) return;
            EnsureAvalonia();

            using var engine = new GreyCardRenderEngine();
            // The test pumps Avalonia's dispatcher itself, as the timing
            // harness does; blocking here is the harness's shape.
#pragma warning disable xUnit1031
            IOpenImage image = engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true))
                .GetAwaiter().GetResult();
            float lift = engine.ComputeBaseLiftAsync(raw, image, 100)
                .GetAwaiter().GetResult();
#pragma warning restore xUnit1031
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Provia,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    LensCorrectionMode = LensCorrectionMode.Off
                };
                edit.Spots.Add(new SpotAdjustment
                {
                    Mode = SpotMode.Heal,
                    Size = 0.03f,
                    Feather = 35f,
                    Opacity = 100f,
                    Points = [new MaskStrokePoint(0.4f, 0.42f)]
                });
                PhotoEditorViewModel vm = CreateVm(engine, raw, image, edit);
                Run(vm);
                Assert.NotNull(vm.PreviewBitmap);
                WriteableBitmap before = vm.PreviewBitmap!;
                byte[] beforeBytes = ReadBitmap(before);
                Assert.Null(vm.LastRetouchDirtyRect);

                vm.SelectedPhoto!.EditParameters.Spots[0].Points =
                    [new MaskStrokePoint(0.43f, 0.44f)];
                var sw = Stopwatch.StartNew();
                Run(vm);
                sw.Stop();
                WriteableBitmap after = vm.PreviewBitmap!;
                (int X, int Y, int W, int H)? dirty = vm.LastRetouchDirtyRect;

                Assert.Equal(1, engine.RetouchRegionRenders);
                Assert.NotNull(dirty);
                Assert.Same(before, after);
                byte[] afterBytes = ReadBitmap(after);
                long changed = 0;
                long changedOutside = 0;
                for (int y = 0; y < after.PixelSize.Height; y++)
                {
                    for (int x = 0; x < after.PixelSize.Width; x++)
                    {
                        int i = (y * after.PixelSize.Width + x) * 4;
                        bool differs = beforeBytes[i] != afterBytes[i] ||
                            beforeBytes[i + 1] != afterBytes[i + 1] ||
                            beforeBytes[i + 2] != afterBytes[i + 2];
                        if (!differs) continue;
                        changed++;
                        bool inside = dirty is { } d &&
                            x >= d.X && x < d.X + d.W && y >= d.Y && y < d.Y + d.H;
                        if (!inside) changedOutside++;
                    }
                }
                _output.WriteLine(
                    "dirty {0}x{1} at {2},{3}: changed {4}, outside {5}, {6:F0} ms",
                    dirty!.Value.W, dirty.Value.H, dirty.Value.X, dirty.Value.Y,
                    changed, changedOutside, sw.Elapsed.TotalMilliseconds);
                Assert.True(changed > 0, "the moved spot changed no pixel");
            Assert.Equal(0, changedOutside);
            image.Dispose();
        }

        private static PhotoEditorViewModel CreateVm(
            GreyCardRenderEngine engine, string path, IOpenImage image, RawEditParameters edit)
        {
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                engine,
                engine);
            var item = new EditorPhotoItem(path);
            item.EditParameters = edit;
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);
            SetField(vm, "_activeDecodedPath", path);
            var fake = new DecodedLinearRaw(
                new float[1], image.Width, image.Height,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);
            SetField(vm, "_activeFullRaw", fake);
            SetField(vm, "_activeDisplayRaw", fake);
            SetField(vm, "_activePreviewRaw", fake);
            SetField(vm, "_activeDecodedRaw", fake);
            SetField(vm, "_isFullResolutionPreview", true);
            SetField(vm, "_activeSeamFullImage", image);
            SetField(vm, "_activeSeamDisplayImage", image);
            SetField(vm, "_referencePixelWidth", image.Width);
            SetField(vm, "_referencePixelHeight", image.Height);
            return vm;
        }

        private static void Run(PhotoEditorViewModel vm)
        {
            var method = typeof(PhotoEditorViewModel).GetMethod(
                "RenderActivePreviewAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException("RenderActivePreviewAsync");
            long gen = (long)typeof(PhotoEditorViewModel)
                .GetField("_renderGeneration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(vm)!;
            var task = (Task)method.Invoke(vm, new object?[] { gen, false, false })!;
            var sw = Stopwatch.StartNew();
            while (!task.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(120))
            {
                try { Dispatcher.UIThread.RunJobs(); } catch { }
                Thread.Yield();
            }
            try { Dispatcher.UIThread.RunJobs(); } catch { }
            if (task.IsFaulted) throw task.Exception!;
            // Cancel the idle whole-frame settle the incremental update
            // scheduled; the test is the incremental result.
            var settle = typeof(PhotoEditorViewModel)
                .GetField("_retouchSettleCts", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(vm) as CancellationTokenSource;
            try { settle?.Cancel(); } catch { }
            if (typeof(PhotoEditorViewModel)
                    .GetField("_retouchSettleTask", BindingFlags.Instance | BindingFlags.NonPublic)?
                    .GetValue(vm) is Task settleTask)
            {
                var wait = Stopwatch.StartNew();
                while (!settleTask.IsCompleted && wait.Elapsed < TimeSpan.FromSeconds(30))
                {
                    try { Dispatcher.UIThread.RunJobs(); } catch { }
                    Thread.Yield();
                }
            }
        }

        private static byte[] ReadBitmap(WriteableBitmap bitmap)
        {
            using var fb = bitmap.Lock();
            int rowBytes = fb.Size.Width * 4;
            var bytes = new byte[rowBytes * fb.Size.Height];
            for (int y = 0; y < fb.Size.Height; y++)
            {
                Marshal.Copy(fb.Address + y * fb.RowBytes, bytes, y * rowBytes, rowBytes);
            }
            return bytes;
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            var field = typeof(PhotoEditorViewModel).GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(name);
            field.SetValue(vm, value);
        }

        private static bool _avaloniaReady;

        private static void EnsureAvalonia()
        {
            if (_avaloniaReady) return;
            _avaloniaReady = true;
            try { Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting(); } catch { }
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

        private sealed class NoopMetadataService : IMetadataService
        {
            public string GetCameraMakeAndModel(string filePath) => "Test Camera";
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
            public void CleanupTemporaryFiles(string dngFilePath, bool useOutputPath, bool createBackup, bool isOriginallyDng) { }
        }

        private sealed class NoopDialogService : IDialogService
        {
            public Task ShowMessageAsync(Avalonia.Controls.Window? owner, string title, string message, bool isSuccess = true) => Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(Avalonia.Controls.Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(Avalonia.Controls.Window? owner, string destinationFilePath) => Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenFileDialogAsync(Avalonia.Controls.Window? owner, string title, bool allowMultiple = true) => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(Array.Empty<string>());
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Avalonia.Controls.Window? owner, string title, System.Collections.Generic.IReadOnlyCollection<string>? supportedExtensions) => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Avalonia.Controls.Window? owner, string title) => Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Avalonia.Controls.Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Avalonia.Controls.Window? owner) => Task.CompletedTask;
        }
    }
}