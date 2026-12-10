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
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Fujify.ViewModels;

namespace Fujify.Views
{
    /// <summary>
    /// Code-behind for the camera gallery. Owns the mobile safe-area chrome margins, the
    /// full-screen viewer's pointer gestures (pinch / pan / double-tap / horizontal swipe) and
    /// applies the zoom state exposed by <see cref="CameraGalleryViewModel"/> as a render transform.
    /// </summary>
    public partial class CameraGalleryView : UserControl
    {
        private const double SwipeDistance = 60.0;
        private const double TapMovementTolerance = 24.0;
        private const double DoubleTapIntervalMs = 320.0;
        private const double DoubleTapDistance = 30.0;

        private readonly Dictionary<int, Point> _activePointers = new();
        private readonly ScaleTransform _viewerScale = new();
        private readonly TranslateTransform _viewerTranslate = new();

        private Grid? _headerRow;
        private StackPanel? _contentStack;
        private Grid? _viewerTopChrome;
        private StackPanel? _viewerBottomChrome;
        private Border? _viewerSurface;
        private Grid? _viewerContentGrid;

        private CameraGalleryViewModel? _attachedVm;
        private TransformGroup? _viewerTransform;

        private bool _hasSafeAreaInsets;
        private double _safeAreaLeft;
        private double _safeAreaTop;
        private double _safeAreaRight;
        private double _safeAreaBottom;

        private bool _isPinching;
        private double _pinchStartDistance;
        private double _pinchStartZoom = 1.0;
        private Point _pressStartPoint;
        private Point _lastMovePoint;
        private double _pointerMovedDistance;
        private DateTime _lastTapTime;
        private Point _lastTapPoint;

        public CameraGalleryView()
        {
            InitializeComponent();

            _headerRow = this.FindControl<Grid>("GalleryHeaderRow");
            _contentStack = this.FindControl<StackPanel>("GalleryContentStack");
            _viewerTopChrome = this.FindControl<Grid>("ViewerTopChrome");
            _viewerBottomChrome = this.FindControl<StackPanel>("ViewerBottomChrome");
            _viewerSurface = this.FindControl<Border>("ViewerSurface");
            _viewerContentGrid = this.FindControl<Grid>("ViewerContentGrid");

            AttachViewerGestures();
            SizeChanged += (_, _) => ApplyViewerTransform();
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);

            if (_attachedVm != null)
            {
                _attachedVm.PropertyChanged -= OnGalleryPropertyChanged;
            }

            _attachedVm = DataContext as CameraGalleryViewModel;
            if (_attachedVm != null)
            {
                _attachedVm.PropertyChanged += OnGalleryPropertyChanged;
            }

            _activePointers.Clear();
            _isPinching = false;
            ApplyViewerTransform();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _activePointers.Clear();
            _isPinching = false;
        }

