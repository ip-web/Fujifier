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
using Fujify.ViewModels;

namespace Fujify.Views
{
    public partial class LibrarySidebarControl : UserControl
    {
        private Point _touchPressPos;
        private LibraryPhotoItem? _touchPressedItem;
        private double _mobileLeftInset;
        private double _mobileRightInset;
        private double _mobileFloatingClearance = 86;
        private double _mobileTopClearance = 140;

        public LibrarySidebarControl()
        {
            InitializeComponent();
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

            if (e.Pointer.Type == PointerType.Touch && vm.IsPhoneMode)
            {
                // Defer selection to PointerReleased so touch scrolling isn't blocked or hijacked.
                _touchPressPos = e.GetPosition(this);
                _touchPressedItem = item;
                return;
            }

            bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            vm.SelectPhoto(item, ctrl, shift);
            e.Handled = true;
        }

        private void LibraryPhoto_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (DataContext is not LibraryViewModel vm) return;
            if (_touchPressedItem == null || sender is not Control ctrlControl || !ReferenceEquals(ctrlControl.DataContext, _touchPressedItem))
            {
                _touchPressedItem = null;
                return;
            }

            var releasedPos = e.GetPosition(this);
            var delta = releasedPos - _touchPressPos;
            var item = _touchPressedItem;
            _touchPressedItem = null;

            if (Math.Abs(delta.X) < 10 && Math.Abs(delta.Y) < 10)
            {
                vm.SelectPhoto(item, ctrlPressed: true, shiftPressed: false);
            }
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
