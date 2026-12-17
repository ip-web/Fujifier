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
using Fujify.Common;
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
        public void MovingASpotChangesOnlyTheDirtyRectOfTheSwappedBitmap()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;
            AvaloniaTestHost.EnsureInitialized();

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
                // Capture the shown bitmap whenever a UI action is posted: until
                // the swap runs it must still be the untouched front buffer.
                var frontSnapshots = new System.Collections.Generic.List<byte[]>();
                UiDispatch.PostOverrideForTests = action =>
                {
                    WriteableBitmap? shown = vm.PreviewBitmap;
                    if (shown != null && ReferenceEquals(shown, before))
                    {
                        frontSnapshots.Add(ReadBitmap(shown));
                    }
                    Dispatcher.UIThread.Post(action);
                };
                try
                {
                    Run(vm);
                }
                finally
                {
                    UiDispatch.PostOverrideForTests = null;
                }
                sw.Stop();
                WriteableBitmap after = vm.PreviewBitmap!;
                (int X, int Y, int W, int H)? dirty = vm.LastRetouchDirtyRect;

                Assert.Equal(1, engine.RetouchRegionRenders);
                Assert.NotNull(dirty);
                // The worker composites into a back buffer and swaps it in on the
                // UI thread: the front bitmap was never written before that swap.
                Assert.NotSame(before, after);
                Assert.NotEmpty(frontSnapshots);
                Assert.All(frontSnapshots, snapshot => Assert.Equal(beforeBytes, snapshot));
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
            DispatcherTestPump.WaitUntil(
                () => task.IsCompleted, TimeSpan.FromSeconds(120), "RenderActivePreviewAsync");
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
                DispatcherTestPump.WaitUntil(
                    () => settleTask.IsCompleted, TimeSpan.FromSeconds(30), "retouch settle task");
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

        private static string? FindRepoRoot()
        {
            string? envRoot = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT");
            if (!string.IsNullOrWhiteSpace(envRoot)) return envRoot;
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


    }
}
