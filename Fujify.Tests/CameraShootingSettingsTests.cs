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
using Xunit;

namespace Fujify.Tests
{
    /// <summary>Headless coverage for the batch-1 shooting settings planners and persistence.</summary>
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public class CameraShootingSettingsTests : IDisposable
    {
        private readonly string _testDir;

        public CameraShootingSettingsTests()
        {
            _testDir = Path.Combine(Path.GetTempPath(), $"FujifyShooting_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_testDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_testDir)) Directory.Delete(_testDir, true);
            }
            catch { }
        }

        [Fact]
        public void CameraSettings_Batch1DefaultsAreSane()
        {
            var camera = new AppSettings().Camera;

            Assert.False(camera.ShowHistogram);
            Assert.Equal(0, camera.SelfTimerSeconds);
            Assert.Equal("High", camera.JpegQuality);
            Assert.False(camera.MirrorFrontCapture);
            Assert.True(camera.ShutterSound);
            Assert.False(camera.VolumeButtonShutter);
        }

        [Fact]
        public void CameraSettings_NormalizeClampsNewFields()
        {
            var camera = new CameraSettings { SelfTimerSeconds = 7, JpegQuality = "bogus" };
            camera.Normalize();
            Assert.Equal(0, camera.SelfTimerSeconds);
            Assert.Equal("High", camera.JpegQuality);

            camera.SelfTimerSeconds = 10;
            camera.JpegQuality = " low ";
            camera.Normalize();
            Assert.Equal(10, camera.SelfTimerSeconds);
            Assert.Equal("Low", camera.JpegQuality);
        }

        [Fact]
        public void CameraSettings_Batch1FieldsRoundTripThroughSettingsService()
        {
            string path = Path.Combine(_testDir, "settings.json");
            var service = new SettingsService(path);
            var camera = service.Settings.Camera;
            camera.ShowHistogram = true;
            camera.SelfTimerSeconds = 5;
            camera.JpegQuality = "Medium";
            camera.MirrorFrontCapture = true;
            camera.ShutterSound = false;
            camera.VolumeButtonShutter = true;
            service.Save();

            var reloaded = new SettingsService(path).Settings.Camera;
            Assert.True(reloaded.ShowHistogram);
            Assert.Equal(5, reloaded.SelfTimerSeconds);
            Assert.Equal("Medium", reloaded.JpegQuality);
            Assert.True(reloaded.MirrorFrontCapture);
            Assert.False(reloaded.ShutterSound);
            Assert.True(reloaded.VolumeButtonShutter);
        }

        [Fact]
        public void SelfTimer_OffersChoicesAndNeverDelaysVideo()
        {
            Assert.Equal(new[] { 0, 3, 5, 10 }, CameraSelfTimer.Delays);
            Assert.Equal(3, CameraSelfTimer.NormalizeSeconds(3));
            Assert.Equal(10, CameraSelfTimer.NormalizeSeconds(10));
            Assert.Equal(0, CameraSelfTimer.NormalizeSeconds(7));
            Assert.Equal(0, CameraSelfTimer.NormalizeSeconds(-2));

            Assert.True(CameraSelfTimer.ShouldDelay(isVideoMode: false, seconds: 5));
            Assert.False(CameraSelfTimer.ShouldDelay(isVideoMode: true, seconds: 5));
            Assert.False(CameraSelfTimer.ShouldDelay(isVideoMode: false, seconds: 0));
            Assert.True(CameraSelfTimer.IsActive(3));
            Assert.False(CameraSelfTimer.IsActive(0));
        }

        [Fact]
        public void JpegQuality_MapsTiersToEncoderLevel()
        {
            Assert.Equal("High", CameraJpegQuality.Normalize("bogus"));
            Assert.Equal("Medium", CameraJpegQuality.Normalize(" medium "));
            Assert.Equal("Low", CameraJpegQuality.Normalize("LOW"));

            int high = CameraJpegQuality.EncoderQuality("High");
            int medium = CameraJpegQuality.EncoderQuality("Medium");
            int low = CameraJpegQuality.EncoderQuality("Low");
            Assert.True(high >= medium && medium >= low);
            Assert.InRange(low, 1, 100);
            Assert.InRange(high, 1, 100);
        }

        [Fact]
        public void WhiteBalancePresets_MapToKelvin()
        {
            Assert.Equal("Auto", CameraWhiteBalancePresets.Presets[0]);
            Assert.True(CameraWhiteBalancePresets.IsAuto("auto"));
            Assert.False(CameraWhiteBalancePresets.IsAuto("Daylight"));

            Assert.Equal(5500f, CameraWhiteBalancePresets.KelvinFor("Daylight"));
            Assert.Equal(6500f, CameraWhiteBalancePresets.KelvinFor("Cloudy"));
            Assert.Equal(7500f, CameraWhiteBalancePresets.KelvinFor("Shade"));
            Assert.Equal(3200f, CameraWhiteBalancePresets.KelvinFor("Tungsten"));
            Assert.Equal(4000f, CameraWhiteBalancePresets.KelvinFor("Fluorescent"));

            Assert.Equal("Daylight", CameraWhiteBalancePresets.MatchKelvin(5500f));
            Assert.Equal("Tungsten", CameraWhiteBalancePresets.MatchKelvin(3210f, 120f));
            Assert.Equal("Custom", CameraWhiteBalancePresets.MatchKelvin(2000f));
        }

        [Fact]
        public void MirrorFront_OnlyMirrorsFrontWhenEnabled_AndFlipsHorizontally()
        {
            Assert.True(CameraCaptureMirror.ShouldMirror(isFrontCamera: true, mirrorFrontSetting: true));
            Assert.False(CameraCaptureMirror.ShouldMirror(isFrontCamera: false, mirrorFrontSetting: true));
            Assert.False(CameraCaptureMirror.ShouldMirror(isFrontCamera: true, mirrorFrontSetting: false));

            // 2x1 image, BGRA pixels A then B.
            byte[] src = { 1, 2, 3, 4, 5, 6, 7, 8 };
            byte[] dst = new byte[8];
            CameraCaptureMirror.FlipBgraHorizontal(src, 2, 1, dst);
            Assert.Equal(new byte[] { 5, 6, 7, 8, 1, 2, 3, 4 }, dst);

            byte[] roundTrip = new byte[8];
            CameraCaptureMirror.FlipBgraHorizontal(dst, 2, 1, roundTrip);
            Assert.Equal(src, roundTrip);
        }

        [Fact]
        public void Histogram_BucketingIsBoundedAndPeaksLocate()
        {
            var empty = CameraHistogramMath.BucketedHeights(null, 8);
            Assert.Equal(8, empty.Length);
            Assert.All(empty, v => Assert.Equal(0.0, v));

            var bins = new int[256];
            bins[128] = 1000;
            var heights = CameraHistogramMath.BucketedHeights(bins, 16);
            Assert.Equal(16, heights.Length);
            Assert.All(heights, v => Assert.InRange(v, 0.0, 1.0));
            int peak = Array.IndexOf(heights, heights[0]);
            for (int i = 0; i < heights.Length; i++)
            {
                if (heights[i] > heights[peak]) peak = i;
            }
            // Bin 128 falls in bucket 8 of 16.
            Assert.Equal(8, peak);
            Assert.True(heights[peak] > 0.1);
            Assert.Equal(0.0, heights[0]);

            // Bucket count is clamped to [1,256].
            Assert.Single(CameraHistogramMath.BucketedHeights(bins, 0));
            Assert.Equal(256, CameraHistogramMath.BucketedHeights(bins, 9999).Length);
        }

        [Fact]
        public void VolumeShutter_GatesOnSettingModeAndBusy()
        {
            Assert.True(CameraVolumeShutterPlanner.ShouldCapture(settingEnabled: true, running: true, videoMode: false, busy: false));
            Assert.False(CameraVolumeShutterPlanner.ShouldCapture(true, false, false, false));
            Assert.False(CameraVolumeShutterPlanner.ShouldCapture(true, true, true, false));
            Assert.False(CameraVolumeShutterPlanner.ShouldCapture(true, true, false, true));
            Assert.False(CameraVolumeShutterPlanner.ShouldCapture(false, true, false, false));
        }

        [Fact]
        public void MobileCameraSettings_ShutterSoundDefaultsOn()
        {
            Assert.True(new MobileCameraSettings().ShutterSound);
        }
    }
}