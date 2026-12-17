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
using Xunit.Abstractions;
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
        private readonly ITestOutputHelper _output;

        public RenderEngineContractTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void Factory_DefaultsToGreyCard()
        {
            Assert.Equal(RenderEngineKind.GreyCard, RenderEngineFactory.ResolveKind());
            Assert.True(RenderEngineFactory.TryParseKind("fujify", out var legacy));
            Assert.Equal(RenderEngineKind.GreyCard, legacy);
            Assert.True(RenderEngineFactory.TryParseKind("GreyCard", out var grey));
            Assert.Equal(RenderEngineKind.GreyCard, grey);
            Assert.False(RenderEngineFactory.TryParseKind("other", out _));
        }

        [Fact]
        public async Task GreyCardSelection_ReportsPreviewWhenNativeIsPresent()
        {
            await using var engine = RenderEngineFactory.Create();
            Assert.Equal(RenderEngineKind.GreyCard, engine.Kind);
            if (GreyCardNative.IsAvailable)
            {
                Assert.True(engine.Capabilities.IsAvailable);
                Assert.True(engine.Capabilities.SupportsPreview);
                Assert.Null(engine.Capabilities.FallbackReason);
                Assert.True(engine.Capabilities.SupportsExport);
                Assert.True(engine.Capabilities.SupportsRoi);
                Assert.True(engine.Capabilities.SupportsDraft);
            }
            else
            {
                Assert.False(engine.Capabilities.IsAvailable);
                Assert.NotNull(engine.Capabilities.FallbackReason);
                Assert.False(engine.Capabilities.SupportsPreview);
            }

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.OpenAsync("missing.raw"));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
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
        public async Task GreyCardSelection_PreviewPrimary_OtherOperationsFallBack()
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            await using var engine = RenderEngineFactory.Create();
            Assert.Equal(RenderEngineKind.GreyCard, engine.Kind);
            Assert.Null(engine.Capabilities.FallbackReason);

            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 256));
            var edit = new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat };
            var frame = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest());
            Assert.Equal(image.Width * image.Height * 4, frame.BgraBytes.Length);

            var scope = await engine.ComputeScopesAsync(
                frame.BgraBytes, frame.Width, frame.Height, ScopeKind.Waveform, 80, 40);
            Assert.NotNull(scope);

            string dir = Path.Combine(Path.GetTempPath(), $"fujify_export_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string output = Path.Combine(dir, "preview.png");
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
