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
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Three-way flash mode coverage: enum/string normalization, legacy bool migration,
    /// persistence, the VM command path and the shared request policy used by both camera heads.
    /// Every settings file lives under a per-test temp directory.
    /// </summary>
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public sealed class CameraFlashModeTests : IDisposable
    {
        private readonly string _testDir;

        public CameraFlashModeTests()
        {
            _testDir = Path.Combine(Path.GetTempPath(), $"FujifyCameraFlash_{Guid.NewGuid():N}");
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

        private string SettingsPath(string name = "settings.json") => Path.Combine(_testDir, name);

        private PhotoCameraViewModel CreateVm(SettingsService settings, RecordingCameraService camera) => new(
            catalogService: new PhotoCatalogService(
                Path.Combine(_testDir, $"catalog-{Guid.NewGuid():N}.json"), persistToDisk: false),
            settingsService: settings,
            lutService: new OfficialLutService(Path.Combine(_testDir, "luts")),
            cameraService: camera);

        [Fact]
        public void CameraFlashMode_EnumAndStringRoundTrip()
        {
            Assert.Equal(new[] { "Off", "Auto", "On" }, CameraSettings.FlashModes);
            Assert.Equal(3, Enum.GetValues<CameraFlashMode>().Length);

            foreach (CameraFlashMode mode in Enum.GetValues<CameraFlashMode>())
            {
                string text = mode.ToString();
                Assert.Equal(text, CameraSettings.NormalizeFlashMode(text));
                Assert.Equal(text, CameraSettings.NormalizeFlashMode(text.ToLowerInvariant()));
                Assert.Equal(text, CameraSettings.NormalizeFlashMode("  " + text.ToUpperInvariant() + " "));
                Assert.True(Enum.TryParse<CameraFlashMode>(CameraSettings.NormalizeFlashMode(text), true, out var parsed));
                Assert.Equal(mode, parsed);
            }
        }

        [Fact]
        public void CameraSettings_FlashModeDefaultsOff_AndInvalidNormalizesOff()
        {
            Assert.Equal("Off", new CameraSettings().FlashMode);
            Assert.Equal("Off", new AppSettings().Camera.FlashMode);
            Assert.Equal("Off", CameraSettings.NormalizeFlashMode(null));
            Assert.Equal("Off", CameraSettings.NormalizeFlashMode(""));
            Assert.Equal("Off", CameraSettings.NormalizeFlashMode("burst"));

            var camera = new CameraSettings { FlashMode = "burst" };
            camera.Normalize();
            Assert.Equal("Off", camera.FlashMode);
        }

        [Fact]
        public void FlashMode_RoundTripsThroughTempPathSettingsService()
        {
            string path = SettingsPath("roundtrip.json");
            var service = new SettingsService(path);
            service.Settings.Camera.FlashMode = "On";
            service.Save();

            Assert.Equal("On", new SettingsService(path).Settings.Camera.FlashMode);
        }

        [Fact]
        public void LegacyFlashBoolTrueWithoutFlashMode_LoadsAsOn()
        {
            string path = SettingsPath("legacy-true.json");
            File.WriteAllText(path,
                "{ \"Camera\": { \"Flash\": true, \"BurstFrameCount\": 3, \"GridMode\": \"Crosshair\" } }");

            var camera = new SettingsService(path).Settings.Camera;
            Assert.Equal("On", camera.FlashMode);
            Assert.True(camera.Flash);
            Assert.Equal(3, camera.BurstFrameCount);
            Assert.Equal("Crosshair", camera.GridMode);
        }

        [Fact]
        public void LegacyFlashBoolFalseWithoutFlashMode_LoadsAsOff()
        {
            string path = SettingsPath("legacy-false.json");
            File.WriteAllText(path, "{ \"Camera\": { \"Flash\": false } }");

            var camera = new SettingsService(path).Settings.Camera;
            Assert.Equal("Off", camera.FlashMode);
            Assert.False(camera.Flash);
        }

        [Fact]
        public void ExplicitFlashMode_WinsOverLegacyFlashBool()
        {
            string offPath = SettingsPath("explicit-off.json");
            File.WriteAllText(offPath, "{ \"Camera\": { \"Flash\": true, \"FlashMode\": \"Off\" } }");
            Assert.Equal("Off", new SettingsService(offPath).Settings.Camera.FlashMode);

            string autoPath = SettingsPath("explicit-auto.json");
            File.WriteAllText(autoPath, "{ \"Camera\": { \"Flash\": true, \"FlashMode\": \"Auto\" } }");
            Assert.Equal("Auto", new SettingsService(autoPath).Settings.Camera.FlashMode);

            string invalidPath = SettingsPath("explicit-invalid.json");
            File.WriteAllText(invalidPath, "{ \"Camera\": { \"Flash\": true, \"FlashMode\": \"Bogus\" } }");
            var invalid = new SettingsService(invalidPath).Settings.Camera;
            invalid.Normalize();
            Assert.Equal("Off", invalid.FlashMode);
        }

        [Fact]
        public void FlashPolicy_ResolvesPreviewStillBurstAndManualExposure()
        {
            foreach (CameraFlashRequestKind kind in new[]
                     {
                         CameraFlashRequestKind.Preview, CameraFlashRequestKind.StillCapture
                     })
            {
                Assert.Equal(CameraFlashMode.Off,
                    CameraFlashPolicy.ResolveRequestMode(kind, CameraFlashMode.Off, true, true));
                Assert.Equal(CameraFlashMode.Auto,
                    CameraFlashPolicy.ResolveRequestMode(kind, CameraFlashMode.Auto, true, true));
                Assert.Equal(CameraFlashMode.On,
                    CameraFlashPolicy.ResolveRequestMode(kind, CameraFlashMode.On, true, true));

                // Manual exposure or a missing flash unit never gets a flash mode.
                Assert.Equal(CameraFlashMode.Off,
                    CameraFlashPolicy.ResolveRequestMode(kind, CameraFlashMode.On, autoExposureActive: false, supportsFlash: true));
                Assert.Equal(CameraFlashMode.Off,
                    CameraFlashPolicy.ResolveRequestMode(kind, CameraFlashMode.On, autoExposureActive: true, supportsFlash: false));
            }

            // Bursts cannot fire per frame.
            foreach (CameraFlashRequestKind kind in new[]
                     {
                         CameraFlashRequestKind.RawBurst, CameraFlashRequestKind.JpegBurst
                     })
            {
                Assert.Equal(CameraFlashMode.Off,
                    CameraFlashPolicy.ResolveRequestMode(kind, CameraFlashMode.On, true, true));
                Assert.Equal(CameraFlashMode.Off,
                    CameraFlashPolicy.ResolveRequestMode(kind, CameraFlashMode.Auto, true, true));
            }

            Assert.False(CameraFlashPolicy.RequiresPrecapture(CameraFlashRequestKind.Preview, CameraFlashMode.On));
            Assert.False(CameraFlashPolicy.RequiresPrecapture(CameraFlashRequestKind.Preview, CameraFlashMode.Auto));
            Assert.False(CameraFlashPolicy.RequiresPrecapture(CameraFlashRequestKind.StillCapture, CameraFlashMode.Off));
            Assert.True(CameraFlashPolicy.RequiresPrecapture(CameraFlashRequestKind.StillCapture, CameraFlashMode.Auto));
            Assert.True(CameraFlashPolicy.RequiresPrecapture(CameraFlashRequestKind.StillCapture, CameraFlashMode.On));
            Assert.False(CameraFlashPolicy.RequiresPrecapture(CameraFlashRequestKind.RawBurst, CameraFlashMode.On));
            Assert.False(CameraFlashPolicy.RequiresPrecapture(CameraFlashRequestKind.JpegBurst, CameraFlashMode.Auto));
        }

        [Fact]
        public async Task PhotoCameraViewModel_SetFlashModeCommand_SwitchesNotifiesPersistsAndPushesEachMode()
        {
            string path = SettingsPath("vm.json");
            var settings = new SettingsService(path);
            var camera = new RecordingCameraService();
            using var vm = CreateVm(settings, camera);

            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            await vm.StartCameraSessionAsync();
            try
            {
                Assert.Equal(CameraFlashMode.Off, vm.FlashMode);
                Assert.True(vm.IsFlashOff);
                Assert.False(vm.IsFlashAuto);
                Assert.False(vm.IsFlashOn);

                changed.Clear();
                vm.SetFlashModeCommand.Execute("Auto");
                Assert.Equal(CameraFlashMode.Auto, vm.FlashMode);
                Assert.True(vm.IsFlashAuto);
                Assert.Contains(nameof(PhotoCameraViewModel.FlashMode), changed);
                Assert.Contains(nameof(PhotoCameraViewModel.IsFlashOff), changed);
                Assert.Contains(nameof(PhotoCameraViewModel.IsFlashAuto), changed);
                Assert.Contains(nameof(PhotoCameraViewModel.IsFlashOn), changed);
                Assert.Equal(CameraFlashMode.Auto, camera.LastAppliedFlashMode);
                Assert.Equal("Auto", settings.Settings.Camera.FlashMode);
                Assert.False(settings.Settings.Camera.Flash);
                Assert.Equal("Auto", new SettingsService(path).Settings.Camera.FlashMode);

                vm.SetFlashModeCommand.Execute("On");
                Assert.Equal(CameraFlashMode.On, vm.FlashMode);
                Assert.True(vm.IsFlashOn);
                Assert.Equal(CameraFlashMode.On, camera.LastAppliedFlashMode);
                Assert.Equal("On", settings.Settings.Camera.FlashMode);
                Assert.True(settings.Settings.Camera.Flash);
                Assert.Equal("On", new SettingsService(path).Settings.Camera.FlashMode);

                changed.Clear();
                vm.FlashMode = CameraFlashMode.Off;
                Assert.Equal(CameraFlashMode.Off, vm.FlashMode);
                Assert.True(vm.IsFlashOff);
                Assert.Contains(nameof(PhotoCameraViewModel.FlashMode), changed);
                Assert.Equal(CameraFlashMode.Off, camera.LastAppliedFlashMode);
                Assert.Equal("Off", settings.Settings.Camera.FlashMode);
                Assert.False(settings.Settings.Camera.Flash);
                Assert.Equal("Off", new SettingsService(path).Settings.Camera.FlashMode);

                // An unknown command parameter leaves the current mode untouched.
                int before = camera.ApplySettingsCount;
                vm.SetFlashModeCommand.Execute("Sideways");
                Assert.Equal(CameraFlashMode.Off, vm.FlashMode);
                Assert.Equal(before, camera.ApplySettingsCount);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task PhotoCameraViewModel_Start_RestoresPersistedFlashMode()
        {
            string path = SettingsPath("restore.json");
            var saved = new SettingsService(path);
            saved.Settings.Camera.FlashMode = "Auto";
            saved.Save();

            var camera = new RecordingCameraService();
            using var vm = CreateVm(new SettingsService(path), camera);
            await vm.StartCameraSessionAsync();
            try
            {
                Assert.Equal(CameraFlashMode.Auto, vm.FlashMode);
                Assert.True(vm.IsFlashAuto);
                Assert.Equal(CameraFlashMode.Auto, camera.LastAppliedFlashMode);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task PhotoCameraViewModel_Start_RestoresLegacyFlashTrueAsOn()
        {
            string path = SettingsPath("restore-legacy.json");
            File.WriteAllText(path, "{ \"Camera\": { \"Flash\": true } }");
            Assert.Equal("On", new SettingsService(path).Settings.Camera.FlashMode);

            var camera = new RecordingCameraService();
            using var vm = CreateVm(new SettingsService(path), camera);
            await vm.StartCameraSessionAsync();
            try
            {
                Assert.Equal(CameraFlashMode.On, vm.FlashMode);
                Assert.Equal(CameraFlashMode.On, camera.LastAppliedFlashMode);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public void FlashTile_UsesThreeWaySelector_WithNoLegacyOnOffFlag()
        {
            string viewPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "Fujify", "Views", "PhotoCameraView.axaml"));
            Assert.True(File.Exists(viewPath), $"camera view markup not found at {viewPath}");
            string text = File.ReadAllText(viewPath);
            Assert.DoesNotContain("FlashEnabled", text);
            Assert.DoesNotContain("ToggleFlashCommand", text);

            XDocument doc = XDocument.Load(viewPath);
            var buttons = doc.Descendants()
                .Where(e => e.Name.LocalName == "Button" &&
                            ((string?)e.Attribute("Command") ?? "").Contains("SetFlashModeCommand", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(3, buttons.Count);
            Assert.Equal(new[] { "Auto", "On", "Off" },
                buttons.Select(b => (string?)b.Attribute("CommandParameter")).ToArray());
            Assert.Equal(new[] { "{Binding IsFlashAuto}", "{Binding IsFlashOn}", "{Binding IsFlashOff}" },
                buttons.Select(b => (string?)b.Attribute("Classes.active") ?? "").ToArray());
            Assert.All(buttons, b => Assert.Equal("cam-pill", (string?)b.Attribute("Classes")));

            // The three buttons share one options tile.
            var tiles = buttons.Select(b => b.Ancestors().First(e =>
                    e.Name.LocalName == "Border" &&
                    ((string?)e.Attribute("Classes") ?? "").Contains("opt-tile", StringComparison.Ordinal)))
                .Distinct()
                .ToList();
            Assert.Single(tiles);
        }

        [Fact]
        public void FlashLabels_ExistInAllTwelveLocalizationTables()
        {
            string[] keys = { "CamOptionsFlashAuto", "CamOptionsFlashOn", "CamOptionsFlashOff" };
            string[] languages = LocalizationManager.AvailableLanguages.Select(l => l.Code).ToArray();
            Assert.Equal(12, languages.Length);
            try
            {
                foreach (string lang in languages)
                {
                    LocalizationManager.Instance.SetLanguage(lang);
                    foreach (string key in keys)
                    {
                        string fallback = "___MISSING___";
                        string value = LocalizationManager.Instance.Get(key, fallback);
                        Assert.False(string.IsNullOrWhiteSpace(value) || value == fallback,
                            $"Key '{key}' is missing for '{lang}'");
                    }
                }
            }
            finally
            {
                LocalizationManager.Instance.SetLanguage("en");
            }
        }

        private sealed class RecordingCameraService : IMobileCameraService
        {
            public CameraFlashMode? LastAppliedFlashMode { get; private set; }
            public int ApplySettingsCount { get; private set; }

            public event Action<byte[], int, int>? PreviewFrameReceived { add { } remove { } }
            public event Action<MobileCameraCapabilities>? CapabilitiesChanged { add { } remove { } }
            public event Action<double>? LevelAngleChanged { add { } remove { } }
            public event Action<string>? SessionLost { add { } remove { } }

            public void SetViewfinderHost(ICameraViewfinderHost? host) { }
            public void UpdatePreviewShader(float[] rgbCube17, OpticalShaderParams optical) { }

            public Task<MobileCameraCapabilities> StartAsync(
                string? preferredLensId = null, CancellationToken ct = default) =>
                Task.FromResult(Capabilities());

            public Task StopAsync() => Task.CompletedTask;

            public Task<MobileCameraCapabilities> SwitchLensAsync(
                string lensId, CancellationToken ct = default) => Task.FromResult(Capabilities());

            public void ApplySettings(MobileCameraSettings settings)
            {
                LastAppliedFlashMode = settings.FlashMode;
                ApplySettingsCount++;
            }

            public Task<CameraCaptureResult> CapturePhotoAsync(
                bool captureRaw, CancellationToken ct = default) =>
                Task.FromResult(new CameraCaptureResult(false, ErrorMessage: "stub"));

            public Task<IReadOnlyList<CameraRawFrame>> CaptureRawBurstAsync(
                int frameCount, CancellationToken ct = default) =>
                Task.FromResult<IReadOnlyList<CameraRawFrame>>(Array.Empty<CameraRawFrame>());

            public Task<bool> StartVideoRecordingAsync(
                string outputPath, bool recordAudio, CancellationToken ct = default) =>
                Task.FromResult(false);

            public Task<string?> StopVideoRecordingAsync(CancellationToken ct = default) =>
                Task.FromResult<string?>(null);

            public void Dispose() { }

            private static MobileCameraCapabilities Capabilities() => new()
            {
                IsAvailable = true,
                SupportsManualIso = true,
                MinIso = 50,
                MaxIso = 3200,
                SupportsManualShutter = true,
                MinShutterSeconds = 1.0 / 4000.0,
                MaxShutterSeconds = 0.5,
                SupportsRawCapture = true,
                SupportsFlash = true,
                Lenses = new[] { new CameraLensOption("0", "1x Wide", false, 24f, 1.8f, false, 1f) },
                ActiveLensId = "0",
                MinZoomRatio = 1f,
                MaxZoomRatio = 6f,
                CurrentZoomRatio = 1f,
                PreviewWidth = 1080,
                PreviewHeight = 1440
            };
        }
    }
}
