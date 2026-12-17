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

        private bool _disposed;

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
            if (_disposed) return;
            _disposed = true;
        }
    }
}
