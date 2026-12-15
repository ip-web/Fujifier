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
        private Grid? _framingGridContainer;
        private Panel? _viewfinderTouchLayer;
        private Grid? _hudTopBar;
        private LayoutTransformControl? _centerPanelsHost;
        private StackPanel? _shutterDeck;
        private ScrollViewer? _lutRailHost;
        private ScrollViewer? _portraitLutRail;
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
            _framingGridContainer = this.FindControl<Grid>("FramingGridContainer");
            _viewfinderTouchLayer = this.FindControl<Panel>("ViewfinderTouchLayer");
            _hudTopBar = this.FindControl<Grid>("CameraHudTopBar");
            _centerPanelsHost = this.FindControl<LayoutTransformControl>("CameraCenterPanelsHost");
            _shutterDeck = this.FindControl<StackPanel>("CameraShutterDeck");
            _lutRailHost = this.FindControl<ScrollViewer>("CameraLutRailHost");
            _portraitLutRail = this.FindControl<ScrollViewer>("PortraitLutRail");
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
            if (_hudTopBar != null)
            {
                _hudTopBar.SizeChanged += (_, _) =>
                {
                    UpdateScreenSpaceChrome();
                    // The portrait preview starts below this bar; the histogram row can change its
                    // height, so re-fit once the new bottom is measured.
                    UpdatePreviewOverlayBounds();
                };
            }
            if (_shutterDeck != null)
            {
                _shutterDeck.SizeChanged += (_, _) =>
                {
                    UpdateScreenSpaceChrome();
                    // The portrait preview stops above this deck; re-fit once its bounds exist.
                    UpdatePreviewOverlayBounds();
                };
            }
            if (_lutRailHost != null) _lutRailHost.SizeChanged += (_, _) => UpdateScreenSpaceChrome();
            if (_portraitLutRail != null)
            {
                _portraitLutRail.SizeChanged += (_, _) =>
                {
                    UpdateScreenSpaceChrome();
                    // The portrait film strip is the top of the bottom chrome band.
                    UpdatePreviewOverlayBounds();
                };
            }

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
            // The HUD is re-laid out after the padding change; re-measure the chrome band then.
            Dispatcher.UIThread.Post(UpdatePreviewOverlayBounds, DispatcherPriority.Loaded);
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
            if (_viewfinderRootGrid == null || _previewOverlayBox == null || _viewfinderFrameSlot == null) return;
            double cw = _viewfinderRootGrid.Bounds.Width;
            double ch = _viewfinderRootGrid.Bounds.Height;
            if (cw <= 0 || ch <= 0) return;

            int fw = _attachedVm?.PreviewFrameWidth ?? 1080;
            int fh = _attachedVm?.PreviewFrameHeight ?? 1440;
            string aspect = _attachedVm?.AspectRatio ?? CameraAspectRatio.Standard43;

            // One rectangle for every preview layer. Landscape keeps the centred aspect-fit box;
            // portrait anchors it below the measured top-bar band and caps it above the measured
            // film-strip / shutter chrome band. The frame slot, GPU surface, overlay box and grid
            // container all read this same result, so the image, grid and framing overlays share
            // one rect.
            double chromeBand = _isLandscapeLayout ? 0 : MeasurePortraitChromeBand(ch);
            double topBandBottom = _isLandscapeLayout ? 0 : MeasurePortraitTopBarBand();
            CameraHudLayout.CameraPreviewRect preview = CameraHudLayout.ComputePreviewRect(
                cw, ch, fw, fh, aspect, _safeAreaTop, chromeBand, topBandBottom);

            ApplyPreviewRect(_viewfinderFrameSlot, preview);
            if (_gpuViewfinderSlot != null)
            {
                _gpuViewfinderSlot.Width = preview.Width;
                _gpuViewfinderSlot.Height = preview.Height;
            }
            _previewOverlayBox.Width = preview.Width;
            _previewOverlayBox.Height = preview.Height;
            if (_framingGridContainer != null)
            {
                _framingGridContainer.Width = preview.Width;
                _framingGridContainer.Height = preview.Height;
            }
        }

        private static void ApplyPreviewRect(Control control, CameraHudLayout.CameraPreviewRect rect)
        {
            control.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            control.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            control.Margin = new Thickness(rect.X, rect.Y, 0, 0);
            control.Width = rect.Width;
            control.Height = rect.Height;
        }

        /// <summary>
        /// Height of the portrait bottom chrome stack, measured from the rendered bounds of the film
        /// strip rail and the shutter deck (the Photo/Video switch is inside the deck). The film strip
        /// is the topmost element, so its window-space top is the band boundary. Returns 0 until those
        /// controls have been measured; their SizeChanged handlers then re-run the preview geometry.
        /// </summary>
        private double MeasurePortraitChromeBand(double viewHeight)
        {
            if (_viewfinderRootGrid == null) return 0;

            double chromeTop = double.MaxValue;
            if (_portraitLutRail != null && _portraitLutRail.IsVisible && _portraitLutRail.Bounds.Height > 0)
            {
                chromeTop = Math.Min(chromeTop, GetTopInViewfinder(_portraitLutRail));
            }
            if (_shutterDeck != null && _shutterDeck.IsVisible && _shutterDeck.Bounds.Height > 0)
            {
                chromeTop = Math.Min(chromeTop, GetTopInViewfinder(_shutterDeck));
            }

            if (chromeTop == double.MaxValue) return 0;
            double band = viewHeight - chromeTop;
            return double.IsFinite(band) && band > 0 ? band : 0;
        }

        private double GetTopInViewfinder(Control control)
        {
            if (_viewfinderRootGrid == null) return double.MaxValue;
            var transform = control.TransformToVisual(_viewfinderRootGrid);
            if (transform == null) return double.MaxValue;
            Point top = transform.Value.Transform(new Point(0, 0));
            return double.IsFinite(top.Y) ? top.Y : double.MaxValue;
        }

        /// <summary>
        /// Rendered bottom of the portrait HUD top bar (back, JPG badge, PRO, recipe, options and the
        /// optional histogram row) in viewfinder coordinates. Returns 0 until the bar has been
        /// measured; the preview then falls back to the safe-area top, and the bar's SizeChanged
        /// handler re-runs the geometry once its bounds exist.
        /// </summary>
        private double MeasurePortraitTopBarBand()
        {
            if (_hudTopBar == null || !_hudTopBar.IsVisible || _hudTopBar.Bounds.Height <= 0) return 0;
            double bottom = GetBottomInViewfinder(_hudTopBar);
            return double.IsFinite(bottom) && bottom > 0 ? bottom : 0;
        }

        private double GetBottomInViewfinder(Control control)
        {
            if (_viewfinderRootGrid == null) return double.MaxValue;
            var transform = control.TransformToVisual(_viewfinderRootGrid);
            if (transform == null) return double.MaxValue;
            Point top = transform.Value.Transform(new Point(0, 0));
            double bottom = top.Y + control.Bounds.Height;
            return double.IsFinite(bottom) ? bottom : double.MaxValue;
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
            UpdatePreviewOverlayBounds();
            // The HUD is re-laid out after the padding change; re-measure the chrome band then.
            Dispatcher.UIThread.Post(UpdatePreviewOverlayBounds, DispatcherPriority.Loaded);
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
