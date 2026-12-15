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
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public class PreferencesCameraSettingsTests : IDisposable
    {
        private readonly string _testDir;

        public PreferencesCameraSettingsTests()
        {
            _testDir = Path.Combine(Path.GetTempPath(), $"FujifyCameraSettings_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_testDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_testDir))
                {
                    Directory.Delete(_testDir, true);
                }
            }
            catch { }
        }

        [Fact]
        public void AppSettings_Camera_HasExpectedDefaults()
        {
            var camera = new AppSettings().Camera;

            Assert.NotNull(camera);
            Assert.False(camera.CaptureRaw);
            Assert.False(camera.UltraHdr);
            Assert.Equal(6, camera.BurstFrameCount);
            Assert.False(camera.Flash);
            Assert.Equal("Off", camera.FlashMode);
            Assert.True(camera.RecordAudio);
            Assert.Equal("RuleOfThirds", camera.GridMode);
            Assert.True(camera.ShowLevel);
            Assert.Equal("Auto", camera.PreviewQuality);
            Assert.True(camera.AutoExposure);
            Assert.Equal(0f, camera.ExposureCompensationEv);
            Assert.True(camera.WhiteBalanceAuto);
            Assert.Equal(5500f, camera.WhiteBalanceKelvin);
            Assert.Equal(200, camera.Iso);
            Assert.Equal(1.0 / 125.0, camera.ShutterSeconds, 6);
        }

        [Fact]
        public void CameraSettings_ClampsBurstFrameCount()
        {
            Assert.Equal(1, CameraSettings.ClampBurstFrameCount(0));
            Assert.Equal(1, CameraSettings.ClampBurstFrameCount(-4));
            Assert.Equal(8, CameraSettings.ClampBurstFrameCount(9));
            Assert.Equal(5, CameraSettings.ClampBurstFrameCount(5));

            var camera = new CameraSettings { BurstFrameCount = 0 };
            camera.Normalize();
            Assert.Equal(1, camera.BurstFrameCount);

            camera.BurstFrameCount = 99;
            camera.Normalize();
            Assert.Equal(8, camera.BurstFrameCount);
        }

        [Fact]
        public void CameraSettings_NormalizesInvalidEnumStrings()
        {
            Assert.Equal("RuleOfThirds", CameraSettings.NormalizeGridMode("bogus"));
            Assert.Equal("GoldenRatio", CameraSettings.NormalizeGridMode("goldenratio"));
            Assert.Equal("Auto", CameraSettings.NormalizePreviewQuality(null));
            Assert.Equal("Performance", CameraSettings.NormalizePreviewQuality(" performance "));
            Assert.Equal("Off", CameraSettings.NormalizeFlashMode(null));
            Assert.Equal("Off", CameraSettings.NormalizeFlashMode("bogus"));
            Assert.Equal("Auto", CameraSettings.NormalizeFlashMode(" auto "));
            Assert.Equal("On", CameraSettings.NormalizeFlashMode("ON"));
            Assert.Equal("Off", CameraSettings.NormalizeFlashMode("off"));
        }

        [Fact]
        public void CameraSettings_RoundTripsThroughSettingsService()
        {
            string settingsPath = Path.Combine(_testDir, "settings.json");

            var service = new SettingsService(settingsPath);
            var camera = service.Settings.Camera;
            camera.CaptureRaw = true;
            camera.UltraHdr = true;
            camera.BurstFrameCount = 4;
            camera.FlashMode = "Auto";
            camera.RecordAudio = false;
            camera.GridMode = "Crosshair";
            camera.ShowLevel = false;
            camera.PreviewQuality = "Balanced";
            camera.AutoExposure = false;
            camera.ExposureCompensationEv = -1.5f;
            camera.WhiteBalanceAuto = false;
            camera.WhiteBalanceKelvin = 4300f;
            camera.Iso = 1600;
            camera.ShutterSeconds = 1.0 / 250.0;
            service.Save();
            Assert.True(File.Exists(settingsPath));

            var reloaded = new SettingsService(settingsPath).Settings.Camera;
            Assert.True(reloaded.CaptureRaw);
            Assert.True(reloaded.UltraHdr);
            Assert.Equal(4, reloaded.BurstFrameCount);
            Assert.Equal("Auto", reloaded.FlashMode);
            Assert.False(reloaded.RecordAudio);
            Assert.Equal("Crosshair", reloaded.GridMode);
            Assert.False(reloaded.ShowLevel);
            Assert.Equal("Balanced", reloaded.PreviewQuality);
            Assert.False(reloaded.AutoExposure);
            Assert.Equal(-1.5f, reloaded.ExposureCompensationEv);
            Assert.False(reloaded.WhiteBalanceAuto);
            Assert.Equal(4300f, reloaded.WhiteBalanceKelvin);
            Assert.Equal(1600, reloaded.Iso);
            Assert.Equal(1.0 / 250.0, reloaded.ShutterSeconds, 6);
        }

        [Fact]
        public void AppSettings_LegacyJsonWithoutCameraSection_LoadsDefaults()
        {
            string settingsPath = Path.Combine(_testDir, "legacy-settings.json");
            File.WriteAllText(settingsPath, "{ \"ThemeMode\": \"Dark\", \"Language\": \"fr\" }");

            var service = new SettingsService(settingsPath);

            Assert.Equal("Dark", service.Settings.ThemeMode);
            Assert.Equal(6, service.Settings.Camera.BurstFrameCount);
            Assert.Equal("RuleOfThirds", service.Settings.Camera.GridMode);
        }

        [Fact]
        public void PreferencesViewModel_Save_WritesClampedCameraDefaults()
        {
            string settingsPath = Path.Combine(_testDir, "settings.json");
            var settingsService = new SettingsService(settingsPath);
            var licenseService = new LicenseService(settingsService);
            var prefs = new PreferencesViewModel(settingsService, licenseService);

            prefs.CameraCaptureRaw = true;
            prefs.CameraBurstFrameCount = 42; // clamped to 8
            prefs.CameraGridModeIndex = 4; // Diagonal
            prefs.CameraPreviewQualityIndex = 3; // Performance
            prefs.CameraShowLevel = false;
            prefs.CameraAutoExposure = false;
            prefs.CameraExposureCompensationEv = 0.7;
            prefs.CameraWhiteBalanceAuto = false;
            prefs.CameraWhiteBalanceKelvin = 4000;
            prefs.CameraIso = 1600;
            prefs.CameraShutterSeconds = 1.0 / 320.0;

            prefs.SaveCommand.Execute(null);

            var saved = settingsService.Settings.Camera;
            Assert.True(saved.CaptureRaw);
            Assert.Equal(8, saved.BurstFrameCount);
            Assert.Equal("Diagonal", saved.GridMode);
            Assert.Equal("Performance", saved.PreviewQuality);
            Assert.False(saved.ShowLevel);
            Assert.False(saved.AutoExposure);
            Assert.Equal(0.7f, saved.ExposureCompensationEv, 3);
            Assert.False(saved.WhiteBalanceAuto);
            Assert.Equal(4000f, saved.WhiteBalanceKelvin);
            Assert.Equal(1600, saved.Iso);
            Assert.Equal(1.0 / 320.0, saved.ShutterSeconds, 6);

            var reloaded = new SettingsService(settingsPath).Settings.Camera;
            Assert.Equal("Diagonal", reloaded.GridMode);
            Assert.Equal(8, reloaded.BurstFrameCount);
            Assert.Equal("Performance", reloaded.PreviewQuality);
        }

        [Fact]
        public void PreferencesViewModel_RenameAndDeleteRecipe_PersistThroughSettingsService()
        {
            string settingsPath = Path.Combine(_testDir, "settings.json");
            var settingsService = new SettingsService(settingsPath);
            var recipe = new SavedFilmRecipe
            {
                Id = "recipe-1",
                Name = "Original",
                FilmTag = "CC",
                Parameters = new RawEditParameters { FilmProfile = FilmProfileId.ClassicChrome }
            };
            settingsService.Settings.SavedRecipes.Add(recipe);
            settingsService.Save();

            var licenseService = new LicenseService(settingsService);
            var prefs = new PreferencesViewModel(settingsService, licenseService);

            Assert.True(prefs.HasCameraRecipes);
            Assert.Single(prefs.CameraRecipes);

            Assert.True(prefs.RenameCameraRecipe("recipe-1", "  Renamed Recipe  "));
            Assert.Equal("Renamed Recipe", settingsService.Settings.SavedRecipes[0].Name);
            Assert.Equal("recipe-1", settingsService.Settings.SavedRecipes[0].Id);
            Assert.Equal("Renamed Recipe", prefs.CameraRecipes[0].DisplayName);

            var reloaded = new SettingsService(settingsPath);
            Assert.Equal("Renamed Recipe", reloaded.Settings.SavedRecipes[0].Name);
            Assert.Equal("recipe-1", reloaded.Settings.SavedRecipes[0].Id);

            Assert.False(prefs.RenameCameraRecipe("recipe-1", "   "));

            Assert.True(prefs.DeleteCameraRecipe("recipe-1"));
            Assert.Empty(settingsService.Settings.SavedRecipes);
            Assert.False(prefs.HasCameraRecipes);
            Assert.Empty(new SettingsService(settingsPath).Settings.SavedRecipes);
        }

        [Fact]
        public async Task OfficialLutService_ListsImportedAndDeletedUserLuts()
        {
            string lutRoot = Path.Combine(_testDir, "luts");
            string sourceDir = Path.Combine(_testDir, "src");
            Directory.CreateDirectory(sourceDir);
            string cubePath = Path.Combine(sourceDir, "Studio Look.cube");
            File.WriteAllText(cubePath, BuildCube(17, "Studio Look"));

            var lutService = new OfficialLutService(lutRoot);
            var imported = await lutService.ImportCustomLutFilesAsync(new[] { cubePath });

            Assert.Single(imported);
            string id = imported[0].Id;

            var listed = lutService.GetCustomLuts();
            Assert.Single(listed);
            Assert.Equal(id, listed[0].Id);
            Assert.Equal("Studio Look", listed[0].DisplayName);
            Assert.Equal(17, listed[0].GridSize);
            Assert.True(Directory.Exists(lutService.GetCustomLutDirectory()));

            Assert.True(lutService.DeleteCustomLut(id));
            Assert.Empty(lutService.GetCustomLuts());
            Assert.False(File.Exists(Path.Combine(lutService.GetCustomLutDirectory(), "Studio Look.cube")));
        }

        private static string BuildCube(int size, string title)
        {
            var sb = new StringBuilder();
            sb.Append("TITLE \"").Append(title).Append("\"\r\n");
            sb.Append("LUT_3D_SIZE ").Append(size.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            for (int b = 0; b < size; b++)
            {
                for (int g = 0; g < size; g++)
                {
                    for (int r = 0; r < size; r++)
                    {
                        float rf = r / (float)(size - 1);
                        float gf = g / (float)(size - 1);
                        float bf = b / (float)(size - 1);
                        sb.Append(rf.ToString("0.######", CultureInfo.InvariantCulture)).Append(' ')
                          .Append(gf.ToString("0.######", CultureInfo.InvariantCulture)).Append(' ')
                          .Append(bf.ToString("0.######", CultureInfo.InvariantCulture)).Append("\r\n");
                    }
                }
            }
            return sb.ToString();
        }
    }
}
