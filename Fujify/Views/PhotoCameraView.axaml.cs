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
        private Panel? _gpuViewfinderSlot;
        private Grid? _hudOverlayGrid;
        private Grid? _viewfinderRootGrid;
        private Grid? _previewOverlayBox;
        private Panel? _viewfinderTouchLayer;
        private Border? _optionsScrim;
        private Border? _optionsSheetPanel;
        private Border? _toastHost;
        private Button? _shutterButton;
        private PhotoCameraViewModel? _attachedVm;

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
            _hudOverlayGrid = this.FindControl<Grid>("CameraHudOverlayGrid");
            _viewfinderRootGrid = this.FindControl<Grid>("ViewfinderRootGrid");
            _previewOverlayBox = this.FindControl<Grid>("PreviewOverlayBox");
            _viewfinderTouchLayer = this.FindControl<Panel>("ViewfinderTouchLayer");
            _shutterButton = this.FindControl<Button>("ShutterButton");
            _optionsScrim = this.FindControl<Border>("CameraOptionsScrim");
            _optionsSheetPanel = this.FindControl<Border>("CameraOptionsSheetPanel");
            _toastHost = this.FindControl<Border>("CameraToastHost");

            if (_optionsScrim != null)
            {
                _optionsScrim.PointerPressed += OnOptionsScrimPointerPressed;
            }

            if (_viewfinderRootGrid != null)
            {
                _viewfinderRootGrid.SizeChanged += (_, _) => UpdatePreviewOverlayBounds();
            }

            AttachPinchZoomHandlers();
            AttachShutterBurstGesture();
            TouchSliderScrollGuard.Attach(this);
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

        private void OnOptionsScrimPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            var vm = _attachedVm;
            if (vm == null) return;

            if (vm.CloseCameraOptionsCommand.CanExecute(null))
            {
                vm.CloseCameraOptionsCommand.Execute(null);
            }
            e.Handled = true;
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
            }
            UpdatePreviewOverlayBounds();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PhotoCameraViewModel.PreviewFrameWidth)
                or nameof(PhotoCameraViewModel.PreviewFrameHeight))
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
            var (w, h) = CameraZoomHelper.ComputeAspectFitSize(cw, ch, fw, fh);
            _previewOverlayBox.Width = w;
            _previewOverlayBox.Height = h;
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
            if (_hudOverlayGrid != null)
            {
                _hudOverlayGrid.Margin = new Thickness(12 + leftInset, 6 + topInset, 12 + rightInset, 14 + bottomInset);
            }

            // The modal sheet, scrim and toast live outside the HUD grid, so they need the safe area too.
            if (_optionsSheetPanel != null)
            {
                _optionsSheetPanel.Margin = new Thickness(12 + leftInset, 12, 12 + rightInset, 16 + bottomInset);
            }
            if (_toastHost != null)
            {
                _toastHost.Margin = new Thickness(16 + leftInset, 0, 16 + rightInset, 184 + bottomInset);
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
