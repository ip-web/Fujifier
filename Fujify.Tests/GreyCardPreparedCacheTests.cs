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
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S30: the prepared mosaic is bounded by the same interactive
    /// budget as the detail cache, reports its bytes/counters, and is
    /// released when a full develop supersedes it. S38: the crop path
    /// (and so the prepared mosaic) is taken only with the capture
    /// sharpen off; with it on, the ROI uses the full develop and the
    /// mosaic is not cut.
    /// </summary>
    [Trait("Category", "Native")]
    public class GreyCardPreparedCacheTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardPreparedCacheTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task BudgetBindsPreparedCacheAndFullDevelopReleasesIt()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            // 1 MiB: the prepared mosaic is over the budget and is not kept.
            // The open is full first: a finite constructor budget would
            // make OpenAsync choose the reduced interactive picture.
            using (var tight = new GreyCardRenderEngine())
            using (var image = await tight.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 0, DecodeFullResolution: true)))
            {
                Assert.Equal(GreyCardNative.Ok,
                    GreyCardNative.gc_set_detail_budget(
                        tight.HandleForTests, 1UL * 1024 * 1024));
                await RenderRoi(tight, image, captureSharpen: false);
                var first = tight.GetPreparedCacheInfo(image);
                Assert.Equal(1_048_576UL, first.Budget);
                Assert.Equal(0UL, first.Bytes);
                Assert.Equal(0UL, first.Hits);
                Assert.Equal(1UL, first.Misses);
                Assert.Equal(1UL, first.Evictions);

                await RenderRoi(tight, image, captureSharpen: false);
                var second = tight.GetPreparedCacheInfo(image);
                Assert.Equal(0UL, second.Bytes);
                Assert.Equal(2UL, second.Misses);
                _output.WriteLine(
                    "1 MiB budget: bytes {0}, hits {1}, misses {2}, evictions {3}",
                    second.Bytes, second.Hits, second.Misses, second.Evictions);
            }

            // The default 512 MiB native budget keeps the small frame's
            // prepared mosaic, serves the second ROI, and releases it
            // when a full develop is made.
            using (var engine = new GreyCardRenderEngine())
            using (var image = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 0, DecodeFullResolution: true)))
            {
                await RenderRoi(engine, image, captureSharpen: false);
                var kept = engine.GetPreparedCacheInfo(image);
                Assert.True(kept.Bytes > 0);
                Assert.Equal(1UL, kept.Misses);

                await RenderRoi(engine, image, captureSharpen: false);
                var hit = engine.GetPreparedCacheInfo(image);
                Assert.Equal(kept.Bytes, hit.Bytes);
                Assert.Equal(1UL, hit.Hits);

                await engine.RenderPreviewAsync(
                    image, NeutralEdit(), 0f, image.Metadata.AsShotKelvin,
                    image.Metadata.AsShotTint,
                    new RenderPreviewRequest(TargetWidth: 512, TargetHeight: 342));
                var released = engine.GetPreparedCacheInfo(image);
                Assert.Equal(0UL, released.Bytes);
                Assert.True(released.Evictions >= 1UL);
                _output.WriteLine(
                    "default budget: kept {0:N0} B, hit {1}, then released (evictions {2})",
                    kept.Bytes, hit.Hits, released.Evictions);
            }

            // S38: with the capture sharpen on (the default), the ROI does
            // not cut the mosaic — the automatic threshold and blend are
            // the whole picture's — so the full develop serves it and the
            // prepared cache sees no bytes and no miss.
            using (var engine = new GreyCardRenderEngine())
            using (var image = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 0, DecodeFullResolution: true)))
            {
                await RenderRoi(engine, image);
                var bypassed = engine.GetPreparedCacheInfo(image);
                Assert.Equal(0UL, bypassed.Bytes);
                Assert.Equal(0UL, bypassed.Hits);
                Assert.Equal(0UL, bypassed.Misses);
                _output.WriteLine(
                    "capture sharpen on: prepared cache bypassed (bytes {0}, hits {1}, misses {2})",
                    bypassed.Bytes, bypassed.Hits, bypassed.Misses);
            }
        }

        private static Task RenderRoi(GreyCardRenderEngine engine, IOpenImage image, bool captureSharpen = true) =>
            engine.RenderPreviewAsync(
                image, NeutralEdit(captureSharpen), 0f, image.Metadata.AsShotKelvin,
                image.Metadata.AsShotTint,
                new RenderPreviewRequest(
                    RoiX: 0, RoiY: 0, RoiW: 512, RoiH: 384,
                    TargetWidth: 512, TargetHeight: 384));

        private static RawEditParameters NeutralEdit(bool captureSharpen = true) => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot,
            ExposureEv = 0f,
            GreyCardCaptureSharpenEnabled = captureSharpen
        };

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
