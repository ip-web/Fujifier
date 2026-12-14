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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class GreyCardDngRouteTests
    {
        [Fact]
        public async Task GreyCardExportPassesTheOldEngineOptionsToTheConverter()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"fujify_dng_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string output = Path.Combine(dir, "out.dng");
                string? seenInput = null;
                string? seenOutput = null;
                bool seenEmbed = true;
                bool seenLossless = false;

                var engine = new GreyCardRenderEngine(dngConverter: (input, outputPath, embed, lossless, ct) =>
                {
                    seenInput = input;
                    seenOutput = outputPath;
                    seenEmbed = embed;
                    seenLossless = lossless;
                    File.WriteAllBytes(outputPath, new byte[] { 1, 2, 3 });
                    return Task.FromResult((true, (string?)null));
                });
                try
                {
                    var settings = new PhotoExportSettings { Format = PhotoExportFormat.Dng };
                    await engine.ExportAsync("raw", output, new RawEditParameters(), settings);

                    Assert.Equal("raw", seenInput);
                    Assert.EndsWith(".dng", seenOutput);
                    Assert.False(seenEmbed);
                    Assert.True(seenLossless);
                    Assert.True(File.Exists(output));
                }
                finally
                {
                    engine.Dispose();
                }
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

    }
}