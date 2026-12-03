using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class ObsidianGlassMobileUiTests : IClassFixture<GcAfterClassFixture>
    {
        [Fact]
        public void PhoneLayout_BottomPillNavRoutesBetweenConvertLibraryEditorAndCamera()
        {
            var vm = new MainViewModel();
            vm.UpdateLayoutMode(390, 844); // Mobile breakpoint (< 650)

            Assert.True(vm.IsPhoneLayout);
            Assert.True(vm.Library.IsPhoneMode);
            Assert.False(vm.Library.IsDesktopSidebarMode);

            // 1. Convert
            vm.SelectBatchModeCommand.Execute(null);
            Assert.True(vm.ShowPhoneConvertScreen);
            Assert.False(vm.ShowPhoneLibraryScreen);
            Assert.False(vm.ShowPhoneEditorScreen);
            Assert.True(vm.IsMobileConvertNavActive);
            Assert.True(vm.ShowPhoneFloatingNav);

            // 2. Library
            vm.SelectLibraryModeCommand.Execute(null);
            Assert.True(vm.ShowPhoneLibraryScreen);
            Assert.False(vm.ShowPhoneConvertScreen);
            Assert.False(vm.ShowPhoneEditorScreen);
            Assert.True(vm.IsMobileLibraryNavActive);
            Assert.True(vm.ShowPhoneFloatingNav);

            // 3. Editor
            vm.SelectEditorModeCommand.Execute(null);
            Assert.True(vm.ShowPhoneEditorScreen);
            Assert.False(vm.ShowPhoneLibraryScreen);
            Assert.False(vm.ShowPhoneConvertScreen);
            Assert.True(vm.IsMobileEditorNavActive);
            Assert.True(vm.ShowPhoneFloatingNav);

            // 4. Camera (auto-hides floating pill navbar)
            vm.SelectCameraModeCommand.Execute(null);
            Assert.True(vm.IsCameraActive);
            Assert.True(vm.IsMobileCameraNavActive);
            Assert.False(vm.ShowPhoneFloatingNav);

            // Closing camera restores floating navbar cleanly
            vm.CloseCameraModeCommand.Execute(null);
            Assert.False(vm.IsCameraActive);
            Assert.True(vm.ShowPhoneFloatingNav);
        }

        [Fact]
        public void PhoneLayout_FloatingNavAutoHidesOnSettingsAboutMultiSelectAndOptionsSheet()
        {
            var vm = new MainViewModel();
            vm.UpdateLayoutMode(390, 844);
            vm.SelectBatchModeCommand.Execute(null);

            Assert.True(vm.ShowPhoneFloatingNav);

            // Settings modal
            vm.ShowPreferencesModal();
            Assert.False(vm.ShowPhoneFloatingNav);
            vm.CloseModal();
            Assert.True(vm.ShowPhoneFloatingNav);

            // About modal
            vm.ShowAboutModal();
            Assert.False(vm.ShowPhoneFloatingNav);
            vm.CloseModal();
            Assert.True(vm.ShowPhoneFloatingNav);

            // Multi-select mode
            vm.IsMultiSelectMode = true;
            Assert.False(vm.ShowPhoneFloatingNav);
            vm.ExitMultiSelectMode();
            Assert.True(vm.ShowPhoneFloatingNav);

            // Options bottom sheet
            vm.IsMobileSidebarOpen = true;
            Assert.False(vm.ShowPhoneFloatingNav);
            vm.IsMobileSidebarOpen = false;
            Assert.True(vm.ShowPhoneFloatingNav);
        }

        [Fact]
        public void DesktopLayout_PreservesSidebarLibraryAndHidesPhoneFloatingNav()
        {
            var vm = new MainViewModel();
            vm.UpdateLayoutMode(1280, 800);

            Assert.False(vm.IsPhoneLayout);
            Assert.True(vm.IsTabletOrDesktopLayout);
            Assert.False(vm.Library.IsPhoneMode);
            Assert.True(vm.Library.IsDesktopSidebarMode);
            Assert.False(vm.ShowPhoneFloatingNav);

            // Toggling Library on desktop leaves Convert/Editor screens active alongside the sidebar
            vm.SelectBatchModeCommand.Execute(null);
            vm.ToggleLibraryCommand.Execute(null);
            Assert.True(vm.IsLibraryOpen);
            Assert.False(vm.ShowPhoneLibraryScreen);
            Assert.False(vm.IsPhotoEditorActive);
        }

        [Fact]
        public void HandleBackAction_ClosesPhoneLibraryAndEditorPopoverBeforeExiting()
        {
            var vm = new MainViewModel();
            vm.UpdateLayoutMode(390, 844);

            vm.SelectEditorModeCommand.Execute(null);
            vm.PhotoEditor.IsMobileOverflowOpen = true;
            Assert.True(vm.HandleBackAction());
            Assert.False(vm.PhotoEditor.IsMobileOverflowOpen);

            vm.SelectLibraryModeCommand.Execute(null);
            Assert.True(vm.IsLibraryOpen);
            Assert.True(vm.HandleBackAction());
            Assert.False(vm.IsLibraryOpen);
        }

        [Fact]
        public void GpuPipeline_SupportsHardwareContext_ReturnsFalseForNullGrContext()
        {
            var pipeline = new GpuPhotoRenderPipeline();
            Assert.False(pipeline.SupportsHardwareContext(null));
        }

        [Fact]
        public void PhotoEditor_MobileDisplayLongEdge_CapsWithinMobileBudget()
        {
            var editor = new MainViewModel().PhotoEditor;
            editor.SetViewportPhysicalSize(3200, 2400);

            editor.IsMobileLayout = true;
            Assert.Equal(1800, editor.GetDisplayTargetLongEdge());

            editor.IsMobileLayout = false;
            Assert.Equal(3200, editor.GetDisplayTargetLongEdge());
        }

        [Fact]
        public void PhotoEditor_SetHardwareGpuAvailable_UpdatesFallbackCleanly()
        {
            var editor = new MainViewModel().PhotoEditor;
            editor.SetHardwareGpuAvailable(true);
            editor.SetHardwareGpuAvailable(false);
            Assert.False(editor.IsSkiaGpuOverlayActive);
        }

        [Fact]
        public void PhoneHeaderBar_HidesInMobileEditor_AndShowsInConvertAndLibrary()
        {
            var vm = new MainViewModel();
            vm.IsPhoneLayout = true;

            vm.SelectBatchModeCommand.Execute(null);
            Assert.True(vm.ShowPhoneHeaderBar);

            vm.SelectLibraryModeCommand.Execute(null);
            Assert.True(vm.ShowPhoneHeaderBar);

            vm.SelectEditorModeCommand.Execute(null);
            Assert.False(vm.ShowPhoneHeaderBar);
        }

        [Fact]
        public void MobileCurveEditor_TogglesDedicatedOverlay_AndBackClosesIt()
        {
            var vm = new MainViewModel();
            vm.IsPhoneLayout = true;
            vm.SelectEditorModeCommand.Execute(null);

            var editor = vm.PhotoEditor;
            editor.IsMobileLayout = true;

            Assert.False(editor.IsInlineToneCurveVisible);
            Assert.False(editor.IsMobileCurveEditorOpen);

            // Guarded when no photo is loaded
            editor.OpenMobileCurveEditorCommand.Execute(null);
            Assert.False(editor.IsMobileCurveEditorOpen);

            // When opened on mobile, hides inspector drawer & filmstrip, and Back closes it cleanly
            editor.IsMobileDrawerOpen = true;
            Assert.True(editor.IsInspectorContainerVisible);
            editor.IsMobileCurveEditorOpen = true;
            Assert.False(editor.IsInspectorContainerVisible);
            Assert.False(editor.IsFilmstripBarVisible);

            Assert.True(vm.HandleBackAction());
            Assert.False(editor.IsMobileCurveEditorOpen);

            editor.IsMobileLayout = false;
            Assert.True(editor.IsInlineToneCurveVisible);
        }
    }
}
