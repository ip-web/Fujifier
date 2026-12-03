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
    /// S31: GreyCard serves waveform, parade and vectorscope from the
    /// picture it previews, and display-linear consumers from the same
    /// frame. The fallback reads the same capability and delegates.
    /// </summary>
    [Trait("Category", "Native")]
    public class GreyCardScopesTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardScopesTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task ScopesAndDisplayLinearComeFromTheGreyCardPreview()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw)) return;

            using var engine = new GreyCardRenderEngine();
            using var image = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 0, DecodeFullResolution: true));
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                ExposureEv = 0f
            };
            var request = new RenderPreviewRequest(
                TargetWidth: 256, TargetHeight: 170);
            var frame = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin,
                image.Metadata.AsShotTint, request);

            Assert.True(engine.Capabilities.SupportsScopes);
            Assert.Equal(frame.Width * frame.Height, frame.Histogram.Luma.Sum());

            foreach (var (kind, outW, outH) in new[]
            {
                (ScopeKind.Waveform, 240, 120),
                (ScopeKind.Parade, 240, 120),
                (ScopeKind.Vectorscope, 120, 120)
            })
            {
                byte[]? expected = ScopeRenderer.Render(
                    frame.BgraBytes, frame.Width, frame.Height, kind, outW, outH);
                ScopeData? actual = await engine.ComputeScopesAsync(
                    frame.BgraBytes, frame.Width, frame.Height, kind, outW, outH);
                Assert.NotNull(expected);
                Assert.NotNull(actual);
                Assert.Equal(outW, actual!.Width);
                Assert.Equal(outH, actual.Height);
                Assert.True(expected!.AsSpan().SequenceEqual(actual.BgraBytes));
                _output.WriteLine("{0} {1}x{2}: {3} bytes match ScopeRenderer",
                    kind, outW, outH, actual.BgraBytes.Length);
            }

            var linear = await engine.RenderDisplayLinearAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin,
                image.Metadata.AsShotTint, request);
            Assert.NotNull(linear);
            Assert.Equal(frame.Width * frame.Height * 3, linear!.Rgb.Length);

            await using var fujify = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            var fallback = new FallbackRenderEngine(engine, fujify);
            Assert.True(fallback.Capabilities.SupportsScopes);
            ScopeData? viaFallback = await fallback.ComputeScopesAsync(
                frame.BgraBytes, frame.Width, frame.Height,
                ScopeKind.Waveform, 240, 120);
            Assert.NotNull(viaFallback);
            Assert.True(ScopeRenderer.Render(
                frame.BgraBytes, frame.Width, frame.Height,
                ScopeKind.Waveform, 240, 120)!.AsSpan()
                .SequenceEqual(viaFallback!.BgraBytes));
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