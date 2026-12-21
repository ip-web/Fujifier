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
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fujify.ViewModels;

namespace Fujify.Views
{
    public partial class LibrarySidebarControl : UserControl
    {
        private const double LongPressDurationMs = 480.0;
        private const double LongPressMovementTolerance = 10.0;

        private Point _touchPressPos;
        private LibraryPhotoItem? _touchPressedItem;
        private DispatcherTimer? _longPressTimer;
        private LibraryPhotoItem? _longPressItem;
        private int _longPressPointerId = -1;
        private Point _longPressStartPoint;
        private bool _suppressNextTap;
        private double _mobileLeftInset;
        private double _mobileRightInset;
        private double _mobileFloatingClearance = 86;
        private double _mobileTopClearance = 140;
        private ItemsRepeater? _desktopItems;
        private ItemsRepeater? _mobileItems;
        private ScrollViewer? _desktopScroll;
        private ScrollViewer? _mobileScroll;
        private LibraryViewModel? _attachedLibraryVm;
        // ElementClearing can arrive after the DataContext was detached; remembering which
        // item each realized container showed guarantees its cache entry is unpinned.
        private readonly Dictionary<Control, LibraryPhotoItem> _realizedItems = new();

        public LibrarySidebarControl()
        {
            InitializeComponent();
            _desktopScroll = this.FindControl<ScrollViewer>("DesktopLibraryScrollViewer");
            _mobileScroll = this.FindControl<ScrollViewer>("MobileLibraryScrollViewer");
            AttachThumbnailRealization();
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);

            if (_attachedLibraryVm != null)
            {
                _attachedLibraryVm.PropertyChanged -= OnLibraryPropertyChanged;
            }

            _attachedLibraryVm = DataContext as LibraryViewModel;
            if (_attachedLibraryVm != null)
            {
                _attachedLibraryVm.PropertyChanged += OnLibraryPropertyChanged;
            }

            CancelLongPress();
            _touchPressedItem = null;
            _suppressNextTap = false;
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (_attachedLibraryVm == null && DataContext is LibraryViewModel vm)
            {
                _attachedLibraryVm = vm;
                vm.PropertyChanged += OnLibraryPropertyChanged;
            }
        }

