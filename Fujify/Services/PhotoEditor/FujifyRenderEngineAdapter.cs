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
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    internal sealed class FujifyOpenImage : IOpenImage
    {
        public FujifyOpenImage(
            DecodedLinearRaw fullPixels,
            DecodedLinearRaw displayPixels,
            bool hasFullResolution,
            ImageMetadata metadata,
            string? sourcePath)
        {
            FullPixels = fullPixels;
            DisplayPixels = displayPixels;
            HasFullResolution = hasFullResolution;
            Metadata = metadata;
            SourcePath = sourcePath;
        }

        internal DecodedLinearRaw FullPixels { get; }
        internal DecodedLinearRaw DisplayPixels { get; }
        internal bool HasFullResolution { get; }
        internal string? SourcePath { get; }

        public int Width => DisplayPixels.Width;
        public int Height => DisplayPixels.Height;
        public ImageMetadata Metadata { get; }

        internal DecodedLinearRaw PixelsFor(bool roi) =>
            roi && HasFullResolution ? FullPixels : DisplayPixels;

        internal static FujifyOpenImage Wrap(DecodedLinearRaw image)
        {
            var metadata = BuildMetadata(image, image, hasFullResolution: false, sourcePath: null);
            return new FujifyOpenImage(image, image, hasFullResolution: false, metadata, sourcePath: null);
        }

        internal static ImageMetadata BuildMetadata(
            DecodedLinearRaw full,
            DecodedLinearRaw display,
            bool hasFullResolution,
            string? sourcePath)
        {
            var (kelvin, tint) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(
                full.WbCoeffs, full.CamToSrgb);
            string? camera = null;
            if (!string.IsNullOrEmpty(sourcePath))
            {
                try
                {
                    camera = RawMetadataReader.TryGetCameraMakeAndModel(sourcePath);
                }
                catch
                {
                }
            }

            return new ImageMetadata(
                full.Width,
                full.Height,
                display.Width,
                display.Height,
                hasFullResolution,
                full.Orientation,
                full.BaselineExposureEv,
                kelvin,
                tint,
                full.IsMonochrome,
                CameraMake: null,
                CameraModel: camera);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Wraps the current Fujify engine behind the seam without changing any
    /// rendering behavior.
    /// </summary>
    public sealed class FujifyRenderEngineAdapter : IRenderEngine
    {
        private readonly RawPhotoRenderEngine _engine;
        private readonly object _editLock = new();
        private readonly object _operationLock = new();
        private RawEditParameters _edit = new();
        private CancellationTokenSource? _activeOperation;

        public FujifyRenderEngineAdapter(RawPhotoRenderEngine engine)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        }

        public RenderEngineKind Kind => RenderEngineKind.Fujify;

        public RenderEngineCapabilities Capabilities { get; } = new(
            RenderEngineKind.Fujify,
            IsAvailable: true,
            SupportsRoi: true,
            SupportsDraft: true,
            SupportsCompare: true,
            SupportsMaskOverlay: true,
            SupportsScopes: true,
            SupportsExport: true);

        public async Task<IOpenImage> OpenAsync(
            string path,
            RenderOpenOptions? options = null,
            CancellationToken ct = default)
        {
            options ??= new RenderOpenOptions();
            bool full = options.DecodeFullResolution || options.MaxEdge <= 0;
            int decodeEdge = full ? 0 : options.MaxEdge;

            var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(path, decodeEdge, ct).ConfigureAwait(false);
            if (!ok || decoded == null)
            {
                throw new InvalidOperationException(error ?? $"Failed to decode {path}.");
            }

            DecodedLinearRaw display = decoded;
            if (full)
            {
                int displayEdge = options.DisplayEdge > 0 ? options.DisplayEdge : 1600;
                if (displayEdge > 0 && Math.Max(decoded.Width, decoded.Height) > displayEdge)
                {
                    display = await Task.Run(
                        () => RenderSupport.DownsampleLinearRaw(decoded, displayEdge), ct).ConfigureAwait(false);
                }
            }

            var metadata = FujifyOpenImage.BuildMetadata(decoded, display, full, path);
            return new FujifyOpenImage(decoded, display, full, metadata, path);
        }

        public void SetEdit(RawEditParameters edit)
        {
            ArgumentNullException.ThrowIfNull(edit);
            lock (_editLock)
            {
                _edit = edit.Clone();
            }
        }

        public RawEditParameters GetEdit()
        {
            lock (_editLock)
            {
                return _edit.Clone();
            }
        }

        public Task<PreviewFrame> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(image);
            ArgumentNullException.ThrowIfNull(edit);
            ArgumentNullException.ThrowIfNull(request);

            if (image is not FujifyOpenImage fujifyImage)
            {
                throw new RenderEngineUnavailableException(
                    "The Fujify adapter needs an image opened by the Fujify engine.");
            }

            var raw = fujifyImage.PixelsFor(request.HasRoi);
            var operation = BeginOperation(ct);
            try
            {
                RenderedPhotoResult rendered = request.HasRoi
                    ? _engine.RenderRegion(
                        raw, edit,
                        request.RoiX, request.RoiY, request.RoiW, request.RoiH,
                        baseLiftEv, asShotKelvin, asShotTint,
                        request.ForceNeutralCompare, operation.Token,
                        isCroppedCanvas: request.IsCroppedCanvas,
                        overlayMaskId: request.OverlayMaskId,
                        visualizePointColor: request.VisualizePointColor,
                        overlayStyle: request.OverlayStyle,
                        visualizeSpots: request.VisualizeSpots,
                        isInteractiveDraft: request.IsInteractiveDraft)
                    : _engine.Render(
                        raw, edit,
                        baseLiftEv, asShotKelvin, asShotTint,
                        request.ForceNeutralCompare, operation.Token,
                        isCroppedCanvas: request.IsCroppedCanvas,
                        overlayMaskId: request.OverlayMaskId,
                        visualizePointColor: request.VisualizePointColor,
                        overlayStyle: request.OverlayStyle,
                        visualizeSpots: request.VisualizeSpots,
                        isInteractiveDraft: request.IsInteractiveDraft);

                return Task.FromResult(rendered.ToPreviewFrame(request));
            }
            finally
            {
                EndOperation(operation);
            }
        }

        public async Task ExportAsync(
            string rawPath,
            string outputPath,
            RawEditParameters edit,
            PhotoExportSettings settings,
            int fujiDevelopmentDr = 100,
            float? overrideBaseLiftEv = null,
            IProgress<RenderProgress>? progress = null,
            CancellationToken ct = default)
        {
            var operation = BeginOperation(ct);
            try
            {
                progress?.Report(new RenderProgress("export", 0.0));
                await _engine.ExportImageAsync(
                    rawPath, outputPath, edit, settings, fujiDevelopmentDr,
                    overrideBaseLiftEv, operation.Token).ConfigureAwait(false);
                progress?.Report(new RenderProgress("export", 1.0));
            }
            finally
            {
                EndOperation(operation);
            }
        }

        public Task<ScopeData?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            byte[]? pixels = ScopeRenderer.Render(bgra, width, height, kind, outWidth, outHeight);
            ScopeData? data = pixels == null
                ? null
                : new ScopeData(kind, outWidth, outHeight, outWidth * 4, pixels);
            return Task.FromResult(data);
        }

        public void Cancel()
        {
            CancellationTokenSource? operation;
            lock (_operationLock)
            {
                operation = _activeOperation;
            }
            try { operation?.Cancel(); } catch { }
        }

        public ValueTask DisposeAsync()
        {
            Cancel();
            return ValueTask.CompletedTask;
        }

        private CancellationTokenSource BeginOperation(CancellationToken ct)
        {
            var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_operationLock)
            {
                _activeOperation = operation;
            }
            return operation;
        }

        private void EndOperation(CancellationTokenSource operation)
        {
            lock (_operationLock)
            {
                if (ReferenceEquals(_activeOperation, operation))
                {
                    _activeOperation = null;
                }
            }
            operation.Dispose();
        }
    }

    internal static class PreviewFrameConversion
    {
        internal static PreviewFrame ToPreviewFrame(this RenderedPhotoResult rendered, RenderPreviewRequest request)
        {
            int roiX = request.HasRoi ? request.RoiX : 0;
            int roiY = request.HasRoi ? request.RoiY : 0;
            int roiW = request.HasRoi ? request.RoiW : rendered.Width;
            int roiH = request.HasRoi ? request.RoiH : rendered.Height;
            double scale = request.HasRoi && roiW > 0
                ? rendered.Width / (double)roiW
                : 1.0;

            return new PreviewFrame(
                rendered.BgraBytes,
                rendered.Width,
                rendered.Height,
                rendered.Width * 4,
                roiX,
                roiY,
                roiW,
                roiH,
                scale,
                new HistogramData(rendered.HistLuma, rendered.HistR, rendered.HistG, rendered.HistB));
        }

        internal static RenderedPhotoResult ToRenderedPhotoResult(this PreviewFrame frame) =>
            new(
                frame.Width,
                frame.Height,
                frame.BgraBytes,
                frame.Histogram.R,
                frame.Histogram.G,
                frame.Histogram.B,
                frame.Histogram.Luma);
    }

    /// <summary>
    /// The GreyCard seam, not implemented yet. Construction succeeds so the
    /// app can start and show a clear message; every operation fails with
    /// the same explanation.
    /// </summary>
    public sealed class GreyCardRenderEnginePlaceholder : IRenderEngine
    {
        public const string UnavailableMessage =
            "GreyCard render engine is not implemented yet. Select Fujify " +
            "(EditorRenderEngine=\"Fujify\" or FUJIFY_RENDER_ENGINE=Fujify).";

        private readonly object _editLock = new();
        private RawEditParameters _edit = new();

        public RenderEngineKind Kind => RenderEngineKind.GreyCard;

        public RenderEngineCapabilities Capabilities { get; } = new(
            RenderEngineKind.GreyCard,
            IsAvailable: false,
            SupportsRoi: false,
            SupportsDraft: false,
            SupportsCompare: false,
            SupportsMaskOverlay: false,
            SupportsScopes: false,
            SupportsExport: false);

        public Task<IOpenImage> OpenAsync(
            string path,
            RenderOpenOptions? options = null,
            CancellationToken ct = default) =>
            Task.FromException<IOpenImage>(Unavailable());

        public void SetEdit(RawEditParameters edit)
        {
            ArgumentNullException.ThrowIfNull(edit);
            lock (_editLock)
            {
                _edit = edit.Clone();
            }
        }

        public RawEditParameters GetEdit()
        {
            lock (_editLock)
            {
                return _edit.Clone();
            }
        }

        public Task<PreviewFrame> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default) =>
            Task.FromException<PreviewFrame>(Unavailable());

        public Task ExportAsync(
            string rawPath,
            string outputPath,
            RawEditParameters edit,
            PhotoExportSettings settings,
            int fujiDevelopmentDr = 100,
            float? overrideBaseLiftEv = null,
            IProgress<RenderProgress>? progress = null,
            CancellationToken ct = default) =>
            Task.FromException(Unavailable());

        public Task<ScopeData?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default) =>
            Task.FromException<ScopeData?>(Unavailable());

        public void Cancel()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static RenderEngineUnavailableException Unavailable() => new(UnavailableMessage);
    }
}