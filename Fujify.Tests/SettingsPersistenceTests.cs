using System;
using System.IO;
using Fujify.Localization;
using Fujify.Services;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class SettingsPersistenceTests
    {
        [Fact]
        public void SettingsService_Save_WritesSettingsAtomicallyAndCreatesBackup()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            string bakFile = Path.Combine(tempDir, "settings.json.bak");

            try
            {
                var service = new SettingsService(settingsFile);
                service.Settings.Language = "fr";
                service.Settings.ThemeMode = "Amoled";
                service.Settings.AppendSuffix = true;
                service.Settings.Suffix = "-testfuji";
                service.Settings.CustomOutputFolder = "C:\\MyExports";
                service.Save();

                Assert.True(File.Exists(settingsFile));

                // Change a setting and save again -> should create .bak of the previous state
                service.Settings.Language = "es";
                service.Save();

                Assert.True(File.Exists(settingsFile));
                Assert.True(File.Exists(bakFile));

                // Reload from disk
                var reloaded = new SettingsService(settingsFile);
                Assert.Equal("es", reloaded.Settings.Language);
                Assert.Equal("Amoled", reloaded.Settings.ThemeMode);
                Assert.True(reloaded.Settings.AppendSuffix);
                Assert.Equal("-testfuji", reloaded.Settings.Suffix);
                Assert.Equal("C:\\MyExports", reloaded.Settings.CustomOutputFolder);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Save_LeavesNoTempFileAndWritesUtf8WithoutBom()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                var service = new SettingsService(settingsFile);
                service.Settings.Language = "fr";
                service.Save();

                Assert.False(File.Exists(settingsFile + ".tmp"));
                byte[] bytes = File.ReadAllBytes(settingsFile);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
                Assert.Equal("fr", new SettingsService(settingsFile).Settings.Language);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_BackdropBlur_RoundTripsAndStaysNullWhenUnset()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                var service = new SettingsService(settingsFile);
                // Unset means "platform default": the value must stay null rather
                // than materializing a choice the user never made.
                Assert.Null(service.Settings.BackdropBlur);
                service.Save();
                Assert.Null(new SettingsService(settingsFile).Settings.BackdropBlur);

                service.Settings.BackdropBlur = true;
                service.Save();
                Assert.True(new SettingsService(settingsFile).Settings.BackdropBlur);

                service.Settings.BackdropBlur = false;
                service.Save();
                Assert.False(new SettingsService(settingsFile).Settings.BackdropBlur);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private sealed class FakeScheduledSave : IDisposable
        {
            public bool IsDisposed { get; private set; }

            public void Dispose() => IsDisposed = true;
        }

        [Fact]
        public void SettingsService_SaveDebounced_WaitsForTheSchedulerThenWritesOnce()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_debounce_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                var service = new SettingsService(settingsFile);
                Action? scheduled = null;
                var handle = new FakeScheduledSave();
                service.SaveScheduler = (delay, action) =>
                {
                    Assert.Equal(TimeSpan.FromMilliseconds(400), delay);
                    scheduled = action;
                    return handle;
                };

                service.Settings.Language = "fr";
                service.SaveDebounced();

                Assert.True(service.HasPendingSave);
                Assert.False(File.Exists(settingsFile));

                scheduled!();

                Assert.False(service.HasPendingSave);
                Assert.True(handle.IsDisposed);
                Assert.Equal("fr", new SettingsService(settingsFile).Settings.Language);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_SaveDebounced_ReschedulesAndDropsThePreviousTimer()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_debounce_reschedule_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                var service = new SettingsService(settingsFile);
                Action? latest = null;
                var handles = new System.Collections.Generic.List<FakeScheduledSave>();
                service.SaveScheduler = (_, action) =>
                {
                    latest = action;
                    var handle = new FakeScheduledSave();
                    handles.Add(handle);
                    return handle;
                };

                service.Settings.Language = "es";
                service.SaveDebounced();
                service.Settings.Language = "de";
                service.SaveDebounced();

                Assert.Equal(2, handles.Count);
                Assert.True(handles[0].IsDisposed);
                Assert.False(handles[1].IsDisposed);

                latest!();
                Assert.Equal("de", new SettingsService(settingsFile).Settings.Language);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_FlushPendingSave_WritesNowAndDropsTheStaleCallback()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_flush_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                var service = new SettingsService(settingsFile);
                Action? scheduled = null;
                var handle = new FakeScheduledSave();
                service.SaveScheduler = (_, action) => { scheduled = action; return handle; };

                service.Settings.Language = "it";
                service.SaveDebounced();
                service.FlushPendingSave();

                Assert.False(service.HasPendingSave);
                Assert.True(handle.IsDisposed);
                Assert.Equal("it", new SettingsService(settingsFile).Settings.Language);

                // A timer callback that was already in flight must not write the
                // in-memory state a second time after the flush.
                service.Settings.Language = "ja";
                scheduled!();
                Assert.Equal("it", new SettingsService(settingsFile).Settings.Language);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Save_CancelsAPendingDebouncedWrite()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_save_cancels_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                var service = new SettingsService(settingsFile);
                Action? scheduled = null;
                service.SaveScheduler = (_, action) => { scheduled = action; return new FakeScheduledSave(); };

                service.Settings.Language = "ko";
                service.SaveDebounced();
                service.Settings.Language = "pl";
                service.Save();

                Assert.False(service.HasPendingSave);
                Assert.Equal("pl", new SettingsService(settingsFile).Settings.Language);

                service.Settings.Language = "ru";
                scheduled!();
                Assert.Equal("pl", new SettingsService(settingsFile).Settings.Language);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_SaveDebounced_WithoutAUiThreadFallsBackToImmediateSave()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_debounce_fallback_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                var service = new SettingsService(settingsFile);
                service.Settings.Language = "zh";

                // No Avalonia application and no injected scheduler in this host.
                service.SaveDebounced();

                Assert.False(service.HasPendingSave);
                Assert.True(File.Exists(settingsFile));
                Assert.Equal("zh", new SettingsService(settingsFile).Settings.Language);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Shared_IsResolvedBySecondaryDialogServices()
        {
            var previous = SettingsService.Shared;
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_shared_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var shared = new SettingsService(Path.Combine(tempDir, "shared.json"));
                SettingsService.Shared = shared;

                Assert.Same(shared, new DialogService().SettingsServiceForTests);

                var explicitService = new SettingsService(Path.Combine(tempDir, "explicit.json"));
                Assert.Same(explicitService, new DialogService(explicitService).SettingsServiceForTests);
            }
            finally
            {
                SettingsService.Shared = previous;
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Load_RecoversFromBak_WhenPrimaryMissing()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            string bakFile = Path.Combine(tempDir, "settings.json.bak");

            try
            {
                // Write a valid backup file
                string validJson = @"{
                    ""Language"": ""ja"",
                    ""ThemeMode"": ""Light"",
                    ""LicenseKey"": ""FUJI-RECOVER-1234"",
                    ""CustomOutputFolder"": ""D:\\Recovered""
                }";
                File.WriteAllText(bakFile, validJson);

                // Initialize service pointing to primary file (which does not exist)
                var service = new SettingsService(settingsFile);

                Assert.Equal("ja", service.Settings.Language);
                Assert.Equal("Light", service.Settings.ThemeMode);
                Assert.Equal("FUJI-RECOVER-1234", service.Settings.LicenseKey);
                Assert.Equal("D:\\Recovered", service.Settings.CustomOutputFolder);

                // Service should have automatically restored primary settings.json
                Assert.True(File.Exists(settingsFile));
                string primaryContent = File.ReadAllText(settingsFile);
                Assert.Contains("FUJI-RECOVER-1234", primaryContent);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Load_RecoversFromBak_WhenPrimaryZeroBytes()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            string bakFile = Path.Combine(tempDir, "settings.json.bak");

            try
            {
                // Write 0-byte corrupt primary file (e.g. power lost during update or interrupted write)
                File.WriteAllText(settingsFile, "");

                // Write a valid backup file
                string validJson = @"{
                    ""Language"": ""de"",
                    ""ThemeMode"": ""Dark"",
                    ""LicenseKey"": ""FUJI-FROM-BAK-5678""
                }";
                File.WriteAllText(bakFile, validJson);

                var service = new SettingsService(settingsFile);

                Assert.Equal("de", service.Settings.Language);
                Assert.Equal("Dark", service.Settings.ThemeMode);
                Assert.Equal("FUJI-FROM-BAK-5678", service.Settings.LicenseKey);

                // Primary file should now be restored
                var info = new FileInfo(settingsFile);
                Assert.True(info.Length > 0);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Load_RecoversFromBak_WhenPrimaryCorrupt()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            string bakFile = Path.Combine(tempDir, "settings.json.bak");

            try
            {
                // Corrupt unparseable JSON in primary file
                File.WriteAllText(settingsFile, "{ this is not valid json at all !!!");

                // Valid backup file
                string validJson = @"{
                    ""Language"": ""it"",
                    ""LosslessCompression"": true,
                    ""LicenseKey"": ""FUJI-CORRUPT-RECOVER""
                }";
                File.WriteAllText(bakFile, validJson);

                var service = new SettingsService(settingsFile);

                Assert.Equal("it", service.Settings.Language);
                Assert.True(service.Settings.LosslessCompression);
                Assert.Equal("FUJI-CORRUPT-RECOVER", service.Settings.LicenseKey);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Load_RecoversFromTmp_WhenAppKilledDuringSave()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            string tmpFile = Path.Combine(tempDir, "settings.json.tmp");

            try
            {
                // Primary doesn't exist, but .tmp was written right before app shutdown
                string validJson = @"{
                    ""Language"": ""ru"",
                    ""ThemeMode"": ""Automatic"",
                    ""CustomOutputFolder"": ""E:\\Photos""
                }";
                File.WriteAllText(tmpFile, validJson);

                var service = new SettingsService(settingsFile);

                Assert.Equal("ru", service.Settings.Language);
                Assert.Equal("Automatic", service.Settings.ThemeMode);
                Assert.Equal("E:\\Photos", service.Settings.CustomOutputFolder);

                // Primary should now be committed
                Assert.True(File.Exists(settingsFile));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Load_PermissiveOptions_HandlesCommentsAndTrailingCommas()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                // JSON with C-style comments and trailing comma
                string jsonWithComments = @"
                {
                    // User preference comments
                    ""language"": ""zh"",
                    ""themeMode"": ""Amoled"",
                    ""backupOriginalFile"": false,
                }";
                File.WriteAllText(settingsFile, jsonWithComments);

                var service = new SettingsService(settingsFile);

                Assert.Equal("zh", service.Settings.Language);
                Assert.Equal("Amoled", service.Settings.ThemeMode);
                Assert.False(service.Settings.BackupOriginalFile);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void PreferencesViewModel_SidebarTabs_SwitchSectionsCorrectly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"prefs_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsService = new SettingsService(Path.Combine(tempDir, "settings.json"));
                var vm = new PreferencesViewModel(settingsService);

                Assert.Equal(PreferencesTab.General, vm.SelectedTab);
                Assert.True(vm.IsGeneralTabSelected);
                Assert.False(vm.IsPerformanceTabSelected);

                vm.SelectPerformanceTabCommand.Execute(null);
                Assert.Equal(PreferencesTab.Performance, vm.SelectedTab);
                Assert.True(vm.IsPerformanceTabSelected);
                Assert.False(vm.IsGeneralTabSelected);

                vm.SelectFileHandlingTabCommand.Execute(null);
                Assert.Equal(PreferencesTab.FileHandling, vm.SelectedTab);
                Assert.True(vm.IsFileHandlingTabSelected);

                vm.SelectExperimentalTabCommand.Execute(null);
                Assert.Equal(PreferencesTab.Experimental, vm.SelectedTab);
                Assert.True(vm.IsExperimentalTabSelected);

                vm.SelectLicenseTabCommand.Execute(null);
                Assert.Equal(PreferencesTab.License, vm.SelectedTab);
                Assert.True(vm.IsLicenseTabSelected);

                vm.SelectUpdatesTabCommand.Execute(null);
                Assert.Equal(PreferencesTab.Updates, vm.SelectedTab);
                Assert.True(vm.IsUpdatesTabSelected);

                vm.SelectGeneralTabCommand.Execute(null);
                Assert.Equal(PreferencesTab.General, vm.SelectedTab);
                Assert.True(vm.IsGeneralTabSelected);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void PreferencesViewModel_Sections_AreTheSingleDescriptorListForDesktopAndMobile()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"prefs_sections_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsService = new SettingsService(Path.Combine(tempDir, "settings.json"));
                var vm = new PreferencesViewModel(settingsService);

                Assert.Equal(Enum.GetValues<PreferencesTab>(), vm.SettingsSections.Select(s => s.Tab));
                Assert.Equal(
                    new[] { "General", "Camera", "Editor", "Performance", "FileHandling", "Experimental", "License", "Updates" },
                    vm.SettingsSections.Select(s => s.Id));
                Assert.Equal(vm.SettingsSections.Count, vm.SettingsSections.Select(s => s.Id).Distinct().Count());
                Assert.All(vm.SettingsSections, section =>
                {
                    Assert.Equal(section.Tab.ToString(), section.Id);
                    Assert.False(string.IsNullOrWhiteSpace(section.Title));
                    Assert.False(string.IsNullOrWhiteSpace(section.IconData));
                });

                // The sidebar's active state is driven by the same descriptors.
                vm.SelectPerformanceTabCommand.Execute(null);
                Assert.True(vm.SettingsSections.Single(s => s.Tab == PreferencesTab.Performance).IsSelected);
                Assert.False(vm.SettingsSections.Single(s => s.Tab == PreferencesTab.General).IsSelected);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void PreferencesViewModel_SectionBack_PopsToTheListBeforeAnyPersistenceOrClose()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"prefs_section_back_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsFile = Path.Combine(tempDir, "settings.json");
                var settingsService = new SettingsService(settingsFile);
                var vm = new PreferencesViewModel(settingsService);
                int closeCalls = 0;
                bool? lastCloseResult = null;
                vm.CloseAction = ok =>
                {
                    closeCalls++;
                    lastCloseResult = ok;
                };
                vm.Suffix = "-staged";

                Assert.True(vm.IsSectionListVisible);
                Assert.False(vm.IsSectionDetailVisible);

                vm.OpenSectionCommand.Execute(vm.SettingsSections.Single(s => s.Tab == PreferencesTab.General));
                Assert.True(vm.IsSectionDetailOpen);
                Assert.True(vm.IsSectionDetailVisible);
                Assert.False(vm.IsSectionListVisible);
                Assert.Equal(PreferencesTab.General, vm.SelectedTab);

                // Back from a detail only pops; it must not persist-and-close.
                vm.NavigateBackCommand.Execute(null);
                Assert.False(vm.IsSectionDetailOpen);
                Assert.True(vm.IsSectionListVisible);
                Assert.Equal(0, closeCalls);
                Assert.Equal("-fujified", new SettingsService(settingsFile).Settings.Suffix);

                // Back from the list keeps the existing Close semantics (persist, then close).
                vm.NavigateBackCommand.Execute(null);
                Assert.Equal(1, closeCalls);
                Assert.Equal(false, lastCloseResult);
                Assert.Equal("-staged", new SettingsService(settingsFile).Settings.Suffix);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void PreferencesViewModel_TryOpenSection_DeepLinksToANestedSection()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"prefs_deeplink_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsService = new SettingsService(Path.Combine(tempDir, "settings.json"));
                var vm = new PreferencesViewModel(settingsService);

                Assert.True(vm.TryOpenSection("license"));
                Assert.Equal(PreferencesTab.License, vm.SelectedTab);
                Assert.True(vm.IsSectionDetailOpen);
                Assert.Equal(vm.CurrentSectionTitle, vm.HeaderTitle);
                Assert.Equal(vm.SettingsSections.Single(s => s.Tab == PreferencesTab.License).Title, vm.HeaderTitle);

                // Unknown ids (including numeric enum values outside the enum) do not navigate.
                Assert.False(vm.TryOpenSection("not-a-section"));
                Assert.False(vm.TryOpenSection("99"));
                Assert.Equal(PreferencesTab.License, vm.SelectedTab);
                Assert.True(vm.IsSectionDetailOpen);

                vm.ResetSectionNavigation();
                Assert.True(vm.IsSectionListVisible);
                Assert.False(vm.IsSectionDetailOpen);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void PreferencesViewModel_ClosePersistsStagedEditsInsteadOfDiscardingThem()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"prefs_close_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsFile = Path.Combine(tempDir, "settings.json");
                var settingsService = new SettingsService(settingsFile);
                var vm = new PreferencesViewModel(settingsService);

                // A text field that has no instant setter: only Done used to persist it.
                vm.Suffix = "-closed";
                vm.SubfolderSuffix = "-closed-sub";
                vm.CloseCommand.Execute(null);

                var reloaded = new SettingsService(settingsFile).Settings;
                Assert.Equal("-closed", reloaded.Suffix);
                Assert.Equal("-closed-sub", reloaded.SubfolderSuffix);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void PreferencesViewModel_MobileContextWrite_ReadsBackOnAFreshDesktopInstance()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"prefs_crossread_mobile_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            try
            {
                // Mobile panel: open a section through its row command, stage edits, then Save.
                var mobile = new PreferencesViewModel(new SettingsService(settingsFile));
                mobile.OpenSectionCommand.Execute(
                    mobile.SettingsSections.Single(section => section.Tab == PreferencesTab.FileHandling));
                Assert.True(mobile.IsSectionDetailOpen);
                mobile.Suffix = "-from-mobile";
                mobile.SubfolderSuffix = "-from-mobile-sub";
                mobile.SaveCommand.Execute(null);

                // Desktop window: a fresh instance over the same file starts on the list
                // and reads the same values back.
                var desktop = new PreferencesViewModel(new SettingsService(settingsFile));
                Assert.True(desktop.IsSectionListVisible);
                Assert.Equal("-from-mobile", desktop.Suffix);
                Assert.Equal("-from-mobile-sub", desktop.SubfolderSuffix);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void PreferencesViewModel_DesktopContextWrite_ReadsBackOnAFreshMobileInstance()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"prefs_crossread_desktop_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            try
            {
                // Desktop window: the sidebar selects a tab, a slider value is staged,
                // then the window is closed (Close persists, it does not revert).
                var desktop = new PreferencesViewModel(new SettingsService(settingsFile));
                desktop.SelectTab(PreferencesTab.Editor);
                desktop.EditorExportQuality = 87;
                desktop.CloseCommand.Execute(null);

                // Mobile panel: the next open over the same file loads the closed value.
                var mobile = new PreferencesViewModel(new SettingsService(settingsFile));
                Assert.Equal(87, mobile.EditorExportQuality);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Load_UnknownEnumValue_KeepsOtherSettingsAndFallsBackToDefault()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_tolerant_enum_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                File.WriteAllText(settingsFile, """
                    {
                        "Language": "ja",
                        "LicenseKey": "FUJI-KEEP-THIS-KEY",
                        "WindowWidth": 1280,
                        "ViewportRendering": "Gpu2"
                    }
                    """);

                var service = new SettingsService(settingsFile);

                Assert.Null(service.Settings.ViewportRendering);
                Assert.Equal("ja", service.Settings.Language);
                Assert.Equal("FUJI-KEEP-THIS-KEY", service.Settings.LicenseKey);
                Assert.Equal(1280, service.Settings.WindowWidth);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Load_OneBadProperty_KeepsKnownGoodSettings()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"settings_tolerant_field_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");

            try
            {
                File.WriteAllText(settingsFile, """
                    {
                        "Language": "de",
                        "LicenseKey": "FUJI-KEEP-THIS-KEY",
                        "WindowWidth": "wide",
                        "WindowHeight": 900,
                        "LibraryFolders": ["D:\\Photo Library"],
                        "BackupOriginalFile": false
                    }
                    """);

                var service = new SettingsService(settingsFile);

                Assert.Equal("de", service.Settings.Language);
                Assert.Equal("FUJI-KEEP-THIS-KEY", service.Settings.LicenseKey);
                Assert.Equal(900, service.Settings.WindowHeight);
                Assert.Equal(new[] { "D:\\Photo Library" }, service.Settings.LibraryFolders);
                Assert.False(service.Settings.BackupOriginalFile);
                // The bad property alone falls back to its default.
                Assert.Equal(1180, service.Settings.WindowWidth);
                Assert.Empty(Directory.GetFiles(tempDir, "settings.json.corrupt_*"));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void ViewportRendering_RoundTripsAndThePreferencesViewModelMapsItsThreeValues()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"viewport_settings_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            try
            {
                var service = new SettingsService(settingsFile);
                Assert.Null(service.Settings.ViewportRendering);
                service.Save();
                Assert.DoesNotContain("\"ViewportRendering\"", File.ReadAllText(settingsFile));

                service.Settings.ViewportRendering = ViewportRenderingPreference.Auto;
                service.Save();
                Assert.Contains("\"ViewportRendering\": \"Auto\"", File.ReadAllText(settingsFile));

                var reloaded = new SettingsService(settingsFile);
                Assert.Equal(ViewportRenderingPreference.Auto, reloaded.Settings.ViewportRendering);
                var vm = new PreferencesViewModel(reloaded);
                Assert.Equal(3, vm.ViewportRenderingOptions.Length);
                Assert.Equal(0, vm.ViewportRenderingIndex);
                vm.ViewportRenderingIndex = -1;
                Assert.Equal(0, vm.ViewportRenderingIndex);
                vm.ViewportRenderingIndex = 1;
                vm.SaveCommand.Execute(null);
                var savedByVm = new SettingsService(settingsFile);
                Assert.Equal(ViewportRenderingPreference.Gpu, savedByVm.Settings.ViewportRendering);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void ViewportRendering_NeverChosenShowsTheEffectiveDefaultAndStaysUnwrittenUntilChosen()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"viewport_default_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            try
            {
                var service = new SettingsService(settingsFile);
                Assert.Null(service.Settings.ViewportRendering);
                var vm = new PreferencesViewModel(service);

                ViewportRenderingPreference expected =
                    Fujify.Services.PhotoEditor.ViewportPlatformDefaults.CurrentDefault;
                int expectedIndex = expected switch
                {
                    ViewportRenderingPreference.Auto => 0,
                    ViewportRenderingPreference.Gpu => 1,
                    _ => 2
                };
                string defaultKey = expected == ViewportRenderingPreference.Cpu
                    ? "EditorViewportRenderingCpuDefault"
                    : "EditorViewportRenderingAutoDefault";
                Assert.Equal(expectedIndex, vm.ViewportRenderingIndex);
                Assert.Equal(
                    LocalizationManager.Tr(defaultKey),
                    vm.ViewportRenderingOptions[expectedIndex]);

                // Saving unrelated preferences must not turn the effective
                // platform default into a stored choice.
                vm.EditorCompactView = !vm.EditorCompactView;
                vm.SaveCommand.Execute(null);
                Assert.DoesNotContain("\"ViewportRendering\"", File.ReadAllText(settingsFile));
                Assert.Null(new SettingsService(settingsFile).Settings.ViewportRendering);

                // An explicit CPU, including on Windows x64 where the default
                // is Auto, is persisted and reloads as CPU.
                var explicitCpu = new PreferencesViewModel(new SettingsService(settingsFile));
                explicitCpu.ViewportRenderingIndex = 0;
                explicitCpu.ViewportRenderingIndex = 2;
                explicitCpu.SaveCommand.Execute(null);
                Assert.Contains("\"ViewportRendering\": \"Cpu\"", File.ReadAllText(settingsFile));

                var reloaded = new SettingsService(settingsFile);
                Assert.Equal(ViewportRenderingPreference.Cpu, reloaded.Settings.ViewportRendering);
                var reopened = new PreferencesViewModel(reloaded);
                Assert.Equal(2, reopened.ViewportRenderingIndex);
                Assert.Equal(
                    LocalizationManager.Tr("EditorViewportRenderingCpu"),
                    reopened.ViewportRenderingOptions[2]);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void SettingsService_Load_MigratesTheLegacyViewportBooleans()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"viewport_migration_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string settingsFile = Path.Combine(tempDir, "settings.json");
            try
            {
                File.WriteAllText(settingsFile,
                    "{ // legacy file\n\"EditorViewportHost\":true,\"EditorViewportHostTwoPass\":true,}");
                var migrated = new SettingsService(settingsFile);
                Assert.Equal(ViewportRenderingPreference.Auto, migrated.Settings.ViewportRendering);
                Assert.True(migrated.Settings.LegacyViewportTwoPass);

                File.WriteAllText(settingsFile, "{\"EditorViewportHost\":false}");
                var off = new SettingsService(settingsFile);
                Assert.Null(off.Settings.ViewportRendering);

                File.WriteAllText(settingsFile,
                    "{\"EditorViewportHost\":true,\"ViewportRendering\":\"Cpu\"}");
                var explicitCurrent = new SettingsService(settingsFile);
                Assert.Equal(ViewportRenderingPreference.Cpu, explicitCurrent.Settings.ViewportRendering);

                File.WriteAllText(settingsFile, "{\"ViewportRendering\":null}");
                Assert.Null(new SettingsService(settingsFile).Settings.ViewportRendering);

                File.WriteAllText(settingsFile, "{}");
                Assert.Null(new SettingsService(settingsFile).Settings.ViewportRendering);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
    }
}
