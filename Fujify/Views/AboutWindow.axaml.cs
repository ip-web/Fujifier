using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Fujify.Views
{
    public partial class AboutWindow : Window
    {
        public AboutWindow()
        {
            InitializeComponent();
            Common.NativeWindowHelper.ConfigureDialogWindow(this);
        }

        private void Close_Click(object? sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Website_Click(object? sender, RoutedEventArgs e)
        {
            Common.CrossPlatformLauncher.OpenUrl("https://fujifier.cc");
        }

        private void GitHub_Click(object? sender, RoutedEventArgs e)
        {
            Common.CrossPlatformLauncher.OpenUrl("https://github.com/ip-web/Fujify");
        }

        private async void Releases_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                // Resolve the app's in-process settings instance when the head wired one,
                // so checking for updates does not load/save settings.json a second time.
                var updateService = new Services.UpdateService(Services.SettingsService.Shared);
                var result = await updateService.CheckForUpdateAsync(force: true);
                if (result.IsUpdateAvailable && result.UpdateInfo != null)
                {
                    await UpdateDialog.ShowUpdateDialogAsync(this, result.UpdateInfo, updateService);
                }
                else
                {
                    Common.CrossPlatformLauncher.OpenUrl("https://github.com/ip-web/Fujify/releases");
                }
            }
            catch
            {
                Common.CrossPlatformLauncher.OpenUrl("https://github.com/ip-web/Fujify/releases");
            }
        }

        private void Window_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is Button || (e.Source is Avalonia.Visual visual && visual.FindAncestorOfType<Button>() != null))
            {
                return;
            }

            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        }
    }
}
