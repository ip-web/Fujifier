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
using System.Security.Cryptography;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Prints SHA-256 of the Fujify adapter's preview bytes for the before/after
    /// check. The render is deterministic; the hash is compared against the same
    /// test run from a pre-change worktree. The adapter is explicit, so the
    /// GreyCard default does not change these values.
    /// FUJIFY_TEST_RAW_ROOT points a worktree at the real test_files.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Fast")]
    public class FujifyEngineByteIdentityTests
    {
        private readonly ITestOutputHelper _output;

        public FujifyEngineByteIdentityTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task PrintPreviewHash(string name)
        {
            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var engine = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);

            var modes = new (string Name, RawEditParameters Edit)[]
            {
                ("neutral", new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Neutral,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    ExposureEv = 0f
                }),
                ("flog2", new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Provia,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    ExposureEv = 0f,
                    Highlights = 10f,
                    LutStrength = 100f
                })
            };

            var (tw, th) = TargetOf(image.Width, image.Height, 512);
            foreach (var (mode, edit) in modes)
            {
                var request = new RenderPreviewRequest(
                    RoiW: image.Width, RoiH: image.Height,
                    TargetWidth: tw, TargetHeight: th);
                var frame = await engine.RenderPreviewAsync(
                    image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
                string hash = Convert.ToHexString(SHA256.HashData(frame.BgraBytes)).ToLowerInvariant();
                _output.WriteLine("{0} {1} {2}x{3} {4}", name, mode, frame.Width, frame.Height, hash);
            }
        }

        private static (int Width, int Height) TargetOf(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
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