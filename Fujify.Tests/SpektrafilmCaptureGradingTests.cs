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
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using SkiaSharp;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Capture and burst routing through the composed Spektrafilm cube. The
    /// colour step is the shared engine-capture sampler (the preview
    /// renderer's tetrahedral step, no fork), each engine only ever reads its
    /// own cube, and the Fujifier path keeps its own renderer. Synthetic cubes
    /// only; no native library.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class SpektrafilmCaptureGradingTests
    {
        private readonly ITestOutputHelper _output;

        public SpektrafilmCaptureGradingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private const int N = 65;
        private const string NegativeFilm = "kodak_portra_400";
        private const string PositiveFilm = "fujifilm_provia_100f";

        [Fact]
        public void FujifierNeverRoutesToASpektrafilmCube()
        {
            var cached = SpektrafilmLut(NegativeFilm, SpektrafilmService.DefaultPaperId, ChannelSwapCube());
            bool composed = false;

            bool used = CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Fujifier, "swap", "{}", NegativeFilm, null,
                null, null, cached,
                (_, _, _) =>
                {
                    composed = true;
                    return IdentityFotufilmLut();
                },
                (_, _, _) =>
                {
                    composed = true;
                    return cached;
                },
                _ => false,
                out EngineCaptureLut? lut);

            Assert.False(used);
            Assert.Null(lut);
            Assert.False(composed);
        }

        [Fact]
        public void EachEngineOnlyReadsItsOwnCube()
        {
            float[] spektrafilmCube = ChannelSwapCube();
            float[] fotufilmCube = IdentityCube();
            var cachedSpektrafilm = SpektrafilmLut(NegativeFilm, SpektrafilmService.DefaultPaperId, spektrafilmCube);

            bool used = CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Fotufilm, "swap", "{}", NegativeFilm, null,
                null, null, cachedSpektrafilm,
                (_, _, _) => new FotufilmPreviewLut("swap", "{}", false, fotufilmCube),
                (_, _, _) => throw new InvalidOperationException("the Spektrafilm compose must not run"),
                _ => false,
                out EngineCaptureLut? lut);

            Assert.True(used);
            Assert.Same(fotufilmCube, lut!.Value.Rgb);
            Assert.NotSame(spektrafilmCube, lut.Value.Rgb);
        }

        [Fact]
        public void SpektrafilmWithoutAFilmKeepsTheFujifierPath()
        {
            Assert.False(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, null, null, null, null, null,
                null,
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                _ => false,
                out EngineCaptureLut? lut));
            Assert.Null(lut);

            Assert.False(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, "   ", null, null, null, null,
                null,
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                _ => false,
                out _));
        }

        [Fact]
        public void MatchingPreviewCubeIsReusedWithoutRecompose()
        {
            float[] rgb = ChannelSwapCube();
            var cached = SpektrafilmLut(NegativeFilm, SpektrafilmService.DefaultPaperId, rgb);

            bool used = CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null,
                null, null, cached, null,
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                _ => false,
                out EngineCaptureLut? lut);

            Assert.True(used);
            Assert.Same(rgb, lut!.Value.Rgb);
            Assert.Equal(N, lut.Value.Dimension);
        }

        [Fact]
        public void ATunedDocumentIsNotServedByADefaultOptionsCacheEntry()
        {
            float[] cachedRgb = IdentityCube();
            var cached = SpektrafilmLut(NegativeFilm, SpektrafilmService.DefaultPaperId, cachedRgb);
            bool composed = false;

            bool used = CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null, TunedDocument,
                null, cached, null,
                (film, paper, options) =>
                {
                    composed = true;
                    return SpektrafilmLut(film, paper, ChannelSwapCube(), options.CacheKey());
                },
                _ => false,
                out EngineCaptureLut? lut);

            Assert.True(used);
            Assert.True(composed, "a default-options cube must not be reused for a tuned document");
            Assert.NotSame(cachedRgb, lut!.Value.Rgb);
        }

        [Fact]
        public void ATunedCacheEntryIsReusedWithoutRecompose()
        {
            SpektrafilmOptions tuned = SpektrafilmTuning
                .Decode(TunedDocument)
                .ToOptions(directScanAvailable: true);
            float[] rgb = ChannelSwapCube();
            var cached = SpektrafilmLut(
                NegativeFilm, SpektrafilmService.DefaultPaperId, rgb, tuned.CacheKey());

            Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null, TunedDocument,
                null, cached, null,
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                _ => false,
                out EngineCaptureLut? lut));
            Assert.Same(rgb, lut!.Value.Rgb);
        }

        [Fact]
        public void CaptureRoutingAndPreviewDeriveTheSameKeyForATunedDocument()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"spektra_parity_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(
                        Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));

                vm.SelectRenderingEngine(RenderingEngine.Spektrafilm);
                vm.SelectSpektrafilmFilm(NegativeFilm);
                SpektrafilmControlItem gamma = vm.SpektrafilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(item => item.Field == "filmGamma");
                gamma.SliderValue = 1.75;

                string? document = vm.SpektrafilmOptionsJson;
                Assert.False(string.IsNullOrWhiteSpace(document));

                string previewKey = vm.CurrentSpektrafilmOptions(
                    NegativeFilm, SpektrafilmService.DefaultPaperId).CacheKey();
                string? routedKey = null;

                Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                    RenderingEngine.Spektrafilm, null, null, NegativeFilm, null, document,
                    null, null, null,
                    (film, paper, options) =>
                    {
                        routedKey = options.CacheKey();
                        return SpektrafilmLut(film, paper, ChannelSwapCube(), routedKey);
                    },
                    _ => false,
                    out EngineCaptureLut? lut));

                Assert.NotNull(lut);
                Assert.Equal(previewKey, routedKey);
                Assert.NotEqual(SpektrafilmOptions.CreateDefault().CacheKey(), routedKey);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        /// <summary>
        /// Real engine: a tuned document composes a cube different from the default
        /// one, the router derives the preview's key, and it grades through the same
        /// cube. Silently returns when the gitignored native is absent.
        /// </summary>
        [Fact]
        public void NonDefaultTuningChangesTheComposedCubeAndRoutingMatches()
        {
            if (!TestRequirements.Native(_output, "Spektrafilm", SpektrafilmNative.IsAvailable, SpektrafilmNative.LoadError)) return;

            SpektrafilmOptions defaults = SpektrafilmOptions.CreateDefault();
            Assert.True(SpektrafilmService.Instance.TryComposePreviewLut(
                NegativeFilm, SpektrafilmService.DefaultPaperId, defaults,
                out SpektrafilmPreviewLut? defaultLut, out string? error), error);
            SpektrafilmOptions tuned = SpektrafilmTuning.Decode(TunedDocument).ToOptions(true);
            Assert.True(SpektrafilmService.Instance.TryComposePreviewLut(
                NegativeFilm, SpektrafilmService.DefaultPaperId, tuned,
                out SpektrafilmPreviewLut? tunedLut, out error), error);

            Assert.NotNull(defaultLut);
            Assert.NotNull(tunedLut);
            Assert.NotEqual(defaults.CacheKey(), tuned.CacheKey());
            Assert.False(defaultLut!.Rgb.AsSpan().SequenceEqual(tunedLut!.Rgb),
                "a non-default tuning must change the composed cube");

            string? seenKey = null;
            Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null, TunedDocument,
                null, null, null,
                (film, paper, options) =>
                {
                    seenKey = options.CacheKey();
                    return SpektrafilmService.Instance.TryComposePreviewLut(
                        film, paper, options, out SpektrafilmPreviewLut? composed, out _)
                        ? composed
                        : null;
                },
                _ => false,
                out EngineCaptureLut? routed));

            Assert.Equal(tuned.CacheKey(), seenKey);
            Assert.Same(tunedLut.Rgb, routed!.Value.Rgb);
        }

        [Fact]
        public void PaperResolutionMatchesThePreview()
        {
            // A negative with no paper falls back to the default print paper.
            string? seenPaper = "unset";
            Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null,
                null, null, null, null,
                (film, paper, _) =>
                {
                    seenPaper = paper;
                    return SpektrafilmLut(film, paper, ChannelSwapCube());
                },
                _ => false,
                out EngineCaptureLut? negative));
            Assert.Equal(SpektrafilmService.DefaultPaperId, seenPaper);
            Assert.NotNull(negative);

            // A positive film scans directly: a stray paper is dropped.
            seenPaper = "unset";
            Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, PositiveFilm,
                SpektrafilmService.DefaultPaperId,
                null, null, null, null,
                (film, paper, _) =>
                {
                    seenPaper = paper;
                    return SpektrafilmLut(film, null, ChannelSwapCube());
                },
                _ => true,
                out _));
            Assert.Null(seenPaper);
        }

        [Fact]
        public void MismatchedKeyComposesOnceAndThenHits()
        {
            var other = SpektrafilmLut("kodak_gold_200", SpektrafilmService.DefaultPaperId, IdentityCube());
            float[] composedCube = ChannelSwapCube();
            string? seenFilm = null;
            string? seenPaper = null;

            bool used = CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null,
                null, null, other, null,
                (film, paper, options) =>
                {
                    seenFilm = film;
                    seenPaper = paper;
                    return SpektrafilmLut(film, paper, composedCube, options.CacheKey());
                },
                _ => false,
                out EngineCaptureLut? lut);

            Assert.True(used);
            Assert.Same(composedCube, lut!.Value.Rgb);
            Assert.Equal(NegativeFilm, seenFilm);
            Assert.Equal(SpektrafilmService.DefaultPaperId, seenPaper);

            // The composed cube is now a cache hit; no second compose.
            Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null,
                null, null, SpektrafilmLut(
                    NegativeFilm, SpektrafilmService.DefaultPaperId, composedCube), null,
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                _ => false,
                out EngineCaptureLut? again));
            Assert.Same(composedCube, again!.Value.Rgb);
        }

        [Fact]
        public void ComposeFailureAndMalformedCubesFallBackToFujifier()
        {
            Assert.False(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null, null, null, null, null,
                (_, _, _) => null, _ => false, out EngineCaptureLut? lut));
            Assert.Null(lut);

            var malformed = SpektrafilmLut(NegativeFilm, SpektrafilmService.DefaultPaperId, new float[7]);
            Assert.False(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null, null, null, malformed, null,
                (_, _, _) => null, _ => false, out _));

            // A malformed cache entry never short-circuits a valid compose.
            Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                RenderingEngine.Spektrafilm, null, null, NegativeFilm, null, null, null, malformed, null,
                (film, paper, _) => SpektrafilmLut(film, paper, ChannelSwapCube()), _ => false,
                out EngineCaptureLut? composed));
            Assert.NotNull(composed);
        }

        [Fact]
        public void RecipeRoutingUsesTheSelectionAndTheTrackedCube()
        {
            float[] rgb = ChannelSwapCube();
            var cached = SpektrafilmLut(NegativeFilm, SpektrafilmService.DefaultPaperId, rgb);

            Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                SpektrafilmRecipe(NegativeFilm), null, cached, out EngineCaptureLut? lut));
            Assert.Same(rgb, lut!.Value.Rgb);

            // The Fujifier engine keeps its own capture renderer.
            var fujifier = SpektrafilmRecipe(NegativeFilm);
            fujifier.RenderingEngine = RenderingEngine.Fujifier;
            Assert.False(CameraCaptureEngineRouter.TryResolveLut(
                fujifier, null, cached, out _));
        }

        [Fact]
        public void CaptureGradingIsThePreviewTetrahedralStep()
        {
            float[] rgb = ChannelSwapCube();
            var lut = EngineCaptureLut.From(rgb, N);
            Assert.NotNull(lut);

            byte[] src = Pattern(6, 4);
            var renderer = new EngineCaptureRenderer();
            byte[] capture = renderer.GradeCropped(src, 6, 4, lut!.Value);

            // Preview path: the same sampler the viewfinder runs.
            byte[] preview = new byte[src.Length];
            new FotufilmPreviewRenderer().ApplyToPreviewBgra(src, 6, 4, preview, rgb, N);

            Assert.Equal(preview, capture);
            Assert.Equal(capture, renderer.GradeCropped(src, 6, 4, lut.Value));

            // Channel-swap cube: rendered red comes from source blue and vice versa.
            for (int pixel = 0; pixel < 6 * 4; pixel++)
            {
                int at = pixel * 4;
                Assert.InRange(capture[at + 2], src[at] - 1, src[at] + 1);
                Assert.InRange(capture[at], src[at + 2] - 1, src[at + 2] + 1);
                Assert.Equal(255, capture[at + 3]);
            }
        }

        /// <summary>
        /// Runtime path with the real engine: the native compose fills the capture
        /// cube, routing reuses it without a second compose, and grading a frame
        /// through it matches the preview sampler byte for byte. Silently returns
        /// when the gitignored spektrafilm_ffi native is absent, like the other
        /// native-gated camera tests.
        /// </summary>
        [Fact]
        public void RealEngineComposeFlowsIntoTheCaptureCube()
        {
            if (!TestRequirements.Native(_output, "Spektrafilm", SpektrafilmNative.IsAvailable, SpektrafilmNative.LoadError)) return;

            Assert.True(SpektrafilmService.Instance.TryComposePreviewLut(
                NegativeFilm, SpektrafilmService.DefaultPaperId,
                out SpektrafilmPreviewLut? composed, out string? error), error);
            Assert.NotNull(composed);

            Assert.True(CameraCaptureEngineRouter.TryResolveLut(
                SpektrafilmRecipe(NegativeFilm), null, composed, out EngineCaptureLut? routed));
            Assert.Same(composed!.Rgb, routed!.Value.Rgb);

            byte[] src = Pattern(8, 8);
            byte[] graded = new EngineCaptureRenderer().GradeCropped(src, 8, 8, routed.Value);
            byte[] preview = new byte[src.Length];
            new FotufilmPreviewRenderer().ApplyToPreviewBgra(
                src, 8, 8, preview, composed.Rgb, composed.Dimension);

            Assert.Equal(preview, graded);
            Assert.False(graded.AsSpan().SequenceEqual(src), "the composed look must change the frame");
        }

        [Fact]
        public void FotufilmFacadeGradesIdenticallyToTheSharedEngine()
        {
            var lut = new FotufilmPreviewLut("swap", "{}", false, ChannelSwapCube());
            byte[] src = Pattern(5, 3);

            byte[] viaFacade = new FotufilmCaptureRenderer().GradeCropped(src, 5, 3, lut);
            byte[] viaEngine = new EngineCaptureRenderer().GradeCropped(
                src, 5, 3, EngineCaptureLut.FromFotufilm(lut)!.Value);

            Assert.Equal(viaEngine, viaFacade);
        }

        [Fact]
        public async Task StillCapturePreservesMirrorCropAndQuality()
        {
            string dir = NewTempDirectory();
            try
            {
                string input = Path.Combine(dir, "capture.jpg");
                WriteTwoToneJpeg(input, 16, 12, redLeft: true);

                var renderer = new EngineCaptureRenderer();
                var lut = EngineCaptureLut.From(IdentityCube(), N)!.Value;

                string mirrored = Path.Combine(dir, "mirrored.jpg");
                await renderer.ApplyRecipeToJpegFileAsync(
                    input, mirrored, lut, jpegQuality: 100, mirrorHorizontal: true);

                var (mirrorWidth, mirrorHeight, mirrorBgra) = DecodeBgra(mirrored);
                Assert.Equal(16, mirrorWidth);
                Assert.Equal(12, mirrorHeight);
                ReadPixel(mirrorBgra, mirrorWidth, x: 2, y: 6, out byte lb, out byte lg, out byte lr);
                ReadPixel(mirrorBgra, mirrorWidth, x: 13, y: 6, out byte rb, out byte rg, out byte rr);
                Assert.True(lb > 200 && lr < 40, $"mirrored left is not blue ({lb},{lg},{lr})");
                Assert.True(rb < 40 && rr > 200, $"mirrored right is not red ({rb},{rg},{rr})");

                string square = Path.Combine(dir, "square.jpg");
                await renderer.ApplyRecipeToJpegFileAsync(
                    input, square, lut, jpegQuality: 95, aspectRatio: "1:1");
                var (squareWidth, squareHeight, _) = DecodeBgra(square);
                Assert.Equal(12, squareWidth);
                Assert.Equal(12, squareHeight);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task BurstSamplesEveryFrameFromTheProvidedCubeAndIsDeterministic()
        {
            string dir = NewTempDirectory();
            try
            {
                var recipe = SpektrafilmRecipe(NegativeFilm);
                var lut = EngineCaptureLut.From(ChannelSwapCube(), N)!.Value;
                var frames = new List<CameraBurstFrame>
                {
                    MakeBgraFrame(8, 8, 40, 128, 220),
                    MakeBgraFrame(8, 8, 220, 60, 40),
                    MakeBgraFrame(8, 8, 30, 200, 90)
                };

                var result = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "spektrafilm", dir, jpegQuality: 100,
                    aspectRatio: "1:1",
                    cachedSpektrafilmPreviewLut: SpektrafilmLut(
                        NegativeFilm, SpektrafilmService.DefaultPaperId, lut.Rgb));

                Assert.True(result.Success, result.ErrorMessage);
                Assert.Equal(3, result.Frames.Count);
                Assert.All(result.Frames, frame => Assert.EndsWith(".jpg", frame.Path));

                var renderer = new EngineCaptureRenderer();
                for (int i = 0; i < frames.Count; i++)
                {
                    var frame = frames[i];
                    byte[] source = CameraBurstYuvConverter.ConvertToBgra(frame);
                    byte[] expected = renderer.GradeCropped(source, frame.Width, frame.Height, lut);

                    var (width, height, graded) = DecodeBgra(result.Frames[i].Path);
                    Assert.Equal(8, width);
                    Assert.Equal(8, height);
                    AssertWithin(DecodeUniform(graded, width, height), DecodeUniform(expected, frame.Width, frame.Height), 6);
                }

                // Second run with the same recipe and cube is byte-identical.
                string again = Path.Combine(dir, "again");
                var second = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "spektrafilm", again, jpegQuality: 100,
                    aspectRatio: "1:1",
                    cachedSpektrafilmPreviewLut: SpektrafilmLut(
                        NegativeFilm, SpektrafilmService.DefaultPaperId, lut.Rgb));
                Assert.True(second.Success, second.ErrorMessage);
                for (int i = 0; i < second.Frames.Count; i++)
                {
                    Assert.Equal(File.ReadAllBytes(result.Frames[i].Path),
                        File.ReadAllBytes(second.Frames[i].Path));
                }
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task BurstCubeIsFrozenAtGroupStart()
        {
            string dir = NewTempDirectory();
            try
            {
                var recipe = SpektrafilmRecipe(NegativeFilm);
                var cached = SpektrafilmLut(NegativeFilm, SpektrafilmService.DefaultPaperId, ChannelSwapCube());
                var frames = new List<CameraBurstFrame>
                {
                    MakeBgraFrame(8, 8, 64, 64, 64),
                    MakeBgraFrame(8, 8, 200, 200, 200)
                };

                var frozen = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "frozen", dir, jpegQuality: 100,
                    cachedSpektrafilmPreviewLut: cached);
                var mutated = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "mutated", dir, jpegQuality: 100,
                    cachedSpektrafilmPreviewLut: cached,
                    frameGraded: _ =>
                    {
                        recipe.RenderingEngine = RenderingEngine.Fujifier;
                        recipe.SpektrafilmFilm = "kodak_gold_200";
                    });

                Assert.True(frozen.Success, frozen.ErrorMessage);
                Assert.True(mutated.Success, mutated.ErrorMessage);
                for (int i = 0; i < frames.Count; i++)
                {
                    Assert.Equal(File.ReadAllBytes(frozen.Frames[i].Path),
                        File.ReadAllBytes(mutated.Frames[i].Path));
                }
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task BurstWithoutAUsableCubeFallsBackToFujifier()
        {
            string dir = NewTempDirectory();
            try
            {
                // No film: capture routing keeps the Fujifier renderer.
                var recipe = SpektrafilmRecipe(film: null);
                var frames = new List<CameraBurstFrame> { MakeBgraFrame(8, 8, 100, 120, 140) };

                var result = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "fallback", dir, jpegQuality: 95);

                Assert.True(result.Success, result.ErrorMessage);
                Assert.Single(result.Frames);
                Assert.True(File.Exists(result.Frames[0].Path));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        private static RawEditParameters SpektrafilmRecipe(string? film, string? paper = null) => new()
        {
            RenderingEngine = RenderingEngine.Spektrafilm,
            SpektrafilmFilm = film,
            SpektrafilmPaper = paper,
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot,
            TemperatureKelvin = 5500f,
            DynamicRange = DynamicRangeChoice.Dr100,
            LutStrength = 100f
        };

        private const string TunedDocument =
            "{\"cameraExposureEv\":0.5,\"filmGamma\":1.8,\"printChemistryEnabled\":true,\"printGamma\":1.4}";

        private static SpektrafilmPreviewLut SpektrafilmLut(
            string film, string? paper, float[] rgb, string? optionsKey = null) =>
            new(film, paper, optionsKey ?? SpektrafilmOptions.CreateDefault().CacheKey(), rgb);

        private static FotufilmPreviewLut IdentityFotufilmLut() => new("identity", "{}", false, IdentityCube());

        /// <summary>Blue-major cube that swaps display red and blue.</summary>
        private static float[] ChannelSwapCube()
        {
            var rgb = new float[N * N * N * 3];
            for (int b = 0; b < N; b++)
            for (int g = 0; g < N; g++)
            for (int r = 0; r < N; r++)
            {
                int at = ((b * N + g) * N + r) * 3;
                rgb[at] = b / (float)(N - 1);
                rgb[at + 1] = g / (float)(N - 1);
                rgb[at + 2] = r / (float)(N - 1);
            }
            return rgb;
        }

        private static float[] IdentityCube()
        {
            var rgb = new float[N * N * N * 3];
            for (int b = 0; b < N; b++)
            for (int g = 0; g < N; g++)
            for (int r = 0; r < N; r++)
            {
                int at = ((b * N + g) * N + r) * 3;
                rgb[at] = r / (float)(N - 1);
                rgb[at + 1] = g / (float)(N - 1);
                rgb[at + 2] = b / (float)(N - 1);
            }
            return rgb;
        }

        private static byte[] Pattern(int width, int height)
        {
            byte[] bgra = new byte[width * height * 4];
            for (int pixel = 0; pixel < width * height; pixel++)
            {
                int at = pixel * 4;
                bgra[at] = (byte)(pixel * 7 % 256);
                bgra[at + 1] = (byte)(pixel * 13 % 256);
                bgra[at + 2] = (byte)(pixel * 29 % 256);
                bgra[at + 3] = 255;
            }
            return bgra;
        }

        private static void WriteTwoToneJpeg(string path, int width, int height, bool redLeft)
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var bitmap = new SKBitmap(info);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    bool red = (x < width / 2) == redLeft;
                    byte b = red ? (byte)0 : (byte)255;
                    byte r = red ? (byte)255 : (byte)0;
                    bitmap.SetPixel(x, y, new SKColor(r, 0, b, 255));
                }
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        private static CameraBurstFrame MakeBgraFrame(
            int width, int height, byte red, byte green, byte blue)
        {
            var data = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int at = (y * width + x) * 4;
                    data[at] = blue;
                    data[at + 1] = green;
                    data[at + 2] = red;
                    data[at + 3] = 255;
                }
            }
            return new CameraBurstFrame
            {
                SourceFormat = CameraBurstSourceFormat.Bgra8888,
                Width = width,
                Height = height,
                Y = new CameraBurstPlane(data, width * 4, 4)
            };
        }

        private static (int Width, int Height, byte[] Bgra) DecodeBgra(string path)
        {
            using var codec = SKCodec.Create(path);
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var bitmap = new SKBitmap(info);
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, bitmap.GetPixels()));
            return (codec.Info.Width, codec.Info.Height, bitmap.Bytes);
        }

        private static void ReadPixel(byte[] bgra, int width, int x, int y, out byte b, out byte g, out byte r)
        {
            int at = (y * width + x) * 4;
            b = bgra[at];
            g = bgra[at + 1];
            r = bgra[at + 2];
        }

        private static (int R, int G, int B) DecodeUniform(byte[] bgra, int width, int height)
        {
            Assert.True(bgra.Length >= width * height * 4);
            int at = (height / 2 * width + width / 2) * 4;
            return (bgra[at + 2], bgra[at + 1], bgra[at]);
        }

        private static void AssertWithin((int R, int G, int B) actual, (int R, int G, int B) expected, int tolerance)
        {
            Assert.InRange(actual.R, expected.R - tolerance, expected.R + tolerance);
            Assert.InRange(actual.G, expected.G - tolerance, expected.G + tolerance);
            Assert.InRange(actual.B, expected.B - tolerance, expected.B + tolerance);
        }

        private static string NewTempDirectory()
        {
            string dir = Path.Combine(Path.GetTempPath(), "FujifySpektrafilmCaptureTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
