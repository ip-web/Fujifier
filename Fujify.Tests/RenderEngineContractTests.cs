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
    public class RenderEngineContractTests
    {
        [Fact]
        public void Factory_DefaultsToFujify()
        {
            string? old = Environment.GetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, null);
                Assert.Equal(RenderEngineKind.Fujify, RenderEngineFactory.ResolveKind());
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
        public async Task GreyCardSelection_FailsClearly()
        {
            string? old = Environment.GetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, "GreyCard");
                await using var engine = RenderEngineFactory.Create();
                Assert.Equal(RenderEngineKind.GreyCard, engine.Kind);
                Assert.False(engine.Capabilities.IsAvailable);

                var ex = await Assert.ThrowsAsync<RenderEngineUnavailableException>(
                    () => engine.OpenAsync("missing.raw"));
                Assert.Contains("not implemented", ex.Message, StringComparison.OrdinalIgnoreCase);

                await Assert.ThrowsAsync<RenderEngineUnavailableException>(
                    () => engine.ExportAsync("in.raw", "out.jpg", new RawEditParameters(),
                        new PhotoExportSettings()));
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

            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(raw))
            {
                return;
            }

            await using var engine = RenderEngineFactory.Create(RenderEngineKind.Fujify);
            Assert.True(engine.Capabilities.IsAvailable);
            Assert.Equal(RenderEngineKind.Fujify, engine.Kind);

            using var image = await engine.OpenAsync(raw, maxEdge: 320);
            Assert.True(image.Width > 0 && image.Height > 0);
            Assert.True(image.Width <= 320 && image.Height <= 320);
            Assert.NotNull(image.LegacyLinearPixels);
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
            Assert.Equal(image.Width * image.Height, full.HistLuma.Sum());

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
            Assert.Equal(120 * 60 * 4, scope!.Length);

            string outDir = Path.Combine(Path.GetTempPath(), $"fujify_contract_{Guid.NewGuid():N}");
            Directory.CreateDirectory(outDir);
            try
            {
                string outJpg = Path.Combine(outDir, "contract.jpg");
                await engine.ExportAsync(raw, outJpg, edit, new PhotoExportSettings
                {
                    Format = PhotoExportFormat.Jpeg,
                    Quality = 85,
                    LongEdge = 320
                });
                Assert.True(File.Exists(outJpg));
                Assert.True(new FileInfo(outJpg).Length > 0);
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
            Assert.True(expected.HistLuma.SequenceEqual(actual.HistLuma));
            Assert.True(expected.HistR.SequenceEqual(actual.HistR));

            var expectedScope = ScopeRenderer.Render(
                expected.BgraBytes, expected.Width, expected.Height, ScopeKind.Parade, 80, 40);
            var actualScope = await adapter.ComputeScopesAsync(
                actual.BgraBytes, actual.Width, actual.Height, ScopeKind.Parade, 80, 40);
            Assert.NotNull(expectedScope);
            Assert.NotNull(actualScope);
            Assert.True(expectedScope!.SequenceEqual(actualScope!));
        }

        [Fact]
        public async Task FujifyAdapter_Export_MatchesDirectEngine()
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
        public async Task FujifyAdapter_Cancel_AfterCompletedRender_IsSafe()
        {
            await using var engine = RenderEngineFactory.Create(RenderEngineKind.Fujify);
            engine.Cancel();
            await engine.DisposeAsync();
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