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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [CollectionDefinition("RenderEngineContract", DisableParallelization = true)]
    public class RenderEngineContractCollection
    {
    }

    [Collection("RenderEngineContract")]
    [Trait("Category", "Fast")]
    public class RenderEngineContractTests : IClassFixture<GcAfterClassFixture>
    {
        [Fact]
        public void Factory_DefaultsToGreyCard()
        {
            string? old = Environment.GetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, null);
                Assert.Equal(RenderEngineKind.GreyCard, RenderEngineFactory.ResolveKind());
                Assert.True(RenderEngineFactory.TryParseKind("fujify", out var fujify));
                Assert.Equal(RenderEngineKind.Fujify, fujify);
                Assert.True(RenderEngineFactory.TryParseKind("GreyCard", out var grey));
                Assert.Equal(RenderEngineKind.GreyCard, grey);
                Assert.False(RenderEngineFactory.TryParseKind("other", out _));
            }
            finally
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, old);
            }
        }

        [Fact]
        public async Task GreyCardSelection_ReportsPreviewWhenNativeIsPresent()
        {
            string? old = Environment.GetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, "GreyCard");
                await using var engine = RenderEngineFactory.Create();
                Assert.Equal(RenderEngineKind.GreyCard, engine.Kind);
                Assert.True(engine.Capabilities.IsAvailable);
                if (GreyCardNative.IsAvailable)
                {
                    Assert.True(engine.Capabilities.SupportsPreview);
                    Assert.Null(engine.Capabilities.FallbackReason);
                    Assert.True(engine.Capabilities.SupportsExport);
                    Assert.True(engine.Capabilities.SupportsRoi);
                    Assert.True(engine.Capabilities.SupportsDraft);
                }
                else
                {
                    Assert.NotNull(engine.Capabilities.FallbackReason);
                    Assert.False(engine.Capabilities.SupportsPreview);
                }

                var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => engine.OpenAsync("missing.raw"));
                Assert.False(string.IsNullOrWhiteSpace(ex.Message));
            }
            finally
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, old);
            }
        }

        [Fact]
        public async Task FujifyAdapter_Contract_OpenPreviewScopesExport()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw))
            {
                return;
            }

            await using var engine = RenderEngineFactory.Create(RenderEngineKind.Fujify);
            Assert.True(engine.Capabilities.IsAvailable);
            Assert.Equal(RenderEngineKind.Fujify, engine.Kind);

            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 320));
            Assert.True(image.Width > 0 && image.Height > 0);
            Assert.True(image.Width <= 320 && image.Height <= 320);
            Assert.False(image.Metadata.HasFullResolution);
            Assert.True(image.Metadata.DisplayWidth <= 320 && image.Metadata.DisplayHeight <= 320);
            Assert.InRange(image.Metadata.AsShotKelvin, 1000f, 15000f);

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.FLog2Flat,
                ExposureEv = 0.1f
            };
            engine.SetEdit(edit);
            var read = engine.GetEdit();
            Assert.Equal(edit.ExposureEv, read.ExposureEv);
            read.ExposureEv = 9f;
            Assert.Equal(edit.ExposureEv, engine.GetEdit().ExposureEv);

            var full = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest());
            Assert.Equal(image.Width * image.Height * 4, full.BgraBytes.Length);
            Assert.Equal(image.Width * image.Height, full.Histogram.Luma.Sum());
            Assert.Equal(image.Width * 4, full.Stride);

            int roiW = Math.Max(8, image.Width / 3);
            int roiH = Math.Max(8, image.Height / 3);
            var roi = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest(RoiX: 4, RoiY: 4, RoiW: roiW, RoiH: roiH));
            Assert.Equal(roiW, roi.Width);
            Assert.Equal(roiH, roi.Height);

            var scope = await engine.ComputeScopesAsync(
                full.BgraBytes, full.Width, full.Height, ScopeKind.Waveform, 120, 60);
            Assert.NotNull(scope);
            Assert.Equal(120, scope!.Width);
            Assert.Equal(60, scope.Height);
            Assert.Equal(120 * 60 * 4, scope.BgraBytes.Length);

            string outDir = Path.Combine(Path.GetTempPath(), $"fujify_contract_{Guid.NewGuid():N}");
            Directory.CreateDirectory(outDir);
            try
            {
                string outJpg = Path.Combine(outDir, "contract.jpg");
                var progress = new CollectingProgress();
                await engine.ExportAsync(raw, outJpg, edit, new PhotoExportSettings
                {
                    Format = PhotoExportFormat.Jpeg,
                    Quality = 85,
                    LongEdge = 320
                }, progress: progress);
                Assert.True(File.Exists(outJpg));
                Assert.True(new FileInfo(outJpg).Length > 0);
                Assert.Contains(progress.Items, p => p.Stage == "decode");
                Assert.Contains(progress.Items, p => p.Stage == "develop");
                Assert.Contains(progress.Items, p => p.Stage == "finish");
                Assert.Contains(progress.Items, p => p.Stage == "encode");
                Assert.True(progress.Items.Select(p => p.Stage).Distinct().Count() >= 4);
            }
            finally
            {
                try { Directory.Delete(outDir, true); } catch { }
            }
        }

        [Fact]
        public async Task FujifyAdapter_PreviewAndScopes_MatchDirectEngine()
        {
            int w = 96;
            int h = 64;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    px[i] = 0.05f + 0.6f * x / w;
                    px[i + 1] = 0.08f + 0.4f * y / h;
                    px[i + 2] = 0.12f;
                }
            }

            var raw = new DecodedLinearRaw(
                px, w, h, [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var direct = new RawPhotoRenderEngine();
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.FLog2Flat,
                ExposureEv = 0.2f
            };

            var expected = direct.Render(raw, edit);
            await using var adapter = new FujifyRenderEngineAdapter(direct);
            using var image = FujifyOpenImage.Wrap(raw);
            var actual = await adapter.RenderPreviewAsync(
                image, edit, 0f, 5500f, 0f, new RenderPreviewRequest());

            Assert.Equal(expected.Width, actual.Width);
            Assert.Equal(expected.Height, actual.Height);
            Assert.True(expected.BgraBytes.SequenceEqual(actual.BgraBytes));
            Assert.True(expected.HistLuma.SequenceEqual(actual.Histogram.Luma));
            Assert.True(expected.HistR.SequenceEqual(actual.Histogram.R));

            var expectedScope = ScopeRenderer.Render(
                expected.BgraBytes, expected.Width, expected.Height, ScopeKind.Parade, 80, 40);
            var actualScope = await adapter.ComputeScopesAsync(
                actual.BgraBytes, actual.Width, actual.Height, ScopeKind.Parade, 80, 40);
            Assert.NotNull(expectedScope);
            Assert.NotNull(actualScope);
            Assert.True(expectedScope!.SequenceEqual(actualScope!.BgraBytes));
        }

        [Fact]
        public async Task FujifyAdapter_Export_MatchesDirectEngine()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw))
            {
                return;
            }

            var direct = new RawPhotoRenderEngine();
            await using var adapter = new FujifyRenderEngineAdapter(direct);
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.FLog2Flat,
                ExposureEv = 0.15f
            };
            var settings = new PhotoExportSettings
            {
                Format = PhotoExportFormat.Png,
                LongEdge = 320,
                ColorSpace = ExportColorSpace.Srgb,
                EmbedProfile = false
            };

            string dir = Path.Combine(Path.GetTempPath(), $"fujify_export_parity_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string a = Path.Combine(dir, "direct.png");
                string b = Path.Combine(dir, "adapter.png");
                await direct.ExportImageAsync(raw, a, edit, settings, 100, 0f);
                await adapter.ExportAsync(raw, b, edit, settings, 100, 0f);
                Assert.True(File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b)));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public void PreviewFrame_RoundTripsRenderedPhotoResult()
        {
            int w = 6;
            int h = 4;
            var bgra = new byte[w * h * 4];
            var hist = new int[256];
            for (int i = 0; i < bgra.Length; i++)
            {
                bgra[i] = (byte)(i * 7);
            }
            hist[10] = w * h;
            var rendered = new RenderedPhotoResult(w, h, bgra, hist, hist, hist, hist);

            var frame = rendered.ToPreviewFrame(new RenderPreviewRequest());
            Assert.Equal(w, frame.Width);
            Assert.Equal(h, frame.Height);
            Assert.Equal(w * 4, frame.Stride);
            Assert.Equal(1.0, frame.Scale);
            Assert.Same(bgra, frame.BgraBytes);
            Assert.Same(hist, frame.Histogram.R);

            var roundTrip = frame.ToRenderedPhotoResult();
            Assert.Equal(w, roundTrip.Width);
            Assert.Equal(h, roundTrip.Height);
            Assert.Same(bgra, roundTrip.BgraBytes);
            Assert.Same(hist, roundTrip.HistLuma);
        }

        [Fact]
        public async Task FujifyAdapter_OpenFullResolution_KeepsTwoResolutions()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw))
            {
                return;
            }

            await using var engine = RenderEngineFactory.Create(RenderEngineKind.Fujify);
            using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(
                DecodeFullResolution: true, DisplayEdge: 320));
            var image = Assert.IsType<FujifyOpenImage>(opened);
            Assert.True(image.HasFullResolution);
            Assert.True(image.Metadata.Width > image.Width);
            Assert.True(image.Metadata.Height > image.Height);
            Assert.True(image.Width <= 320 && image.Height <= 320);
            Assert.Equal(image.Metadata.Width, image.FullPixels.Width);
            Assert.NotSame(image.FullPixels, image.DisplayPixels);

            var frame = await engine.RenderPreviewAsync(
                image,
                new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat },
                0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest());
            Assert.Equal(image.Width, frame.Width);
            Assert.Equal(image.Height, frame.Height);
        }

        [Fact]
        public async Task FujifyAdapter_TransformedPreview_MatchesLegacyPath()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string[] files =
            [
                Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF"),
                Path.Combine(root, "test_files", "Canon-EOS-D60.CRW")
            ];

            foreach (string rawPath in files)
            {
                if (!File.Exists(rawPath))
                {
                    continue;
                }

                var (ok, full, _) = await DngLabNative.DecodeLinearRgbAsync(rawPath, maxEdge: 800);
                if (!ok || full == null)
                {
                    continue;
                }

                var display = RenderSupport.DownsampleLinearRaw(full, 400);
                var image = FujifyOpenImage.Wrap(full, display, hasFullResolution: true, sourcePath: null);
                var engine = new RawPhotoRenderEngine();
                await using var adapter = new FujifyRenderEngineAdapter(engine);
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.FLog2Flat,
                    ExposureEv = 0.1f,
                    Rotation90Steps = 1,
                    FlipHorizontal = true,
                    StraightenAngleDeg = 1.5f,
                    CropLeft = 0.05f,
                    CropTop = 0.07f,
                    CropWidth = 0.8f,
                    CropHeight = 0.7f,
                    CropAspectPreset = CropAspectRatioPreset.Free
                };

                var (asShotK, asShotTint) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(
                    full.WbCoeffs, full.CamToSrgb);

                var legacyDisplay = ImageGeometryTransform.ApplyTransform(
                    RenderSupport.ApplyOpticalLensCorrectionIfEnabled(display, edit),
                    edit, applyCrop: true, CancellationToken.None, applyStraighten: true);
                var expectedDisplay = engine.Render(
                    legacyDisplay, edit, 0f, asShotK, asShotTint, false, CancellationToken.None,
                    isCroppedCanvas: true);
                var actualDisplay = await adapter.RenderPreviewAsync(
                    image, edit, 0f, asShotK, asShotTint,
                    new RenderPreviewRequest(ApplyStraighten: true, UseFullResolution: false));
                Assert.True(expectedDisplay.BgraBytes.SequenceEqual(actualDisplay.BgraBytes),
                    $"{Path.GetFileName(rawPath)}: display preview diverged");

                var legacyFull = ImageGeometryTransform.ApplyTransform(
                    RenderSupport.ApplyOpticalLensCorrectionIfEnabled(full, edit),
                    edit, applyCrop: true, CancellationToken.None, applyStraighten: true);
                var expectedFull = engine.Render(
                    legacyFull, edit, 0f, asShotK, asShotTint, false, CancellationToken.None,
                    isCroppedCanvas: true);
                var actualFull = await adapter.RenderPreviewAsync(
                    image, edit, 0f, asShotK, asShotTint,
                    new RenderPreviewRequest(ApplyStraighten: true, UseFullResolution: true));
                Assert.True(expectedFull.BgraBytes.SequenceEqual(actualFull.BgraBytes),
                    $"{Path.GetFileName(rawPath)}: full preview diverged");

                int cw = Math.Min(160, legacyFull.Width);
                int ch = Math.Min(120, legacyFull.Height);
                int x0 = Math.Max(0, (legacyFull.Width - cw) / 3);
                int y0 = Math.Max(0, (legacyFull.Height - ch) / 3);
                var expectedRoi = engine.RenderRegion(
                    legacyFull, edit, x0, y0, cw, ch, 0f, asShotK, asShotTint, false, CancellationToken.None,
                    isCroppedCanvas: true);
                var actualRoi = await adapter.RenderPreviewAsync(
                    image, edit, 0f, asShotK, asShotTint,
                    new RenderPreviewRequest(RoiX: x0, RoiY: y0, RoiW: cw, RoiH: ch,
                        ApplyStraighten: true, UseFullResolution: true));
                Assert.True(expectedRoi.BgraBytes.SequenceEqual(actualRoi.BgraBytes),
                    $"{Path.GetFileName(rawPath)}: ROI preview diverged");

                int dstW = Math.Max(32, cw / 2);
                int dstH = Math.Max(32, ch / 2);
                var resampled = RenderSupport.ResampleRegionLinearRaw(
                    legacyFull, x0, y0, cw, ch, dstW, dstH);
                var expectedResampled = engine.Render(
                    resampled, edit, 0f, asShotK, asShotTint, false, CancellationToken.None,
                    isCroppedCanvas: true);
                var actualResampled = await adapter.RenderPreviewAsync(
                    image, edit, 0f, asShotK, asShotTint,
                    new RenderPreviewRequest(RoiX: x0, RoiY: y0, RoiW: cw, RoiH: ch,
                        ApplyStraighten: true, UseFullResolution: true,
                        TargetWidth: dstW, TargetHeight: dstH));
                Assert.True(expectedResampled.BgraBytes.SequenceEqual(actualResampled.BgraBytes),
                    $"{Path.GetFileName(rawPath)}: resampled ROI preview diverged");
            }
        }

        [Fact]
        public async Task FujifyAdapter_AlreadyTransformedPreview_SkipsGeometry()
        {
            int w = 40;
            int h = 30;
            float[] px = new float[w * h * 3];
            for (int i = 0; i < px.Length; i++)
            {
                px[i] = 0.1f + (i % 17) * 0.01f;
            }

            var raw = new DecodedLinearRaw(
                px, w, h, [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();
            await using var adapter = new FujifyRenderEngineAdapter(engine);
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.FLog2Flat,
                Rotation90Steps = 1,
                CropLeft = 0.1f,
                CropTop = 0.1f,
                CropWidth = 0.5f,
                CropHeight = 0.5f
            };

            var expected = engine.Render(raw, edit, 0f, 5500f, 0f, false, CancellationToken.None,
                isCroppedCanvas: false);
            var actual = await adapter.RenderPreviewAsync(
                FujifyOpenImage.Wrap(raw),
                edit, 0f, 5500f, 0f,
                new RenderPreviewRequest(
                    IsCroppedCanvas: false,
                    ApplyStraighten: false,
                    ApplyLensCorrection: false,
                    ImageAlreadyTransformed: true));

            Assert.Equal(expected.Width, actual.Width);
            Assert.Equal(expected.Height, actual.Height);
            Assert.True(expected.BgraBytes.SequenceEqual(actual.BgraBytes));
        }

        [Fact]
        public async Task FujifyAdapter_OpenAndBaseLift_MatchDirectDecode()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw))
            {
                return;
            }

            var (ok, direct, error) = await DngLabNative.DecodeLinearRgbAsync(raw, maxEdge: 320);
            Assert.True(ok && direct != null, error);

            await using var engine = RenderEngineFactory.Create(RenderEngineKind.Fujify);
            using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 320));
            var image = Assert.IsType<FujifyOpenImage>(opened);
            Assert.Equal(direct!.Width, image.DisplayPixels.Width);
            Assert.Equal(direct.Height, image.DisplayPixels.Height);
            Assert.True(direct.Pixels.SequenceEqual(image.DisplayPixels.Pixels));
            Assert.Equal(direct.BaselineExposureEv, image.Metadata.BaselineExposureEv);
            Assert.InRange(image.Metadata.AsShotKelvin, 1000f, 15000f);

            float directLift = engine is FujifyRenderEngineAdapter
                ? new RawPhotoRenderEngine().ComputeNormalizedBaseLiftEv(raw, direct, 100)
                : 0f;
            float seamLift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            Assert.Equal(directLift, seamLift);
        }

        [Fact]
        public async Task FujifyAdapter_OfficialLutPreview_MatchesDirect()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw))
            {
                return;
            }

            var lutService = new OfficialLutService();
            if (!lutService.AreAllOfficialLutsInstalled())
            {
                return;
            }

            var (ok, decoded, _) = await DngLabNative.DecodeLinearRgbAsync(raw, maxEdge: 640);
            Assert.True(ok && decoded != null);
            var (k, t) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(decoded!.WbCoeffs, decoded.CamToSrgb);
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.ClassicNegative,
                TemperatureKelvin = k,
                Tint = t,
                ExposureEv = 0.1f
            };

            var engine = new RawPhotoRenderEngine(lutService);
            await using var adapter = new FujifyRenderEngineAdapter(engine);
            using var image = FujifyOpenImage.Wrap(decoded);
            var expected = engine.Render(decoded, edit, 0f, k, t);
            var actual = await adapter.RenderPreviewAsync(
                image, edit, 0f, k, t, new RenderPreviewRequest());
            Assert.True(expected.BgraBytes.SequenceEqual(actual.BgraBytes));
        }

        [Fact]
        public async Task FujifyAdapter_DraftAndLinear_MatchDirectPath()
        {
            int w = 120;
            int h = 90;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    px[i] = 0.05f + 0.7f * x / w;
                    px[i + 1] = 0.1f + 0.5f * y / h;
                    px[i + 2] = 0.2f;
                }
            }

            var raw = new DecodedLinearRaw(
                px, w, h, [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();
            await using var adapter = new FujifyRenderEngineAdapter(engine);
            using var image = FujifyOpenImage.Wrap(raw);
            var edit = new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat, ExposureEv = 0.1f };

            var draftRaw = RenderSupport.DownsampleLinearRaw(raw, 64);
            var expectedDraft = engine.Render(
                draftRaw, edit, 0f, 5500f, 0f, false, CancellationToken.None,
                isInteractiveDraft: true);
            var actualDraft = await adapter.RenderPreviewAsync(
                image, edit, 0f, 5500f, 0f,
                new RenderPreviewRequest(IsInteractiveDraft: true, DraftMaxEdge: 64));
            Assert.True(expectedDraft.BgraBytes.SequenceEqual(actualDraft.BgraBytes));

            var expectedLinear = engine.RenderToDisplaySrgbFloat(
                raw, edit, 0f, 5500f, 0f);
            var actualLinear = await adapter.RenderDisplayLinearAsync(
                image, edit, 0f, 5500f, 0f,
                new RenderPreviewRequest(ApplyLensCorrection: false));
            Assert.NotNull(actualLinear);
            Assert.Equal(w, actualLinear!.Width);
            Assert.Equal(h, actualLinear.Height);
            Assert.True(expectedLinear.SequenceEqual(actualLinear.Rgb));
        }

        [Fact]
        public async Task GreyCardSelection_PreviewPrimary_OtherOperationsFallBack()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw))
            {
                return;
            }

            string? old = Environment.GetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, "GreyCard");
                await using var engine = RenderEngineFactory.Create();
                Assert.Equal(RenderEngineKind.GreyCard, engine.Kind);
                if (GreyCardNative.IsAvailable)
                {
                    Assert.Null(engine.Capabilities.FallbackReason);
                }
                else
                {
                    Assert.Contains("fallback", engine.Capabilities.FallbackReason!, StringComparison.OrdinalIgnoreCase);
                }

                using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 256));
                var edit = new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat };
                var frame = await engine.RenderPreviewAsync(
                    image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                    new RenderPreviewRequest());
                Assert.Equal(image.Width * image.Height * 4, frame.BgraBytes.Length);

                var scope = await engine.ComputeScopesAsync(
                    frame.BgraBytes, frame.Width, frame.Height, ScopeKind.Waveform, 80, 40);
                Assert.NotNull(scope);

                string dir = Path.Combine(Path.GetTempPath(), $"fujify_fallback_{Guid.NewGuid():N}");
                Directory.CreateDirectory(dir);
                try
                {
                    string output = Path.Combine(dir, "fallback.png");
                    await engine.ExportAsync(raw, output, edit, new PhotoExportSettings
                    {
                        Format = PhotoExportFormat.Png,
                        LongEdge = 256,
                        EmbedProfile = false
                    });
                    Assert.True(File.Exists(output));
                    Assert.True(new FileInfo(output).Length > 0);
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, old);
            }
        }

        [Fact]
        public async Task DraftPreview_FirstVsCached_Timing()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(raw))
            {
                return;
            }

            await using var engine = RenderEngineFactory.Create(RenderEngineKind.Fujify);
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(
                DecodeFullResolution: true, DisplayEdge: 1600));
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.FLog2Flat,
                ExposureEv = 0.1f
            };
            var request = new RenderPreviewRequest(
                IsInteractiveDraft: true,
                UseFullResolution: true,
                DraftMaxEdge: 1600);

            var sw = Stopwatch.StartNew();
            var first = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                request);
            long firstMs = sw.ElapsedMilliseconds;

            sw.Restart();
            var second = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                request);
            long secondMs = sw.ElapsedMilliseconds;

            Assert.True(first.BgraBytes.SequenceEqual(second.BgraBytes));
            string path = Path.Combine(Path.GetTempPath(), "fujify_draft_timing.csv");
            File.WriteAllText(path, $"first_ms,second_ms\n{firstMs},{secondMs}\n");
        }

        [Fact]
        public async Task IOpenImage_Dispose_IsIdempotentAndRejected()
        {
            int w = 32;
            int h = 24;
            float[] px = new float[w * h * 3];
            for (int i = 0; i < px.Length; i++)
            {
                px[i] = 0.1f + (i % 13) * 0.01f;
            }

            var raw = new DecodedLinearRaw(
                px, w, h, [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            await using var adapter = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            var image = FujifyOpenImage.Wrap(raw);
            image.Dispose();
            image.Dispose();

            await Assert.ThrowsAsync<ObjectDisposedException>(() =>
                adapter.RenderPreviewAsync(
                    image, new RawEditParameters(), 0f, 5500f, 0f,
                    new RenderPreviewRequest()));
            Assert.Throws<ObjectDisposedException>(() =>
            {
                _ = adapter.GetPreviewSizeAsync(
                    image, new RawEditParameters(), false, true, true);
            });
        }

        [Fact]
        public async Task NativeOpenRenderDispose50_DoesNotGrowUnbounded()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw) || !DngLabNative.IsAvailable)
            {
                return;
            }

            var samples = new List<(string Label, long Managed, long Private)>();
            void Sample(string label)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                samples.Add((label, GC.GetTotalMemory(forceFullCollection: false),
                    Process.GetCurrentProcess().PrivateMemorySize64));
            }

            Sample("start");
            for (int i = 0; i < 50; i++)
            {
                var engine = new RawPhotoRenderEngine();
                await using var adapter = new FujifyRenderEngineAdapter(engine);
                using var image = await adapter.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 640));
                var edit = new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat };
                _ = await adapter.RenderPreviewAsync(
                    image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                    new RenderPreviewRequest());
                if ((i + 1) % 10 == 0)
                {
                    Sample($"after-{i + 1}");
                }
            }

            string path = Path.Combine(Path.GetTempPath(), "fujify_native_leak.csv");
            File.WriteAllLines(path, samples.Select(s => $"{s.Label},{s.Managed},{s.Private}"));
            var first = samples[0];
            var last = samples[^1];
            Assert.True(last.Private - first.Private < 300L * 1024 * 1024,
                $"private bytes grew by {last.Private - first.Private} bytes");
        }

        [Fact]
        public async Task FujifyAdapter_Cancel_AfterCompletedRender_IsSafe()
        {
            await using var engine = RenderEngineFactory.Create(RenderEngineKind.Fujify);
            engine.Cancel();
            await engine.DisposeAsync();
        }

        private sealed class CollectingProgress : IProgress<RenderProgress>
        {
            public List<RenderProgress> Items { get; } = new();
            public void Report(RenderProgress value) => Items.Add(value);
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "test_files")) &&
                    File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }
    }
}