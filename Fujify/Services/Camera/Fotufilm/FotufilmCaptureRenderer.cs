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
using Fujify.Services.PhotoEditor;

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// Grades stills and burst frames with the same composed 65^3 display-sRGB
    /// Fotufilm LUT the CPU preview samples. The colour step is the preview
    /// renderer's tetrahedral sampler, so a graded pixel is pointwise-identical
    /// to the viewfinder for the same input. Only the capture plumbing (JPEG
    /// decode, mirror, aspect crop, encode) lives here. Spatial stages — scene
    /// metering and grain tiles — are deliberately not applied yet; they belong
    /// to a later full-engine capture step.
    /// </summary>
    public sealed class FotufilmCaptureRenderer
    {
        /// <summary>
        /// The F-Log2 look-parity input expansion used by the live preview. Capture
        /// reuses it so a still and its viewfinder frame share one cube.
        /// </summary>
        public const bool DefaultExpandDisplayLinearToSceneLinear = false;

        private readonly FotufilmPreviewRenderer _renderer = new();

        /// <summary>
        /// Picks the capture LUT for a recipe snapshot: the preview tracker's cached
        /// cube when its key matches, otherwise one compose through
        /// <paramref name="compose"/>. Returns false when the engine is not Fotufilm,
        /// no stock is selected, or no usable cube can be produced, so the caller
        /// keeps the Fujifier capture path. The comparison is read-only: capture
        /// never mutates the preview tracker, so a queued job cannot retarget the
        /// live viewfinder.
        /// </summary>
        public static bool TryResolveLut(
            RenderingEngine engine,
            string? stockId,
            string? documentJson,
            bool expandDisplayLinearToSceneLinear,
            FotufilmPreviewLut? cachedPreviewLut,
            Func<string, string, bool, FotufilmPreviewLut?> compose,
            out FotufilmPreviewLut? lut)
        {
            lut = null;
            if (engine != RenderingEngine.Fotufilm || string.IsNullOrWhiteSpace(stockId) || compose == null)
            {
                return false;
            }

            string document = NormalizeDocument(documentJson);
            if (IsUsable(cachedPreviewLut) &&
                cachedPreviewLut!.ExpandDisplayLinearToSceneLinear == expandDisplayLinearToSceneLinear &&
                string.Equals(cachedPreviewLut.StockId, stockId, StringComparison.Ordinal) &&
                string.Equals(NormalizeDocument(cachedPreviewLut.DocumentJson), document, StringComparison.Ordinal))
            {
                lut = cachedPreviewLut;
                return true;
            }

            FotufilmPreviewLut? composed = compose(stockId!, document, expandDisplayLinearToSceneLinear);
            if (!IsUsable(composed)) return false;
            lut = composed;
            return true;
        }

        /// <summary>Composes through the Fotufilm service cache; null when native is unavailable.</summary>
        public static FotufilmPreviewLut? ComposeViaService(
            string stockId, string documentJson, bool expandDisplayLinearToSceneLinear) =>
            FotufilmService.Instance.TryComposePreviewLut(
                stockId, documentJson, expandDisplayLinearToSceneLinear, out FotufilmPreviewLut? lut, out _)
                ? lut
                : null;

        /// <summary>A 65^3 cube with the expected interleaved length.</summary>
        public static bool IsUsable(FotufilmPreviewLut? lut)
        {
            if (lut?.Rgb == null) return false;
            int side = lut.Dimension;
            return side >= 2 && lut.Rgb.Length == side * side * side * 3;
        }

        public static string NormalizeDocument(string? documentJson) =>
            string.IsNullOrWhiteSpace(documentJson) ? "{}" : documentJson;

        /// <summary>
        /// Decodes a captured still, applies the optional front-camera mirror and
        /// the aspect crop, grades every pixel through the Fotufilm cube and writes
        /// the JPEG (with the same quality and UltraHDR handling as the Fujifier
        /// capture path).
        /// </summary>
        public async Task<string> ApplyRecipeToJpegFileAsync(
            string inputJpegPath,
            string outputJpegPath,
            FotufilmPreviewLut lut,
            int jpegQuality = 94,
            bool exportUltraHdr = false,
            bool mirrorHorizontal = false,
            string? aspectRatio = null,
            CancellationToken ct = default)
        {
            await Task.Run(() =>
            {
                var (srcBytes, width, height) = RealTimeFilmPreviewRenderer.DecodeJpegToBgra(inputJpegPath);
                if (mirrorHorizontal)
                {
                    byte[] flipped = new byte[srcBytes.Length];
                    CameraCaptureMirror.FlipBgraHorizontal(srcBytes, width, height, flipped);
                    srcBytes = flipped;
                }

                var crop = CameraAspectRatio.CropBgra(srcBytes, width, height, aspectRatio);
                int cropWidth = crop.Width;
                int cropHeight = crop.Height;
                byte[] dstBytes = GradeCropped(crop.Bytes, cropWidth, cropHeight, lut);
                ct.ThrowIfCancellationRequested();
                RealTimeFilmPreviewRenderer.EncodeBgraJpegToFile(
                    dstBytes, cropWidth, cropHeight, outputJpegPath, jpegQuality, exportUltraHdr);
            }, ct).ConfigureAwait(false);

            return outputJpegPath;
        }

        /// <summary>
        /// Grades an already-decoded burst frame with the group's single prepared
        /// cube, then writes the JPEG. The burst frames carry the platform-side
        /// front-camera mirror, so only the capture aspect crop is applied here.
        /// </summary>
        public async Task<string> ApplyLutToBgraJpegFileAsync(
            byte[] srcBgra,
            int width,
            int height,
            string outputJpegPath,
            FotufilmPreviewLut lut,
            int jpegQuality = 95,
            bool exportUltraHdr = false,
            string? aspectRatio = null,
            CancellationToken ct = default)
        {
            await Task.Run(() =>
            {
                var crop = CameraAspectRatio.CropBgra(srcBgra, width, height, aspectRatio);
                int cropWidth = crop.Width;
                int cropHeight = crop.Height;
                byte[] dstBytes = GradeCropped(crop.Bytes, cropWidth, cropHeight, lut);
                ct.ThrowIfCancellationRequested();
                RealTimeFilmPreviewRenderer.EncodeBgraJpegToFile(
                    dstBytes, cropWidth, cropHeight, outputJpegPath, jpegQuality, exportUltraHdr);
            }, ct).ConfigureAwait(false);

            return outputJpegPath;
        }

        /// <summary>
        /// The one colour step shared by still and burst capture: the preview
        /// renderer's tetrahedral sampler over the composed cube, so a graded
        /// lattice colour returns that lattice value exactly.
        /// </summary>
        internal byte[] GradeCropped(byte[] srcBgra, int width, int height, FotufilmPreviewLut lut)
        {
            byte[] dstBytes = new byte[width * height * 4];
            _renderer.ApplyToPreviewBgra(srcBgra, width, height, dstBytes, lut);
            return dstBytes;
        }
    }
}