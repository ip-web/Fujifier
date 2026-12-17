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
    /// S22: the full-open detail cache is keyed by the white balance and
    /// the detail/noise/defringe settings, bounded by an explicit budget,
    /// and the interactive budget turns a full open into a reduced one
    /// before the working set is allocated.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardDetailCacheTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardDetailCacheTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task InteractiveBudget_OpensTheReducedPicture()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            const long budget = 48L * 1024 * 1024;
            await using var engine = new GreyCardRenderEngine(budget);
            Assert.Equal(budget, engine.Capabilities.InteractiveDetailBudgetBytes);
            using var image = await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));

            long workingBytes = (long)image.Width * image.Height * 12;
            _output.WriteLine(
                "S22 budget probe: budget {0:F0} MB, opened {1}x{2}, {3:F1} MB, full {4}",
                budget / 1048576.0, image.Width, image.Height, workingBytes / 1048576.0,
                image.Metadata.HasFullResolution);
            Assert.False(image.Metadata.HasFullResolution,
                "A finite budget below the full working set must open the reduced picture.");
            Assert.True(workingBytes <= budget * 11 / 10,
                $"Reduced working set {workingBytes} exceeds the budget {budget}.");
        }

        [Fact]
        public async Task FullOpen_CachesJustTheLastDetailResult()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            using var image = await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var (tw, th) = GreyCardGroundTruthSupport.ScaleTo(image.Width, image.Height, 1024);
            var request = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: tw, TargetHeight: th);

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                Texture = 50f,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false
            };

            async Task RenderAsync()
            {
                await engine.RenderPreviewAsync(
                    image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                    request);
            }

            await RenderAsync();
            var afterMiss = engine.GetDetailCacheInfo(image);
            await RenderAsync();
            var afterHit = engine.GetDetailCacheInfo(image);
            edit.Texture = 60f;
            await RenderAsync();
            var afterChange = engine.GetDetailCacheInfo(image);
            await RenderAsync();
            var afterHit2 = engine.GetDetailCacheInfo(image);

            _output.WriteLine(
                "S22 cache: miss {0} / {1:F1} MB, hit {2}, changed {3}, hit {4}, budget {5:F0} MB",
                afterMiss.Misses, afterMiss.Bytes / 1048576.0, afterHit.Hits,
                afterChange.Misses, afterHit2.Hits, afterHit2.Budget / 1048576.0);

            Assert.Equal(1UL, afterMiss.Misses);
            Assert.Equal(0UL, afterMiss.Hits);
            Assert.True(afterMiss.Bytes > 0, "The detail result should be cached.");
            Assert.Equal(1UL, afterHit.Hits);
            Assert.Equal(1UL, afterHit.Misses);
            Assert.Equal(2UL, afterChange.Misses);
            Assert.Equal(1UL, afterChange.Hits);
            Assert.Equal(2UL, afterHit2.Hits);

            // An entry over the budget is not kept: the next change evicts.
            Assert.Equal(GreyCardNative.Ok,
                GreyCardNative.gc_set_detail_budget(engine.HandleForTests, 1024 * 1024));
            edit.Texture = 70f;
            await RenderAsync();
            var evicted = engine.GetDetailCacheInfo(image);
            await RenderAsync();
            var evictedAgain = engine.GetDetailCacheInfo(image);
            _output.WriteLine(
                "S22 cache over budget: bytes {0:F1} MB, misses {1}, hits {2}",
                evicted.Bytes / 1048576.0, evictedAgain.Misses, evictedAgain.Hits);
            Assert.Equal(0UL, evicted.Bytes);
            Assert.Equal(4UL, evictedAgain.Misses);
            Assert.Equal(2UL, evictedAgain.Hits);
        }
    }
}
