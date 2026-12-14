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
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;

namespace Fujify.Services.Camera
{
    /// <summary>
    /// The composed engine cube a capture samples: display sRGB, RGB interleaved
    /// blue-major <c>((blue * n + green) * n + red) * 3</c>, values in [0,1].
    /// The Fotufilm and Spektrafilm previews both hand their 65^3 cube to the
    /// viewfinder in this shape, so capture takes the same one and a graded pixel
    /// is pointwise-identical to the frame it was previewed on.
    /// </summary>
    public readonly record struct EngineCaptureLut(float[] Rgb, int Dimension)
    {
        /// <summary>A cube whose side and interleaved length agree.</summary>
        public bool IsUsable
        {
            get
            {
                int n = Dimension;
                return Rgb != null && n >= 2 && Rgb.Length == n * n * n * 3;
            }
        }

        /// <summary>Wraps a cube, or returns null when it is missing or malformed.</summary>
        public static EngineCaptureLut? From(float[]? rgb, int dimension)
        {
            if (rgb == null) return null;
            var lut = new EngineCaptureLut(rgb, dimension);
            return lut.IsUsable ? lut : null;
        }

        public static EngineCaptureLut? FromFotufilm(FotufilmPreviewLut? lut) =>
            lut == null ? null : From(lut.Rgb, lut.Dimension);

        public static EngineCaptureLut? FromSpektrafilm(SpektrafilmPreviewLut? lut) =>
            lut == null ? null : From(lut.Rgb, lut.Dimension);
    }

    /// <summary>
    /// Grades stills and burst frames with whichever engine cube the router
    /// resolved, baked once per capture. The colour step is the preview
    /// renderer's tetrahedral sampler, so a graded pixel matches the viewfinder
    /// for the same input; only the capture plumbing (JPEG decode, mirror,
    /// aspect crop, encode) lives here. Spatial stages — scene metering and
    /// grain tiles — are deliberately not applied yet. The Fujifier composite
    /// path keeps its own renderer and is untouched.
    /// </summary>
    public sealed class EngineCaptureRenderer
    {
        private readonly FotufilmPreviewRenderer _renderer = new();

