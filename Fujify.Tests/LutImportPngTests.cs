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
using System.IO.Compression;
using System.Text;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// C3a: PNG LUT import. HALD CLUT and unwrapped-cube fixtures are
    /// generated in-test; the importer must read the lattice in the HALD
    /// order, store the decoded grid through the existing .cube flow, and
    /// reject unsupported image sizes. No native library needed.
    /// </summary>
    [Trait("Category", "Fast")]
    public class LutImportPngTests
    {
        [Fact]
        public void Import_HaldIdentityPng_StoresCubeAndMapsIdentity()
        {
            string dir = TempDir();
            try
            {
                string png = Path.Combine(dir, "IdentityHald.png");
                File.WriteAllBytes(png, BuildHaldPng(level: 4));

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(png);

                Assert.Equal("IdentityHald", spec.Id);
                Assert.Equal("IdentityHald.cube", spec.FileName);
                Assert.Equal(16, spec.GridSize);
                Assert.Equal(CustomLutInputSpace.Rec709Srgb, spec.InputSpace);

                string storedPath = Path.Combine(service.GetCustomLutDirectory(), spec.FileName);
                string storedText = File.ReadAllText(storedPath, Encoding.UTF8);
                Assert.StartsWith("LUT_3D_SIZE 16\n", storedText, StringComparison.Ordinal);

                CustomLutSpec indexed = Assert.Single(service.GetCustomLuts());
                Assert.Equal(spec.Id, indexed.Id);

                // A fresh instance must re-parse the stored .cube, not the cache.
                LutCube3D cube = new OfficialLutService(dir).LoadCustomLut(spec.Id);
                Assert.Equal(16, cube.Size);
                foreach (var (r, g, b) in new[]
                         {
                             (0, 0, 0), (15, 15, 15), (3, 7, 15),
                             (15, 0, 0), (0, 15, 0), (0, 0, 15), (5, 5, 5)
                         })
                {
                    AssertLattice(cube, r, g, b, r / 15f, g / 15f, b / 15f);
                }
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_HaldKnownTransform_ReadsLatticeInHaldOrder()
        {
            string dir = TempDir();
            try
            {
                string png = Path.Combine(dir, "InvertedHald.png");
                File.WriteAllBytes(png, BuildHaldPng(level: 4, (r, g, b) =>
                {
                    SKColor lattice = LatticeColor(r, g, b, 16);
                    return new SKColor(
                        (byte)(255 - lattice.Red),
                        (byte)(lattice.Green / 2),
                        (byte)(lattice.Blue / 2));
                }));

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(png);
                Assert.Equal(16, spec.GridSize);

                LutCube3D cube = service.LoadCustomLut(spec.Id);
                AssertLattice(cube, 0, 0, 0, 1f, 0f, 0f);
                AssertLattice(cube, 15, 0, 0, 0f, 0f, 0f);
                AssertLattice(cube, 0, 15, 0, 1f, 0.5f, 0f);
                AssertLattice(cube, 6, 9, 11, 1f - 6 / 15f, 9 / 30f, 11 / 30f);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_UnwrappedCubePng_DetectedByContentAndMapsIdentity()
        {
            string dir = TempDir();
            try
            {
                // Non-.png name: the PNG signature alone must select the parser.
                string png = Path.Combine(dir, "UnwrappedCube.bin");
                File.WriteAllBytes(png, BuildUnwrappedPng(size: 4));

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(png);

                Assert.Equal("UnwrappedCube", spec.Id);
                Assert.Equal("UnwrappedCube.cube", spec.FileName);
                Assert.Equal(4, spec.GridSize);

                LutCube3D cube = service.LoadCustomLut(spec.Id);
                Assert.Equal(4, cube.Size);
                AssertLattice(cube, 0, 0, 0, 0f, 0f, 0f);
                AssertLattice(cube, 3, 3, 3, 1f, 1f, 1f);
                AssertLattice(cube, 1, 2, 3, 1 / 3f, 2 / 3f, 1f);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_CubeFile_IsStoredByteForByte()
        {
            string dir = TempDir();
            try
            {
                string cubePath = Path.Combine(dir, "WarmLook.cube");
                byte[] source = Encoding.UTF8.GetBytes(
                    "TITLE \"Warm Look\"\nLUT_3D_SIZE 2\n" +
                    "0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n");
                File.WriteAllBytes(cubePath, source);

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(cubePath);

                Assert.Equal("Warm Look", spec.DisplayName);
                Assert.Equal(2, spec.GridSize);
                byte[] stored = File.ReadAllBytes(
                    Path.Combine(service.GetCustomLutDirectory(), spec.FileName));
                Assert.Equal(source, stored);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_CubeFile_SizeLimitAccepts32MbAndRejectsOneByteMore()
        {
            string dir = TempDir();
            try
            {
                const long limit = 32L * 1024 * 1024;
                string atLimit = Path.Combine(dir, "AtLimit.cube");
                string overLimit = Path.Combine(dir, "OverLimit.cube");
                byte[] validCube = Encoding.UTF8.GetBytes(
                    "LUT_3D_SIZE 2\n" +
                    "0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n");
                using (var fs = new FileStream(atLimit, FileMode.Create, FileAccess.Write))
                {
                    fs.Write(validCube);
                    fs.SetLength(limit);
                }
                using (var fs = new FileStream(overLimit, FileMode.Create, FileAccess.Write))
                {
                    fs.SetLength(limit + 1);
                }

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(atLimit);
                Assert.Equal(2, spec.GridSize);

                var ex = Assert.Throws<InvalidDataException>(
                    () => service.ImportCustomLutFile(overLimit));
                Assert.Equal("LUT file 'OverLimit.cube' exceeds 32 MB limit.", ex.Message);
                Assert.DoesNotContain(service.GetCustomLuts(), s => s.Id == "OverLimit");
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void ParseAnyCube_GridSize256PassesTheSizeLimitButMustBeComplete()
        {
            var ex = Assert.Throws<InvalidDataException>(
                () => OfficialLutService.ParseAnyCube(
                    Encoding.UTF8.GetBytes("LUT_3D_SIZE 256\n"), out _));

            Assert.Equal("Expected 256^3 (16777216) LUT entries, got 0.", ex.Message);
        }

        [Fact]
        public void InstallFromZip_EntryOver16MbLimit_IsRejectedBeforeVerification()
        {
            string dir = TempDir();
            try
            {
                Assert.NotEmpty(OfficialLutService.OfficialSpecs);
                string entryPath = OfficialLutService.OfficialSpecs[0].ArchiveEntryPath;
                string entryName = Path.GetFileName(entryPath);
                string zipPath = Path.Combine(dir, "oversize.zip");
                using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry(entryPath, CompressionLevel.NoCompression);
                    using var stream = entry.Open();
                    byte[] chunk = new byte[1024 * 1024];
                    for (int i = 0; i < 17; i++)
                    {
                        stream.Write(chunk, 0, chunk.Length);
                    }
                }

                var service = new OfficialLutService(Path.Combine(dir, "installed"));
                var ex = Assert.Throws<InvalidDataException>(
                    () => service.InstallFromZipOrFolder(zipPath));
                Assert.Equal($"LUT entry '{entryName}' exceeds maximum allowed size.", ex.Message);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Theory]
        [InlineData(10, 10)]
        [InlineData(1, 1)]
        [InlineData(9, 4)]
        public void Import_UnsupportedPngLayout_ThrowsInvalidData(int width, int height)
        {
            string dir = TempDir();
            try
            {
                string png = Path.Combine(dir, "Unsupported.png");
                File.WriteAllBytes(png, BuildSolidPng(width, height));

                var ex = Assert.Throws<InvalidDataException>(
                    () => new OfficialLutService(dir).ImportCustomLutFile(png));
                Assert.Contains("PNG LUT", ex.Message);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_PngExtensionWithNonPngContent_ThrowsInvalidData()
        {
            string dir = TempDir();
            try
            {
                string png = Path.Combine(dir, "Broken.png");
                File.WriteAllBytes(png, Encoding.UTF8.GetBytes("LUT_3D_SIZE 2\n0 0 0\n"));

                var ex = Assert.Throws<InvalidDataException>(
                    () => new OfficialLutService(dir).ImportCustomLutFile(png));
                Assert.Contains("not a valid PNG image", ex.Message);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"fujify_png_lut_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static byte[] BuildHaldPng(int level, Func<int, int, int, SKColor>? cell = null)
        {
            int gridSize = level * level;
            int width = level * gridSize;
            using var bitmap = new SKBitmap(width, width, SKColorType.Rgba8888, SKAlphaType.Opaque);
            for (int b = 0; b < gridSize; b++)
            {
                for (int g = 0; g < gridSize; g++)
                {
                    for (int r = 0; r < gridSize; r++)
                    {
                        SKColor color = cell != null ? cell(r, g, b) : LatticeColor(r, g, b, gridSize);
                        int squareX = b % level;
                        int squareY = b / level;
                        bitmap.SetPixel(squareX * gridSize + r, squareY * gridSize + g, color);
                    }
                }
            }
            return EncodePng(bitmap);
        }

        private static byte[] BuildUnwrappedPng(int size)
        {
            int width = size * size;
            using var bitmap = new SKBitmap(width, size, SKColorType.Rgba8888, SKAlphaType.Opaque);
            for (int b = 0; b < size; b++)
            {
                for (int g = 0; g < size; g++)
                {
                    for (int r = 0; r < size; r++)
                    {
                        bitmap.SetPixel(b * size + r, g, LatticeColor(r, g, b, size));
                    }
                }
            }
            return EncodePng(bitmap);
        }

        private static byte[] BuildSolidPng(int width, int height)
        {
            using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            bitmap.Erase(new SKColor(10, 20, 30));
            return EncodePng(bitmap);
        }

        private static SKColor LatticeColor(int r, int g, int b, int size)
        {
            float step = 255f / (size - 1);
            return new SKColor(
                (byte)Math.Round(r * step),
                (byte)Math.Round(g * step),
                (byte)Math.Round(b * step));
        }

        private static byte[] EncodePng(SKBitmap bitmap)
        {
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static void AssertLattice(
            LutCube3D cube, int r, int g, int b, float er, float eg, float eb)
        {
            int i = ((b * cube.Size + g) * cube.Size + r) * 3;
            const float tol = 0.005f;
            Assert.InRange(cube.Data[i], er - tol, er + tol);
            Assert.InRange(cube.Data[i + 1], eg - tol, eg + tol);
            Assert.InRange(cube.Data[i + 2], eb - tol, eb + tol);
        }
    }
}
