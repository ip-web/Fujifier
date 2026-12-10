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
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Fujify.Controls;
using Fujify.Services.Camera;
using Fujify.ViewModels;

namespace Fujify.Views
{
    public partial class PhotoCameraView : UserControl
    {
        private const string LandscapeLayoutClass = "landscape";

        private Panel? _gpuViewfinderSlot;
        private CameraHudRotationHost? _hudHost;
        private Grid? _hudOverlayGrid;
        private Grid? _viewfinderRootGrid;
        private Grid? _viewfinderFrameSlot;
        private Grid? _previewOverlayBox;
        private Panel? _viewfinderTouchLayer;
        private Grid? _hudTopBar;
        private LayoutTransformControl? _centerPanelsHost;
        private StackPanel? _shutterDeck;
        private ScrollViewer? _lutRailHost;
        private Grid? _optionsHost;
        private Border? _optionsSheetPanel;
        private ScrollViewer? _optionsScrollViewer;
        private Border? _toastHost;
        private Button? _shutterButton;
        private PhotoCameraViewModel? _attachedVm;

        private bool _isLandscapeLayout;
        private bool _hasSafeAreaInsets;
        private double _safeAreaLeft;
        private double _safeAreaTop;
        private double _safeAreaRight;
        private double _safeAreaBottom;
        private double _hudPadLeft = 12;
        private double _hudPadTop = 8;
        private double _hudPadRight = 12;
        private double _hudPadBottom = 14;

        private readonly Dictionary<int, Point> _activePointers = new();
        private double _pinchStartDistance;
        private float _pinchStartZoom = 1.0f;
        private bool _isMultiPointerPinching;

        private DispatcherTimer? _burstHoldTimer;
        private bool _isBurstHoldHandled;

        public PhotoCameraView()
        {
            InitializeComponent();
            _gpuViewfinderSlot = this.FindControl<Panel>("GpuViewfinderSlot");
            _hudHost = this.FindControl<CameraHudRotationHost>("CameraHudRotationHost");
            _hudOverlayGrid = this.FindControl<Grid>("CameraHudOverlayGrid");
            _viewfinderRootGrid = this.FindControl<Grid>("ViewfinderRootGrid");
            _viewfinderFrameSlot = this.FindControl<Grid>("ViewfinderFrameSlot");
            _previewOverlayBox = this.FindControl<Grid>("PreviewOverlayBox");
            _viewfinderTouchLayer = this.FindControl<Panel>("ViewfinderTouchLayer");
            _hudTopBar = this.FindControl<Grid>("CameraHudTopBar");
            _centerPanelsHost = this.FindControl<LayoutTransformControl>("CameraCenterPanelsHost");
            _shutterDeck = this.FindControl<StackPanel>("CameraShutterDeck");
            _lutRailHost = this.FindControl<ScrollViewer>("CameraLutRailHost");
            _shutterButton = this.FindControl<Button>("ShutterButton");
            _optionsHost = this.FindControl<Grid>("CameraOptionsHost");
            _optionsSheetPanel = this.FindControl<Border>("CameraOptionsSheetPanel");
            _optionsScrollViewer = this.FindControl<ScrollViewer>("CameraOptionsScrollViewer");
            _toastHost = this.FindControl<Border>("CameraToastHost");

            if (_optionsHost != null)
            {
                _optionsHost.PointerPressed += OnOptionsBackdropPointerPressed;
            }

            if (_viewfinderRootGrid != null)
            {
                _viewfinderRootGrid.SizeChanged += (_, _) => UpdatePreviewOverlayBounds();
            }

            // The screen-space rail sits inboard of the shutter deck and the landscape sheet cap is
            // derived from the measured bar/deck strips; refresh both whenever those re-measure.
            if (_hudTopBar != null) _hudTopBar.SizeChanged += (_, _) => UpdateScreenSpaceChrome();
            if (_shutterDeck != null) _shutterDeck.SizeChanged += (_, _) => UpdateScreenSpaceChrome();
            if (_lutRailHost != null) _lutRailHost.SizeChanged += (_, _) => UpdateScreenSpaceChrome();

            SizeChanged += OnViewSizeChanged;
            AttachPinchZoomHandlers();
            AttachShutterBurstGesture();
            TouchSliderScrollGuard.Attach(this);
        }

