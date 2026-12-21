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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fujify.ViewModels;

namespace Fujify.Views
{
    /// <summary>
    /// Code-behind for the camera gallery grid: the mobile safe-area chrome margins and the
    /// long-press that starts multi-selection. The full-screen viewer itself is the shared
    /// <see cref="PhotoViewerView"/> hosted in the XAML.
    /// </summary>
    public partial class CameraGalleryView : UserControl
    {
        private const double TapMovementTolerance = 24.0;
        private const double LongPressDurationMs = 480.0;

        private Grid? _headerRow;
        private Border? _gallerySelectionBar;
        private StackPanel? _contentStack;
        private ItemsRepeater? _galleryItemsControl;
        private PhotoViewerView? _photoViewer;

        private CameraGalleryViewModel? _attachedVm;

        private bool _hasSafeAreaInsets;
        private double _safeAreaLeft;
        private double _safeAreaTop;
        private double _safeAreaRight;
        private double _safeAreaBottom;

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
            _galleryItemsControl = this.FindControl<ItemsRepeater>("GalleryItemsControl");
            _photoViewer = this.FindControl<PhotoViewerView>("GalleryPhotoViewer");

            AttachGalleryGestures();
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);

            _attachedVm = DataContext as CameraGalleryViewModel;
            CancelLongPress();
            _suppressClickItem = null;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            CancelLongPress();
        }

        /// <summary>
        /// Applies the status/navigation-bar insets received from <c>MainView</c> to the gallery
        /// title row, grid and the shared viewer chrome. Both orientations share the same
        /// margins, so a rotation only needs the head to send the new inset values.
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

            _photoViewer?.ApplyMobileSafeArea(_safeAreaLeft, _safeAreaTop, _safeAreaRight, _safeAreaBottom);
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
    }
}
