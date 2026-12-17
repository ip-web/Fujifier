using System;
using System.IO;
using System.Runtime.InteropServices;
using Fujify.Common;
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    [Collection("Registry")]
    [Trait("Category", "Fast")]
    public class ContextMenuAndCommandLineTests
    {
        [Theory]
        [InlineData(new[] { "--convert-previous", "C:\\test\\photo.arw" }, LaunchMode.ConvertPrevious, "C:\\test\\photo.arw")]
        [InlineData(new[] { "-cp", "C:\\test\\photo.arw" }, LaunchMode.ConvertPrevious, "C:\\test\\photo.arw")]
        [InlineData(new[] { "--convert-options", "C:\\test\\photo.arw" }, LaunchMode.ConvertWithOptions, "C:\\test\\photo.arw")]
        [InlineData(new[] { "-co", "C:\\test\\photo.arw" }, LaunchMode.ConvertWithOptions, "C:\\test\\photo.arw")]
        [InlineData(new[] { "--process", "C:\\test\\photo.arw" }, LaunchMode.Process, "C:\\test\\photo.arw")]
        [InlineData(new[] { "-p", "C:\\test\\photo.arw" }, LaunchMode.Process, "C:\\test\\photo.arw")]
        [InlineData(new[] { "--process-to", "C:\\test\\photo.arw" }, LaunchMode.ProcessTo, "C:\\test\\photo.arw")]
        [InlineData(new[] { "-pt", "C:\\test\\photo.arw" }, LaunchMode.ProcessTo, "C:\\test\\photo.arw")]
        [InlineData(new[] { "--queue", "C:\\test\\photo.arw" }, LaunchMode.Queue, "C:\\test\\photo.arw")]
        [InlineData(new[] { "-q", "C:\\test\\photo.arw" }, LaunchMode.Queue, "C:\\test\\photo.arw")]
        [InlineData(new[] { "C:\\test\\photo.arw" }, LaunchMode.Queue, "C:\\test\\photo.arw")]
        public void CommandLineArgs_ShouldParseModesAndFiles(string[] args, LaunchMode expectedMode, string expectedFile)
        {
            var parsed = CommandLineArgs.Parse(args);
            Assert.Equal(expectedMode, parsed.Mode);
            Assert.Single(parsed.Files);
            Assert.Equal(expectedFile, parsed.Files[0]);
        }

        [Fact]
        public void CommandLineArgs_ShouldHandleEmptyAndMultipleFiles()
        {
            var empty = CommandLineArgs.Parse(Array.Empty<string>());
            Assert.Equal(LaunchMode.Queue, empty.Mode);
            Assert.Empty(empty.Files);
            Assert.False(empty.IsQuickProcess);

            var multi = CommandLineArgs.Parse(new[] { "--process", "file1.arw", "file2.cr3", "file3.nef" });
            Assert.Equal(LaunchMode.Process, multi.Mode);
            Assert.True(multi.IsQuickProcess);
            Assert.Equal(3, multi.Files.Count);
        }

        [Fact]
        public void CommandLineArgs_CliOptions_ShouldParseProperly()
        {
            var parsed = CommandLineArgs.Parse(new[]
            {
                "-c",
                "-o", "/path/to/output",
                "-m", "Fujifilm X-T4",
                "-s", "Classic Chrome",
                "--no-backup",
                "--embed-raw",
                "--uncompressed",
                "--quiet",
                "sample1.arw",
                "sample2.cr3"
            });

            Assert.True(parsed.IsCliMode);
            Assert.Equal("/path/to/output", parsed.OutputDirectory);
            Assert.Equal("Fujifilm X-T4", parsed.CameraModel);
            Assert.Equal("Classic Chrome", parsed.FilmSimulation);
            Assert.False(parsed.BackupOriginalFile);
            Assert.True(parsed.EmbedOriginalRaw);
            Assert.False(parsed.LosslessCompression);
            Assert.True(parsed.Quiet);
            Assert.Equal(2, parsed.Files.Count);

            var helpParsed = CommandLineArgs.Parse(new[] { "--help" });
            Assert.True(helpParsed.ShowHelp);
            Assert.True(helpParsed.IsCliMode);

            var verParsed = CommandLineArgs.Parse(new[] { "-v" });
            Assert.True(verParsed.ShowVersion);

            var listModelsParsed = CommandLineArgs.Parse(new[] { "--list-models" });
            Assert.True(listModelsParsed.ListModels);

            var listSimsParsed = CommandLineArgs.Parse(new[] { "--list-simulations" });
            Assert.True(listSimsParsed.ListSimulations);

            var unregParsed = CommandLineArgs.Parse(new[] { "--unregister-context-menu" });
            Assert.True(unregParsed.UnregisterContextMenu);
            Assert.True(unregParsed.IsCliMode);

            var cleanParsed = CommandLineArgs.Parse(new[] { "--clean-context-menu" });
            Assert.True(cleanParsed.UnregisterContextMenu);
            Assert.True(cleanParsed.IsCliMode);

            var regParsed = CommandLineArgs.Parse(new[] { "--register-context-menu" });
            Assert.True(regParsed.RegisterContextMenu);
            Assert.True(regParsed.IsCliMode);
        }

        [Fact]
        public void CliRunner_InformationalCommands_ShouldReturnZero()
        {
            Assert.Equal(0, CliRunner.Run(new CommandLineArgs { ShowHelp = true }));
            Assert.Equal(0, CliRunner.Run(new CommandLineArgs { ShowVersion = true }));
            Assert.Equal(0, CliRunner.Run(new CommandLineArgs { ListModels = true }));
            Assert.Equal(0, CliRunner.Run(new CommandLineArgs { ListSimulations = true }));

            // Register/unregister are not informational: they mutate the platform
            // integration. On Windows run them against the in-memory registry so this
            // test never edits the machine's real context-menu entries.
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return;
            }

            using var scope = new RegistryTestScope();
            Assert.Equal(0, CliRunner.Run(new CommandLineArgs { UnregisterContextMenu = true }));
            Assert.Equal(0, CliRunner.Run(new CommandLineArgs { RegisterContextMenu = true }));
            Assert.True(WindowsContextMenuService.IsContextMenuRegistered());
            Assert.True(WindowsContextMenuService.IsOpenWithRegistered());
            Assert.Equal(0, CliRunner.Run(new CommandLineArgs { UnregisterContextMenu = true }));
            Assert.False(WindowsContextMenuService.IsContextMenuRegistered());
            Assert.False(WindowsContextMenuService.IsOpenWithRegistered());
        }

        [Fact]
        public void CliRunner_EmptyFiles_ShouldReturnOne()
        {
            Assert.Equal(1, CliRunner.Run(new CommandLineArgs { IsCliMode = true }));
        }

        [Fact]
        public void CliRunner_CollectFiles_ShouldFilterAndExpandCorrectly()
        {
            var files = CliRunner.CollectFiles(new[] { "test.txt", "nonexistent.arw", "" });
            Assert.Empty(files);
        }

        [Fact]
        public void WindowsContextMenu_Registration_Lifecycle()
        {
            using var scope = new RegistryTestScope();
            var registry = scope.Registry;
            string sfaVerb = @"Software\Classes\SystemFileAssociations\.arw\shell\Fujifier";
            string explorerPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
            string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

            // Precondition: nothing registered in the isolated registry.
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, sfaVerb));
            Assert.False(WindowsContextMenuService.IsContextMenuRegistered());

            // A real Windows profile already has the Run key; the logon auto-restore
            // entry is written into it, so seed the same shape in the fake.
            using (registry.CreateSubKey(RegistryRoot.CurrentUser, runPath, true)) { }

            // Register cascading menu
            bool regResult = WindowsContextMenuService.RegisterContextMenu();
            Assert.True(regResult, "RegisterContextMenu should return true with a registry provider available");
            Assert.True(WindowsContextMenuService.IsContextMenuRegistered(), "IsContextMenuRegistered should be true");

            // Verify parent key
            using (var parentKey = registry.FindKey(RegistryRoot.CurrentUser, sfaVerb))
            {
                Assert.NotNull(parentKey);
                Assert.Equal("Fujifier", parentKey!.GetValue("MUIVerb")?.ToString());
                Assert.Equal(string.Empty, parentKey.GetValue("SubCommands")?.ToString());
                Assert.Null(parentKey.GetValue(null)); // Parent key (Default) must be unset for cascading menu to open
                Assert.Null(parentKey.GetValue("ExtendedSubCommandsKey")); // Native inline cascading menu does not use external ProgID
                Assert.Null(parentKey.GetValue("MultiSelectModel")); // No Document multi-select model to prevent ghost console windows

                string? iconVal = parentKey.GetValue("Icon")?.ToString();
                Assert.NotNull(iconVal);
                Assert.StartsWith("\"", iconVal); // Properly quoted for paths with spaces
                Assert.EndsWith("\",0", iconVal);
            }

            // Verify * shell verb does NOT exist (prevents duplicate entries in Explorer)
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, @"Software\Classes\*\shell\Fujifier"));

            // Verify centralized menu key does NOT exist
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, @"Software\Classes\Fujifier.Menu"));

            // Verify direct extension key was removed to prevent collisions
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, @"Software\Classes\.arw\shell\Fujifier"));

            // Verify 01_convert_previous in native cascading menu
            string? prevVal = registry.GetValue(RegistryRoot.CurrentUser, sfaVerb + @"\shell\01_convert_previous\command", null)?.ToString();
            Assert.Contains("--convert-previous", prevVal);
            Assert.Contains(WindowsContextMenuService.GetExecutablePath(), prevVal);

            // Verify 02_convert_options in native cascading menu
            string? optVal = registry.GetValue(RegistryRoot.CurrentUser, sfaVerb + @"\shell\02_convert_options\command", null)?.ToString();
            Assert.Contains("--convert-options", optVal);

            // Every supported RAW extension gets the verb
            foreach (var ext in WindowsContextMenuService.RawExtensions)
            {
                Assert.NotNull(registry.FindKey(RegistryRoot.CurrentUser, $@"Software\Classes\SystemFileAssociations\{ext}\shell\Fujifier"));
            }

            // Explorer multi-select prompt and logon auto-restore are written too
            Assert.Equal(1000, Assert.IsType<int>(registry.GetValue(RegistryRoot.CurrentUser, explorerPath, "MultipleInvokePromptMinimum")));
            Assert.Equal(RegistryValueType.DWord, registry.GetValueType(RegistryRoot.CurrentUser, explorerPath, "MultipleInvokePromptMinimum"));
            string? runValue = registry.GetValue(RegistryRoot.CurrentUser, runPath, "FujifierContextMenu")?.ToString();
            Assert.NotNull(runValue);
            Assert.Contains("--register-context-menu", runValue);

            // Seed stale machine-level entries: unregistering must clean HKLM too.
            using (var hklmVerb = registry.CreateSubKey(RegistryRoot.LocalMachine, sfaVerb, true))
            {
                hklmVerb!.SetValue("MUIVerb", "Fujifier");
            }
            using (var hklmMenu = registry.CreateSubKey(RegistryRoot.LocalMachine, @"Software\Classes\Fujifier.Menu", true))
            {
                hklmMenu!.SetValue(null, "Fujifier");
            }

            // Unregister and verify removal
            bool unregResult = WindowsContextMenuService.UnregisterContextMenu();
            Assert.True(unregResult, "UnregisterContextMenu should succeed");
            Assert.False(WindowsContextMenuService.IsContextMenuRegistered(), "IsContextMenuRegistered should be false after unregistration");

            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, @"Software\Classes\*\shell\Fujifier"));
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, @"Software\Classes\Fujifier.Menu"));
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, sfaVerb));
            Assert.Null(registry.GetValue(RegistryRoot.CurrentUser, runPath, "FujifierContextMenu"));
            Assert.Null(registry.FindKey(RegistryRoot.LocalMachine, sfaVerb));
            Assert.Null(registry.FindKey(RegistryRoot.LocalMachine, @"Software\Classes\Fujifier.Menu"));
            foreach (var ext in WindowsContextMenuService.RawExtensions)
            {
                Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, $@"Software\Classes\SystemFileAssociations\{ext}\shell\Fujifier"));
            }
        }

        [Fact]
        public void ContextMenuCommands_NullOrEmptyHandling_ShouldNotThrow()
        {
            var ex1 = Record.Exception(() => CrossPlatformLauncher.ShowFileProperties(""));
            Assert.Null(ex1);

            var ex2 = Record.Exception(() => CrossPlatformLauncher.OpenWith(""));
            Assert.Null(ex2);

            var ex3 = Record.Exception(() => CrossPlatformLauncher.OpenWith(@"C:\nonexistent\photo.arw"));
            Assert.Null(ex3);
        }

        [Fact]
        public void MainViewModel_OpenWithCommand_ShouldExecuteWithoutException()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);
            var file = new Models.FileItem { FilePath = @"C:\nonexistent\test.arw" };
            vm.Files.Add(file);
            vm.SelectedFile = file;

            var ex1 = Record.Exception(() => vm.OpenWithCommand.Execute(file));
            Assert.Null(ex1);

            var ex2 = Record.Exception(() => vm.OpenWithCommand.Execute(null));
            Assert.Null(ex2);
        }

        private class MockSettingsService : ISettingsService
        {
            public AppSettings Settings { get; } = new();
            public void Save() { }
            public void Load() { }
        }

        [Fact]
        public void FileItem_IsSelected_ShouldRaisePropertyChanged()
        {
            var item = new Models.FileItem { FilePath = "C:\\test\\photo.arw" };
            bool raised = false;
            item.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(Models.FileItem.IsSelected))
                {
                    raised = true;
                }
            };

            item.IsSelected = true;
            Assert.True(raised);
            Assert.True(item.IsSelected);
        }

        [Fact]
        public void MainViewModel_SelectedFile_ShouldSynchronizeIsSelected()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);
            var file1 = new Models.FileItem { FilePath = "C:\\test\\photo1.arw" };
            var file2 = new Models.FileItem { FilePath = "C:\\test\\photo2.arw" };

            vm.Files.Add(file1);
            vm.Files.Add(file2);

            vm.SelectedFile = file1;
            Assert.True(file1.IsSelected);
            Assert.False(file2.IsSelected);

            vm.SelectedFile = file2;
            Assert.False(file1.IsSelected);
            Assert.True(file2.IsSelected);
        }

        [Fact]
        public void MainViewModel_ContextMenuActions_WithSingleFileItem_ShouldExecuteCorrectly()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);
            var file1 = new Models.FileItem { FilePath = "C:\\test\\photo1.arw", Status = "Done" };
            var file2 = new Models.FileItem { FilePath = "C:\\test\\photo2.arw", Status = "Error" };

            vm.Files.Add(file1);
            vm.Files.Add(file2);

            // Initially with Done and Error, cannot process
            Assert.False(vm.CanProcess);
            Assert.False(vm.ProcessCommand.CanExecute(null));

            // Reset to pending via single item command parameter (as in Grid View context menu)
            vm.ResetStatusCommand.Execute(file1);
            Assert.Equal("Pending", file1.Status);
            Assert.True(vm.CanProcess);
            Assert.True(vm.ProcessCommand.CanExecute(null));

            // Remove single item via command parameter (as in Grid View context menu)
            vm.RemoveFileCommand.Execute(file2);
            Assert.Single(vm.Files);
            Assert.Equal(file1, vm.Files[0]);
        }

        [Fact]
        public void MainViewModel_ResetStatusCommand_ReEnablesProcessButton_AfterConversionCompleted()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);
            var file1 = new Models.FileItem { FilePath = "C:\\test\\photo1.arw", Status = "✔" };
            var file2 = new Models.FileItem { FilePath = "C:\\test\\photo2.arw", Status = "Error: Conversion failed", ErrorMessage = "Failed" };

            vm.Files.Add(file1);
            vm.Files.Add(file2);

            // Conversion completed: 0 pending files, Process button should be disabled
            Assert.False(vm.CanProcess);
            Assert.False(vm.ProcessCommand.CanExecute(null));

            bool canExecuteChangedFired = false;
            vm.ProcessCommand.CanExecuteChanged += (s, e) => canExecuteChangedFired = true;

            // Reset file2 (failed) back to Pending
            vm.ResetStatusCommand.Execute(file2);

            Assert.Equal("Pending", file2.Status);
            Assert.Null(file2.ErrorMessage);
            Assert.True(vm.CanProcess, "CanProcess should become true after resetting file to Pending");
            Assert.True(vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute must be true so user can start conversion again");
            Assert.True(canExecuteChangedFired, "ProcessCommand.CanExecuteChanged must fire to update UI button enabled state");

            // Reset multiple items at once via list parameter
            canExecuteChangedFired = false;
            file1.Status = "✔";
            file2.Status = "✔";
            Assert.False(vm.ProcessCommand.CanExecute(null));

            vm.ResetStatusCommand.Execute(new System.Collections.ArrayList { file1, file2 });

            Assert.Equal("Pending", file1.Status);
            Assert.Equal("Pending", file2.Status);
            Assert.True(vm.CanProcess);
            Assert.True(vm.ProcessCommand.CanExecute(null));
            Assert.True(canExecuteChangedFired);
        }

        [Theory]
        // 100% DPI: width=1180, buttons width=138 (starts at 1042), height=34
        [InlineData(1100, 5, 1180, 1.0, true)]    // Top part of buttons (previously blocked by DWM)
        [InlineData(1179, 1, 1180, 1.0, true)]    // Top edge of close button
        [InlineData(1179, 30, 1180, 1.0, true)]   // Bottom part of close button
        [InlineData(1043, 10, 1180, 1.0, true)]   // Minimize button
        [InlineData(500, 10, 1180, 1.0, false)]   // Titlebar spacer (should remain native HTCAPTION)
        [InlineData(50, 10, 1180, 1.0, false)]    // Studio logo area
        [InlineData(1100, 50, 1180, 1.0, false)]  // Below titlebar
        // 150% High DPI: width=1770, buttons width=207 (starts at 1563), height=51
        [InlineData(1600, 8, 1770, 1.5, true)]    // Top part of buttons under high-DPI scaling
        [InlineData(1769, 45, 1770, 1.5, true)]   // Bottom part under high-DPI scaling
        [InlineData(800, 15, 1770, 1.5, false)]   // Titlebar spacer under high-DPI scaling
        public void CaptionButtons_HitTest_ShouldRoutePointerToClient(
            int clientX, int clientY, int clientWidth, double scaling, bool expectedIsOverButtons)
        {
            bool isOver = Views.MainWindow.IsPointerOverCaptionButtons(clientX, clientY, clientWidth, scaling);
            Assert.Equal(expectedIsOverButtons, isOver);
        }

        [Fact]
        public void MainViewModel_MobileSidebar_ToggleAndClose_ShouldWorkProperly()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);

            // Default state
            Assert.False(vm.IsMobileSidebarOpen);
            Assert.Equal("▲", vm.MobileSidebarChevron);

            // Toggle open
            vm.ToggleMobileSidebarCommand.Execute(null);
            Assert.True(vm.IsMobileSidebarOpen);
            Assert.Equal("▼", vm.MobileSidebarChevron);

            // Toggle close
            vm.ToggleMobileSidebarCommand.Execute(null);
            Assert.False(vm.IsMobileSidebarOpen);
            Assert.Equal("▲", vm.MobileSidebarChevron);

            // Explicit open & close commands
            vm.OpenMobileSidebarCommand.Execute(null);
            Assert.True(vm.IsMobileSidebarOpen);
            Assert.Equal("▼", vm.MobileSidebarChevron);

            vm.CloseMobileSidebarCommand.Execute(null);
            Assert.False(vm.IsMobileSidebarOpen);
            Assert.Equal("▲", vm.MobileSidebarChevron);
        }

        [Fact]
        public void MainViewModel_MobileSidebar_ShouldCloseWhenSwitchingToDesktop()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);

            vm.UpdateLayoutMode(400, 700);
            Assert.True(vm.IsPhoneLayout);

            vm.OpenMobileSidebarCommand.Execute(null);
            Assert.True(vm.IsMobileSidebarOpen);

            // Switch to desktop width
            vm.UpdateLayoutMode(1000, 700);
            Assert.False(vm.IsPhoneLayout);
            Assert.False(vm.IsMobileSidebarOpen);
        }

        [Fact]
        public void MainViewModel_SelectInspectorInfoTab_ShouldAutoSelectFirstFileIfNoneSelected()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);
            var file = new Models.FileItem { FilePath = "C:\\test\\photo.arw" };

            // Start with empty files
            vm.SelectInspectorSettingsTabCommand.Execute(null);
            Assert.True(vm.IsInspectorSettingsTab);

            // Add file (auto-selected by collection changed)
            vm.Files.Add(file);
            Assert.Equal(file, vm.SelectedFile);

            // Switch to info tab
            vm.SelectInspectorInfoTabCommand.Execute(null);
            Assert.True(vm.IsInspectorInfoTab);
            Assert.Equal(file, vm.SelectedFile);
        }

        [Fact]
        public async System.Threading.Tasks.Task MainViewModel_OpenPreferences_InPhoneLayout_ShouldShowPreferencesModal()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);
            vm.UpdateLayoutMode(450, 700);
            Assert.True(vm.IsPhoneLayout);

            if (vm.OpenPreferencesCommand is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand asyncCmd)
            {
                await asyncCmd.ExecuteAsync(null);
            }
            else
            {
                vm.OpenPreferencesCommand.Execute(null);
            }

            Assert.True(vm.IsPreferencesModal);
            Assert.True(vm.IsModalOpen);
        }

        [Fact]
        public void WindowsContextMenu_OpenWith_Registration_Lifecycle()
        {
            using var scope = new RegistryTestScope();
            var registry = scope.Registry;

            string exePath = WindowsContextMenuService.GetExecutablePath();
            string exeName = Path.GetFileName(exePath);
            string appKeyPath = $@"Software\Classes\Applications\{exeName}";

            // Precondition: nothing registered in the isolated registry.
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, appKeyPath));
            Assert.False(WindowsContextMenuService.IsOpenWithRegistered());

            bool regResult = WindowsContextMenuService.RegisterOpenWith();
            Assert.True(regResult, "RegisterOpenWith should return true with a registry provider available");
            Assert.True(WindowsContextMenuService.IsOpenWithRegistered(), "IsOpenWithRegistered should be true after registration");

            // Verify Applications\<exeName>
            Assert.Equal("Fujifier", registry.GetValue(RegistryRoot.CurrentUser, appKeyPath, null)?.ToString());
            Assert.Equal("Fujifier", registry.GetValue(RegistryRoot.CurrentUser, appKeyPath, "FriendlyAppName")?.ToString());
            string? iconVal = registry.GetValue(RegistryRoot.CurrentUser, appKeyPath + @"\DefaultIcon", null)?.ToString();
            Assert.NotNull(iconVal);
            Assert.Contains(exePath, iconVal);
            string? cmdVal = registry.GetValue(RegistryRoot.CurrentUser, appKeyPath + @"\shell\open\command", null)?.ToString();
            Assert.NotNull(cmdVal);
            Assert.Contains(exeName, cmdVal);
            Assert.Contains("%1", cmdVal);

            // Verify SupportedTypes covers every RAW extension
            foreach (var ext in WindowsContextMenuService.RawExtensions)
            {
                Assert.NotNull(registry.GetValue(RegistryRoot.CurrentUser, appKeyPath + @"\SupportedTypes", ext));
            }

            // Verify ProgID
            Assert.Equal("Camera RAW & DNG Image", registry.GetValue(RegistryRoot.CurrentUser, @"Software\Classes\Fujifier.RAW", null)?.ToString());
            Assert.NotNull(registry.GetValue(RegistryRoot.CurrentUser, @"Software\Classes\Fujifier.RAW\shell\open\command", null));

            // Verify OpenWithList / OpenWithProgids links for .arw
            Assert.NotNull(registry.FindKey(RegistryRoot.CurrentUser, $@"Software\Classes\.arw\OpenWithList\{exeName}"));
            Assert.NotNull(registry.GetValue(RegistryRoot.CurrentUser, @"Software\Classes\.arw\OpenWithProgids", "Fujifier.RAW"));
            Assert.NotNull(registry.FindKey(RegistryRoot.CurrentUser, $@"Software\Classes\SystemFileAssociations\.arw\OpenWithList\{exeName}"));
            Assert.NotNull(registry.GetValue(RegistryRoot.CurrentUser, @"Software\Classes\SystemFileAssociations\.arw\OpenWithProgids", "Fujifier.RAW"));

            // Seed stale machine-level entries: unregistering must clean HKLM too.
            using (var hklmApp = registry.CreateSubKey(RegistryRoot.LocalMachine, appKeyPath, true))
            {
                hklmApp!.SetValue(null, "Fujifier");
            }
            using (var hklmProgId = registry.CreateSubKey(RegistryRoot.LocalMachine, @"Software\Classes\Fujifier.RAW", true))
            {
                hklmProgId!.SetValue(null, "Camera RAW & DNG Image");
            }

            bool unregResult = WindowsContextMenuService.UnregisterOpenWith();
            Assert.True(unregResult, "UnregisterOpenWith should succeed");
            Assert.False(WindowsContextMenuService.IsOpenWithRegistered(), "IsOpenWithRegistered should be false after unregistration");

            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, appKeyPath));
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, @"Software\Classes\Fujifier.RAW"));
            Assert.Null(registry.FindKey(RegistryRoot.CurrentUser, $@"Software\Classes\SystemFileAssociations\.arw\OpenWithList\{exeName}"));
            Assert.Null(registry.GetValue(RegistryRoot.CurrentUser, @"Software\Classes\.arw\OpenWithProgids", "Fujifier.RAW"));
            Assert.Null(registry.GetValue(RegistryRoot.CurrentUser, @"Software\Classes\SystemFileAssociations\.arw\OpenWithProgids", "Fujifier.RAW"));
            Assert.Null(registry.FindKey(RegistryRoot.LocalMachine, appKeyPath));
            Assert.Null(registry.FindKey(RegistryRoot.LocalMachine, @"Software\Classes\Fujifier.RAW"));
        }

        /// <summary>
        /// Opt-in check that the Win32 provider still round-trips a scratch key when a
        /// real registry is available. It never touches Fujifier's production keys;
        /// set FUJIFIER_REAL_REGISTRY_TESTS=1 to run it.
        /// </summary>
        [Fact]
        public void Win32RegistryProvider_ScratchKeyRoundTrip_WhenExplicitlyEnabled()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return; // Windows-only test
            }
            if (Environment.GetEnvironmentVariable("FUJIFIER_REAL_REGISTRY_TESTS") != "1")
            {
                return; // Opt-in: never touch the real registry by default.
            }

            string scratch = $@"Software\Fujifier\Tests\{Guid.NewGuid():N}";
            try
            {
                using (var key = WindowsContextMenuService.Provider.CreateSubKey(RegistryRoot.CurrentUser, scratch, true))
                {
                    Assert.NotNull(key);
                    key!.SetValue("StringValue", "hello");
                    key.SetValue("DwordValue", 42, RegistryValueType.DWord);
                }

                using (var key = WindowsContextMenuService.Provider.OpenSubKey(RegistryRoot.CurrentUser, scratch, true))
                {
                    Assert.NotNull(key);
                    Assert.Equal("hello", key!.GetValue("StringValue")?.ToString());
                    Assert.Equal(42, Assert.IsType<int>(key.GetValue("DwordValue")));
                }

                using (var key = WindowsContextMenuService.Provider.OpenSubKey(RegistryRoot.CurrentUser, scratch, true))
                {
                    Assert.NotNull(key);
                    key!.DeleteValue("StringValue");
                    Assert.Null(key.GetValue("StringValue"));
                }

                WindowsContextMenuService.Provider.DeleteSubKeyTree(RegistryRoot.CurrentUser, scratch, throwOnMissingSubKey: false);
                Assert.Null(WindowsContextMenuService.Provider.OpenSubKey(RegistryRoot.CurrentUser, scratch));
            }
            finally
            {
                WindowsContextMenuService.Provider.DeleteSubKeyTree(RegistryRoot.CurrentUser, scratch, throwOnMissingSubKey: false);
            }
        }

        [Fact]
        public void MainViewModel_MacAndWindowsCaptionButtons_Behavior()
        {
            var settings = new MockSettingsService();
            var vm = new ViewModels.MainViewModel(settingsService: settings);

            // Default IsWindowActive is true
            Assert.True(vm.IsWindowActive);

            bool propChanged = false;
            vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(ViewModels.MainViewModel.IsWindowActive))
                {
                    propChanged = true;
                }
            };

            vm.IsWindowActive = false;
            Assert.False(vm.IsWindowActive);
            Assert.True(propChanged);

            // macOS simulation vs Windows
            var prevSim = Environment.GetEnvironmentVariable("FUJIFIER_SIMULATE_MACOS");
            try
            {
                Environment.SetEnvironmentVariable("FUJIFIER_SIMULATE_MACOS", "1");
                Assert.True(vm.IsMacOS);
                // On macOS, native traffic lights are rendered by AppKit (WindowDecorations="Full"),
                // so custom XAML caption buttons are disabled to avoid duplicate superposed buttons.
                Assert.False(vm.ShowMacCaptionButtons);
                Assert.False(vm.ShowWindowsCaptionButtons);
                Assert.Equal(new Avalonia.Thickness(16, 0, 0, 0), vm.TitleBarLogoMargin);

                Environment.SetEnvironmentVariable("FUJIFIER_SIMULATE_MACOS", null);
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    Assert.False(vm.IsMacOS);
                    Assert.False(vm.ShowMacCaptionButtons);
                    // On Windows, native window caption buttons are rendered by DWM (WindowDecorations="Full"),
                    // so custom XAML caption buttons are disabled to avoid duplicate superposed buttons.
                    Assert.False(vm.ShowWindowsCaptionButtons);
                    Assert.Equal(new Avalonia.Thickness(16, 0, 0, 0), vm.TitleBarLogoMargin);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("FUJIFIER_SIMULATE_MACOS", prevSim);
            }
        }

        [Fact]
        public async Task QuickProcessViewModel_OptionsMode_ShouldManageOptionsAndSave()
        {
            var settings = new MockSettingsService();
            settings.Settings.EnableCaptureOneMode = true;
            settings.Settings.ConversionTargetMode = "Lightroom";
            settings.Settings.BackupOriginalFile = true;
            settings.Settings.CustomOutputFolder = null;

            var vm = new ViewModels.QuickProcessViewModel(
                initialFiles: new[] { "file1.arw", "file2.arw" },
                showOptions: true,
                settingsService: settings);

            Assert.True(vm.IsConfiguringOptions);
            Assert.True(vm.IsCaptureOneModeUnlocked);
            Assert.False(vm.IsCaptureOneModeSelected);
            Assert.True(vm.IsLightroomModeSelected);
            Assert.False(vm.HasCustomOutputFolder);

            // Switch to Capture One mode
            vm.SelectCaptureOneModeCommand.Execute(null);
            Assert.True(vm.IsCaptureOneModeSelected);
            Assert.False(vm.IsLightroomModeSelected);

            // Change custom output folder
            vm.OutputFolderPath = @"C:\CustomExport";
            Assert.True(vm.HasCustomOutputFolder);
            Assert.Equal(@"C:\CustomExport", vm.FormattedOutputFolderPath);

            // Change backup and suffix
            vm.BackupOriginalFile = false;
            vm.AppendSuffix = true;
            vm.Suffix = "_fuji";

            // Execute StartConversionCommand
            await (vm.StartConversionCommand as CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)!.ExecuteAsync(null);

            // Options should now be false (progress view active)
            Assert.False(vm.IsConfiguringOptions);

            // Settings should be persisted
            Assert.Equal("CaptureOne", settings.Settings.ConversionTargetMode);
            Assert.Equal(@"C:\CustomExport", settings.Settings.CustomOutputFolder);
            Assert.False(settings.Settings.BackupOriginalFile);
            Assert.True(settings.Settings.AppendSuffix);
            Assert.Equal("_fuji", settings.Settings.Suffix);
        }

        [Fact]
        public void QuickProcessViewModel_ConvertWithPrevious_ShouldStartImmediatelyWithoutOptions()
        {
            var settings = new MockSettingsService();
            settings.Settings.EnableCaptureOneMode = false;
            settings.Settings.CustomOutputFolder = @"C:\SavedDir";

            var vm = new ViewModels.QuickProcessViewModel(
                initialFiles: new[] { "file1.arw" },
                showOptions: false,
                settingsService: settings);

            Assert.False(vm.IsConfiguringOptions);
            Assert.False(vm.IsCaptureOneModeUnlocked);
            Assert.True(vm.HasCustomOutputFolder);
            Assert.Equal(@"C:\SavedDir", vm.OutputFolderPath);
        }

        [Fact]
        public void QuickProcess_ShouldNotIncludeOpenInLightroomOption()
        {
            // Verify QuickProcessViewModel does not have an AutoOpenInLightroom or ShowOpenInLightroom property
            var vmType = typeof(ViewModels.QuickProcessViewModel);
            Assert.Null(vmType.GetProperty("AutoOpenInLightroom"));
            Assert.Null(vmType.GetProperty("ShowOpenInLightroom"));

            // Verify QuickProcessWindow.axaml does not contain OpenInLightroom binding or loc
            string axamlPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Fujify", "Views", "QuickProcessWindow.axaml");
            if (File.Exists(axamlPath))
            {
                string axamlContent = File.ReadAllText(axamlPath);
                Assert.DoesNotContain("OpenInLightroom", axamlContent);
            }
        }
    }
}
