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
using System.Linq;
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

        private readonly object _transformLock = new();
        private string? _fullTransformKey;
        private DecodedLinearRaw? _fullTransform;
        private string? _displayTransformKey;
        private DecodedLinearRaw? _displayTransform;

        private readonly object _draftLock = new();
        private DecodedLinearRaw? _draftSource;
        private int _draftEdge;
        private DecodedLinearRaw? _draftResult;
        private bool _disposed;

        internal DecodedLinearRaw PixelsFor(bool roi) =>
            roi && HasFullResolution ? FullPixels : DisplayPixels;

        internal bool IsDisposed => _disposed;

        internal void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FujifyOpenImage));
            }
        }

        internal DecodedLinearRaw DownscaleForDraft(DecodedLinearRaw source, int maxEdge, CancellationToken ct)
        {
            ThrowIfDisposed();
            lock (_draftLock)
            {
                if (ReferenceEquals(_draftSource, source) && _draftEdge == maxEdge && _draftResult != null)
                {
                    return _draftResult;
                }
            }

            var down = RenderSupport.DownsampleLinearRaw(source, maxEdge);
            lock (_draftLock)
            {
                _draftSource = source;
                _draftEdge = maxEdge;
                _draftResult = down;
            }
            return down;
        }

        internal DecodedLinearRaw TransformForPreview(
            RawEditParameters p,
            bool isFull,
            bool applyCrop,
            bool applyStraighten,
            bool applyLens,
            CancellationToken ct)
        {
            var source = isFull && HasFullResolution ? FullPixels : DisplayPixels;
            bool hasGeometry = HasGeometry(p, applyCrop, applyStraighten);
            if (!applyLens && !hasGeometry)
            {
                return source;
            }

            string key = BuildTransformKey(p, isFull, applyCrop, applyStraighten, applyLens, source);
            lock (_transformLock)
            {
                if (isFull && _fullTransform != null && string.Equals(_fullTransformKey, key, StringComparison.Ordinal))
                {
                    return _fullTransform;
                }
                if (!isFull && _displayTransform != null && string.Equals(_displayTransformKey, key, StringComparison.Ordinal))
                {
                    return _displayTransform;
                }
            }

            DecodedLinearRaw optical = applyLens
                ? RenderSupport.ApplyOpticalLensCorrectionIfEnabled(source, p)
                : source;
            DecodedLinearRaw transformed = hasGeometry
                ? ImageGeometryTransform.ApplyTransform(optical, p, applyCrop, ct, applyStraighten)
                : optical;

            lock (_transformLock)
            {
                if (isFull)
                {
                    _fullTransform = transformed;
                    _fullTransformKey = key;
                }
                else
                {
                    _displayTransform = transformed;
                    _displayTransformKey = key;
                }
            }
            return transformed;
        }

        private static bool HasGeometry(RawEditParameters p, bool applyCrop, bool applyStraighten)
        {
            int rot = ((p.Rotation90Steps % 4) + 4) % 4;
            bool hasFlip = p.FlipHorizontal || p.FlipVertical;
            bool hasPersp = !PerspectiveSolver.IsIdentity(PerspectiveSolver.ComposeEffectiveHomography(p));
            bool hasStraighten = applyStraighten && MathF.Abs(p.StraightenAngleDeg) > 0.05f;
            bool hasCrop = applyCrop && p.HasCrop;
            return rot != 0 || hasFlip || hasPersp || hasStraighten || hasCrop;
        }

        private static string BuildTransformKey(
            RawEditParameters p,
            bool isFull,
            bool applyCrop,
            bool applyStraighten,
            bool applyLens,
            DecodedLinearRaw source)
        {
            double[] homography = PerspectiveSolver.ComposeEffectiveHomography(p);
            string persp = PerspectiveSolver.IsIdentity(homography)
                ? "id"
                : string.Join(',', homography.Select(v => v.ToString("F4")));
            string crop = applyCrop && p.HasCrop
                ? $"{p.CropLeft:F4},{p.CropTop:F4},{p.CropWidth:F4},{p.CropHeight:F4}"
                : "full";
            return string.Join('|',
                isFull ? 'F' : 'P',
                source.Width + "x" + source.Height,
                applyCrop,
                applyStraighten,
                applyLens,
                p.LensCorrectionMode,
                p.LensProfileMaker,
                p.LensProfileModel,
                p.LensCropFactor.ToString("F3"),
                p.LensFocalLengthMm.ToString("F2"),
                p.LensAperture.ToString("F2"),
                p.LensFixDistortion,
                p.LensDistortionAmount.ToString("F1"),
                p.LensFixChromaticAberration,
                p.LensFixVignetting,
                p.LensVignetteAmount.ToString("F1"),
                p.LensManualDistortion.ToString("F1"),
                p.LensManualCaRed.ToString("F1"),
                p.LensManualCaBlue.ToString("F1"),
                p.LensManualVignette.ToString("F1"),
                p.LensConstrainCrop,
                p.Rotation90Steps,
                p.FlipHorizontal,
                p.FlipVertical,
                p.StraightenAngleDeg.ToString("F2"),
                persp,
                p.PerspectiveConstrainCrop,
                crop);
        }

        internal static FujifyOpenImage Wrap(DecodedLinearRaw image) =>
            Wrap(image, image, hasFullResolution: false, sourcePath: null);

        internal static FujifyOpenImage Wrap(
            DecodedLinearRaw full,
            DecodedLinearRaw display,
            bool hasFullResolution,
            string? sourcePath)
        {
            var metadata = BuildMetadata(full, display, hasFullResolution, sourcePath);
            return new FujifyOpenImage(full, display, hasFullResolution, metadata, sourcePath);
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
            _disposed = true;
            lock (_draftLock)
            {
                _draftSource = null;
                _draftResult = null;
            }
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
        private ulong _activeGeneration;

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

        public async Task<PreviewFrame> RenderPreviewAsync(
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
            fujifyImage.ThrowIfDisposed();

            if (request.Generation != 0)
            {
                lock (_operationLock)
                {
                    if (_activeGeneration != 0 && request.Generation < _activeGeneration)
                    {
                        throw new OperationCanceledException("A newer preview generation is active.");
                    }
                    _activeGeneration = request.Generation;
                }
            }

            var operation = BeginOperation(ct);
            try
            {
                return await Task.Run(() =>
                {
                    bool useFull = request.UseFullResolution || request.HasRoi;
                    var raw = request.ImageAlreadyTransformed
                        ? fujifyImage.PixelsFor(useFull)
                        : fujifyImage.TransformForPreview(
                            edit,
                            useFull,
                            request.IsCroppedCanvas,
                            request.ApplyStraighten,
                            applyLens: request.ApplyLensCorrection && !request.ForceNeutralCompare,
                            operation.Token);

                    if (request.IsInteractiveDraft && request.DraftMaxEdge > 0 &&
                        Math.Max(raw.Width, raw.Height) > request.DraftMaxEdge)
                    {
                        raw = fujifyImage.DownscaleForDraft(raw, request.DraftMaxEdge, operation.Token);
                    }

                    RenderedPhotoResult rendered;
                    if (request.HasRoi)
                    {
                        int x0 = Math.Clamp(request.RoiX, 0, Math.Max(0, raw.Width - 1));
                        int y0 = Math.Clamp(request.RoiY, 0, Math.Max(0, raw.Height - 1));
                        int cw = Math.Clamp(request.RoiW, 1, raw.Width - x0);
                        int ch = Math.Clamp(request.RoiH, 1, raw.Height - y0);

                        int dstW = 0, dstH = 0;
                        if (request.HasTargetSize && cw >= 8 && ch >= 8)
                        {
                            dstW = Math.Clamp(request.TargetWidth, 8, cw);
                            dstH = Math.Clamp(request.TargetHeight, 8, ch);
                        }
                        else
                        {
                            int vpW = request.ViewportWidth > 100 ? request.ViewportWidth : 1600;
                            int vpH = request.ViewportHeight > 100 ? request.ViewportHeight : 1000;
                            long maxTargetPixels = (long)(vpW * 1.25) * (long)(vpH * 1.25);
                            if ((long)cw * ch > Math.Max(maxTargetPixels, 1_800_000L) && (cw > vpW || ch > vpH))
                            {
                                double s = Math.Min((vpW * 1.20) / cw, (vpH * 1.20) / ch);
                                if (s < 0.85)
                                {
                                    dstW = Math.Max(32, (int)Math.Round(cw * s));
                                    dstH = Math.Max(32, (int)Math.Round(ch * s));
                                }
                            }
                        }

                        if (dstW > 0 && dstH > 0)
                        {
                            var resampled = RenderSupport.ResampleRegionLinearRaw(
                                raw, x0, y0, cw, ch, dstW, dstH, operation.Token);
                            rendered = _engine.Render(
                                resampled, edit,
                                baseLiftEv, asShotKelvin, asShotTint,
                                request.ForceNeutralCompare, operation.Token,
                                isCroppedCanvas: request.IsCroppedCanvas,
                                overlayMaskId: request.OverlayMaskId,
                                visualizePointColor: request.VisualizePointColor,
                                overlayStyle: request.OverlayStyle,
                                visualizeSpots: request.VisualizeSpots,
                                isInteractiveDraft: request.IsInteractiveDraft);
                        }
                        else
                        {
                            rendered = _engine.RenderRegion(
                                raw, edit,
                                x0, y0, cw, ch,
                                baseLiftEv, asShotKelvin, asShotTint,
                                request.ForceNeutralCompare, operation.Token,
                                isCroppedCanvas: request.IsCroppedCanvas,
                                overlayMaskId: request.OverlayMaskId,
                                visualizePointColor: request.VisualizePointColor,
                                overlayStyle: request.OverlayStyle,
                                visualizeSpots: request.VisualizeSpots,
                                isInteractiveDraft: request.IsInteractiveDraft);
                        }
                    }
                    else
                    {
                        rendered = _engine.Render(
                            raw, edit,
                            baseLiftEv, asShotKelvin, asShotTint,
                            request.ForceNeutralCompare, operation.Token,
                            isCroppedCanvas: request.IsCroppedCanvas,
                            overlayMaskId: request.OverlayMaskId,
                            visualizePointColor: request.VisualizePointColor,
                            overlayStyle: request.OverlayStyle,
                            visualizeSpots: request.VisualizeSpots,
                            isInteractiveDraft: request.IsInteractiveDraft);
                    }

                    return rendered.ToPreviewFrame(request);
                }, operation.Token).ConfigureAwait(false);
            }
            finally
            {
                EndOperation(operation);
            }
        }

        public Task<(int Width, int Height)> GetPreviewSizeAsync(
            IOpenImage image,
            RawEditParameters edit,
            bool useFullResolution,
            bool applyCrop,
            bool applyStraighten,
            CancellationToken ct = default)
        {
            if (image is not FujifyOpenImage fujifyImage)
            {
                throw new RenderEngineUnavailableException(
                    "The Fujify adapter needs an image opened by the Fujify engine.");
            }
            fujifyImage.ThrowIfDisposed();

            return Task.Run(() =>
            {
                var raw = fujifyImage.TransformForPreview(
                    edit, useFullResolution, applyCrop, applyStraighten,
                    applyLens: true, ct);
                return (raw.Width, raw.Height);
            }, ct);
        }

        public async Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default)
        {
            if (image is not FujifyOpenImage fujifyImage)
            {
                throw new RenderEngineUnavailableException(
                    "The Fujify adapter needs an image opened by the Fujify engine.");
            }
            fujifyImage.ThrowIfDisposed();

            var operation = BeginOperation(ct);
            try
            {
                return await Task.Run(() =>
                {
                    bool useFull = request.UseFullResolution || request.HasRoi;
                    var raw = request.ImageAlreadyTransformed
                        ? fujifyImage.PixelsFor(useFull)
                        : fujifyImage.TransformForPreview(
                            edit,
                            useFull,
                            request.IsCroppedCanvas,
                            request.ApplyStraighten,
                            applyLens: request.ApplyLensCorrection && !request.ForceNeutralCompare,
                            operation.Token);
                    float[] rgb = _engine.RenderToDisplaySrgbFloat(
                        raw, edit, baseLiftEv, asShotKelvin, asShotTint,
                        request.ForceNeutralCompare, operation.Token,
                        isCroppedCanvas: request.IsCroppedCanvas,
                        overlayMaskId: request.OverlayMaskId,
                        overlayStyle: request.OverlayStyle);
                    return new LinearPreviewFrame(rgb, raw.Width, raw.Height);
                }, operation.Token).ConfigureAwait(false);
            }
            finally
            {
                EndOperation(operation);
            }
        }

        public Task<float> ComputeBaseLiftAsync(
            string rawPath,
            IOpenImage image,
            int fujiDevelopmentDr,
            CancellationToken ct = default)
        {
            if (image is not FujifyOpenImage fujifyImage)
            {
                throw new RenderEngineUnavailableException(
                    "The Fujify adapter needs an image opened by the Fujify engine.");
            }
            fujifyImage.ThrowIfDisposed();

            return Task.Run(
                () => _engine.ComputeNormalizedBaseLiftEv(rawPath, fujifyImage.DisplayPixels, fujiDevelopmentDr),
                ct);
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
                await _engine.ExportImageAsync(
                    rawPath, outputPath, edit, settings, fujiDevelopmentDr,
                    overrideBaseLiftEv, operation.Token, progress).ConfigureAwait(false);
            }
            finally
            {
                EndOperation(operation);
            }
        }

        public async Task<ScopeData?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            byte[]? pixels = await Task.Run(
                () => ScopeRenderer.Render(bgra, width, height, kind, outWidth, outHeight),
                ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return pixels == null
                ? null
                : new ScopeData(kind, outWidth, outHeight, outWidth * 4, pixels);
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
                new HistogramData(rendered.HistLuma, rendered.HistR, rendered.HistG, rendered.HistB),
                Timings: null,
                Generation: request.Generation);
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
            SupportsExport: false,
            SupportsPreview: false);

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

        public Task<float> ComputeBaseLiftAsync(
            string rawPath,
            IOpenImage image,
            int fujiDevelopmentDr,
            CancellationToken ct = default) =>
            Task.FromException<float>(Unavailable());

        public Task<PreviewFrame> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default) =>
            Task.FromException<PreviewFrame>(Unavailable());

        public Task<(int Width, int Height)> GetPreviewSizeAsync(
            IOpenImage image,
            RawEditParameters edit,
            bool useFullResolution,
            bool applyCrop,
            bool applyStraighten,
            CancellationToken ct = default) =>
            Task.FromException<(int Width, int Height)>(Unavailable());

        public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default) =>
            Task.FromException<LinearPreviewFrame?>(Unavailable());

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