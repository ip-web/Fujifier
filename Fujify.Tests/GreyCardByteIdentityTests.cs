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
    /// Asserted GreyCard identity gate: the same three RAWs and two modes must
    /// produce the same preview bytes on every win-x64 run. The constants were
    /// captured on the decouple stage 2 worktree after the Fujify engine became
    /// a CPU-only fallback; a changed hash means the GreyCard seam changed.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Fast")]
    public class GreyCardByteIdentityTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardByteIdentityTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW", "neutral", "f8f006eba3e601f016b098e968068d72d6cfe7e59c94bdccb81e921f192fefcf")]
        [InlineData("Canon-EOS-D60.CRW", "flog2", "35abebdf4beddbb9f449af593746497ce86cf981d154eb36626fe87588a911bb")]
        [InlineData("Fujifilm-X-T4.RAF", "neutral", "3b50d5751ceed8d935d744fef370d996198a10ab40257b4dbb0586c74f9e0845")]
        [InlineData("Fujifilm-X-T4.RAF", "flog2", "f229fdb228b09e984c436c4e505d5d0ef6221c4c621025773194aff4bf939a89")]
        [InlineData("Nikon-Z6.NEF", "neutral", "83960d9711abbbf6286ad190607cf03d2b812779f307bc376ca0cbb205c486fd")]
        [InlineData("Nikon-Z6.NEF", "flog2", "1fe739e2a232f5753ba9b217ed951cff00e1ce2c0f22d4b23f717f8774fe0d86")]
        public async Task PreviewHashIsStable(string name, string mode, string expected)
        {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            {
                // xUnit 2 has no dynamic skip; non-win-x64 platforms return after
                // recording the reason in docs/engine-swap/S51_STAGE2_4.md.
                _output.WriteLine("GreyCardByteIdentity gate is win-x64 only: the reference greycard_ffi.dll is a Windows x64 build.");
                return;
            }
            if (!GreyCardRenderEngine.IsNativeAvailable)
            {
                _output.WriteLine("greycard_ffi is not available in this environment; the identity gate cannot run.");
                return;
            }

            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var engine = new GreyCardRenderEngine();
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);

            var edit = mode == "neutral"
                ? new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Neutral,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    ExposureEv = 0f
                }
                : new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Provia,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    ExposureEv = 0f,
                    Highlights = 10f,
                    LutStrength = 100f
                };

            var (tw, th) = TargetOf(image.Width, image.Height, 512);
            var request = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: tw, TargetHeight: th);
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);

            string hash = Convert.ToHexString(SHA256.HashData(frame.BgraBytes)).ToLowerInvariant();
            Assert.Equal(expected, hash);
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
