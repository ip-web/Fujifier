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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Fujify.Services.Camera;

namespace Fujify.Controls
{
    /// <summary>
    /// Host for the landscape camera HUD. In landscape the child is measured at swapped (portrait)
    /// bounds and arranged rotated 90 degrees counter-clockwise by a render transform, while the
    /// host itself fills the window; the transform maps the child rect exactly onto the padded
    /// window rect, so the rotated HUD covers the window and nothing can be clipped to a portrait
    /// rectangle. Portrait keeps the child at the padded window bounds with no transform.
    /// <see cref="Decorator.Padding"/> is expressed in screen space in both modes. The live
    /// viewfinder must never be a child of this host.
    /// </summary>
    public sealed class CameraHudRotationHost : Decorator
    {
        public static readonly StyledProperty<bool> IsRotatedProperty =
            AvaloniaProperty.Register<CameraHudRotationHost, bool>(nameof(IsRotated));

        static CameraHudRotationHost()
        {
            AffectsMeasure<CameraHudRotationHost>(IsRotatedProperty);
            AffectsArrange<CameraHudRotationHost>(IsRotatedProperty);
        }

        /// <summary>True lays the child out at portrait bounds and rotates it -90 degrees
        /// (counter-clockwise) over the window; false keeps the child at the padded window bounds.</summary>
        public bool IsRotated
        {
            get => GetValue(IsRotatedProperty);
            set => SetValue(IsRotatedProperty, value);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            // Safe-area padding is updated at runtime (rotation, inset callbacks); make sure it
            // always re-runs this host's own measure/arrange regardless of base metadata.
            if (change.Property == PaddingProperty)
            {
                InvalidateMeasure();
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var child = Child;
            if (child == null)
            {
                return default;
            }

            var padding = Padding;
            if (!IsRotated)
            {
                child.Measure(new Size(
                    System.Math.Max(0, availableSize.Width - padding.Left - padding.Right),
                    System.Math.Max(0, availableSize.Height - padding.Top - padding.Bottom)));
                return availableSize;
            }

            // Rotated: the child's width is the window height and vice versa; the screen top and
            // bottom insets shorten the child's width, the side insets shorten its height.
            var (childWidth, childHeight) = CameraHudLayout.ComputeRotatedChildSize(
                availableSize.Width, availableSize.Height,
                padding.Left, padding.Top, padding.Right, padding.Bottom);
            child.Measure(new Size(childWidth, childHeight));
            return availableSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var child = Child;
            if (child == null)
            {
                return finalSize;
            }

            var padding = Padding;
            if (!IsRotated)
            {
                child.RenderTransformOrigin = RelativePoint.TopLeft;
                child.RenderTransform = null;
                child.Arrange(new Rect(
                    padding.Left,
                    padding.Top,
                    System.Math.Max(0, finalSize.Width - padding.Left - padding.Right),
                    System.Math.Max(0, finalSize.Height - padding.Top - padding.Bottom)));
                return finalSize;
            }

            var (childWidth, childHeight) = CameraHudLayout.ComputeRotatedChildSize(
                finalSize.Width, finalSize.Height,
                padding.Left, padding.Top, padding.Right, padding.Bottom);
            child.RenderTransformOrigin = RelativePoint.TopLeft;
            child.RenderTransform = new MatrixTransform(new Matrix(
                0, -1,
                1, 0,
                padding.Left, finalSize.Height - padding.Bottom));
            child.Arrange(new Rect(0, 0, childWidth, childHeight));
            return finalSize;
        }
    }
}