        private void OnGalleryPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(CameraGalleryViewModel.SelectedItem)
                or nameof(CameraGalleryViewModel.IsDetailOpen))
            {
                if (e.PropertyName == nameof(CameraGalleryViewModel.SelectedItem))
                {
                    _activePointers.Clear();
                    _isPinching = false;
                }

                ApplyViewerTransform();
            }
        }

        /// <summary>
        /// Applies the status/navigation-bar insets received from <c>MainView</c> to the gallery
        /// title row, grid and viewer chrome. Both orientations share the same margins, so a
        /// rotation only needs the head to send the new inset values.
        /// </summary>
        public void ApplyMobileSafeArea(double leftInset, double topInset, double rightInset, double bottomInset)
        {
            _safeAreaLeft = Math.Max(0, leftInset);
            _safeAreaTop = Math.Max(0, topInset);
            _safeAreaRight = Math.Max(0, rightInset);
            _safeAreaBottom = Math.Max(0, bottomInset);
            _hasSafeAreaInsets = true;
            ApplyLayoutInsets();
        }

        private void ApplyLayoutInsets()
        {
            if (!_hasSafeAreaInsets)
            {
                return;
            }

            if (_headerRow != null)
            {
                _headerRow.Margin = new Thickness(12 + _safeAreaLeft, 14 + _safeAreaTop, 12 + _safeAreaRight, 8);
            }

            if (_contentStack != null)
            {
                _contentStack.Margin = new Thickness(10 + _safeAreaLeft, 4, 10 + _safeAreaRight, 28 + _safeAreaBottom);
            }

            if (_viewerTopChrome != null)
            {
                _viewerTopChrome.Margin = new Thickness(12 + _safeAreaLeft, 12 + _safeAreaTop, 12 + _safeAreaRight, 0);
            }

            if (_viewerBottomChrome != null)
            {
                _viewerBottomChrome.Margin = new Thickness(12 + _safeAreaLeft, 8, 12 + _safeAreaRight, 12 + _safeAreaBottom);
            }

            if (_viewerSurface != null)
            {
                _viewerSurface.Margin = new Thickness(_safeAreaLeft, 0, _safeAreaRight, 0);
            }

            ApplyViewerTransform();
        }

        private void AttachViewerGestures()
        {
            if (_viewerSurface == null)
            {
                return;
            }

            _viewerSurface.AddHandler(InputElement.PointerPressedEvent, OnViewerPointerPressed,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _viewerSurface.AddHandler(InputElement.PointerMovedEvent, OnViewerPointerMoved,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _viewerSurface.AddHandler(InputElement.PointerReleasedEvent, OnViewerPointerReleased,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _viewerSurface.AddHandler(InputElement.PointerCaptureLostEvent, OnViewerPointerCaptureLost,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        }

        private void OnViewerPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_viewerSurface == null || _attachedVm == null || IsFromButton(e.Source))
            {
                return;
            }

            var point = e.GetPosition(_viewerSurface);
            _activePointers[e.Pointer.Id] = point;

            if (_activePointers.Count == 1)
            {
                _pressStartPoint = point;
                _lastMovePoint = point;
                _pointerMovedDistance = 0;
            }

            if (_activePointers.Count >= 2)
            {
                _isPinching = true;
                _pinchStartDistance = ComputePointerDistance();
                _pinchStartZoom = _attachedVm.ViewerZoom.Zoom;
                e.Handled = true;
            }
        }

        private void OnViewerPointerMoved(object? sender, PointerEventArgs e)
        {
            if (_viewerSurface == null || _attachedVm == null || !_activePointers.ContainsKey(e.Pointer.Id))
            {
                return;
            }

            var point = e.GetPosition(_viewerSurface);
            double deltaX = point.X - _lastMovePoint.X;
            double deltaY = point.Y - _lastMovePoint.Y;
            _activePointers[e.Pointer.Id] = point;

            if (_isPinching && _activePointers.Count >= 2 && _pinchStartDistance >= 10.0)
            {
                double distance = ComputePointerDistance();
                if (distance > 4.0)
                {
                    double targetZoom = _pinchStartZoom * (distance / _pinchStartDistance);
                    var (viewportWidth, viewportHeight, contentWidth, contentHeight) = GetViewerMetrics();
                    var midpoint = ComputePointerMidpoint();
                    _attachedVm.ViewerZoom.ApplyZoom(targetZoom, viewportWidth, viewportHeight,
                        contentWidth, contentHeight, midpoint.X, midpoint.Y);
                    ApplyViewerTransform();
                    e.Handled = true;
                }

                _lastMovePoint = point;
                return;
            }

            if (_activePointers.Count == 1 && _attachedVm.ViewerZoom.IsZoomed)
            {
                var (viewportWidth, viewportHeight, contentWidth, contentHeight) = GetViewerMetrics();
                _attachedVm.ViewerZoom.PanBy(deltaX, deltaY, viewportWidth, viewportHeight, contentWidth, contentHeight);
                ApplyViewerTransform();
                e.Handled = true;
            }

            _pointerMovedDistance += Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            _lastMovePoint = point;
        }

        private void OnViewerPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!_activePointers.ContainsKey(e.Pointer.Id))
            {
                return;
            }

            bool wasOnlyPointer = _activePointers.Count == 1;
            var point = e.GetPosition(_viewerSurface!);
            _activePointers.Remove(e.Pointer.Id);

            if (_isPinching)
            {
                if (_activePointers.Count < 2)
                {
                    _isPinching = false;
                    _pinchStartDistance = 0.0;
                    if (_activePointers.Count == 1)
                    {
                        foreach (var remaining in _activePointers.Values)
                        {
                            _lastMovePoint = remaining;
                            break;
                        }
                    }
                }

                return;
            }

            if (!wasOnlyPointer || _attachedVm == null)
            {
                return;
            }

            double totalX = point.X - _pressStartPoint.X;
            double totalY = point.Y - _pressStartPoint.Y;
            bool tap = _pointerMovedDistance <= TapMovementTolerance;

            if (tap)
            {
                var now = DateTime.UtcNow;
                double sinceLast = (now - _lastTapTime).TotalMilliseconds;
                bool nearLast = Math.Abs(point.X - _lastTapPoint.X) <= DoubleTapDistance
                    && Math.Abs(point.Y - _lastTapPoint.Y) <= DoubleTapDistance;

                if (sinceLast <= DoubleTapIntervalMs && nearLast)
                {
                    ToggleDoubleTapZoom(point);
                    _lastTapTime = default;
                    e.Handled = true;
                    return;
                }

                _lastTapTime = now;
                _lastTapPoint = point;
            }

            bool zoomed = _attachedVm.ViewerZoom.IsZoomed;
            if (!zoomed && Math.Abs(totalX) >= SwipeDistance && Math.Abs(totalX) > Math.Abs(totalY) * 1.2)
            {
                if (totalX < 0)
                {
                    var next = _attachedVm.NextCommand;
                    if (next.CanExecute(null))
                    {
                        next.Execute(null);
                    }
                }
                else
                {
                    var previous = _attachedVm.PreviousCommand;
                    if (previous.CanExecute(null))
                    {
                        previous.Execute(null);
                    }
                }

                e.Handled = true;
            }
        }

        private void OnViewerPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (!_activePointers.ContainsKey(e.Pointer.Id))
            {
                return;
            }

            _activePointers.Remove(e.Pointer.Id);
            if (_activePointers.Count < 2)
            {
                _isPinching = false;
                _pinchStartDistance = 0.0;
            }
        }

        private void ToggleDoubleTapZoom(Point tapPoint)
        {
            if (_attachedVm == null)
            {
                return;
            }

            var (viewportWidth, viewportHeight, contentWidth, contentHeight) = GetViewerMetrics();
            _attachedVm.ViewerZoom.ToggleDoubleTap(viewportWidth, viewportHeight,
                contentWidth, contentHeight, tapPoint.X, tapPoint.Y);
            ApplyViewerTransform();
        }

        /// <summary>Bakes the current zoom/pan into the image container's render transform.</summary>
        private void ApplyViewerTransform()
        {
            if (_viewerSurface == null || _viewerContentGrid == null || _attachedVm == null)
            {
                return;
            }

            double width = _viewerSurface.Bounds.Width;
            double height = _viewerSurface.Bounds.Height;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            if (_viewerTransform == null)
            {
                _viewerTransform = new TransformGroup();
                _viewerTransform.Children.Add(_viewerScale);
                _viewerTransform.Children.Add(_viewerTranslate);
                _viewerContentGrid.RenderTransformOrigin = RelativePoint.Center;
                _viewerContentGrid.RenderTransform = _viewerTransform;
            }

            var zoom = _attachedVm.ViewerZoom;
            _viewerScale.ScaleX = zoom.Zoom;
            _viewerScale.ScaleY = zoom.Zoom;
            _viewerTranslate.X = zoom.PanX;
            _viewerTranslate.Y = zoom.PanY;
        }

        /// <summary>
        /// Viewport size plus the image size fitted with Uniform stretch at 1x. Pan bounds use
        /// the fitted content so a letterboxed photo cannot be dragged into the black bars.
        /// </summary>
        private (double ViewportWidth, double ViewportHeight, double ContentWidth, double ContentHeight) GetViewerMetrics()
        {
            double viewportWidth = _viewerSurface?.Bounds.Width ?? 0;
            double viewportHeight = _viewerSurface?.Bounds.Height ?? 0;
            double contentWidth = viewportWidth;
            double contentHeight = viewportHeight;

            var bitmap = _attachedVm?.PreviewBitmap ?? _attachedVm?.SelectedItem?.Thumbnail;
            if (bitmap == null || viewportWidth <= 0 || viewportHeight <= 0)
            {
                return (viewportWidth, viewportHeight, contentWidth, contentHeight);
            }

            var pixelSize = bitmap.PixelSize;
            if (pixelSize.Width <= 0 || pixelSize.Height <= 0)
            {
                return (viewportWidth, viewportHeight, contentWidth, contentHeight);
            }

            double scale = Math.Min(viewportWidth / pixelSize.Width, viewportHeight / pixelSize.Height);
            contentWidth = pixelSize.Width * scale;
            contentHeight = pixelSize.Height * scale;
            return (viewportWidth, viewportHeight, contentWidth, contentHeight);
        }

        private double ComputePointerDistance()
        {
            if (_activePointers.Count < 2)
            {
                return 0.0;
            }

            using var enumerator = _activePointers.Values.GetEnumerator();
            if (!enumerator.MoveNext())
            {
                return 0.0;
            }

            Point first = enumerator.Current;
            if (!enumerator.MoveNext())
            {
                return 0.0;
            }

            Point second = enumerator.Current;
            double dx = second.X - first.X;
            double dy = second.Y - first.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private Point ComputePointerMidpoint()
        {
            if (_activePointers.Count < 2)
            {
                return new Point(0, 0);
            }

            using var enumerator = _activePointers.Values.GetEnumerator();
            if (!enumerator.MoveNext())
            {
                return new Point(0, 0);
            }

            Point first = enumerator.Current;
            if (!enumerator.MoveNext())
            {
                return new Point(0, 0);
            }

            Point second = enumerator.Current;
            return new Point((first.X + second.X) / 2.0, (first.Y + second.Y) / 2.0);
        }

        private static bool IsFromButton(object? source)
        {
            return source is Button || (source is Visual visual && visual.FindAncestorOfType<Button>() != null);
        }
    }
}