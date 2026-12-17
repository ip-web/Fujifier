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
using Avalonia.Threading;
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
        private const double ViewerSlideDurationMs = 200.0;
        private const double LongPressDurationMs = 480.0;

        private readonly Dictionary<int, Point> _activePointers = new();
        private readonly ScaleTransform _viewerScale = new();
        private readonly TranslateTransform _viewerTranslate = new();
        private readonly TranslateTransform _viewerSlideTranslate = new();

        private Grid? _headerRow;
        private Border? _gallerySelectionBar;
        private StackPanel? _contentStack;
        private Border? _viewerTopChrome;
        private Border? _viewerBottomChrome;
        private Border? _viewerInfoSheet;
        private Border? _viewerSurface;
        private Grid? _viewerContentGrid;
        private Grid? _viewerSlideLayer;
        private ItemsRepeater? _galleryItemsControl;

        private CameraGalleryViewModel? _attachedVm;
        private TransformGroup? _viewerTransform;

        private bool _hasSafeAreaInsets;
        private double _safeAreaLeft;
        private double _safeAreaTop;
        private double _safeAreaRight;
        private double _safeAreaBottom;

        private readonly CameraGalleryViewerGestureState _viewerGesture = new();
        private DateTime _lastTapTime;
        private Point _lastTapPoint;

        private DispatcherTimer? _viewerSlideTimer;
        private DateTime _viewerSlideStartedUtc;
        private double _viewerSlideStartX;

        private DispatcherTimer? _longPressTimer;
        private CameraGalleryItemViewModel? _longPressItem;
        private int _longPressPointerId;
        private Point _longPressStartPoint;
        private CameraGalleryItemViewModel? _suppressClickItem;

        public CameraGalleryView()
        {
            InitializeComponent();

            _headerRow = this.FindControl<Grid>("GalleryHeaderRow");
            _gallerySelectionBar = this.FindControl<Border>("GallerySelectionBar");
            _contentStack = this.FindControl<StackPanel>("GalleryContentStack");
            _viewerTopChrome = this.FindControl<Border>("ViewerTopChrome");
            _viewerBottomChrome = this.FindControl<Border>("ViewerBottomChrome");
            _viewerInfoSheet = this.FindControl<Border>("ViewerInfoSheet");
            _viewerSurface = this.FindControl<Border>("ViewerSurface");
            _viewerContentGrid = this.FindControl<Grid>("ViewerContentGrid");
            _viewerSlideLayer = this.FindControl<Grid>("ViewerSlideLayer");
            _galleryItemsControl = this.FindControl<ItemsRepeater>("GalleryItemsControl");

            if (_viewerSlideLayer != null)
            {
                _viewerSlideLayer.RenderTransform = _viewerSlideTranslate;
            }

            AttachViewerGestures();
            AttachGalleryGestures();
            AddHandler(InputElement.KeyDownEvent, OnViewerKeyDown,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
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
            _viewerGesture.Reset();
            CancelViewerSlide();
            CancelLongPress();
            _suppressClickItem = null;
            ApplyViewerTransform();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _activePointers.Clear();
            _viewerGesture.Reset();
            CancelViewerSlide();
            CancelLongPress();
        }

        private void OnGalleryPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CameraGalleryViewModel.SelectedItem))
            {
                _activePointers.Clear();
                _viewerGesture.Reset();
                CancelViewerSlide();
                ApplyViewerTransform();
            }
            else if (e.PropertyName == nameof(CameraGalleryViewModel.IsDetailOpen))
            {
                if (_attachedVm?.IsDetailOpen == true)
                {
                    ApplyViewerTransform();
                }
                else
                {
                    CancelViewerSlide();
                }
            }
            else if (e.PropertyName == nameof(CameraGalleryViewModel.ViewerTransitionVersion))
            {
                StartViewerSlide();
            }
            else if (e.PropertyName == nameof(CameraGalleryViewModel.IsSelectionMode)
                && _attachedVm?.IsSelectionMode == true)
            {
                CancelLongPress();
            }
        }

        /// <summary>
        /// Starts the one-shot page slide (new picture enters from the right for Next, from the
        /// left for Previous). RTL is not involved; the transform animates only the slide layer
        /// above the zoom/pan layer, so pinch/pan stays on the image content and the thumbnail or
        /// preview bitmap already present is what slides in while the preview decodes.
        /// </summary>
        private void StartViewerSlide()
        {
            CancelViewerSlide();
            if (_attachedVm == null || !_attachedVm.IsDetailOpen || _viewerSlideLayer == null)
            {
                return;
            }

            var direction = _attachedVm.ViewerTransitionDirection;
            if (direction == CameraGalleryTransitionDirection.None)
            {
                return;
            }

            double width = _viewerSurface?.Bounds.Width ?? 0;
            if (width <= 0)
            {
                return;
            }

            _viewerSlideStartX = direction == CameraGalleryTransitionDirection.Next ? width : -width;
            _viewerSlideStartedUtc = DateTime.UtcNow;
            _viewerSlideTranslate.X = _viewerSlideStartX;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _viewerSlideTimer = timer;
            timer.Tick += OnViewerSlideTick;
            timer.Start();
        }

        private void OnViewerSlideTick(object? sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _viewerSlideTimer))
            {
                return;
            }

            double progress = Math.Clamp(
                (DateTime.UtcNow - _viewerSlideStartedUtc).TotalMilliseconds / ViewerSlideDurationMs,
                0.0,
                1.0);
            // Ease-out cubic: quick departure from the edge, gentle arrival.
            double eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
            _viewerSlideTranslate.X = _viewerSlideStartX * (1.0 - eased);
            if (progress >= 1.0)
            {
                CancelViewerSlide();
            }
        }

        private void CancelViewerSlide()
        {
            var timer = _viewerSlideTimer;
            _viewerSlideTimer = null;
            if (timer != null)
            {
                timer.Tick -= OnViewerSlideTick;
                timer.Stop();
            }

            _viewerSlideTranslate.X = 0;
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

            if (_gallerySelectionBar != null)
            {
                _gallerySelectionBar.Margin = new Thickness(12 + _safeAreaLeft, 14 + _safeAreaTop, 12 + _safeAreaRight, 8);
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

            if (_viewerInfoSheet != null)
            {
                _viewerInfoSheet.Margin = new Thickness(12 + _safeAreaLeft, 0, 12 + _safeAreaRight, 12 + _safeAreaBottom);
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

        private void AttachGalleryGestures()
        {
            if (_galleryItemsControl == null)
            {
                return;
            }

            _galleryItemsControl.AddHandler(InputElement.PointerPressedEvent, OnGalleryPointerPressed,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _galleryItemsControl.AddHandler(InputElement.PointerMovedEvent, OnGalleryPointerMoved,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _galleryItemsControl.AddHandler(InputElement.PointerReleasedEvent, OnGalleryPointerReleased,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            _galleryItemsControl.AddHandler(InputElement.PointerCaptureLostEvent, OnGalleryPointerCaptureLost,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        }

        private void OnViewerKeyDown(object? sender, KeyEventArgs e)
        {
            if (_attachedVm?.HandleViewerKey(e.Key) == true)
            {
                e.Handled = true;
            }
        }

        /// <summary>
        /// Long-press starts multi-select on a grid tile. The timer is cancelled by movement past
        /// the tap tolerance, an early release, capture loss or leaving the gallery.
        /// </summary>
        private void OnGalleryPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_galleryItemsControl == null || _attachedVm == null)
            {
                return;
            }

            var point = e.GetCurrentPoint(_galleryItemsControl);
            if (!point.Properties.IsLeftButtonPressed)
            {
                return;
            }

            var button = FindGalleryTileButton(e.Source);
            if (button?.DataContext is not CameraGalleryItemViewModel item)
            {
                return;
            }

            CancelLongPress();
            _suppressClickItem = null;

            if (_attachedVm.IsSelectionMode)
            {
                return;
            }

            _longPressItem = item;
            _longPressPointerId = e.Pointer.Id;
            _longPressStartPoint = e.GetPosition(_galleryItemsControl);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(LongPressDurationMs) };
            _longPressTimer = timer;
            timer.Tick += OnLongPressTick;
            timer.Start();
        }

        private void OnGalleryPointerMoved(object? sender, PointerEventArgs e)
        {
            if (_longPressTimer == null || _galleryItemsControl == null || e.Pointer.Id != _longPressPointerId)
            {
                return;
            }

            var point = e.GetPosition(_galleryItemsControl);
            double dx = point.X - _longPressStartPoint.X;
            double dy = point.Y - _longPressStartPoint.Y;
            if (Math.Sqrt(dx * dx + dy * dy) > TapMovementTolerance)
            {
                CancelLongPress();
            }
        }

        private void OnGalleryPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.Pointer.Id == _longPressPointerId)
            {
                CancelLongPress();
            }
        }

        private void OnGalleryPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (e.Pointer.Id == _longPressPointerId)
            {
                CancelLongPress();
            }
        }

        private void OnLongPressTick(object? sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _longPressTimer))
            {
                return;
            }

            var item = _longPressItem;
            CancelLongPress();
            if (item == null || _attachedVm == null)
            {
                return;
            }

            // The release after this hold still raises Button.Click; suppress that one click so
            // the long-press does not immediately toggle the item back off.
            _suppressClickItem = item;
            _attachedVm.EnterSelectionModeCommand.Execute(item);
        }

        private void CancelLongPress()
        {
            var timer = _longPressTimer;
            _longPressTimer = null;
            if (timer != null)
            {
                timer.Tick -= OnLongPressTick;
                timer.Stop();
            }

            _longPressItem = null;
            _longPressPointerId = -1;
        }

        private void OnGalleryTileClick(object? sender, RoutedEventArgs e)
        {
            if (_attachedVm == null || sender is not Button { DataContext: CameraGalleryItemViewModel item })
            {
                return;
            }

            if (ReferenceEquals(_suppressClickItem, item))
            {
                _suppressClickItem = null;
                e.Handled = true;
                return;
            }

            // The view model decides: tap opens the viewer normally, or toggles choice in selection mode.
            _attachedVm.SelectCommand.Execute(item);
        }

        private static Button? FindGalleryTileButton(object? source)
        {
            if (source is Button button)
            {
                return button;
            }

            return source is Visual visual ? visual.FindAncestorOfType<Button>() : null;
        }

        private void OnViewerPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_viewerSurface == null || _attachedVm == null || IsFromButton(e.Source))
            {
                return;
            }

            var point = e.GetPosition(_viewerSurface);
            _activePointers[e.Pointer.Id] = point;
            _viewerGesture.OnPointerPressed(_activePointers.Count, point);

            if (_activePointers.Count >= 2)
            {
                _viewerGesture.OnPinchStarted(ComputePointerDistance(), _attachedVm.ViewerZoom.Zoom);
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
            double deltaX = point.X - _viewerGesture.LastMovePoint.X;
            double deltaY = point.Y - _viewerGesture.LastMovePoint.Y;
            _activePointers[e.Pointer.Id] = point;

            if (_viewerGesture.IsPinching && _activePointers.Count >= 2 && _viewerGesture.PinchStartDistance >= 10.0)
            {
                double distance = ComputePointerDistance();
                if (distance > 4.0)
                {
                    double targetZoom = _viewerGesture.PinchStartZoom * (distance / _viewerGesture.PinchStartDistance);
                    var (viewportWidth, viewportHeight, contentWidth, contentHeight) = GetViewerMetrics();
                    var midpoint = ComputePointerMidpoint();
                    _attachedVm.ViewerZoom.ApplyZoom(targetZoom, viewportWidth, viewportHeight,
                        contentWidth, contentHeight, midpoint.X, midpoint.Y);
                    ApplyViewerTransform();
                    e.Handled = true;
                }

                _viewerGesture.OnPinchMoved(point);
                return;
            }

            if (_activePointers.Count == 1 && _attachedVm.ViewerZoom.IsZoomed)
            {
                var (viewportWidth, viewportHeight, contentWidth, contentHeight) = GetViewerMetrics();
                _attachedVm.ViewerZoom.PanBy(deltaX, deltaY, viewportWidth, viewportHeight, contentWidth, contentHeight);
                ApplyViewerTransform();
                e.Handled = true;
            }

            _viewerGesture.OnPointerMoved(point, deltaX, deltaY);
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

            if (_viewerGesture.IsPinching)
            {
                if (_activePointers.Count < 2)
                {
                    _viewerGesture.OnPinchEnded(GetSingleRemainingPointer());
                }

                return;
            }

            if (!wasOnlyPointer || _attachedVm == null)
            {
                return;
            }

            double totalX = point.X - _viewerGesture.PressStartPoint.X;
            double totalY = point.Y - _viewerGesture.PressStartPoint.Y;
            bool tap = _viewerGesture.PointerMovedDistance <= CameraGalleryViewerGestureState.TapMovementTolerance;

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
            if (_viewerGesture.IsPinching && _activePointers.Count < 2)
            {
                _viewerGesture.OnPinchEnded(GetSingleRemainingPointer());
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

        private Point? GetSingleRemainingPointer()
        {
            if (_activePointers.Count != 1)
            {
                return null;
            }

            foreach (var pointer in _activePointers.Values)
            {
                return pointer;
            }

            return null;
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
