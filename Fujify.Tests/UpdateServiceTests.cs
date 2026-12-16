using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Common;
using Fujify.Models;
using Fujify.Services;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class UpdateServiceTests
    {
        private class MockSettingsService : ISettingsService
        {
            public AppSettings Settings { get; } = new();
            public void Save() { }
            public void Load() { }
        }

        private sealed class ThrowingHandler : HttpMessageHandler
        {
            private readonly Exception _exception;

            public ThrowingHandler(Exception exception) => _exception = exception;

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return Task.FromException<HttpResponseMessage>(
                        new OperationCanceledException(cancellationToken));
                }
                return Task.FromException<HttpResponseMessage>(_exception);
            }
        }

        [Fact]
        public async Task CheckForUpdateAsync_Cancelled_PropagatesOperationCanceledException()
        {
            using var client = new HttpClient(new ThrowingHandler(new OperationCanceledException()));
            var service = new UpdateService(new MockSettingsService(), client);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => service.CheckForUpdateAsync(force: true));
        }

        [Fact]
        public async Task CheckForUpdateAsync_NetworkFailure_ReturnsFailureResult()
        {
            using var client = new HttpClient(new ThrowingHandler(new HttpRequestException("offline")));
            var service = new UpdateService(new MockSettingsService(), client);

            var result = await service.CheckForUpdateAsync(force: true);

            Assert.False(result.Success);
            Assert.False(result.IsUpdateAvailable);
            Assert.Contains("Could not retrieve latest release information", result.ErrorMessage);
        }

        [Theory]
        [InlineData("v2.1.0", 2, 1, 0)]
        [InlineData("2.1.0", 2, 1, 0)]
        [InlineData("V2.1.0", 2, 1, 0)]
        [InlineData("v1.1", 1, 1, 0)]
        [InlineData("1.1", 1, 1, 0)]
        [InlineData("3", 3, 0, 0)]
        [InlineData("v2.2.0-beta", 2, 2, 0)]
        [InlineData("v2.2.0-preview.1+commit123", 2, 2, 0)]
        [InlineData("v2.2.0+build456", 2, 2, 0)]
        [InlineData("  v2.5.1  ", 2, 5, 1)]
        [InlineData("v2.1.0.4", 2, 1, 0)]
        public void ParseVersion_ValidSemVerStrings_ParsesCorrectly(string input, int expectedMajor, int expectedMinor, int expectedBuild)
        {
            var version = UpdateService.ParseVersion(input);

            Assert.NotNull(version);
            Assert.Equal(expectedMajor, version.Major);
            Assert.Equal(expectedMinor, version.Minor);
            Assert.Equal(expectedBuild, version.Build);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("not-a-version")]
        [InlineData("vABC")]
        [InlineData("release")]
        public void ParseVersion_InvalidOrEmptyStrings_ReturnsNull(string? input)
        {
            var version = UpdateService.ParseVersion(input);
            Assert.Null(version);
        }

        [Fact]
        public void VersionComparison_DeterminesNewerVersionAccurately()
        {
            var currentVersion = new Version(2, 1, 0);

            var olderRelease = UpdateService.ParseVersion("v1.1.0");
            var sameRelease = UpdateService.ParseVersion("v2.1.0");
            var newerPatch = UpdateService.ParseVersion("v2.1.1");
            var newerMinor = UpdateService.ParseVersion("v2.2.0");
            var newerMajor = UpdateService.ParseVersion("v3.0.0");

            Assert.False(olderRelease > currentVersion, "1.1.0 should not be newer than 2.1.0");
            Assert.False(sameRelease > currentVersion, "2.1.0 should not be newer than 2.1.0");
            Assert.True(newerPatch > currentVersion, "2.1.1 should be newer than 2.1.0");
            Assert.True(newerMinor > currentVersion, "2.2.0 should be newer than 2.1.0");
            Assert.True(newerMajor > currentVersion, "3.0.0 should be newer than 2.1.0");
        }

        [Fact]
        public void ParseReleaseJson_ValidGitHubPayload_ParsesReleaseAndAssets()
        {
            using var culture = new CultureScope("en-US");
            string json = @"{
                ""tag_name"": ""v2.2.0"",
                ""name"": ""Fujifier 2.2.0 - Supercharged Performance"",
                ""body"": ""### What's Changed\n* Added autoupdater\n* Improved DNG conversion speed"",
                ""html_url"": ""https://github.com/ip-web/Fujifier/releases/tag/v2.2.0"",
                ""published_at"": ""2026-10-24T12:00:00Z"",
                ""draft"": false,
                ""assets"": [
                    {
                        ""name"": ""Fujifier-v2.2.0-Setup.exe"",
                        ""browser_download_url"": ""https://github.com/ip-web/Fujifier/releases/download/v2.2.0/Fujifier-v2.2.0-Setup.exe"",
                        ""size"": 45000000,
                        ""content_type"": ""application/vnd.microsoft.portable-executable""
                    },
                    {
                        ""name"": ""Fujifier-v2.2.0-linux-x64.tar.gz"",
                        ""browser_download_url"": ""https://github.com/ip-web/Fujifier/releases/download/v2.2.0/Fujifier-v2.2.0-linux-x64.tar.gz"",
                        ""size"": 38000000,
                        ""content_type"": ""application/gzip""
                    }
                ]
            }";

            var updateInfo = UpdateService.ParseReleaseJson(json);

            Assert.NotNull(updateInfo);
            Assert.Equal("v2.2.0", updateInfo.TagName);
            Assert.Equal(new Version(2, 2, 0), updateInfo.Version);
            Assert.Equal("2.2.0", updateInfo.VersionString);
            Assert.Equal("Fujifier 2.2.0 - Supercharged Performance", updateInfo.Title);
            Assert.Contains("Added autoupdater", updateInfo.ReleaseNotes);
            Assert.Equal("https://github.com/ip-web/Fujifier/releases/tag/v2.2.0", updateInfo.ReleaseUrl);
            Assert.NotNull(updateInfo.PublishedAt);
            Assert.Equal(2, updateInfo.Assets.Count);

            if (OperatingSystem.IsWindows())
            {
                Assert.NotNull(updateInfo.MatchingAsset);
                Assert.Equal("Fujifier-v2.2.0-Setup.exe", updateInfo.MatchingAsset.Name);
                Assert.True(updateInfo.IsInstallerAvailable);
                Assert.Equal("42.9 MB", updateInfo.MatchingAsset.FormattedSize);
            }
        }

        [Fact]
        public void ParseReleaseJson_DraftRelease_IsIgnoredAndReturnsNull()
        {
            string draftJson = @"{
                ""tag_name"": ""v2.2.0"",
                ""draft"": true,
                ""assets"": []
            }";

            var updateInfo = UpdateService.ParseReleaseJson(draftJson);
            Assert.Null(updateInfo);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("{ invalid json }")]
        public void ParseReleaseJson_MalformedOrEmpty_ReturnsNull(string invalidJson)
        {
            var updateInfo = UpdateService.ParseReleaseJson(invalidJson);
            Assert.Null(updateInfo);
        }

        [Fact]
        public void SelectMatchingAsset_OnWindows_PrefersSetupInstallerExe()
        {
            var assets = new List<UpdateAsset>
            {
                new UpdateAsset { Name = "source-code.zip", DownloadUrl = "https://example.com/src.zip", Size = 1000 },
                new UpdateAsset { Name = "Fujifier-v2.2.0-linux.tar.gz", DownloadUrl = "https://example.com/linux.tar.gz", Size = 2000 },
                new UpdateAsset { Name = "Fujifier-v2.2.0-portable.zip", DownloadUrl = "https://example.com/win.zip", Size = 3000 },
                new UpdateAsset { Name = "Fujifier-v2.2.0-Setup.exe", DownloadUrl = "https://example.com/setup.exe", Size = 4000 }
            };

            var match = UpdateService.SelectMatchingAsset(assets);

            if (OperatingSystem.IsWindows())
            {
                Assert.NotNull(match);
                Assert.Equal("Fujifier-v2.2.0-Setup.exe", match.Name);
            }
            else if (OperatingSystem.IsLinux())
            {
                Assert.NotNull(match);
                Assert.Contains("linux", match.Name);
            }
        }

        [Fact]
        public void SelectMatchingAsset_OnWindows_WhenX64_IgnoresArm64InstallerAndSelectsX64Setup()
        {
            // Simulate the exact asset listing from GitHub release where ARM64 may appear
            var assets = new List<UpdateAsset>
            {
                new UpdateAsset { Name = "Fujifier-v2.1.0-Android-arm64.apk", DownloadUrl = "https://example.com/apk", Size = 50000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-iOS-arm64-Payload.zip", DownloadUrl = "https://example.com/ios", Size = 50000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Linux-x64-Portable.tar.gz", DownloadUrl = "https://example.com/linux", Size = 50000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-macOS-AppleSilicon.zip", DownloadUrl = "https://example.com/mac-arm", Size = 50000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-macOS-Intel.zip", DownloadUrl = "https://example.com/mac-intel", Size = 50000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Setup-ARM64.exe", DownloadUrl = "https://example.com/arm64-setup", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Setup.exe", DownloadUrl = "https://example.com/x64-setup", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Windows-ARM64-Portable.zip", DownloadUrl = "https://example.com/arm64-zip", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Windows-ARM64-Setup.exe", DownloadUrl = "https://example.com/arm64-setup2", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Windows-x64-Portable.zip", DownloadUrl = "https://example.com/x64-zip", Size = 40000000 }
            };

            var match = UpdateService.SelectMatchingAsset(assets, Architecture.X64, OSPlatform.Windows);

            Assert.NotNull(match);
            Assert.Equal("Fujifier-v2.1.0-Setup.exe", match.Name);
        }

        [Fact]
        public void SelectMatchingAsset_OnWindows_WhenArm64_PrefersArm64Installer()
        {
            var assets = new List<UpdateAsset>
            {
                new UpdateAsset { Name = "Fujifier-v2.1.0-Setup.exe", DownloadUrl = "https://example.com/x64-setup", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Windows-ARM64-Portable.zip", DownloadUrl = "https://example.com/arm64-zip", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Windows-ARM64-Setup.exe", DownloadUrl = "https://example.com/arm64-setup", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Windows-x64-Portable.zip", DownloadUrl = "https://example.com/x64-zip", Size = 40000000 }
            };

            var match = UpdateService.SelectMatchingAsset(assets, Architecture.Arm64, OSPlatform.Windows);

            Assert.NotNull(match);
            Assert.Equal("Fujifier-v2.1.0-Windows-ARM64-Setup.exe", match.Name);
        }

        [Fact]
        public void SelectMatchingAsset_OnWindows_WhenArm64_WithOnlyLegacyArmSetupName_SelectsIt()
        {
            var assets = new List<UpdateAsset>
            {
                new UpdateAsset { Name = "Fujifier-v2.1.0-Setup-ARM64.exe", DownloadUrl = "https://example.com/arm64-setup", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Setup.exe", DownloadUrl = "https://example.com/x64-setup", Size = 40000000 }
            };

            var matchArm = UpdateService.SelectMatchingAsset(assets, Architecture.Arm64, OSPlatform.Windows);
            var matchX64 = UpdateService.SelectMatchingAsset(assets, Architecture.X64, OSPlatform.Windows);

            Assert.NotNull(matchArm);
            Assert.Equal("Fujifier-v2.1.0-Setup-ARM64.exe", matchArm.Name);

            Assert.NotNull(matchX64);
            Assert.Equal("Fujifier-v2.1.0-Setup.exe", matchX64.Name);
        }

        [Fact]
        public void SelectMatchingAsset_OnWindows_WhenArm64_FallbackToGenericSetupIfNoArmAvailable()
        {
            var assets = new List<UpdateAsset>
            {
                new UpdateAsset { Name = "Fujifier-v2.1.0-Setup.exe", DownloadUrl = "https://example.com/setup", Size = 40000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Windows-x64-Portable.zip", DownloadUrl = "https://example.com/zip", Size = 40000000 }
            };

            var match = UpdateService.SelectMatchingAsset(assets, Architecture.Arm64, OSPlatform.Windows);

            Assert.NotNull(match);
            Assert.Equal("Fujifier-v2.1.0-Setup.exe", match.Name);
        }

        [Fact]
        public void SelectMatchingAsset_OnMacOS_DistinguishesAppleSiliconAndIntel()
        {
            var assets = new List<UpdateAsset>
            {
                new UpdateAsset { Name = "Fujifier-v2.1.0-macOS-AppleSilicon.zip", DownloadUrl = "https://example.com/arm", Size = 50000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-macOS-Intel.zip", DownloadUrl = "https://example.com/intel", Size = 50000000 }
            };

            var matchArm = UpdateService.SelectMatchingAsset(assets, Architecture.Arm64, OSPlatform.OSX);
            var matchIntel = UpdateService.SelectMatchingAsset(assets, Architecture.X64, OSPlatform.OSX);

            Assert.NotNull(matchArm);
            Assert.Equal("Fujifier-v2.1.0-macOS-AppleSilicon.zip", matchArm.Name);

            Assert.NotNull(matchIntel);
            Assert.Equal("Fujifier-v2.1.0-macOS-Intel.zip", matchIntel.Name);
        }

        [Fact]
        public void SelectMatchingAsset_OnLinux_SelectsCorrectArchitecture()
        {
            var assets = new List<UpdateAsset>
            {
                new UpdateAsset { Name = "Fujifier-v2.1.0-Linux-x64-Portable.tar.gz", DownloadUrl = "https://example.com/linux-x64", Size = 50000000 },
                new UpdateAsset { Name = "Fujifier-v2.1.0-Linux-arm64-Portable.tar.gz", DownloadUrl = "https://example.com/linux-arm64", Size = 50000000 }
            };

            var matchX64 = UpdateService.SelectMatchingAsset(assets, Architecture.X64, OSPlatform.Linux);
            var matchArm = UpdateService.SelectMatchingAsset(assets, Architecture.Arm64, OSPlatform.Linux);

            Assert.NotNull(matchX64);
            Assert.Equal("Fujifier-v2.1.0-Linux-x64-Portable.tar.gz", matchX64.Name);

            Assert.NotNull(matchArm);
            Assert.Equal("Fujifier-v2.1.0-Linux-arm64-Portable.tar.gz", matchArm.Name);
        }

        [Fact]
        public void UpdateCheckResult_ConstructorsAndHelpers_SetPropertiesProperly()
        {
            var info = new UpdateInfo { TagName = "v2.5.0", Version = new Version(2, 5, 0) };

            var available = UpdateCheckResult.UpdateAvailable(info, "2.1.0");
            Assert.True(available.Success);
            Assert.True(available.IsUpdateAvailable);
            Assert.Same(info, available.UpdateInfo);
            Assert.Equal("2.1.0", available.CurrentVersion);
            Assert.Null(available.ErrorMessage);

            var upToDate = UpdateCheckResult.UpToDate("2.1.0", info);
            Assert.True(upToDate.Success);
            Assert.False(upToDate.IsUpdateAvailable);
            Assert.Same(info, upToDate.UpdateInfo);

            var failure = UpdateCheckResult.Failure("Connection timed out", "2.1.0");
            Assert.False(failure.Success);
            Assert.False(failure.IsUpdateAvailable);
            Assert.Null(failure.UpdateInfo);
            Assert.Equal("Connection timed out", failure.ErrorMessage);
        }

        [Fact]
        public void UpdateService_FallbackVersion_MatchesProductRelease()
        {
            var settings = new MockSettingsService();
            var service = new UpdateService(settings);
            Version assemblyVersion = typeof(UpdateService).Assembly.GetName().Version!;
            var expected = new Version(
                assemblyVersion.Major,
                assemblyVersion.Minor,
                Math.Max(0, assemblyVersion.Build));

            Assert.Equal(expected, service.CurrentVersion);
            Assert.Equal($"{expected.Major}.{expected.Minor}.{expected.Build}", service.CurrentVersionString);
        }

        [Fact]
        public void SettingsService_UpdateSettingsProperties_ArePersisted()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_update_settings_{Guid.NewGuid():N}");
            string settingsPath = Path.Combine(tempDir, "settings.json");
            try
            {
                var settings = new SettingsService(settingsPath);
                Assert.True(settings.Settings.CheckForUpdatesOnStartup);
                Assert.Null(settings.Settings.SkippedVersion);
                Assert.Null(settings.Settings.LastUpdateCheck);

                settings.Settings.CheckForUpdatesOnStartup = false;
                settings.Settings.SkippedVersion = "2.2.0";
                var now = DateTime.UtcNow;
                settings.Settings.LastUpdateCheck = now;
                settings.Save();

                var reloaded = new SettingsService(settingsPath);
                Assert.False(reloaded.Settings.CheckForUpdatesOnStartup);
                Assert.Equal("2.2.0", reloaded.Settings.SkippedVersion);
                Assert.Equal(now, reloaded.Settings.LastUpdateCheck);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
                }
                catch { }
            }
        }

        [Fact]
        public async Task ShowUpdateAvailableModalAsync_PopulatesModalPropertiesAndLinks()
        {
            using var settings = new TempSettingsService();
            var vm = new MainViewModel(settingsService: settings, licenseService: new MockLicenseService());
            var updateInfo = new UpdateInfo
            {
                TagName = "v2.2.0",
                Version = new Version(2, 2, 0),
                Title = "Initial Release 2.2.0",
                ReleaseUrl = "https://github.com/ip-web/Fujifier/releases/tag/v2.2.0"
            };

            string openedUrl = string.Empty;
            MainViewModel.PlatformOpenUrlCallback = url => openedUrl = url;

            try
            {
                await vm.ShowUpdateAvailableModalAsync(updateInfo);

                Assert.True(vm.IsModalOpen);
                Assert.Equal("UpdateAvailable", vm.ModalType);
                Assert.True(vm.IsUpdateAvailableModal);
                Assert.True(vm.IsBottomSheetOpen);
                Assert.Equal("v2.2.0", vm.UpdateVersionText);
                Assert.True(vm.HasUpdateVersion);
                Assert.Contains("2.2.0", vm.ModalMessage);
                Assert.Equal("https://play.google.com/store/apps/details?id=com.ipweb.fujifier", vm.UpdateGooglePlayUrl);
                Assert.Equal("https://github.com/ip-web/Fujifier/releases/tag/v2.2.0", vm.UpdateGitHubUrl);

                vm.OpenPlayStoreCommand.Execute(null);
                Assert.Equal("https://play.google.com/store/apps/details?id=com.ipweb.fujifier", openedUrl);

                vm.OpenGitHubReleaseCommand.Execute(null);
                Assert.Equal("https://github.com/ip-web/Fujifier/releases/tag/v2.2.0", openedUrl);

                vm.CloseModal();
                Assert.False(vm.IsModalOpen);
                Assert.Equal("None", vm.ModalType);
                Assert.False(vm.IsUpdateAvailableModal);
            }
            finally
            {
                MainViewModel.PlatformOpenUrlCallback = null;
            }
        }

        [Fact]
        public async Task ShowUpdateAvailableModalAsync_WaitsForActiveFreeTierModalToFinish()
        {
            using var settings = new TempSettingsService();
            var mockLicense = new MockLicenseService { IsPro = false, DelaySeconds = 15 };
            var vm = new MainViewModel(settingsService: settings, licenseService: mockLicense);

            var updateInfo = new UpdateInfo
            {
                TagName = "v2.2.0",
                Version = new Version(2, 2, 0),
                Title = "v2.2.0",
                ReleaseUrl = "https://github.com/ip-web/Fujifier/releases/tag/v2.2.0"
            };

            // Start free tier delay modal
            var freeTierTask = vm.ShowFreeTierDelayModalAsync(mockLicense);
            Assert.True(vm.IsFreeTierDelayModal);
            Assert.Equal("FreeTierDelay", vm.ModalType);

            // Trigger update available check while free tier is active. The call
            // runs synchronously up to its first wait, so reaching the assertion
            // does not depend on a timer.
            var updateTask = vm.ShowUpdateAvailableModalAsync(updateInfo);

            // While delay is active, ModalType should NOT be immediately overwritten to UpdateAvailable
            Assert.Equal("FreeTierDelay", vm.ModalType);
            Assert.True(vm.IsFreeTierDelayModal);

            // Simulate timer completing countdown
            vm.DelayRemainingSeconds = 0;
            vm.CanDismissModal = true;

            // Complete the modal by clicking continue
            vm.CloseModal();
            await freeTierTask;

            // Now updateTask will complete and present the Update Available modal
            await updateTask;

            Assert.Equal("UpdateAvailable", vm.ModalType);
            Assert.True(vm.IsUpdateAvailableModal);
            Assert.True(vm.IsModalOpen);

            vm.CloseModal();
        }

        private class MockLicenseService : ILicenseService
        {
            public bool IsPro { get; set; } = false;
            public LicenseStatus CurrentStatus => new() { Tier = IsPro ? LicenseTier.Pro : LicenseTier.Free };
            public int MaxFreeQueueSize => 10;
            public int DelaySeconds { get; set; } = 15;
            public string? AccountEmail => null;
            public bool IsAccountLoggedIn => false;
            public string? AccountLicenseKey => null;
            public bool HasAccountLicense => false;
            public string AccountDashboardUrl => "https://fujifier.cc/account";
            public int UsedActivations => 0;
            public int MaxActivations => 3;
            public string SlotInfoText => "0 of 3 devices";
            public IReadOnlyList<Fujify.Models.LicenseDeviceDto> RegisteredDevices => Array.Empty<Fujify.Models.LicenseDeviceDto>();
            public string CurrentDeviceId => "mock-device-id";

#pragma warning disable CS0067
            public event EventHandler<LicenseStatus>? LicenseChanged;
            public event EventHandler? DevicesChanged;
#pragma warning restore CS0067

            public void Initialize() { }
            public void SyncFromSettings() { }
            public Task<LicenseActivationResult> ActivateLicenseKeyAsync(string licenseKey) => Task.FromResult(new LicenseActivationResult(true));
            public Task<LicenseActivationResult> ActivateCurrentDeviceAsync() => Task.FromResult(new LicenseActivationResult(true));
            public Task<LicenseActivationResult> LoginWithAccountAsync(string email, string password) => Task.FromResult(new LicenseActivationResult(true));
            public Task<(bool Success, string Message)> RequestPasswordResetAsync(string email) => Task.FromResult((true, "Reset link sent"));
            public Task<LicenseActivationResult> LoginWithGoogleOAuthAsync(Action<string>? statusCallback = null, CancellationToken cancellationToken = default) => Task.FromResult(new LicenseActivationResult(true));
            public Task<LicenseActivationResult> LoginWithGoogleIdTokenAsync(string googleIdToken) => Task.FromResult(new LicenseActivationResult(true));
            public Task<LicenseActivationResult> RetrieveLicenseFromAccountAsync() => Task.FromResult(new LicenseActivationResult(true));
            public Task<LicenseActivationResult> CompleteOAuthCallbackAsync(string code, string? codeVerifier = null, string? state = null) => Task.FromResult(new LicenseActivationResult(true));
            public Task<bool> DeactivateLicenseAsync() => Task.FromResult(true);
            public Task<bool> DeactivateRemoteDeviceAsync(string deviceId) => Task.FromResult(true);
            public Task<IReadOnlyList<Fujify.Models.LicenseDeviceDto>> FetchRegisteredDevicesAsync() => Task.FromResult<IReadOnlyList<Fujify.Models.LicenseDeviceDto>>(Array.Empty<Fujify.Models.LicenseDeviceDto>());
            public Task<bool> LogoutAccountAsync() => Task.FromResult(true);
            public Task<LicenseActivationResult> VerifyCurrentLicenseAsync(bool forceNetwork = false) => Task.FromResult(new LicenseActivationResult(true));
            public bool IsLicenseKeyFormatValid(string licenseKey, out string? email, out string? error) { email = null; error = null; return true; }
        }
    }
}
