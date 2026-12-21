using System;
using System.IO;
using System.Threading.Tasks;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class BackNavigationTests : IClassFixture<GcAfterClassFixture>
    {
        [Fact]
        public void HandleBackAction_WhenPreferencesModalOpen_ClosesPreferencesAndReturnsTrue()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.ShowPreferencesModal();

            Assert.True(vm.IsPreferencesModal, "Preferences modal should be open.");

            bool handled = vm.HandleBackAction();

            Assert.True(handled, "HandleBackAction should return true when closing Settings view.");
            Assert.False(vm.IsPreferencesModal, "Preferences modal should now be closed.");
            Assert.False(vm.IsModalOpen, "No modal should remain open.");
        }

        [Fact]
        public void HandleBackAction_InASettingsSection_PopsToTheListBeforeClosingPreferences()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.ShowPreferencesModal();
            vm.Preferences!.OpenSection(PreferencesTab.Camera);

            Assert.True(vm.IsPreferencesModal);
            Assert.True(vm.Preferences.IsSectionDetailOpen);

            Assert.True(vm.HandleBackAction());
            Assert.True(vm.IsPreferencesModal, "Back from a section must return to the list, not close settings.");
            Assert.False(vm.Preferences.IsSectionDetailOpen);

            Assert.True(vm.HandleBackAction());
            Assert.False(vm.IsPreferencesModal);
            Assert.False(vm.IsModalOpen);
        }

        [Fact]
        public void ShowPreferencesModal_WithASectionId_LandsOnThatSection()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());

            vm.ShowPreferencesModal("editor");

            Assert.True(vm.IsPreferencesModal);
            Assert.True(vm.Preferences!.IsSectionDetailOpen);
            Assert.Equal(PreferencesTab.Editor, vm.Preferences.SelectedTab);
            Assert.Equal(vm.Preferences.CurrentSectionTitle, vm.Preferences.HeaderTitle);

            // A normal reopen always starts on the section list again.
            vm.HandleBackAction();
            vm.HandleBackAction();
            vm.ShowPreferencesModal();
            Assert.True(vm.Preferences.IsSectionListVisible);
        }

        [Fact]
        public void HandleBackAction_WhenAboutModalOpen_ClosesAboutAndReturnsTrue()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.ShowAboutModal();

            Assert.True(vm.IsAboutModal, "About modal should be open.");

            bool handled = vm.HandleBackAction();

            Assert.True(handled, "HandleBackAction should return true when closing About view.");
            Assert.False(vm.IsAboutModal, "About modal should now be closed.");
            Assert.False(vm.IsModalOpen, "No modal should remain open.");
        }

        [Fact]
        public void HandleBackAction_WhenAboutOpenedFromSettings_ReturnsToSettings()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.ShowPreferencesModal();
            Assert.True(vm.IsPreferencesModal, "Settings should be open first.");

            vm.ShowAboutModal();
            Assert.True(vm.IsAboutModal, "About should be layered over Settings.");
            Assert.False(vm.IsPreferencesModal, "Settings is hidden while About is shown.");

            bool handled = vm.HandleBackAction();

            Assert.True(handled);
            Assert.False(vm.IsAboutModal);
            Assert.True(vm.IsPreferencesModal, "Back from About must return to Settings, not the main screen.");
            Assert.True(vm.IsModalOpen);

            // The next Back closes Settings for real.
            Assert.True(vm.HandleBackAction());
            Assert.False(vm.IsModalOpen, "The second Back should close Settings.");
        }

        [Fact]
        public void HandleBackAction_WhenOnMainViewWithNothingOpen_ReturnsFalse()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.CloseModal();
            vm.IsMobileSidebarOpen = false;
            vm.IsMobileAddMenuOpen = false;

            bool handled = vm.HandleBackAction();

            Assert.False(handled, "HandleBackAction should return false on the root main screen so app can prompt exit confirmation.");
        }

        [Fact]
        public void HandleBackAction_WhenExitConfirmationModalOpen_DismissesConfirmationAndReturnsTrue()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            var task = vm.ShowConfirmationModalAsync("Exit Fujifier", "Are you sure?");

            Assert.True(vm.IsConfirmationModal, "Confirmation modal should be open.");

            bool handled = vm.HandleBackAction();

            Assert.True(handled, "HandleBackAction should return true when dismissing an open confirmation dialog.");
            Assert.False(vm.IsConfirmationModal, "Confirmation modal should be dismissed.");
            Assert.False(vm.IsModalOpen, "Modal should be closed.");
        }

        [Fact]
        public void HandleBackAction_WhenDrawerOrAddMenuOpen_ClosesThemAndReturnsTrue()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());

            // Mobile sidebar (options drawer)
            vm.IsMobileSidebarOpen = true;
            bool handledDrawer = vm.HandleBackAction();
            Assert.True(handledDrawer);
            Assert.False(vm.IsMobileSidebarOpen);

            // Mobile add menu (FAB)
            vm.IsMobileAddMenuOpen = true;
            bool handledAddMenu = vm.HandleBackAction();
            Assert.True(handledAddMenu);
            Assert.False(vm.IsMobileAddMenuOpen);

            // Multi-select mode
            vm.IsMultiSelectMode = true;
            bool handledMulti = vm.HandleBackAction();
            Assert.True(handledMulti);
            Assert.False(vm.IsMultiSelectMode);
        }

        [Fact]
        public void HandleBackAction_WithCameraOptionsSheetOpen_DismissesSheetBeforeClosingCamera()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.UpdateLayoutMode(390, 844);
            vm.SelectCameraModeCommand.Execute(null);
            vm.Camera.IsCameraOptionsOpen = true;

            Assert.True(vm.IsCameraActive);
            Assert.True(vm.Camera.IsCameraOptionsOpen);

            // The modal options sheet consumes Back; the viewfinder stays active.
            Assert.True(vm.HandleBackAction());
            Assert.False(vm.Camera.IsCameraOptionsOpen);
            Assert.True(vm.IsCameraActive);

            // The next Back leaves the camera as before, and the long-lived camera VM must not
            // remember the sheet for the next session.
            Assert.True(vm.HandleBackAction());
            Assert.False(vm.IsCameraActive);
            Assert.False(vm.Camera.IsCameraOptionsOpen);
        }

        [Fact]
        public void CameraSessionStop_ResetsTheOptionsSheetState()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.UpdateLayoutMode(390, 844);
            vm.SelectCameraModeCommand.Execute(null);
            vm.Camera.IsCameraOptionsOpen = true;

            vm.CloseCameraModeCommand.Execute(null);

            Assert.False(vm.IsCameraActive);
            Assert.False(vm.Camera.IsCameraOptionsOpen);
        }

        [Fact]
        public void HandleBackAction_WithLibraryViewerOpen_ClosesTheViewerBeforeTheLibrary()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.UpdateLayoutMode(390, 844);
            vm.SelectLibraryModeCommand.Execute(null);
            vm.Library.FilteredPhotos.Add(new LibraryPhotoItem(
                Path.Combine(Path.GetTempPath(), "FUJI_0001.RAF"), 1024, hasCatalogEdits: false));
            vm.Library.Viewer.OpenAt(0);

            Assert.True(vm.Library.Viewer.IsOpen);
            Assert.True(vm.IsLibraryOpen);

            Assert.True(vm.HandleBackAction());
            Assert.False(vm.Library.Viewer.IsOpen);
            Assert.True(vm.IsLibraryOpen, "The first Back closes the viewer, not the Library.");

            Assert.True(vm.HandleBackAction());
            Assert.False(vm.IsLibraryOpen);
        }

        [Fact]
        public void HandleBackAction_WithConfirmationOverTheViewer_DismissesTheConfirmationFirst()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            vm.UpdateLayoutMode(390, 844);
            vm.SelectLibraryModeCommand.Execute(null);
            vm.Library.FilteredPhotos.Add(new LibraryPhotoItem(
                Path.Combine(Path.GetTempPath(), "FUJI_0002.RAF"), 1024, hasCatalogEdits: false));
            vm.Library.Viewer.OpenAt(0);

            var confirmation = vm.ShowConfirmationModalAsync("Delete photo?", "Are you sure?");
            Assert.True(vm.IsConfirmationModal);
            Assert.True(vm.Library.Viewer.IsOpen);

            Assert.True(vm.HandleBackAction());
            Assert.False(vm.IsConfirmationModal, "Back dismisses the dialog above the viewer.");
            Assert.True(vm.Library.Viewer.IsOpen, "The viewer must stay open while the dialog is dismissed.");
            Assert.True(confirmation.IsCompleted);

            Assert.True(vm.HandleBackAction());
            Assert.False(vm.Library.Viewer.IsOpen);
        }
    }
}
