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
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 1b: measures film-simulation thumbnail generation on the
    /// GreyCard C ABI for Nikon-Z6.NEF and Canon-EOS-D60.CRW.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class PhotoEditorStage1bThumbnailTimingTests
    {
        private readonly ITestOutputHelper _output;

        public PhotoEditorStage1bThumbnailTimingTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public async Task GreyCard_ThumbnailTiming_AllRenderableFilmProfiles()
        {
            if (!GreyCardNative.IsAvailable)
            {
                _output.WriteLine("GreyCardNative unavailable; skipped.");
                return;
            }

            foreach (string name in new[] { "Nikon-Z6.NEF", "Canon-EOS-D60.CRW" })
            {
                string? path = RawPath(name);
                if (path == null)
                {
                    _output.WriteLine($"{name} missing; skipped.");
                    continue;
                }

                using var engine = new GreyCardRenderEngine();
                using var image = await engine.OpenAsync(path, new RenderOpenOptions(MaxEdge: 112));
                float lift = await engine.ComputeBaseLiftAsync(path, image, 100);

                var profiles = RenderableProfiles();
                var seen = new List<byte[]>();
                var sw = Stopwatch.StartNew();
                foreach (var profile in profiles)
                {
                    var edit = new RawEditParameters
                    {
                        FilmProfile = profile,
                        WhiteBalance = WhiteBalancePreset.AsShot,
                        LensCorrectionMode = LensCorrectionMode.Off
                    };
                    var request = new RenderPreviewRequest(
                        TargetWidth: image.Width,
                        TargetHeight: image.Height);
                    var frame = await engine.RenderPreviewAsync(
                        image, edit, lift, 5500f, 0f, request);
                    Assert.True(frame.BgraBytes.Length > 0);
                    seen.Add(frame.BgraBytes);
                }
                sw.Stop();

                _output.WriteLine(
                    $"{name}: {profiles.Count} profiles, {sw.Elapsed.TotalMilliseconds:F0} ms total, " +
                    $"{image.Width}x{image.Height}");
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30),
                    $"{name}: {profiles.Count} prepared film thumbnails took {sw.Elapsed.TotalSeconds:F1}s (budget 30s).");
                Assert.NotEmpty(profiles);
                if (seen.Count >= 2)
                {
                    Assert.False(seen[0].SequenceEqual(seen[1]),
                        "film thumbnails must differ between profiles");
                }
            }
        }

        private static List<FilmProfileId> RenderableProfiles()
        {
            var lut = new OfficialLutService();
            var profiles = OfficialLutService.OfficialSpecs
                .Where(spec => lut.ResolveLutFilePath(spec.Id) != null)
                .Select(spec => spec.Id)
                .ToList();
            profiles.Add(FilmProfileId.FLog2Flat);
            profiles.Add(FilmProfileId.Neutral);
            return profiles;
        }

        private static string? RawPath(string name)
        {
            string? root = FindRepoRoot();
            if (root == null) return null;
            string path = Path.Combine(root, "test_files", name);
            return File.Exists(path) ? path : null;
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