        /// <summary>Plain bounds-based orientation detection: the platform heads already allow rotation and
        /// no orientation is forced. Both dimensions must be measured before the layout can be chosen.
        /// The class goes on the HUD grid (a descendant of this view) because Avalonia cannot match a style
        /// host as the ancestor of its own descendant selectors; the options sheet lives outside the HUD
        /// and carries its own class.</summary>
        private void OnViewSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            UpdateOrientationLayout(force: false);
            UpdateScreenSpaceChrome();
        }

        private void UpdateOrientationLayout(bool force)
        {
            double width = Bounds.Width;
            double height = Bounds.Height;
            if (width <= 0 || height <= 0) return;

            bool isLandscape = CameraHudLayout.IsLandscape(width, height);
            if (!force && isLandscape == _isLandscapeLayout) return;

            _isLandscapeLayout = isLandscape;
            StyledElement styleHost = _hudOverlayGrid ?? (StyledElement)this;
            styleHost.Classes.Set(LandscapeLayoutClass, isLandscape);
            _optionsHost?.Classes.Set(LandscapeLayoutClass, isLandscape);
            if (_hudHost != null)
            {
                // Layout-aware rotation: the host measures the HUD at portrait bounds and rotates it
                // -90 degrees (counter-clockwise) over the window, so the rotated overlay covers the
                // window exactly. Portrait clears the rotation.
                _hudHost.IsRotated = isLandscape;
            }
            if (_attachedVm != null)
            {
                _attachedVm.IsLandscapeLayout = isLandscape;
                // The activity already re-reads the display on its configuration change; this second
                // pass runs after the new bounds are measured, when the platform rotation is current.
                _attachedVm.RefreshCameraOrientation();
            }
            ApplyLayoutInsets();
            ApplyOptionsSheetChrome();
            UpdatePreviewOverlayBounds();
        }

