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
    public enum PhotoExportFormat
    {
        Jpeg,
        Heic,
        Tiff,
        Dng,
        Png
    }

    public enum EditorPostExportAction
    {
        DoNothing,
        OpenFolder,
        OpenImage
    }

    public sealed class RenderedPhotoResult
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] BgraBytes { get; }
        public int[] HistR { get; }
        public int[] HistG { get; }
        public int[] HistB { get; }
        public int[] HistLuma { get; }

        public RenderedPhotoResult(
            int width,
            int height,
            byte[] bgraBytes,
            int[] histR,
            int[] histG,
            int[] histB,
            int[] histLuma)
        {
            Width = width;
            Height = height;
            BgraBytes = bgraBytes;
            HistR = histR;
            HistG = histG;
            HistB = histB;
            HistLuma = histLuma;
        }
    }

    internal static class PreviewFrameExtensions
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
}