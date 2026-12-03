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
        public FujifyOpenImage(DecodedLinearRaw image, RenderImageMetadata metadata)
        {
            Image = image;
            Metadata = metadata;
        }

        public DecodedLinearRaw Image { get; }
        public int Width => Image.Width;
        public int Height => Image.Height;
        public RenderImageMetadata Metadata { get; }
        public DecodedLinearRaw? LegacyLinearPixels => Image;

        internal static IOpenImage Wrap(DecodedLinearRaw image)
        {
            var (kelvin, tint) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(
                image.WbCoeffs, image.CamToSrgb);
            var metadata = new RenderImageMetadata(
                image.Orientation,
                image.BaselineExposureEv,
                kelvin,
                tint,
                image.IsMonochrome);
            return new FujifyOpenImage(image, metadata);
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

        public async Task<IOpenImage> OpenAsync(string path, int maxEdge = 1600, CancellationToken ct = default)
        {
            var (ok, image, error) = await DngLabNative.DecodeLinearRgbAsync(path, maxEdge, ct).ConfigureAwait(false);
            if (!ok || image == null)
            {
                throw new InvalidOperationException(error ?? $"Failed to decode {path}.");
            }

            return FujifyOpenImage.Wrap(image);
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

        public Task<RenderedPhotoResult> RenderPreviewAsync(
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

            var raw = image.LegacyLinearPixels
                ?? throw new RenderEngineUnavailableException(
                    "The Fujify adapter needs legacy linear pixels; this image came from another engine.");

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

                return Task.FromResult(rendered);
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

        public Task<byte[]?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ScopeRenderer.Render(bgra, width, height, kind, outWidth, outHeight));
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

        public Task<IOpenImage> OpenAsync(string path, int maxEdge = 1600, CancellationToken ct = default) =>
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

        public Task<RenderedPhotoResult> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default) =>
            Task.FromException<RenderedPhotoResult>(Unavailable());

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

        public Task<byte[]?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default) =>
            Task.FromException<byte[]?>(Unavailable());

        public void Cancel()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static RenderEngineUnavailableException Unavailable() => new(UnavailableMessage);
    }
}