        private void OnLibraryPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LibraryViewModel.ScopeReloadVersion))
            {
                ResetLibraryScroll();
            }
        }

        /// <summary>A rebuilt scope list starts a new page: the newest capture is at index 0.</summary>
        private void ResetLibraryScroll()
        {
            void Reset()
            {
                if (_desktopScroll != null) _desktopScroll.Offset = default;
                if (_mobileScroll != null) _mobileScroll.Offset = default;
            }

            Reset();
            Dispatcher.UIThread.Post(Reset, DispatcherPriority.Loaded);
        }

        /// <summary>
        /// Lazy thumbnail decode: the virtualizing repeaters tell the view model which tiles are
        /// realized so only visible items are decoded, and which were recycled so their bitmaps
        /// may leave the LRU cache.
        /// </summary>
        private void AttachThumbnailRealization()
        {
            _desktopItems = this.FindControl<ItemsRepeater>("DesktopLibraryItemsControl");
            _mobileItems = this.FindControl<ItemsRepeater>("MobileLibraryItemsControl");
            foreach (var repeater in new[] { _desktopItems, _mobileItems })
            {
                if (repeater == null)
                {
                    continue;
                }

                repeater.ElementPrepared += OnElementPrepared;
                repeater.ElementClearing += OnElementClearing;
            }
        }

        private void OnElementPrepared(object? sender, ItemsRepeaterElementPreparedEventArgs e)
        {
            if (DataContext is LibraryViewModel vm && e.Element is Control control && control.DataContext is LibraryPhotoItem item)
            {
                _realizedItems[control] = item;
                vm.RequestThumbnail(item);
            }
        }

        private void OnElementClearing(object? sender, ItemsRepeaterElementClearingEventArgs e)
        {
            if (e.Element is not Control control || DataContext is not LibraryViewModel vm)
            {
                return;
            }

            if (_realizedItems.Remove(control, out var item))
            {
                vm.ReleaseThumbnail(item);
            }
            else if (control.DataContext is LibraryPhotoItem fallback)
            {
                vm.ReleaseThumbnail(fallback);
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            CancelLongPress();
            if (_attachedLibraryVm != null)
            {
                _attachedLibraryVm.PropertyChanged -= OnLibraryPropertyChanged;
                _attachedLibraryVm = null;
            }

            if (DataContext is LibraryViewModel vm)
            {
                foreach (var item in _realizedItems.Values)
                {
                    vm.ReleaseThumbnail(item);
                }
            }

            _realizedItems.Clear();
        }

        public void ApplyMobileSafeArea(double leftInset, double rightInset, double floatingNavClearance, double topClearance = 140)
        {
            _mobileLeftInset = leftInset;
            _mobileRightInset = rightInset;
            _mobileFloatingClearance = floatingNavClearance;
            if (topClearance > 1)
            {
                _mobileTopClearance = topClearance;
            }

            var actionBar = this.FindControl<Border>("MobileLibraryActionBar");
            if (actionBar != null)
            {
                actionBar.Margin = new Thickness(16 + leftInset, 0, 16 + rightInset, floatingNavClearance);
            }

            var itemsCtrl = this.FindControl<ItemsRepeater>("MobileLibraryItemsControl");
            if (itemsCtrl != null)
            {
                itemsCtrl.Margin = new Thickness(16 + _mobileLeftInset, _mobileTopClearance, 16 + _mobileRightInset, _mobileFloatingClearance + 74);
            }
        }

        private void LibraryPhoto_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (DataContext is not LibraryViewModel vm) return;
            if (sender is not Control ctrlControl || ctrlControl.DataContext is not LibraryPhotoItem item) return;

            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsRightButtonPressed)
            {
                if (!item.IsSelected)
                {
                    vm.SelectPhoto(item, ctrlPressed: false, shiftPressed: false);
                }
                return;
            }
            if (!props.IsLeftButtonPressed) return;

            if (e.Pointer.Type == PointerType.Touch && (vm.IsPhoneMode || vm.IsCameraFolderScope))
            {
                // Defer selection to PointerReleased so touch scrolling isn't blocked or hijacked.
                _touchPressPos = e.GetPosition(this);
                _touchPressedItem = item;
                if (vm.IsCameraFolderScope)
                {
                    StartLongPress(item, e);
                }
                return;
            }

            bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            vm.SelectPhoto(item, ctrl, shift);
            e.Handled = true;
        }

        private void LibraryPhoto_PointerMoved(object? sender, PointerEventArgs e)
        {
            if (_longPressTimer == null || e.Pointer.Id != _longPressPointerId)
            {
                return;
            }

            Point position = e.GetPosition(this);
            if (Math.Abs(position.X - _longPressStartPoint.X) > LongPressMovementTolerance
                || Math.Abs(position.Y - _longPressStartPoint.Y) > LongPressMovementTolerance)
            {
                CancelLongPress();
            }
        }

        private void LibraryPhoto_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (DataContext is not LibraryViewModel vm) return;
            if (_touchPressedItem == null || sender is not Control ctrlControl || !ReferenceEquals(ctrlControl.DataContext, _touchPressedItem))
            {
                _touchPressedItem = null;
                CancelLongPress();
                return;
            }

            var releasedPos = e.GetPosition(this);
            var delta = releasedPos - _touchPressPos;
            var item = _touchPressedItem;
            _touchPressedItem = null;
            bool wasLongPress = _suppressNextTap;
            _suppressNextTap = false;
            CancelLongPress();

            if (wasLongPress)
            {
                return;
            }

            if (Math.Abs(delta.X) < 10 && Math.Abs(delta.Y) < 10)
            {
                if (vm.IsCameraFolderScope)
                {
                    // Old camera gallery semantics: tap opens the viewer; once a selection
                    // exists (long-press or a previous tap) tap toggles it instead.
                    if (vm.HasSelection)
                    {
                        vm.SelectPhoto(item, ctrlPressed: true, shiftPressed: false);
                    }
                    else
                    {
                        vm.OpenViewerCommand.Execute(item);
                    }
                }
                else
                {
                    vm.SelectPhoto(item, ctrlPressed: true, shiftPressed: false);
                }
            }
        }

        private void LibraryPhoto_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            CancelLongPress();
            _touchPressedItem = null;
            _suppressNextTap = false;
        }

        /// <summary>
        /// Long-press on a camera-scope tile starts multi-selection, matching the deleted camera
        /// gallery. The release after the hold is suppressed so it does not toggle the item back.
        /// </summary>
        private void StartLongPress(LibraryPhotoItem item, PointerEventArgs e)
        {
            CancelLongPress();
            _longPressItem = item;
            _longPressPointerId = e.Pointer.Id;
            _longPressStartPoint = e.GetPosition(this);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(LongPressDurationMs) };
            _longPressTimer = timer;
            timer.Tick += OnLongPressTick;
            timer.Start();
        }

        private void OnLongPressTick(object? sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _longPressTimer))
            {
                return;
            }

            var item = _longPressItem;
            CancelLongPress();
            if (item == null || DataContext is not LibraryViewModel vm)
            {
                return;
            }

            _suppressNextTap = true;
            vm.SelectPhoto(item, ctrlPressed: true, shiftPressed: false);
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

        private void LibraryPhoto_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (DataContext is not LibraryViewModel vm) return;
            if (sender is not Control ctrlControl || ctrlControl.DataContext is not LibraryPhotoItem item) return;

            // Default double-click opens into Editor if currently in Editor workspace, otherwise into Convert
            var mainVm = (TopLevel.GetTopLevel(this)?.DataContext as MainViewModel) ?? MainViewModel.Instance;
            if (mainVm?.IsPhotoEditorActive == true)
            {
                vm.OpenTargetsInEditor(item);
            }
            else
            {
                vm.OpenTargetsInConvert(item);
            }
            e.Handled = true;
        }
    }
}
