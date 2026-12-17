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
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Persistence and restore coverage for the camera rendering engine and look
    /// (CameraSettings + the camera VM's start-up restore path). Every settings file
    /// lives under a per-test temp directory; nothing here touches real AppData.
    /// </summary>
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public sealed class CameraLookPersistenceTests : IDisposable
    {
        private readonly string _testDir;
        private readonly ITestOutputHelper _output;

        public CameraLookPersistenceTests(ITestOutputHelper output)
        {
            _output = output;
            _testDir = Path.Combine(Path.GetTempPath(), $"FujifyCameraLook_{Guid.NewGuid():N}");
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

        private string SettingsPath => Path.Combine(_testDir, "settings.json");

        private PhotoCameraViewModel CreateVm(SettingsService settings, StubCameraService? camera = null) => new(
            catalogService: new PhotoCatalogService(
                Path.Combine(_testDir, $"catalog-{Guid.NewGuid():N}.json"), persistToDisk: false),
            settingsService: settings,
            lutService: new OfficialLutService(Path.Combine(_testDir, "luts")),
            cameraService: camera ?? new StubCameraService());

        [Fact]
        public void CameraSettings_LookDefaultsAreSane()
        {
            var camera = new CameraSettings();

            Assert.Equal("Fujifier", camera.RenderingEngine);
            Assert.Null(camera.FotufilmStock);
            Assert.Null(camera.FotufilmDocument);
            Assert.Null(camera.SpektrafilmFilm);
            Assert.Null(camera.SpektrafilmPaper);
            Assert.Null(camera.SpektrafilmOptions);
            Assert.Equal("Provia", camera.FilmProfile);
            Assert.Null(camera.CustomLutId);
            Assert.Equal(100f, camera.LutStrength);
            Assert.Equal(100, camera.DynamicRange);
            Assert.Equal(0, camera.WbShiftR);
            Assert.Equal(0, camera.WbShiftB);
            Assert.Equal(0f, camera.Tint);
        }

        [Fact]
        public void CameraLookSettings_RoundTripThroughATempPathSettingsService()
        {
            var service = new SettingsService(SettingsPath);
            var camera = service.Settings.Camera;
            camera.RenderingEngine = "Spektrafilm";
            camera.FotufilmStock = "portra400";
            camera.FotufilmDocument = "{\"push\":1}";
            camera.SpektrafilmFilm = "kodak_portra_400";
            camera.SpektrafilmPaper = "kodak_2383";
            camera.SpektrafilmOptions = "{\"filmGamma\":1.2}";
            camera.FilmProfile = "ClassicChrome";
            camera.CustomLutId = "custom-lut-1";
            camera.LutStrength = 42.5f;
            camera.DynamicRange = 400;
            camera.WbShiftR = -3;
            camera.WbShiftB = 5;
            camera.Tint = -22.5f;
            service.Save();

            Assert.True(File.Exists(SettingsPath));
            Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(SettingsPath),
                StringComparison.OrdinalIgnoreCase);

            var reloaded = new SettingsService(SettingsPath).Settings.Camera;
            Assert.Equal("Spektrafilm", reloaded.RenderingEngine);
            Assert.Equal("portra400", reloaded.FotufilmStock);
            Assert.Equal("{\"push\":1}", reloaded.FotufilmDocument);
            Assert.Equal("kodak_portra_400", reloaded.SpektrafilmFilm);
            Assert.Equal("kodak_2383", reloaded.SpektrafilmPaper);
            Assert.Equal("{\"filmGamma\":1.2}", reloaded.SpektrafilmOptions);
            Assert.Equal("ClassicChrome", reloaded.FilmProfile);
            Assert.Equal("custom-lut-1", reloaded.CustomLutId);
            Assert.Equal(42.5f, reloaded.LutStrength);
            Assert.Equal(400, reloaded.DynamicRange);
            Assert.Equal(-3, reloaded.WbShiftR);
            Assert.Equal(5, reloaded.WbShiftB);
            Assert.Equal(-22.5f, reloaded.Tint);
        }

        [Fact]
        public void CameraSettings_NormalizeFallsBackAndClampsLookValues()
        {
            var camera = new CameraSettings
            {
                RenderingEngine = "NoSuchEngine",
                FilmProfile = "NoSuchProfile",
                CustomLutId = "   ",
                FotufilmStock = "   ",
                FotufilmDocument = "  ",
                SpektrafilmFilm = null,
                SpektrafilmPaper = "   ",
                SpektrafilmOptions = "",
                LutStrength = 150f,
                DynamicRange = 300,
                WbShiftR = 42,
                WbShiftB = -42,
                Tint = 250f
            };
            camera.Normalize();

            Assert.Equal("Fujifier", camera.RenderingEngine);
            Assert.Equal("Provia", camera.FilmProfile);
            Assert.Null(camera.CustomLutId);
            Assert.Null(camera.FotufilmStock);
            Assert.Null(camera.FotufilmDocument);
            Assert.Null(camera.SpektrafilmFilm);
            Assert.Null(camera.SpektrafilmPaper);
            Assert.Null(camera.SpektrafilmOptions);
            Assert.Equal(100f, camera.LutStrength);
            Assert.Equal(100, camera.DynamicRange);
            Assert.Equal(9, camera.WbShiftR);
            Assert.Equal(-9, camera.WbShiftB);
            Assert.Equal(100f, camera.Tint);

            camera.RenderingEngine = " spektrafilm ";
            camera.FilmProfile = " classicchrome ";
            camera.LutStrength = -50f;
            camera.DynamicRange = 200;
            camera.WbShiftR = -42;
            camera.WbShiftB = 42;
            camera.Tint = -250f;
            camera.Normalize();

            Assert.Equal("Spektrafilm", camera.RenderingEngine);
            Assert.Equal("ClassicChrome", camera.FilmProfile);
            Assert.Equal(0f, camera.LutStrength);
            Assert.Equal(200, camera.DynamicRange);
            Assert.Equal(-9, camera.WbShiftR);
            Assert.Equal(9, camera.WbShiftB);
            Assert.Equal(-100f, camera.Tint);

            camera.LutStrength = float.NaN;
            camera.Tint = float.PositiveInfinity;
            camera.Normalize();
            Assert.Equal(100f, camera.LutStrength);
            Assert.Equal(0f, camera.Tint);
        }

        [Theory]
        [InlineData("Fujifier", RenderingEngine.Fujifier)]
        [InlineData("Fotufilm", RenderingEngine.Fotufilm)]
        [InlineData("Spektrafilm", RenderingEngine.Spektrafilm)]
        public async Task CameraStart_RestoresEachPersistedEngine(string engineName, RenderingEngine expected)
        {
            var settings = new SettingsService(SettingsPath);
            settings.Settings.Camera.RenderingEngine = engineName;
            settings.Save();

            using var vm = CreateVm(new SettingsService(SettingsPath));
            await vm.StartCameraSessionAsync();
            try
            {
                Assert.Equal(expected, vm.RenderingEngine);
                Assert.Equal(expected == RenderingEngine.Fujifier, vm.IsFujifierEngine);
                Assert.Equal(expected == RenderingEngine.Fotufilm, vm.IsFotufilmEngine);
                Assert.Equal(expected == RenderingEngine.Spektrafilm, vm.IsSpektrafilmEngine);

                if (expected == RenderingEngine.Fujifier)
                {
                    Assert.Equal(vm.FilmOptions.Count, vm.RailOptions.Count);
                    Assert.All(vm.RailOptions, option => Assert.False(option.IsFotufilmStock));
                }
                else if (expected == RenderingEngine.Spektrafilm)
                {
                    Assert.Equal(20, vm.RailOptions.Count);
                    Assert.All(vm.RailOptions, option => Assert.True(option.IsSpektrafilmFilm));
                }
                else if (FotufilmNative.IsAvailable)
                {
                    Assert.Equal(47, vm.RailOptions.Count);
                    Assert.All(vm.RailOptions, option => Assert.True(option.IsFotufilmStock));
                }
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task CameraStart_RestoresThePersistedFujifierLook()
        {
            var settings = new SettingsService(SettingsPath);
            var camera = settings.Settings.Camera;
            camera.RenderingEngine = "Fujifier";
            camera.FilmProfile = "ClassicChrome";
            camera.LutStrength = 42.5f;
            camera.DynamicRange = 200;
            camera.WbShiftR = -4;
            camera.WbShiftB = 6;
            camera.Tint = 12.5f;
            settings.Save();

            using var vm = CreateVm(new SettingsService(SettingsPath));
            await vm.StartCameraSessionAsync();
            try
            {
                Assert.True(vm.IsFujifierEngine);
                Assert.Equal(FilmProfileId.ClassicChrome, vm.FilmProfile);
                Assert.Equal(42.5f, vm.LutStrength, 2);
                Assert.Equal(200, vm.DynamicRange);
                Assert.Equal(-4, vm.WbShiftRed);
                Assert.Equal(6, vm.WbShiftBlue);
                Assert.Equal(12.5f, vm.Tint, 2);
                Assert.Contains(vm.RailOptions, option =>
                    option.IsSelected && option.Id == FilmProfileId.ClassicChrome);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task CameraStart_RestoresFotufilmStockAndSpektrafilmFilmPaper()
        {
            var settings = new SettingsService(SettingsPath);
            var camera = settings.Settings.Camera;
            camera.RenderingEngine = "Fotufilm";
            camera.FotufilmStock = "portra400";
            camera.FotufilmDocument = "{\"push\":1}";
            camera.SpektrafilmFilm = "kodak_portra_400";
            camera.SpektrafilmPaper = "kodak_2383";
            camera.SpektrafilmOptions = "{\"filmGamma\":1.2}";
            settings.Save();

            using var vm = CreateVm(new SettingsService(SettingsPath));
            await vm.StartCameraSessionAsync();
            try
            {
                Assert.True(vm.IsFotufilmEngine);
                if (FotufilmNative.IsAvailable)
                {
                    Assert.Equal("portra400", vm.FotufilmStock);
                    Assert.Equal("{\"push\":1}", vm.FotufilmDocument);
                }
                else
                {
                    // With the optional native runtime absent the documented restore
                    // fallback drops the stock and its document (H1-002). Keep the
                    // native-dependent assertions gated; the settings round-trip is
                    // covered ungated by CameraLookSettings_RoundTripThroughATempPathSettingsService.
                    Assert.Null(vm.FotufilmStock);
                    Assert.Null(vm.FotufilmDocument);
                }
                Assert.Equal("kodak_portra_400", vm.SelectedSpektrafilmFilm);
                Assert.Equal("kodak_2383", vm.SelectedSpektrafilmPaper);
                Assert.Equal("{\"filmGamma\":1.2}", vm.SpektrafilmOptionsJson);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task CameraStart_FallsBackFromInvalidPersistedLookValues()
        {
            var settings = new SettingsService(SettingsPath);
            var camera = settings.Settings.Camera;
            camera.RenderingEngine = "NotAnEngine";
            camera.FotufilmStock = "not_a_stock";
            camera.FotufilmDocument = "{\"stale\":true}";
            camera.SpektrafilmFilm = "not_a_film";
            camera.SpektrafilmPaper = "not_a_paper";
            camera.SpektrafilmOptions = "{\"stale\":true}";
            camera.FilmProfile = "NotAFilm";
            camera.LutStrength = 500f;
            camera.DynamicRange = 999;
            camera.WbShiftR = 100;
            camera.WbShiftB = -100;
            camera.Tint = 500f;
            settings.Save();

            using var vm = CreateVm(new SettingsService(SettingsPath));
            await vm.StartCameraSessionAsync();
            try
            {
                Assert.True(vm.IsFujifierEngine);
                Assert.Null(vm.FotufilmStock);
                Assert.Null(vm.FotufilmDocument);
                Assert.Null(vm.SelectedSpektrafilmFilm);
                Assert.Null(vm.SelectedSpektrafilmPaper);
                Assert.Null(vm.SpektrafilmOptionsJson);
                Assert.Equal(FilmProfileId.Provia, vm.FilmProfile);
                Assert.Equal(100f, vm.LutStrength, 2);
                Assert.Equal(100, vm.DynamicRange);
                Assert.Equal(9, vm.WbShiftRed);
                Assert.Equal(-9, vm.WbShiftBlue);
                Assert.Equal(100f, vm.Tint, 2);

                var persisted = new SettingsService(SettingsPath).Settings.Camera;
                Assert.Equal("Fujifier", persisted.RenderingEngine);
                Assert.Null(persisted.FotufilmStock);
                Assert.Null(persisted.SpektrafilmFilm);
                Assert.Equal("Provia", persisted.FilmProfile);
                Assert.Equal(100f, persisted.LutStrength);
                Assert.Equal(100, persisted.DynamicRange);
                Assert.Equal(9, persisted.WbShiftR);
                Assert.Equal(-9, persisted.WbShiftB);
                Assert.Equal(100f, persisted.Tint);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task RenderingEngine_SurvivesSecondViewModelWithTheSameSettingsService()
        {
            var settings = new SettingsService(SettingsPath);
            using (var first = CreateVm(settings))
            {
                first.SelectRenderingEngine(RenderingEngine.Spektrafilm);
                first.SelectSpektrafilmFilm("kodak_portra_400");
                first.SelectSpektrafilmPaper("kodak_2383");
                settings.FlushPendingSave();
                Assert.Equal("Spektrafilm", new SettingsService(SettingsPath).Settings.Camera.RenderingEngine);
            }

            var secondSettings = new SettingsService(SettingsPath);
            using var second = CreateVm(secondSettings);
            await second.StartCameraSessionAsync();
            try
            {
                Assert.Equal(RenderingEngine.Spektrafilm, second.RenderingEngine);
                Assert.Equal("kodak_portra_400", second.SelectedSpektrafilmFilm);
                Assert.Equal("kodak_2383", second.SelectedSpektrafilmPaper);

                second.SelectRenderingEngine(RenderingEngine.Fotufilm);
                second.SelectFotufilmStock("portra400");
                secondSettings.FlushPendingSave();
                Assert.Equal("Fotufilm", new SettingsService(SettingsPath).Settings.Camera.RenderingEngine);
            }
            finally
            {
                await second.StopCameraSessionAsync();
            }

            using var third = CreateVm(new SettingsService(SettingsPath));
            await third.StartCameraSessionAsync();
            try
            {
                Assert.Equal(RenderingEngine.Fotufilm, third.RenderingEngine);
                if (FotufilmNative.IsAvailable)
                {
                    Assert.Equal("portra400", third.FotufilmStock);
                }
            }
            finally
            {
                await third.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task FujifierLookEditsAndRecipeReset_PersistThroughCameraSettings()
        {
            var settings = new SettingsService(SettingsPath);
            using var vm = CreateVm(settings);
            await vm.StartCameraSessionAsync();
            try
            {
                vm.SelectFilmProfile(FilmProfileId.Acros);
                vm.LutStrength = 55f;
                vm.DynamicRange = 400;
                vm.WbShiftRed = 3;
                vm.WbShiftBlue = -2;
                vm.Tint = 14f;
                settings.FlushPendingSave();

                var reloaded = new SettingsService(SettingsPath).Settings.Camera;
                Assert.Equal("Acros", reloaded.FilmProfile);
                Assert.Equal(55f, reloaded.LutStrength, 2);
                Assert.Equal(400, reloaded.DynamicRange);
                Assert.Equal(3, reloaded.WbShiftR);
                Assert.Equal(-2, reloaded.WbShiftB);
                Assert.Equal(14f, reloaded.Tint, 2);

                vm.ResetRecipeCommand.Execute(null);
                settings.FlushPendingSave();
                var afterReset = new SettingsService(SettingsPath).Settings.Camera;
                Assert.Equal("Acros", afterReset.FilmProfile);
                Assert.Equal(100f, afterReset.LutStrength, 2);
                Assert.Equal(100, afterReset.DynamicRange);
                Assert.Equal(0, afterReset.WbShiftR);
                Assert.Equal(0, afterReset.WbShiftB);
                Assert.Equal(0f, afterReset.Tint, 2);
                Assert.Equal("Fujifier", afterReset.RenderingEngine);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task AutoWhiteBalance_DoesNotOverwriteTheSavedKelvin()
        {
            var settings = new SettingsService(SettingsPath);
            var camera = settings.Settings.Camera;
            camera.WhiteBalanceAuto = true;
            camera.WhiteBalanceKelvin = 7000f;
            settings.Save();

            var stub = new StubCameraService();
            using var vm = CreateVm(settings, stub);
            await vm.StartCameraSessionAsync();
            try
            {
                Assert.True(vm.IsAutoWhiteBalance);

                // Changing the look under Auto WB must not persist the recipe's
                // kelvin over the user's saved manual value.
                vm.Tint = 10f;
                settings.FlushPendingSave();

                Assert.Equal(7000f, new SettingsService(SettingsPath).Settings.Camera.WhiteBalanceKelvin, 0);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task ManualWhiteBalanceKelvin_PushesToCameraAndPersists()
        {
            var settings = new SettingsService(SettingsPath);
            var camera = new StubCameraService();
            using var vm = CreateVm(settings, camera);
            await vm.StartCameraSessionAsync();
            try
            {
                vm.IsAutoWhiteBalance = false;
                vm.TemperatureKelvin = 7000f;
                settings.FlushPendingSave();

                Assert.Equal(7000f, camera.LastAppliedWhiteBalanceKelvin ?? 0f, 0);
                Assert.Equal(7000f, new SettingsService(SettingsPath).Settings.Camera.WhiteBalanceKelvin, 0);

                // Reset must put the recipe's WB back into the hardware settings as well.
                vm.ResetRecipeCommand.Execute(null);
                settings.FlushPendingSave();
                Assert.Equal(5500f, camera.LastAppliedWhiteBalanceKelvin ?? 0f, 0);
                Assert.Equal(5500f, new SettingsService(SettingsPath).Settings.Camera.WhiteBalanceKelvin, 0);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public async Task CameraStart_RestoresManualWhiteBalanceKelvinWithoutLosingTheSavedLook()
        {
            var settings = new SettingsService(SettingsPath);
            var camera = settings.Settings.Camera;
            camera.WhiteBalanceAuto = false;
            camera.WhiteBalanceKelvin = 7000f;
            camera.FilmProfile = "ClassicChrome";
            camera.LutStrength = 42.5f;
            camera.DynamicRange = 200;
            camera.WbShiftR = -4;
            camera.WbShiftB = 6;
            camera.Tint = 12.5f;
            settings.Save();

            var stub = new StubCameraService();
            using var vm = CreateVm(new SettingsService(SettingsPath), stub);
            await vm.StartCameraSessionAsync();
            try
            {
                Assert.False(vm.IsAutoWhiteBalance);
                Assert.Equal(7000f, vm.TemperatureKelvin, 0);
                Assert.Equal(7000f, stub.LastAppliedWhiteBalanceKelvin ?? 0f, 0);
                Assert.Equal(FilmProfileId.ClassicChrome, vm.FilmProfile);
                Assert.Equal(42.5f, vm.LutStrength, 2);
                Assert.Equal(200, vm.DynamicRange);
                Assert.Equal(-4, vm.WbShiftRed);
                Assert.Equal(6, vm.WbShiftBlue);
                Assert.Equal(12.5f, vm.Tint, 2);
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }
        }

        [Fact]
        public void SpektrafilmTuningEdit_PersistsTheOptionsDocument()
        {
            var settings = new SettingsService(SettingsPath);
            using var vm = CreateVm(settings);
            vm.SelectRenderingEngine(RenderingEngine.Spektrafilm);
            vm.SelectSpektrafilmFilm("kodak_portra_400");

            SpektrafilmControlItem item = vm.SpektrafilmControlGroups
                .SelectMany(group => group.Items)
                .First(control => control.IsDiscrete && control.Options.Count > 1);
            SpektrafilmControlOption option = item.Options.First(candidate => !candidate.IsSelected);
            option.SelectCommand.Execute(null);
            settings.FlushPendingSave();

            Assert.NotNull(vm.SpektrafilmOptionsJson);
            var reloaded = new SettingsService(SettingsPath).Settings.Camera;
            Assert.Equal("Spektrafilm", reloaded.RenderingEngine);
            Assert.Equal("kodak_portra_400", reloaded.SpektrafilmFilm);
            Assert.Equal(vm.SpektrafilmOptionsJson, reloaded.SpektrafilmOptions);
        }

        [Fact]
        public async Task StopCameraSession_FlushesADebouncedLookSave()
        {
            var settings = new SettingsService(SettingsPath);
            Action? scheduled = null;
            var handle = new FakeScheduledSave();
            settings.SaveScheduler = (_, action) =>
            {
                scheduled = action;
                return handle;
            };

            using var vm = CreateVm(settings);
            await vm.StartCameraSessionAsync();
            try
            {
                vm.LutStrength = 66f;

                // Held by the fake scheduler: nothing was written yet.
                Assert.NotNull(scheduled);
                Assert.False(File.Exists(SettingsPath));
            }
            finally
            {
                await vm.StopCameraSessionAsync();
            }

            Assert.True(handle.IsDisposed);
            Assert.Equal(66f, new SettingsService(SettingsPath).Settings.Camera.LutStrength, 2);
        }

        private sealed class FakeScheduledSave : IDisposable
        {
            public bool IsDisposed { get; private set; }

            public void Dispose() => IsDisposed = true;
        }

        [Fact]
        public async Task FotufilmTuningEdit_PersistsAndRestoresTheStockDocument()
        {
            if (!TestRequirements.Native(_output, "Fotufilm", FotufilmNative.IsAvailable, FotufilmNative.LoadError)) return;

            var settings = new SettingsService(SettingsPath);
            using (var vm = CreateVm(settings))
            {
                vm.SelectRenderingEngine(RenderingEngine.Fotufilm);
                vm.SelectFotufilmStock("portra400");
                await vm.FotufilmControlsLoadTask.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.True(vm.HasFotufilmControls, "the Fotufilm control panel did not load");

                FotufilmControlItem push = vm.FotufilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(item => item.Field == "push");
                push.Options[1].SelectCommand.Execute(null);
                settings.FlushPendingSave();
                Assert.NotNull(vm.FotufilmDocument);

                var reloaded = new SettingsService(SettingsPath).Settings.Camera;
                Assert.Equal("Fotufilm", reloaded.RenderingEngine);
                Assert.Equal("portra400", reloaded.FotufilmStock);
                Assert.Equal(vm.FotufilmDocument, reloaded.FotufilmDocument);
            }

            using var restored = CreateVm(new SettingsService(SettingsPath));
            await restored.StartCameraSessionAsync();
            try
            {
                Assert.True(restored.IsFotufilmEngine);
                Assert.Equal("portra400", restored.FotufilmStock);
                Assert.NotNull(restored.FotufilmDocument);
                await restored.FotufilmControlsLoadTask.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.True(restored.HasFotufilmControls, "the restored Fotufilm control panel did not load");
            }
            finally
            {
                await restored.StopCameraSessionAsync();
            }
        }

        private sealed class StubCameraService : IMobileCameraService
        {
            public float? LastAppliedWhiteBalanceKelvin { get; private set; }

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
                LastAppliedWhiteBalanceKelvin = settings.WhiteBalanceKelvin;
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
