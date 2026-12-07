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
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S36: the user .cube path for the GreyCard finish. The parser and
    /// adapter must reject what GreyCard cannot carry with a specific
    /// message, and the binder must upload once per selection without
    /// touching the neutral compare frame. No native library needed.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardCustomLutTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardCustomLutTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(5)]
        [InlineData(17)]
        [InlineData(65)]
        public void ParseAnyCube_AcceptsSupportedGridSizes(int size)
        {
            var cube = OfficialLutService.ParseAnyCube(
                Encoding.UTF8.GetBytes(IdentityCubeText(size)), out string? title);

            Assert.Equal(size, cube.Size);
            Assert.Null(title);
            Assert.Equal(size * size * size * 3, cube.Data.Length);
        }

        [Fact]
        public void ParseAnyCube_RejectsA1DLut()
        {
            byte[] text = Encoding.UTF8.GetBytes("LUT_1D_SIZE 2\n0 0 0\n1 1 1\n");
            var ex = Assert.Throws<InvalidDataException>(
                () => OfficialLutService.ParseAnyCube(text, out _));
            Assert.Contains("Unsupported LUT_3D_SIZE=0", ex.Message);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(257)]
        public void ParseAnyCube_RejectsOutOfRangeGrids(int size)
        {
            byte[] text = Encoding.UTF8.GetBytes($"LUT_3D_SIZE {size}\n0 0 0\n");
            var ex = Assert.Throws<InvalidDataException>(
                () => OfficialLutService.ParseAnyCube(text, out _));
            Assert.Contains($"Unsupported LUT_3D_SIZE={size}", ex.Message);
        }

        [Fact]
        public void ParseAnyCube_RejectsAShortGrid()
        {
            byte[] text = Encoding.UTF8.GetBytes("LUT_3D_SIZE 2\n0 0 0\n");
            var ex = Assert.Throws<InvalidDataException>(
                () => OfficialLutService.ParseAnyCube(text, out _));
            Assert.Contains("Expected 2^3 (8) LUT entries, got 1", ex.Message);
        }

        [Fact]
        public void ParseAnyCube_RejectsNonFiniteValues()
        {
            byte[] text = Encoding.UTF8.GetBytes("LUT_3D_SIZE 2\n1e40 0 0\n0 0 0\n");
            var ex = Assert.Throws<InvalidDataException>(
                () => OfficialLutService.ParseAnyCube(text, out _));
            Assert.Contains("non-finite", ex.Message);
        }

        [Fact]
        public void ParseAnyCube_NormalizesTheDomain()
        {
            var sb = new StringBuilder();
            sb.Append("DOMAIN_MIN 0 0 0\nDOMAIN_MAX 2 2 2\nLUT_3D_SIZE 2\n");
            for (int b = 0; b < 2; b++)
            for (int g = 0; g < 2; g++)
            for (int r = 0; r < 2; r++)
            {
                sb.Append(r * 2).Append(' ').Append(g * 2).Append(' ').Append(b * 2).Append('\n');
            }

            LutCube3D cube = OfficialLutService.ParseAnyCube(Encoding.UTF8.GetBytes(sb.ToString()), out _);
            for (int b = 0; b < 2; b++)
            for (int g = 0; g < 2; g++)
            for (int r = 0; r < 2; r++)
            {
                int i = ((b * 2 + g) * 2 + r) * 3;
                Assert.Equal(r, cube.Data[i], 4);
                Assert.Equal(g, cube.Data[i + 1], 4);
                Assert.Equal(b, cube.Data[i + 2], 4);
            }
        }

        [Fact]
        public void ParseAnyCube_ReadsTheTitle()
        {
            byte[] text = Encoding.UTF8.GetBytes(
                "TITLE \"My Look\"\nLUT_3D_SIZE 2\n" + IdentityRows(2));
            OfficialLutService.ParseAnyCube(text, out string? title);
            Assert.Equal("My Look", title);
        }

        [Fact]
        public void Adapter_DecodeFLog2_InvertsTheOetf()
        {
            float[] values = { 0f, 1e-6f, 0.0005f, 0.000889f, 0.001f, 0.01f, 0.18f, 0.5f, 1f, 4f, 10f };
            foreach (float x in values)
            {
                float decoded = GreyCardCustomLutAdapter.DecodeFLog2(FLog2ColorPipeline.EncodeFLog2(x));
                float tolerance = MathF.Max(1e-5f, x * 1e-4f);
                Assert.True(MathF.Abs(decoded - x) <= tolerance,
                    $"decode(encode({x})) = {decoded}");
            }
        }

        [Fact]
        public void Adapter_IdentityRec709Cube_ComposesToTheSrgbIdentity()
        {
            LutCube3D identity = OfficialLutService.ParseAnyCube(
                Encoding.UTF8.GetBytes(IdentityCubeText(5)), out _);
            LutCube3D synthesized = GreyCardCustomLutAdapter.BuildSynthesized(
                identity, CustomLutInputSpace.Rec709Srgb);

            Assert.Equal(GreyCardCustomLutAdapter.NativeGridSize, synthesized.Size);

            var linearSrgb = new (float R, float G, float B)[]
            {
                (0.05f, 0.05f, 0.05f),
                (0.18f, 0.18f, 0.18f),
                (0.5f, 0.5f, 0.5f),
                (0.9f, 0.9f, 0.9f),
                (0.2f, 0.1f, 0.05f),
                (0.02f, 0.3f, 0.1f)
            };

            float max = 0f;
            foreach (var c in linearSrgb)
            {
                FLog2ColorPipeline.LinearSrgbToFGamut(c.R, c.G, c.B,
                    out float fr, out float fg, out float fb);
                float lr = FLog2ColorPipeline.EncodeFLog2(fr);
                float lg = FLog2ColorPipeline.EncodeFLog2(fg);
                float lb = FLog2ColorPipeline.EncodeFLog2(fb);
                FLog2ColorPipeline.SampleTetrahedral(synthesized, lr, lg, lb,
                    out float nr, out float ng, out float nb);

                float expectedR = FLog2ColorPipeline.LinearToSrgbChannel(c.R);
                float expectedG = FLog2ColorPipeline.LinearToSrgbChannel(c.G);
                float expectedB = FLog2ColorPipeline.LinearToSrgbChannel(c.B);
                max = MathF.Max(max, MathF.Abs(FLog2ColorPipeline.LutOutputGamma22ToSrgb(nr) - expectedR));
                max = MathF.Max(max, MathF.Abs(FLog2ColorPipeline.LutOutputGamma22ToSrgb(ng) - expectedG));
                max = MathF.Max(max, MathF.Abs(FLog2ColorPipeline.LutOutputGamma22ToSrgb(nb) - expectedB));
            }

            _output.WriteLine("Identity cube, 97-grid composition: max |sRGB diff| = {0:E3}", max);
            Assert.True(max < 7e-3f, $"identity cube differs by {max} (over two 8-bit codes)");
        }

        [Fact]
        public void Adapter_ChannelSwapCube_MovesAColouredSceneClearly()
        {
            LutCube3D swap = OfficialLutService.ParseAnyCube(
                Encoding.UTF8.GetBytes(CubeText(5, (r, g, b) => (g, b, r))), out _);
            LutCube3D synthesized = GreyCardCustomLutAdapter.BuildSynthesized(
                swap, CustomLutInputSpace.Rec709Srgb);

            FLog2ColorPipeline.LinearSrgbToFGamut(0.2f, 0.1f, 0.05f,
                out float fr, out float fg, out float fb);
            FLog2ColorPipeline.SampleTetrahedral(synthesized,
                FLog2ColorPipeline.EncodeFLog2(fr),
                FLog2ColorPipeline.EncodeFLog2(fg),
                FLog2ColorPipeline.EncodeFLog2(fb),
                out float rr, out float rg, out float rb);
            float r = FLog2ColorPipeline.LutOutputGamma22ToSrgb(rr);
            float g = FLog2ColorPipeline.LutOutputGamma22ToSrgb(rg);
            float b = FLog2ColorPipeline.LutOutputGamma22ToSrgb(rb);

            float neutralR = FLog2ColorPipeline.LinearToSrgbChannel(0.2f);
            float neutralG = FLog2ColorPipeline.LinearToSrgbChannel(0.1f);
            float neutralB = FLog2ColorPipeline.LinearToSrgbChannel(0.05f);
            float moved = MathF.Abs(r - neutralR) + MathF.Abs(g - neutralG) + MathF.Abs(b - neutralB);
            _output.WriteLine("Swap cube moved the scene by {0:F3} in sRGB", moved);
            Assert.True(moved > 0.2f, $"the swapped cube barely moved the scene ({moved})");
        }

        [Fact]
        public void Adapter_MissingLut_ReturnsASpecificError()
        {
            string dir = TempDir();
            try
            {
                var service = new OfficialLutService(dir);
                Assert.False(GreyCardCustomLutAdapter.TryBuildNativeCube(
                    service, "ghost", out _, out _, out _, out string? error));
                Assert.Contains("Custom LUT 'ghost' was not found", error);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Adapter_InvalidIndexedFile_ReturnsASpecificError()
        {
            string dir = TempDir();
            try
            {
                var service = new OfficialLutService(dir);
                string custom = service.GetCustomLutDirectory();
                Directory.CreateDirectory(custom);
                File.WriteAllText(Path.Combine(custom, "bad.cube"), "LUT_1D_SIZE 2\n0 0 0\n1 1 1\n");
                File.WriteAllText(Path.Combine(custom, "custom_luts.json"),
                    JsonSerializer.Serialize(new[]
                    {
                        new CustomLutSpec
                        {
                            Id = "bad",
                            DisplayName = "Bad",
                            FileName = "bad.cube",
                            InputSpace = CustomLutInputSpace.Rec709Srgb,
                            GridSize = 2
                        }
                    }));

                Assert.False(GreyCardCustomLutAdapter.TryBuildNativeCube(
                    service, "bad", out _, out _, out _, out string? error));
                Assert.Contains("Custom LUT 'Bad' is invalid", error);
                Assert.Contains("Unsupported LUT_3D_SIZE=0", error);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Import_RejectsAFileOverTheSizeLimit()
        {
            string dir = TempDir();
            try
            {
                var service = new OfficialLutService(dir);
                string file = Path.Combine(dir, "huge.cube");
                using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write))
                {
                    fs.SetLength(32L * 1024 * 1024 + 1);
                }
                var ex = Assert.Throws<InvalidDataException>(
                    () => service.ImportCustomLutFile(file));
                Assert.Contains("exceeds 32 MB limit", ex.Message);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Binder_UploadsOnce_PerKey_ReuploadsOnChange_AndClears()
        {
            int sets = 0;
            int clears = 0;
            var binder = new GreyCardCustomLutBinder(
                (kind, bytes) =>
                {
                    sets++;
                    Assert.Equal(GreyCardCustomLutBinder.SlotKind, kind);
                    Assert.NotEmpty(bytes);
                    return null;
                },
                kind =>
                {
                    clears++;
                    Assert.Equal(GreyCardCustomLutBinder.SlotKind, kind);
                });

            Assert.True(binder.Ensure("a", new byte[] { 1 }));
            Assert.True(binder.Ensure("a", new byte[] { 1 }));
            Assert.Equal(1, sets);

            Assert.True(binder.Ensure("b", new byte[] { 2 }));
            Assert.Equal(2, sets);

            binder.Clear();
            Assert.Equal(1, clears);
            Assert.False(binder.IsBound);

            Assert.True(binder.Ensure("b", new byte[] { 2 }));
            Assert.Equal(3, sets);
            binder.Clear();
            binder.Clear();
            Assert.Equal(2, clears);
        }

        [Fact]
        public void Binder_FailedUpload_IsNotRetriedUntilTheSelectionChanges()
        {
            int sets = 0;
            int clears = 0;
            var binder = new GreyCardCustomLutBinder(
                (_, _) =>
                {
                    sets++;
                    return "invalid LUT: broken";
                },
                _ => clears++);

            Assert.False(binder.Ensure("bad", new byte[] { 1 }));
            Assert.Equal("invalid LUT: broken", binder.LastError);
            Assert.False(binder.Ensure("bad", new byte[] { 1 }));
            Assert.Equal(1, sets);
            Assert.Equal(0, clears);

            binder.Clear();
            Assert.False(binder.Ensure("bad", new byte[] { 1 }));
            Assert.Equal(2, sets);
        }

        [Fact]
        public void Binder_NeutralCompareFrame_NeverRequestsTheCustomLut()
        {
            var custom = new RawEditParameters
            {
                FilmProfile = FilmProfileId.CustomLut,
                CustomLutId = "my-lut"
            };
            Assert.True(GreyCardCustomLutBinder.IsRequested(custom, neutralFrame: false));
            Assert.False(GreyCardCustomLutBinder.IsRequested(custom, neutralFrame: true));

            var neutral = custom.Clone();
            neutral.FilmProfile = FilmProfileId.Neutral;
            neutral.CustomLutId = null;
            neutral.LutStrength = 0f;
            Assert.False(GreyCardCustomLutBinder.IsRequested(neutral, neutralFrame: false));
            Assert.False(GreyCardCustomLutBinder.IsRequested(neutral, neutralFrame: true));
        }

        [Fact]
        public void Preset_CarriesTheCustomLutSelectionAndStrength()
        {
            var recipe = new SavedFilmRecipe
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = "Custom Look",
                Parameters = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.CustomLut,
                    CustomLutId = "my-lut",
                    LutStrength = 80f
                }
            };

            RawEditParameters applied = LightroomPresetImporter.ApplyRecipeWithAmount(
                recipe, new RawEditParameters(), 100f);
            Assert.Equal(FilmProfileId.CustomLut, applied.FilmProfile);
            Assert.Equal("my-lut", applied.CustomLutId);
            Assert.Equal(80f, applied.LutStrength);

            RawEditParameters half = LightroomPresetImporter.ScaleRecipeParameters(
                recipe.Parameters, 50f);
            Assert.Equal(FilmProfileId.CustomLut, half.FilmProfile);
            Assert.Equal("my-lut", half.CustomLutId);
            Assert.Equal(40f, half.LutStrength);
        }

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "fujify_gc_customlut_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string IdentityCubeText(int size) =>
            CubeText(size, (r, g, b) => (r, g, b));

        private static string IdentityRows(int size) =>
            CubeText(size, (r, g, b) => (r, g, b)).Substring($"LUT_3D_SIZE {size}\n".Length);

        private static string CubeText(int size, Func<float, float, float, (float R, float G, float B)> cell)
        {
            var sb = new StringBuilder();
            sb.Append("LUT_3D_SIZE ").Append(size).Append('\n');
            float denom = size - 1;
            for (int b = 0; b < size; b++)
            for (int g = 0; g < size; g++)
            for (int r = 0; r < size; r++)
            {
                var (cr, cg, cb) = cell(r / denom, g / denom, b / denom);
                sb.Append(Format(cr)).Append(' ').Append(Format(cg)).Append(' ').Append(Format(cb)).Append('\n');
            }
            return sb.ToString();
        }

        private static string Format(float value) =>
            value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}