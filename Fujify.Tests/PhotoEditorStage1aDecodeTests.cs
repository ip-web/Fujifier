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
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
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
    /// Stage 1a: with GreyCard active the linear decode must go straight to
    /// DngLabNative, not through any thumbnail rail.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class PhotoEditorStage1aDecodeTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public PhotoEditorStage1aDecodeTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public async Task GreyCardOpenNikonZ6_DecodesLinearlyWithoutFujifyAdapter()
        {
            if (!DngLabNative.IsAvailable)
            {
                _output.WriteLine("DngLabNative unavailable; skipped.");
                return;
            }
            string? raw = RawPath("Nikon-Z6.NEF");
            if (raw == null)
            {
                _output.WriteLine("Nikon-Z6.NEF missing; skipped.");
                return;
            }
            AvaloniaTestHost.EnsureInitialized();

            var grey = new GreyCardSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService("Nikon Z6"),
grey);
            vm.IsFullResolutionPreview = false;

            var item = new EditorPhotoItem(raw);
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;

            DispatcherTestPump.WaitUntil(
                () => GetField(vm, "_activeDecodedRaw") != null ||
                      (vm.StatusMessage?.StartsWith("Decode error") ?? false),
                TimeSpan.FromSeconds(90),
                "GreyCardOpenNikonZ6 linear decode");

            object? decoded = GetField(vm, "_activeDecodedRaw");
            _output.WriteLine($"status={vm.StatusMessage}");
            _output.WriteLine($"decoded={(decoded != null)}");
            Assert.NotNull(decoded);
            var raw_decoded = (DecodedLinearRaw)decoded!;
            Assert.True(raw_decoded.Width > 0 && raw_decoded.Height > 0);
            Assert.Equal(1, grey.OpenCalls);

        }

        [Fact]
        public async Task GreyCardFullResolution_CanonCrw_DecodesLinearlyWithoutFujifyAdapter()
        {
            if (!DngLabNative.IsAvailable)
            {
                _output.WriteLine("DngLabNative unavailable; skipped.");
                return;
            }
            string? raw = RawPath("Canon-EOS-D60.CRW");
            if (raw == null)
            {
                _output.WriteLine("Canon-EOS-D60.CRW missing; skipped.");
                return;
            }
            AvaloniaTestHost.EnsureInitialized();

            var grey = new GreyCardSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService("Nikon Z6"),
grey);
            vm.IsFullResolutionPreview = true;

            var item = new EditorPhotoItem(raw);
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;

            DispatcherTestPump.WaitUntil(
                () => GetField(vm, "_activeFullRaw") != null ||
                      (vm.StatusMessage?.StartsWith("Decode error") ?? false),
                TimeSpan.FromSeconds(90),
                "GreyCardFullResolution Canon CRW decode");

            object? full = GetField(vm, "_activeFullRaw");
            _output.WriteLine($"status={vm.StatusMessage}");
            Assert.NotNull(full);
            Assert.True(((DecodedLinearRaw)full!).Width > 0);

        }

        [Fact]
        public async Task ThrowingBaseLift_DisposesTheOpenedImage()
        {
            if (!DngLabNative.IsAvailable)
            {
                _output.WriteLine("DngLabNative unavailable; skipped.");
                return;
            }
            string? raw = RawPath("Nikon-Z6.NEF");
            if (raw == null)
            {
                _output.WriteLine("Nikon-Z6.NEF missing; skipped.");
                return;
            }
            AvaloniaTestHost.EnsureInitialized();

            var grey = new GreyCardSeam { ThrowOnBaseLift = true };
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService("Nikon Z6"),
                grey);
            vm.IsFullResolutionPreview = false;

            var item = new EditorPhotoItem(raw);
            vm.Photos.Add(item);
            vm.SelectedPhoto = item;

            DispatcherTestPump.WaitUntil(
                () => (grey.OpenedImages.Count > 0 &&
                       grey.OpenedImages.TrueForAll(i => i.Disposed)) ||
                      (vm.StatusMessage?.StartsWith("Decode error") ?? false),
                TimeSpan.FromSeconds(90),
                "throwing base lift disposes the open image");

            Assert.NotEmpty(grey.OpenedImages);
            Assert.All(grey.OpenedImages, image => Assert.True(image.Disposed));
        }

        private static object? GetField(object target, string name)
        {
            var field = target.GetType().GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(name);
            return field.GetValue(target);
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

        private static ImageMetadata Metadata(int w, int h, bool full) =>
            new(w, h, w, h, full, 1, 0f, 5500f, 0f, false);

        private sealed class GreyCardSeam : IRenderEngine
        {
            private RawEditParameters _edit = new();
            public int OpenCalls { get; private set; }
            public int RenderCalls { get; private set; }
            public bool ThrowOnBaseLift { get; init; }
            public List<TrackingOpenImage> OpenedImages { get; } = new();

            public RenderEngineKind Kind => RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: true, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default)
            {
                OpenCalls++;
                if (options?.DecodeFullResolution == true)
                {
                    return Task.FromResult<IOpenImage>(Track(
                        4032, 2688, Metadata(4032, 2688, full: true)));
                }
                int edge = options?.MaxEdge ?? 1600;
                if (edge <= 0 || edge > 4032) edge = 1600;
                int w = edge;
                int h = Math.Max(1, (int)Math.Round(w * (double)2688 / 4032));
                return Task.FromResult<IOpenImage>(Track(w, h, Metadata(w, h, full: false)));
            }

            private TrackingOpenImage Track(int width, int height, ImageMetadata metadata)
            {
                var image = new TrackingOpenImage(width, height, metadata);
                OpenedImages.Add(image);
                return image;
            }

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                ThrowOnBaseLift
                    ? Task.FromException<float>(
                        new InvalidOperationException("The base lift could not be computed."))
                    : Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                RenderCalls++;
                int w = request.HasTargetSize ? Math.Max(1, request.TargetWidth) : Math.Max(1, image.Width);
                int h = request.HasTargetSize ? Math.Max(1, request.TargetHeight) : Math.Max(1, image.Height);
                var bgra = new byte[w * h * 4];
                for (int i = 0; i < bgra.Length; i += 4)
                {
                    bgra[i] = 32;
                    bgra[i + 1] = 64;
                    bgra[i + 2] = 96;
                    bgra[i + 3] = 255;
                }
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(new PreviewFrame(
                    bgra, w, h, w * 4, 0, 0, w, h, 1.0, hist, null, request.Generation));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((image.Width, image.Height));

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin,
                float asShotTint, RenderPreviewRequest request, CancellationToken ct = default) =>
                Task.FromResult<LinearPreviewFrame?>(null);

            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight,
                CancellationToken ct = default) => Task.FromResult<ScopeData?>(null);

            public void Cancel() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class TrackingOpenImage : IOpenImage
        {
            public TrackingOpenImage(int width, int height, ImageMetadata metadata)
            {
                Width = width;
                Height = height;
                Metadata = metadata;
            }

            public int Width { get; }
            public int Height { get; }
            public ImageMetadata Metadata { get; }
            public bool Disposed { get; private set; }

            public void Dispose() => Disposed = true;
        }


    }
}
