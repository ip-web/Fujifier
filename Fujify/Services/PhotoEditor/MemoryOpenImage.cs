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
    /// <summary>
    /// An engine-neutral opened image over linear pixels already decoded in
    /// memory. It carries the edit, geometry and export consumers that read
    /// linear data directly, and lets tests fake an open without native
    /// decoding.
    /// </summary>
    internal sealed class MemoryOpenImage : IOpenImage
    {
        public MemoryOpenImage(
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
                throw new ObjectDisposedException(nameof(MemoryOpenImage));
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

        internal static MemoryOpenImage Wrap(DecodedLinearRaw image) =>
            Wrap(image, image, hasFullResolution: false, sourcePath: null);

        internal static MemoryOpenImage Wrap(
            DecodedLinearRaw full,
            DecodedLinearRaw display,
            bool hasFullResolution,
            string? sourcePath)
        {
            var metadata = BuildMetadata(full, display, hasFullResolution, sourcePath);
            return new MemoryOpenImage(full, display, hasFullResolution, metadata, sourcePath);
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
}