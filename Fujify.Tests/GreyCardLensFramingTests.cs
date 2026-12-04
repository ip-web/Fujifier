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
    /// S-L4: the framing the auto scale gives on the four sample bodies,
    /// for the documentation table. The picture keeps the sensor frame;
    /// the magnification removes the empty edge the distortion leaves.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardLensFramingTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardLensFramingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("test_files", "Fujifilm-X-T4.RAF", "X-T4")]
        [InlineData("fuji_samples", "astia.raf", "X100F")]
        [InlineData("test_files", "Canon-EOS-D60.CRW", "D60")]
        [InlineData("test_files", "Nikon-Z6.NEF", "Z6")]
        public async Task AutoScaleFraming(string directory, string file, string label)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string path = Path.Combine(root, directory, file);
            if (!File.Exists(path))
            {
                _output.WriteLine($"{label}: {directory}/{file} not present; skipped");
                return;
            }
            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(path);
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            GreyCardLensReport? report = engine.ResolveLens(image);
            Assert.NotNull(report);
            _output.WriteLine(
                "{0}: {1} | {2} | {3} | scale {4} | frame {5}x{6}",
                label, report!.Camera ?? "-", report.Lens ?? "-", report.Quality,
                report.Scale?.ToString("F4") ?? "none",
                image.Metadata.DisplayWidth, image.Metadata.DisplayHeight);
            if (report.Quality is "exact" or "from_body")
                Assert.NotNull(report.Scale);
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