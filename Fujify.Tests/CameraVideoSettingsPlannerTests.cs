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
using System.Linq;
using Fujify.Services;
using Fujify.Services.Camera;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraVideoSettingsPlannerTests
{
    private static CameraVideoCapabilities FullCaps(bool hevc = true, bool stabilization = true) => new()
    {
        IsSupported = true,
        SupportsAudio = true,
        SupportsHevc = hevc,
        SupportsStabilization = stabilization,
        SupportedResolutions = new[] { "720p", "1080p", "4K" },
        SupportedFrameRates = new[] { 30, 60 }
    };

    [Fact]
    public void CameraSettings_VideoDefaults_AreCanonical()
    {
        var camera = new CameraSettings();

        Assert.Equal("1080p", camera.VideoResolution);
        Assert.Equal("HEVC", camera.VideoCodec);
        Assert.Equal(30, camera.VideoFrameRate);
        Assert.Equal("High", camera.VideoBitrateQuality);
        Assert.True(camera.VideoStabilization);
        Assert.Equal("Auto", camera.VideoOrientation);
    }

    [Fact]
    public void CameraSettings_Normalize_ClampsVideoFields()
    {
        var camera = new CameraSettings
        {
            VideoResolution = "bogus",
            VideoCodec = "av1",
            VideoFrameRate = 24,
            VideoBitrateQuality = "ultra",
            VideoOrientation = "sideways"
        };

        camera.Normalize();

        Assert.Equal("1080p", camera.VideoResolution);
        Assert.Equal("H264", camera.VideoCodec);
        Assert.Equal(30, camera.VideoFrameRate);
        Assert.Equal("High", camera.VideoBitrateQuality);
        Assert.Equal("Auto", camera.VideoOrientation);

        camera.VideoFrameRate = 120;
        camera.VideoCodec = "hevc";
        camera.VideoResolution = "4K";
        camera.Normalize();

        Assert.Equal(60, camera.VideoFrameRate);
        Assert.Equal("HEVC", camera.VideoCodec);
        Assert.Equal("4K", camera.VideoResolution);
    }

    [Theory]
    [InlineData(1920, 1080, "1080p", 1920, 1080)]
    [InlineData(1080, 1920, "1080p", 1080, 1920)]
    [InlineData(1440, 1080, "720p", 960, 720)]
    [InlineData(1920, 1080, "4K", 3840, 2160)]
    public void ResolveEncodeSize_PreservesAspectAndEvenDimensions(int previewW, int previewH, string tier, int expectedW, int expectedH)
    {
        var (w, h) = CameraVideoSettingsPlanner.ResolveEncodeSize(tier, previewW, previewH);

        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
        Assert.Equal(0, w % 2);
        Assert.Equal(0, h % 2);
    }

    [Fact]
    public void BitrateBps_OrdersHighAboveMediumAboveLow()
    {
        int high = CameraVideoSettingsPlanner.BitrateBps(1920, 1080, 30, "High");
        int medium = CameraVideoSettingsPlanner.BitrateBps(1920, 1080, 30, "Medium");
        int low = CameraVideoSettingsPlanner.BitrateBps(1920, 1080, 30, "Low");

        Assert.True(high > medium, $"{high} !> {medium}");
        Assert.True(medium > low, $"{medium} !> {low}");
        Assert.True(low >= 1_000_000);
    }

    [Theory]
    [InlineData("Auto", 0, 0)]
    [InlineData("Auto", 90, 90)]
    [InlineData("Auto", 270, 270)]
    [InlineData("Portrait", 0, 0)]
    [InlineData("Portrait", 90, 0)]
    [InlineData("Landscape", 90, 90)]
    [InlineData("Landscape", 270, 270)]
    [InlineData("Landscape", 0, 90)]
    public void ResolveRotationHint_MapsOrientationPreference(string orientation, int displayRotation, int expected)
    {
        Assert.Equal(expected, CameraVideoSettingsPlanner.ResolveRotationHint(orientation, displayRotation));
    }

    [Fact]
    public void NormalizeSupportedResolution_FallsBackToNearestAtOrBelow()
    {
        var supported = new[] { "720p", "1080p" };

        Assert.Equal("1080p", CameraVideoSettingsPlanner.NormalizeSupportedResolution("4K", supported));
        Assert.Equal("720p", CameraVideoSettingsPlanner.NormalizeSupportedResolution("720p", supported));

        var only4K = new[] { "4K" };
        Assert.Equal("4K", CameraVideoSettingsPlanner.NormalizeSupportedResolution("720p", only4K));
    }

    [Fact]
    public void Build_DowngradesHevcWhenUnsupported_AndForcesH264()
    {
        var settings = CameraVideoSettingsPlanner.Build(
            "1080p", "HEVC", 30, "High", "Auto", recordAudio: true, stabilize: true,
            FullCaps(hevc: false), 1920, 1080);

        Assert.Equal(CameraVideoCodec.H264, settings.Codec);
    }

    [Fact]
    public void Build_UsesHevcAndStabilizationWhenAdvertised()
    {
        var settings = CameraVideoSettingsPlanner.Build(
            "1080p", "HEVC", 60, "Medium", "Landscape", recordAudio: true, stabilize: true,
            FullCaps(hevc: true), 1920, 1080);

        Assert.Equal(CameraVideoCodec.Hevc, settings.Codec);
        Assert.Equal(60, settings.FrameRate);
        Assert.True(settings.Stabilize);
        Assert.True(settings.RecordAudio);
        Assert.Equal("Landscape", settings.Orientation);
        Assert.Equal(1920, settings.Width);
        Assert.Equal(1080, settings.Height);
        Assert.True(settings.BitrateBps > 0);
    }

    [Fact]
    public void Build_GatesFeaturesToDeviceCapabilities()
    {
        var caps = new CameraVideoCapabilities
        {
            IsSupported = true,
            SupportsAudio = false,
            SupportsHevc = false,
            SupportsStabilization = false,
            SupportedResolutions = new[] { "720p" },
            SupportedFrameRates = new[] { 30 }
        };

        var settings = CameraVideoSettingsPlanner.Build(
            "4K", "HEVC", 60, "High", "Portrait", recordAudio: true, stabilize: true,
            caps, 1080, 1920);

        Assert.Equal("720p", settings.Resolution);
        Assert.Equal(720, settings.Width);
        Assert.Equal(CameraVideoCodec.H264, settings.Codec);
        Assert.Equal(30, settings.FrameRate);
        Assert.False(settings.RecordAudio);
        Assert.False(settings.Stabilize);
        Assert.Equal("Portrait", settings.Orientation);
    }

    [Fact]
    public void Build_WithoutCapabilities_KeepsPersistedValues()
    {
        var settings = CameraVideoSettingsPlanner.Build(
            "4K", "HEVC", 60, "Low", "Portrait", recordAudio: true, stabilize: true,
            null, 1920, 1080);

        Assert.Equal("4K", settings.Resolution);
        Assert.Equal(CameraVideoCodec.H264, settings.Codec); // HEVC requires an explicit capability report
        Assert.Equal(60, settings.FrameRate);
        Assert.False(settings.Stabilize); // stabilization requires an explicit capability report
        Assert.True(settings.RecordAudio);
    }

    [Fact]
    public void VideoSettings_RoundTripThroughSettingsService()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FujifyVideoSettings_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string settingsPath = Path.Combine(dir, "settings.json");
            var service = new SettingsService(settingsPath);
            service.Settings.Camera.VideoResolution = "4K";
            service.Settings.Camera.VideoCodec = "H264";
            service.Settings.Camera.VideoFrameRate = 60;
            service.Settings.Camera.VideoBitrateQuality = "Low";
            service.Settings.Camera.VideoStabilization = false;
            service.Settings.Camera.VideoOrientation = "Landscape";
            service.Save();

            var reloaded = new SettingsService(settingsPath).Settings.Camera;

            Assert.Equal("4K", reloaded.VideoResolution);
            Assert.Equal("H264", reloaded.VideoCodec);
            Assert.Equal(60, reloaded.VideoFrameRate);
            Assert.Equal("Low", reloaded.VideoBitrateQuality);
            Assert.False(reloaded.VideoStabilization);
            Assert.Equal("Landscape", reloaded.VideoOrientation);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void GalleryMimeType_ForDng_IsAdobeDng()
    {
        Assert.Equal("image/x-adobe-dng", CameraCaptureGalleryService.GetMimeType(CameraCaptureKind.Dng));
        Assert.Equal(CameraCaptureKind.Dng, CameraCaptureGalleryService.ClassifyKind("FUJI_20240101_120000_000_acros.dng"));
    }
}