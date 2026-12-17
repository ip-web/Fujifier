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
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// IR-003/IR-004: a replaced bitmap is released one UI turn later, and
    /// never while another live owner (cache, alias, pane, pool slot) still
    /// references it.
    /// </summary>
    [Trait("Category", "Fast")]
    public class BitmapRetirementTests
    {
        public BitmapRetirementTests()
        {
            AvaloniaTestHost.EnsureInitialized();
        }

        [Fact]
        public void Retire_IsReleasedOnTheNextBackgroundTurn()
        {
            var released = new List<WriteableBitmap>();
            var retiree = NewRetiree(_ => false, released);
            WriteableBitmap bitmap = CreateBitmap();

            retiree.Retire(bitmap);
            Assert.Empty(released);

            Dispatcher.UIThread.RunJobs();
            Assert.Single(released);
            Assert.Same(bitmap, released[0]);
        }

        [Fact]
        public void Retire_RunsAfterAQueuedRebind()
        {
            var order = new List<string>();
            var retiree = new BitmapRetiree(_ => false) { Release = _ => order.Add("release") };
            retiree.Retire(CreateBitmap());

            // A rebind posted after the retire still runs first: Background
            // is below every normal UI priority, Render included.
            Dispatcher.UIThread.Post(() => order.Add("rebind"));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new[] { "rebind", "release" }, order);
        }

        [Fact]
        public void RetireIfUnreferenced_KeepsABitmapAnotherOwnerHolds()
        {
            var released = new List<WriteableBitmap>();
            WriteableBitmap? cache = null;
            var retiree = NewRetiree(candidate => ReferenceEquals(candidate, cache), released);
            WriteableBitmap bitmap = CreateBitmap();
            cache = bitmap;

            retiree.RetireIfUnreferenced(bitmap);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(released);

            cache = null;
            retiree.RetireIfUnreferenced(bitmap);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(released);
        }

        [Fact]
        public void Retire_RechecksOwnersWhenTheDrainRuns()
        {
            var released = new List<WriteableBitmap>();
            WriteableBitmap? owner = null;
            var retiree = NewRetiree(candidate => ReferenceEquals(candidate, owner), released);
            WriteableBitmap bitmap = CreateBitmap();

            retiree.Retire(bitmap);
            // An owner rebinds to it after it was queued but before the drain.
            owner = bitmap;
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(released);
        }

        [Fact]
        public void Retire_QueuesEachBitmapOnce()
        {
            var released = new List<WriteableBitmap>();
            var retiree = NewRetiree(_ => false, released);
            WriteableBitmap bitmap = CreateBitmap();

            retiree.Retire(bitmap);
            retiree.Retire(bitmap);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(released);
        }

        [Fact]
        public void DisposeAll_ReleasesQueuedBitmapsImmediately()
        {
            var released = new List<WriteableBitmap>();
            var retiree = NewRetiree(_ => false, released);
            WriteableBitmap bitmap = CreateBitmap();

            retiree.Retire(bitmap);
            retiree.DisposeAll();

            Assert.Single(released);
            Assert.Equal(0, retiree.PendingCount);
        }

        [Fact]
        public void PreviewReplacement_KeepsTheGradedCacheAliasUntilItLetsGo()
        {
            PhotoEditorViewModel vm = CreateVm();
            List<WriteableBitmap> released = HookRelease(vm);
            WriteableBitmap cached = CreateBitmap();
            SetField(vm, "_previewBitmap", cached);
            SetField(vm, "_cachedGradedBitmap", cached);

            SetPreview(vm, CreateBitmap());
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(cached, released);

            Invoke(vm, "SetCachedGradedBitmap", new object?[] { null });
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(cached, released);
        }

        [Fact]
        public void ScopeSlotResize_ReleasesTheReplacedSlot()
        {
            PhotoEditorViewModel vm = CreateVm();
            List<WriteableBitmap> released = HookRelease(vm);

            ApplyScope(vm, 24, 12); // A -> slot 1, shown
            ApplyScope(vm, 8, 4);   // B -> slot 0, shown; A still cached in slot 1
            var slots = (WriteableBitmap?[])GetField(vm, "_scopeSlots")!;
            WriteableBitmap a = slots[1]!;
            Assert.NotNull(a);

            ApplyScope(vm, 8, 4);   // C replaces A in slot 1
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(a, released);
            Assert.DoesNotContain(slots[0]!, released);
            Assert.Single(released);
        }

        [Fact]
        public void CancelledFilmThumbnailBatch_ReleasesEveryCreatedBitmap()
        {
            PhotoEditorViewModel vm = CreateVm();
            List<WriteableBitmap> released = HookRelease(vm);
            EditorFilmOption option = vm.FilmOptions.First(o => !o.IsSectionHeader);
            WriteableBitmap created = CreateBitmap();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            vm.ApplyFilmThumbnailUpdates(
                new List<(EditorFilmOption, WriteableBitmap)> { (option, created) },
                "params", gen: 1, cts.Token);
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(created, released);
            Assert.Null(option.ThumbnailPreview);
        }

        [Fact]
        public void FilmThumbnailAssignment_ReleasesThePreviousThumbnail()
        {
            PhotoEditorViewModel vm = CreateVm();
            List<WriteableBitmap> released = HookRelease(vm);
            EditorFilmOption option = vm.FilmOptions.First(o => !o.IsSectionHeader);
            WriteableBitmap previous = CreateBitmap();
            option.ThumbnailPreview = previous;
            WriteableBitmap created = CreateBitmap();
            long generation = (long)GetField(vm, "_thumbGeneration")!;

            vm.ApplyFilmThumbnailUpdates(
                new List<(EditorFilmOption, WriteableBitmap)> { (option, created) },
                "params", generation, CancellationToken.None);
            Dispatcher.UIThread.RunJobs();

            Assert.Same(created, option.ThumbnailPreview);
            Assert.Contains(previous, released);
            Assert.DoesNotContain(created, released);
        }

        [Fact]
        public void RetouchSourceRelease_KeepsTheShownPreviewUntilItRebinds()
        {
            PhotoEditorViewModel vm = CreateVm();
            List<WriteableBitmap> released = HookRelease(vm);
            WriteableBitmap bitmap = CreateBitmap();
            SetField(vm, "_previewBitmap", bitmap);
            SetField(vm, "_retouchSource", CreateRetouchSource(bitmap));

            vm.ReleaseRetouchSourceForImage(null);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(bitmap, released);
            Assert.Null(GetField(vm, "_retouchSource"));

            SetPreview(vm, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(bitmap, released);
        }

        [Fact]
        public void RetouchSingleSource_FollowsTheFullResolutionPreviewToggle()
        {
            PhotoEditorViewModel vm = CreateRetouchVm();
            EditorPhotoItem item = vm.SelectedPhoto!;
            item.EditParameters.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = 0.02f,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(0.3f, 0.3f)]
            });
            WriteableBitmap bitmap = CreateBitmap();
            SetField(vm, "_previewBitmap", bitmap);
            SetField(vm, "_retouchSource", CreateRetouchSource(bitmap));

            Assert.True((bool)Invoke(vm, "CanUseSingleSourceRetouch", item)!);

            // A1-009: the proxy display must also retire the full-source rail.
            vm.IsFullResolutionPreview = false;

            Assert.False((bool)Invoke(vm, "CanUseSingleSourceRetouch", item)!);
            Assert.Null(GetField(vm, "_retouchSource"));
        }

        [Fact]
        public void RetouchReplacement_ReleasesTheOldSourceOnlyAfterTheRebind()
        {
            PhotoEditorViewModel vm = CreateRetouchVm();
            List<WriteableBitmap> released = HookRelease(vm);
            SynchronizationContext.SetSynchronizationContext(null);

            vm.IsSpotMode = true;
            vm.StartSpotAtNormalized(0.3f, 0.3f);
            vm.CommitRetouchInteraction();
            Assert.True(
                PumpUntil(() => vm.PreviewBitmap != null, aboveBackground: true, TimeSpan.FromSeconds(10)),
                "the first retouch source must reach the preview");
            Assert.NotNull(GetField(vm, "_retouchSource"));
            WriteableBitmap first = vm.PreviewBitmap!;

            vm.SelectedPhoto!.EditParameters.ExposureEv += 1f;
            vm.CommitRetouchInteraction();
            Assert.True(
                PumpUntil(() => !ReferenceEquals(vm.PreviewBitmap, first), aboveBackground: true, TimeSpan.FromSeconds(10)),
                "the second retouch source must reach the preview");

            // The preview rebound, but the deferred release has not run yet.
            Assert.DoesNotContain(first, released);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(first, released);
        }

        private static BitmapRetiree NewRetiree(
            Func<WriteableBitmap?, bool> isReferenced, List<WriteableBitmap> released)
        {
            return new BitmapRetiree(isReferenced) { Release = released.Add };
        }

        private static List<WriteableBitmap> HookRelease(PhotoEditorViewModel vm)
        {
            var released = new List<WriteableBitmap>();
            var retiree = (BitmapRetiree)GetField(vm, "_bitmapRetiree")!;
            retiree.Release = released.Add;
            return released;
        }

        private static PhotoEditorViewModel CreateVm()
        {
            return new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                new RecordingFakeSeam(),
                catalogService: new PhotoCatalogService(persistToDisk: false));
        }

        private static PhotoEditorViewModel CreateRetouchVm()
        {
            PhotoEditorViewModel vm = CreateVm();
            string path = Path.Combine(
                Path.GetTempPath(), $"fujify-retire-{Guid.NewGuid():N}.RAF");
            var item = new EditorPhotoItem(path);
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);
            var raw = new DecodedLinearRaw(
                new float[64 * 64 * 3], 64, 64,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            SetField(vm, "_activeFullRaw", raw);
            SetField(vm, "_activeDisplayRaw", raw);
            SetField(vm, "_activePreviewRaw", raw);
            SetField(vm, "_activeDecodedRaw", raw);
            SetField(vm, "_activeDecodedPath", path);
            SetField(vm, "_activeSeamFullImage", new FakeOpenImage());
            SetField(vm, "_activeSeamDisplayImage", new FakeOpenImage());
            return vm;
        }

        private static bool PumpUntil(Func<bool> condition, bool aboveBackground, TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (aboveBackground)
                {
                    // Default and above: the rebind runs, the Background
                    // release stays queued.
                    Dispatcher.UIThread.RunJobs(DispatcherPriority.Default);
                }
                else
                {
                    Dispatcher.UIThread.RunJobs();
                }
                if (condition())
                {
                    return true;
                }
                if (sw.Elapsed > timeout)
                {
                    return false;
                }
                Thread.Yield();
            }
        }

        private static WriteableBitmap CreateBitmap(int width = 4, int height = 4)
        {
            return new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Opaque);
        }

        private static object CreateRetouchSource(WriteableBitmap bitmap)
        {
            Type type = typeof(PhotoEditorViewModel).GetNestedType(
                "RetouchSourceFrame", BindingFlags.NonPublic)!;
            object frame = Activator.CreateInstance(type, nonPublic: true)!;
            type.GetProperty("Bitmap")!.SetValue(frame, bitmap);
            return frame;
        }

        private static void SetPreview(PhotoEditorViewModel vm, WriteableBitmap? bitmap)
        {
            typeof(PhotoEditorViewModel)
                .GetProperty(nameof(PhotoEditorViewModel.PreviewBitmap))!
                .SetValue(vm, bitmap);
        }

        private static void ApplyScope(PhotoEditorViewModel vm, int width, int height)
        {
            var data = new ScopeData(
                ScopeKind.Waveform, width, height, width * 4, new byte[width * height * 4]);
            Invoke(vm, "ApplyScopeData", data);
        }

        private static object? Invoke(PhotoEditorViewModel vm, string name, params object?[] args)
        {
            MethodInfo method = typeof(PhotoEditorViewModel).GetMethod(
                name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(nameof(PhotoEditorViewModel), name);
            return method.Invoke(vm, args);
        }

        private static object? GetField(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(name);
            return field.GetValue(target);
        }

        private static void SetField(object target, string name, object? value)
        {
            FieldInfo field = target.GetType().GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(name);
            field.SetValue(target, value);
        }
    }
}
