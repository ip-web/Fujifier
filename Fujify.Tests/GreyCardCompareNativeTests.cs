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
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S34: the real GreyCard engine's before render. The neutral request
    /// must ignore the film/tone/detail edits and match a fresh open at its
    /// defaults, while the edited render must differ. Skips without the
    /// native library or the test RAW.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class GreyCardCompareNativeTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardCompareNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task NeutralCompare_MatchesFreshDefaults_AndDiffersFromEdited()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edited = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                Contrast = 35f,
                Saturation = 40f,
                Clarity = 30f,
                Texture = 25f,
                Vignette = -20f,
                Grain = EffectStrength.Strong,
                GrainAmount = 40f
            };
            // S46: an active Point Color swatch, so the edited render
            // exercises the native stage through the mapper's JSON and
            // the neutral frame proves the compare drops it.
            edited.PointColors.Add(new PointColorTarget
            {
                Lum = 0.62f,
                Chroma = 0.12f,
                HueDeg = 35f,
                HueShift = 20f,
                SatShift = -40f,
                Variance = 10f,
                Range = 60f
            });

            byte[] neutral;
            byte[] editedPixels;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutral = await RenderAsync(engine, image, edited, lift, forceNeutral: true);
                editedPixels = await RenderAsync(engine, image, edited, lift, forceNeutral: false);
            }

            byte[] fresh;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                fresh = await RenderAsync(
                    engine, image, new RawEditParameters { FilmProfile = FilmProfileId.Neutral },
                    lift, forceNeutral: true);
            }

            Assert.Equal(fresh, neutral);
            Assert.True(neutral.Length == editedPixels.Length);
            Assert.NotEqual(neutral, editedPixels);
        }

        private static async Task<byte[]> RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float baseLift,
            bool forceNeutral)
        {
            var frame = await engine.RenderPreviewAsync(
                image, edit, baseLift, 5500f, 0f,
                new RenderPreviewRequest(ForceNeutralCompare: forceNeutral));
            return frame.BgraBytes;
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
