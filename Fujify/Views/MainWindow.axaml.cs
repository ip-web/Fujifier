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
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Fujify.Views
{
    public partial class MainWindow : Window
    {
        private const uint WM_ACTIVATE = 0x0006;
        private const uint WM_NCACTIVATE = 0x0086;

        private const uint WM_SYSCOMMAND = 0x0112;
        private const int SC_MINIMIZE = 0xF020;
        private const int SC_MAXIMIZE = 0xF030;
        private const int SC_RESTORE = 0xF120;

        private const int GWL_STYLE = -16;
        private const int WS_MAXIMIZEBOX = 0x00010000;
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_SYSMENU = 0x00080000;

        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;
        private const uint DWMWA_COLOR_DEFAULT = 0xFFFFFFFF;
        private const int DWMWCP_ROUND = 2;

        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
        private static extern int DwmSetWindowAttributeUint(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

        private static int GetWindowStyle(IntPtr hWnd)
        {
            return IntPtr.Size == 8 ? (int)GetWindowLongPtr64(hWnd, GWL_STYLE) : GetWindowLong32(hWnd, GWL_STYLE);
        }

        private static void SetWindowStyle(IntPtr hWnd, int style)
        {
            if (IntPtr.Size == 8)
                SetWindowLongPtr64(hWnd, GWL_STYLE, (IntPtr)style);
            else
                SetWindowLong32(hWnd, GWL_STYLE, style);
        }



        private Services.ISettingsService? _settingsService;
        private Avalonia.PixelPoint? _lastNormalPosition;
        private Avalonia.Size? _lastNormalSize;
        private bool _isRestoringWindowBounds;
        private bool _closeDisposalStarted;

        public MainWindow()
        {
            InitializeComponent();
            SuppressFullScreenButton();
            Loaded += (s, e) => SuppressFullScreenButton();
            Closing += (_, _) => ViewModels.MainViewModel.Instance?.PhotoEditor.CatalogService.FlushSave();
            PositionChanged += (_, _) => CaptureNormalBounds();
            PropertyChanged += (_, args) =>
            {
                if (args.Property == BoundsProperty || args.Property == WindowStateProperty)
                {
                    CaptureNormalBounds();
                }
            };
            Closing += (_, _) =>
            {
                _settingsService?.FlushPendingSave();
                SaveWindowPlacement();
                ViewModels.MainViewModel.Instance?.PhotoEditor.CatalogService.FlushSave();
            };
            Closing += OnClosingDisposeViewModels;
            Deactivated += (_, _) => _settingsService?.FlushPendingSave();
            if (!App.SupportsMica)
            {
                TransparencyLevelHint = new[] { WindowTransparencyLevel.None };
                Background = null;
            }

            if (OperatingSystem.IsWindows())
            {
                Win32Properties.AddWndProcHookCallback(this, WndProcHook);
                ActualThemeVariantChanged += (s, e) =>
                {
                    var handle = TryGetPlatformHandle()?.Handle;
                    if (handle.HasValue && handle.Value != IntPtr.Zero)
                    {
                        EnsureDwmTransitionsEnabled(handle.Value);
                    }
                };
            }
        }

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);
            SuppressFullScreenButton();
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            SuppressFullScreenButton();
            ClampWindowPositionToAvailableScreens();
            if (OperatingSystem.IsWindows())
            {
                var handle = TryGetPlatformHandle()?.Handle;
                if (handle.HasValue && handle.Value != IntPtr.Zero)
                {
                    EnsureDwmTransitionsEnabled(handle.Value);
                }
            }
        }

        /// <summary>
        /// H2-002: the editor and its engine are owned by this window's view
        /// model. Closing starts their teardown, holds the close until it is
        /// done (bounded), then closes for real; the entry point drains the
        /// same task if the process exits another way.
        /// </summary>
        private async void OnClosingDisposeViewModels(object? sender, WindowClosingEventArgs e)
        {
            if (_closeDisposalStarted)
            {
                return;
            }
            _closeDisposalStarted = true;
            var vm = DataContext as ViewModels.MainViewModel ?? ViewModels.MainViewModel.Instance;
            if (vm == null)
            {
                return;
            }

            e.Cancel = true;
            try
            {
                await App.BeginShutdownDisposal(vm).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex)
            {
                Services.AppLog.Warn("App", "View-model disposal on window close failed", ex);
            }
            Close();
        }

        public void AttachAndRestoreSettings(Services.ISettingsService settingsService)
        {
            _settingsService = settingsService;
            var s = settingsService.Settings;
            if (!s.HasSavedWindowBounds) return;

            _isRestoringWindowBounds = true;
            try
            {
                double minW = Math.Max(380, MinWidth);
                double minH = Math.Max(420, MinHeight);
                if (double.IsFinite(s.WindowWidth) && s.WindowWidth >= minW)
                {
                    Width = s.WindowWidth;
                }
                if (double.IsFinite(s.WindowHeight) && s.WindowHeight >= minH)
                {
                    Height = s.WindowHeight;
                }
                _lastNormalSize = new Avalonia.Size(Width, Height);

                if (s.WindowX.HasValue && s.WindowY.HasValue &&
                    double.IsFinite(s.WindowX.Value) && double.IsFinite(s.WindowY.Value))
                {
                    var pt = new Avalonia.PixelPoint((int)Math.Round(s.WindowX.Value), (int)Math.Round(s.WindowY.Value));
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Position = pt;
                    _lastNormalPosition = pt;
                }

                if (s.WindowIsMaximized)
                {
                    WindowState = WindowState.Maximized;
                }
            }
            finally
            {
                _isRestoringWindowBounds = false;
            }
        }

        private void CaptureNormalBounds()
        {
            if (_isRestoringWindowBounds || WindowState != WindowState.Normal) return;
            if (Bounds.Width >= Math.Max(380, MinWidth) && Bounds.Height >= Math.Max(420, MinHeight))
            {
                _lastNormalSize = Bounds.Size;
                _lastNormalPosition = Position;
            }
        }

        private void ClampWindowPositionToAvailableScreens()
        {
            if (_settingsService?.Settings.HasSavedWindowBounds != true || WindowStartupLocation != WindowStartupLocation.Manual)
            {
                return;
            }

            try
            {
                var screens = Screens?.All;
                if (screens == null || screens.Count == 0) return;

                var screenInfos = new System.Collections.Generic.List<(Avalonia.PixelRect WorkingArea, double Scaling)>(screens.Count);
                var primary = Screens?.Primary ?? screens[0];
                screenInfos.Add((primary.WorkingArea, primary.Scaling));
                foreach (var screen in screens)
                {
                    if (!ReferenceEquals(screen, primary))
                    {
                        screenInfos.Add((screen.WorkingArea, screen.Scaling));
                    }
                }

                var clamped = ResolveClampedWindowPosition(Position, Width, Height, screenInfos);
                if (clamped.HasValue)
                {
                    Position = clamped.Value;
                }
            }
            catch
            {
                // Keep OS-assigned position if screen enumeration isn't available yet
            }
        }

        internal static Avalonia.PixelPoint? ResolveClampedWindowPosition(
            Avalonia.PixelPoint currentPos,
            double logicalWidth,
            double logicalHeight,
            System.Collections.Generic.IReadOnlyList<(Avalonia.PixelRect WorkingArea, double Scaling)> screens)
        {
            if (screens.Count == 0) return null;

            foreach (var (wa, _) in screens)
            {
                if (currentPos.X + 80 >= wa.X && currentPos.X <= wa.Right - 80 &&
                    currentPos.Y + 40 >= wa.Y && currentPos.Y <= wa.Bottom - 40)
                {
                    return null;
                }
            }

            var (primaryWa, rawScale) = screens[0];
            double scale = rawScale > 0 ? rawScale : 1.0;
            int pxW = (int)Math.Round(logicalWidth * scale);
            int pxH = (int)Math.Round(logicalHeight * scale);
            int nx = Math.Max(primaryWa.X, primaryWa.X + (primaryWa.Width - pxW) / 2);
            int ny = Math.Max(primaryWa.Y, primaryWa.Y + (primaryWa.Height - pxH) / 2);
            return new Avalonia.PixelPoint(nx, ny);
        }

        public void SaveWindowPlacement()
        {
            if (_settingsService == null) return;
            var s = _settingsService.Settings;
            bool isMax = WindowState == WindowState.Maximized;
            s.WindowIsMaximized = isMax;

            if (WindowState == WindowState.Normal && Bounds.Width >= Math.Max(380, MinWidth) && Bounds.Height >= Math.Max(420, MinHeight))
            {
                s.WindowWidth = Math.Round(Bounds.Width);
                s.WindowHeight = Math.Round(Bounds.Height);
                s.WindowX = Position.X;
                s.WindowY = Position.Y;
            }
            else
            {
                if (_lastNormalSize.HasValue)
                {
                    s.WindowWidth = Math.Round(_lastNormalSize.Value.Width);
                    s.WindowHeight = Math.Round(_lastNormalSize.Value.Height);
                }
                if (_lastNormalPosition.HasValue)
                {
                    s.WindowX = _lastNormalPosition.Value.X;
                    s.WindowY = _lastNormalPosition.Value.Y;
                }
            }

            s.HasSavedWindowBounds = true;
            _settingsService.Save();
        }

        public void SuppressFullScreenButton()
        {
            try
            {
                var winType = typeof(Window);
                var actionsField = winType.GetField("_allowedWindowActions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (actionsField != null)
                {
                    var current = actionsField.GetValue(this);
                    if (current != null)
                    {
                        int currentVal = (int)current;
                        const int fullscreenMask = 2; // PlatformAllowedWindowActions.Fullscreen
                        if ((currentVal & fullscreenMask) != 0)
                        {
                            int updatedVal = currentVal & ~fullscreenMask;
                            var updatedEnum = Enum.ToObject(actionsField.FieldType, updatedVal);
                            actionsField.SetValue(this, updatedEnum);

                            var onActionsChanged = winType.GetMethod("OnAllowedWindowActionsChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                            onActionsChanged?.Invoke(this, null);
                        }
                    }
                }
            }
            catch
            {
                // Safe fallback
            }

            try
            {
                foreach (var visual in this.GetVisualDescendants())
                {
                    if (visual is Button btn)
                    {
                        if (btn.Name == "PART_FullScreenButton" ||
                            Avalonia.Controls.Chrome.WindowDecorationProperties.GetElementRole(btn) == Avalonia.Input.WindowDecorationsElementRole.FullScreenButton)
                        {
                            btn.IsVisible = false;
                            btn.Width = 0;
                            btn.MaxWidth = 0;
                            btn.Opacity = 0;
                        }
                    }
                }
            }
            catch
            {
                // Safe fallback
            }
        }

        public void EnsureDwmTransitionsEnabled(IntPtr hWnd)
        {
            if (!OperatingSystem.IsWindows() || hWnd == IntPtr.Zero) return;

            try
            {
                int disabled = 0;
                DwmSetWindowAttribute(hWnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, sizeof(int));

                int cornerPreference = DWMWCP_ROUND;
                DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPreference, sizeof(int));

                int darkMode = (ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light) ? 0 : 1;
                DwmSetWindowAttribute(hWnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

                uint captionColor = DWMWA_COLOR_NONE;
                DwmSetWindowAttributeUint(hWnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(uint));

                uint borderColor = DWMWA_COLOR_NONE;
                DwmSetWindowAttributeUint(hWnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(uint));

                int currentStyle = GetWindowStyle(hWnd);
                int desired = WS_MAXIMIZEBOX | WS_MINIMIZEBOX | WS_THICKFRAME | WS_CAPTION | WS_SYSMENU;
                if ((currentStyle & desired) != desired)
                {
                    SetWindowStyle(hWnd, currentStyle | desired);
                }
            }
            catch
            {
                // Ignored on non-supporting configurations
            }
        }

        public void ToggleMaximizeAnimated()
        {
            if (OperatingSystem.IsWindows())
            {
                var handle = TryGetPlatformHandle()?.Handle;
                if (handle.HasValue && handle.Value != IntPtr.Zero)
                {
                    EnsureDwmTransitionsEnabled(handle.Value);
                    if (WindowState == WindowState.Maximized)
                    {
                        SendMessage(handle.Value, WM_SYSCOMMAND, (IntPtr)SC_RESTORE, IntPtr.Zero);
                        return;
                    }
                    else
                    {
                        SendMessage(handle.Value, WM_SYSCOMMAND, (IntPtr)SC_MAXIMIZE, IntPtr.Zero);
                        return;
                    }
                }
            }

            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        public void MinimizeAnimated()
        {
            if (OperatingSystem.IsWindows())
            {
                var handle = TryGetPlatformHandle()?.Handle;
                if (handle.HasValue && handle.Value != IntPtr.Zero)
                {
                    EnsureDwmTransitionsEnabled(handle.Value);
                    SendMessage(handle.Value, WM_SYSCOMMAND, (IntPtr)SC_MINIMIZE, IntPtr.Zero);
                    return;
                }
            }

            WindowState = WindowState.Minimized;
        }

        public static bool IsPointerOverCaptionButtons(int clientX, int clientY, int clientWidth, double scaling, double buttonsWidthDip = 138.0, double buttonsHeightDip = 34.0)
        {
            double scale = scaling > 0 ? scaling : 1.0;
            double buttonsWidthPx = buttonsWidthDip * scale;
            double buttonsHeightPx = buttonsHeightDip * scale;

            return clientX >= (clientWidth - buttonsWidthPx) &&
                   clientX <= clientWidth + 30 &&
                   clientY >= -30 &&
                   clientY <= buttonsHeightPx;
        }

        private IntPtr WndProcHook(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_NCACTIVATE || msg == WM_ACTIVATE)
            {
                EnsureDwmTransitionsEnabled(hWnd);
            }

            return IntPtr.Zero;
        }
    }
}
