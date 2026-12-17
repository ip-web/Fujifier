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
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Step 6: the GreyCard DNG export is the real dnglab container
    /// conversion. Skips without the GreyCard DLL, dnglab and a repo RAW.
    /// </summary>
    [Trait("Category", "Native")]
    public class GreyCardDngNativeTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardDngNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task GreyCardDngExportWritesAValidContainer()
        {
            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            if (!TestRequirements.Native(_output, "DngLab", DngLabNative.IsAvailable, DngLabNative.LoadError)) return;
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;

            string dir = Path.Combine(Path.GetTempPath(), $"fujify_dng_native_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string output = Path.Combine(dir, "out.dng");
                using var engine = new GreyCardRenderEngine();
                var settings = new PhotoExportSettings { Format = PhotoExportFormat.Dng };
                await engine.ExportAsync(raw, output, new RawEditParameters(), settings);

                Assert.True(File.Exists(output));
                var info = new FileInfo(output);
                Assert.True(info.Length > 0);
                byte[] header = new byte[4];
                using (var stream = File.OpenRead(output))
                {
                    Assert.Equal(4, stream.Read(header, 0, 4));
                }
                bool littleEndian = header[0] == 'I' && header[1] == 'I' &&
                                    header[2] == 0x2A && header[3] == 0x00;
                bool bigEndian = header[0] == 'M' && header[1] == 'M' &&
                                 header[2] == 0x00 && header[3] == 0x2A;
                Assert.True(littleEndian || bigEndian,
                    $"The output is not a TIFF/DNG header: {header[0]:X2} {header[1]:X2} {header[2]:X2} {header[3]:X2}");
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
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
