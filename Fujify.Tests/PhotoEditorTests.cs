using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class PhotoEditorTests : IClassFixture<GcAfterClassFixture>
    {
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

        [Fact]
        public void FLog2Encode_ReferencePoints_MatchFujifilmSpec()
        {
            // Per Fujifilm F-Log2 Data Sheet v1.1:
            // 0% reflection -> 0.092864
            // 18% middle gray -> ~0.391
            // 90% white -> ~0.5571
            float black = FLog2ColorPipeline.EncodeFLog2(0f);
            float gray18 = FLog2ColorPipeline.EncodeFLog2(0.18f);
            float white90 = FLog2ColorPipeline.EncodeFLog2(0.90f);

            Assert.InRange(black, 0.092f, 0.0935f);
            Assert.InRange(gray18, 0.388f, 0.394f);
            Assert.InRange(white90, 0.555f, 0.560f);

            // Continuity around cut point 0.000889
            float below = FLog2ColorPipeline.EncodeFLog2(0.000888f);
            float above = FLog2ColorPipeline.EncodeFLog2(0.000890f);
            Assert.InRange(MathF.Abs(above - below), 0f, 0.001f);
        }

        [Fact]
        public void LinearSrgbToFGamut_PreservesD65WhiteAndPrimaries()
        {
            FLog2ColorPipeline.LinearSrgbToFGamut(1f, 1f, 1f, out float fr, out float fg, out float fb);
            Assert.InRange(fr, 0.99999f, 1.00001f);
            Assert.InRange(fg, 0.99999f, 1.00001f);
            Assert.InRange(fb, 0.99999f, 1.00001f);

            FLog2ColorPipeline.LinearSrgbToFGamut(0f, 0f, 0f, out fr, out fg, out fb);
            Assert.Equal(0f, fr);
            Assert.Equal(0f, fg);
            Assert.Equal(0f, fb);
        }

        [Fact]
        public void TetrahedralLutSampling_IdentityCube_IsExact()
        {
            int n = 65;
            float[] data = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            {
                for (int g = 0; g < n; g++)
                {
                    for (int r = 0; r < n; r++)
                    {
                        int idx = ((b * n + g) * n + r) * 3;
                        data[idx] = r / 64f;
                        data[idx + 1] = g / 64f;
                        data[idx + 2] = b / 64f;
                    }
                }
            }

            var lut = new LutCube3D(n, data);
            FLog2ColorPipeline.SampleTetrahedral(lut, 0.25f, 0.61f, 0.83f, out float or, out float og, out float ob);

            Assert.InRange(or, 0.2499f, 0.2501f);
            Assert.InRange(og, 0.6099f, 0.6101f);
            Assert.InRange(ob, 0.8299f, 0.8301f);
        }

        [Fact]
        public void WhiteBalanceMath_BradfordAdaptation_BehavesConsistently()
        {
            float[] identity = WhiteBalanceMath.BuildAdaptationMatrix(5500f, 0f, 5500f, 0f);
            Assert.Equal(1f, identity[0], 4);
            Assert.Equal(1f, identity[4], 4);
            Assert.Equal(1f, identity[8], 4);

            // Warmer target Kelvin should increase Red gain relative to Blue
            float[] warm = WhiteBalanceMath.BuildAdaptationMatrix(5500f, 0f, 7500f, 0f);
            float warmR = warm[0] + warm[1] + warm[2];
            float warmB = warm[6] + warm[7] + warm[8];
            Assert.True(warmR > warmB, $"Expected warmer R ({warmR}) > B ({warmB})");

            // Cooler target Kelvin should increase Blue gain relative to Red
            float[] cool = WhiteBalanceMath.BuildAdaptationMatrix(5500f, 0f, 3500f, 0f);
            float coolR = cool[0] + cool[1] + cool[2];
            float coolB = cool[6] + cool[7] + cool[8];
            Assert.True(coolB > coolR, $"Expected cooler B ({coolB}) > R ({coolR})");
        }

        [Fact]
        public void OfficialLutService_ParseCube_AndRejectTamperedFile()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lut_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("TITLE \"Test\"");
                sb.AppendLine("LUT_3D_SIZE 65");
                for (int i = 0; i < 65 * 65 * 65; i++)
                {
                    sb.AppendLine("0.5 0.5 0.5");
                }
                byte[] bytes = Encoding.ASCII.GetBytes(sb.ToString());
                var parsed = OfficialLutService.ParseCube(bytes);
                Assert.Equal(65, parsed.Size);
                Assert.Equal(65 * 65 * 65 * 3, parsed.Data.Length);

                // Write tampered provia.cube and ensure SHA-256 verification rejects it
                File.WriteAllBytes(Path.Combine(tempDir, "provia.cube"), bytes);
                var svc = new OfficialLutService(tempDir);
                Assert.Throws<InvalidDataException>(() => svc.LoadLut(FilmProfileId.Provia));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void OfficialLutService_RealInstalledLuts_VerifyIfPresent()
        {
            var svc = new OfficialLutService();
            if (!svc.AreAllOfficialLutsInstalled())
            {
                return;
            }

            foreach (var spec in OfficialLutService.OfficialSpecs)
            {
                var cube = svc.LoadLut(spec.Id);
                Assert.Equal(65, cube.Size);
                Assert.Equal(65 * 65 * 65 * 3, cube.Data.Length);
            }
        }

        [Fact]
        public void RenderEngine_SyntheticLinearRaw_AppliesAdjustmentsAndNeutralCompare()
        {
            int w = 64, h = 64;
            float[] px = new float[w * h * 3];
            for (int i = 0; i < w * h; i++)
            {
                px[i * 3] = 0.18f;
                px[i * 3 + 1] = 0.18f;
                px[i * 3 + 2] = 0.18f;
            }
            // Add bright highlight patch (> 1.0 HDR headroom)
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 16; x++)
                {
                    int idx = (y * w + x) * 3;
                    px[idx] = 2.4f;
                    px[idx + 1] = 2.4f;
                    px[idx + 2] = 2.4f;
                }
            }

            var raw = new DecodedLinearRaw(px, w, h, [1f, 1f, 1f, 1f], [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();

            var pBase = new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat };
            var resBase = engine.Render(raw, pBase);
            Assert.Equal(w * h * 4, resBase.BgraBytes.Length);
            // Middle gray 0.18 in F-Log2Flat should be ~0.391 * 255 = ~100
            int centerIdx = (32 * w + 32) * 4;
            Assert.InRange(resBase.BgraBytes[centerIdx], 95, 105);

            var pBright = new RawEditParameters { FilmProfile = FilmProfileId.Neutral, ExposureEv = 1.0f };
            var resBright = engine.Render(raw, pBright);
            var resNeutral = engine.Render(raw, pBright, forceNeutralCompare: true);
            Assert.Equal(resBright.BgraBytes[centerIdx], resNeutral.BgraBytes[centerIdx]);
            Assert.True(resBright.BgraBytes[centerIdx] > resBase.BgraBytes[centerIdx]);
        }

        [Fact]
        public async Task RealRawFiles_DecodeApplyFLog2LutAndExportJpeg()
        {
            string? root = FindRepoRoot();
            if (root == null || !DngLabNative.IsAvailable) return;

            var lutSvc = new OfficialLutService();
            if (!lutSvc.AreAllOfficialLutsInstalled()) return;

            string[] sampleFiles =
            [
                Path.Combine(root, "test_files", "Sony-a7III.ARW"),
                Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF"),
                Path.Combine(root, "test_files", "Canon-EOS-R.CR3"),
                Path.Combine(root, "test_files", "Nikon-Z6.NEF"),
                Path.Combine(root, "test_files", "Ricoh-GR-III.DNG")
            ];

            string outDir = Path.Combine(Path.GetTempPath(), $"fujify_editor_export_{Guid.NewGuid():N}");
            Directory.CreateDirectory(outDir);
            try
            {
                var engine = new RawPhotoRenderEngine(lutSvc);

                foreach (string rawPath in sampleFiles)
                {
                    if (!File.Exists(rawPath)) continue;

                    var (ok, decoded, err) = await DngLabNative.DecodeLinearRgbAsync(rawPath, maxEdge: 800);
                    Assert.True(ok, $"Failed to decode {Path.GetFileName(rawPath)}: {err}");
                    Assert.NotNull(decoded);
                    Assert.True(decoded!.Width > 0 && decoded.Height > 0);
                    Assert.True(decoded.Width <= 800 && decoded.Height <= 800);
                    Assert.True(decoded.Pixels.All(float.IsFinite), $"Non-finite pixels in {Path.GetFileName(rawPath)}");

                    int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(rawPath);
                    float baseLift = RenderSupport.ComputeBaseLiftEv(decoded, dr);
                    var (asShotK, asShotTint) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(decoded.WbCoeffs, decoded.CamToSrgb);
                    Assert.InRange(asShotK, 2000f, 10000f);

                    var editParams = new RawEditParameters
                    {
                        FilmProfile = FilmProfileId.ClassicNegative,
                        TemperatureKelvin = asShotK,
                        Tint = asShotTint,
                        ExposureEv = 0.25f,
                        Contrast = 15f,
                        Highlights = -30f,
                        Shadows = 20f
                    };

                    var rendered = engine.Render(decoded, editParams, baseLift, asShotK, asShotTint);
                    Assert.Equal(decoded.Width * decoded.Height * 4, rendered.BgraBytes.Length);
                    Assert.True(rendered.HistLuma.Sum() == decoded.Width * decoded.Height);

                    if (Path.GetFileName(rawPath) == "Canon-EOS-D60.CRW")
                    {
                        string outJpg = Path.Combine(outDir, "d60_classic_neg.jpg");
                        await engine.ExportImageAsync(rawPath, outJpg, editParams,
                            new PhotoExportSettings { Format = PhotoExportFormat.Jpeg, Quality = 92 },
                            dr);
                        Assert.True(File.Exists(outJpg));
                        using var bmp = SKBitmap.Decode(outJpg);
                        Assert.NotNull(bmp);
                        Assert.True(bmp!.Width > 2000 && bmp.Height > 2000);
                    }
                }
            }
            finally
            {
                try { Directory.Delete(outDir, true); } catch { }
            }
        }

        [Fact]
        public void OfficialLutService_InstallFromZip_ExtractsVerifiesAndRejectsInvalidArchive()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lut_zip_{Guid.NewGuid():N}");
            string targetDir = Path.Combine(tempDir, "installed");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. Corrupt/incomplete archive must be rejected
                string badZip = Path.Combine(tempDir, "bad.zip");
                using (var archive = ZipFile.Open(badZip, ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("GFX_ETERNA55_FLog2_3D-LUT_Ver110/65grid/Provia.cube");
                    using var s = entry.Open();
                    using var w = new StreamWriter(s, Encoding.ASCII);
                    w.Write("not a valid lut");
                }

                var targetSvc = new OfficialLutService(targetDir);
                Assert.Throws<InvalidDataException>(() => targetSvc.InstallFromZipOrFolder(badZip));

                // 2. If real LUTs are installed locally, round-trip pack them into a Fujifilm-style ZIP and verify installation
                var localSvc = new OfficialLutService();
                if (localSvc.AreAllOfficialLutsInstalled())
                {
                    string goodZip = Path.Combine(tempDir, "GFX_ETERNA55_FLog2_3D-LUT_Ver110.zip");
                    using (var archive = ZipFile.Open(goodZip, ZipArchiveMode.Create))
                    {
                        foreach (var spec in OfficialLutService.OfficialSpecs)
                        {
                            string? resolved = localSvc.ResolveLutFilePath(spec.Id);
                            Assert.NotNull(resolved);
                            var entry = archive.CreateEntry(spec.ArchiveEntryPath);
                            using var src = File.OpenRead(resolved!);
                            using var dst = entry.Open();
                            src.CopyTo(dst);
                        }
                    }

                    string installedPath = targetSvc.InstallFromZipOrFolder(goodZip);
                    Assert.Equal(targetDir, installedPath);
                    Assert.True(targetSvc.AreAllOfficialLutsInstalled());
                    foreach (var spec in OfficialLutService.OfficialSpecs)
                    {
                        var cube = targetSvc.LoadLut(spec.Id);
                        Assert.Equal(65, cube.Size);
                    }
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void MainViewModel_EditorNavigationAndCommands_SwitchModesAndOpenFile()
        {
            Localization.LocalizationManager.Instance.SetLanguage("en");
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_vm_nav_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string dummyRaw = Path.Combine(tempDir, "sample.ARW");
                File.WriteAllBytes(dummyRaw, Array.Empty<byte>());

                var settings = new TestSettingsService();
                var vm = new MainViewModel(settingsService: settings);

                Assert.False(vm.IsPhotoEditorActive);
                Assert.NotNull(vm.PhotoEditor);

                vm.SelectEditorModeCommand.Execute(null);
                Assert.True(vm.IsPhotoEditorActive);
                Assert.Contains("F-Log2", vm.HeaderSubtitleText);

                vm.SelectBatchModeCommand.Execute(null);
                Assert.False(vm.IsPhotoEditorActive);

                var fileItem = new FileItem { FilePath = dummyRaw, Status = "Pending" };
                vm.Files.Add(fileItem);
                vm.OpenInPhotoEditorCommand.Execute(fileItem);

                Assert.True(vm.IsPhotoEditorActive);
                Assert.True(vm.PhotoEditor.HasPhotos);
                Assert.Single(vm.PhotoEditor.Photos);
                Assert.Equal(dummyRaw, vm.PhotoEditor.SelectedPhoto?.FilePath);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task PhotoEditorViewModel_RecipeCopyPasteAndReset_WorksInMemory()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_editor_vm_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "shot1.ARW");
                string raw2 = Path.Combine(tempDir, "shot2.RAF");
                File.WriteAllBytes(raw1, Array.Empty<byte>());
                File.WriteAllBytes(raw2, Array.Empty<byte>());

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService());

                vm.OpenPaths([raw1, raw2], selectFirst: true);
                Assert.Equal(2, vm.Photos.Count);
                Assert.NotNull(vm.SelectedPhoto);

                vm.ExposureEv = 1.25f;
                vm.Contrast = 24f;
                vm.Tint = -12f;
                vm.Highlights = -45f;
                vm.DynamicRange = 200;
                vm.Grain = EffectStrength.Strong;

                vm.CopyRecipeCommand.Execute(null);
                vm.ResetAllCommand.Execute(null);
                Assert.Equal(0f, vm.ExposureEv);
                Assert.Equal(0f, vm.Contrast);
                Assert.Equal(0f, vm.Highlights);
                Assert.Equal(100, vm.DynamicRange);
                Assert.Equal(EffectStrength.Off, vm.Grain);

                vm.SelectedPhoto = vm.Photos[1];
                vm.PasteRecipeCommand.Execute(null);
                Assert.Equal(1.25f, vm.ExposureEv, 2);
                Assert.Equal(24f, vm.Contrast, 2);
                Assert.Equal(-12f, vm.Tint, 2);
                Assert.Equal(-45f, vm.Highlights, 2);
                Assert.Equal(200, vm.DynamicRange);
                Assert.Equal(EffectStrength.Strong, vm.Grain);

                vm.ToggleCompareCommand.Execute(null);
                Assert.True(vm.IsComparingOriginal);
                Assert.True(vm.IsFitZoom);
                vm.Zoom100Command.Execute(null);
                Assert.False(vm.IsFitZoom);
                Assert.Equal(1.0, vm.ZoomLevel, 3);
                vm.ZoomFitCommand.Execute(null);
                Assert.True(vm.IsFitZoom);
                Assert.True(vm.IsFullResolutionPreview);

                await Task.CompletedTask;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RenderEngine_CanceledDuringRender_DoesNotThrowAggregateOrObjectDisposed()
        {
            int w = 256, h = 256;
            float[] px = new float[w * h * 3];
            Array.Fill(px, 0.18f);
            var raw = new DecodedLinearRaw(px, w, h, [1f, 1f, 1f, 1f], [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();
            var edit = new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat, ExposureEv = 0.5f, Clarity = 20f };

            using var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();

            var ex = Record.Exception(() => engine.Render(raw, edit, ct: cts.Token));
            Assert.Null(ex);
        }

        [Fact]
        public async Task RealRawFiles_NormalizedBaseLiftEv_ProducesWellExposedDefaultPreview()
        {
            string? root = FindRepoRoot();
            if (root == null || !DngLabNative.IsAvailable) return;

            var lutSvc = new OfficialLutService();
            var engine = new RawPhotoRenderEngine(lutSvc);
            string rafPath = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(rafPath)) return;

            var (ok, dec, _) = await DngLabNative.DecodeLinearRgbAsync(rafPath, maxEdge: 400);
            Assert.True(ok);
            Assert.NotNull(dec);

            int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(rafPath);
            float rawBase = RenderSupport.ComputeBaseLiftEv(dec!, dr);
            float normBase = engine.ComputeNormalizedBaseLiftEv(rafPath, dec!, dr);

            Assert.True(normBase > rawBase + 0.5f, $"Expected positive base normalization for dark RAW, got raw={rawBase}, norm={normBase}");

            var profile = lutSvc.AreAllOfficialLutsInstalled() ? FilmProfileId.Provia : FilmProfileId.FLog2Flat;
            var res = engine.Render(dec!, new RawEditParameters { FilmProfile = profile }, normBase);
            double mean = res.HistLuma.Select((c, i) => (double)c * i).Sum() / (res.Width * res.Height * 255.0);
            Assert.InRange(mean, 0.25, 0.65);
        }

        [Fact]
        public void RenderEngine_LightroomNoiseReduction_ChromaAlwaysActiveAndLuminanceSliderWorks()
        {
            int w = 48, h = 48;
            float[] noisy = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    // Base flat gray 0.18 + alternating checkerboard color & luma noise
                    float baseLuma = x < 24 ? 0.14f : 0.30f; // crisp vertical step edge at x=24!
                    float lumaNoise = ((x + y) % 2 == 0) ? 0.03f : -0.03f;
                    float chromaR = (x % 2 == 0) ? 0.04f : -0.04f;
                    float chromaB = (y % 2 == 0) ? -0.04f : 0.04f;
                    int idx = (y * w + x) * 3;
                    noisy[idx] = Math.Clamp(baseLuma + lumaNoise + chromaR, 0.01f, 1f);
                    noisy[idx + 1] = Math.Clamp(baseLuma + lumaNoise, 0.01f, 1f);
                    noisy[idx + 2] = Math.Clamp(baseLuma + lumaNoise + chromaB, 0.01f, 1f);
                }
            }

            var raw = new DecodedLinearRaw(noisy, w, h, [1f, 1f, 1f, 1f], [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();

            // Neutral Compare turns NR off so we can compare against raw noisy chroma
            var rawCompare = engine.Render(raw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral }, forceNeutralCompare: true);
            var nrZero = engine.Render(raw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral, NoiseReduction = 0f });
            var nrHigh = engine.Render(raw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral, NoiseReduction = 85f });

            static (double chromaSpread, double lumaJitter) MeasureLeftFlatPatch(RenderedPhotoResult r)
            {
                double chromaSum = 0, lumaSum = 0;
                int count = 0;
                for (int y = 6; y < 42; y++)
                {
                    for (int x = 6; x < 18; x++)
                    {
                        int bIdx = (y * r.Width + x) * 4;
                        double b = r.BgraBytes[bIdx];
                        double g = r.BgraBytes[bIdx + 1];
                        double rr = r.BgraBytes[bIdx + 2];
                        chromaSum += Math.Abs(rr - b);

                        int rightIdx = (y * r.Width + x + 1) * 4;
                        double lum1 = 0.2126 * rr + 0.7152 * g + 0.0722 * b;
                        double lum2 = 0.2126 * r.BgraBytes[rightIdx + 2] + 0.7152 * r.BgraBytes[rightIdx + 1] + 0.0722 * r.BgraBytes[rightIdx];
                        lumaSum += Math.Abs(lum1 - lum2);
                        count++;
                    }
                }
                return (chromaSum / count, lumaSum / count);
            }

            var (cRaw, lRaw) = MeasureLeftFlatPatch(rawCompare);
            var (cNr0, lNr0) = MeasureLeftFlatPatch(nrZero);
            var (cNr85, lNr85) = MeasureLeftFlatPatch(nrHigh);

            // Always-active Chroma NR must slash chroma speckles significantly even at NoiseReduction=0
            Assert.True(cNr0 < cRaw * 0.45, $"Expected Chroma NR to reduce chroma noise (raw={cRaw:F2}, nr0={cNr0:F2})");
            // While keeping luminance noise untouched until slider > 0
            Assert.True(lNr0 > lRaw * 0.80, $"Expected luma noise preserved at NR=0 (raw={lRaw:F2}, nr0={lNr0:F2})");
            // Higher Luminance NR slider must substantially reduce luma noise while keeping sharp vertical step edge
            Assert.True(lNr85 < lNr0 * 0.55, $"Expected Luminance NR slider to smooth luma noise (nr0={lNr0:F2}, nr85={lNr85:F2})");
            Assert.True(cNr85 < cRaw * 0.45);
        }

        [Fact]
        public void RenderEngine_RenderRegion_MatchesFullRenderSeamlessly()
        {
            int w = 128, h = 128;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 3;
                    px[idx] = 0.10f + 0.25f * (x / (float)w);
                    px[idx + 1] = 0.15f + 0.15f * (y / (float)h);
                    px[idx + 2] = 0.20f;
                }
            }

            var raw = new DecodedLinearRaw(px, w, h, [1f, 1f, 1f, 1f], [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.FLog2Flat,
                ExposureEv = 0.35f,
                NoiseReduction = 40f,
                Clarity = 30f,
                Sharpness = 35f,
                Vignette = -50f,
                Grain = EffectStrength.Weak
            };

            var full = engine.Render(raw, edit);
            int rx = 36, ry = 36, rw = 52, rh = 48;
            var region = engine.RenderRegion(raw, edit, rx, ry, rw, rh);

            Assert.Equal(rw, region.Width);
            Assert.Equal(rh, region.Height);

            int maxDiff = 0;
            for (int y = 0; y < rh; y++)
            {
                for (int x = 0; x < rw; x++)
                {
                    int fIdx = ((ry + y) * w + (rx + x)) * 4;
                    int rIdx = (y * rw + x) * 4;
                    maxDiff = Math.Max(maxDiff, Math.Abs(full.BgraBytes[fIdx] - region.BgraBytes[rIdx]));
                    maxDiff = Math.Max(maxDiff, Math.Abs(full.BgraBytes[fIdx + 1] - region.BgraBytes[rIdx + 1]));
                    maxDiff = Math.Max(maxDiff, Math.Abs(full.BgraBytes[fIdx + 2] - region.BgraBytes[rIdx + 2]));
                }
            }

            // Box blur radius and vignetting/grain coordinates with 32px halo match identically (<= 1 LSB rounding)
            Assert.True(maxDiff <= 1, $"ROI render diverged from full render by {maxDiff}");
        }

        [Fact]
        public void PhotoEditorViewModel_ModesAndUndoRedoReset_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_modes_undo_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "recipe_test.ARW");
                File.WriteAllBytes(raw1, Array.Empty<byte>());

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService());

                vm.OpenPaths([raw1], selectFirst: true);
                Assert.True(vm.IsFullEditorMode);
                Assert.False(vm.IsFilmRecipeMode);
                Assert.False(vm.CanUndo);
                Assert.False(vm.CanRedo);

                // Switch to Film Recipe mode and verify stepped Fuji controls sync cleanly
                vm.SetEditorModeCommand.Execute("FilmRecipe");
                Assert.True(vm.IsFilmRecipeMode);
                Assert.False(vm.IsFullEditorMode);
                Assert.All(vm.VisibleFilmOptions, opt => Assert.True(opt.RequiresOfficialLut));

                vm.FujiHighlightTone = -1.5; // maps to -37.5 Highlights
                Assert.Equal(-37.5f, vm.Highlights, 1);

                vm.FujiShadowTone = 2.0; // Fuji +2 shadow = deeper shadows (-50 Shadows)
                Assert.Equal(-50f, vm.Shadows, 1);

                vm.WbShiftRed = 3;
                vm.WbShiftBlue = -4;
                Assert.True(vm.CanUndo);

                // Reset All must clear all edits AND be undoable via Undo (Ctrl+Z)
                vm.ResetAllCommand.Execute(null);
                Assert.Equal(0, vm.WbShiftRed);
                Assert.Equal(0, vm.WbShiftBlue);
                Assert.Equal(0f, vm.Highlights);
                Assert.Equal(0f, vm.Shadows);
                Assert.True(vm.CanUndo);

                // Ctrl+Z Undo restores pre-Reset state
                vm.UndoCommand.Execute(null);
                Assert.Equal(3, vm.WbShiftRed);
                Assert.Equal(-4, vm.WbShiftBlue);
                Assert.Equal(-37.5f, vm.Highlights, 1);
                Assert.Equal(-50f, vm.Shadows, 1);
                Assert.True(vm.CanRedo);

                // Redo re-applies Reset
                vm.RedoCommand.Execute(null);
                Assert.Equal(0, vm.WbShiftRed);
                Assert.Equal(0f, vm.Highlights);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ToneCurve_MonotonicSplineAndRenderEngine_AppliesMasterAndChannelCurves()
        {
            // S-curve: shadows pulled down, highlights lifted, strictly monotonic
            var sCurve = new ToneCurvePoint[]
            {
                new(0f, 0f),
                new(0.25f, 0.14f),
                new(0.75f, 0.86f),
                new(1f, 1f)
            };

            float[] lut = RenderSupport.BuildToneCurveLut1D(sCurve);
            Assert.Equal(1025, lut.Length);
            Assert.Equal(0f, lut[0], 4);
            Assert.Equal(1f, lut[^1], 4);
            Assert.True(lut[256] < 0.25f);
            Assert.True(lut[768] > 0.75f);
            for (int i = 1; i < lut.Length; i++)
            {
                Assert.True(lut[i] >= lut[i - 1] - 1e-5f, $"LUT non-monotonic at index {i}");
            }

            // Render synthetic gray patch with Red channel boost + neutral compare check
            const int w = 16, h = 16;
            var pixels = new float[w * h * 3];
            for (int i = 0; i < w * h; i++)
            {
                pixels[i * 3] = 0.18f;
                pixels[i * 3 + 1] = 0.18f;
                pixels[i * 3 + 2] = 0.18f;
            }
            var raw = new DecodedLinearRaw(
                pixels, w, h,
                [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f, 1, false);

            var engine = new RawPhotoRenderEngine(new OfficialLutService(Path.Combine(Path.GetTempPath(), $"missing_luts_{Guid.NewGuid():N}")));
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                CurveRed = [new(0f, 0f), new(0.5f, 0.8f), new(1f, 1f)]
            };

            var neutralRef = engine.Render(raw, edit, baseLiftEv: 0f, asShotKelvin: 5500f, asShotTint: 0f, forceNeutralCompare: true);
            var curved = engine.Render(raw, edit, baseLiftEv: 0f, asShotKelvin: 5500f, asShotTint: 0f, forceNeutralCompare: false);

            int midIdx = ((h / 2) * w + (w / 2)) * 4;
            // BGRA layout: [0]=B, [1]=G, [2]=R
            Assert.True(curved.BgraBytes[midIdx + 2] > curved.BgraBytes[midIdx]);
            Assert.True(curved.BgraBytes[midIdx + 2] > neutralRef.BgraBytes[midIdx + 2]);
        }

        [Fact]
        public void LensfunNative_SearchMatchAndManualCorrection_TransformsPixelsCleanly()
        {
            var profiles = DngLabNative.SearchLensfunProfiles("35mm", "Sony");
            Assert.NotEmpty(profiles);

            // Fuzzy camera + lens match from bundled Lensfun database
            var first = profiles[0];
            var match = DngLabNative.MatchLensfunProfile("Sony", "ILCE-7M3", first.Model);
            Assert.True(match.CropFactor >= 0.99f);
            Assert.True(match.Matched);
            Assert.Equal(first.Model, match.LensModel);

            // Uniform gray patch for vignette gain verification without grid interpolation aliasing
            const int w = 64, h = 64;
            var pixels = new float[w * h * 3];
            Array.Fill(pixels, 0.35f);
            var raw = new DecodedLinearRaw(
                pixels, w, h,
                [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f, 1, false);

            var edit = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Manual,
                LensCropFactor = 1.0f,
                LensFocalLengthMm = 35f,
                LensAperture = 2.8f,
                LensManualDistortion = 55f,
                LensManualVignette = 70f,
                LensConstrainCrop = true
            };

            var corrected = RenderSupport.ApplyOpticalLensCorrectionIfEnabled(raw, edit);
            Assert.Equal(w, corrected.Width);
            Assert.Equal(h, corrected.Height);
            Assert.NotSame(raw.Pixels, corrected.Pixels);

            // Corner pixel should be brightened by positive manual vignette compensation while center stays close to baseline
            float cornerBefore = raw.Pixels[0];
            float cornerAfter = corrected.Pixels[0];
            int centerIdx = ((h / 2) * w + (w / 2)) * 3;
            Assert.True(float.IsFinite(cornerAfter) && cornerAfter >= 0f);
            Assert.True(cornerAfter > cornerBefore + 0.05f, $"Expected brightened corner, before={cornerBefore}, after={cornerAfter}");
            Assert.InRange(corrected.Pixels[centerIdx], 0.33f, 0.37f);

            // Auto profile application test
            var autoEdit = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Auto,
                LensProfileMaker = match.LensMaker,
                LensProfileModel = match.LensModel,
                LensCropFactor = match.CropFactor,
                LensFocalLengthMm = 35f,
                LensAperture = 2.8f,
                LensFixDistortion = true,
                LensFixChromaticAberration = true,
                LensFixVignetting = true,
                LensConstrainCrop = true
            };
            var autoCorrected = RenderSupport.ApplyOpticalLensCorrectionIfEnabled(raw, autoEdit);
            Assert.Equal(w, autoCorrected.Width);
            Assert.Equal(h, autoCorrected.Height);
        }

        [Fact]
        public void PhotoEditorViewModel_HistogramVisibility_CurveChannels_AndLensModes_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_curve_lens_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "test.ARW");
                File.WriteAllBytes(raw1, Array.Empty<byte>());

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService());

                vm.OpenPaths([raw1], selectFirst: true);

                // Histogram follows Full Editor mode only
                Assert.True(vm.IsFullEditorMode);
                vm.SetEditorModeCommand.Execute("FilmRecipe");
                Assert.False(vm.IsFullEditorMode);
                vm.SetEditorModeCommand.Execute("FullEditor");
                Assert.True(vm.IsFullEditorMode);

                // Tone Curve channel selection, point mutation, Undo, Reset
                Assert.True(vm.IsCurveRgb);
                vm.SetCurveChannelCommand.Execute("Blue");
                Assert.True(vm.IsCurveBlue);
                Assert.False(vm.IsCurveRgb);

                vm.UpdateActiveCurvePoints([new(0f, 0f), new(0.5f, 0.72f), new(1f, 1f)]);
                Assert.Equal(3, vm.ActiveCurvePoints.Count);
                Assert.True(vm.CanUndo);

                vm.ResetCurveCommand.Execute(null);
                Assert.Equal(2, vm.ActiveCurvePoints.Count);

                vm.UndoCommand.Execute(null);
                Assert.Equal(3, vm.ActiveCurvePoints.Count);

                // Lens correction modes & Lensfun search (defaults to Auto)
                Assert.True(vm.IsLensAuto);
                Assert.True(vm.IsLensEnabled);
                vm.SetLensCorrectionModeCommand.Execute("Off");
                Assert.True(vm.IsLensOff);
                Assert.False(vm.IsLensEnabled);
                vm.SetLensCorrectionModeCommand.Execute("Manual");
                Assert.True(vm.IsLensManual);
                Assert.True(vm.IsLensEnabled);

                vm.LensProfileSearchQuery = "Sigma";
                Assert.NotEmpty(vm.FilteredLensProfiles);
                vm.SelectedLensProfile = vm.FilteredLensProfiles[0];
                Assert.Equal(vm.FilteredLensProfiles[0].Model, vm.SelectedPhoto!.EditParameters.LensProfileModel);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void PreferencesEditorTab_CompactViewSetting_SavesAndUpdatesPhotoEditorViewModel()
        {
            Localization.LocalizationManager.Instance.SetLanguage("en");
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_compact_pref_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var settingsService = new SettingsService(settingsPath);
                Assert.False(settingsService.Settings.EditorCompactView);

                var mainVm = new MainViewModel(settingsService: settingsService);
                Assert.False(mainVm.PhotoEditor.IsCompactView);

                var prefVm = new PreferencesViewModel(settingsService);
                Assert.False(prefVm.IsEditorTabSelected);
                prefVm.SelectEditorTabCommand.Execute(null);
                Assert.True(prefVm.IsEditorTabSelected);
                Assert.Equal("Editor", prefVm.CurrentSectionTitle);

                prefVm.EditorCompactView = true;
                prefVm.SaveCommand.Execute(null);

                Assert.True(settingsService.Settings.EditorCompactView);

                // Reloading settings from disk preserves EditorCompactView
                var reloaded = new SettingsService(settingsPath);
                Assert.True(reloaded.Settings.EditorCompactView);

                // MainViewModel.RefreshSettings updates PhotoEditor.IsCompactView immediately
                mainVm.RefreshSettings();
                Assert.True(mainVm.PhotoEditor.IsCompactView);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void SliderDoubleClickDefaultResolver_MapsStandardAndAsShotTags()
        {
            Assert.Equal(0.0, Views.PhotoEditorView.ResolveSliderDefaultValue(null, 4850.0, -7.0));
            Assert.Equal(100.0, Views.PhotoEditorView.ResolveSliderDefaultValue("100", 4850.0, -7.0));
            Assert.Equal(95.0, Views.PhotoEditorView.ResolveSliderDefaultValue("95", 4850.0, -7.0));
            Assert.Equal(4850.0, Views.PhotoEditorView.ResolveSliderDefaultValue("AsShotK", 4850.0, -7.0));
            Assert.Equal(-7.0, Views.PhotoEditorView.ResolveSliderDefaultValue("AsShotTint", 4850.0, -7.0));
        }

        [Fact]
        public void FilmSimulationDropdownAndMiniatureBrowser_DownsamplesAndSyncsSelection()
        {
            const int srcW = 320, srcH = 200;
            var pixels = new float[srcW * srcH * 3];
            for (int i = 0; i < srcW * srcH; i++)
            {
                pixels[i * 3] = 0.4f;
                pixels[i * 3 + 1] = 0.25f;
                pixels[i * 3 + 2] = 0.1f;
            }
            var srcRaw = new DecodedLinearRaw(
                pixels, srcW, srcH,
                [1f, 1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f, 1, false);

            var tiny = RenderSupport.DownsampleLinearRaw(srcRaw, maxEdge: 112);
            Assert.Equal(112, tiny.Width);
            Assert.Equal(70, tiny.Height);
            Assert.InRange(tiny.Pixels[0], 0.39f, 0.41f);
            Assert.InRange(tiny.Pixels[1], 0.24f, 0.26f);
            Assert.InRange(tiny.Pixels[2], 0.09f, 0.11f);

            var vm = new PhotoEditorViewModel(
                new TestDialogService(),
                new ThumbnailService(),
                new MetadataService());

            Assert.NotNull(vm.SelectedFilmOption);
            Assert.False(vm.IsFilmBrowserExpanded);

            vm.IsFilmBrowserExpanded = true;
            Assert.True(vm.IsFilmBrowserExpanded);

            var neutralOpt = vm.FilmOptions.First(o => o.Id == FilmProfileId.Neutral);
            vm.SelectedFilmOption = neutralOpt;
            Assert.Equal(FilmProfileId.Neutral, vm.FilmProfile);
            Assert.Equal(FilmProfileId.Neutral, vm.SelectedFilmOption?.Id);

            vm.FilmProfile = FilmProfileId.FLog2Flat;
            Assert.Equal(FilmProfileId.FLog2Flat, vm.SelectedFilmOption?.Id);
        }

        [Fact]
        public void MainViewModel_RemembersLastOpenWorkspace_AcrossRestart()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_last_view_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var settings1 = new SettingsService(settingsPath);
                var vm1 = new MainViewModel(settingsService: settings1);
                Assert.False(vm1.IsPhotoEditorActive);

                // Switch to Editor mode -> persisted as "Editor"
                vm1.SelectEditorModeCommand.Execute(null);
                Assert.True(vm1.IsPhotoEditorActive);
                Assert.Equal("Editor", settings1.Settings.LastWorkspaceMode);

                // Relaunch with fresh SettingsService + MainViewModel -> opens in Editor view
                var settings2 = new SettingsService(settingsPath);
                var vm2 = new MainViewModel(settingsService: settings2);
                Assert.True(vm2.IsPhotoEditorActive);

                // Switch back to Batch/Convert view -> persisted as "Batch"
                vm2.SelectBatchModeCommand.Execute(null);
                Assert.False(vm2.IsPhotoEditorActive);

                var settings3 = new SettingsService(settingsPath);
                var vm3 = new MainViewModel(settingsService: settings3);
                Assert.False(vm3.IsPhotoEditorActive);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void SavedRecipes_SaveApplyPersistAndDelete_WorksLikeLightroomPresets()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_saved_recipes_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                string raw1 = Path.Combine(tempDir, "shot1.ARW");
                string raw2 = Path.Combine(tempDir, "shot2.RAF");
                File.WriteAllBytes(raw1, Array.Empty<byte>());
                File.WriteAllBytes(raw2, Array.Empty<byte>());

                var settings1 = new SettingsService(settingsPath);
                var vm1 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings1);

                vm1.OpenPaths([raw1, raw2], selectFirst: true);
                vm1.ExposureEv = 0.8f;
                vm1.Contrast = 30f;
                vm1.Saturation = -15f;
                vm1.FilmProfile = FilmProfileId.Neutral;

                vm1.ToggleSaveRecipePromptCommand.Execute(null);
                Assert.True(vm1.IsSaveRecipePromptOpen);
                vm1.NewRecipeName = "Muted Mood";
                vm1.ConfirmSaveRecipeCommand.Execute(null);

                Assert.False(vm1.IsSaveRecipePromptOpen);
                Assert.Single(vm1.SavedRecipes);
                Assert.Equal("Muted Mood", vm1.SavedRecipes[0].Name);
                Assert.True(vm1.SavedRecipes[0].IsActive);

                // Reload in fresh SettingsService + ViewModel -> saved recipe is persisted
                var settings2 = new SettingsService(settingsPath);
                var vm2 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings2);

                Assert.Single(vm2.SavedRecipes);
                Assert.Equal("Muted Mood", vm2.SavedRecipes[0].Name);

                vm2.OpenPaths([raw2], selectFirst: true);
                vm2.SelectedPhoto!.AsShotKelvin = 4900f;
                vm2.SelectedPhoto!.AsShotTint = 4f;

                // Applying preset updates look, preserves photo's AsShot WB, and supports Undo
                vm2.ApplySavedRecipeCommand.Execute(vm2.SavedRecipes[0]);
                Assert.Equal(0.8f, vm2.ExposureEv, 2);
                Assert.Equal(30f, vm2.Contrast, 2);
                Assert.Equal(-15f, vm2.Saturation, 2);
                Assert.Equal(FilmProfileId.Neutral, vm2.FilmProfile);
                Assert.Equal(4900f, vm2.TemperatureKelvin, 1);
                Assert.True(vm2.CanUndo);

                vm2.UndoCommand.Execute(null);
                Assert.Equal(0f, vm2.ExposureEv, 2);
                Assert.Equal(0f, vm2.Contrast, 2);

                // Deleting preset removes it and persists removal
                vm2.DeleteSavedRecipeCommand.Execute(vm2.SavedRecipes[0]);
                Assert.Empty(vm2.SavedRecipes);

                var settings3 = new SettingsService(settingsPath);
                Assert.Empty(settings3.Settings.SavedRecipes);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void PhotoCatalogService_AdaptsCrossPlatformPathsAndPersistsEdits()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_catalog_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // Cross-platform default path resolves cleanly for active OS
                string defaultPath = PhotoCatalogService.GetDefaultCatalogFilePath();
                Assert.EndsWith("editor-catalog.json", defaultPath, StringComparison.OrdinalIgnoreCase);

                // Cross-platform path normalization & mount-root stripping
                Assert.Equal("Trips/Japan/DSC0001.ARW",
                    PhotoCatalogService.ExtractVolumeRelativePath(@"D:\Trips\Japan\DSC0001.ARW"));
                Assert.Equal("Trips/Japan/DSC0001.ARW",
                    PhotoCatalogService.ExtractVolumeRelativePath("/Volumes/SDCard/Trips/Japan/DSC0001.ARW"));
                Assert.Equal("Trips/Japan/DSC0001.ARW",
                    PhotoCatalogService.ExtractVolumeRelativePath("/media/alice/SDCard/Trips/Japan/DSC0001.ARW"));
                Assert.Equal("Trips/Japan/DSC0001.ARW",
                    PhotoCatalogService.ExtractVolumeRelativePath("/storage/emulated/0/Trips/Japan/DSC0001.ARW"));

                string userPic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "sample.RAF");
                Assert.Equal("~/Pictures/sample.RAF", PhotoCatalogService.NormalizePortablePath(userPic));

                // Save edits via PhotoEditorViewModel + custom SettingsService -> persisted in editor-catalog.json
                string settingsPath = Path.Combine(tempDir, "settings.json");
                string photoDir = Path.Combine(tempDir, "Shoot2026");
                Directory.CreateDirectory(photoDir);
                string photoPath = Path.Combine(photoDir, "DSC0042.ARW");
                File.WriteAllBytes(photoPath, new byte[128]);

                var settings1 = new SettingsService(settingsPath);
                var vm1 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings1);

                vm1.OpenPaths([photoPath], selectFirst: true);
                vm1.ExposureEv = 1.4f;
                vm1.Contrast = 28f;
                vm1.Saturation = -12f;
                vm1.UpdateActiveCurvePoints([new(0f, 0f), new(0.5f, 0.68f), new(1f, 1f)]);
                vm1.CatalogService.FlushSave();

                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");
                Assert.True(File.Exists(catalogPath));

                // Reopen in fresh ViewModel -> edits auto-restored from catalog
                var settings2 = new SettingsService(settingsPath);
                var vm2 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings2);

                vm2.OpenPaths([photoPath], selectFirst: true);
                Assert.Equal(1.4f, vm2.ExposureEv, 2);
                Assert.Equal(28f, vm2.Contrast, 2);
                Assert.Equal(-12f, vm2.Saturation, 2);
                Assert.Equal(3, vm2.SelectedPhoto!.EditParameters.CurveRgb.Count);
                Assert.True(vm2.SelectedPhoto.HasRestoredFromCatalog);

                // Cross-platform lookup: catalog saved with a Linux/macOS path resolves on Windows by VolumeRelativePath + size
                string crossCatalogPath = Path.Combine(tempDir, "cross-catalog.json");
                File.WriteAllText(crossCatalogPath, """
                {
                  "FormatVersion": 1,
                  "LastPlatform": "macOS",
                  "Entries": [
                    {
                      "PortablePath": "/Volumes/CameraCard/Shoot2026/DSC0042.ARW",
                      "VolumeRelativePath": "Shoot2026/DSC0042.ARW",
                      "FileName": "DSC0042.ARW",
                      "FileSizeBytes": 128,
                      "LastPlatform": "macOS",
                      "EditParameters": {
                        "ExposureEv": -0.75,
                        "Clarity": 22.0
                      }
                    }
                  ]
                }
                """);

                var crossCatalog = new PhotoCatalogService(crossCatalogPath);
                Assert.True(crossCatalog.TryGetParameters(photoPath, out var crossParams));
                Assert.NotNull(crossParams);
                Assert.Equal(-0.75f, crossParams!.ExposureEv, 2);
                Assert.Equal(22f, crossParams.Clarity, 2);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ToneCurveControl_MeasureOverride_EnforcesSquareAspectRatio()
        {
            var ctrl = new Fujify.Views.ToneCurveControl();
            ctrl.Measure(new Avalonia.Size(264, 500));
            Assert.Equal(264, ctrl.DesiredSize.Width, 1);
            Assert.Equal(264, ctrl.DesiredSize.Height, 1);
        }

        [Fact]
        public void ImageExportEncoders_Tiff16_And_JpegAuthor_WriteExpectedHeadersAndMetadata()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_enc_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. 16-bit RGB TIFF with Author (Artist tag)
                string tiffPath = Path.Combine(tempDir, "sample.tif");
                float[] rgb = new float[]
                {
                    1.0f, 0.0f, 0.0f,  0.0f, 1.0f, 0.0f,
                    0.0f, 0.0f, 1.0f,  0.5f, 0.5f, 0.5f
                };
                ImageExportEncoders.WriteRgb16Tiff(rgb, 2, 2, tiffPath, "Henri Cartier-Bresson");
                Assert.True(File.Exists(tiffPath));
                byte[] tiffBytes = File.ReadAllBytes(tiffPath);
                Assert.True(tiffBytes.Length > 32);
                Assert.Equal((byte)'I', tiffBytes[0]);
                Assert.Equal((byte)'I', tiffBytes[1]);
                Assert.Equal(42, BitConverter.ToUInt16(tiffBytes, 2));
                string asciiContent = System.Text.Encoding.ASCII.GetString(tiffBytes);
                Assert.Contains("Henri Cartier-Bresson", asciiContent);

                // 2. JPEG EXIF Author injection
                using var bmp = new SkiaSharp.SKBitmap(4, 4);
                bmp.Erase(new SkiaSharp.SKColor(120, 180, 90));
                using var img = SkiaSharp.SKImage.FromBitmap(bmp);
                using var encoded = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                byte[] withAuthor = ImageExportEncoders.InjectJpegExifAuthor(encoded.ToArray(), "Vivian Maier");
                Assert.Equal(0xFF, withAuthor[0]);
                Assert.Equal(0xD8, withAuthor[1]);
                Assert.Equal(0xFF, withAuthor[2]);
                Assert.Equal(0xE1, withAuthor[3]);
                string jpegAscii = System.Text.Encoding.ASCII.GetString(withAuthor);
                Assert.Contains("Exif\0\0", jpegAscii);
                Assert.Contains("Vivian Maier", jpegAscii);

                using var decodedBack = SkiaSharp.SKBitmap.Decode(withAuthor);
                Assert.NotNull(decodedBack);
                Assert.Equal(4, decodedBack!.Width);
                Assert.Equal(4, decodedBack.Height);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ImageExportEncoders_EncodeHeic_WritesValidContainerOnWindows()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_heic_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string heicPath = Path.Combine(tempDir, "sample.heic");
                int w = 16;
                int h = 16;
                byte[] rgba = new byte[w * h * 4];
                for (int i = 0; i < rgba.Length; i += 4)
                {
                    rgba[i] = 200;
                    rgba[i + 1] = 110;
                    rgba[i + 2] = 60;
                    rgba[i + 3] = 255;
                }

                ImageExportEncoders.EncodeHeic(rgba, w, h, 90, heicPath, "Fujifier Author");
                Assert.True(File.Exists(heicPath));
                byte[] bytes = File.ReadAllBytes(heicPath);
                Assert.True(bytes.Length > 32);
                string boxType = System.Text.Encoding.ASCII.GetString(bytes, 4, 4);
                Assert.Equal("ftyp", boxType);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void EditorExportSettings_PersistInPreferences_AndSyncToPhotoEditorModal()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_expset_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsSvc = new TestSettingsService();
                var prefs = new PreferencesViewModel(settingsSvc, dialogService: new TestDialogService());

                prefs.EditorExportFormat = "Tiff";
                prefs.EditorExportQuality = 88;
                prefs.EditorExportAuthor = "Fan Ho";
                prefs.EditorExportToSameFolder = false;
                prefs.EditorExportFolder = tempDir;
                prefs.EditorPostExportAction = "OpenFolder";
                prefs.SaveCommand.Execute(null);

                Assert.Equal("Tiff", settingsSvc.Settings.EditorExportFormat);
                Assert.Equal(88, settingsSvc.Settings.EditorExportQuality);
                Assert.Equal("Fan Ho", settingsSvc.Settings.EditorExportAuthor);
                Assert.False(settingsSvc.Settings.EditorExportToSameFolder);
                Assert.Equal(tempDir, settingsSvc.Settings.EditorExportFolder);
                Assert.Equal("OpenFolder", settingsSvc.Settings.EditorPostExportAction);

                string catalogPath = Path.Combine(tempDir, "catalog.json");
                var editor = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settingsSvc,
                    catalogService: new PhotoCatalogService(catalogPath, persistToDisk: false));

                Assert.Equal(PhotoExportFormat.Tiff, editor.ExportFormat);
                Assert.True(editor.IsExportFormatTiff);
                Assert.False(editor.IsLossyExportFormat);
                Assert.Equal(88, editor.ExportJpegQuality);
                Assert.Equal("Fan Ho", editor.ExportAuthor);
                Assert.False(editor.ExportToSameFolder);
                Assert.True(editor.IsCustomExportFolder);
                Assert.Equal(tempDir, editor.ExportFolder);
                Assert.Equal(EditorPostExportAction.OpenFolder, editor.PostExportAction);

                editor.SetExportFormatCommand.Execute("Heic");
                Assert.True(editor.IsExportFormatHeic);
                Assert.True(editor.IsLossyExportFormat);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RawEditParameters_DefaultsToAutoLensCorrection()
        {
            var p = new RawEditParameters();
            Assert.Equal(LensCorrectionMode.Auto, p.LensCorrectionMode);

            p.LensCorrectionMode = LensCorrectionMode.Off;
            p.ResetAdjustments();
            Assert.Equal(LensCorrectionMode.Auto, p.LensCorrectionMode);
        }

        [Fact]
        public void EditorExportSubfolder_PersistsAcrossPreferencesAndPhotoEditor()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_subexp_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsSvc = new TestSettingsService();
                var prefs = new PreferencesViewModel(settingsSvc, dialogService: new TestDialogService());

                prefs.EditorExportCreateSubfolder = true;
                prefs.EditorExportSubfolderName = "Developed/2026";
                prefs.SaveCommand.Execute(null);

                Assert.True(settingsSvc.Settings.EditorExportCreateSubfolder);
                Assert.Equal("Developed2026", settingsSvc.Settings.EditorExportSubfolderName);

                var editor = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settingsSvc,
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false));

                Assert.True(editor.ExportCreateSubfolder);
                Assert.Equal("Developed2026", editor.ExportSubfolderName);
                Assert.Contains("Developed2026", editor.ExportPreviousSummary);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ImageGeometryTransform_RotateStraightenAndCrop_PreserveCleanPixels()
        {
            int w = 40;
            int h = 24;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 3;
                    px[idx] = 0.6f;
                    px[idx + 1] = 0.5f;
                    px[idx + 2] = 0.4f;
                }
            }
            var raw = new DecodedLinearRaw(px, w, h, new[] { 1f, 1f, 1f }, new float[9], 0f, 1, false);
            var p = new RawEditParameters
            {
                Rotation90Steps = 1,
                StraightenAngleDeg = 12f,
                CropLeft = 0.25f,
                CropTop = 0.25f,
                CropWidth = 0.5f,
                CropHeight = 0.5f
            };

            var transformed = ImageGeometryTransform.ApplyTransform(raw, p, applyCrop: true);
            // Rotated 90 deg: 40x24 -> 24x40, then cropped 50% -> 12x20
            Assert.Equal(12, transformed.Width);
            Assert.Equal(20, transformed.Height);
            for (int i = 0; i < transformed.Pixels.Length; i += 3)
            {
                Assert.True(transformed.Pixels[i] > 0.55f);
                Assert.True(transformed.Pixels[i + 1] > 0.45f);
                Assert.True(transformed.Pixels[i + 2] > 0.35f);
            }
        }

        [Fact]
        public void PhotoEditorViewModel_CropRatios_CustomRatio_FlipAndRotate_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_crop_vm_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "crop_test.ARW");
                File.WriteAllBytes(raw1, new byte[64]);

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));
                vm.OpenPaths([raw1], selectFirst: true);

                // Select 1:1 on 3:2 canvas -> normalized width shrinks cleanly to ~2/3
                vm.SetCropAspectPresetCommand.Execute("Ratio1x1");
                Assert.True(vm.IsCrop1x1);
                Assert.InRange(vm.CropWidth, 0.64f, 0.69f);
                Assert.Equal(1.0f, vm.CropHeight, 2);

                // Select 16:9 and flip orientation (Portrait 9:16)
                vm.SetCropAspectPresetCommand.Execute("Ratio16x9");
                Assert.True(vm.IsCrop16x9);
                vm.FlipCropAspectCommand.Execute(null);
                Assert.True(vm.IsCropAspectPortrait);

                // Custom 2.39 : 1 cinema aspect ratio
                vm.SetCropAspectPresetCommand.Execute("Custom");
                Assert.True(vm.IsCropCustom);
                vm.CropCustomWidthRatio = 2.39f;
                vm.CropCustomHeightRatio = 1.0f;
                Assert.True(vm.CropHeight < 0.7f);

                // Rotate 90 CW + Straighten + Reset Crop
                vm.RotateRightCommand.Execute(null);
                Assert.Equal(1, vm.SelectedPhoto!.EditParameters.Rotation90Steps);
                vm.StraightenAngleDeg = -7.5f;
                Assert.Equal(-7.5f, vm.StraightenAngleDeg, 2);

                vm.ResetCropCommand.Execute(null);
                Assert.Equal(0, vm.SelectedPhoto!.EditParameters.Rotation90Steps);
                Assert.Equal(0f, vm.StraightenAngleDeg, 2);
                Assert.Equal(1f, vm.CropWidth, 3);
                Assert.Equal(1f, vm.CropHeight, 3);
                Assert.True(vm.IsCropOriginal);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void PhotoEditorView_CornerRotateHitTestingAndLiveAngleUpdate_WorkCleanly()
        {
            // Crop rect [100..900, 100..700] at 1x scale:
            // Exterior corner area outside rect within 54px -> rotate zone
            Assert.True(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(75, 75), 100, 100, 900, 700, 1.0));
            Assert.True(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(922, 82), 100, 100, 900, 700, 1.0));
            Assert.True(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(80, 725), 100, 100, 900, 700, 1.0));
            Assert.True(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(925, 720), 100, 100, 900, 700, 1.0));

            // Inside rect or directly on corner handle or far outside edge midpoint -> NOT rotate zone
            Assert.False(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(150, 150), 100, 100, 900, 700, 1.0));
            Assert.False(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(95, 95), 100, 100, 900, 700, 1.0));
            Assert.False(Fujify.Views.PhotoEditorView.IsExteriorCornerRotateHit(new Avalonia.Point(500, 70), 100, 100, 900, 700, 1.0));

            // Angle wrap normalization across -pi/+pi seam
            double wrapped = Fujify.Views.PhotoEditorView.NormalizeAngleDeltaRad(-Math.PI * 1.9);
            Assert.InRange(wrapped, 0.0, Math.PI);

            // Straighten transform can be skipped in live crop mode so rotated out-of-bounds wings stay visible
            var rotTestSrc = new DecodedLinearRaw(new float[16 * 12 * 3], 16, 12, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var rotEdit = new RawEditParameters { StraightenAngleDeg = 12f };
            Assert.Same(rotTestSrc, ImageGeometryTransform.ApplyTransform(rotTestSrc, rotEdit, applyCrop: false, applyStraighten: false));
            Assert.NotSame(rotTestSrc, ImageGeometryTransform.ApplyTransform(rotTestSrc, rotEdit, applyCrop: false, applyStraighten: true));

            // Live straighten angle update & single-step undo
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_rot_vm_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "rot_test.ARW");
                File.WriteAllBytes(raw1, new byte[] { 1, 2, 3 });

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));
                vm.OpenPaths([raw1], selectFirst: true);

                vm.BeginRotateInteraction();
                vm.SetStraightenAngleLive(12.5f);
                vm.SetStraightenAngleLive(60f); // clamped at +45
                Assert.Equal(45f, vm.StraightenAngleDeg, 2);
                vm.CommitRotateInteraction(angleChanged: true);

                Assert.True(vm.CanUndo);
                vm.UndoCommand.Execute(null);
                Assert.Equal(0f, vm.StraightenAngleDeg, 2);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void LutPromptAndSettingsIntegration_MatchInstalledStateCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lut_ui_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.PromptLutSetupIfMissing();
                if (!vm.AreLutsInstalled)
                {
                    Assert.True(vm.IsLutSetupOpen);
                }
                else
                {
                    Assert.False(vm.IsLutSetupOpen);
                }

                var prefs = new PreferencesViewModel(
                    new TestSettingsService(),
                    licenseService: null,
                    updateService: null,
                    dialogService: new TestDialogService());
                Assert.Equal(vm.AreLutsInstalled, prefs.AreLutsInstalled);
                Assert.False(string.IsNullOrWhiteSpace(prefs.LutSetupStatusMessage));
                Assert.False(string.IsNullOrWhiteSpace(prefs.LutStatusBadgeText));
                Assert.NotNull(prefs.InstallLutZipCommand);
                Assert.NotNull(prefs.InstallLutFolderCommand);
                Assert.NotNull(prefs.OpenOfficialLutPageCommand);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void Masking_AllToolsBooleanOpsAndPixelRender_WorkNonDestructively()
        {
            // 1. Evaluate Linear, Radial, Brush, Luma, Color + Boolean Add/Subtract/Intersect
            var mask = new ImageMask { Name = "Sky & Subject", Opacity = 100f };
            var linear = new MaskComponent
            {
                Type = MaskComponentType.LinearGradient,
                Operation = MaskBooleanOp.Add,
                StartX = 0.5f,
                StartY = 0.0f,
                EndX = 0.5f,
                EndY = 0.6f
            };
            var radial = new MaskComponent
            {
                Type = MaskComponentType.RadialGradient,
                Operation = MaskBooleanOp.Subtract,
                CenterX = 0.5f,
                CenterY = 0.25f,
                RadiusX = 0.15f,
                RadiusY = 0.15f,
                Feather = 20f
            };
            var brush = new MaskComponent
            {
                Type = MaskComponentType.Brush,
                Operation = MaskBooleanOp.Add,
                Strokes =
                {
                    new MaskBrushStroke
                    {
                        RadiusNorm = 0.1f,
                        Feather = 50f,
                        Flow = 100f,
                        Points = { new MaskStrokePoint(0.2f, 0.8f), new MaskStrokePoint(0.35f, 0.8f) }
                    }
                }
            };
            mask.Components.Add(linear);
            mask.Components.Add(radial);
            mask.Components.Add(brush);
            MaskEvaluator.PrepareForRender(new[] { mask }, 300, 200);

            float topEdge = MaskEvaluator.EvaluateMask(mask, 0.1f, 0.05f, 0.5f, 0.5f, 0.5f, 0.5f, 1.5f, 1f);
            float punchedCenter = MaskEvaluator.EvaluateMask(mask, 0.5f, 0.25f, 0.5f, 0.5f, 0.5f, 0.5f, 1.5f, 1f);
            float brushedBottom = MaskEvaluator.EvaluateMask(mask, 0.27f, 0.8f, 0.5f, 0.5f, 0.5f, 0.5f, 1.5f, 1f);
            Assert.True(topEdge > 0.9f);
            Assert.True(punchedCenter < 0.05f); // Subtracted by radial
            Assert.True(brushedBottom > 0.9f);

            // Luma & Color Range
            var lumaComp = new MaskComponent { Type = MaskComponentType.LuminanceRange, MinLuma = 0.6f, MaxLuma = 0.9f, LumaSmoothness = 0.1f };
            Assert.Equal(1.0f, MaskEvaluator.EvaluateLuminanceRange(lumaComp, 0.75f), 2);
            Assert.Equal(0.0f, MaskEvaluator.EvaluateLuminanceRange(lumaComp, 0.2f), 2);

            var colorComp = new MaskComponent { Type = MaskComponentType.ColorRange, TargetHue = 0.0f, HueRange = 0.08f, MinSaturation = 0.2f, ColorSmoothness = 0.05f };
            Assert.True(MaskEvaluator.EvaluateColorRange(colorComp, 0.9f, 0.1f, 0.1f) > 0.9f);
            Assert.Equal(0.0f, MaskEvaluator.EvaluateColorRange(colorComp, 0.1f, 0.1f, 0.9f), 2);

            // 2. End-to-end render verification in RawPhotoRenderEngine + Undo in ViewModel
            var px = new float[24 * 16 * 3];
            for (int i = 0; i < px.Length; i++) px[i] = 0.18f;
            var raw = new DecodedLinearRaw(px, 24, 16, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);

            var p = new RawEditParameters { FilmProfile = FilmProfileId.Neutral };
            p.Masks.Add(new ImageMask
            {
                Name = "Top Exposure Lift",
                Components = { new MaskComponent { Type = MaskComponentType.LinearGradient, StartX = 0.5f, StartY = 0f, EndX = 0.5f, EndY = 0.5f } },
                Adjustments = new MaskAdjustments { ExposureEv = 1.5f, Saturation = 20f }
            });
            var engine = new RawPhotoRenderEngine();
            var res = engine.Render(raw, p);
            int topByteIdx = (1 * 24 + 12) * 4;
            int botByteIdx = (14 * 24 + 12) * 4;
            Assert.True(res.BgraBytes[topByteIdx + 2] > res.BgraBytes[botByteIdx + 2] + 30);

            // Cloned parameters deep-copy masks cleanly
            var cloned = p.Clone();
            Assert.Single(cloned.Masks);
            Assert.NotSame(p.Masks[0], cloned.Masks[0]);
            cloned.Masks[0].Adjustments.ExposureEv = -1f;
            Assert.Equal(1.5f, p.Masks[0].Adjustments.ExposureEv, 2);

            // Brush stroke paint vs Alt-held erase + live linear gradient preview trigger + auto-hide overlay
            string dummyRawPath = Path.Combine(Path.GetTempPath(), $"fujify_mask_vm_{Guid.NewGuid():N}.ARW");
            File.WriteAllBytes(dummyRawPath, Array.Empty<byte>());
            try
            {
                var editorVm = new PhotoEditorViewModel(new TestDialogService(), new ThumbnailService(), new MetadataService());
                editorVm.OpenPaths([dummyRawPath], selectFirst: true);
                var paintStroke = editorVm.StartNewBrushStroke(0.4f, 0.4f, isEraser: false);
                var eraseStroke = editorVm.StartNewBrushStroke(0.5f, 0.5f, isEraser: true);
                Assert.False(paintStroke.IsEraser);
                Assert.True(eraseStroke.IsEraser);

                var gradComp = editorVm.CreateMaskWithComponent(MaskComponentType.LinearGradient, MaskBooleanOp.Add, initializeDefaults: false);
                gradComp.EndX = 0.7f;
                gradComp.EndY = 0.8f;
                editorVm.ScheduleMaskDragPreviewRender();
                Assert.True(editorVm.ShowMaskOverlay);

                // Changing a mask adjustment setting automatically hides the red overlay
                editorVm.SelectedMaskExposureEv = 0.8f;
                Assert.False(editorVm.ShowMaskOverlay);
                editorVm.ShowMaskOverlay = true;
                Assert.True(editorVm.ShowMaskOverlay);
                editorVm.SelectedMaskDehaze = 25f;
                Assert.False(editorVm.ShowMaskOverlay);

                // Creating a new mask re-enables the overlay until an adjustment setting is touched
                editorVm.CreateMaskWithComponent(MaskComponentType.RadialGradient, MaskBooleanOp.Add, initializeDefaults: true);
                Assert.True(editorVm.ShowMaskOverlay);

                Assert.Equal(75f, editorVm.Dehaze = 75f);
            }
            finally
            {
                try { File.Delete(dummyRawPath); } catch { }
            }

            // Verify fast LUT sRGB<->Linear roundtrip accuracy (used by Mask Dehaze/Exposure)
            for (int i = 0; i <= 10; i++)
            {
                float c = i / 10f;
                float lin = FLog2ColorPipeline.SrgbToLinearChannel(c);
                float rt = FLog2ColorPipeline.LinearToSrgbChannel(lin);
                Assert.InRange(rt, c - 0.0005f, c + 0.0005f);
            }

            // Global Full Editor Dehaze slider uses dark-channel + airlight recovery (deepens hazy shadows, lifts haze at negative values)
            var shadowRawPx = Enumerable.Repeat(0.05f, 8 * 8 * 3).ToArray();
            for (int pIdx = 56; pIdx < 64; pIdx++)
            {
                shadowRawPx[pIdx * 3] = 0.75f;
                shadowRawPx[pIdx * 3 + 1] = 0.75f;
                shadowRawPx[pIdx * 3 + 2] = 0.75f;
            }
            var shadowRaw = new DecodedLinearRaw(shadowRawPx, 8, 8, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var globalHazePos = new RawEditParameters { FilmProfile = FilmProfileId.Neutral, Dehaze = 75f };
            var globalHazeNeg = new RawEditParameters { FilmProfile = FilmProfileId.Neutral, Dehaze = -60f };
            var outBase = engine.Render(shadowRaw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral });
            var outClear = engine.Render(shadowRaw, globalHazePos);
            var outHazy = engine.Render(shadowRaw, globalHazeNeg);
            Assert.True(outClear.BgraBytes[0] < outBase.BgraBytes[0]); // positive dehaze deepens dark haze floor
            Assert.True(outHazy.BgraBytes[0] > outBase.BgraBytes[0]);  // negative dehaze lifts blacks

            // Repeated mask adjustment renders hit PreMaskCache consistently and reflect updated values
            var maskReRenderA = engine.Render(raw, p);
            p.Masks[0].Adjustments.ExposureEv = -1.2f;
            var maskReRenderB = engine.Render(raw, p);
            Assert.True(maskReRenderA.BgraBytes[topByteIdx + 2] > maskReRenderB.BgraBytes[topByteIdx + 2]);
        }

        [Fact]
        public void LightCraftInspiredToneAndVibrance_BlacksWhitesContrastAndSkinProtection_BehaveCleanly()
        {
            var engine = new RawPhotoRenderEngine();

            // 1. Blacks slider crushes deep shadows toward 0 at -100 and lifts true 0.0 black at +100 even over F-Log2's elevated 0.092864 floor
            var tonePx = new float[]
            {
                0.0f, 0.0f, 0.0f,       // px0: pure black
                0.008f, 0.008f, 0.008f, // px1: deep shadow
                0.18f, 0.18f, 0.18f,    // px2: middle grey
                0.78f, 0.78f, 0.78f     // px3: bright upper tone / whites
            };
            var toneRaw = new DecodedLinearRaw(tonePx, 4, 1, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);

            foreach (var profile in new[] { FilmProfileId.Neutral, FilmProfileId.FLog2Flat })
            {
                var baseRes = engine.Render(toneRaw, new RawEditParameters { FilmProfile = profile });
                var crushRes = engine.Render(toneRaw, new RawEditParameters { FilmProfile = profile, Blacks = -100f });
                var liftRes = engine.Render(toneRaw, new RawEditParameters { FilmProfile = profile, Blacks = 100f });
                var whiteUpRes = engine.Render(toneRaw, new RawEditParameters { FilmProfile = profile, Whites = 100f });
                var whiteDownRes = engine.Render(toneRaw, new RawEditParameters { FilmProfile = profile, Whites = -100f });
                var contrastRes = engine.Render(toneRaw, new RawEditParameters { FilmProfile = profile, Contrast = 80f });

                Assert.True(crushRes.BgraBytes[4] < baseRes.BgraBytes[4]);       // -100 Blacks crushes deep shadow
                Assert.True(liftRes.BgraBytes[0] > baseRes.BgraBytes[0]);        // +100 Blacks lifts pure black clearly
                Assert.True(liftRes.BgraBytes[0] >= 25);                         // meaningful lift on both sRGB & F-Log2
                Assert.True(whiteUpRes.BgraBytes[12] > baseRes.BgraBytes[12]);   // +100 Whites pushes upper tones brighter
                Assert.True(whiteDownRes.BgraBytes[12] < baseRes.BgraBytes[12]); // -100 Whites pulls upper tones down

                int baseSpread = baseRes.BgraBytes[12] - baseRes.BgraBytes[4];
                int contrastSpread = contrastRes.BgraBytes[12] - contrastRes.BgraBytes[4];
                Assert.True(contrastSpread > baseSpread);                      // +Contrast widens tonal separation across middle grey
            }

            // 2. Vibrance protects warm skin tones while boosting muted cool colors strongly
            var colorPx = new float[]
            {
                0.38f, 0.21f, 0.13f, // px0: warm skin swatch
                0.10f, 0.12f, 0.26f  // px1: muted cool blue swatch
            };
            var colorRaw = new DecodedLinearRaw(colorPx, 2, 1, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var vibBase = engine.Render(colorRaw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral });
            var vibPos = engine.Render(colorRaw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral, Vibrance = 85f });

            static int Chroma(byte[] bgra, int pxOffset)
            {
                int b = bgra[pxOffset], g = bgra[pxOffset + 1], r = bgra[pxOffset + 2];
                return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            }
            int skinDelta = Chroma(vibPos.BgraBytes, 0) - Chroma(vibBase.BgraBytes, 0);
            int blueDelta = Chroma(vibPos.BgraBytes, 4) - Chroma(vibBase.BgraBytes, 4);
            Assert.True(blueDelta > skinDelta); // cool muted tones boosted stronger than protected skin tones

            // 3. Local Mask Blacks > 0 lifts even true 0.0f pure black pixels inside the mask
            var blackRaw = new DecodedLinearRaw(new float[2 * 2 * 3], 2, 2, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var maskLiftParams = new RawEditParameters { FilmProfile = FilmProfileId.Neutral };
            var fullMask = new ImageMask { IsEnabled = true };
            fullMask.Components.Add(new MaskComponent
            {
                Type = MaskComponentType.RadialGradient,
                CenterX = 0.5f,
                CenterY = 0.5f,
                RadiusX = 2.0f,
                RadiusY = 2.0f,
                Feather = 0f
            });
            fullMask.Adjustments.Blacks = 85f;
            maskLiftParams.Masks.Add(fullMask);
            var maskOut = engine.Render(blackRaw, maskLiftParams);
            Assert.True(maskOut.BgraBytes[0] > 15);
        }

        [Fact]
        public void Phase1ColorOps_HslMixerPointColorAndGradingWheels_TargetExpectedColorsCleanly()
        {
            var engine = new RawPhotoRenderEngine();

            // 2 pixels: Red swatch & Blue swatch
            var px = new float[]
            {
                0.45f, 0.04f, 0.03f, // px0: saturated red
                0.03f, 0.06f, 0.48f  // px1: saturated blue
            };
            var raw = new DecodedLinearRaw(px, 2, 1, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var baseOut = engine.Render(raw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral, RemoveHotPixels = false });

            // 1. 8-Band HSL Color Mixer: desaturating Blue leaves Red untouched
            var mixerParams = new RawEditParameters { FilmProfile = FilmProfileId.Neutral, RemoveHotPixels = false };
            mixerParams.ColorMixer.Blue = new HslBandAdjustment(0f, -100f, 0f);
            var mixerOut = engine.Render(raw, mixerParams);
            int blueChroma = Math.Max(mixerOut.BgraBytes[4], Math.Max(mixerOut.BgraBytes[5], mixerOut.BgraBytes[6])) -
                             Math.Min(mixerOut.BgraBytes[4], Math.Min(mixerOut.BgraBytes[5], mixerOut.BgraBytes[6]));
            Assert.True(blueChroma <= 12); // blue swatch desaturated
            Assert.InRange(Math.Abs(mixerOut.BgraBytes[2] - baseOut.BgraBytes[2]), 0, 3); // red untouched

            // 2. Point Color: sampled red shifts strongly without moving blue
            var redSample = OkLabColorMath.SampleSrgbToPointColorTarget(
                baseOut.BgraBytes[2] / 255f, baseOut.BgraBytes[1] / 255f, baseOut.BgraBytes[0] / 255f);
            redSample.HueShift = 70f;
            redSample.SatShift = -60f;
            var pointParams = new RawEditParameters { FilmProfile = FilmProfileId.Neutral, RemoveHotPixels = false };
            pointParams.PointColors.Add(redSample);
            var pointOut = engine.Render(raw, pointParams);
            Assert.True(pointOut.BgraBytes[2] < baseOut.BgraBytes[2]); // red shifted/desaturated
            Assert.InRange(Math.Abs(pointOut.BgraBytes[4] - baseOut.BgraBytes[4]), 0, 2); // blue untouched

            // 3. 3-Way + Global Color Grading: tint Shadows blue while leaving high highlights neutral
            var greyPx = new float[]
            {
                0.02f, 0.02f, 0.02f, // dark shadow grey
                0.85f, 0.85f, 0.85f  // bright highlight grey
            };
            var greyRaw = new DecodedLinearRaw(greyPx, 2, 1, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var gradeParams = new RawEditParameters { FilmProfile = FilmProfileId.Neutral, RemoveHotPixels = false };
            gradeParams.ColorGrading.Shadows = new GradingWheel(230f, 90f, 0f); // blue in shadows
            var gradeOut = engine.Render(greyRaw, gradeParams);
            Assert.True(gradeOut.BgraBytes[0] > gradeOut.BgraBytes[2] + 8); // shadow tinted blue (B > R)
            Assert.InRange(Math.Abs(gradeOut.BgraBytes[4] - gradeOut.BgraBytes[6]), 0, 3); // highlight stays neutral
        }

        [Fact]
        public void Phase1DetailVignetteAndTexture_GranularControlsAndHotPixels_WorkCleanly()
        {
            var engine = new RawPhotoRenderEngine();

            // 1. Hot pixel removal removes isolated single-pixel spike while preserving neighbor uniformity
            float[] hp = Enumerable.Repeat(0.10f, 8 * 8 * 3).ToArray();
            int midIdx = (4 * 8 + 4) * 3;
            hp[midIdx] = 0.95f;
            hp[midIdx + 1] = 0.95f;
            hp[midIdx + 2] = 0.95f;
            var hpRaw = new DecodedLinearRaw(hp, 8, 8, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var hpRemoved = engine.Render(hpRaw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral, RemoveHotPixels = true });
            var hpKept = engine.Render(hpRaw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral, RemoveHotPixels = false });
            int byteMid = (4 * 8 + 4) * 4;
            Assert.True(hpRemoved.BgraBytes[byteMid] < hpKept.BgraBytes[byteMid] - 100);

            // 2. Texture & Granular Sharpening increase local edge micro-contrast on textured checkerboards
            var texPx = new float[16 * 16 * 3];
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 16; x++)
                {
                    float v = ((x + y) & 1) == 0 ? 0.14f : 0.24f;
                    int idx = (y * 16 + x) * 3;
                    texPx[idx] = texPx[idx + 1] = texPx[idx + 2] = v;
                }
            }
            var texRaw = new DecodedLinearRaw(texPx, 16, 16, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var baseTex = engine.Render(texRaw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral, RemoveHotPixels = false });
            var posTex = engine.Render(texRaw, new RawEditParameters { FilmProfile = FilmProfileId.Neutral, RemoveHotPixels = false, Texture = 80f });
            Assert.True((posTex.BgraBytes[4] - posTex.BgraBytes[0]) > (baseTex.BgraBytes[4] - baseTex.BgraBytes[0]));

            // 3. Expanded Vignette: PaintOverlay vs HighlightPriority on bright corner
            var cornerPx = Enumerable.Repeat(0.75f, 16 * 16 * 3).ToArray();
            var cornerRaw = new DecodedLinearRaw(cornerPx, 16, 16, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var vigProt = engine.Render(cornerRaw, new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                Vignette = -80f,
                VignetteMidpoint = 20f,
                VignetteHighlights = 100f,
                VignetteStyle = VignetteStyle.HighlightPriority
            });
            var vigPaint = engine.Render(cornerRaw, new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                Vignette = -80f,
                VignetteMidpoint = 20f,
                VignetteHighlights = 100f,
                VignetteStyle = VignetteStyle.PaintOverlay
            });
            Assert.True(vigProt.BgraBytes[0] > vigPaint.BgraBytes[0]);

            // 4. Continuous Grain produces visible midtone variance even without legacy enum
            var flatRaw = new DecodedLinearRaw(Enumerable.Repeat(0.18f, 16 * 16 * 3).ToArray(), 16, 16, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var grained = engine.Render(flatRaw, new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                GrainAmount = 70f,
                GrainSizeNumeric = 40f,
                GrainRoughness = 65f
            });
            int minG = 255, maxG = 0;
            for (int i = 0; i < grained.BgraBytes.Length; i += 4)
            {
                minG = Math.Min(minG, grained.BgraBytes[i]);
                maxG = Math.Max(maxG, grained.BgraBytes[i]);
            }
            Assert.True(maxG - minG >= 8);
        }

        [Fact]
        public void Phase2GeometryCopySyncAndViews_WorkCleanly()
        {
            // 1. Pixel Flip H / V
            var flipPx = new float[4 * 4 * 3];
            // Top-left (0,0) red; Top-right (3,0) blue; Bottom-left (0,3) green
            flipPx[0] = 1f;
            flipPx[(3) * 3 + 2] = 1f;
            flipPx[(3 * 4) * 3 + 1] = 1f;
            var flipRaw = new DecodedLinearRaw(flipPx, 4, 4, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);

            var flippedH = Fujify.Services.PhotoEditor.ImageGeometryTransform.ApplyTransform(
                flipRaw, new RawEditParameters { FlipHorizontal = true }, applyCrop: false);
            Assert.True(flippedH.Pixels[(0 * 4 + 3) * 3] > 0.9f); // TL moved to TR
            Assert.True(flippedH.Pixels[(0 * 4 + 0) * 3 + 2] > 0.9f); // TR moved to TL

            var flippedV = Fujify.Services.PhotoEditor.ImageGeometryTransform.ApplyTransform(
                flipRaw, new RawEditParameters { FlipVertical = true }, applyCrop: false);
            Assert.True(flippedV.Pixels[(3 * 4 + 0) * 3] > 0.9f); // TL moved to BL
            Assert.True(flippedV.Pixels[(0 * 4 + 0) * 3 + 1] > 0.9f); // BL moved to TL

            // 2. Guided Upright Homography + Straighten Warp + ConstrainCropToValidArea
            var gridPx = new float[32 * 32 * 3];
            for (int y = 2; y < 30; y++)
            {
                int xLeft = (int)(6 + (30 - y) * 0.15);
                int xRight = (int)(26 - (30 - y) * 0.15);
                for (int x = xLeft; x <= xRight; x++)
                {
                    int idx = (y * 32 + x) * 3;
                    gridPx[idx] = gridPx[idx + 1] = gridPx[idx + 2] = 0.8f;
                }
            }
            var perspRaw = new DecodedLinearRaw(gridPx, 32, 32, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var guidedParams = new RawEditParameters
            {
                UprightMode = UprightMode.Guided,
                PerspectiveGuides = new List<PerspectiveGuide>
                {
                    new PerspectiveGuide(0.28f, 0.15f, 0.18f, 0.85f),
                    new PerspectiveGuide(0.72f, 0.15f, 0.82f, 0.85f)
                }
            };
            float[] solvedH = Fujify.Services.PhotoEditor.PerspectiveSolver.SolveUprightHomography(
                perspRaw, UprightMode.Guided, guidedParams.PerspectiveGuides);
            Assert.Equal(9, solvedH.Length);
            guidedParams.UprightHomography = solvedH;
            double[] manualPlusSolved = Fujify.Services.PhotoEditor.PerspectiveSolver.ComposeEffectiveHomography(guidedParams);
            Assert.False(Fujify.Services.PhotoEditor.PerspectiveSolver.IsIdentity(manualPlusSolved));

            var warped = Fujify.Services.PhotoEditor.ImageGeometryTransform.ApplyTransform(
                perspRaw, guidedParams, applyCrop: false, applyStraighten: true);
            Assert.Equal(32, warped.Width);
            Assert.Equal(32, warped.Height);

            double[] manualH = Fujify.Services.PhotoEditor.PerspectiveSolver.BuildManualHomography(
                new RawEditParameters { PerspectiveVertical = 35f });
            var constrained = Fujify.Services.PhotoEditor.PerspectiveSolver.ConstrainCropToValidArea(
                manualH, 100, 100, 0f, 0f, 1f, 1f);
            Assert.True(constrained.w < 1f || constrained.h < 1f);
            Assert.True(constrained.w >= 0.15f && constrained.h >= 0.15f);

            // 3. Selective CopySettingsMask + AutoSync + View Modes in ViewModel
            var vm = new PhotoEditorViewModel(new TestDialogService(), new ThumbnailService(), new MetadataService());
            var p1 = new Fujify.ViewModels.EditorPhotoItem("a.raf");
            var p2 = new Fujify.ViewModels.EditorPhotoItem("b.raf");
            p1.EditParameters.ExposureEv = 1.4f;
            p1.EditParameters.Contrast = 28f;
            p1.EditParameters.Saturation = 45f;
            p2.EditParameters.ExposureEv = 0f;
            p2.EditParameters.Saturation = -20f;
            vm.Photos.Add(p1);
            vm.Photos.Add(p2);
            vm.SelectedPhoto = p1;

            var selectiveMask = new Fujify.ViewModels.CopySettingsMask();
            selectiveMask.SetAll(false);
            selectiveMask.Tone = true;
            Fujify.ViewModels.CopySettingsMask.ApplySelectedGroups(p1.EditParameters, p2.EditParameters, selectiveMask);
            Assert.Equal(1.4f, p2.EditParameters.ExposureEv, 3);
            Assert.Equal(28f, p2.EditParameters.Contrast, 3);
            Assert.Equal(-20f, p2.EditParameters.Saturation, 3);

            vm.CopySelection.SetAll(false);
            vm.CopySelection.Tone = true;
            vm.IsAutoSyncEnabled = true;
            vm.ExposureEv = 0.75f;
            Assert.Equal(0.75f, p2.EditParameters.ExposureEv, 3);
            Assert.Equal(-20f, p2.EditParameters.Saturation, 3);

            vm.CycleBeforeAfterModeCommand.Execute(null);
            Assert.Equal(Fujify.ViewModels.BeforeAfterViewMode.SplitWipe, vm.BeforeAfterMode);
            vm.CycleCropOverlayCommand.Execute(null);
            Assert.Equal(Fujify.ViewModels.CropOverlayType.Grid, vm.CropOverlay);
            vm.SetViewportModeCommand.Execute("Compare");
            Assert.Equal(Fujify.ViewModels.EditorViewportMode.Compare, vm.ViewportMode);
            vm.ApplyStraightenLineNormalized(0.1f, 0.5f, 0.9f, 0.5f + 0.05f);
            Assert.True(Math.Abs(vm.StraightenAngleDeg) > 2f);
        }

        [Fact]
        public void Phase3LocalMaskingAndRetouchLensBlur_WorkCleanly()
        {
            var engine = new RawPhotoRenderEngine();

            // 1. Semantic AI Heuristics (Sky / Subject / Background / ObjectSelection) + RefineEdges + Local Amount/Colorize
            int w = 48, h = 48;
            float[] scenePx = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i3 = (y * w + x) * 3;
                    if (y < 14)
                    {
                        // Top blue sky
                        scenePx[i3] = 0.16f; scenePx[i3 + 1] = 0.36f; scenePx[i3 + 2] = 0.80f;
                    }
                    else if (x >= 16 && x < 32 && y >= 18 && y < 38)
                    {
                        // Textured warm foreground subject
                        float tex = ((x + y) & 1) == 0 ? 0.55f : 0.25f;
                        scenePx[i3] = tex; scenePx[i3 + 1] = tex * 0.65f; scenePx[i3 + 2] = tex * 0.45f;
                    }
                    else
                    {
                        // Dark neutral ground
                        scenePx[i3] = 0.05f; scenePx[i3 + 1] = 0.06f; scenePx[i3 + 2] = 0.05f;
                    }
                }
            }
            var skyMask = new ImageMask
            {
                Components = [new MaskComponent { Type = MaskComponentType.Sky }]
            };
            float[] skyAlpha = Fujify.Services.PhotoEditor.LocalMaskEnhancements.ComputeMaskAlphaPlane(
                skyMask, scenePx, w, h, 0, 0, w, h, 0, 0, 1, 1, 1, 1, CancellationToken.None);
            Assert.True(skyAlpha[4 * w + 24] > skyAlpha[40 * w + 24] + 0.3f);

            var subjMask = new ImageMask
            {
                Components = [new MaskComponent { Type = MaskComponentType.Subject }]
            };
            float[] subjAlpha = Fujify.Services.PhotoEditor.LocalMaskEnhancements.ComputeMaskAlphaPlane(
                subjMask, scenePx, w, h, 0, 0, w, h, 0, 0, 1, 1, 1, 1, CancellationToken.None);
            Assert.True(subjAlpha[26 * w + 24] > subjAlpha[44 * w + 2]);

            var objMask = new ImageMask
            {
                Components = [new MaskComponent
                {
                    Type = MaskComponentType.ObjectSelection,
                    ObjectHints = [new MaskStrokePoint(0.5f, 26f / h)]
                }]
            };
            float[] objAlpha = Fujify.Services.PhotoEditor.LocalMaskEnhancements.ComputeMaskAlphaPlane(
                objMask, scenePx, w, h, 0, 0, w, h, 0, 0, 1, 1, 1, 1, CancellationToken.None);
            Assert.True(objAlpha[26 * w + 24] > objAlpha[4 * w + 24]);

            // Brush Density cap & Amount=0 suppression & Colorize
            var brushMask = new ImageMask
            {
                Components = [new MaskComponent
                {
                    Type = MaskComponentType.Brush,
                    Strokes = [new MaskBrushStroke
                    {
                        RadiusNorm = 0.25f,
                        Density = 35f,
                        AutoMask = false,
                        Points = [new MaskStrokePoint(0.5f, 0.5f)],
                        Pressures = [1f]
                    }]
                }]
            };
            float[] denseAlpha = Fujify.Services.PhotoEditor.LocalMaskEnhancements.ComputeMaskAlphaPlane(
                brushMask, scenePx, w, h, 0, 0, w, h, 0, 0, 1, 1, 1, 1, CancellationToken.None);
            Assert.True(denseAlpha[24 * w + 24] <= 0.36f);

            // 2. Spot Removal (Remove/Heal) & Auto Dust Spot Detection
            int dw = 64, dh = 48;
            var dustPx = new float[dw * dh * 3];
            for (int y = 0; y < dh; y++)
            {
                for (int x = 0; x < dw; x++)
                {
                    float v = 0.45f + 0.08f * ((float)y / dh);
                    float d2 = (x - 32f) * (x - 32f) + (y - 24f) * (y - 24f);
                    if (d2 <= 9f) v -= 0.16f; // dark circular dust spot at center
                    int i3 = (y * dw + x) * 3;
                    dustPx[i3] = dustPx[i3 + 1] = dustPx[i3 + 2] = v;
                }
            }
            var detectedDust = Fujify.Services.PhotoEditor.SpotDetection.DetectDustSpots(
                dustPx, dw, dh, sensitivity: 70f, 0f, 0f, 1f, 1f);
            Assert.NotEmpty(detectedDust);

            float[] healed = (float[])dustPx.Clone();
            Fujify.Services.PhotoEditor.RetouchAndLensBlurEngine.ApplySpots(
                healed, dw, dh, 0, 0, dw, dh, 0f, 0f, 1f, 1f,
                [new Fujify.Services.PhotoEditor.SpotAdjustment
                {
                    Mode = Fujify.Services.PhotoEditor.SpotMode.Remove,
                    Size = 0.08f,
                    Points = [new MaskStrokePoint(0.5f, 0.5f)]
                }], CancellationToken.None);
            Assert.True(healed[(24 * dw + 32) * 3] > dustPx[(24 * dw + 32) * 3] + 0.08f);

            // 3. Red-Eye Correction neutralizes red flash pupil
            int ew = 32, eh = 32;
            var eyePx = Enumerable.Repeat(0.20f, ew * eh * 3).ToArray();
            for (int y = 13; y <= 18; y++)
            {
                for (int x = 13; x <= 18; x++)
                {
                    int i3 = (y * ew + x) * 3;
                    eyePx[i3] = 0.85f; eyePx[i3 + 1] = 0.05f; eyePx[i3 + 2] = 0.05f;
                }
            }
            var eyeRaw = new DecodedLinearRaw(eyePx, ew, eh, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var eyeFixed = engine.Render(eyeRaw, new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                RedEyes = [new Fujify.Services.PhotoEditor.RedEyeCorrection { CenterX = 0.5f, CenterY = 0.5f, RadiusX = 0.15f, RadiusY = 0.15f, Darken = 70f }]
            });
            int centerB = (15 * ew + 15) * 4;
            Assert.True(eyeFixed.BgraBytes[centerB + 2] < 120); // R channel neutralized sharply

            // 4. Disc Bokeh Lens Blur keeps center sharp and softens out-of-focus border pattern
            int bw = 48, bh = 48;
            var blurPx = new float[bw * bh * 3];
            for (int y = 0; y < bh; y++)
            {
                for (int x = 0; x < bw; x++)
                {
                    float stripe = (x & 1) == 0 ? 0.80f : 0.10f;
                    int i3 = (y * bw + x) * 3;
                    blurPx[i3] = blurPx[i3 + 1] = blurPx[i3 + 2] = stripe;
                }
            }
            var blurRaw = new DecodedLinearRaw(blurPx, bw, bh, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var blurred = engine.Render(blurRaw, new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                LensBlur = new Fujify.Services.PhotoEditor.LensBlurSettings
                {
                    Enabled = true,
                    Amount = 90f,
                    Transition = 10f,
                    Shape = Fujify.Services.PhotoEditor.FocusShape.Round,
                    FocusX = 0.5f,
                    FocusY = 0.5f,
                    FocusRadius = 0.12f
                }
            });
            int centerDiff = Math.Abs(blurred.BgraBytes[(24 * bw + 24) * 4] - blurred.BgraBytes[(24 * bw + 25) * 4]);
            int edgeDiff = Math.Abs(blurred.BgraBytes[(2 * bw + 2) * 4] - blurred.BgraBytes[(2 * bw + 3) * 4]);
            Assert.True(centerDiff > edgeDiff + 30);
        }

        [Fact]
        public void InteractiveDraftAndStageCache_RenderFastAndMatchUncached()
        {
            var cachedEngine = new RawPhotoRenderEngine();
            var freshEngine = new RawPhotoRenderEngine();
            int w = 48, h = 48;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i3 = (y * w + x) * 3;
                    px[i3] = 0.25f + 0.5f * ((float)x / w);
                    px[i3 + 1] = 0.18f + 0.3f * ((float)y / h);
                    px[i3 + 2] = 0.30f;
                }
            }
            var raw = new DecodedLinearRaw(px, w, h, new[] { 1f, 1f, 1f }, new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f }, 0f, 1, false);
            var p = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                ExposureEv = 0.4f,
                Masks = [new ImageMask
                {
                    Components = [new MaskComponent { Type = MaskComponentType.LinearGradient }],
                    Adjustments = new MaskAdjustments { ExposureEv = 0.3f }
                }]
            };

            // Warm both PreMaskCache & PostMaskCache
            _ = cachedEngine.Render(raw, p, isInteractiveDraft: false);

            // Change Stage C slider (Saturation + Vignette) -> must hit PostMaskCache & match uncached render bit-for-bit
            p.Saturation = 45f;
            p.Vignette = -35f;
            var hitPostMask = cachedEngine.Render(raw, p, isInteractiveDraft: false);
            var cleanRef = freshEngine.Render(raw, p, isInteractiveDraft: false);
            Assert.Equal(cleanRef.BgraBytes, hitPostMask.BgraBytes);

            // Change Mask slider -> must invalidate PostMaskCache, hit PreMaskCache & match uncached render bit-for-bit
            p.Masks[0].Adjustments.ExposureEv = -0.5f;
            var hitPreMask = cachedEngine.Render(raw, p, isInteractiveDraft: false);
            var cleanMaskRef = freshEngine.Render(raw, p, isInteractiveDraft: false);
            Assert.Equal(cleanMaskRef.BgraBytes, hitPreMask.BgraBytes);

            // Interactive draft mode + BeginInteractiveEdit/EndInteractiveEdit smoke check
            var draftRes = cachedEngine.Render(raw, p, isInteractiveDraft: true);
            Assert.Equal(w * h * 4, draftRes.BgraBytes.Length);

            var vm = new PhotoEditorViewModel(new TestDialogService(), new ThumbnailService(), new MetadataService());
            vm.BeginInteractiveEdit();
            vm.Saturation = 25f;
            vm.EndInteractiveEdit();
        }

        [Fact]
        public async Task MobileFilmCamera_PreviewLutExpertControlsAndSavedRecipe_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_cam_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. Saved recipe in catalog + real-time 17^3 composite LUT renderer
                var catalog = new Fujify.Services.PhotoEditor.PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false);
                var settingsSvc = new TestSettingsService();
                var warmRecipe = new Fujify.Services.PhotoEditor.SavedFilmRecipe
                {
                    Name = "Summer Chrome",
                    FilmTag = "CC",
                    Parameters = new Fujify.Services.PhotoEditor.RawEditParameters
                    {
                        FilmProfile = Fujify.Services.PhotoEditor.FilmProfileId.ClassicChrome,
                        WbShiftRed = 4,
                        WbShiftBlue = -3,
                        Contrast = 20,
                        Grain = Fujify.Services.PhotoEditor.EffectStrength.Weak
                    }
                };
                settingsSvc.Settings.SavedRecipes.Add(warmRecipe);

                var fakeCam = new TestMobileCameraService(tempDir);
                using var camVm = new PhotoCameraViewModel(catalogService: catalog, settingsService: settingsSvc, cameraService: fakeCam);
                await camVm.StartCameraSessionAsync();

                Assert.True(camVm.SupportsManualIso);
                Assert.True(camVm.SupportsManualShutter);
                Assert.True(camVm.SupportsVariableAperture);
                Assert.True(camVm.HasSavedRecipes);

                // Select film simulation & apply saved recipe directly in camera
                camVm.SelectFilmProfile(Fujify.Services.PhotoEditor.FilmProfileId.Velvia);
                Assert.Equal(Fujify.Services.PhotoEditor.FilmProfileId.Velvia, camVm.FilmProfile);

                camVm.ApplySavedRecipe(camVm.SavedRecipes[0]);
                Assert.Equal(Fujify.Services.PhotoEditor.FilmProfileId.ClassicChrome, camVm.FilmProfile);
                Assert.Equal(4, camVm.WbShiftRed);
                Assert.Equal(-3, camVm.WbShiftBlue);

                // Switch to Expert manual controls -> pushed cleanly to hardware service
                camVm.IsExpertMode = true;
                camVm.IsAutoExposure = false;
                camVm.Iso = 800;
                camVm.ShutterStopIndex = 0;
                camVm.SelectedApertureFStop = 2.8f;
                Assert.False(fakeCam.LastAppliedSettings.AutoExposure);
                Assert.Equal(800, fakeCam.LastAppliedSettings.Iso);
                Assert.Equal(2.8f, fakeCam.LastAppliedSettings.ApertureFStop, 1);

                // Real-time preview LUT grading on viewfinder frame (Velvia boost vs Neutral)
                var renderer = new Fujify.Services.Camera.RealTimeFilmPreviewRenderer();
                renderer.RebuildCompositeLut(new Fujify.Services.PhotoEditor.RawEditParameters
                {
                    FilmProfile = Fujify.Services.PhotoEditor.FilmProfileId.Velvia
                });
                byte[] srcFrame = new byte[4 * 4 * 4];
                byte[] dstFrame = new byte[4 * 4 * 4];
                for (int i = 0; i < 16; i++)
                {
                    srcFrame[i * 4] = 80;
                    srcFrame[i * 4 + 1] = 100;
                    srcFrame[i * 4 + 2] = 180;
                    srcFrame[i * 4 + 3] = 255;
                }
                int[] hist = new int[256];
                renderer.ApplyToPreviewBgra(srcFrame, 4, 4, dstFrame, hist);
                Assert.NotEqual(srcFrame[2], dstFrame[2]); // graded
                Assert.Equal(16, hist.Sum());

                // Capture still photo -> develops JPEG with active recipe cleanly
                await camVm.CapturePhotoAsync();
                Assert.False(string.IsNullOrWhiteSpace(camVm.LastCapturedPhotoPath));
                Assert.True(File.Exists(camVm.LastCapturedPhotoPath!));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public async Task CustomCubeLut_ImportMenuSeparationRenderingAndDelete_WorkEndToEnd()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_custom_lut_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string lutBaseDir = Path.Combine(tempDir, "luts");
                string rec709CubePath = Path.Combine(tempDir, "Warm_Mood.cube");
                string flog2CubePath = Path.Combine(tempDir, "Cine_FLog2_V1.cube");

                static string BuildTintCube(string title, int n, float rMul, float gMul, float bMul)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"TITLE \"{title}\"");
                    sb.AppendLine($"LUT_3D_SIZE {n}");
                    sb.AppendLine("DOMAIN_MIN 0.0 0.0 0.0");
                    sb.AppendLine("DOMAIN_MAX 1.0 1.0 1.0");
                    for (int b = 0; b < n; b++)
                    for (int g = 0; g < n; g++)
                    for (int r = 0; r < n; r++)
                    {
                        float rr = Math.Clamp((r / (float)(n - 1)) * rMul, 0f, 1f);
                        float gg = Math.Clamp((g / (float)(n - 1)) * gMul, 0f, 1f);
                        float bb = Math.Clamp((b / (float)(n - 1)) * bMul, 0f, 1f);
                        sb.AppendLine($"{rr:0.00000} {gg:0.00000} {bb:0.00000}");
                    }
                    return sb.ToString();
                }

                // 4^3 Rec.709/sRGB LUT and 5^3 F-Log2 LUT (verifies non-65 sizes work)
                File.WriteAllText(rec709CubePath, BuildTintCube("Warm Mood 4x4", 4, 1.0f, 0.7f, 0.3f));
                File.WriteAllText(flog2CubePath, BuildTintCube("Cine FLog2 Test", 5, 0.6f, 1.0f, 0.8f));

                var lutService = new Fujify.Services.PhotoEditor.OfficialLutService(lutBaseDir);
                var imported = await lutService.ImportCustomLutFilesAsync(new[] { rec709CubePath, flog2CubePath });
                Assert.Equal(2, imported.Count);

                var warmSpec = imported.First(s => s.DisplayName == "Warm Mood 4x4");
                Assert.Equal(4, warmSpec.GridSize);
                Assert.Equal(Fujify.Services.PhotoEditor.CustomLutInputSpace.Rec709Srgb, warmSpec.InputSpace);

                var flog2Spec = imported.First(s => s.DisplayName == "Cine FLog2 Test");
                Assert.Equal(5, flog2Spec.GridSize);
                Assert.Equal(Fujify.Services.PhotoEditor.CustomLutInputSpace.FLog2, flog2Spec.InputSpace);

                // Toggle input space persistence
                lutService.SetCustomLutInputSpace(warmSpec.Id, Fujify.Services.PhotoEditor.CustomLutInputSpace.FLog2);
                Assert.Equal(Fujify.Services.PhotoEditor.CustomLutInputSpace.FLog2, lutService.TryGetCustomLutSpec(warmSpec.Id)?.InputSpace);
                lutService.SetCustomLutInputSpace(warmSpec.Id, Fujify.Services.PhotoEditor.CustomLutInputSpace.Rec709Srgb);

                // PhotoEditorViewModel separates Fuji Simulations and Custom LUTs in VisibleFilmOptions
                var engine = new Fujify.Services.PhotoEditor.RawPhotoRenderEngine(lutService);
                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    renderEngine: engine);
                Assert.True(vm.HasCustomLuts);
                Assert.Equal(2, vm.CustomLutOptions.Count);
                Assert.Contains(vm.VisibleFilmOptions, o => o.IsSectionHeader && o.DisplayName == Localization.LocalizationManager.Tr("EditorFujiSectionHeader"));
                Assert.Contains(vm.VisibleFilmOptions, o => o.IsSectionHeader && o.DisplayName == Localization.LocalizationManager.Tr("EditorCustomSectionHeader"));
                Assert.Contains(vm.VisibleFilmOptions, o => o.IsCustomLut && o.CustomLutId == warmSpec.Id);

                // Render with Custom LUT in RawPhotoRenderEngine and RealTimeFilmPreviewRenderer
                var decoded = new DecodedLinearRaw(
                    Enumerable.Repeat(0.25f, 4 * 4 * 3).ToArray(),
                    4,
                    4,
                    new[] { 1f, 1f, 1f },
                    new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                    0f,
                    1,
                    false);
                var customEdit = new Fujify.Services.PhotoEditor.RawEditParameters
                {
                    FilmProfile = Fujify.Services.PhotoEditor.FilmProfileId.CustomLut,
                    CustomLutId = warmSpec.Id,
                    LutStrength = 100f
                };
                var neutralEdit = new Fujify.Services.PhotoEditor.RawEditParameters
                {
                    FilmProfile = Fujify.Services.PhotoEditor.FilmProfileId.Neutral
                };
                var neutralOut = engine.Render(decoded, neutralEdit, 0f, 5500f, 0f).BgraBytes;
                var customOut = engine.Render(decoded, customEdit, 0f, 5500f, 0f).BgraBytes;
                // Warm Mood keeps Red ~1.0x and suppresses Blue ~0.3x relative to Neutral
                Assert.True(customOut[2] > customOut[0]);
                Assert.True(customOut[0] < neutralOut[0]);

                // Mobile RealTimeFilmPreviewRenderer uses the selected custom LUT too
                var previewRenderer = new Fujify.Services.Camera.RealTimeFilmPreviewRenderer(lutService);
                previewRenderer.RebuildCompositeLut(customEdit);
                byte[] src = new byte[4 * 4 * 4];
                byte[] dst = new byte[4 * 4 * 4];
                for (int i = 0; i < 16; i++)
                {
                    src[i * 4] = 200;
                    src[i * 4 + 1] = 200;
                    src[i * 4 + 2] = 200;
                    src[i * 4 + 3] = 255;
                }
                previewRenderer.ApplyToPreviewBgra(src, 4, 4, dst, null);
                Assert.True(dst[2] > dst[0]);

                // Delete custom LUT cleans up file & menu
                Assert.True(lutService.DeleteCustomLut(warmSpec.Id));
                vm.RefreshLutStatus();
                Assert.Single(vm.CustomLutOptions);
                Assert.Null(lutService.TryGetCustomLutSpec(warmSpec.Id));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void WindowBoundsAndFoldableSections_PersistAndRestoreCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_ui_prefs_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var settings1 = new SettingsService(settingsPath);
                settings1.Settings.WindowX = 140;
                settings1.Settings.WindowY = 85;
                settings1.Settings.WindowWidth = 1440;
                settings1.Settings.WindowHeight = 920;
                settings1.Settings.WindowIsMaximized = true;
                settings1.Settings.HasSavedWindowBounds = true;
                settings1.Save();

                var settings2 = new SettingsService(settingsPath);
                Assert.True(settings2.Settings.HasSavedWindowBounds);
                Assert.Equal(140, settings2.Settings.WindowX);
                Assert.Equal(85, settings2.Settings.WindowY);
                Assert.Equal(1440, settings2.Settings.WindowWidth);
                Assert.Equal(920, settings2.Settings.WindowHeight);
                Assert.True(settings2.Settings.WindowIsMaximized);

                // Screen clamping keeps visible multi-monitor coords and re-centers off-screen disconnected monitor coords
                var screens = new (Avalonia.PixelRect WorkingArea, double Scaling)[]
                {
                    (new Avalonia.PixelRect(0, 0, 1920, 1080), 1.0),
                    (new Avalonia.PixelRect(1920, 0, 2560, 1440), 1.0)
                };
                Assert.Null(Fujify.Views.MainWindow.ResolveClampedWindowPosition(new Avalonia.PixelPoint(2100, 120), 1200, 800, screens));
                var clamped = Fujify.Views.MainWindow.ResolveClampedWindowPosition(new Avalonia.PixelPoint(6000, 3000), 1200, 800, screens);
                Assert.NotNull(clamped);
                Assert.Equal(new Avalonia.PixelPoint(360, 140), clamped!.Value);

                // Foldable Lightroom-style inspector, filmstrip, solo accordion & section persistence
                var vm1 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings2);

                Assert.True(vm1.IsInspectorExpanded);
                Assert.True(vm1.IsFilmstripExpanded);
                Assert.True(vm1.IsWbSectionExpanded);
                Assert.False(vm1.IsHslSectionExpanded);
                Assert.Equal("Fold All", vm1.FoldAllButtonLabel);

                vm1.IsSoloAccordionMode = true;
                vm1.ToggleSectionCommand.Execute(PhotoEditorViewModel.SectionKeys.HslMixer);
                Assert.True(vm1.IsHslSectionExpanded);
                Assert.False(vm1.IsWbSectionExpanded);
                Assert.False(vm1.IsToneSectionExpanded);

                vm1.ToggleFoldAllSectionsCommand.Execute(null);
                Assert.False(vm1.HasAnySectionExpanded);
                Assert.Equal("Expand", vm1.FoldAllButtonLabel);

                vm1.ToggleFoldAllSectionsCommand.Execute(null);
                Assert.True(vm1.HasAnySectionExpanded);
                Assert.True(vm1.IsGradingSectionExpanded);
                Assert.Equal("Fold All", vm1.FoldAllButtonLabel);

                vm1.InspectorWidth = 344.0;
                vm1.ToggleFilmstripCommand.Execute(null);
                Assert.True(vm1.IsInspectorContainerVisible);
                Assert.False(vm1.IsFilmstripExpanded);
                Assert.Equal("▴", vm1.FilmstripFoldGlyph);

                // Fresh ViewModel restores inspector width, folded filmstrip, solo mode & expanded section list from settings.json
                var settings3 = new SettingsService(settingsPath);
                var vm2 = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settings3);

                Assert.True(vm2.IsInspectorContainerVisible);
                Assert.Equal(344.0, vm2.InspectorWidth, 2);
                Assert.False(vm2.IsFilmstripExpanded);
                Assert.True(vm2.IsSoloAccordionMode);
                Assert.True(vm2.IsGradingSectionExpanded);
                Assert.True(vm2.IsTransformSectionExpanded);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void FastMath_StageCaching_And_DisplayResolution_MatchReferenceAccuracy()
        {
            // 1. Verify FastLog2, FastExp2, FastEncodeFLog2 accuracy against exact MathF
            float[] probes = [0.0002f, 0.000889f, 0.01f, 0.18f, 0.45f, 1.0f, 3.2f];
            foreach (float v in probes)
            {
                Assert.InRange(MathF.Abs(FLog2ColorPipeline.FastLog2(v) - MathF.Log2(v)), 0f, 2e-5f);
                Assert.InRange(MathF.Abs(FLog2ColorPipeline.FastEncodeFLog2(v) - FLog2ColorPipeline.EncodeFLog2(v)), 0f, 2e-5f);
            }
            for (float e = -6f; e <= 6f; e += 0.37f)
            {
                float relErr = MathF.Abs(FLog2ColorPipeline.FastExp2(e) - MathF.Pow(2f, e)) / MathF.Pow(2f, e);
                Assert.InRange(relErr, 0f, 2e-5f);
            }

            // 2. Verify multi-stage caches (LinBase + Exposure drag fast-path + DehazeDark + PostColor + Texture/Clarity/Sharpen planes)
            int w = 96, h = 64;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 3;
                    px[idx] = 0.08f + 0.35f * (x / (float)w);
                    px[idx + 1] = 0.06f + 0.25f * (y / (float)h);
                    px[idx + 2] = 0.05f + 0.20f * (((x ^ y) & 7) / 7f);
                }
            }
            var raw = new DecodedLinearRaw(px, w, h, [1f, 1f, 1f, 1f], [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();
            var p = new RawEditParameters
            {
                FilmProfile = FilmProfileId.FLog2Flat,
                ExposureEv = 0.2f,
                Contrast = 18f,
                Dehaze = 25f,
                Saturation = 15f,
                Texture = 22f,
                Clarity = 18f,
                Sharpness = 30f,
                ColorNoiseReduction = 25f,
                NoiseReduction = 15f,
                Vignette = -20f
            };
            p.ColorMixer.Orange = new HslBandAdjustment(8f, 15f, -5f);
            p.ColorGrading.Midtones = new GradingWheel(42f, 24f, 4f);

            var rFull1 = engine.Render(raw, p, isInteractiveDraft: false);
            // Exposure drag fast-path + Dehaze/Plane caches
            p.ExposureEv = 0.65f;
            var rDraftExp = engine.Render(raw, p, isInteractiveDraft: true);
            var rExactExp = engine.Render(raw, p, isInteractiveDraft: false);
            Assert.Equal(w * h * 4, rDraftExp.BgraBytes.Length);
            double sumAbsDiff = 0;
            for (int i = 0; i < rDraftExp.BgraBytes.Length; i++)
            {
                sumAbsDiff += Math.Abs(rDraftExp.BgraBytes[i] - rExactExp.BgraBytes[i]);
            }
            Assert.True(sumAbsDiff / rDraftExp.BgraBytes.Length < 4.0);

            // Clarity / Texture / Sharpness drag hits PostColorBuf + cached blur planes cleanly
            p.Texture = 45f;
            var rTex = engine.Render(raw, p, isInteractiveDraft: true);
            Assert.NotEqual(rExactExp.BgraBytes, rTex.BgraBytes);

            // Zoomed ROI smart resampling matches target bounds
            var resampledRoi = RenderSupport.ResampleRegionLinearRaw(raw, 16, 8, 64, 48, 32, 24);
            Assert.Equal(32, resampledRoi.Width);
            Assert.Equal(24, resampledRoi.Height);

            // Display resolution target scaling
            var vm = new PhotoEditorViewModel(new TestDialogService(), new ThumbnailService(), new MetadataService());
            Assert.Equal(1920, vm.GetDisplayTargetLongEdge());
            vm.SetViewportPhysicalSize(2560, 1440);
            Assert.Equal(2560, vm.GetDisplayTargetLongEdge());
            vm.SetViewportPhysicalSize(5120, 2880);
            Assert.Equal(3200, vm.GetDisplayTargetLongEdge());
        }

        [Fact]
        public async Task LightroomMobileLayout_And_CameraFrameResilience_WorkCleanly()
        {
            var vm = new PhotoEditorViewModel(new TestDialogService(), new ThumbnailService(), new MetadataService());
            vm.IsMobileLayout = true;
            Assert.False(vm.IsDesktopLayout);
            Assert.False(vm.IsMobileDrawerOpen);
            Assert.False(vm.IsInspectorContainerVisible);

            // Selecting Color opens drawer cleanly with only color controls visible
            vm.SelectMobileTab("Color");
            Assert.True(vm.IsMobileDrawerOpen);
            Assert.True(vm.IsInspectorContainerVisible);
            Assert.True(vm.IsFullEditorWbVisible);
            Assert.True(vm.IsFullEditorHslMixerVisible);
            Assert.False(vm.IsFullEditorToneVisible);
            Assert.False(vm.IsFullEditorDetailVisible);

            // Tapping active Color tab again folds the drawer out of view for full-screen preview
            vm.SelectMobileTab("Color");
            Assert.False(vm.IsMobileDrawerOpen);
            Assert.False(vm.IsInspectorContainerVisible);

            // Returning to desktop restores full side-by-side layout visibility
            vm.IsMobileLayout = false;
            Assert.True(vm.IsDesktopLayout);
            Assert.True(vm.IsFullEditorToneVisible);
            Assert.True(vm.IsFullEditorDetailVisible);

            // Camera ViewModel handles undersized/invalid frames safely without throwing
            string dir = Path.Combine(Path.GetTempPath(), "fujifier_cam_res_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var mockCam = new TestMobileCameraService(dir);
                using var camVm = new PhotoCameraViewModel(null, null, null, mockCam);
                await camVm.StartCameraSessionAsync();
                // Deliver valid and malformed frames cleanly
                mockCam.RaiseFrame(new byte[4], 64, 64); // undersized - must not throw
                mockCam.RaiseFrame(new byte[4 * 4 * 4], 4, 4);
                await camVm.StopCameraSessionAsync();
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private sealed class TestMobileCameraService : Fujify.Services.Camera.IMobileCameraService
        {
            private readonly string _dir;
            public Fujify.Services.Camera.MobileCameraSettings LastAppliedSettings { get; private set; } = new();
            public event Action<byte[], int, int>? PreviewFrameReceived;
            public event Action<Fujify.Services.Camera.MobileCameraCapabilities>? CapabilitiesChanged;
            public event Action<double>? LevelAngleChanged;
            public event Action<string>? SessionLost { add { } remove { } }

            public TestMobileCameraService(string dir) => _dir = dir;

            public void SetViewfinderHost(Fujify.Services.Camera.ICameraViewfinderHost? host) { }
            public void UpdatePreviewShader(float[] rgbCube17, Fujify.Services.Camera.OpticalShaderParams optical) { }
            public void RaiseLevel(double angle) => LevelAngleChanged?.Invoke(angle);

            public Task<Fujify.Services.Camera.MobileCameraCapabilities> StartAsync(string? preferredLensId = null, CancellationToken ct = default)
            {
                var caps = new Fujify.Services.Camera.MobileCameraCapabilities
                {
                    IsAvailable = true,
                    SupportsManualIso = true,
                    MinIso = 50,
                    MaxIso = 3200,
                    SupportsManualShutter = true,
                    MinShutterSeconds = 1.0 / 4000.0,
                    MaxShutterSeconds = 0.5,
                    SupportsVariableAperture = true,
                    AvailableApertures = new[] { 1.8f, 2.8f },
                    CurrentApertureFStop = 1.8f,
                    SupportsManualFocus = true,
                    MinimumFocusDistanceDiopters = 10f,
                    SupportsRawCapture = false,
                    Lenses = new[] { new Fujify.Services.Camera.CameraLensOption("0", "1x Wide", false, 24f, 1.8f) },
                    ActiveLensId = "0"
                };
                CapabilitiesChanged?.Invoke(caps);
                PreviewFrameReceived?.Invoke(new byte[4 * 4 * 4], 4, 4);
                return Task.FromResult(caps);
            }

            public Task StopAsync() => Task.CompletedTask;
            public Task<Fujify.Services.Camera.MobileCameraCapabilities> SwitchLensAsync(string lensId, CancellationToken ct = default) => StartAsync(lensId, ct);
            public void ApplySettings(Fujify.Services.Camera.MobileCameraSettings settings) => LastAppliedSettings = settings;
            public void RaiseFrame(byte[] bgra, int w, int h) => PreviewFrameReceived?.Invoke(bgra, w, h);

            public Task<IReadOnlyList<Fujify.Services.Camera.CameraRawFrame>> CaptureRawBurstAsync(int frameCount, CancellationToken ct = default)
                => Task.FromResult<IReadOnlyList<Fujify.Services.Camera.CameraRawFrame>>(Array.Empty<Fujify.Services.Camera.CameraRawFrame>());

            public Task<bool> StartVideoRecordingAsync(string outputPath, bool recordAudio, CancellationToken ct = default)
                => Task.FromResult(false);

            public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default)
                => Task.FromResult<string?>(null);

            public Task<Fujify.Services.Camera.CameraCaptureResult> CapturePhotoAsync(bool captureRaw, CancellationToken ct = default)
            {
                string srcJpg = Path.Combine(_dir, "raw_capture.jpg");
                using (var bmp = new SkiaSharp.SKBitmap(16, 16, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque))
                using (var img = SkiaSharp.SKImage.FromBitmap(bmp))
                using (var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90))
                using (var fs = File.Create(srcJpg))
                {
                    data.SaveTo(fs);
                }
                return Task.FromResult(new Fujify.Services.Camera.CameraCaptureResult(true, srcJpg, null));
            }

            public void Dispose() { }
        }

        private sealed class TestSettingsService : ISettingsService
        {
            public AppSettings Settings { get; set; } = new();
            public void Save() { }
            public void Load() { }
        }

        private sealed class TestDialogService : IDialogService
        {
            public Task ShowMessageAsync(Avalonia.Controls.Window? owner, string title, string message, bool isSuccess = true) => Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(Avalonia.Controls.Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(Avalonia.Controls.Window? owner, string destinationFilePath) => Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenFileDialogAsync(Avalonia.Controls.Window? owner, string title, bool allowMultiple = true) => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(Array.Empty<string>());
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenCustomLutFilesDialogAsync(Avalonia.Controls.Window? owner, string title) => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(Array.Empty<string>());
            public Task<System.Collections.Generic.IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Avalonia.Controls.Window? owner, string title, System.Collections.Generic.IReadOnlyCollection<string>? supportedExtensions) => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Avalonia.Controls.Window? owner, string title) => Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Avalonia.Controls.Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Avalonia.Controls.Window? owner) => Task.CompletedTask;
        }

        [Fact]
        public void GpuShaderPipeline_CompilesAndMatchesCpuReferenceAndDecoupledDetailPlanes()
        {
            Assert.True(GpuPhotoRenderPipeline.IsSupported, $"SKSL compile error: {GpuPhotoRenderPipeline.CompileError}");

            int w = 48, h = 36;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 3;
                    px[idx] = 0.06f + 0.42f * (x / (float)w);
                    px[idx + 1] = 0.05f + 0.34f * (y / (float)h);
                    px[idx + 2] = 0.04f + 0.25f * (((x + y) % 5) / 4f);
                }
            }
            var raw = new DecodedLinearRaw(px, w, h, [1f, 1f, 1f, 1f], [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();
            var gpuPipeline = new GpuPhotoRenderPipeline();

            // Synthetic identity-plus-grade 17-grid 3D LUT for offline deterministic testing
            int lutN = 17;
            float[] lutData = new float[lutN * lutN * lutN * 3];
            for (int b = 0; b < lutN; b++)
            {
                for (int g = 0; g < lutN; g++)
                {
                    for (int r = 0; r < lutN; r++)
                    {
                        int idx = ((b * lutN + g) * lutN + r) * 3;
                        float fr = r / (float)(lutN - 1);
                        float fg = g / (float)(lutN - 1);
                        float fb = b / (float)(lutN - 1);
                        lutData[idx] = Math.Clamp(fr * 1.04f, 0f, 1f);
                        lutData[idx + 1] = Math.Clamp(fg * 0.98f + 0.01f, 0f, 1f);
                        lutData[idx + 2] = Math.Clamp(fb * 0.94f + 0.02f, 0f, 1f);
                    }
                }
            }
            var lut = new LutCube3D(lutN, lutData);

            var p = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                TemperatureKelvin = 5900f,
                Tint = 6f,
                ExposureEv = 0.45f,
                Contrast = 22f,
                Highlights = -25f,
                Shadows = 30f,
                Whites = 12f,
                Blacks = -14f,
                Saturation = 14f,
                Vibrance = 18f,
                Texture = 25f,
                Clarity = 20f,
                Sharpness = 35f,
                Vignette = -28f
            };
            p.ColorMixer.Blue = new HslBandAdjustment(10f, 16f, -6f);
            p.ColorGrading.Midtones = new GradingWheel(45f, 22f, 3f);

            // 1. CPU reference vs GPU shader pixel parity
            var cpuRes = engine.Render(raw, p);
            var baseSnap = engine.PrepareGpuBaseSnapshot(raw, p, isCroppedCanvas: true, isInteractiveDraft: false);
            var gpuFrame = new GpuRenderFrame(baseSnap, p, 0f, 5500f, 0f, false, w, h, FilmLut: null, CustomLutIsFLog2: false);
            byte[]? gpuBgra = GpuPhotoRenderPipeline.RenderToBgraBytes(gpuPipeline, gpuFrame);
            Assert.NotNull(gpuBgra);
            Assert.Equal(cpuRes.BgraBytes.Length, gpuBgra!.Length);

            double sumDiff = 0;
            for (int i = 0; i < cpuRes.BgraBytes.Length; i += 4)
            {
                sumDiff += Math.Abs(cpuRes.BgraBytes[i] - gpuBgra[i]);
                sumDiff += Math.Abs(cpuRes.BgraBytes[i + 1] - gpuBgra[i + 1]);
                sumDiff += Math.Abs(cpuRes.BgraBytes[i + 2] - gpuBgra[i + 2]);
            }
            double meanDiff = sumDiff / (w * h * 3.0);
            Assert.True(meanDiff < 3.5, $"Expected mean CPU vs GPU channel diff < 3.5, got {meanDiff:F2}");

            // 2. Changing Exposure, WB, Contrast, and LUT preserves exact same BaseVersion & DetailVersion (zero blur recompute!)
            var p2 = p.Clone();
            p2.ExposureEv = 1.15f;
            p2.TemperatureKelvin = 6400f;
            p2.Contrast = -15f;
            p2.Vignette = -55f;
            var cachedSnap = engine.TryGetCachedGpuBaseSnapshot(raw, p2, isCroppedCanvas: true, isInteractiveDraft: false);
            Assert.NotNull(cachedSnap);
            Assert.Equal(baseSnap.BaseVersion, cachedSnap!.BaseVersion);
            Assert.Equal(baseSnap.DetailVersion, cachedSnap.DetailVersion);

            // 3. 3D LUT GPU frame renders distinctly and validly
            var gpuLutFrame = new GpuRenderFrame(cachedSnap, p2, 0f, 5500f, 0f, false, w, h, FilmLut: lut, CustomLutIsFLog2: true);
            byte[]? gpuLutBgra = GpuPhotoRenderPipeline.RenderToBgraBytes(gpuPipeline, gpuLutFrame);
            Assert.NotNull(gpuLutBgra);
            Assert.NotEqual(gpuBgra, gpuLutBgra);

            // 4. Cropped zoomed ROI GPU frame matches full-frame vignette/tone center region accurately
            int rx = 12, ry = 8, rw = 24, rh = 20;
            var roiRaw = RenderSupport.ResampleRegionLinearRaw(raw, rx, ry, rw, rh, rw, rh);
            var roiBaseSnap = engine.PrepareGpuBaseSnapshot(roiRaw, p, isCroppedCanvas: true, isInteractiveDraft: false, isRoiCache: true);
            var roiFrame = new GpuRenderFrame(
                roiBaseSnap, p, 0f, 5500f, 0f, false, w, h, FilmLut: null, CustomLutIsFLog2: false,
                RoiNormX: rx / (float)w, RoiNormY: ry / (float)h, RoiNormW: rw / (float)w, RoiNormH: rh / (float)h,
                RoiPixelOffsetX: rx, RoiPixelOffsetY: ry);
            byte[]? gpuRoiBgra = GpuPhotoRenderPipeline.RenderToBgraBytes(gpuPipeline, roiFrame);
            Assert.NotNull(gpuRoiBgra);

            double roiSumDiff = 0;
            for (int y = 0; y < rh; y++)
            {
                for (int x = 0; x < rw; x++)
                {
                    int fullIdx = ((ry + y) * w + (rx + x)) * 4;
                    int roiIdx = (y * rw + x) * 4;
                    roiSumDiff += Math.Abs(gpuBgra[fullIdx] - gpuRoiBgra![roiIdx]);
                    roiSumDiff += Math.Abs(gpuBgra[fullIdx + 1] - gpuRoiBgra[roiIdx + 1]);
                    roiSumDiff += Math.Abs(gpuBgra[fullIdx + 2] - gpuRoiBgra[roiIdx + 2]);
                }
            }
            double roiMeanDiff = roiSumDiff / (rw * rh * 3.0);
            Assert.True(roiMeanDiff < 2.5, $"Expected cropped GPU ROI vs full GPU center diff < 2.5, got {roiMeanDiff:F2}");
        }

        [Fact]
        public void NativeGpuRenderer_MatchesAbiStructLayoutAndHeadlessWgpuParity()
        {
            // Verify C# NativeGpuUniforms matches Rust #[repr(C)] NativeGpuUniforms (37 Vec4f = 592 bytes)
            Assert.Equal(592, System.Runtime.InteropServices.Marshal.SizeOf<NativeGpuUniforms>());
            Assert.Equal(1u, RenderGpuNative.rgpu_abi_version());

            using var session = new NativeGpuSession();
            if (!session.Create(RenderGpuNative.HandleHeadless, UIntPtr.Zero, UIntPtr.Zero, 64, 48))
            {
                // Headless CI runner without GPU/WARP/SwiftShader adapter: ABI & FFI symbol loading verified cleanly
                return;
            }

            int w = 48, h = 32;
            float[] px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    px[i] = 0.04f + 0.45f * (x / (float)(w - 1));
                    px[i + 1] = 0.06f + 0.40f * (y / (float)(h - 1));
                    px[i + 2] = 0.08f + 0.30f * ((x + y) / (float)(w + h - 2));
                }
            }
            var raw = new DecodedLinearRaw(px, w, h, [1f, 1f, 1f, 1f], [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f], 0f, 1, false);
            var engine = new RawPhotoRenderEngine();
            var p = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                TemperatureKelvin = 5800f,
                Tint = 5f,
                ExposureEv = 0.35f,
                Contrast = 18f,
                Highlights = -20f,
                Shadows = 25f,
                Saturation = 12f,
                Vibrance = 15f,
                Texture = 20f,
                Clarity = 15f,
                Sharpness = 30f,
                Vignette = -22f
            };
            p.ColorMixer.Blue = new HslBandAdjustment(8f, 14f, -4f);
            p.ColorGrading.Midtones = new GradingWheel(42f, 20f, 2f);

            var cpuRes = engine.Render(raw, p);
            var nativeSnap = engine.PrepareGpuBaseSnapshot(raw, p, isCroppedCanvas: true, isInteractiveDraft: false, includeSkiaResources: false);
            Assert.Null(nativeSnap.BaseImage);
            Assert.NotNull(nativeSnap.BaseHalfRgba);

            var frame = new GpuRenderFrame(nativeSnap, p, 0f, 5500f, 0f, false, w, h, FilmLut: null, CustomLutIsFLog2: false);
            session.SetViewportRect(0, 0, w, h, w, h, presentIfReady: false);
            Assert.True(session.RenderFrame(frame, roiFrame: null, present: false));

            byte[] nativeBgra = new byte[w * h * 4];
            Assert.True(session.RenderHeadlessBgra((uint)w, (uint)h, nativeBgra));

            double sumDiff = 0;
            for (int i = 0; i < cpuRes.BgraBytes.Length; i += 4)
            {
                sumDiff += Math.Abs(cpuRes.BgraBytes[i] - nativeBgra[i]);
                sumDiff += Math.Abs(cpuRes.BgraBytes[i + 1] - nativeBgra[i + 1]);
                sumDiff += Math.Abs(cpuRes.BgraBytes[i + 2] - nativeBgra[i + 2]);
            }
            double meanDiff = sumDiff / (w * h * 3.0);
            Assert.True(meanDiff < 4.0, $"Expected CPU vs Native wgpu mean channel diff < 4.0, got {meanDiff:F2}");
        }

        [Fact]
        public void FilmstripMultiSelection_CtrlAndShiftClick_SyncSelectedAndExportScopeWorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_multiselect_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string[] paths = Enumerable.Range(1, 5)
                    .Select(i =>
                    {
                        string p = Path.Combine(tempDir, $"IMG_{i:D4}.ARW");
                        File.WriteAllBytes(p, [1, 2, 3]);
                        return p;
                    })
                    .ToArray();

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths(paths, selectFirst: true);
                Assert.Equal(5, vm.Photos.Count);
                Assert.Same(vm.Photos[0], vm.SelectedPhoto);
                Assert.Equal(1, vm.SelectedPhotosCount);
                Assert.False(vm.HasMultiSelection);

                // Shift+Click index 2 -> selects 0, 1, 2 with active = 2
                vm.SelectPhotoFromFilmstrip(vm.Photos[2], ctrlPressed: false, shiftPressed: true);
                Assert.Equal(3, vm.SelectedPhotosCount);
                Assert.True(vm.HasMultiSelection);
                Assert.True(vm.Photos[0].IsSelected && vm.Photos[1].IsSelected && vm.Photos[2].IsSelected);
                Assert.False(vm.Photos[3].IsSelected || vm.Photos[4].IsSelected);
                Assert.Same(vm.Photos[2], vm.SelectedPhoto);
                Assert.True(vm.Photos[2].IsActive);
                Assert.False(vm.Photos[0].IsActive);

                // Shift+Click back to index 1 (anchor remains 0) -> shrinks range to 0, 1
                vm.SelectPhotoFromFilmstrip(vm.Photos[1], ctrlPressed: false, shiftPressed: true);
                Assert.Equal(2, vm.SelectedPhotosCount);
                Assert.True(vm.Photos[0].IsSelected && vm.Photos[1].IsSelected);
                Assert.False(vm.Photos[2].IsSelected);

                // Ctrl+Click index 4 -> adds 4 to selection (0, 1, 4) and makes 4 active
                vm.SelectPhotoFromFilmstrip(vm.Photos[4], ctrlPressed: true, shiftPressed: false);
                Assert.Equal(3, vm.SelectedPhotosCount);
                Assert.True(vm.Photos[0].IsSelected && vm.Photos[1].IsSelected && vm.Photos[4].IsSelected);
                Assert.Same(vm.Photos[4], vm.SelectedPhoto);

                // Ctrl+Click index 1 -> removes 1 from selection (0, 4 remain)
                vm.SelectPhotoFromFilmstrip(vm.Photos[1], ctrlPressed: true, shiftPressed: false);
                Assert.Equal(2, vm.SelectedPhotosCount);
                Assert.False(vm.Photos[1].IsSelected);
                Assert.True(vm.Photos[0].IsSelected && vm.Photos[4].IsSelected);

                // Sync settings while multi-selected (active = 4) -> modifies 0 only, leaves 1, 2, 3 untouched
                vm.SelectedPhoto!.EditParameters.ExposureEv = 1.45f;
                vm.SelectedPhoto.EditParameters.Contrast = 24f;
                vm.SyncToBatchCommand.Execute(null);
                Assert.Equal(1.45f, vm.Photos[0].EditParameters.ExposureEv, 2);
                Assert.Equal(24f, vm.Photos[0].EditParameters.Contrast, 2);
                Assert.Equal(0f, vm.Photos[1].EditParameters.ExposureEv, 2);
                Assert.Equal(0f, vm.Photos[2].EditParameters.ExposureEv, 2);
                Assert.Equal(0f, vm.Photos[3].EditParameters.ExposureEv, 2);

                // Opening Export Modal with multi-selection pre-selects Selected batch scope
                vm.OpenExportModalCommand.Execute(null);
                Assert.Equal(PhotoEditorViewModel.PhotoExportBatchScope.Selected, vm.ExportBatchScope);
                Assert.True(vm.ExportSelectedInBatch);
                vm.CloseExportModalCommand.Execute(null);

                // Clear multi-selection -> single selected only, Export modal falls back to Current
                vm.ClearFilmstripSelectionCommand.Execute(null);
                Assert.Equal(1, vm.SelectedPhotosCount);
                Assert.False(vm.HasMultiSelection);
                vm.OpenExportModalCommand.Execute(null);
                Assert.Equal(PhotoEditorViewModel.PhotoExportBatchScope.Current, vm.ExportBatchScope);
                vm.CloseExportModalCommand.Execute(null);

                // Select All, Pin as Reference, Reset Selected Edits, and Remove Selected
                vm.SelectAllFilmstripCommand.Execute(null);
                Assert.Equal(5, vm.SelectedPhotosCount);
                Assert.Equal("Export Selected (5)...", vm.ContextExportLabel);
                Assert.Equal("Sync Settings to Selected (5)...", vm.ContextSyncSettingsLabel);
                Assert.Equal("Remove Selected (5)", vm.ContextRemoveLabel);

                vm.PinPhotoAsReferenceCommand.Execute(vm.Photos[2]);
                Assert.Same(vm.Photos[2], vm.ReferencePhoto);

                vm.ClearFilmstripSelectionCommand.Execute(null);
                vm.SelectPhotoFromFilmstrip(vm.Photos[0], ctrlPressed: false, shiftPressed: false);
                vm.SelectPhotoFromFilmstrip(vm.Photos[4], ctrlPressed: true, shiftPressed: false);
                Assert.Equal(2, vm.SelectedPhotosCount);

                vm.ResetPhotosEditsCommand.Execute(vm.Photos[0]);
                Assert.Equal(0f, vm.Photos[0].EditParameters.ExposureEv, 2);
                Assert.Equal(0f, vm.Photos[4].EditParameters.ExposureEv, 2);

                vm.RemoveContextPhotosCommand.Execute(vm.Photos[0]);
                Assert.Equal(3, vm.Photos.Count);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void FLog2ColorPipeline_FastExp2_HandlesSubUlpsBelowZeroAndNaNWithoutIndexOutOfRange()
        {
            Assert.InRange(FLog2ColorPipeline.FastExp2(-1e-9f), 0.9999f, 1.0001f);
            Assert.InRange(FLog2ColorPipeline.FastExp2(-1e-30f), 0.9999f, 1.0001f);
            Assert.InRange(FLog2ColorPipeline.FastExp2(-0f), 0.9999f, 1.0001f);
            Assert.InRange(FLog2ColorPipeline.FastExp2(0f), 0.9999f, 1.0001f);
            Assert.Equal(1f, FLog2ColorPipeline.FastExp2(float.NaN), 4);
            Assert.InRange(FLog2ColorPipeline.FastExp2(float.NegativeInfinity), 0f, 1e-6f);
            Assert.InRange(FLog2ColorPipeline.FastExp2(float.PositiveInfinity), 16777000f, 16777300f);
        }

        [Fact]
        public void InspectorSidebar_AlwaysVisibleOnDesktop_AndClampsSavedWidthWithinMinAndMax()
        {
            var settingsSvc = new TestSettingsService();
            settingsSvc.Settings.EditorInspectorExpanded = false; // legacy collapsed flag should no longer hide desktop sidebar
            settingsSvc.Settings.EditorInspectorWidth = 900.0;   // exceeds max

            var vm = new PhotoEditorViewModel(
                new TestDialogService(),
                new ThumbnailService(),
                new MetadataService(),
                settingsService: settingsSvc);

            Assert.True(vm.IsInspectorExpanded);
            Assert.True(vm.IsInspectorContainerVisible);
            Assert.Equal(PhotoEditorViewModel.MaxInspectorWidth, vm.InspectorWidth, 2);

            vm.InspectorWidth = 100.0;
            Assert.Equal(PhotoEditorViewModel.MinInspectorWidth, vm.InspectorWidth, 2);
            Assert.Equal(PhotoEditorViewModel.MinInspectorWidth, settingsSvc.Settings.EditorInspectorWidth, 2);

            vm.InspectorWidth = 360.0;
            Assert.Equal(360.0, vm.InspectorWidth, 2);
            Assert.Equal(360.0, settingsSvc.Settings.EditorInspectorWidth, 2);
        }

        [Fact]
        public async Task LibraryCatalog_AddRemoveFolder_MultiSelectAndOpenToConvertOrEditor_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lib_{Guid.NewGuid():N}");
            string subDir = Path.Combine(tempDir, "Day1");
            Directory.CreateDirectory(subDir);
            try
            {
                string f1 = Path.Combine(tempDir, "A_001.RAF");
                string f2 = Path.Combine(tempDir, "B_002.DNG");
                string f3 = Path.Combine(subDir, "C_003.ARW");
                string ignored = Path.Combine(tempDir, "notes.txt");
                File.WriteAllBytes(f1, [1, 2, 3]);
                File.WriteAllBytes(f2, [1, 2, 3]);
                File.WriteAllBytes(f3, [1, 2, 3]);
                File.WriteAllText(ignored, "ignore");

                var settingsSvc = new TestSettingsService();
                var catalogSvc = new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false);
                catalogSvc.UpsertEntry(f2, new RawEditParameters { ExposureEv = 0.7f });

                IReadOnlyList<string>? convertedPaths = null;
                IReadOnlyList<string>? editedPaths = null;

                var lib = new LibraryViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    settingsSvc,
                    catalogSvc,
                    new[] { ".raf", ".dng", ".arw" },
                    ownerResolver: () => null,
                    openInConvert: p => convertedPaths = p,
                    openInEditor: p => editedPaths = p);

                Assert.False(lib.HasCatalogFolders);
                Assert.True(lib.AddFolderPath(tempDir));
                Assert.True(lib.HasCatalogFolders);
                Assert.Single(settingsSvc.Settings.LibraryFolders);

                // Wait briefly for async folder enumeration to populate
                for (int i = 0; i < 40 && lib.FilteredPhotos.Count < 3; i++)
                {
                    await Task.Delay(25);
                }

                Assert.Equal(3, lib.FilteredPhotos.Count);
                Assert.True(lib.FilteredPhotos.First(p => p.FilePath == f2).HasCatalogEdits);

                // Shift+Click selects range [0..1] -> Open to Editor & Convert send those 2 paths
                lib.SelectPhoto(lib.FilteredPhotos[0], ctrlPressed: false, shiftPressed: false);
                lib.SelectPhoto(lib.FilteredPhotos[1], ctrlPressed: false, shiftPressed: true);
                Assert.Equal(2, lib.SelectedPhotosCount);

                lib.OpenSelectedInEditorCommand.Execute(null);
                Assert.NotNull(editedPaths);
                Assert.Equal(2, editedPaths!.Count);

                lib.OpenSelectedInConvertCommand.Execute(null);
                Assert.NotNull(convertedPaths);
                Assert.Equal(2, convertedPaths!.Count);

                // Remove root folder -> catalog is empty again
                var rootNode = lib.FolderRoots.First(r => r.IsRoot);
                lib.RemoveFolderCommand.Execute(rootNode);
                Assert.False(lib.HasCatalogFolders);
                Assert.Empty(lib.FilteredPhotos);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void FujifilmRecipeParser_ParsesStandardOnlineRecipeFormat()
        {
            const string recipe = """
                Film Simulation: Reala Ace
                Dynamic Range: DR400
                Grain Effect: Strong, Small
                Color Chrome Effect: Weak
                Color Chrome FX Blue: Weak
                White Balance: 5500K, -1 Red & -1 Blue
                Highlight: -1
                Shadow: -0.5
                Color: -2
                Sharpness: -1
                High ISO NR: -4
                Clarity: -2
                """;

            var result = FujifilmRecipeParser.Parse(recipe);

            Assert.True(result.Success);
            Assert.Equal(12, result.SettingsAppliedCount);
            Assert.Empty(result.UnrecognizedLines);

            var p = result.Parameters;
            Assert.Equal(FilmProfileId.RealaAce, p.FilmProfile);
            Assert.Equal(400, p.DynamicRange);
            Assert.Equal(EffectStrength.Strong, p.Grain);
            Assert.Equal(65f, p.GrainAmount, 1);
            Assert.Equal(GrainSizeOption.Small, p.GrainSize);
            Assert.Equal(EffectStrength.Weak, p.ColorChrome);
            Assert.Equal(EffectStrength.Weak, p.ColorChromeBlue);
            Assert.Equal(WhiteBalancePreset.Custom, p.WhiteBalance);
            Assert.Equal(5500f, p.TemperatureKelvin, 1);
            Assert.Equal(-1, p.WbShiftRed);
            Assert.Equal(-1, p.WbShiftBlue);
            Assert.Equal(-25f, p.Highlights, 1);
            // Fuji Shadow -0.5 lifts shadows (+12.5f in RawEditParameters.Shadows)
            Assert.Equal(12.5f, p.Shadows, 1);
            Assert.Equal(-25f, p.Saturation, 1);
            Assert.Equal(0f, p.Sharpness, 1);
            Assert.Equal(0f, p.NoiseReduction, 1);
            Assert.Equal(-30f, p.Clarity, 1);
        }

        [Fact]
        public void FujifilmRecipeParser_HandlesDiverseFormatsAndOnlineVariants()
        {
            const string messy = """
                **Kodak Tri-X Look**
                - **Film Sim**: Acros+R
                • D Range - 200%
                * Grain Effect = Weak / Large
                WB: Daylight, R:+3 B:-4
                Tone Curve: H−1.5 S+2
                Exposure Compensation: +1/3 to +2/3
                Noise Reduction: +2
                Sharp: +1
                Colour: +3
                Color Chrome = Strong; FX Blue = Off
                ISO: 640-3200
                https://example.com/recipe
                """;

            var result = FujifilmRecipeParser.Parse(messy);

            Assert.True(result.Success);
            Assert.Equal("Kodak Tri-X Look", result.DetectedTitle);
            Assert.Equal(FilmProfileId.Acros, result.Parameters.FilmProfile);
            Assert.Equal(MonoColorFilter.Red, result.Parameters.MonoFilter);
            Assert.Equal(200, result.Parameters.DynamicRange);
            Assert.Equal(EffectStrength.Weak, result.Parameters.Grain);
            Assert.Equal(GrainSizeOption.Large, result.Parameters.GrainSize);
            Assert.Equal(WhiteBalancePreset.Daylight, result.Parameters.WhiteBalance);
            Assert.Equal(3, result.Parameters.WbShiftRed);
            Assert.Equal(-4, result.Parameters.WbShiftBlue);
            Assert.Equal(-37.5f, result.Parameters.Highlights, 1);
            Assert.Equal(-50f, result.Parameters.Shadows, 1);
            Assert.InRange(result.Parameters.ExposureEv, 0.45f, 0.55f);
            Assert.Equal(40f, result.Parameters.NoiseReduction, 1);
            Assert.Equal(20f, result.Parameters.Sharpness, 1);
            Assert.Equal(37.5f, result.Parameters.Saturation, 1);
            Assert.Equal(EffectStrength.Strong, result.Parameters.ColorChrome);
            Assert.Equal(EffectStrength.Off, result.Parameters.ColorChromeBlue);
            Assert.Empty(result.UnrecognizedLines);
        }

        [Fact]
        public void FujifilmRecipeParser_ToleratesSpellingMistakesInKeysAndValues()
        {
            const string typos = """
                Film Simualtion: Realla Ace
                Dyamic Range DR 400
                Clor Chrom Efekt: Week
                Grain Efect: Stong, Larg
                Whit Balnce: 5600k, +2 Red -3 Blu
                Heighlight: -1
                Shadw: +1.5
                Clarty: -2
                """;

            var result = FujifilmRecipeParser.Parse(typos);

            Assert.True(result.Success);
            Assert.Equal(8, result.SettingsAppliedCount);
            Assert.Equal(FilmProfileId.RealaAce, result.Parameters.FilmProfile);
            Assert.Equal(400, result.Parameters.DynamicRange);
            Assert.Equal(EffectStrength.Weak, result.Parameters.ColorChrome);
            Assert.Equal(EffectStrength.Strong, result.Parameters.Grain);
            Assert.Equal(GrainSizeOption.Large, result.Parameters.GrainSize);
            Assert.Equal(WhiteBalancePreset.Custom, result.Parameters.WhiteBalance);
            Assert.Equal(5600f, result.Parameters.TemperatureKelvin, 1);
            Assert.Equal(2, result.Parameters.WbShiftRed);
            Assert.Equal(-3, result.Parameters.WbShiftBlue);
            Assert.Equal(-25f, result.Parameters.Highlights, 1);
            Assert.Equal(-37.5f, result.Parameters.Shadows, 1);
            Assert.Equal(-30f, result.Parameters.Clarity, 1);
            Assert.Contains(result.MatchedFields, f => f.WasFuzzyMatched);
        }

        [Fact]
        public void PhotoEditorViewModel_ImportPlainTextRecipe_AppliesPreservingCropAndSavesPreset()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_import_txt_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string raw1 = Path.Combine(tempDir, "shot1.RAF");
                File.WriteAllBytes(raw1, [1, 2, 3]);

                var settingsSvc = new TestSettingsService();
                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: settingsSvc,
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths([raw1], selectFirst: true);
                vm.SelectedPhoto!.EditParameters.CropLeft = 0.1f;
                vm.SelectedPhoto!.EditParameters.CropWidth = 0.8f;

                vm.ImportRecipeText = """
                    Summer Street Chrome
                    Film Simulation: Classic Chrome
                    Dynamic Range: DR200
                    Grain Effect: Weak, Small
                    White Balance: Auto (Ambience Priority), R:-1 B:+2
                    Highlight: +1
                    Shadow: -0.5
                    Color: +2
                    Clarity: -3
                    """;

                Assert.True(vm.CanApplyImportedTextRecipe);
                Assert.Contains("Classic Chrome", vm.ImportRecipeParseSummary, StringComparison.OrdinalIgnoreCase);

                bool ok = vm.TryApplyPlainTextRecipe(vm.ImportRecipeText, saveAsPreset: true, explicitName: null);
                Assert.True(ok);

                // Preserves framing crop while applying recipe values
                Assert.Equal(0.1f, vm.CropLeft, 2);
                Assert.Equal(0.8f, vm.CropWidth, 2);
                Assert.Equal(200, vm.DynamicRange);
                Assert.Equal(EffectStrength.Weak, vm.Grain);
                Assert.Equal(-1, vm.WbShiftRed);
                Assert.Equal(2, vm.WbShiftBlue);
                Assert.Equal(1.0, vm.FujiHighlightTone, 2);
                Assert.Equal(-0.5, vm.FujiShadowTone, 2);
                Assert.Equal(2, vm.FujiColorStep);
                Assert.Equal(-3, vm.FujiClarityStep);

                // Saved preset uses parsed title and persists
                Assert.Single(vm.SavedRecipes);
                Assert.Equal("Summer Street Chrome", vm.SavedRecipes[0].Name);
                Assert.Single(settingsSvc.Settings.SavedRecipes);

                // Undo cleanly restores pre-import state
                Assert.True(vm.CanUndo);
                vm.UndoCommand.Execute(null);
                Assert.Equal(100, vm.DynamicRange);
                Assert.Equal(EffectStrength.Off, vm.Grain);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void LightroomPresetImporter_ParsesXmpPresetWithCalibrationParametricAndMasks()
        {
            const string xmp = """
                <x:xmpmeta xmlns:x="adobe:ns:meta/">
                 <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                  <rdf:Description rdf:about=""
                    xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
                    crs:ProcessVersion="15.4"
                    crs:CameraProfile="Camera Classic Chrome"
                    crs:Contrast2012="24"
                    crs:Highlights2012="-35"
                    crs:Shadows2012="28"
                    crs:ParametricShadows="12"
                    crs:ParametricDarks="-10"
                    crs:ParametricLights="14"
                    crs:ParametricHighlights="-16"
                    crs:HueAdjustmentOrange="-8"
                    crs:SaturationAdjustmentBlue="-22"
                    crs:ColorGradeShadowHue="210"
                    crs:ColorGradeShadowSat="18"
                    crs:ShadowTint="-15"
                    crs:BlueHue="-45"
                    crs:BlueSaturation="30"
                    crs:GrainAmount="28"
                    crs:GrainSize="35">
                   <crs:Name><rdf:Alt><rdf:li xml:lang="x-default">Cinematic Teal</rdf:li></rdf:Alt></crs:Name>
                   <crs:Group><rdf:Alt><rdf:li xml:lang="x-default">Film Pack</rdf:li></rdf:Alt></crs:Group>
                   <crs:ToneCurvePV2012>
                    <rdf:Seq>
                     <rdf:li>0, 12</rdf:li>
                     <rdf:li>128, 134</rdf:li>
                     <rdf:li>255, 244</rdf:li>
                    </rdf:Seq>
                   </crs:ToneCurvePV2012>
                   <crs:MaskGroupBasedCorrections>
                    <rdf:Seq>
                     <rdf:li crs:What="Correction" crs:CorrectionName="Top Sky" crs:CorrectionActive="true" crs:LocalExposure2012="-0.5">
                      <crs:CorrectionMasks>
                       <rdf:Seq>
                        <rdf:li rdf:parseType="Resource">
                         <rdf:Description crs:What="Mask/Gradient" crs:ZeroX="0.5" crs:ZeroY="0.5" crs:FullX="0.5" crs:FullY="0.0"/>
                        </rdf:li>
                       </rdf:Seq>
                      </crs:CorrectionMasks>
                     </rdf:li>
                    </rdf:Seq>
                   </crs:MaskGroupBasedCorrections>
                  </rdf:Description>
                 </rdf:RDF>
                </x:xmpmeta>
                """;

            var res = LightroomPresetImporter.ImportFromText(xmp, "Fallback");
            Assert.True(res.Success);
            Assert.NotNull(res.Recipe);
            var rec = res.Recipe!;

            Assert.Equal("Cinematic Teal", rec.Name);
            Assert.Equal("Film Pack", rec.GroupName);
            Assert.Equal("XMP", rec.SourceFormat);
            Assert.True(rec.PreservesExposure);
            Assert.True(rec.PreservesWhiteBalance);
            Assert.Equal(FilmProfileId.ClassicChrome, rec.Parameters.FilmProfile);
            Assert.Equal(24f, rec.Parameters.Contrast, 1);
            Assert.Equal(-35f, rec.Parameters.Highlights, 1);
            Assert.Equal(12f, rec.Parameters.ParametricCurve.Shadows, 1);
            Assert.Equal(-16f, rec.Parameters.ParametricCurve.Highlights, 1);
            Assert.Equal(-8f, rec.Parameters.ColorMixer.Orange.Hue, 1);
            Assert.Equal(-22f, rec.Parameters.ColorMixer.Blue.Saturation, 1);
            Assert.Equal(210f, rec.Parameters.ColorGrading.Shadows.Hue, 1);
            Assert.Equal(-15f, rec.Parameters.Calibration.ShadowTint, 1);
            Assert.Equal(-45f, rec.Parameters.Calibration.BlueHue, 1);
            Assert.Equal(30f, rec.Parameters.Calibration.BlueSaturation, 1);
            Assert.Equal(3, rec.Parameters.CurveRgb.Count);
            Assert.Single(rec.Parameters.Masks);
            Assert.Equal(MaskComponentType.LinearGradient, rec.Parameters.Masks[0].Components[0].Type);
        }

        [Fact]
        public void LightroomPresetImporter_ParsesLegacyLrTemplateWithSplitToningAndBwMix()
        {
            const string lrTemplate = """
                s = {
                    id = "abc-123",
                    internalName = "Monochrome Silver",
                    title = "Monochrome Silver",
                    type = "Develop",
                    value = {
                        settings = {
                            ConvertToGrayscale = true,
                            Contrast2012 = 30,
                            GrayMixerRed = 40,
                            GrayMixerOrange = 25,
                            GrayMixerBlue = -55,
                            SplitToningHighlightHue = 45,
                            SplitToningHighlightSaturation = 22,
                            SplitToningShadowHue = 225,
                            SplitToningShadowSaturation = 18,
                            SplitToningBalance = -20,
                            ToneCurvePV2012 = {
                                0, 0,
                                64, 52,
                                192, 208,
                                255, 255
                            },
                        },
                    },
                    version = 0,
                }
                """;

            var res = LightroomPresetImporter.ImportFromText(lrTemplate, "Mono");
            Assert.True(res.Success);
            var rec = res.Recipe!;
            Assert.Equal("LRTEMPLATE", rec.SourceFormat);
            Assert.Equal("Monochrome Silver", rec.Name);
            Assert.True(rec.Parameters.ConvertToGrayscale);
            Assert.Equal(40f, rec.Parameters.GrayscaleMix.Red, 1);
            Assert.Equal(-55f, rec.Parameters.GrayscaleMix.Blue, 1);
            Assert.Equal(225f, rec.Parameters.ColorGrading.Shadows.Hue, 1);
            Assert.Equal(18f, rec.Parameters.ColorGrading.Shadows.Saturation, 1);
            Assert.Equal(45f, rec.Parameters.ColorGrading.Highlights.Hue, 1);
            Assert.Equal(-20f, rec.Parameters.ColorGrading.Balance, 1);
            Assert.Equal(4, rec.Parameters.CurveRgb.Count);
        }

        [Fact]
        public void PhotoEditorViewModel_ImportLightroomZip_PreservesOmittedWbExposureAndSupportsAmountSlider()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lr_zip_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string zipPath = Path.Combine(tempDir, "pack.zip");
                using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("Warm/GoldenFade.xmp");
                    using var writer = new StreamWriter(entry.Open());
                    writer.Write("""
                        <x:xmpmeta xmlns:x="adobe:ns:meta/">
                         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                          <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
                            crs:Contrast2012="20"
                            crs:Vibrance="30"
                            crs:BlueHue="-40"
                            crs:ParametricHighlights="-20">
                           <crs:Name><rdf:Alt><rdf:li>Golden Fade</rdf:li></rdf:Alt></crs:Name>
                          </rdf:Description>
                         </rdf:RDF>
                        </x:xmpmeta>
                        """);
                }

                string rawPath = Path.Combine(tempDir, "test.RAF");
                File.WriteAllBytes(rawPath, [1, 2, 3]);

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths([rawPath], selectFirst: true);
                vm.ExposureEv = 0.75f;
                vm.TemperatureKelvin = 6100f;

                int count = vm.ImportLightroomPresetFiles([zipPath]);
                Assert.Equal(1, count);
                Assert.Single(vm.SavedRecipes);
                Assert.Equal("Warm", vm.SavedRecipes[0].GroupName);

                // Preset omitted Exposure2012 & Temperature -> photo's existing Exposure/WB stay intact!
                Assert.Equal(0.75f, vm.ExposureEv, 2);
                Assert.Equal(6100f, vm.TemperatureKelvin, 1);
                Assert.Equal(20f, vm.Contrast, 1);
                Assert.Equal(30f, vm.Vibrance, 1);
                Assert.Equal(-40f, vm.CalBlueHue, 1);
                Assert.Equal(-20f, vm.ParametricHighlights, 1);

                // Preset Amount slider scales effect dynamically relative to baseline
                Assert.True(vm.HasActiveSavedRecipe);
                Assert.True(vm.IsFullEditorMode);
                Assert.True(vm.IsEditorPresetsPanelVisible);
                Assert.False(vm.IsFilmRecipesPanelVisible);
                Assert.True(vm.HasActiveEditorPreset);
                Assert.Single(vm.EditorPresetsList);
                Assert.Empty(vm.FilmRecipesList);

                vm.ActivePresetAmount = 50.0;
                Assert.Equal(10f, vm.Contrast, 1);
                Assert.Equal(15f, vm.Vibrance, 1);
                Assert.Equal(-20f, vm.CalBlueHue, 1);
                Assert.Equal(0.75f, vm.ExposureEv, 2);

                vm.ActivePresetAmount = 150.0;
                Assert.Equal(30f, vm.Contrast, 1);
                Assert.Equal(45f, vm.Vibrance, 1);

                // Switching to Film Recipe mode hides Presets & Preset Amount and exposes Saved Film Recipes only
                vm.SetEditorModeCommand.Execute("FilmRecipe");
                Assert.True(vm.IsFilmRecipesPanelVisible);
                Assert.False(vm.IsEditorPresetsPanelVisible);
                Assert.False(vm.HasActiveEditorPreset);

                Assert.True(vm.TryApplyPlainTextRecipe("Film Simulation: Classic Chrome\nHighlight: +1", saveAsPreset: true, explicitName: "Fuji Walk"));
                Assert.Single(vm.FilmRecipesList);
                Assert.Single(vm.EditorPresetsList);

                // Opening Import Text Recipe modal hides Native GPU HWND surface so dialog is never obscured
                vm.SetNativeGpuAvailable(true);
                vm.IsImportTextRecipeModalOpen = true;
                Assert.False(vm.IsNativeGpuSurfaceVisible);
                vm.IsImportTextRecipeModalOpen = false;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RenderEngine_CalibrationParametricCurveAndBwMix_AffectPixelsCleanly()
        {
            // 3 pixels wide x 2 tall: col0=Neutral Gray, col1=Red patch, col2=Blue patch
            var pixels = new float[3 * 2 * 3];
            for (int y = 0; y < 2; y++)
            {
                int row = y * 3 * 3;
                // Neutral gray
                pixels[row + 0] = 0.25f; pixels[row + 1] = 0.25f; pixels[row + 2] = 0.25f;
                // Red patch
                pixels[row + 3] = 0.55f; pixels[row + 4] = 0.08f; pixels[row + 5] = 0.08f;
                // Blue patch
                pixels[row + 6] = 0.08f; pixels[row + 7] = 0.08f; pixels[row + 8] = 0.55f;
            }
            var raw = new DecodedLinearRaw(
                pixels, 3, 2,
                [1f, 1f, 1f],
                [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
                0f, 1, false);

            var engine = new RawPhotoRenderEngine(new OfficialLutService(Path.Combine(Path.GetTempPath(), $"nolut_{Guid.NewGuid():N}")));

            // 1. Calibration + Parametric Curve keeps gray neutral while shifting Blue primary toward Cyan
            var calParams = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                Calibration = new CameraCalibrationSettings { BlueHue = -80f, BlueSaturation = 50f },
                ParametricCurve = new ParametricCurveSettings { Lights = 35f, Darks = -25f }
            };
            float[] calOut = engine.RenderToDisplaySrgbFloat(raw, calParams);
            Assert.Equal(calOut[0], calOut[1], 3);
            Assert.Equal(calOut[1], calOut[2], 3);
            Assert.True(calOut[7] > calOut[6] + 0.05f); // Shifted Blue pixel gained Green relative to Red

            // 2. B&W Grayscale Mix collapses R=G=B and brightens Red relative to darkened Blue
            var bwParams = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                ConvertToGrayscale = true,
                GrayscaleMix = new GrayscaleMixSettings { Red = 80f, Blue = -80f }
            };
            float[] bwOut = engine.RenderToDisplaySrgbFloat(raw, bwParams);
            Assert.Equal(bwOut[3], bwOut[4], 3);
            Assert.Equal(bwOut[4], bwOut[5], 3);
            Assert.Equal(bwOut[6], bwOut[7], 3);
            Assert.True(bwOut[3] > bwOut[6] + 0.15f);
        }

        [Fact]
        public void DialogService_ResolveAndroidStoragePathString_HandlesPrimaryHomeRawAndSdCard()
        {
            Assert.Equal("/storage/emulated/0/DCIM/Camera", DialogService.ResolveAndroidStoragePathString("primary:DCIM/Camera"));
            Assert.Equal("/storage/emulated/0/Documents/DNGs", DialogService.ResolveAndroidStoragePathString("home:DNGs"));
            Assert.Equal("/storage/emulated/0/Download/Photos", DialogService.ResolveAndroidStoragePathString("raw:/storage/emulated/0/Download/Photos"));
            Assert.Equal("/storage/1234-5678/RAW", DialogService.ResolveAndroidStoragePathString("content://com.android.externalstorage.documents/tree/1234-5678%3ARAW"));
        }

        [Fact]
        public async Task LibraryViewModel_UsesPlatformSafBridge_WhenPosixDirectoryMissing()
        {
            const string virtualRoot = "/saf_virtual/CameraDngs";
            const string virtualSub = "/saf_virtual/CameraDngs/Sub";
            const string file1 = "/saf_virtual/CameraDngs/IMG_001.DNG";
            const string file2 = "/saf_virtual/CameraDngs/Sub/IMG_002.dng";
            string stagedTmp = Path.Combine(Path.GetTempPath(), $"fujify_saf_test_{Guid.NewGuid():N}.dng");
            File.WriteAllBytes(stagedTmp, [1, 2, 3, 4]);

            var prevExists = DialogService.PlatformDirectoryExistsResolver;
            var prevEnum = DialogService.PlatformDirectoryEnumerator;
            var prevMat = DialogService.PlatformFileMaterializer;

            try
            {
                DialogService.PlatformDirectoryExistsResolver = p =>
                    string.Equals(p, virtualRoot, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p, virtualSub, StringComparison.OrdinalIgnoreCase);

                DialogService.PlatformDirectoryEnumerator = p =>
                {
                    if (string.Equals(p, virtualRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        return new[]
                        {
                            new PlatformDirectoryEntry(file1, "IMG_001.DNG", false, 1024 * 1024),
                            new PlatformDirectoryEntry(virtualSub, "Sub", true, 0),
                            new PlatformDirectoryEntry("/saf_virtual/CameraDngs/ignore.jpg", "ignore.jpg", false, 500)
                        };
                    }
                    if (string.Equals(p, virtualSub, StringComparison.OrdinalIgnoreCase))
                    {
                        return new[]
                        {
                            new PlatformDirectoryEntry(file2, "IMG_002.dng", false, 2048 * 1024)
                        };
                    }
                    return null;
                };

                DialogService.PlatformFileMaterializer = _ => stagedTmp;

                var settingsSvc = new TestSettingsService();
                var catalogSvc = new PhotoCatalogService(Path.Combine(Path.GetTempPath(), $"cat_{Guid.NewGuid():N}.json"), persistToDisk: false);
                var tcsEdited = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);

                var lib = new LibraryViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    settingsSvc,
                    catalogSvc,
                    new[] { ".raf", ".dng", ".arw" },
                    ownerResolver: () => null,
                    openInConvert: _ => { },
                    openInEditor: p => tcsEdited.TrySetResult(p));

                Assert.True(lib.AddFolderPath(virtualRoot));

                for (int i = 0; i < 40 && lib.FilteredPhotos.Count < 2; i++)
                {
                    await Task.Delay(25);
                }

                Assert.Equal(2, lib.FilteredPhotos.Count);
                Assert.Contains(lib.FilteredPhotos, p => p.FileName == "IMG_001.DNG");
                Assert.Contains(lib.FilteredPhotos, p => p.FileName == "IMG_002.dng");

                lib.OpenSelectedInEditorCommand.Execute(null);
                var sent = await Task.WhenAny(tcsEdited.Task, Task.Delay(2000));
                Assert.Same(tcsEdited.Task, sent);
                var resultPaths = await tcsEdited.Task;
                Assert.Equal(2, resultPaths.Count);
                Assert.All(resultPaths, p => Assert.Equal(stagedTmp, p));
            }
            finally
            {
                DialogService.PlatformDirectoryExistsResolver = prevExists;
                DialogService.PlatformDirectoryEnumerator = prevEnum;
                DialogService.PlatformFileMaterializer = prevMat;
                try { if (File.Exists(stagedTmp)) File.Delete(stagedTmp); } catch { }
            }
        }

        [Fact]
        public void PhotoEditorViewModel_MobileSubmenuDrawer_HidesFilmstripBarToSaveSpace()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_filmbar_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string dng = Path.Combine(tempDir, "test.dng");
                File.WriteAllBytes(dng, [1, 2, 3, 4]);

                var vm = new PhotoEditorViewModel(
                    new TestDialogService(),
                    new ThumbnailService(),
                    new MetadataService(),
                    settingsService: new TestSettingsService(),
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false));

                vm.OpenPaths(new[] { dng }, selectFirst: false);
                Assert.True(vm.HasPhotos);

                // Desktop keeps filmstrip visible regardless of drawer state
                vm.IsMobileLayout = false;
                vm.IsMobileDrawerOpen = false;
                Assert.True(vm.IsFilmstripBarVisible);
                vm.IsMobileDrawerOpen = true;
                Assert.True(vm.IsFilmstripBarVisible);

                // Mobile shows filmstrip when drawer is closed, hides it when submenu opens over it
                vm.IsMobileLayout = true;
                vm.IsMobileDrawerOpen = false;
                Assert.True(vm.IsFilmstripBarVisible);

                vm.SelectMobileTab("Light");
                Assert.True(vm.IsMobileDrawerOpen);
                Assert.False(vm.IsFilmstripBarVisible);

                vm.CloseMobileDrawerCommand.Execute(null);
                Assert.False(vm.IsMobileDrawerOpen);
                Assert.True(vm.IsFilmstripBarVisible);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void UltraHdrJpegEncoder_EncodesValidGainmapAndContainerXmp()
        {
            byte[] primaryJpg;
            byte[] sdrBgra = new byte[32 * 32 * 4];
            for (int i = 0; i < 32 * 32; i++)
            {
                sdrBgra[i * 4] = 200;
                sdrBgra[i * 4 + 1] = 210;
                sdrBgra[i * 4 + 2] = 240;
                sdrBgra[i * 4 + 3] = 255;
            }
            using (var bmp = new SkiaSharp.SKBitmap(32, 32, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque))
            {
                System.Runtime.InteropServices.Marshal.Copy(sdrBgra, 0, bmp.GetPixels(), sdrBgra.Length);
                using var img = SkiaSharp.SKImage.FromBitmap(bmp);
                using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
                primaryJpg = data.ToArray();
            }

            byte[] ultraHdr = UltraHdrJpegEncoder.EncodeFromSdrBytes(primaryJpg, sdrBgra, 32, 32, highlightBoostEv: 2.5f);
            Assert.True(ultraHdr.Length > primaryJpg.Length + 100);
            Assert.Equal((byte)0xFF, ultraHdr[0]);
            Assert.Equal((byte)0xD8, ultraHdr[1]);
            Assert.Equal((byte)0xFF, ultraHdr[^2]);
            Assert.Equal((byte)0xD9, ultraHdr[^1]);

            string ascii = System.Text.Encoding.ASCII.GetString(ultraHdr);
            Assert.Contains("hdrgm:Version=\"1.0\"", ascii);
            Assert.Contains("Item:Semantic=\"GainMap\"", ascii);
            Assert.Contains("MPF\0", ascii);
        }

        [Fact]
        public void RawBurstStackerAndDngWriter_StacksBurstAppliesSuperResAndWritesValidDng()
        {
            const int w = 16, h = 16;
            var frames = new List<Fujify.Services.Camera.CameraRawFrame>();
            for (int f = 0; f < 4; f++)
            {
                ushort[] px = new ushort[w * h];
                for (int i = 0; i < px.Length; i++)
                {
                    px[i] = (ushort)(1000 + f * 10);
                }
                frames.Add(new Fujify.Services.Camera.CameraRawFrame
                {
                    Pixels = px,
                    Width = w,
                    Height = h,
                    CfaPattern = 0,
                    BlackLevels = [64f, 64f, 64f, 64f],
                    WhiteLevel = 4095f,
                    Make = "TestCam",
                    Model = "BurstSensor"
                });
            }

            var stacked = Fujify.Services.Camera.RawBurstStackerAndDngWriter.StackBurst(frames, enableSuperResolution: false);
            Assert.Equal(w, stacked.Width);
            Assert.Equal(h, stacked.Height);
            Assert.InRange(stacked.Pixels[0], (ushort)1000, (ushort)1040);

            var sr = Fujify.Services.Camera.RawBurstStackerAndDngWriter.StackBurst(frames, enableSuperResolution: true);
            Assert.Equal(w * 2, sr.Width);
            Assert.Equal(h * 2, sr.Height);

            string tempDng = Path.Combine(Path.GetTempPath(), $"fujify_burst_{Guid.NewGuid():N}.dng");
            try
            {
                Fujify.Services.Camera.RawBurstStackerAndDngWriter.WriteDng(sr, tempDng);
                byte[] dngBytes = File.ReadAllBytes(tempDng);
                Assert.True(dngBytes.Length > sr.Width * sr.Height * 2);
                Assert.Equal((byte)'I', dngBytes[0]);
                Assert.Equal((byte)'I', dngBytes[1]);
                Assert.Equal((ushort)42, BitConverter.ToUInt16(dngBytes, 2));
            }
            finally
            {
                try { if (File.Exists(tempDng)) File.Delete(tempDng); } catch { }
            }
        }

        [Fact]
        public async Task PhotoCameraViewModel_HyperfocalGridBurstAndOpticalShaders_WorkCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_cam_adv_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var mockCam = new TestMobileCameraService(tempDir);
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "cat.json"), persistToDisk: false),
                    cameraService: mockCam);

                await vm.StartCameraSessionAsync();

                // Grid cycling
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.RuleOfThirds, vm.GridMode);
                vm.CycleGridModeCommand.Execute(null);
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.GoldenRatio, vm.GridMode);
                vm.CycleGridModeCommand.Execute(null);
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.Crosshair, vm.GridMode);
                vm.CycleGridModeCommand.Execute(null);
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.Diagonal, vm.GridMode);
                vm.CycleGridModeCommand.Execute(null);
                Assert.Equal(Fujify.Services.Camera.FrameGridMode.Off, vm.GridMode);

                // Hyperfocal calculation & lock
                float hypD = PhotoCameraViewModel.CalculateHyperfocalDiopters(24f, 1.8f);
                Assert.True(hypD > 0f && hypD < 1f);
                vm.SetHyperfocalFocusCommand.Execute(null);
                Assert.True(vm.IsManualFocus);
                Assert.True(vm.IsHyperfocalActive);
                Assert.True(mockCam.LastAppliedSettings.FocusDistanceDiopters > 0f);

                // Burst cycling
                vm.CycleRawBurstModeCommand.Execute(null);
                Assert.Equal(RawBurstStackMode.Stack4x, vm.RawBurstMode);
                vm.CycleRawBurstModeCommand.Execute(null);
                Assert.Equal(RawBurstStackMode.SuperRes2x, vm.RawBurstMode);

                // Optical shader recipe parameters
                vm.BleachBypass = 40f;
                vm.HighlightDiffusion = 35f;
                vm.Halation = 25f;
                vm.Fade = 20f;
                await Task.Delay(50);

                var renderer = new Fujify.Services.Camera.RealTimeFilmPreviewRenderer();
                renderer.RebuildCompositeLut(new RawEditParameters
                {
                    FilmProfile = FilmProfileId.ClassicChrome,
                    BleachBypass = 50f,
                    Fade = 30f
                });
                var cube = renderer.GetCompositeCubeCopy();
                Assert.Equal(33, Fujify.Services.Camera.RealTimeFilmPreviewRenderer.CubeSize);
                Assert.Equal(33 * 33 * 33 * 3, cube.Length);
                Assert.True(cube[0] > 0.01f); // Matte Fade lifts pure black (0,0,0)
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
