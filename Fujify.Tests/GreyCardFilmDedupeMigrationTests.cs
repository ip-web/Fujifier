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
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4 (DECISIONS.md D14): the S41 Halation / Highlight Diffusion and
    /// the Fujifilm WbShiftRed/WbShiftBlue sliders were retired from the editor
    /// inspector, while the fields stay in <see cref="RawEditParameters"/>, are
    /// still persisted, mapped into the native edit and applied at render time.
    /// These tests pin the backward-compatibility half of the decision: an edit
    /// saved with an old control must survive the catalog JSON, keep its exact
    /// native mapping and render identically to the directly-built edit.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardFilmDedupeMigrationTests
    {
        /// <summary>The catalog is written on every tick, so a saved edit is
        /// the System.Text.Json default shape (PascalCase, no naming
        /// policy); settings.json uses the same defaults.</summary>
        [Fact]
        public void DefaultSerializerRoundTrip_ShouldKeepEveryRetiredControl()
        {
            RawEditParameters edit = LegacyFilmControlScenarios.NeutralEdit();
            LegacyFilmControlScenarios.Apply(edit, "Halation", 40f);
            LegacyFilmControlScenarios.Apply(edit, "HighlightDiffusion", 30f);
            LegacyFilmControlScenarios.Apply(edit, "WbShiftRed", 4f);
            LegacyFilmControlScenarios.Apply(edit, "WbShiftBlue", -3f);

            string json = JsonSerializer.Serialize(edit);

            // PascalCase member names: the on-disk contract older releases wrote.
            foreach (string control in LegacyFilmControlScenarios.Controls)
            {
                Assert.Contains($"\"{control}\"", json);
            }

            RawEditParameters restored = JsonSerializer.Deserialize<RawEditParameters>(json)!;
            Assert.Equal(40f, restored.Halation);
            Assert.Equal(30f, restored.HighlightDiffusion);
            Assert.Equal(4, restored.WbShiftRed);
            Assert.Equal(-3, restored.WbShiftBlue);
        }

        [Theory]
        [InlineData("Halation", 40f)]
        [InlineData("HighlightDiffusion", 30f)]
        [InlineData("WbShiftRed", 4f)]
        [InlineData("WbShiftBlue", -3f)]
        public void RetiredControl_ShouldSurviveTheCatalogRoundTrip(
            string control, float value)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"film_dedupe_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string photoPath = Path.Combine(tempDir, "legacy-edit.raw");
                File.WriteAllBytes(photoPath, new byte[64]);
                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");
                RawEditParameters saved = LegacyFilmControlScenarios.SavedEdit(control, value);

                // Persist through the real catalog the editor uses, then read
                // it back in a fresh service instance: this is exactly what
                // happens when an edit saved by an older release is reopened.
                var writer = new PhotoCatalogService(catalogPath);
                writer.UpsertEntry(photoPath, saved, persistImmediately: true);

                string catalogJson = File.ReadAllText(catalogPath);
                Assert.Contains($"\"{control}\"", catalogJson);

                var reader = new PhotoCatalogService(catalogPath);
                Assert.True(reader.TryGetParameters(photoPath, out RawEditParameters? loaded));
                Assert.NotNull(loaded);
                Assert.Equal(value, LegacyFilmControlScenarios.Read(loaded!, control));

                // The native edit JSON must be exactly what the direct edit
                // produces, and the affected native field the value it had
                // before the sliders were retired.
                string expected = LegacyFilmControlScenarios.NativeJson(saved);
                string actual = LegacyFilmControlScenarios.NativeJson(loaded!);
                Assert.Equal(expected, actual);
                LegacyFilmControlScenarios.AssertNativeMapping(control, actual);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        /// <summary>
        /// A catalog entry as a pre-Stage-4 release wrote it, with no help
        /// from the current serializer: every retired control loads, keeps its
        /// value, and maps to the same native JSON and numbers as before.
        /// </summary>
        [Fact]
        public void LegacyCatalogEntry_ShouldLoadEveryRetiredControlAndMapAsBefore()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"film_dedupe_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string photoPath = Path.Combine(tempDir, "legacy.raw");
                File.WriteAllBytes(photoPath, new byte[64]);
                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");
                string portable = PhotoCatalogService.NormalizePortablePath(photoPath);
                string volumeRelative = PhotoCatalogService.ExtractVolumeRelativePath(photoPath);

                string json = $$"""
                {
                  "FormatVersion": 1,
                  "LastPlatform": "Windows",
                  "Entries": [
                    {
                      "PortablePath": "{{portable}}",
                      "VolumeRelativePath": "{{volumeRelative}}",
                      "FileName": "legacy.raw",
                      "FileSizeBytes": 64,
                      "LastPlatform": "Windows",
                      "EditParameters": {
                        "ExposureEv": 0.5,
                        "Halation": 40.0,
                        "HighlightDiffusion": 30.0,
                        "WbShiftRed": 4,
                        "WbShiftBlue": -3
                      }
                    }
                  ]
                }
                """;
                File.WriteAllText(catalogPath, json);

                var catalog = new PhotoCatalogService(catalogPath);
                Assert.True(catalog.TryGetParameters(photoPath, out RawEditParameters? loaded));
                Assert.NotNull(loaded);
                RawEditParameters edit = loaded!;
                Assert.Equal(0.5f, edit.ExposureEv);
                Assert.Equal(40f, edit.Halation);
                Assert.Equal(30f, edit.HighlightDiffusion);
                Assert.Equal(4, edit.WbShiftRed);
                Assert.Equal(-3, edit.WbShiftBlue);

                RawEditParameters direct = LegacyFilmControlScenarios.NeutralEdit();
                direct.ExposureEv = 0.5f;
                direct.Halation = 40f;
                direct.HighlightDiffusion = 30f;
                direct.WbShiftRed = 4;
                direct.WbShiftBlue = -3;
                string nativeJson = LegacyFilmControlScenarios.NativeJson(edit);
                Assert.Equal(LegacyFilmControlScenarios.NativeJson(direct), nativeJson);

                using JsonDocument doc = JsonDocument.Parse(nativeJson);
                JsonElement root = doc.RootElement;
                Assert.Equal(0.4f, root.GetProperty("halation").GetSingle(), 5);
                Assert.Equal(0.3f, root.GetProperty("highlight_diffusion").GetSingle(), 5);
                // K = 5500 + 4*75 - (-3)*150 = 6250;
                // tint = 0 + 4*3.5 - (-3)*1 = 17, Duv = -17/100*0.05 = -0.0085.
                LegacyFilmControlScenarios.AssertWhiteBalance(root, 6250f, -0.0085f);
                Assert.False(root.TryGetProperty("film", out _),
                    "the retired S41/WB values must not be migrated into the new film block");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        /// <summary>
        /// The inspector half of the decision, read from the AXAML the tests
        /// ship: the four retired sliders are gone and the Film Effects block
        /// that replaces them is bound. The S41 group itself stays (Bleach
        /// Bypass and Fade), so this is a row removal, not a section removal.
        /// </summary>
        [Fact]
        public void Inspector_ShouldHideRetiredSlidersAndKeepFilmEffectsControls()
        {
            string path = Path.Combine(
                AppContext.BaseDirectory, "TestContent", "PhotoEditorView.axaml");
            Assert.True(File.Exists(path), "TestContent/PhotoEditorView.axaml is missing from the test output.");
            XDocument doc = XDocument.Load(path);
            XNamespace ns = "https://github.com/avaloniaui";

            List<string> sliderBindings = doc.Descendants(ns + "Slider")
                .Select(slider => (string?)slider.Attribute("Value") ?? string.Empty)
                .Where(value => value.StartsWith("{Binding ", StringComparison.Ordinal))
                .ToList();

            foreach (string retired in LegacyFilmControlScenarios.Controls)
            {
                Assert.DoesNotContain(sliderBindings, b => IsBoundTo(b, retired));
            }

            foreach (string kept in new[]
                     {
                         "FilmHalationAmount", "FilmDiffusionAmount",
                         "FilmWbAmount", "FilmWbShadow", "FilmWbHighlight"
                     })
            {
                Assert.Contains(sliderBindings, b => IsBoundTo(b, kept));
            }

            Assert.Contains(sliderBindings, b => IsBoundTo(b, "BleachBypass"));
            Assert.Contains(sliderBindings, b => IsBoundTo(b, "Fade"));
        }

        private static bool IsBoundTo(string binding, string property) =>
            binding == $"{{Binding {property}}}" ||
            binding.StartsWith($"{{Binding {property},", StringComparison.Ordinal);
    }

    /// <summary>
    /// The render half of Stage 4: a legacy edit loaded from JSON must produce
    /// the same preview bytes as the directly-built edit, and each retired
    /// control must still change the picture (i.e. still reach the engine).
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class GreyCardFilmDedupeRenderNativeTests : IClassFixture<GcAfterClassFixture>
    {
        /// <summary>The SHA-256 of the combined legacy edit's preview. The
        /// Stage 4 diff since b27bc1f touches only PhotoEditorView.axaml and
        /// DECISIONS.md, so the render path is unchanged and this is the
        /// b27bc1f output; a changed hash means a retired control stopped
        /// rendering the way it did before the sliders were hidden.</summary>
        private const string GoldenRenderHash =
            "eb90858eea9e0a87b873b4c5822b64c87a3fa96ad0b093202e9d76b7374d1de7";

        private readonly ITestOutputHelper _output;

        public GreyCardFilmDedupeRenderNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Halation", 40f)]
        [InlineData("HighlightDiffusion", 30f)]
        [InlineData("WbShiftRed", 4f)]
        [InlineData("WbShiftBlue", -3f)]
        public async Task LoadedLegacyControl_ShouldRenderLikeTheDirectEdit(
            string control, float value)
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = LegacyFilmControlScenarios.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            RawEditParameters neutral = LegacyFilmControlScenarios.NeutralEdit();
            RawEditParameters direct = LegacyFilmControlScenarios.SavedEdit(control, value);
            RawEditParameters loaded = LegacyFilmControlScenarios.RoundTripThroughDefaultSerializer(direct);

            byte[] neutralFrame;
            byte[] directFrame;
            byte[] loadedFrame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutralFrame = await RenderAsync(engine, image, neutral, lift);
                directFrame = await RenderAsync(engine, image, direct, lift);
                loadedFrame = await RenderAsync(engine, image, loaded, lift);
            }

            // Still applied at render time: hiding the slider did not drop the
            // field from the pipeline.
            Assert.NotEqual(neutralFrame, directFrame);
            // And the saved-then-loaded edit is the same render as the direct one.
            Assert.Equal(directFrame, loadedFrame);
        }

        [Fact]
        public async Task LegacyFilmEditRender_ShouldKeepItsMasterHash()
        {
            if (!TestRequirements.Platform(_output, "Windows x64",
                    OperatingSystem.IsWindows() &&
                    RuntimeInformation.ProcessArchitecture == Architecture.X64)) return;
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = LegacyFilmControlScenarios.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            RawEditParameters edit = LegacyFilmControlScenarios.NeutralEdit();
            edit.Halation = 40f;
            edit.HighlightDiffusion = 30f;
            edit.WbShiftRed = 4;
            edit.WbShiftBlue = -3;

            byte[] frame;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                frame = await RenderAsync(engine, image, edit, lift);
            }

            string hash = Convert.ToHexString(SHA256.HashData(frame)).ToLowerInvariant();
            _output.WriteLine($"combined legacy film edit render SHA-256: {hash}");
            Assert.Equal(GoldenRenderHash, hash);
        }

        private static async Task<byte[]> RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift)
        {
            var request = new RenderPreviewRequest(
                TargetWidth: image.Width,
                TargetHeight: image.Height);
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift,
                LegacyFilmControlScenarios.AsShotKelvin,
                LegacyFilmControlScenarios.AsShotTint,
                request);
            return frame.BgraBytes;
        }
    }

    /// <summary>
    /// Shared Stage 4 scenarios: an edit saved with one of the retired
    /// inspector controls and the native edit values its mapper produced.
    /// </summary>
    internal static class LegacyFilmControlScenarios
    {
        internal const float AsShotKelvin = 5500f;
        internal const float AsShotTint = 0f;

        internal static readonly string[] Controls =
        {
            "Halation", "HighlightDiffusion", "WbShiftRed", "WbShiftBlue"
        };

        internal static RawEditParameters NeutralEdit() => new()
        {
            FilmProfile = FilmProfileId.Provia,
            WhiteBalance = WhiteBalancePreset.AsShot
        };

        internal static RawEditParameters SavedEdit(string control, float value)
        {
            RawEditParameters edit = NeutralEdit();
            Apply(edit, control, value);
            return edit;
        }

        internal static void Apply(RawEditParameters edit, string control, float value)
        {
            switch (control)
            {
                case "Halation":
                    edit.Halation = value;
                    break;
                case "HighlightDiffusion":
                    edit.HighlightDiffusion = value;
                    break;
                case "WbShiftRed":
                    edit.WbShiftRed = (int)value;
                    break;
                case "WbShiftBlue":
                    edit.WbShiftBlue = (int)value;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(control), control, "Unknown retired control.");
            }
        }

        internal static float Read(RawEditParameters edit, string control) => control switch
        {
            "Halation" => edit.Halation,
            "HighlightDiffusion" => edit.HighlightDiffusion,
            "WbShiftRed" => edit.WbShiftRed,
            "WbShiftBlue" => edit.WbShiftBlue,
            _ => throw new ArgumentOutOfRangeException(
                nameof(control), control, "Unknown retired control.")
        };

        internal static RawEditParameters RoundTripThroughDefaultSerializer(RawEditParameters edit) =>
            JsonSerializer.Deserialize<RawEditParameters>(JsonSerializer.Serialize(edit))!;

        internal static string NativeJson(RawEditParameters edit) =>
            GreyCardEditMapper.ToJson(
                edit, asShotKelvin: AsShotKelvin, asShotTint: AsShotTint);

        /// <summary>
        /// The native values the b27bc1f mapper wrote for each retired control,
        /// recomputed from its formulas: the S41 optical finish writes its four
        /// root fields as 0..1, and the WB shift folds into the white-balance
        /// target K = asShotK - blue*150 + red*75 and tint = asShotTint +
        /// red*3.5 - blue*1, written as GreyCard Duv -tint/100*0.05.
        /// </summary>
        internal static void AssertNativeMapping(string control, string json)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            switch (control)
            {
                case "Halation":
                    Assert.Equal(0.4f, root.GetProperty("halation").GetSingle(), 5);
                    break;
                case "HighlightDiffusion":
                    Assert.Equal(0.3f, root.GetProperty("highlight_diffusion").GetSingle(), 5);
                    break;
                case "WbShiftRed":
                    // K = 5500 + 4*75 = 5800; tint = 4*3.5 = 14 -> Duv -0.007.
                    AssertWhiteBalance(root, 5800f, -0.007f);
                    break;
                case "WbShiftBlue":
                    // K = 5500 - (-3)*150 = 5950; tint = -(-3) = 3 -> Duv -0.0015.
                    AssertWhiteBalance(root, 5950f, -0.0015f);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(control), control, "Unknown retired control.");
            }
        }

        internal static void AssertWhiteBalance(JsonElement root, float kelvin, float duv)
        {
            JsonElement wb = root.GetProperty("white_balance");
            Assert.Equal("custom", wb.GetProperty("mode").GetString());
            Assert.Equal(kelvin, wb.GetProperty("temperature").GetSingle(), 3);
            Assert.Equal(duv, wb.GetProperty("tint").GetSingle(), 5);
        }

        internal static string? FindRepoRoot()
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
