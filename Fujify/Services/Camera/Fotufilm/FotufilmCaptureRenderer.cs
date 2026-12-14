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
    /// The Fotufilm capture identity: resolves the composed 65^3 display-sRGB
    /// cube for a recipe (preview cache first, one compose otherwise) and keeps
    /// the Fotufilm-typed entry points used by its tests. The grading itself is
    /// <see cref="EngineCaptureRenderer"/>, shared with Spektrafilm, so a graded
    /// pixel is pointwise-identical to the viewfinder for the same input.
    /// </summary>
    public sealed class FotufilmCaptureRenderer
    {
        /// <summary>
        /// The F-Log2 look-parity input expansion used by the live preview. Capture
        /// reuses it so a still and its viewfinder frame share one cube.
        /// </summary>
        public const bool DefaultExpandDisplayLinearToSceneLinear = false;

        private readonly EngineCaptureRenderer _capture = new();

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
            CancellationToken ct = default) =>
            await _capture.ApplyRecipeToJpegFileAsync(
                inputJpegPath, outputJpegPath, ToCaptureLut(lut), jpegQuality,
                exportUltraHdr, mirrorHorizontal, aspectRatio, ct).ConfigureAwait(false);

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
            CancellationToken ct = default) =>
            await _capture.ApplyLutToBgraJpegFileAsync(
                srcBgra, width, height, outputJpegPath, ToCaptureLut(lut), jpegQuality,
                exportUltraHdr, aspectRatio, ct).ConfigureAwait(false);

        /// <summary>
        /// The one colour step shared by still and burst capture: the preview
        /// renderer's tetrahedral sampler over the composed cube, so a graded
        /// lattice colour returns that lattice value exactly.
        /// </summary>
        internal byte[] GradeCropped(byte[] srcBgra, int width, int height, FotufilmPreviewLut lut)
            => _capture.GradeCropped(srcBgra, width, height, ToCaptureLut(lut));

        private static EngineCaptureLut ToCaptureLut(FotufilmPreviewLut lut) =>
            new(lut.Rgb, lut.Dimension);
    }
}
