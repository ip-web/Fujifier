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
using Avalonia.Media;
using Fujify.Controls;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Policy tests for the native backdrop blur attached behaviour. The blur
    /// itself needs a real Skia surface, so these cover the decisions we own:
    /// the global switch (setting + high contrast), the live-image exclusion
    /// guard (ancestor marker and geometric overlap), radius clamping and the
    /// safe fallback (no effect at all) when any of them says no.
    /// </summary>
    [Trait("Category", "Fast")]
    public class BackdropBlurTests : IDisposable
    {
        public BackdropBlurTests()
        {
            BackdropBlur.Configure(true);
            BackdropBlur.SetHighContrastForTests(false);
        }

        public void Dispose()
        {
            BackdropBlur.SetHighContrastForTests(null);
            BackdropBlur.Configure(null);
        }

        private static Border CreateTarget(bool enabled = true, double radius = 20)
        {
            var border = new Border { Width = 100, Height = 40 };
            BackdropBlur.SetRadius(border, radius);
            BackdropBlur.SetEnabled(border, enabled);
            return border;
        }

        [Fact]
        public void EnabledTarget_GetsBlurEffectWithRadius()
        {
            Border target = CreateTarget(radius: 22);

            var blur = Assert.IsType<BlurEffect>(target.BackdropEffect);
            Assert.Equal(22, blur.Radius);
            Assert.Equal(BackdropEffectBoundsSource.Layout, target.BackdropEffectBoundsSource);
        }

        [Fact]
        public void DisabledTarget_HasNoEffect()
        {
            Border target = CreateTarget(enabled: false);

            Assert.Null(target.BackdropEffect);

            BackdropBlur.SetEnabled(target, true);
            Assert.NotNull(target.BackdropEffect);

            BackdropBlur.SetEnabled(target, false);
            Assert.Null(target.BackdropEffect);
        }

        [Fact]
        public void GlobalSwitch_OffClearsAndOnRestoresEveryTarget()
        {
            Border first = CreateTarget();
            Border second = CreateTarget();
            Assert.NotNull(first.BackdropEffect);
            Assert.NotNull(second.BackdropEffect);

            BackdropBlur.Configure(false);
            Assert.Null(first.BackdropEffect);
            Assert.Null(second.BackdropEffect);

            BackdropBlur.Configure(true);
            Assert.NotNull(first.BackdropEffect);
            Assert.NotNull(second.BackdropEffect);
        }

        [Fact]
        public void HighContrast_DisablesBlur()
        {
            Border target = CreateTarget();

            BackdropBlur.SetHighContrastForTests(true);
            Assert.Null(target.BackdropEffect);

            BackdropBlur.SetHighContrastForTests(false);
            Assert.NotNull(target.BackdropEffect);
        }

        [Fact]
        public void Radius_IsClampedAndZeroDisables()
        {
            Border target = CreateTarget(radius: 999);
            Assert.Equal(60, Assert.IsType<BlurEffect>(target.BackdropEffect).Radius);

            BackdropBlur.SetRadius(target, 0);
            Assert.Null(target.BackdropEffect);

            BackdropBlur.SetRadius(target, 12);
            Assert.Equal(12, Assert.IsType<BlurEffect>(target.BackdropEffect).Radius);
        }

        [Fact]
        public void TargetInsideLiveImageSurface_HasNoEffect()
        {
            var viewport = new Border();
            BackdropBlur.SetBlocks(viewport, true);
            Border target = CreateTarget();
            viewport.Child = target;
            viewport.Measure(new Size(100, 100));
            viewport.Arrange(new Rect(0, 0, 100, 100));

            Assert.Null(target.BackdropEffect);

            BackdropBlur.SetBlocks(viewport, false);
            Assert.NotNull(target.BackdropEffect);
        }

        [Fact]
        public void TargetOverlappingLiveImageSurface_HasNoEffect()
        {
            var canvas = new Canvas { Width = 200, Height = 200 };
            Border target = CreateTarget();
            Canvas.SetLeft(target, 0);
            Canvas.SetTop(target, 0);

            var viewport = new Border { Width = 100, Height = 100 };
            BackdropBlur.SetBlocks(viewport, true);
            Canvas.SetLeft(viewport, 20);
            Canvas.SetTop(viewport, 20);

            canvas.Children.Add(target);
            canvas.Children.Add(viewport);
            canvas.Measure(new Size(200, 200));
            canvas.Arrange(new Rect(0, 0, 200, 200));

            Assert.Equal(new Rect(0, 0, 100, 40), target.Bounds);
            Assert.Equal(new Rect(20, 20, 100, 100), viewport.Bounds);
            Assert.Null(target.BackdropEffect);
        }

        [Fact]
        public void TargetClearOfLiveImageSurface_KeepsEffect()
        {
            var canvas = new Canvas { Width = 200, Height = 200 };
            Border target = CreateTarget();
            Canvas.SetLeft(target, 0);
            Canvas.SetTop(target, 0);

            var viewport = new Border { Width = 60, Height = 60 };
            BackdropBlur.SetBlocks(viewport, true);
            Canvas.SetLeft(viewport, 120);
            Canvas.SetTop(viewport, 120);

            canvas.Children.Add(target);
            canvas.Children.Add(viewport);
            canvas.Measure(new Size(200, 200));
            canvas.Arrange(new Rect(0, 0, 200, 200));

            Assert.NotNull(target.BackdropEffect);
        }

        [Fact]
        public void HiddenLiveImageSurface_DoesNotBlock()
        {
            var canvas = new Canvas { Width = 200, Height = 200 };
            Border target = CreateTarget();
            Canvas.SetLeft(target, 0);
            Canvas.SetTop(target, 0);

            var viewport = new Border { Width = 100, Height = 100, IsVisible = false };
            BackdropBlur.SetBlocks(viewport, true);
            Canvas.SetLeft(viewport, 0);
            Canvas.SetTop(viewport, 0);

            canvas.Children.Add(target);
            canvas.Children.Add(viewport);
            canvas.Measure(new Size(200, 200));
            canvas.Arrange(new Rect(0, 0, 200, 200));

            Assert.NotNull(target.BackdropEffect);
        }

        [Fact]
        public void RenderTransformedLiveImageSurface_BlocksAtItsDrawnPosition()
        {
            var canvas = new Canvas { Width = 200, Height = 200 };
            Border target = CreateTarget();
            Canvas.SetLeft(target, 0);
            Canvas.SetTop(target, 0);

            // Laid out far to the right, but drawn 100 px to the left over the target.
            var viewport = new Border
            {
                Width = 50,
                Height = 50,
                RenderTransform = new TranslateTransform(-100, 0)
            };
            BackdropBlur.SetBlocks(viewport, true);
            Canvas.SetLeft(viewport, 120);
            Canvas.SetTop(viewport, 0);

            canvas.Children.Add(target);
            canvas.Children.Add(viewport);
            canvas.Measure(new Size(200, 200));
            canvas.Arrange(new Rect(0, 0, 200, 200));

            Assert.Null(target.BackdropEffect);
        }

        [Fact]
        public void DefaultIsOnForDesktopAndOffForMobile()
        {
            Assert.Equal(
                !(OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()),
                BackdropBlur.DefaultEnabled);
        }
    }
}
