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
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public class PreviewQualityTests : IDisposable
    {
        private readonly string _testDir;

        public PreviewQualityTests()
        {
            _testDir = Path.Combine(Path.GetTempPath(), $"FujifyPreviewQuality_{Guid.NewGuid():N}");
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
        public void PreviewQualityMath_AutoAndHigh_KeepSourceSize()
        {
            Assert.Equal((1920, 1080), PreviewQualityMath.TargetSize(1920, 1080, "Auto"));
            Assert.Equal((4032, 3024), PreviewQualityMath.TargetSize(4032, 3024, "High"));
            Assert.Equal((480, 640), PreviewQualityMath.TargetSize(480, 640, null));
            Assert.Equal((480, 640), PreviewQualityMath.TargetSize(480, 640, "bogus"));
        }

        [Fact]
        public void PreviewQualityMath_BalancedAndPerformance_UseLongEdgeCaps()
        {
            Assert.Equal((384, 216), PreviewQualityMath.TargetSize(1920, 1080, "Balanced"));
            Assert.Equal((216, 384), PreviewQualityMath.TargetSize(1080, 1920, "Balanced"));
            Assert.Equal((256, 192), PreviewQualityMath.TargetSize(640, 480, "Performance"));
            Assert.Equal((192, 256), PreviewQualityMath.TargetSize(480, 640, " performance "));
        }

        [Fact]
        public void PreviewQualityMath_TargetSize_IsEvenAspectPreservingAndNeverUpscales()
        {
            var (w1, h1) = PreviewQualityMath.TargetSize(4032, 3024, "Balanced");
            Assert.Equal(384, w1);
            Assert.Equal(288, h1);
            Assert.Equal(0, w1 % 2);
            Assert.Equal(0, h1 % 2);

            var (w2, h2) = PreviewQualityMath.TargetSize(1921, 1081, "Balanced");
            Assert.True(w2 <= 384 && h2 <= 384);
            Assert.Equal(0, w2 % 2);
            Assert.Equal(0, h2 % 2);
            double srcAspect = 1921.0 / 1081.0;
            double dstAspect = (double)w2 / h2;
            Assert.True(Math.Abs(srcAspect - dstAspect) < 0.02, $"aspect drifted: {srcAspect} -> {dstAspect}");

            // Already smaller than the cap: never upscaled.
            Assert.Equal((200, 100), PreviewQualityMath.TargetSize(200, 100, "Performance"));
            Assert.Equal((384, 288), PreviewQualityMath.TargetSize(384, 288, "Balanced"));
        }

        [Fact]
        public void PreviewQualityMath_DecimateBgra_SamplesNearestNeighbourAndForcesOpaque()
        {
            const int sw = 4, sh = 4;
            byte[] src = new byte[sw * sh * 4];
            for (int i = 0; i < sw * sh; i++)
            {
                src[i * 4] = (byte)i;      // B
                src[i * 4 + 1] = (byte)(i + 1); // G
                src[i * 4 + 2] = (byte)(i + 2); // R
                src[i * 4 + 3] = 0;         // A left opaque by the decimator
            }

            byte[] dst = new byte[2 * 2 * 4];
            PreviewQualityMath.DecimateBgra(src, sw, sh, dst, 2, 2);

            // Destination texel (0,0) samples source (1,1); (1,1) samples (3,3).
            Assert.Equal(5, dst[0]);
            Assert.Equal(15, dst[(1 * 2 + 1) * 4]);
            for (int i = 0; i < 4; i++) Assert.Equal(255, dst[i * 4 + 3]);
        }

        [Fact]
        public void CameraSettings_StabilizeBurst_DefaultsOffAndRoundTrips()
        {
            Assert.False(new CameraSettings().StabilizeBurst);
            Assert.False(new AppSettings().Camera.StabilizeBurst);

            string settingsPath = Path.Combine(_testDir, "settings.json");
            var service = new SettingsService(settingsPath);
            service.Settings.Camera.StabilizeBurst = true;
            service.Save();

            var reloaded = new SettingsService(settingsPath).Settings.Camera;
            Assert.True(reloaded.StabilizeBurst);

            // Normalize keeps the flag untouched (it is a plain opt-in toggle).
            var camera = new CameraSettings { StabilizeBurst = true };
            camera.Normalize();
            Assert.True(camera.StabilizeBurst);
        }

        [Fact]
        public void PhotoCameraViewModel_PreviewQuality_PersistsAndCycles()
        {
            var settings = new FakeSettingsService();
            using var vm = CreateViewModel(settings);

            Assert.Equal("Auto", vm.PreviewQuality);
            Assert.Equal(0, vm.PreviewQualityIndex);
            Assert.False(vm.IsPreviewQualityCustom);

            vm.CyclePreviewQualityCommand.Execute(null);
            Assert.Equal("High", vm.PreviewQuality);
            Assert.Equal("High", settings.Settings.Camera.PreviewQuality);
            Assert.True(settings.SaveCount > 0);

            vm.PreviewQuality = "balanced";
            Assert.Equal("Balanced", vm.PreviewQuality);
            Assert.Equal("Balanced", settings.Settings.Camera.PreviewQuality);
            Assert.True(vm.IsPreviewQualityCustom);

            vm.PreviewQuality = "Performance";
            Assert.Equal(3, vm.PreviewQualityIndex);
            vm.CyclePreviewQualityCommand.Execute(null);
            Assert.Equal("Auto", vm.PreviewQuality);
            Assert.Equal("Auto", settings.Settings.Camera.PreviewQuality);
        }

        [Fact]
        public void PhotoCameraViewModel_StabilizeBurst_PersistsWithoutPlatformSupport()
        {
            var settings = new FakeSettingsService();
            using var vm = CreateViewModel(settings);

            Assert.False(vm.StabilizeBurst);
            Assert.False(vm.SupportsStabilization);

            vm.ToggleStabilizeBurstCommand.Execute(null);
            Assert.True(vm.StabilizeBurst);
            Assert.True(settings.Settings.Camera.StabilizeBurst);
            Assert.True(settings.SaveCount > 0);
        }

        private PhotoCameraViewModel CreateViewModel(ISettingsService settings) => new(
            catalogService: new PhotoCatalogService(Path.Combine(_testDir, "catalog.json"), persistToDisk: false),
            settingsService: settings,
            lutService: new OfficialLutService(Path.Combine(_testDir, "luts")));

        private sealed class FakeSettingsService : ISettingsService
        {
            public AppSettings Settings { get; } = new AppSettings();
            public int SaveCount { get; private set; }
            public void Save() => SaveCount++;
            public void Load() { }
        }
    }
}