        private void AttachPinchZoomHandlers()
        {
            if (_viewfinderTouchLayer == null) return;

            _viewfinderTouchLayer.AddHandler(InputElement.PointerPressedEvent, OnViewfinderPointerPressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _viewfinderTouchLayer.AddHandler(InputElement.PointerMovedEvent, OnViewfinderPointerMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _viewfinderTouchLayer.AddHandler(InputElement.PointerReleasedEvent, OnViewfinderPointerReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _viewfinderTouchLayer.AddHandler(InputElement.PointerCaptureLostEvent, OnViewfinderPointerCaptureLost, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        }

        private void AttachShutterBurstGesture()
        {
            if (_shutterButton == null) return;

            _shutterButton.AddHandler(InputElement.PointerPressedEvent, OnShutterPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            _shutterButton.AddHandler(InputElement.PointerReleasedEvent, OnShutterPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            _shutterButton.AddHandler(InputElement.PointerCaptureLostEvent, OnShutterPointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        private void OnShutterPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_attachedVm == null || !_attachedVm.SupportsJpegBurst || !_attachedVm.IsPhotoMode) return;

            _isBurstHoldHandled = false;
            if (_burstHoldTimer == null)
            {
                _burstHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
                _burstHoldTimer.Tick += (_, _) =>
                {
                    _burstHoldTimer?.Stop();
                    if (_attachedVm == null || !_attachedVm.IsPhotoMode || _isMultiPointerPinching) return;
                    var command = _attachedVm.StartBurstCommand;
                    if (!command.CanExecute(null)) return;
                    _isBurstHoldHandled = true;
                    command.Execute(null);
                };
            }
            else
            {
                _burstHoldTimer.Stop();
            }
            _burstHoldTimer.Start();
        }

        private void OnShutterPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            _burstHoldTimer?.Stop();
            if (!_isBurstHoldHandled) return;
            _isBurstHoldHandled = false;
            _attachedVm?.StopBurst();
            e.Handled = true;
        }

        private void OnShutterPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            _burstHoldTimer?.Stop();
            if (!_isBurstHoldHandled) return;
            _isBurstHoldHandled = false;
            _attachedVm?.StopBurst();
        }

        /// <summary>Backdrop dismissal for the options sheet. The sheet itself stays undimmed (no scrim);
        /// a tap in the empty area around it dismisses, while taps that land on the sheet are handled
        /// by its controls and never treated as a dismiss.</summary>
        private void OnOptionsBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, _optionsHost)) return;

            var vm = _attachedVm;
            if (vm == null) return;

            if (vm.CloseCameraOptionsCommand.CanExecute(null))
            {
                vm.CloseCameraOptionsCommand.Execute(null);
            }
            e.Handled = true;
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            // Re-apply the cached orientation: the view can be detached and re-attached without resizing.
            UpdateOrientationLayout(force: true);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _activePointers.Clear();
            _burstHoldTimer?.Stop();
            if (_isBurstHoldHandled)
            {
                _isBurstHoldHandled = false;
                _attachedVm?.StopBurst();
            }
            if (_isMultiPointerPinching)
            {
                _isMultiPointerPinching = false;
                _attachedVm?.EndPinchZoom();
            }
            // The orientation describes this view's rendered layout, so it must not linger on the VM.
            if (_attachedVm != null)
            {
                _attachedVm.IsLandscapeLayout = false;
            }
            // Drop the volume-key bridge so the activity stops routing keys to a detached screen.
            CameraVolumeShutterBridge.TryTriggerShutter = null;
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            _burstHoldTimer?.Stop();
            _isBurstHoldHandled = false;
            if (_attachedVm != null)
            {
                _attachedVm.PropertyChanged -= OnViewModelPropertyChanged;
            }
            _attachedVm = DataContext as PhotoCameraViewModel;
            if (_attachedVm != null)
            {
                _attachedVm.PropertyChanged += OnViewModelPropertyChanged;
                _attachedVm.IsLandscapeLayout = _isLandscapeLayout;
            }
            // Android's activity forwards volume keys through this bridge only while the camera
            // screen is attached, so other workspaces never lose their volume control.
            CameraVolumeShutterBridge.TryTriggerShutter = _attachedVm != null
                ? new Func<bool>(_attachedVm.TryCaptureFromVolumeKey)
                : null;
            UpdatePreviewOverlayBounds();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PhotoCameraViewModel.PreviewFrameWidth)
                or nameof(PhotoCameraViewModel.PreviewFrameHeight)
                or nameof(PhotoCameraViewModel.AspectRatio))
            {
                UpdatePreviewOverlayBounds();
            }
        }

        private void UpdatePreviewOverlayBounds()
        {
            if (_viewfinderRootGrid == null || _previewOverlayBox == null) return;
            double cw = _viewfinderRootGrid.Bounds.Width;
            double ch = _viewfinderRootGrid.Bounds.Height;
            if (cw <= 0 || ch <= 0) return;

            int fw = _attachedVm?.PreviewFrameWidth ?? 1080;
            int fh = _attachedVm?.PreviewFrameHeight ?? 1440;
            string aspect = _attachedVm?.AspectRatio ?? CameraAspectRatio.Standard43;

            if (_isLandscapeLayout)
            {
                // Landscape: the live preview box is the selected aspect fitted inside the window
                // (letterbox/pillarbox), never full-bleed and never centre-cropped; the GL surface
                // fills the box and the framing overlays ride on it.
                var (w, h) = CameraHudLayout.ComputeViewfinderFitSize(cw, ch, fw, fh, aspect);
                if (_viewfinderFrameSlot != null)
                {
                    _viewfinderFrameSlot.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
                    _viewfinderFrameSlot.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                    _viewfinderFrameSlot.Width = w;
                    _viewfinderFrameSlot.Height = h;
                }
                _previewOverlayBox.Width = w;
                _previewOverlayBox.Height = h;
                return;
            }

            // Portrait: unchanged full-bleed host; the framing overlay is the capture crop (when
            // one is set) aspect-fitted inside the window.
            if (_viewfinderFrameSlot != null)
            {
                _viewfinderFrameSlot.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                _viewfinderFrameSlot.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
                _viewfinderFrameSlot.Width = double.NaN;
                _viewfinderFrameSlot.Height = double.NaN;
            }

            bool cropped = _attachedVm?.IsAspectCropped ?? false;
            if (cropped)
            {
                var (cropW, cropH) = CameraAspectRatio.ComputeCropSize(fw, fh, aspect);
                fw = cropW;
                fh = cropH;
            }

            var (portraitW, portraitH) = CameraZoomHelper.ComputeAspectFitSize(cw, ch, fw, fh);
            _previewOverlayBox.Width = portraitW;
            _previewOverlayBox.Height = portraitH;
        }

        private void OnViewfinderPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_viewfinderTouchLayer == null || _attachedVm == null) return;
            var pt = e.GetPosition(_viewfinderTouchLayer);
            _activePointers[e.Pointer.Id] = pt;

            if (_activePointers.Count >= 2)
            {
                _isMultiPointerPinching = true;
                _pinchStartDistance = ComputeActivePointerDistance();
                _pinchStartZoom = MathF.Max(0.2f, _attachedVm.CurrentZoomFactor);
                _attachedVm.BeginPinchZoom();
                e.Handled = true;
            }
        }

        private void OnViewfinderPointerMoved(object? sender, PointerEventArgs e)
        {
            if (_viewfinderTouchLayer == null || _attachedVm == null) return;
            if (!_activePointers.ContainsKey(e.Pointer.Id)) return;

            _activePointers[e.Pointer.Id] = e.GetPosition(_viewfinderTouchLayer);
            if (_isMultiPointerPinching && _activePointers.Count >= 2 && _pinchStartDistance >= 10.0)
            {
                double dist = ComputeActivePointerDistance();
                if (dist > 4.0)
                {
                    float scale = (float)(dist / _pinchStartDistance);
                    _attachedVm.RequestPinchZoom(_pinchStartZoom * scale);
                    e.Handled = true;
                }
            }
        }

        private void OnViewfinderPointerReleased(object? sender, PointerEventArgs e)
        {
            RemoveTouchPointer(e.Pointer.Id);
        }

        private void OnViewfinderPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            RemoveTouchPointer(e.Pointer.Id);
        }

        private void RemoveTouchPointer(int pointerId)
        {
            _activePointers.Remove(pointerId);
            if (_isMultiPointerPinching && _activePointers.Count < 2)
            {
                _isMultiPointerPinching = false;
                _pinchStartDistance = 0.0;
                _attachedVm?.EndPinchZoom();
            }
        }

        private double ComputeActivePointerDistance()
        {
            if (_activePointers.Count < 2) return 0.0;
            using var en = _activePointers.Values.GetEnumerator();
            if (!en.MoveNext()) return 0.0;
            Point a = en.Current;
            if (!en.MoveNext()) return 0.0;
            Point b = en.Current;
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public void ApplyMobileSafeArea(double leftInset, double topInset, double rightInset, double bottomInset)
        {
            _safeAreaLeft = leftInset;
            _safeAreaTop = topInset;
            _safeAreaRight = rightInset;
            _safeAreaBottom = bottomInset;
            _hasSafeAreaInsets = true;
            ApplyLayoutInsets();
            ApplyOptionsSheetChrome();
        }

        /// <summary>Applies the HUD, options sheet and toast margins for the current orientation. Safe-area
        /// insets are stored so a rotation can re-apply them without the head calling back in. The HUD
        /// host's padding is expressed in screen space: in portrait it is the classic outer margin; in
        /// landscape the rotation turns it into the matching insets on each screen edge (the portrait
        /// top margin becomes the screen's left inset, the portrait bottom margin the right one).</summary>
        private void ApplyLayoutInsets()
        {
            if (_hasSafeAreaInsets)
            {
                _hudPadLeft = (_isLandscapeLayout ? 8 : 12) + _safeAreaLeft;
                _hudPadTop = (_isLandscapeLayout ? 12 : 6) + _safeAreaTop;
                _hudPadRight = (_isLandscapeLayout ? 14 : 12) + _safeAreaRight;
                _hudPadBottom = (_isLandscapeLayout ? 12 : 14) + _safeAreaBottom;

                if (_hudHost != null)
                {
                    _hudHost.Padding = new Thickness(_hudPadLeft, _hudPadTop, _hudPadRight, _hudPadBottom);
                }

                // The modal sheet, backdrop, toast and landscape LUT rail live outside the rotated
                // HUD, so they need the safe area in screen space.
                if (_optionsSheetPanel != null)
                {
                    _optionsSheetPanel.Margin = new Thickness(12 + _safeAreaLeft, 12 + _safeAreaTop,
                        12 + _safeAreaRight, (_isLandscapeLayout ? 12 : 16) + _safeAreaBottom);
                }
                if (_toastHost != null)
                {
                    _toastHost.Margin = new Thickness(16 + _safeAreaLeft, 0, 16 + _safeAreaRight,
                        (_isLandscapeLayout ? 20 : 184) + _safeAreaBottom);
                }
            }
            else
            {
                // No inset call yet: keep the host's XAML padding as the operative insets.
                _hudPadLeft = 12;
                _hudPadTop = 8;
                _hudPadRight = 12;
                _hudPadBottom = 14;
            }

            UpdateScreenSpaceChrome();
        }

        /// <summary>
        /// Places the chrome that lives outside the rotated HUD. The landscape LUT rail is a plain
        /// screen-space vertical scroller just inboard of the shutter deck, so a vertical finger
        /// drag scrolls it. The recipe/expert sheets ride inside the rotated HUD; their upright host
        /// is capped to the band between the left top-bar strip and the rail, so the sheet always
        /// fits the window. Portrait clears both, leaving its layout untouched.
        /// </summary>
        private void UpdateScreenSpaceChrome()
        {
            if (_lutRailHost != null)
            {
                _lutRailHost.Margin = _isLandscapeLayout
                    ? new Thickness(0, _hudPadTop, _hudPadRight + (_shutterDeck?.Bounds.Height ?? 0), _hudPadBottom)
                    : new Thickness(0);
            }

            if (_centerPanelsHost != null)
            {
                if (_isLandscapeLayout && Bounds.Width > 0)
                {
                    double barStrip = _hudTopBar?.Bounds.Height ?? 0;
                    double deckStrip = _shutterDeck?.Bounds.Height ?? 0;
                    double railWidth = _lutRailHost?.Bounds.Width ?? 0;
                    if (railWidth <= 0) railWidth = 96;
                    double band = Bounds.Width - _hudPadLeft - _hudPadRight - barStrip - deckStrip - railWidth - 6;
                    _centerPanelsHost.MaxHeight = Math.Max(200, band);
                }
                else
                {
                    _centerPanelsHost.MaxHeight = double.PositiveInfinity;
                }
            }
        }

        /// <summary>
        /// The options sheet docks to the TOP and appears by growing downward, matching the film-recipe
        /// drawer. In a short landscape viewport it is capped to the remaining height and stays
        /// scrollable instead of running off the screen.
        /// </summary>
        private void ApplyOptionsSheetChrome()
        {
            if (_optionsSheetPanel != null)
            {
                _optionsSheetPanel.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
                _optionsSheetPanel.MaxHeight = _isLandscapeLayout && Bounds.Height > 0
                    ? Math.Max(200, Bounds.Height - 24)
                    : double.PositiveInfinity;
            }
            if (_optionsScrollViewer != null)
            {
                _optionsScrollViewer.MaxHeight = _isLandscapeLayout && Bounds.Height > 0
                    ? Math.Clamp(Bounds.Height - 170, 96, 360)
                    : 360;
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty)
            {
                SyncGpuViewfinderHost();
            }
        }

        private void SyncGpuViewfinderHost()
        {
            if (_gpuViewfinderSlot == null) return;
            bool active = IsVisible && CameraViewfinderPlatformBridge.IsGpuViewfinderSupported;
            if (active)
            {
                if (_gpuViewfinderSlot.Children.Count == 0)
                {
                    var hostCtrl = new CameraGpuViewfinderHost
                    {
                        IsHitTestVisible = false
                    };
                    hostCtrl.Bind(
                        CameraGpuViewfinderHost.HostProperty,
                        new Binding(nameof(PhotoCameraViewModel.ViewfinderHost)) { Mode = BindingMode.TwoWay });
                    _gpuViewfinderSlot.Children.Add(hostCtrl);
                }
            }
            else if (_gpuViewfinderSlot.Children.Count > 0)
            {
                _gpuViewfinderSlot.Children.Clear();
            }
        }
    }
}
