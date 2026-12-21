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
    /// Code-behind for the shared full-screen photo viewer. Owns the pointer gestures
    /// (pinch / pan / double-tap / horizontal swipe), feeds pinch through
    /// <see cref="ViewportPinchSession"/> via <see cref="PhotoViewerZoomState"/>, and applies
    /// the resulting zoom state as a render transform. Also owns the page-slide animation and
    /// the mobile safe-area margins of the floating chrome.
    /// </summary>
    public partial class PhotoViewerView : UserControl
    {
        private const double SwipeDistance = 60.0;
        private const double DoubleTapIntervalMs = 320.0;
        private const double DoubleTapDistance = 30.0;
        private const double ViewerSlideDurationMs = 200.0;

        private readonly Dictionary<int, Point> _activePointers = new();
        private readonly ScaleTransform _viewerScale = new();
        private readonly TranslateTransform _viewerTranslate = new();
        private readonly TranslateTransform _viewerSlideTranslate = new();

        private Border? _viewerTopChrome;
        private Border? _viewerBottomChrome;
        private Border? _viewerInfoSheet;
        private Border? _viewerSurface;
        private Grid? _viewerContentGrid;
        private Grid? _viewerSlideLayer;

        private PhotoViewerViewModel? _attachedVm;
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

        public PhotoViewerView()
        {
            InitializeComponent();

            _viewerTopChrome = this.FindControl<Border>("ViewerTopChrome");
            _viewerBottomChrome = this.FindControl<Border>("ViewerBottomChrome");
            _viewerInfoSheet = this.FindControl<Border>("ViewerInfoSheet");
            _viewerSurface = this.FindControl<Border>("ViewerSurface");
            _viewerContentGrid = this.FindControl<Grid>("ViewerContentGrid");
            _viewerSlideLayer = this.FindControl<Grid>("ViewerSlideLayer");

            if (_viewerSlideLayer != null)
            {
                _viewerSlideLayer.RenderTransform = _viewerSlideTranslate;
            }

            AttachViewerGestures();
            AddHandler(InputElement.KeyDownEvent, OnViewerKeyDown,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
            SizeChanged += (_, _) =>
            {
                UpdateMetrics();
                ApplyViewerTransform();
            };
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);

            if (_attachedVm != null)
            {
                _attachedVm.PropertyChanged -= OnViewerPropertyChanged;
            }

            _attachedVm = DataContext as PhotoViewerViewModel;
            if (_attachedVm != null)
            {
                _attachedVm.PropertyChanged += OnViewerPropertyChanged;
            }

            _activePointers.Clear();
            _viewerGesture.Reset();
            CancelViewerSlide();
            UpdateMetrics();
            ApplyViewerTransform();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (_attachedVm != null)
            {
                _attachedVm.PropertyChanged -= OnViewerPropertyChanged;
                _attachedVm.PropertyChanged += OnViewerPropertyChanged;
            }

            if (_attachedVm?.IsOpen == true && !_attachedVm.HasPreview)
            {
                // A previous detach released the preview; reload it for the reattached view.
                _attachedVm.ReloadPreview();
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (_attachedVm != null)
            {
                _attachedVm.PropertyChanged -= OnViewerPropertyChanged;
                _attachedVm.Zoom.EndPinch();
                _attachedVm.ReleasePreview();
            }

            _activePointers.Clear();
            _viewerGesture.Reset();
            CancelViewerSlide();
        }

        private void OnViewerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PhotoViewerViewModel.CurrentItem)
                || e.PropertyName == nameof(PhotoViewerViewModel.IsOpen)
                || e.PropertyName == nameof(PhotoViewerViewModel.PreviewBitmap))
            {
                _activePointers.Clear();
                _viewerGesture.Reset();
                CancelViewerSlide();
                UpdateMetrics();
                ApplyViewerTransform();
            }
            else if (e.PropertyName == nameof(PhotoViewerViewModel.TransitionVersion))
            {
                StartViewerSlide();
            }

            if (e.PropertyName == nameof(PhotoViewerViewModel.IsOpen) && _attachedVm?.IsOpen == true)
            {
                // Focus the viewer so Left/PageUp/Right/PageDown reach its key handler even
                // though the grid tile that opened it keeps focus otherwise. Posted as well so
                // a closing context menu cannot restore focus to the grid afterwards.
                Focus();
                Dispatcher.UIThread.Post(() =>
                {
                    if (_attachedVm?.IsOpen == true)
                    {
                        Focus();
                    }
                }, DispatcherPriority.Input);
            }
        }

        /// <summary>
        /// Applies the status/navigation-bar insets received from the hosting view to the
        /// floating chrome. Both orientations share the same margins, so a rotation only needs
        /// the head to send the new inset values.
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

        /// <summary>
        /// Starts the one-shot page slide (the new picture enters from the right for Next, from
        /// the left for Previous). The transform animates only the slide layer above the
        /// zoom/pan layer, so the thumbnail or preview already present is what slides in while
        /// the preview decodes.
        /// </summary>
        private void StartViewerSlide()
        {
            CancelViewerSlide();
            if (_attachedVm == null || !_attachedVm.IsOpen || _viewerSlideLayer == null)
            {
                return;
            }

            var direction = _attachedVm.TransitionDirection;
            if (direction == PhotoViewerTransitionDirection.None)
            {
                return;
            }

            double width = _viewerSurface?.Bounds.Width ?? 0;
            if (width <= 0)
            {
                return;
            }

            _viewerSlideStartX = direction == PhotoViewerTransitionDirection.Next ? width : -width;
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

        private void OnViewerKeyDown(object? sender, KeyEventArgs e)
        {
            if (_attachedVm?.HandleViewerKey(e.Key) == true)
            {
                e.Handled = true;
            }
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
                double distance = ComputePointerDistance();
                _viewerGesture.OnPinchStarted(distance, _attachedVm.Zoom.Zoom);
                _attachedVm.Zoom.BeginPinch(
                    _viewerSurface.Bounds.Width, _viewerSurface.Bounds.Height,
                    GetImageWidth(), GetImageHeight());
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

            if (_viewerGesture.IsPinching && _activePointers.Count >= 2
                && _viewerGesture.PinchStartDistance >= 10.0 && _attachedVm.Zoom.HasMetrics)
            {
                double distance = ComputePointerDistance();
                if (distance > 4.0)
                {
                    var midpoint = ComputePointerMidpoint();
                    double cumulativeScale = distance / _viewerGesture.PinchStartDistance;
                    if (_attachedVm.Zoom.ApplyPinch(cumulativeScale, midpoint.X, midpoint.Y))
                    {
                        ApplyViewerTransform();
                    }
                    e.Handled = true;
                }

                _viewerGesture.OnPinchMoved(point);
                return;
            }

            if (_activePointers.Count == 1 && _attachedVm.Zoom.IsZoomed)
            {
                _attachedVm.Zoom.PanBy(deltaX, deltaY);
                ApplyViewerTransform();
                e.Handled = true;
            }

            _viewerGesture.OnPointerMoved(point, deltaX, deltaY);
        }

        private void OnViewerPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!_activePointers.ContainsKey(e.Pointer.Id) || _viewerSurface == null)
            {
                return;
            }

            bool wasOnlyPointer = _activePointers.Count == 1;
            var point = e.GetPosition(_viewerSurface);
            _activePointers.Remove(e.Pointer.Id);

            if (_viewerGesture.IsPinching)
            {
                if (_activePointers.Count < 2)
                {
                    _attachedVm?.Zoom.EndPinch();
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
                    if (_attachedVm.Zoom.ToggleDoubleTap(point.X, point.Y))
                    {
                        ApplyViewerTransform();
                    }
                    _lastTapTime = default;
                    e.Handled = true;
                    return;
                }

                _lastTapTime = now;
                _lastTapPoint = point;
            }

            bool zoomed = _attachedVm.Zoom.IsZoomed;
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
                _attachedVm?.Zoom.EndPinch();
                _viewerGesture.OnPinchEnded(GetSingleRemainingPointer());
            }
        }

        /// <summary>
        /// Latches the viewport and image size into the zoom state. The rendered Image already
        /// fits the bitmap (Uniform), so the transform applies the relative scale from fit.
        /// </summary>
        private void UpdateMetrics()
        {
            if (_attachedVm == null || _viewerSurface == null)
            {
                return;
            }

            _attachedVm.Zoom.SetMetrics(
                _viewerSurface.Bounds.Width,
                _viewerSurface.Bounds.Height,
                GetImageWidth(),
                GetImageHeight());
        }

        private int GetImageWidth()
        {
            var size = GetImagePixelSize();
            return size.Width > 0 ? size.Width : Math.Max(1, (int)Math.Round(_viewerSurface?.Bounds.Width ?? 0));
        }

        private int GetImageHeight()
        {
            var size = GetImagePixelSize();
            return size.Height > 0 ? size.Height : Math.Max(1, (int)Math.Round(_viewerSurface?.Bounds.Height ?? 0));
        }

        private PixelSize GetImagePixelSize()
        {
            var bitmap = _attachedVm?.PreviewBitmap ?? _attachedVm?.CurrentItem?.Thumbnail;
            return bitmap?.PixelSize ?? default;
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

            var zoom = _attachedVm.Zoom;
            double relativeScale = zoom.FitZoom > 0 ? zoom.Zoom / zoom.FitZoom : 1.0;
            _viewerScale.ScaleX = relativeScale;
            _viewerScale.ScaleY = relativeScale;
            _viewerTranslate.X = zoom.PanX;
            _viewerTranslate.Y = zoom.PanY;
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
