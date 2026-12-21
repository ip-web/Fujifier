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
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S5 parity gate: DR200 must render the same bytes whether it comes from
    /// the old continuous slider stored as 200 or from the new discrete step.
    /// This is a separate class so the six existing
    /// <see cref="GreyCardByteIdentityTests"/> hashes stay untouched.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Fast")]
    public class GreyCardDynamicRangeParityTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardDynamicRangeParityTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task Dr200PreviewIsByteIdenticalForTheLegacySliderAndTheDiscreteStep()
        {
            if (!TestRequirements.Platform(_output, "Windows x64",
                    OperatingSystem.IsWindows() &&
                    RuntimeInformation.ProcessArchitecture == Architecture.X64)) return;
            if (!TestRequirements.Native(_output, "GreyCard render engine",
                    GreyCardRenderEngine.IsNativeAvailable)) return;

            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw)) return;

            // The pre-S5 representation: the continuous slider at 200 sitting
            // on top of a DR400 step.
            var legacySlider = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                DynamicRange = DynamicRangeChoice.Dr400,
                GreyCardDynamicRange = 200f
            };
            // The post-S5 representation: one discrete step, no override.
            var discrete = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                DynamicRange = DynamicRangeChoice.Dr200
            };

            // Exact engine mapping first: the emitted develop JSON is identical.
            Assert.Equal(
                GreyCardEditMapper.ToJson(discrete),
                GreyCardEditMapper.ToJson(legacySlider));

            await using var engine = new GreyCardRenderEngine();
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);

            var (tw, th) = TargetOf(image.Width, image.Height, 512);
            var request = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: tw, TargetHeight: th);
            var legacyFrame = await engine.RenderPreviewAsync(
                image, legacySlider, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            var discreteFrame = await engine.RenderPreviewAsync(
                image, discrete, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);

            Assert.Equal(legacyFrame.BgraBytes, discreteFrame.BgraBytes);
            string legacyHash = Hash(legacyFrame.BgraBytes);
            string discreteHash = Hash(discreteFrame.BgraBytes);
            _output.WriteLine($"DR200 legacy slider: {legacyHash}");
            _output.WriteLine($"DR200 discrete step: {discreteHash}");
            Assert.Equal(legacyHash, discreteHash);
            // Locks the parity result against a later render-path change.
            Assert.Equal(
                "3dedc8ddbfbe2a271849619b70dfacff96d6efad7d79e15d1e06df895f2f7c1d",
                discreteHash);
        }

        private static string Hash(byte[] bytes) =>
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        private static (int Width, int Height) TargetOf(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)),
                    Math.Max(1, (int)Math.Round(height * scale)));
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