        /// <summary>
        /// Decodes a captured still, applies the optional front-camera mirror and
        /// the aspect crop, grades every pixel through <paramref name="lut"/> and
        /// writes the JPEG (same quality and UltraHDR handling as the Fujifier
        /// capture path).
        /// </summary>
        public async Task<string> ApplyRecipeToJpegFileAsync(
            string inputJpegPath,
            string outputJpegPath,
            EngineCaptureLut lut,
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
        /// cube, then writes the JPEG. Burst frames carry the platform-side
        /// front-camera mirror, so only the capture aspect crop is applied here.
        /// </summary>
        public async Task<string> ApplyLutToBgraJpegFileAsync(
            byte[] srcBgra,
            int width,
            int height,
            string outputJpegPath,
            EngineCaptureLut lut,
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
        internal byte[] GradeCropped(byte[] srcBgra, int width, int height, EngineCaptureLut lut)
        {
            byte[] dstBytes = new byte[width * height * 4];
            _renderer.ApplyToPreviewBgra(
                srcBgra, width, height, dstBytes, lut.Rgb, lut.Dimension);
            return dstBytes;
        }
    }

    /// <summary>
    /// Picks the capture cube for the active rendering engine. Fotufilm and
    /// Spektrafilm grade with the composed display-sRGB cube their preview is
    /// showing; anything else — Fujifier, a missing selection, a failed compose
    /// or a malformed cache entry — returns false and the caller keeps the
    /// Fujifier capture path. A capture never mutates the preview trackers: a
    /// queued job cannot retarget the live viewfinder.
    /// </summary>
    public static class CameraCaptureEngineRouter
    {
        /// <summary>
        /// Resolves the engine cube from a recipe snapshot, reusing the preview
        /// tracker's cube when its key matches and composing at most once otherwise.
        /// </summary>
        public static bool TryResolveLut(
            RawEditParameters recipe,
            FotufilmPreviewLut? cachedFotufilm,
            SpektrafilmPreviewLut? cachedSpektrafilm,
            out EngineCaptureLut? lut)
        {
            ArgumentNullException.ThrowIfNull(recipe);
            return TryResolveLut(
                recipe.RenderingEngine,
                recipe.FotufilmStock,
                recipe.FotufilmDocument,
                recipe.SpektrafilmFilm,
                recipe.SpektrafilmPaper,
                recipe.SpektrafilmOptions,
                cachedFotufilm,
                cachedSpektrafilm,
                FotufilmCaptureRenderer.ComposeViaService,
                ComposeSpektrafilmViaService,
                SpektrafilmService.Instance.IsPositiveFilm,
                out lut);
        }

        /// <summary>Composes through the Spektrafilm service cache; null when native is unavailable.</summary>
        internal static SpektrafilmPreviewLut? ComposeSpektrafilmViaService(
            string filmId, string? paperId, SpektrafilmOptions options) =>
            SpektrafilmService.Instance.TryComposePreviewLut(
                filmId, paperId, options, out SpektrafilmPreviewLut? lut, out _)
                ? lut
                : null;

        /// <summary>
        /// Test seam: the same routing with explicit selection, caches and
        /// compose/film-type delegates so no native library is needed.
        /// </summary>
        internal static bool TryResolveLut(
            RenderingEngine engine,
            string? fotufilmStock,
            string? fotufilmDocument,
            string? spektrafilmFilm,
            string? spektrafilmPaper,
            string? spektrafilmOptions,
            FotufilmPreviewLut? cachedFotufilm,
            SpektrafilmPreviewLut? cachedSpektrafilm,
            Func<string, string, bool, FotufilmPreviewLut?>? composeFotufilm,
            Func<string, string?, SpektrafilmOptions, SpektrafilmPreviewLut?>? composeSpektrafilm,
            Func<string?, bool>? isPositiveFilm,
            out EngineCaptureLut? lut)
        {
            if (engine == RenderingEngine.Spektrafilm)
            {
                return TryResolveSpektrafilm(
                    spektrafilmFilm, spektrafilmPaper, spektrafilmOptions, cachedSpektrafilm,
                    composeSpektrafilm, isPositiveFilm, out lut);
            }

            // Fotufilm keeps its own resolver (and every other engine keeps the
            // Fujifier capture); only the wrapper into a capture cube is shared.
            lut = null;
            if (!FotufilmCaptureRenderer.TryResolveLut(
                    engine, fotufilmStock, fotufilmDocument,
                    FotufilmCaptureRenderer.DefaultExpandDisplayLinearToSceneLinear,
                    cachedFotufilm, composeFotufilm!, out FotufilmPreviewLut? fotufilm))
            {
                return false;
            }

            lut = EngineCaptureLut.FromFotufilm(fotufilm);
            return lut != null;
        }

        private static bool TryResolveSpektrafilm(
            string? filmId,
            string? paperId,
            string? tuningJson,
            SpektrafilmPreviewLut? cachedPreviewLut,
            Func<string, string?, SpektrafilmOptions, SpektrafilmPreviewLut?>? compose,
            Func<string?, bool>? isPositiveFilm,
            out EngineCaptureLut? lut)
        {
            lut = null;
            if (string.IsNullOrWhiteSpace(filmId) || compose == null) return false;

            string film = filmId!;
            string? paper = ResolvePaper(film, paperId, isPositiveFilm);
            SpektrafilmOptions options = ResolveOptions(film, paper, tuningJson, isPositiveFilm);
            string optionsKey = options.CacheKey();

            if (EngineCaptureLut.FromSpektrafilm(cachedPreviewLut) is { } cached &&
                string.Equals(cachedPreviewLut!.FilmId, film, StringComparison.Ordinal) &&
                string.Equals(cachedPreviewLut.PaperId, paper, StringComparison.Ordinal) &&
                string.Equals(cachedPreviewLut.OptionsKey, optionsKey, StringComparison.Ordinal))
            {
                lut = cached;
                return true;
            }

            SpektrafilmPreviewLut? composed = compose(film, paper, options);
            lut = EngineCaptureLut.FromSpektrafilm(composed);
            return lut != null;
        }

        /// <summary>
        /// The option arrays a capture grades with: the recipe's sparse tuning
        /// document decoded through the same helper the preview panel uses, with
        /// the scanner-correction rule that follows the resolved paper.
        /// </summary>
        internal static SpektrafilmOptions ResolveOptions(
            string filmId, string? paperId, string? tuningJson,
            Func<string?, bool>? isPositiveFilm = null)
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.Decode(tuningJson);
            bool positive = (isPositiveFilm ?? SpektrafilmService.Instance.IsPositiveFilm)(filmId);
            return tuning.ToOptions(positive || paperId != null);
        }

        /// <summary>
        /// The paper the preview composes with: a positive film scans directly
        /// (no paper), a negative keeps the selected paper or falls back to the
        /// default one. Pure: the recipe is never mutated here.
        /// </summary>
        internal static string? ResolvePaper(
            string filmId, string? paperId, Func<string?, bool>? isPositiveFilm = null)
        {
            bool positive = (isPositiveFilm ?? SpektrafilmService.Instance.IsPositiveFilm)(filmId);
            if (positive) return null;
            return string.IsNullOrWhiteSpace(paperId) ? SpektrafilmService.DefaultPaperId : paperId;
        }
    }
}
