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
using System.Text;
using System.Text.Json;
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public class RecipeSchemaNoOpTests
    {
        [Fact]
        public void AdditiveCameraFields_ShouldDefaultToNoOpValues()
        {
            var edit = new RawEditParameters();

            Assert.Equal(0f, edit.Tonality);
            Assert.Equal(0f, edit.Flash);
            Assert.Equal(0f, edit.Bloom);
            Assert.Equal(0f, edit.SoftLight);
            Assert.Equal(0f, edit.Dispersion);
            Assert.Equal(0f, edit.AddedNoise);
            Assert.Equal(0f, edit.LowRes);
            Assert.Equal(0f, edit.SrgbSharpness);
            Assert.Equal(0f, edit.LutOverdrive);
            Assert.Equal(new HslBandAdjustment(0f, 0f, 0f), edit.SkinAdjustment);
            Assert.True(edit.SkinAdjustment.IsNeutral);
            Assert.Null(edit.SpektrafilmFilm);
            Assert.Null(edit.SpektrafilmPaper);
            Assert.Null(edit.SpektrafilmOptions);
        }

        [Fact]
        public void AdditiveCameraFields_ShouldResetToNoOpValues()
        {
            var edit = new RawEditParameters
            {
                Tonality = 80f,
                Flash = 60f,
                Bloom = 70f,
                SoftLight = 65f,
                Dispersion = 55f,
                AddedNoise = 45f,
                LowRes = 35f,
                SrgbSharpness = -90f,
                LutOverdrive = 30f,
                SkinAdjustment = new HslBandAdjustment(25f, -25f, 15f),
                SpektrafilmFilm = "kodak_portra_400",
                SpektrafilmPaper = "kodak_portra_endura",
                SpektrafilmOptions = "{\"filmGamma\":2.2}"
            };

            edit.ResetAdjustments();

            Assert.Equal(0f, edit.Tonality);
            Assert.Equal(0f, edit.Flash);
            Assert.Equal(0f, edit.Bloom);
            Assert.Equal(0f, edit.SoftLight);
            Assert.Equal(0f, edit.Dispersion);
            Assert.Equal(0f, edit.AddedNoise);
            Assert.Equal(0f, edit.LowRes);
            Assert.Equal(0f, edit.SrgbSharpness);
            Assert.Equal(0f, edit.LutOverdrive);
            Assert.Equal(default, edit.SkinAdjustment);
            Assert.Null(edit.SpektrafilmFilm);
            Assert.Null(edit.SpektrafilmPaper);
            Assert.Null(edit.SpektrafilmOptions);
        }

        [Fact]
        public void AdditiveCameraFields_ShouldNotChangeGreyCardJson()
        {
            var baseline = new RawEditParameters();
            var perturbed = new RawEditParameters
            {
                Tonality = 100f,
                Flash = 100f,
                Bloom = 100f,
                SoftLight = 100f,
                Dispersion = 100f,
                AddedNoise = 100f,
                LowRes = 100f,
                SrgbSharpness = -100f,
                LutOverdrive = 100f,
                SkinAdjustment = new HslBandAdjustment(50f, -50f, 25f),
                SpektrafilmFilm = "kodak_portra_400",
                SpektrafilmPaper = "kodak_portra_endura",
                SpektrafilmOptions = "{\"filmGamma\":2.2}"
            };

            byte[] baselineBytes = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(baseline));
            byte[] perturbedBytes = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(perturbed));

            Assert.Equal(baselineBytes, perturbedBytes);
        }

        [Fact]
        public void DefaultSpectrafilmDocument_ShouldBeOmittedFromTheSavedRecipe()
        {
            string baseline = JsonSerializer.Serialize(new RawEditParameters());
            Assert.DoesNotContain("SpektrafilmOptions", baseline);
            Assert.DoesNotContain("SpektrafilmFilm", baseline);

            // A document that rests at the engine defaults encodes to null and is omitted.
            var resting = new RawEditParameters
            {
                SpektrafilmOptions = SpektrafilmTuning.CreateDefault().Encode()
            };
            Assert.Null(resting.SpektrafilmOptions);
            Assert.DoesNotContain("SpektrafilmOptions", JsonSerializer.Serialize(resting));

            // A tuned document persists and re-decodes equal.
            string tuned = SpektrafilmTuning.Decode("{\"filmGamma\":1.8}").Encode()!;
            var recipe = new RawEditParameters
            {
                RenderingEngine = RenderingEngine.Spektrafilm,
                SpektrafilmFilm = "kodak_portra_400",
                SpektrafilmPaper = "kodak_portra_endura",
                SpektrafilmOptions = tuned
            };
            string json = JsonSerializer.Serialize(recipe);
            Assert.Contains("SpektrafilmOptions", json);
            var restored = JsonSerializer.Deserialize<RawEditParameters>(json)!;
            Assert.Equal(tuned, restored.SpektrafilmOptions);
            Assert.Equal(tuned, SpektrafilmTuning.Decode(restored.SpektrafilmOptions).Encode());
        }

        [Fact]
        public void PreFreezeCatalogJson_ShouldLoadWithNoOpAdditiveDefaults()
      {
            string tempDir = Path.Combine(Path.GetTempPath(), $"recipe_schema_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string photoPath = Path.Combine(tempDir, "prefreeze.raw");
                File.WriteAllBytes(photoPath, new byte[64]);
                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");
                string portable = PhotoCatalogService.NormalizePortablePath(photoPath);
                string volumeRelative = PhotoCatalogService.ExtractVolumeRelativePath(photoPath);

                // Pre-freeze catalog: no additive camera fields anywhere.
                string json = $$"""
                {
                  "FormatVersion": 1,
                  "LastPlatform": "Windows",
                  "Entries": [
                    {
                      "PortablePath": "{{portable}}",
                      "VolumeRelativePath": "{{volumeRelative}}",
                      "FileName": "prefreeze.raw",
                      "FileSizeBytes": 64,
                      "LastPlatform": "Windows",
                      "EditParameters": {
                        "FilmProfile": 5,
                        "LutStrength": 90.0,
                        "TemperatureKelvin": 6100.0,
                        "Tint": 8.0,
                        "ExposureEv": 0.5,
                        "Contrast": 12.0,
                        "Saturation": -5.0,
                        "CurveRgb": [ { "X": 0.0, "Y": 0.0 }, { "X": 1.0, "Y": 1.0 } ]
                      }
                    }
                  ]
                }
                """;
                File.WriteAllText(catalogPath, json);

                var service = new PhotoCatalogService(catalogPath);
                Assert.True(service.TryGetParameters(photoPath, out var restored));
                Assert.NotNull(restored);

                var fresh = new RawEditParameters();
                Assert.Equal(fresh.Tonality, restored!.Tonality);
                Assert.Equal(fresh.Flash, restored.Flash);
                Assert.Equal(fresh.Bloom, restored.Bloom);
                Assert.Equal(fresh.SoftLight, restored.SoftLight);
                Assert.Equal(fresh.Dispersion, restored.Dispersion);
                Assert.Equal(fresh.AddedNoise, restored.AddedNoise);
                Assert.Equal(fresh.LowRes, restored.LowRes);
                Assert.Equal(fresh.SrgbSharpness, restored.SrgbSharpness);
                Assert.Equal(fresh.LutOverdrive, restored.LutOverdrive);
                Assert.Equal(fresh.SkinAdjustment, restored.SkinAdjustment);

                // The stored pre-freeze fields still parse.
                Assert.Equal(FilmProfileId.ClassicChrome, restored.FilmProfile);
                Assert.Equal(90f, restored.LutStrength);
                Assert.Equal(6100f, restored.TemperatureKelvin);
                Assert.Equal(0.5f, restored.ExposureEv);
                Assert.Equal(12f, restored.Contrast);
                Assert.Equal(2, restored.CurveRgb.Count);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
